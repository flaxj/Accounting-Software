using System.Globalization;
using AccountingSoftware.Audit;
using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.ImportExport;
using AccountingSoftware.Investments;
using AccountingSoftware.Reconciliation;
using AccountingSoftware.Reports;
using AccountingSoftware.Scheduling;

namespace AccountingSoftware.Web.Shared.Services;

/// <summary>Configuration of the <see cref="BookHost"/> (appsettings section <c>BookHost</c>).</summary>
public sealed class BookHostOptions
{
    /// <summary>Folder that holds the book files. Relative paths are resolved against the content root; default <c>data</c>.</summary>
    public string? DataDirectory { get; set; }
    /// <summary>Save automatically a few seconds after every change.</summary>
    public bool AutoSave { get; set; }
    /// <summary>Delay between a change and the automatic save.</summary>
    public int AutoSaveDelaySeconds { get; set; } = 3;
    /// <summary>Re-open the book that was open when the application last stopped.</summary>
    public bool ReopenLastBook { get; set; } = true;
    /// <summary>Currency of new books unless the user picks another.</summary>
    public string DefaultCurrency { get; set; } = "USD";
}

/// <summary>A book file in the data directory.</summary>
public sealed record BookFileInfo(string Name, string FileName, string FullPath, long Size, DateTime ModifiedUtc, bool IsLocked, bool IsOpen);

/// <summary>How <see cref="BookHost.Open"/> treats the file lock.</summary>
public enum BookOpenMode
{
    /// <summary>Take the lock; fail with a friendly message when the book is locked.</summary>
    Normal,
    /// <summary>Open without a lock; nothing can be changed or saved.</summary>
    ReadOnly,
    /// <summary>Break a stale lock (one whose owner is gone) and open normally.</summary>
    BreakLock,
}

/// <summary>Options of <see cref="BookHost.NewBook"/>.</summary>
public sealed record NewBookRequest
{
    /// <summary>Display name; the file name is derived from it.</summary>
    public string Name { get; init; } = "";
    public string Currency { get; init; } = "USD";
    /// <summary>Account-hierarchy templates of the Reconciliation module (<c>AccountTemplateService.List()</c>); empty = no accounts.</summary>
    public IReadOnlyList<string> TemplateIds { get; init; } = Array.Empty<string>();
    public string CompanyName { get; init; } = "";
    public bool UseTradingAccounts { get; init; }
    public int AutoReadOnlyDays { get; init; }
    /// <summary>Replace an existing file of the same name.</summary>
    public bool Overwrite { get; init; }
}

/// <summary>
/// The one place the UI gets a book from (singleton). It owns the single open <see cref="BookSession"/>, registers
/// all engine modules, and funnels every access through the kernel gate:
/// <list type="bullet">
/// <item><see cref="Read{T}(Func{Book, T})"/> for queries,</item>
/// <item><see cref="Execute(string, Action{Book})"/> for mutations, attributed to the given user through the kernel's
/// <c>Execute</c>/<c>ActAs</c> contract. Components normally call <c>UserSession.Execute</c>, which passes the signed-in user.</item>
/// </list>
/// After every mutation and every book-level operation <see cref="Changed"/> is raised so that all circuits refresh.
/// Never keep a <see cref="Book"/>, account or transaction reference to use outside these calls.
/// </summary>
public sealed class BookHost : IDisposable
{
    /// <summary>Extension of book files.</summary>
    public const string FileExtension = ".book";
    /// <summary>File name (without extension) of the demo company.</summary>
    public const string DemoFileName = "demo-company";
    private const string LastBookFile = ".last-book";

    private static readonly object RegisterGate = new();
    private static bool _registered;

    private readonly object _gate = new();
    private readonly BookHostOptions _options;
    private BookSession? _session;
    private Timer? _autoSaveTimer;
    private long _version;
    private bool _disposed;

