using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AccountingSoftware.Core;

/// <summary>
/// Converts a whole <see cref="Book"/> to and from a single JSON document, including module entity collections
/// registered through <see cref="RegisterModule(string, Type)"/>.
/// </summary>
public static class BookSerializer
{
    /// <summary>The format version written by this kernel. Files with a higher version are refused.</summary>
    public const int FormatVersion = 1;
    /// <summary>Value of the "format" marker property.</summary>
    public const string FormatName = "AccountingSoftware.Book";

    private static readonly ConcurrentDictionary<string, Type> ModulesByName = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<Type, string> ModulesByType = new();
    private static readonly ConcurrentDictionary<string, byte> KnownFeatures = new(StringComparer.Ordinal) { [Book.Features.NumberFieldSource] = 0 };
    private static readonly List<(string Name, Action<Book> Attach)> ModuleInitializers = new();
    private static volatile int _initializerVersion;

    static BookSerializer()
    {
        // the kernel's own entity collection
        ModulesByName[WellKnownSlots.LotDiscriminator] = typeof(Lot);
        ModulesByType[typeof(Lot)] = WellKnownSlots.LotDiscriminator;
    }

    /// <summary>
    /// JSON options used for the book file, slot values and module entities: camelCase, enums as strings,
    /// <see cref="Rational"/> as "n/d", nulls omitted. Modules may use it for their own (de)serialisation.
    /// </summary>
    public static JsonSerializerOptions JsonOptions { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        o.Converters.Add(new JsonStringEnumConverter());
        o.Converters.Add(new RationalJsonConverter());
        return o;
    }

    /// <summary>
    /// Registers a module entity type under a stable discriminator (e.g. "business.invoice"). Call once at start-up
    /// (idempotent). From then on <c>book.Collection&lt;T&gt;()</c> is saved under that name and restored on load.
    /// The type must be JSON-serialisable with <see cref="JsonOptions"/> (public settable properties, parameterless
    /// constructor) and should reference kernel objects by Guid.
    /// </summary>
    /// <exception cref="AccountingException">The discriminator or the type is already registered differently.</exception>
    public static void RegisterModule(string typeDiscriminator, Type type)
    {
        if (string.IsNullOrWhiteSpace(typeDiscriminator)) throw new AccountingException(ErrorCode.InvalidArgument, "A type discriminator is required.");
        if (!typeof(IEntity).IsAssignableFrom(type) || !type.IsClass)
            throw new AccountingException(ErrorCode.InvalidArgument, $"{type.Name} must be a class implementing IEntity.");
        lock (ModulesByName)
        {
            if (ModulesByName.TryGetValue(typeDiscriminator, out var existing) && existing != type)
                throw new AccountingException(ErrorCode.Duplicate, $"Discriminator '{typeDiscriminator}' is already registered for {existing.FullName}.");
            if (ModulesByType.TryGetValue(type, out var name) && name != typeDiscriminator)
                throw new AccountingException(ErrorCode.Duplicate, $"{type.FullName} is already registered as '{name}'.");
            ModulesByName[typeDiscriminator] = type;
            ModulesByType[type] = typeDiscriminator;
        }
    }

    /// <summary>Generic form of <see cref="RegisterModule(string, Type)"/>.</summary>
    public static void RegisterModule<T>(string typeDiscriminator) where T : class, IEntity => RegisterModule(typeDiscriminator, typeof(T));

    /// <summary>True when the entity type has been registered.</summary>
    public static bool IsRegistered(Type type) => ModulesByType.ContainsKey(type);

    /// <summary>The discriminator an entity type is registered under; null when not registered.</summary>
    public static string? GetDiscriminator(Type type) => ModulesByType.TryGetValue(type, out var name) ? name : null;

    /// <summary>The entity type registered under a discriminator; null when unknown.</summary>
    public static Type? GetModuleType(string typeDiscriminator) => ModulesByName.TryGetValue(typeDiscriminator, out var type) ? type : null;

    /// <summary>
    /// Registers a per-book attach action for a module (idempotent per <paramref name="moduleName"/>; the first
    /// registration wins). The action subscribes the module's handlers to the book's events
    /// (<see cref="Book.AccountDeleting"/> vetoes, <see cref="Book.TransactionDeleted"/> upkeep, ...). It runs once for
    /// every book: when the book is created or loaded, or - for books that already exist - on their next
    /// <see cref="Book.AttachModules"/>, <see cref="Book.Execute(string, Action{Book})"/> or <see cref="Book.Collection{T}"/> call.
    /// Each module exposes one <c>XxxModule.Register()</c> that calls <see cref="RegisterModule(string, Type)"/> for
    /// its entity types and this method.
    /// </summary>
    public static void RegisterModuleInitializer(string moduleName, Action<Book> attach)
    {
        if (string.IsNullOrWhiteSpace(moduleName)) throw new AccountingException(ErrorCode.InvalidArgument, "A module name is required.");
        ArgumentNullException.ThrowIfNull(attach);
        lock (ModuleInitializers)
        {
            if (ModuleInitializers.Any(m => m.Name == moduleName)) return;
            ModuleInitializers.Add((moduleName, attach));
            _initializerVersion++;
        }
    }

    internal static int InitializerVersion => _initializerVersion;
    internal static List<(string Name, Action<Book> Attach)> Initializers() { lock (ModuleInitializers) return ModuleInitializers.ToList(); }

