using System.Globalization;
using System.Text;

namespace AccountingSoftware.Core;

/// <summary>Kind of a journal record.</summary>
public enum JournalKind
{
    /// <summary>'B': an edit of an existing transaction began; the record holds the pre-image.</summary>
    Begin,
    /// <summary>'C': a transaction was committed; the record holds the post-image.</summary>
    Commit,
    /// <summary>'D': a transaction was deleted; the record holds the last image.</summary>
    Delete,
    /// <summary>'R': an edit was rolled back.</summary>
    Rollback,
    /// <summary>'E': a non-transaction event (account deleted, option changed, prices pruned, module events).</summary>
    Event,
}

/// <summary>Image of one split inside a journal record.</summary>
public sealed class JournalSplitImage
{
    /// <summary>Split id.</summary>
    public Guid SplitId { get; init; }
    /// <summary>Account id (null for an orphan).</summary>
    public Guid? AccountId { get; init; }
    /// <summary>Account full name at the time.</summary>
    public string AccountName { get; init; } = "";
    /// <summary>Memo.</summary>
    public string Memo { get; init; } = "";
    /// <summary>Action.</summary>
    public string Action { get; init; } = "";
    /// <summary>Reconcile state.</summary>
    public ReconcileState State { get; init; }
    /// <summary>Amount in the account commodity.</summary>
    public Rational Amount { get; init; }
    /// <summary>Value in the transaction currency.</summary>
    public Rational Value { get; init; }
    /// <summary>Reconcile date.</summary>
    public DateOnly? ReconciledDate { get; init; }
    /// <summary>Lot id.</summary>
    public Guid? LotId { get; init; }
    /// <summary>Online-banking id.</summary>
    public string? OnlineId { get; init; }
    /// <summary>Stock-split flag.</summary>
    public bool IsStockSplit { get; init; }
}

/// <summary>One immutable record of the append-only journal. Every record names the acting user.</summary>
public sealed class JournalEntry
{
    /// <summary>1-based, gap-free sequence number.</summary>
    public long Sequence { get; init; }
    /// <summary>Record kind.</summary>
    public JournalKind Kind { get; init; }
    /// <summary>When the record was written (book clock).</summary>
    public DateTimeOffset Timestamp { get; init; }
    /// <summary>The book's current user when the record was written.</summary>
    public string User { get; init; } = "";
    /// <summary>Transaction id (transaction records only).</summary>
    public Guid? TransactionId { get; init; }
    /// <summary>Posted date image.</summary>
    public DateOnly? PostedDate { get; init; }
    /// <summary>Entered-at image.</summary>
    public DateTimeOffset? EnteredAt { get; init; }
    /// <summary>Entered-by image.</summary>
    public string? EnteredBy { get; init; }
    /// <summary>Original entry time carried over by an import / replay, if any.</summary>
    public DateTimeOffset? OriginalEnteredAt { get; init; }
    /// <summary>Original entering user carried over by an import / replay, if any.</summary>
    public string? OriginalEnteredBy { get; init; }
    /// <summary>Approved-by image.</summary>
    public string? ApprovedBy { get; init; }
    /// <summary>Approved-at image.</summary>
    public DateTimeOffset? ApprovedAt { get; init; }
    /// <summary>What the commit did (transaction records only). Use this, never <see cref="Message"/>, to classify records.</summary>
    public TransactionOperation? Operation { get; init; }
    /// <summary>Explicit read-only reason image.</summary>
    public string? ReadOnlyReason { get; init; }
    /// <summary>Void reason image.</summary>
    public string? VoidReason { get; init; }
    /// <summary>Closing-entry flag image.</summary>
    public bool IsClosing { get; init; }
    /// <summary>Due date image (only when explicitly set).</summary>
    public DateOnly? DueDate { get; init; }
    /// <summary>Document references image (null when none).</summary>
    public IReadOnlyList<string>? DocumentReferences { get; init; }
    /// <summary>Id of the transaction that reverses this one (image).</summary>
    public Guid? ReversedBy { get; init; }
    /// <summary>Id of the transaction this one reverses (image).</summary>
    public Guid? ReversalOf { get; init; }
    /// <summary>Transaction currency unique name.</summary>
    public string? Currency { get; init; }
    /// <summary>Num image.</summary>
    public string? Num { get; init; }
    /// <summary>Description image.</summary>
    public string? Description { get; init; }
    /// <summary>Notes image.</summary>
    public string? Notes { get; init; }
    /// <summary>True when the edit bypassed a read-only rule (explicit reason or auto-read-only age).</summary>
    public bool OverrodeReadOnly { get; init; }
    /// <summary>Event category for <see cref="JournalKind.Event"/> records, e.g. "account.deleted".</summary>
    public string? Category { get; init; }
    /// <summary>Free text (event description, void reason...).</summary>
    public string? Message { get; init; }
    /// <summary>Related entity id for event records.</summary>
    public Guid? EntityId { get; init; }
    /// <summary>Event records about a single value: the property / slot key that changed.</summary>
    public string? Property { get; init; }
    /// <summary>Event records about a single value: the previous value (invariant text or raw JSON).</summary>
    public string? OldValue { get; init; }
    /// <summary>Event records about a single value: the new value.</summary>
    public string? NewValue { get; init; }
    /// <summary>Split images (transaction records only).</summary>
    public IReadOnlyList<JournalSplitImage> Splits { get; init; } = Array.Empty<JournalSplitImage>();