    /// <summary>Creates the host. <paramref name="contentRoot"/> anchors a relative data directory.</summary>
    public BookHost(BookHostOptions? options = null, string? contentRoot = null)
    {
        RegisterModules();
        _options = options ?? new BookHostOptions();
        string dir = string.IsNullOrWhiteSpace(_options.DataDirectory) ? "data" : _options.DataDirectory!;
        DataDirectory = Path.GetFullPath(Path.IsPathRooted(dir) ? dir : Path.Combine(contentRoot ?? Directory.GetCurrentDirectory(), dir));
        Directory.CreateDirectory(DataDirectory);
        AutoSave = _options.AutoSave;
        if (_options.ReopenLastBook) TryReopenLastBook();
    }

    /// <summary>Registers every engine module with the serializer. Idempotent; runs before any book is loaded.</summary>
    public static void RegisterModules()
    {
        lock (RegisterGate)
        {
            if (_registered) return;
            BusinessModule.Register();
            InvestmentsModule.Register();
            SchedulingModule.Register();
            ReportsModule.Register();
            ReconciliationModule.Register();
            ImportExportModule.Register();
            AuditModule.Register();
            _registered = true;
        }
    }

    // ------------------------------------------------------------------ state

    /// <summary>The folder with the book files.</summary>
    public string DataDirectory { get; }

    /// <summary>True while a book is open.</summary>
    public bool IsOpen => _session is not null;

    /// <summary>Full path of the open book file, or null.</summary>
    public string? FilePath => _session?.FilePath;

    /// <summary>File name without extension of the open book ("" when none).</summary>
    public string BookName => _session is { } s ? Path.GetFileNameWithoutExtension(s.FilePath) : "";

    /// <summary>True when the open book has unsaved changes.</summary>
    public bool IsDirty => _session?.Book.IsDirty ?? false;

    /// <summary>True when the open book cannot be changed (opened read-only).</summary>
    public bool IsReadOnly => _session is { } s && (s.IsReadOnly || s.Book.IsReadOnly);

    /// <summary>Time of the last successful save in this session.</summary>
    public DateTimeOffset? LastSaved { get; private set; }

    /// <summary>Message of the last failed automatic save, or null.</summary>
    public string? LastAutoSaveError { get; private set; }

    /// <summary>Counts every change notification; a cheap "did anything change" check for caches.</summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>Save automatically shortly after every change.</summary>
    public bool AutoSave { get; set; }

    /// <summary>
    /// Raised after every mutation, save, open, close. Handlers run on the thread that made the change: a
    /// component must marshal to its renderer (<c>InvokeAsync(StateHasChanged)</c>); <c>BookComponentBase</c> does.
    /// </summary>
    public event Action? Changed;

    /// <summary>Users of the open book, or the default users when none is open.</summary>
    public IReadOnlyList<AppUser> Users
    {
        get
        {
            var s = _session;
            if (s is null) return UserDirectory.Defaults;
            return s.Book.Read(UserDirectory.Read);
        }
    }

    // ------------------------------------------------------------------ the gate

    private BookSession Session => _session ?? throw new AccountingException(ErrorCode.InvalidState, "No book is open. Open or create a book first.");

    /// <summary>Runs a read-only query with exclusive access. Materialise results inside the delegate.</summary>
    public T Read<T>(Func<Book, T> query) => Session.Book.Read(query);

    /// <summary>Runs a read-only action with exclusive access.</summary>
    public void Read(Action<Book> query) => Session.Book.Read(b => { query(b); return 0; });

    /// <summary>Like <see cref="Read{T}(Func{Book, T})"/> but returns <paramref name="fallback"/> when no book is open.</summary>
    public T ReadOrDefault<T>(Func<Book, T> query, T fallback)
    {
        var s = _session;
        return s is null ? fallback : s.Book.Read(query);
    }

    /// <summary>Runs a mutation with exclusive access, attributed to <paramref name="user"/>, then notifies all circuits.</summary>
    public void Execute(string user, Action<Book> work) => Execute(user, b => { work(b); return 0; });