    /// <summary>
    /// Moves a module section that was parked as raw JSON (its type was not registered when the book was loaded)
    /// into the now-registered collection. Nothing is lost when a module registers late.
    /// </summary>
    internal static void HydrateParked(Book book, Type type, IEntityCollection collection)
    {
        if (!ModulesByType.TryGetValue(type, out var name) || !book.UnknownModuleData.TryGetValue(name, out var raw)) return;
        var loaded = new List<object>();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("not an array");
            var seen = new HashSet<Guid>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var entity = item.Deserialize(type, JsonOptions) ?? throw new JsonException("null entity");
                var id = ((IEntity)entity).Id;
                if (!seen.Add(id) || collection.ContainsId(id)) throw new JsonException($"duplicate id {id}");
                loaded.Add(entity);
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException or FormatException)
        {
            throw new AccountingException(ErrorCode.DataCorrupt, $"Module data '{name}' cannot be read: {e.Message}", e);
        }
        book.UnknownModuleData.Remove(name);
        bool wasLoading = book.IsLoading;
        book.IsLoading = true;
        try
        {
            foreach (var e in loaded) collection.AddLoaded(e);
            foreach (var e in loaded) if (e is IBookLoadAware la) la.OnBookLoaded(book);
        }
        finally { book.IsLoading = wasLoading; }
    }

    /// <summary>
    /// Declares a feature-flag name this build understands. Files carrying an undeclared feature flag are refused
    /// with <see cref="ErrorCode.TooNew"/>.
    /// </summary>
    public static void RegisterFeature(string featureName) => KnownFeatures[featureName] = 0;

    // ------------------------------------------------------------------ DTOs

    private sealed class BookDto
    {
        public string Format { get; set; } = FormatName;
        public int FormatVersion { get; set; }
        public Guid Id { get; set; }
        public DateTimeOffset SavedAt { get; set; }
        public string? SavedBy { get; set; }
        public OptionsDto Options { get; set; } = new();
        public Dictionary<string, long>? Counters { get; set; }
        public Dictionary<string, string>? CounterFormats { get; set; }
        public Dictionary<string, string>? Features { get; set; }
        public SlotBag? Slots { get; set; }
        public List<CommodityDto> Commodities { get; set; } = new();
        public Guid RootId { get; set; }
        public SlotBag? RootSlots { get; set; }
        public List<AccountDto> Accounts { get; set; } = new();
        public List<TransactionDto> Transactions { get; set; } = new();
        public List<PriceDto> Prices { get; set; } = new();
        public List<JournalEntry> Journal { get; set; } = new();
        public Dictionary<string, JsonElement>? Modules { get; set; }
    }

    private sealed class OptionsDto
    {
        public string DefaultCurrency { get; set; } = "CURRENCY::USD";
        public bool UseTradingAccounts { get; set; }
        public bool UseSplitActionForNum { get; set; }
        public int AutoReadOnlyDays { get; set; }
        public string AccountSeparator { get; set; } = ":";
        public SignReversalPolicy SignReversal { get; set; } = SignReversalPolicy.CreditAccounts;
    }

    private sealed class CommodityDto
    {
        public Guid Id { get; set; }
        public string Namespace { get; set; } = "";
        public string Mnemonic { get; set; } = "";
        public string FullName { get; set; } = "";
        public string? Cusip { get; set; }
        public int Fraction { get; set; }
        public bool QuoteFlag { get; set; }
        public string? QuoteSource { get; set; }
        public string? QuoteTimeZone { get; set; }
        public string? UserSymbol { get; set; }
        public string? DefaultSymbol { get; set; }
        public bool AutoQuoteControl { get; set; } = true;
    }

    private sealed class AccountDto
    {
        public Guid Id { get; set; }
        public Guid ParentId { get; set; }
        public string Name { get; set; } = "";
        public AccountType Type { get; set; }
        public string? Commodity { get; set; }
        public int? NonStandardScu { get; set; }
        public string? Code { get; set; }
        public string? Description { get; set; }
        public string? Notes { get; set; }
        public string? Color { get; set; }
        public string? LastNum { get; set; }
        public bool Placeholder { get; set; }
        public bool Hidden { get; set; }
        public bool IsOpeningBalance { get; set; }
        public bool TaxRelated { get; set; }
        public string EnteredBy { get; set; } = "";
        public DateTimeOffset EnteredAt { get; set; }
        public string ModifiedBy { get; set; } = "";
        public DateTimeOffset ModifiedAt { get; set; }
        public SlotBag? Slots { get; set; }
    }

    private sealed class TransactionDto
    {
        public Guid Id { get; set; }
        public string Currency { get; set; } = "";
        public DateOnly PostedDate { get; set; }
        public string? Num { get; set; }
        public string Description { get; set; } = "";
        public string? Notes { get; set; }
        public bool IsClosing { get; set; }
        public DateOnly? DueDate { get; set; }
        public List<string>? DocumentReferences { get; set; }
        public string EnteredBy { get; set; } = "";
        public DateTimeOffset EnteredAt { get; set; }
        public DateTimeOffset? OriginalEnteredAt { get; set; }
        public string? OriginalEnteredBy { get; set; }
        public string ModifiedBy { get; set; } = "";
        public DateTimeOffset ModifiedAt { get; set; }
        public string? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public string? ReadOnlyReason { get; set; }
        public string? VoidReason { get; set; }
        public DateTimeOffset? VoidedAt { get; set; }
        public string? VoidedBy { get; set; }
        public string? VoidFormerNotes { get; set; }
        public Guid? ReversedBy { get; set; }
        public Guid? ReversalOf { get; set; }
        public SlotBag? Slots { get; set; }
        public List<SplitDto> Splits { get; set; } = new();
    }

    private sealed class SplitDto
    {
        public Guid Id { get; set; }
        public Guid? AccountId { get; set; }
        public string? Memo { get; set; }
        public string? Action { get; set; }
        public string State { get; set; } = "n";
        public DateOnly? ReconciledDate { get; set; }
        public Rational Amount { get; set; }
        public Rational Value { get; set; }
        public bool IsStockSplit { get; set; }
        public string? OnlineId { get; set; }
        public Guid? LotId { get; set; }
        public Rational? VoidFormerAmount { get; set; }
        public Rational? VoidFormerValue { get; set; }
        public SlotBag? Slots { get; set; }
    }

    private sealed class PriceDto
    {
        public Guid Id { get; set; }
        public string Commodity { get; set; } = "";
        public string Currency { get; set; } = "";
        public DateTimeOffset Time { get; set; }
        public PriceSource Source { get; set; }
        public string? Type { get; set; }
        public Rational Value { get; set; }
    }

    private static SlotBag? NullIfEmpty(SlotBag bag) => bag.Count == 0 ? null : bag;
    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    // ------------------------------------------------------------------ serialise

    /// <summary>
    /// Serialises the committed state of the book to a JSON string (takes <see cref="Book.SyncRoot"/>). A transaction
    /// with an open edit is written in its committed (pre-edit) state; uncommitted work never reaches the file.
    /// </summary>
    /// <exception cref="AccountingException">
    /// <see cref="ErrorCode.InvalidState"/>: a non-empty module collection has an unregistered type, or an account,
    /// transaction or price references a commodity that is not registered in the book's commodity table.
    /// </exception>
    public static string Serialize(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        lock (book.SyncRoot) return SerializeCore(book);
    }

    private static string SerializeCore(Book book)
    {
        var dto = new BookDto
        {
            FormatVersion = FormatVersion, Id = book.Id, SavedAt = book.Clock.Now, SavedBy = book.CurrentUser, RootId = book.Root.Id,
            Options = new OptionsDto
            {
                DefaultCurrency = book.DefaultCurrency.UniqueName, UseTradingAccounts = book.UseTradingAccounts, UseSplitActionForNum = book.UseSplitActionForNum,
                AutoReadOnlyDays = book.AutoReadOnlyDays, AccountSeparator = book.AccountSeparator, SignReversal = book.SignReversal,
            },
            Counters = book.Counters.Count > 0 ? new(book.Counters) : null,
            CounterFormats = book.CounterFormats.Count > 0 ? new(book.CounterFormats) : null,
            Features = book.FeatureFlags.Count > 0 ? new(book.FeatureFlags) : null,
            Slots = NullIfEmpty(book.Slots),
            RootSlots = NullIfEmpty(book.Root.Slots),
        };

        // safety net: everything is saved by commodity name, so every referenced commodity must be in the table
        void Check(Commodity? c, string where)
        {
            if (c is not null && !book.Commodities.IsRegistered(c))
                throw new AccountingException(ErrorCode.InvalidState, $"{where} uses commodity {c.UniqueName}, which is not registered in the book's commodity table; the file could not be loaded again.");
        }

        foreach (var c in book.Commodities.All)
        {
            if (c.Namespace == Commodity.TemplateNamespace || IsoCurrencies.IsPristine(c)) continue;
            dto.Commodities.Add(new CommodityDto
            {
                Id = c.Id, Namespace = c.Namespace, Mnemonic = c.Mnemonic, FullName = c.FullName, Cusip = NullIfEmpty(c.Cusip), Fraction = c.Fraction,
                QuoteFlag = c.QuoteFlag, QuoteSource = c.QuoteSource, QuoteTimeZone = NullIfEmpty(c.QuoteTimeZone), UserSymbol = c.UserSymbol,
                DefaultSymbol = c.DefaultSymbol, AutoQuoteControl = c.AutoQuoteControl,
            });
        }

        Check(book.DefaultCurrency, "The default currency");
        foreach (var a in book.Root.Descendants())
        {
            Check(a.Commodity, $"Account '{a.FullName}'");
            dto.Accounts.Add(new AccountDto
            {
                Id = a.Id, ParentId = a.Parent!.Id, Name = a.Name, Type = a.Type, Commodity = a.Commodity?.UniqueName,
                NonStandardScu = a.HasNonStandardScu ? a.Scu : null, Code = NullIfEmpty(a.Code), Description = NullIfEmpty(a.Description),
                Notes = NullIfEmpty(a.Notes), Color = NullIfEmpty(a.Color), LastNum = NullIfEmpty(a.LastNum), Placeholder = a.Placeholder, Hidden = a.Hidden,
                IsOpeningBalance = a.IsOpeningBalance, TaxRelated = a.TaxRelated, EnteredBy = a.EnteredBy, EnteredAt = a.EnteredAt,
                ModifiedBy = a.ModifiedBy, ModifiedAt = a.ModifiedAt, Slots = NullIfEmpty(a.Slots),
            });
        }

        static SplitDto SplitOf(Split s, Split.State st, SlotBag slots) => new()
        {
            Id = s.Id, AccountId = st.Account?.Id, Memo = NullIfEmpty(st.Memo), Action = NullIfEmpty(st.Action), State = ((char)st.Reconcile).ToString(),
            ReconciledDate = st.ReconciledDate, Amount = st.Amount, Value = st.Value, IsStockSplit = st.StockSplit, OnlineId = st.OnlineId, LotId = st.LotId,
            VoidFormerAmount = st.FormerAmount, VoidFormerValue = st.FormerValue, Slots = NullIfEmpty(slots),
        };

        foreach (var t in book.Transactions)
        {
            TransactionDto td;
            if (t.CommittedSnapshot is { } pre)
            {
                // an edit is open: persist the committed pre-image, not the working state
                td = new TransactionDto
                {
                    Id = t.Id, Currency = pre.Currency.UniqueName, PostedDate = pre.PostedDate, Num = NullIfEmpty(pre.Num), Description = pre.Description, Notes = pre.Notes,
                    IsClosing = pre.IsClosing, DueDate = pre.DueDate, DocumentReferences = pre.Docs.Count > 0 ? pre.Docs.ToList() : null,
                    ApprovedBy = pre.ApprovedBy, ApprovedAt = pre.ApprovedAt,
                    ReadOnlyReason = pre.ReadOnlyReason, VoidReason = pre.VoidReason, VoidedAt = pre.VoidedAt, VoidedBy = pre.VoidedBy, VoidFormerNotes = pre.VoidFormerNotes,
                    ReversedBy = pre.ReversedBy, ReversalOf = pre.ReversalOf, Slots = NullIfEmpty(SlotBag.FromRaw(pre.Slots)),
                    Splits = pre.Splits.Select(x => SplitOf(x.Split, x.State, SlotBag.FromRaw(x.State.Slots))).ToList(),
                };
                Check(pre.Currency, $"Transaction '{t}'");
            }
            else
            {
                td = new TransactionDto
                {
                    Id = t.Id, Currency = t.Currency.UniqueName, PostedDate = t.PostedDate, Num = NullIfEmpty(t.Num), Description = t.Description, Notes = t.Notes,
                    IsClosing = t.IsClosing, DueDate = t.DueDateRaw, DocumentReferences = t.DocumentReferences.Count > 0 ? t.DocumentReferences.ToList() : null,
                    ApprovedBy = t.ApprovedBy, ApprovedAt = t.ApprovedAt,
                    ReadOnlyReason = t.ReadOnlyReason, VoidReason = t.VoidReason, VoidedAt = t.VoidedAt, VoidedBy = t.VoidedBy, VoidFormerNotes = t.VoidFormerNotes,
                    ReversedBy = t.ReversedBy, ReversalOf = t.ReversalOf, Slots = NullIfEmpty(t.Slots),
                    Splits = t.Splits.Select(sp => SplitOf(sp, sp.CommittedOrLiveState(), sp.Slots)).ToList(),
                };
                Check(t.Currency, $"Transaction '{t}'");
            }
            td.EnteredBy = t.EnteredBy; td.EnteredAt = t.EnteredAt; td.ModifiedBy = t.ModifiedBy; td.ModifiedAt = t.ModifiedAt;
            td.OriginalEnteredAt = t.OriginalEnteredAt; td.OriginalEnteredBy = t.OriginalEnteredBy;
            dto.Transactions.Add(td);
        }

        foreach (var p in book.Prices.All.OrderBy(p => p.Commodity.UniqueName, StringComparer.Ordinal).ThenBy(p => p.Currency.UniqueName, StringComparer.Ordinal).ThenBy(p => p.Time).ThenBy(p => p.Id))
        {
            Check(p.Commodity, "A price"); Check(p.Currency, "A price");
            dto.Prices.Add(new PriceDto { Id = p.Id, Commodity = p.Commodity.UniqueName, Currency = p.Currency.UniqueName, Time = p.Time, Source = p.Source, Type = p.Type, Value = p.Value });
        }

        dto.Journal = book.Journal.Entries.ToList();

        // module sections whose type has been registered since the book was loaded move into their collection
        // first, so a registered (possibly empty) collection can never overwrite parked data
        book.HydrateAllParked();
        var modules = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var kv in book.UnknownModuleData)
        {
            using var doc = JsonDocument.Parse(kv.Value);
            modules[kv.Key] = doc.RootElement.Clone();
        }
        foreach (var col in book.Collections.ToList())
        {
            if (!ModulesByType.TryGetValue(col.EntityType, out var name))
            {
                if (col.Count == 0) continue;
                throw new AccountingException(ErrorCode.InvalidState,
                    $"Entity type {col.EntityType.FullName} has {col.Count} item(s) but is not registered with BookSerializer.RegisterModule; it would be lost on save.");
            }
            if (modules.ContainsKey(name))
                throw new AccountingException(ErrorCode.InvalidState, $"Module data '{name}' is present both as unread file data and as a live collection; refusing to overwrite it.");
            if (col.Count == 0) continue;
            var array = col.Items.Select(e => JsonSerializer.SerializeToElement(e, col.EntityType, JsonOptions)).ToList();
            modules[name] = JsonSerializer.SerializeToElement(array, JsonOptions);
        }
        dto.Modules = modules.Count > 0 ? modules : null;

        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    // ------------------------------------------------------------------ deserialise

    /// <summary>Rebuilds a book from JSON produced by <see cref="Serialize"/>. The loaded book is clean (not dirty).</summary>
    /// <param name="json">The document.</param>
    /// <param name="clock">Clock for the new book (default: system clock).</param>
    /// <exception cref="AccountingException">
    /// <see cref="ErrorCode.TooNew"/>, or <see cref="ErrorCode.DataCorrupt"/> for every other problem with the
    /// document (malformed JSON, nulls, wrong token types, unknown commodities, duplicate ids, invalid values).
    /// </exception>
    public static Book Deserialize(string json, IClock? clock = null)
    {
        BookDto dto;
        try { dto = JsonSerializer.Deserialize<BookDto>(json, JsonOptions) ?? throw new JsonException("Empty document."); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException or NotSupportedException or ArgumentException or AccountingException)
        { throw new AccountingException(ErrorCode.DataCorrupt, "The book file cannot be parsed: " + e.Message, e); }
        if (dto.Format != FormatName) throw new AccountingException(ErrorCode.DataCorrupt, "Not an AccountingSoftware book file.");
        if (dto.FormatVersion > FormatVersion)
            throw new AccountingException(ErrorCode.TooNew, $"The file has format version {dto.FormatVersion}; this software supports up to {FormatVersion}.");
        if (dto.FormatVersion < 1) throw new AccountingException(ErrorCode.DataCorrupt, "Invalid format version.");
        var unknown = (dto.Features ?? new()).Keys.Where(f => !KnownFeatures.ContainsKey(f)).ToList();
        if (unknown.Count > 0)
            throw new AccountingException(ErrorCode.TooNew, "This dataset contains features not supported by this version; you must use a newer version: " + string.Join(", ", unknown));

        // a hand-edited file may carry explicit nulls where collections are expected
        dto.Options ??= new OptionsDto();
        dto.Options.DefaultCurrency ??= "CURRENCY::USD";
        dto.Commodities ??= new(); dto.Accounts ??= new(); dto.Transactions ??= new(); dto.Prices ??= new(); dto.Journal ??= new();

        Book book;
        try
        {
            string defaultIso = dto.Options.DefaultCurrency.StartsWith("CURRENCY::", StringComparison.Ordinal) ? dto.Options.DefaultCurrency[10..] : "USD";
            try { book = new Book(clock, defaultIso, dto.Id, dto.RootId); }
            catch (AccountingException) { book = new Book(clock, "USD", dto.Id, dto.RootId); }
        }
        catch (Exception e) { throw new AccountingException(ErrorCode.DataCorrupt, "The book file is corrupt: " + e.Message, e); }
        book.IsLoading = true;
        try
        {
            foreach (var c in dto.Commodities)
            {
                if (c is null) throw new JsonException("Null commodity.");
                var com = new Commodity(c.Namespace ?? "", c.Mnemonic ?? "", c.FullName ?? "", c.Fraction)
                {
                    Cusip = c.Cusip ?? "", QuoteFlag = c.QuoteFlag, QuoteSource = c.QuoteSource, QuoteTimeZone = c.QuoteTimeZone ?? "",
                    UserSymbol = c.UserSymbol, DefaultSymbol = c.DefaultSymbol, AutoQuoteControl = c.AutoQuoteControl,
                };
                var inserted = book.Commodities.Insert(com);
                if (!inserted.IsIso && c.Id != Guid.Empty) inserted.Id = c.Id;     // ISO ids are derived from the name
            }

            Commodity Resolve(string? unique) => (unique is null ? null : book.Commodities.LookupUnique(unique))
                ?? throw new AccountingException(ErrorCode.DataCorrupt, $"Unknown commodity '{unique}'.");

            book.DefaultCurrency = Resolve(dto.Options.DefaultCurrency);
            book.UseTradingAccounts = dto.Options.UseTradingAccounts;
            book.AutoReadOnlyDays = Math.Clamp(dto.Options.AutoReadOnlyDays, 0, 3650);
            book.AccountSeparator = string.IsNullOrEmpty(dto.Options.AccountSeparator) ? ":" : dto.Options.AccountSeparator;
            book.SignReversal = dto.Options.SignReversal;
            foreach (var kv in dto.Features ?? new()) book.LoadFeature(kv.Key, kv.Value ?? "");
            book.UseSplitActionForNum = dto.Options.UseSplitActionForNum;
            foreach (var kv in dto.Counters ?? new()) book.LoadCounter(kv.Key, kv.Value);
            foreach (var kv in dto.CounterFormats ?? new()) book.LoadCounterFormat(kv.Key, kv.Value ?? Book.DefaultCounterFormat);
            if (dto.Slots is not null) book.Slots.CopyFrom(dto.Slots);
            if (dto.RootSlots is not null) book.Root.Slots.CopyFrom(dto.RootSlots);

            // accounts: parents may appear after children in a hand-edited file, so resolve iteratively
            if (dto.Accounts.Any(a => a is null)) throw new JsonException("Null account.");
            var pending = dto.Accounts.ToList();
            while (pending.Count > 0)
            {
                int before = pending.Count;
                foreach (var a in pending.ToList())
                {
                    var parent = book.FindAccount(a.ParentId);
                    if (parent is null) continue;
                    var acc = book.LoadAccount(a.Id, a.Type, parent);
                    acc.LoadFields(a.Name ?? "", a.Code ?? "", a.Description ?? "", a.Notes ?? "", a.Color ?? "", a.LastNum ?? "", a.Placeholder, a.Hidden, a.IsOpeningBalance, a.TaxRelated);
                    acc.SetCommodityLoaded(a.Commodity is null ? null : Resolve(a.Commodity));
                    acc.NonStandardScuRaw = Math.Max(0, a.NonStandardScu ?? 0);
                    acc.EnteredBy = a.EnteredBy ?? ""; acc.EnteredAt = a.EnteredAt; acc.ModifiedBy = a.ModifiedBy ?? ""; acc.ModifiedAt = a.ModifiedAt;
                    if (a.Slots is not null) acc.Slots.CopyFrom(a.Slots);
                    pending.Remove(a);
                }
                if (pending.Count == before)
                    throw new AccountingException(ErrorCode.DataCorrupt, $"Account '{pending[0].Name}' refers to a missing parent.");
            }

            foreach (var t in dto.Transactions)
            {
                if (t is null) throw new JsonException("Null transaction.");
                var txn = book.LoadTransaction(t.Id, Resolve(t.Currency));
                txn.LoadFields(t.PostedDate, t.Num ?? "", t.Description ?? "", t.Notes, t.IsClosing, t.DueDate, t.DocumentReferences?.Where(d => !string.IsNullOrEmpty(d)), t.ReadOnlyReason, t.VoidReason,
                    t.VoidedAt, t.VoidedBy, t.VoidFormerNotes, t.ReversedBy, t.ReversalOf);
                txn.EnteredBy = t.EnteredBy ?? ""; txn.EnteredAt = t.EnteredAt; txn.ModifiedBy = t.ModifiedBy ?? ""; txn.ModifiedAt = t.ModifiedAt;
                txn.OriginalEnteredAt = t.OriginalEnteredAt; txn.OriginalEnteredBy = t.OriginalEnteredBy;
                txn.ApprovedBy = t.ApprovedBy; txn.ApprovedAt = t.ApprovedAt;
                if (t.Slots is not null) txn.Slots.CopyFrom(t.Slots);
                foreach (var s in t.Splits ?? new())
                {
                    if (s is null) throw new JsonException("Null split.");
                    // a split whose account no longer exists is loaded as an orphan; scrub repairs it
                    var account = s.AccountId is { } aid ? book.FindAccount(aid) : null;
                    if (account is { IsRoot: true }) account = null;
                    if (s.State is not { Length: 1 } || !Enum.IsDefined((ReconcileState)s.State[0]))
                        throw new AccountingException(ErrorCode.DataCorrupt, $"Invalid reconcile state '{s.State}'.");
                    var split = txn.LoadSplit(s.Id, new Split.State(account, s.Memo ?? "", s.Action ?? "", (ReconcileState)s.State[0], s.ReconciledDate,
                        s.Amount, s.Value, s.IsStockSplit, s.OnlineId, s.LotId, s.VoidFormerAmount, s.VoidFormerValue,
                        s.Slots?.CopyRaw() ?? new Dictionary<string, string>()));
                    account?.AddSplitInternal(split);
                }
            }

            book.Prices.BulkUpdate = true;
            foreach (var p in dto.Prices)
            {
                if (p is null) throw new JsonException("Null price.");
                book.Prices.Add(new Price(Resolve(p.Commodity), Resolve(p.Currency), p.Time, p.Value, p.Source, p.Type, p.Id));
            }
            book.Prices.BulkUpdate = false;

            if (dto.Journal.Any(e => e is null)) throw new JsonException("Null journal record.");
            book.Journal.LoadEntries(dto.Journal);

            var loadAware = new List<IBookLoadAware>();
            foreach (var kv in dto.Modules ?? new())
            {
                if (!ModulesByName.TryGetValue(kv.Key, out var type)) { book.UnknownModuleData[kv.Key] = kv.Value.GetRawText(); continue; }
                if (kv.Value.ValueKind != JsonValueKind.Array) throw new JsonException($"Module section '{kv.Key}' is not an array.");
                var col = book.CollectionFor(type);
                foreach (var item in kv.Value.EnumerateArray())
                {
                    var entity = item.Deserialize(type, JsonOptions) ?? throw new AccountingException(ErrorCode.DataCorrupt, $"Null entity in module '{kv.Key}'.");
                    col.AddLoaded(entity);
                    if (entity is IBookLoadAware la) loadAware.Add(la);
                }
            }
            foreach (var la in loadAware) la.OnBookLoaded(book);
        }
        catch (Exception e) when (e is not AccountingException { Code: ErrorCode.TooNew or ErrorCode.DataCorrupt } and not OutOfMemoryException)
        {
            // every failure while rebuilding a book from a file is "the file is corrupt" to the caller
            throw new AccountingException(ErrorCode.DataCorrupt, "The book file is corrupt: " + e.Message, e);
        }
        finally { book.IsLoading = false; book.Prices.BulkUpdate = false; }
        book.AttachModules();
        book.MarkClean();
        return book;
    }

    /// <summary>
    /// Writes the book to <paramref name="path"/> atomically (temp file in the same directory, then replace) and marks
    /// it clean - unless it was changed again while the file was being written. No locking or backup - use
    /// <see cref="BookSession"/> for that.
    /// </summary>
    public static void Save(Book book, string path)
    {
        string json; long version;
        lock (book.SyncRoot) { json = SerializeCore(book); version = book.ChangeVersion; }
        string full = Path.GetFullPath(path);
        string tmp = full + ".tmp-" + Guid.NewGuid().ToString("N")[..6];
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                w.Write(json);
                w.Flush();
                fs.Flush(true);
            }
            // a reader, virus scanner or backup tool may hold the target for a moment: retry briefly
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(tmp, full, overwrite: true); break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 5 && Directory.Exists(Path.GetDirectoryName(full)!))
                { Thread.Sleep(40 * (attempt + 1)); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            throw new AccountingException(ErrorCode.Io, $"Could not write '{full}': {e.Message}", e);
        }
        lock (book.SyncRoot) { if (book.ChangeVersion == version) book.MarkClean(); }
    }

    /// <summary>Reads a book from a file (no locking).</summary>
    public static Book Load(string path, IClock? clock = null)
    {
        string json;
        try
        {
            // share generously: a reader must never block the writer's atomic replace
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            json = reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new AccountingException(e is FileNotFoundException ? ErrorCode.NotFound : ErrorCode.Io, $"Could not read '{path}': {e.Message}", e); }
        if (string.IsNullOrWhiteSpace(json)) throw new AccountingException(ErrorCode.DataCorrupt, "The book file is empty.");
        return Deserialize(json, clock);
    }
}