    /// <summary>The one-letter flag: B, C, D, R or E.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public char Flag => Kind switch { JournalKind.Begin => 'B', JournalKind.Commit => 'C', JournalKind.Delete => 'D', JournalKind.Rollback => 'R', _ => 'E' };
}

/// <summary>Receives journal records as they are appended (e.g. a crash-recovery log file).</summary>
public interface IJournalSink
{
    /// <summary>Called synchronously for every appended record.</summary>
    void Write(JournalEntry entry);
}

/// <summary>
/// The book's append-only journal. Records are kept in memory, persisted with the book and forwarded to attached
/// sinks. There is no API to alter or remove records.
/// <para>Kernel event categories (all <see cref="JournalKind.Event"/>): "account.added", "account.changed" (Property /
/// OldValue / NewValue), "account.removed", "account.deleted" (summary), "account.splits-moved", "account.merged",
/// "commodity.added", "commodity.changed", "commodity.removed", "price.added", "price.removed", "prices.pruned",
/// "entity.added", "entity.changed", "entity.removed" (Message = collection discriminator, EntityId = entity id),
/// "slots.changed" (Message = "book" | "account" | "transaction" | "split", Property = key), "option.changed",
/// "book.closed", "journal.sink-failed".</para>
/// </summary>
public sealed class TransactionJournal
{
    private readonly Book _book;
    private readonly List<JournalEntry> _entries = new();
    private readonly Dictionary<Guid, List<JournalEntry>> _byTransaction = new();
    private readonly List<IJournalSink> _sinks = new();

    internal TransactionJournal(Book book) => _book = book;

    /// <summary>All records, oldest first.</summary>
    public IReadOnlyList<JournalEntry> Entries => _entries;

    /// <summary>Raised after a record is appended. Exceptions thrown by handlers are caught and reported through <see cref="SinkFailed"/>.</summary>
    public event Action<JournalEntry>? Appended;

    /// <summary>
    /// Raised when a sink (or an <see cref="Appended"/> handler; then the sink argument is null) threw. A failing sink is
    /// detached; the in-memory journal and the operation that produced the record are not affected.
    /// </summary>
    public event Action<IJournalSink?, Exception>? SinkFailed;

    /// <summary>Records concerning one transaction, oldest first (indexed lookup).</summary>
    public IEnumerable<JournalEntry> ForTransaction(Guid transactionId) =>
        _byTransaction.TryGetValue(transactionId, out var l) ? l.ToList() : Enumerable.Empty<JournalEntry>();

    /// <summary>Attaches a sink that receives all future records.</summary>
    public void AttachSink(IJournalSink sink) => _sinks.Add(sink);
    /// <summary>Detaches a sink.</summary>
    public void DetachSink(IJournalSink sink) => _sinks.Remove(sink);