    /// <summary>Runs a mutation with exclusive access, attributed to <paramref name="user"/>, then notifies all circuits.</summary>
    public T Execute<T>(string user, Func<Book, T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (string.IsNullOrWhiteSpace(user)) throw new AccountingException(ErrorCode.InvalidArgument, "No user is signed in.");
        var session = Session;
        if (session.IsReadOnly || session.Book.IsReadOnly)
            throw new AccountingException(ErrorCode.ReadOnly, "The book is open read-only; nothing can be changed.");
        try
        {
            return session.Book.Execute(user, work);
        }
        finally
        {
            // also after a failure: a failed operation may have changed part of the book before it threw
            AfterChange();
        }
    }

    /// <summary>Tells every circuit to refresh. Called automatically after <see cref="Execute(string, Action{Book})"/>.</summary>
    public void NotifyChanged()
    {
        Interlocked.Increment(ref _version);
        var handlers = Changed;
        if (handlers is null) return;
        foreach (Action handler in handlers.GetInvocationList())
        {
            try { handler(); }
            catch { /* a broken or disposed circuit must not break the others */ }
        }
    }

    private void AfterChange()
    {
        if (AutoSave && IsDirty && !IsReadOnly) ScheduleAutoSave();
        NotifyChanged();
    }

    private void ScheduleAutoSave()
    {
        lock (_gate)
        {
            if (_disposed) return;
            int delay = Math.Max(1, _options.AutoSaveDelaySeconds) * 1000;
            _autoSaveTimer ??= new Timer(_ => AutoSaveNow(), null, Timeout.Infinite, Timeout.Infinite);
            _autoSaveTimer.Change(delay, Timeout.Infinite);
        }
    }

    private void AutoSaveNow()
    {
        try
        {
            if (!AutoSave || !IsOpen || !IsDirty || IsReadOnly) return;
            Save("autosave");
            LastAutoSaveError = null;
        }
        catch (Exception ex)
        {
            LastAutoSaveError = Errors.Friendly(ex);
            NotifyChanged();
        }
    }

    // ------------------------------------------------------------------ files