/// <summary>How a <see cref="BookSession"/> opens its file.</summary>
public enum SessionOpenMode
{
    /// <summary>Open an existing file and take the lock; fails with <see cref="ErrorCode.Locked"/> when already locked.</summary>
    Normal,
    /// <summary>Create a new file; fails if one exists.</summary>
    Create,
    /// <summary>Create a new file, replacing any existing one.</summary>
    Overwrite,
    /// <summary>Open without locking; the book is read-only.</summary>
    ReadOnly,
    /// <summary>Open an existing file, taking over any existing lock.</summary>
    BreakLock,
}

/// <summary>What to do with old backups and logs after each save.</summary>
public enum RetentionPolicy
{
    /// <summary>Keep no backups: none is made and existing ones (and old logs) are deleted on save.</summary>
    None,
    /// <summary>Delete those older than <see cref="BookSessionOptions.RetentionDays"/> days (0 = keep forever).</summary>
    Days,
    /// <summary>Keep everything.</summary>
    All,
}

/// <summary>Settings for <see cref="BookSession"/>.</summary>
public sealed record BookSessionOptions
{
    /// <summary>Clock for the book and for backup timestamps.</summary>
    public IClock? Clock { get; init; }
    /// <summary>Make a timestamped backup of the existing file before every save (default true).</summary>
    public bool CreateBackups { get; init; } = true;
    /// <summary>Retention policy for backups and logs (default: days).</summary>
    public RetentionPolicy Retention { get; init; } = RetentionPolicy.Days;
    /// <summary>Days to keep backups under <see cref="RetentionPolicy.Days"/> (default 30; 0 keeps forever).</summary>
    public int RetentionDays { get; init; } = 30;
    /// <summary>Also write a tab-separated journal log file next to the data file (default false).</summary>
    public bool WriteJournalLog { get; init; }
    /// <summary>Default currency when creating a new book.</summary>
    public string DefaultCurrency { get; init; } = "USD";
}