    /// <summary>
    /// Appends an event record attributed to the current user. Modules use this for auditable actions that are
    /// not transaction commits (invoice unposted, bulk deletions, approvals...). For a change of a single value
    /// pass <paramref name="property"/>, <paramref name="oldValue"/> and <paramref name="newValue"/>.
    /// </summary>
    public JournalEntry RecordEvent(string category, string message, Guid? entityId = null, string? property = null, string? oldValue = null, string? newValue = null)
    {
        _book.EnsureWritable();
        var e = new JournalEntry
        {
            Sequence = _entries.Count + 1, Kind = JournalKind.Event, Timestamp = _book.Clock.Now, User = _book.CurrentUser,
            Category = category, Message = message, EntityId = entityId, Property = property, OldValue = oldValue, NewValue = newValue,
        };
        Append(e);
        return e;
    }

    /// <summary>Kernel-internal event: silently skipped while a book is being loaded.</summary>
    internal void RecordKernelEvent(string category, string message, Guid? entityId = null, string? property = null, string? oldValue = null, string? newValue = null)
    {
        if (_book.IsLoading) return;
        Append(new JournalEntry
        {
            Sequence = _entries.Count + 1, Kind = JournalKind.Event, Timestamp = _book.Clock.Now, User = _book.CurrentUser,
            Category = category, Message = message, EntityId = entityId, Property = property, OldValue = oldValue, NewValue = newValue,
        });
    }

    /// <summary>Builds (and unless <paramref name="append"/> is false, appends) the image of a transaction.</summary>
    internal JournalEntry? RecordTransaction(JournalKind kind, Transaction t, bool overrode, string? message, TransactionOperation operation, bool append = true)
    {
        if (_book.IsLoading) return null;
        var e = new JournalEntry
        {
            Sequence = append ? _entries.Count + 1 : 0, Kind = kind, Timestamp = _book.Clock.Now, User = _book.CurrentUser,
            TransactionId = t.Id, PostedDate = t.PostedDate, EnteredAt = t.EnteredAt == default ? null : t.EnteredAt,
            EnteredBy = string.IsNullOrEmpty(t.EnteredBy) ? null : t.EnteredBy, ApprovedBy = t.ApprovedBy, ApprovedAt = t.ApprovedAt,
            OriginalEnteredAt = t.OriginalEnteredAt, OriginalEnteredBy = t.OriginalEnteredBy,
            Currency = t.Currency.UniqueName, Num = t.Num, Description = t.Description, Notes = t.Notes,
            OverrodeReadOnly = overrode, Message = message, Operation = operation,
            ReadOnlyReason = t.ReadOnlyReason, VoidReason = t.VoidReason, IsClosing = t.IsClosing, DueDate = t.DueDateRaw,
            DocumentReferences = t.DocumentReferences.Count > 0 ? t.DocumentReferences.ToList() : null,
            ReversedBy = t.ReversedBy, ReversalOf = t.ReversalOf,
            Splits = t.Splits.Select(s => new JournalSplitImage
            {
                SplitId = s.Id, AccountId = s.Account?.Id, AccountName = s.Account?.FullName ?? "", Memo = s.Memo, Action = s.Action,
                State = s.ReconcileState, Amount = s.Amount, Value = s.Value, ReconciledDate = s.ReconciledDate,
                LotId = s.LotId, OnlineId = s.OnlineId, IsStockSplit = s.IsStockSplit,
            }).ToList(),
        };
        if (append) Append(e);
        return e;
    }

    private void Append(JournalEntry e)
    {
        _entries.Add(e);
        Index(e);
        _book.MarkDirty();
        List<(IJournalSink, Exception)>? failed = null;
        foreach (var s in _sinks.ToList())
        {
            try { s.Write(e); }
            catch (Exception ex) { (failed ??= new()).Add((s, ex)); }
        }
        if (Appended is { } handlers)
            foreach (Action<JournalEntry> h in handlers.GetInvocationList())
            {
                try { h(e); }
                catch (Exception ex) { ReportFailure(null, ex); }
            }
        if (failed is null) return;
        foreach (var (sink, ex) in failed)
        {
            _sinks.Remove(sink);
            // the failure itself is journaled in memory (and to the remaining sinks) so it is not lost
            Append(new JournalEntry
            {
                Sequence = _entries.Count + 1, Kind = JournalKind.Event, Timestamp = _book.Clock.Now, User = _book.CurrentUser,
                Category = "journal.sink-failed", Message = $"{sink.GetType().Name} detached after record {e.Sequence}: {ex.Message}",
            });
            ReportFailure(sink, ex);
        }
    }