    /// <summary>Turns a display name into a safe file name (without extension).</summary>
    public static string ToFileName(string name)
    {
        name = (name ?? "").Trim();
        if (name.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase)) name = name[..^FileExtension.Length];
        var chars = name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ' ' ? c : '-').ToArray();
        string cleaned = new string(chars).Trim(' ', '.', '-');
        while (cleaned.Contains("  ")) cleaned = cleaned.Replace("  ", " ");
        if (cleaned.Length == 0) throw new AccountingException(ErrorCode.InvalidArgument, "Give the book a name (letters, digits, spaces, '-' and '_').");
        if (cleaned.Length > 80) cleaned = cleaned[..80].TrimEnd();
        return cleaned;
    }

    /// <summary>Full path of a book name or file name inside the data directory (never outside it).</summary>
    public string PathOf(string nameOrFileName) => Path.Combine(DataDirectory, ToFileName(Path.GetFileName(nameOrFileName ?? "")) + FileExtension);

    /// <summary>The book files of the data directory, by name.</summary>
    public IReadOnlyList<BookFileInfo> ListBooks()
    {
        string? open = FilePath;
        var list = new List<BookFileInfo>();
        foreach (var path in Directory.EnumerateFiles(DataDirectory, "*" + FileExtension))
        {
            var info = new FileInfo(path);
            list.Add(new BookFileInfo(Path.GetFileNameWithoutExtension(path), info.Name, info.FullName, info.Length, info.LastWriteTimeUtc,
                File.Exists(BookSession.LockPathFor(info.FullName)), open is not null && string.Equals(open, info.FullName, StringComparison.OrdinalIgnoreCase)));
        }
        return list.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private BookSessionOptions SessionOptions(string currency = "USD") => new() { DefaultCurrency = currency };

    /// <summary>
    /// Creates a new book file, optionally with an account hierarchy from the Reconciliation module's templates,
    /// seeds the default users and opens it. The current book is closed first (unsaved changes are saved).
    /// </summary>
    public void NewBook(NewBookRequest request, string user)
    {
        ArgumentNullException.ThrowIfNull(request);
        string path = PathOf(request.Name);
        string currency = string.IsNullOrWhiteSpace(request.Currency) ? _options.DefaultCurrency : request.Currency.Trim().ToUpperInvariant();
        if (File.Exists(path) && !request.Overwrite)
            throw new AccountingException(ErrorCode.Duplicate, $"A book named '{Path.GetFileNameWithoutExtension(path)}' already exists");
        lock (_gate)
        {
            CloseCore(save: true);
            BookSession session;
            try { session = BookSession.Open(path, request.Overwrite ? SessionOpenMode.Overwrite : SessionOpenMode.Create, SessionOptions(currency)); }
            catch (AccountingException ex) when (ex.Code == ErrorCode.Locked) { throw Locked(path, ex); }
            try
            {
                session.Book.Execute(user, book =>
                {
                    if (request.TemplateIds.Count > 0 || request.UseTradingAccounts || request.AutoReadOnlyDays > 0)
                        NewBookSetup.Apply(book, new NewBookOptions
                        {
                            Currency = currency, TemplateIds = request.TemplateIds, UseTradingAccounts = request.UseTradingAccounts,
                            AutoReadOnlyDays = request.AutoReadOnlyDays, User = user,
                        });
                    if (!string.IsNullOrWhiteSpace(request.CompanyName)) book.Business().Options.CompanyName = request.CompanyName.Trim();
                    UserDirectory.Save(book, UserDirectory.Defaults);
                });
                using (session.Book.ActAs(user)) session.Save(force: true);
            }
            catch
            {
                session.Dispose();
                throw;
            }
            Attach(session);
        }
        NotifyChanged();
    }

    /// <summary>
    /// Opens a book of the data directory. The current book is closed first (unsaved changes are saved). A locked
    /// file gives an <see cref="AccountingException"/> (<see cref="ErrorCode.Locked"/>) whose message explains the
    /// choices: open read-only or, when the lock is stale, break it.
    /// </summary>
    public void Open(string nameOrFileName, BookOpenMode mode = BookOpenMode.Normal)
    {
        string path = PathOf(nameOrFileName);
        if (!File.Exists(path)) throw new AccountingException(ErrorCode.NotFound, $"There is no book named '{Path.GetFileNameWithoutExtension(path)}'");
        lock (_gate)
        {
            if (_session is { } current && string.Equals(current.FilePath, path, StringComparison.OrdinalIgnoreCase) && mode == BookOpenMode.Normal && !current.IsReadOnly) return;
            CloseCore(save: true);
            var sessionMode = mode switch
            {
                BookOpenMode.ReadOnly => SessionOpenMode.ReadOnly,
                BookOpenMode.BreakLock => SessionOpenMode.BreakLock,
                _ => SessionOpenMode.Normal,
            };
            try { Attach(BookSession.Open(path, sessionMode, SessionOptions())); }
            catch (AccountingException ex) when (ex.Code == ErrorCode.Locked) { throw Locked(path, ex); }
        }
        NotifyChanged();
    }

    private static AccountingException Locked(string path, AccountingException inner) => new(ErrorCode.Locked,
        $"'{Path.GetFileNameWithoutExtension(path)}' is in use by another session ({inner.Message.TrimEnd('.')}). " +
        "Open it read-only, or - if you are sure nobody else has it open - use 'Break lock and open'", inner);

    /// <summary>Saves the open book. Returns the path of the backup made, or null.</summary>
    public string? Save(string user)
    {
        string? backup;
        lock (_gate)
        {
            var session = Session;
            if (IsReadOnly) throw new AccountingException(ErrorCode.ReadOnly, "The book is open read-only and cannot be saved. Use 'Save as' to keep a copy");
            using (session.Book.ActAs(string.IsNullOrWhiteSpace(user) ? "system" : user)) backup = session.Save();
            LastSaved = DateTimeOffset.UtcNow;
        }
        NotifyChanged();
        return backup;
    }

    /// <summary>Saves the open book under a new name in the data directory and continues working on that file.</summary>
    public void SaveAs(string newName, string user, bool overwrite = false)
    {
        string path = PathOf(newName);
        lock (_gate)
        {
            var session = Session;
            if (File.Exists(path) && !overwrite && !string.Equals(path, session.FilePath, StringComparison.OrdinalIgnoreCase))
                throw new AccountingException(ErrorCode.Duplicate, $"A book named '{Path.GetFileNameWithoutExtension(path)}' already exists");
            if (session.IsReadOnly)
            {
                // a read-only session has no lock to move: write a copy and open that
                string json = session.Book.Read(BookSerializer.Serialize);
                File.WriteAllText(path, json);
                CloseCore(save: false);
                Attach(BookSession.Open(path, SessionOpenMode.Normal, SessionOptions()));
            }
            else
            {
                try
                {
                    using (session.Book.ActAs(string.IsNullOrWhiteSpace(user) ? "system" : user)) session.SaveAs(path, overwrite);
                }
                catch (AccountingException ex) when (ex.Code == ErrorCode.Locked) { throw Locked(path, ex); }
                RememberLastBook(session.FilePath);
            }
            LastSaved = DateTimeOffset.UtcNow;
        }
        NotifyChanged();
    }

    /// <summary>Closes the open book, saving unsaved changes unless <paramref name="save"/> is false.</summary>
    public void Close(bool save = true)
    {
        lock (_gate)
        {
            CloseCore(save);
            RememberLastBook(null);
        }
        NotifyChanged();
    }

    /// <summary>Deletes a book file (not the open one) together with its backups and logs.</summary>
    public void Delete(string nameOrFileName)
    {
        string path = PathOf(nameOrFileName);
        lock (_gate)
        {
            if (_session is { } s && string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase))
                throw new AccountingException(ErrorCode.InvalidState, "Close the book before deleting it");
            if (File.Exists(BookSession.LockPathFor(path)))
                throw new AccountingException(ErrorCode.Locked, "The book is in use by another session and cannot be deleted");
            if (!File.Exists(path)) throw new AccountingException(ErrorCode.NotFound, "There is no such book");
            File.Delete(path);
            foreach (var extra in Directory.EnumerateFiles(DataDirectory, Path.GetFileName(path) + ".*"))
                try { File.Delete(extra); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        NotifyChanged();
    }

    /// <summary>
    /// Builds the demo company (see <see cref="DemoData"/>), writes it to <c>demo-company.book</c> in the data
    /// directory and opens it. An existing demo file is replaced only with <paramref name="overwrite"/>.
    /// </summary>
    public void LoadDemoCompany(bool overwrite = true, int? fiscalYear = null)
    {
        string path = PathOf(DemoFileName);
        lock (_gate)
        {
            if (_session is { } s && string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase)) CloseCore(save: false);
            else CloseCore(save: true);
            if (File.Exists(path) && !overwrite)
            {
                try { Attach(BookSession.Open(path, SessionOpenMode.Normal, SessionOptions())); }
                catch (AccountingException ex) when (ex.Code == ErrorCode.Locked) { throw Locked(path, ex); }
            }
            else
            {
                if (File.Exists(BookSession.LockPathFor(path)))
                {
                    // only a stale lock can be broken; a live one throws Locked
                    try { BookSession.Open(path, SessionOpenMode.BreakLock, SessionOptions()).Dispose(); }
                    catch (AccountingException ex) when (ex.Code == ErrorCode.Locked) { throw Locked(path, ex); }
                }
                var demo = DemoData.Build(fiscalYear);
                BookSerializer.Save(demo, path);
                Attach(BookSession.Open(path, SessionOpenMode.Normal, SessionOptions()));
            }
        }
        NotifyChanged();
    }

    /// <summary>The open book as file content (for the download endpoint): committed state, saved or not.</summary>
    public (string FileName, byte[] Content) Export()
    {
        var session = Session;
        string json = session.Book.Read(BookSerializer.Serialize);
        return (Path.GetFileName(session.FilePath), System.Text.Encoding.UTF8.GetBytes(json));
    }

    /// <summary>
    /// Stores uploaded book content as a new file in the data directory (it is validated by loading it first).
    /// Returns the book name; the book is not opened.
    /// </summary>
    public string Import(string fileName, byte[] content, bool overwrite = false)
    {
        string path = PathOf(fileName);
        if (File.Exists(path) && !overwrite) throw new AccountingException(ErrorCode.Duplicate, $"A book named '{Path.GetFileNameWithoutExtension(path)}' already exists");
        if (_session is { } s && string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase))
            throw new AccountingException(ErrorCode.InvalidState, "That book is open; close it before replacing it");
        string json = System.Text.Encoding.UTF8.GetString(content);
        BookSerializer.Deserialize(json);          // throws DataCorrupt / TooNew for anything that is not a book
        File.WriteAllBytes(path, content);
        NotifyChanged();
        return Path.GetFileNameWithoutExtension(path);
    }

    // ------------------------------------------------------------------ internals

    private void Attach(BookSession session)
    {
        _session = session;
        session.Book.DirtyChanged += OnDirtyChanged;
        session.Book.TransactionApproving += RefuseSelfApproval;
        LastSaved = null;
        LastAutoSaveError = null;
        RememberLastBook(session.FilePath);
    }

    private void OnDirtyChanged(bool dirty) => NotifyChanged();

    /// <summary>The message of the four-eyes rule, for the person who tried to approve their own entry.</summary>
    public static string SelfApprovalMessage(string user) =>
        $"You ({user}) entered this transaction yourself; it must be approved by another approver or an administrator.";

    /// <summary>
    /// The four-eyes rule of the application, enforced for every book the host opens through the kernel's vetoable
    /// <see cref="Book.TransactionApproving"/> event: nobody approves a transaction they entered themselves, whatever
    /// page or module makes the call. (The demo company's seeded "self-approved" defect is created before the book
    /// is opened here.)
    /// </summary>
    private static void RefuseSelfApproval(object? sender, TransactionApprovingEventArgs e)
    {
        string enteredBy = e.Transaction.EnteredBy;
        if (string.IsNullOrEmpty(enteredBy)) return;
        if (string.Equals(e.Approver, enteredBy, StringComparison.OrdinalIgnoreCase) || string.Equals(e.User, enteredBy, StringComparison.OrdinalIgnoreCase))
            e.Veto(SelfApprovalMessage(enteredBy));
    }

    private void CloseCore(bool save)
    {
        var session = _session;
        if (session is null) return;
        _autoSaveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        try
        {
            if (save && session.Book.IsDirty && !session.IsReadOnly && !session.Book.IsReadOnly) session.Save();
        }
        finally
        {
            session.Book.DirtyChanged -= OnDirtyChanged;
            session.Book.TransactionApproving -= RefuseSelfApproval;
            _session = null;
            session.Dispose();
        }
    }

    private void RememberLastBook(string? path)
    {
        try
        {
            string marker = Path.Combine(DataDirectory, LastBookFile);
            if (path is null) { if (File.Exists(marker)) File.Delete(marker); }
            else File.WriteAllText(marker, Path.GetFileName(path));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void TryReopenLastBook()
    {
        try
        {
            string marker = Path.Combine(DataDirectory, LastBookFile);
            if (!File.Exists(marker)) return;
            string name = File.ReadAllText(marker).Trim();
            string path = Path.Combine(DataDirectory, Path.GetFileName(name));
            if (name.Length == 0 || !File.Exists(path)) return;
            // BreakLock only breaks a stale lock (left by a crashed process), never one held by a live session
            Attach(BookSession.Open(path, SessionOpenMode.BreakLock, SessionOptions()));
        }
        catch (Exception ex) when (ex is AccountingException or IOException or UnauthorizedAccessException)
        {
            _session = null;
        }
    }

    /// <summary>Saves unsaved changes (when auto-save is on) and releases the file lock.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _autoSaveTimer?.Dispose();
            _autoSaveTimer = null;
            var session = _session;
            if (session is null) return;
            try { if (AutoSave && session.Book.IsDirty && !session.IsReadOnly) session.Save(); }
            catch (AccountingException) { }
            finally
            {
                session.Book.DirtyChanged -= OnDirtyChanged;
                session.Book.TransactionApproving -= RefuseSelfApproval;
                _session = null;
                session.Dispose();
            }
        }
    }
}