/// <summary>
/// A book bound to a single JSON file: exclusive ".LCK" lock file, atomic save, timestamped backups with
/// retention. Dispose to release the lock.
/// <para>The lock file is kept open for the lifetime of the session and carries a session token. A lock left behind
/// by a crashed process can be taken over with <see cref="SessionOpenMode.BreakLock"/>; the lock of a live session
/// cannot (on Windows the open handle prevents it; elsewhere the displaced session notices the foreign token and
/// refuses to save). A session never deletes a lock that is not its own.</para>
/// </summary>
public sealed class BookSession : IDisposable
{
    private static readonly Regex GeneratedSuffix = new(@"^\.(?<stamp>[0-9]{14})(-(?<n>[0-9]+))?\.(bak|log)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly BookSessionOptions _options;
    private readonly object _saveGate = new();
    private bool _holdsLock;
    private FileStream? _lockStream;
    private string? _lockToken;
    private TsvJournalSink? _log;

    private BookSession(string path, Book book, BookSessionOptions options, FileStream? lockStream, string? lockToken)
    {
        FilePath = path; Book = book; _options = options; _lockStream = lockStream; _lockToken = lockToken; _holdsLock = lockStream is not null;
    }

    /// <summary>The data file path.</summary>
    public string FilePath { get; private set; }
    /// <summary>The lock file path ("&lt;data file&gt;.LCK").</summary>
    public string LockPath => LockPathFor(FilePath);
    /// <summary>The open book.</summary>
    public Book Book { get; }
    /// <summary>True when the session was opened read-only (no lock held, saving refused).</summary>
    public bool IsReadOnly => !_holdsLock;

    /// <summary>Lock file path for a data file.</summary>
    public static string LockPathFor(string dataFile) => dataFile + ".LCK";

    /// <summary>Opens or creates a book file according to <paramref name="mode"/>.</summary>
    /// <exception cref="AccountingException">
    /// <see cref="ErrorCode.NotFound"/>, <see cref="ErrorCode.Duplicate"/> (Create on an existing file),
    /// <see cref="ErrorCode.Locked"/>, <see cref="ErrorCode.Io"/>, <see cref="ErrorCode.DataCorrupt"/>, <see cref="ErrorCode.TooNew"/>.
    /// </exception>
    public static BookSession Open(string path, SessionOpenMode mode = SessionOpenMode.Normal, BookSessionOptions? options = null)
    {
        options ??= new BookSessionOptions();
        if (string.IsNullOrWhiteSpace(path)) throw new AccountingException(ErrorCode.NotFound, "No file path given.");
        path = Path.GetFullPath(path);
        if (Directory.Exists(path)) throw new AccountingException(ErrorCode.InvalidArgument, $"'{path}' is a directory.");
        string? dir = Path.GetDirectoryName(path);
        if (dir is not null && !Directory.Exists(dir)) throw new AccountingException(ErrorCode.NotFound, $"Directory '{dir}' does not exist.");
        bool exists = File.Exists(path);
        bool creating = mode is SessionOpenMode.Create or SessionOpenMode.Overwrite;
        if (mode == SessionOpenMode.Create && exists) throw new AccountingException(ErrorCode.Duplicate, $"'{path}' already exists.");
        if (!creating && !exists) throw new AccountingException(ErrorCode.NotFound, $"'{path}' does not exist.");

        if (mode == SessionOpenMode.ReadOnly)
        {
            var ro = BookSerializer.Load(path, options.Clock);
            ro.IsReadOnly = true;
            return new BookSession(path, ro, options, null, null);
        }

        var (stream, token) = AcquireLock(path, mode == SessionOpenMode.BreakLock, options.Clock ?? SystemClock.Instance);
        try
        {
            Book book = creating ? new Book(options.Clock, options.DefaultCurrency) : BookSerializer.Load(path, options.Clock);
            var session = new BookSession(path, book, options, stream, token);
            if (creating) { book.MarkDirty(); session.Save(); }
            if (options.WriteJournalLog) session.AttachLog();
            return session;
        }
        catch
        {
            ReleaseLock(LockPathFor(path), stream, token);
            throw;
        }
    }

    private static string ReadLockText(string lockPath)
    {
        try
        {
            using var fs = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs, Encoding.UTF8);
            return r.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>Creates the lock file and keeps it open (others may read it, nobody else may write or delete it).</summary>
    private static (FileStream Stream, string Token) AcquireLock(string path, bool breakExisting, IClock clock)
    {
        string lockPath = LockPathFor(path);
        string token = Guid.NewGuid().ToString("N");
        string content = $"{Environment.MachineName}\n{Environment.ProcessId}\n{Environment.UserName}\n{clock.Now.ToString("o", CultureInfo.InvariantCulture)}\n{token}\n";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using (var create = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    create.Write(Encoding.UTF8.GetBytes(content));
                    create.Flush(true);
                }
                // hold it open read-only, sharing only reads: anyone can see who holds the lock, nobody can
                // rewrite or delete it while this session lives
                var fs = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!LockIsOurs(lockPath, token)) { fs.Dispose(); throw new AccountingException(ErrorCode.Locked, $"'{path}' was locked by another session at the same moment."); }
                return (fs, token);
            }
            catch (IOException) when (File.Exists(lockPath))
            {
                string holder = string.Join(" / ", ReadLockText(lockPath).Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(3));
                if (!breakExisting || attempt > 0)
                    throw new AccountingException(ErrorCode.Locked, $"'{path}' is locked by another session ({holder}).");
                // a stale lock (its process is gone) can be removed; a live session keeps the file open, so this fails
                try { File.SetAttributes(lockPath, FileAttributes.Normal); File.Delete(lockPath); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { throw new AccountingException(ErrorCode.Locked, $"'{path}' is in use by a live session ({holder}); its lock cannot be broken.", e); }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new AccountingException(ErrorCode.Io, $"Could not create lock file '{lockPath}': {e.Message}", e);
            }
        }
    }