    private void ReportFailure(IJournalSink? sink, Exception ex)
    {
        if (SinkFailed is not { } handlers) return;
        foreach (Action<IJournalSink?, Exception> h in handlers.GetInvocationList())
        {
            try { h(sink, ex); } catch (Exception) { /* a failing failure handler must not break a commit */ }
        }
    }

    private void Index(JournalEntry e)
    {
        if (e.TransactionId is not { } id) return;
        if (!_byTransaction.TryGetValue(id, out var l)) _byTransaction[id] = l = new List<JournalEntry>();
        l.Add(e);
    }

    internal void LoadEntries(IEnumerable<JournalEntry> entries)
    {
        _entries.Clear(); _byTransaction.Clear();
        _entries.AddRange(entries.OrderBy(e => e.Sequence));
        foreach (var e in _entries) Index(e);
    }
}

/// <summary>
/// Writes journal records to a tab-separated text file (one row per split, bracketed by START/END lines),
/// usable as a crash-recovery / external audit log. The file is flushed after every record.
/// </summary>
public sealed class TsvJournalSink : IJournalSink, IDisposable
{
    /// <summary>Column names, in order.</summary>
    public const string Header = "mod\ttrans_guid\tsplit_guid\ttime_now\tuser\tdate_entered\tdate_posted\tacc_guid\tacc_name\tnum\tdescription\tnotes\tmemo\taction\treconciled\tamount\tvalue\tdate_reconciled";
    private readonly StreamWriter _writer;

    /// <summary>Opens (appending) or creates the log file and writes the header if the file is new.</summary>
    public TsvJournalSink(string path)
    {
        Path = path;
        bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
        _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
        if (isNew) { _writer.WriteLine(Header); _writer.WriteLine("-----------------"); _writer.Flush(); }
    }

    /// <summary>Conventional log file name: "&lt;dataFile&gt;.&lt;yyyyMMddHHmmss&gt;.log".</summary>
    public static string LogFileName(string dataFile, DateTimeOffset openedAt) =>
        $"{dataFile}.{openedAt.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}.log";

    /// <summary>The log file path.</summary>
    public string Path { get; }

    private static string Clean(string? s) => (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    private static string Frac(Rational r) => r.Numerator.ToString(CultureInfo.InvariantCulture) + "/" + r.Denominator.ToString(CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public void Write(JournalEntry e)
    {
        _writer.WriteLine("===== START");
        string now = e.Timestamp.ToString("o", CultureInfo.InvariantCulture);
        if (e.Kind == JournalKind.Event)
            _writer.WriteLine(string.Join('\t', "E", e.EntityId?.ToString() ?? "", "", now, Clean(e.User), "", "", "", "", "",
                Clean(e.Category + ": " + e.Message + (e.Property is null ? "" : $" [{e.Property}: {e.OldValue} -> {e.NewValue}]")), "", "", "", "", "", "", ""));
        else
            foreach (var s in e.Splits)
                _writer.WriteLine(string.Join('\t', e.Flag, e.TransactionId, s.SplitId, now, Clean(e.User),
                    e.EnteredAt?.ToString("o", CultureInfo.InvariantCulture) ?? "", e.PostedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    s.AccountId?.ToString() ?? "", Clean(s.AccountName), Clean(e.Num), Clean(e.Description), Clean(e.Notes), Clean(s.Memo), Clean(s.Action),
                    (char)s.State, Frac(s.Amount), Frac(s.Value), s.ReconciledDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""));
        _writer.WriteLine("===== END");
        _writer.Flush();
    }

    /// <summary>Closes the file.</summary>
    public void Dispose() => _writer.Dispose();
}