    private static bool LockIsOurs(string lockPath, string? token) =>
        token is not null && ReadLockText(lockPath).Contains(token, StringComparison.Ordinal);

    /// <summary>Closes our handle and deletes the lock file - only if it still carries our token.</summary>
    private static void ReleaseLock(string lockPath, FileStream? stream, string? token)
    {
        bool ours = LockIsOurs(lockPath, token);
        try { stream?.Dispose(); } catch (IOException) { }
        if (ours) TryDelete(lockPath);
    }

    private void AttachLog()
    {
        _log = new TsvJournalSink(TsvJournalSink.LogFileName(FilePath, Book.Clock.Now));
        Book.Journal.AttachSink(_log);
    }

    /// <summary>
    /// Saves the book if it is dirty (or <paramref name="force"/>): backs up the existing file, writes atomically,
    /// then applies the retention policy (best effort - a clean-up problem never fails a successful save). Returns the
    /// backup path, or null when no backup was made (nothing to back up, backups off, or <see cref="RetentionPolicy.None"/>).
    /// Two saves within the same second get distinct backup files.
    /// </summary>
    /// <exception cref="AccountingException">
    /// <see cref="ErrorCode.ReadOnly"/> for read-only sessions; <see cref="ErrorCode.Locked"/> when the lock was taken
    /// over by another session; <see cref="ErrorCode.Io"/> when the backup or write fails (the original file is untouched).
    /// </exception>
    public string? Save(bool force = false)
    {
        lock (_saveGate)
        {
            if (!_holdsLock || Book.IsReadOnly) throw new AccountingException(ErrorCode.ReadOnly, "The book was opened read-only and cannot be saved.");
            if (!Book.IsDirty && !force && File.Exists(FilePath)) return null;
            if (!LockIsOurs(LockPath, _lockToken))
                throw new AccountingException(ErrorCode.Locked, $"The lock on '{FilePath}' was taken over by another session; saving would overwrite its work. Use SaveAs to keep your changes.");
            string? backup = null;
            if (_options.CreateBackups && _options.Retention != RetentionPolicy.None && File.Exists(FilePath))
            {
                backup = UniquePath(BackupPathFor(FilePath, Book.Clock.Now));
                try { File.Copy(FilePath, backup, overwrite: false); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { throw new AccountingException(ErrorCode.Io, $"Could not create backup '{backup}': {e.Message}", e); }
            }
            BookSerializer.Save(Book, FilePath);
            try { RemoveOldFiles(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { /* best effort */ }
            return backup;
        }
    }

    /// <summary>
    /// Backup file name for a data file: "&lt;data file&gt;.&lt;yyyyMMddHHmmss&gt;.bak" (UTC). A second backup within the
    /// same second is named "...&lt;yyyyMMddHHmmss&gt;-1.bak", then "-2" and so on.
    /// </summary>
    public static string BackupPathFor(string dataFile, DateTimeOffset time) =>
        $"{dataFile}.{time.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}.bak";

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string stem = path[..^4], ext = path[^4..];
        for (int n = 1; ; n++)
        {
            string candidate = $"{stem}-{n.ToString(CultureInfo.InvariantCulture)}{ext}";
            if (!File.Exists(candidate)) return candidate;
        }
    }

    /// <summary>Saves the book under a new path, moving the lock to the new file.</summary>
    /// <exception cref="AccountingException">Target exists and <paramref name="overwrite"/> is false, or is locked.</exception>
    public void SaveAs(string newPath, bool overwrite = false)
    {
        newPath = Path.GetFullPath(newPath);
        if (string.Equals(newPath, FilePath, StringComparison.OrdinalIgnoreCase)) { Save(force: true); return; }
        if (File.Exists(newPath) && !overwrite) throw new AccountingException(ErrorCode.Duplicate, $"'{newPath}' already exists.");
        var (newStream, newToken) = AcquireLock(newPath, false, Book.Clock);
        string oldPath = FilePath, oldLock = LockPath;
        var oldStream = _lockStream; var oldToken = _lockToken;
        bool hadLock = _holdsLock;
        bool wasReadOnly = Book.IsReadOnly;
        try
        {
            Book.IsReadOnly = false;
            FilePath = newPath;
            _lockStream = newStream; _lockToken = newToken;
            _holdsLock = true;
            Book.MarkDirty();
            Save(force: true);
        }
        catch
        {
            ReleaseLock(LockPathFor(newPath), newStream, newToken);
            FilePath = oldPath; _lockStream = oldStream; _lockToken = oldToken; _holdsLock = hadLock; Book.IsReadOnly = wasReadOnly;
            throw;
        }
        if (hadLock) ReleaseLock(oldLock, oldStream, oldToken);
    }

    private static (string Stamp, int N)? ParseGenerated(string dataFileName, string file)
    {
        string name = Path.GetFileName(file);
        if (name.Length <= dataFileName.Length) return null;
        var m = GeneratedSuffix.Match(name[dataFileName.Length..]);
        if (!m.Success) return null;
        return (m.Groups["stamp"].Value, m.Groups["n"].Success && int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0);
    }

    /// <summary>Backups and logs generated for this data file, oldest first.</summary>
    public IReadOnlyList<string> GetBackupsAndLogs()
    {
        string dir = Path.GetDirectoryName(FilePath)!;
        string name = Path.GetFileName(FilePath);
        return Directory.EnumerateFiles(dir, name + ".*")
            .Select(f => (File: f, Key: ParseGenerated(name, f)))
            .Where(x => x.Key is not null)
            .OrderBy(x => x.Key!.Value.Stamp, StringComparer.Ordinal).ThenBy(x => x.Key!.Value.N).ThenBy(x => x.File, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.File).ToList();
    }

    private void RemoveOldFiles()
    {
        if (!_holdsLock) return;
        string dir = Path.GetDirectoryName(FilePath)!;
        string name = Path.GetFileName(FilePath);
        // temp files left behind by a crash in the middle of a save (we hold the lock, so none is in use)
        foreach (var tmp in Directory.EnumerateFiles(dir, name + ".tmp-*")) TryDelete(tmp);

        if (_options.Retention == RetentionPolicy.All) return;
        if (_options.Retention == RetentionPolicy.Days && _options.RetentionDays <= 0) return;
        var now = Book.Clock.Now;
        foreach (var f in GetBackupsAndLogs())
        {
            if (_log is not null && string.Equals(f, _log.Path, StringComparison.OrdinalIgnoreCase)) continue;
            bool delete = _options.Retention == RetentionPolicy.None;
            if (!delete)
            {
                // the UTC timestamp in the name is authoritative (file times change when files are copied)
                string stamp = ParseGenerated(name, f)!.Value.Stamp;
                if (DateTime.TryParseExact(stamp, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var made))
                    delete = Math.Floor((now.UtcDateTime - made).TotalDays) >= _options.RetentionDays;
            }
            if (delete) TryDelete(f);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Releases the lock (only if it is still this session's; a read-only session never touches a lock) and closes the log.</summary>
    public void Dispose()
    {
        if (_log is not null) { Book.Journal.DetachSink(_log); _log.Dispose(); _log = null; }
        if (_holdsLock)
        {
            ReleaseLock(LockPath, _lockStream, _lockToken);
            _lockStream = null; _holdsLock = false;
        }
    }
}
