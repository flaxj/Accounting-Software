using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AccountingSoftware.Core;

/// <summary>
/// A generic key/value bag attached to the book, accounts, transactions, splits and module entities so that
/// modules can store their own data on kernel objects without changing the kernel. Values are stored as JSON
/// and round-trip through persistence. Use namespaced keys (see <see cref="WellKnownSlots"/>).
/// Writes to the bags of <see cref="Book"/>, <see cref="Account"/>, committed <see cref="Transaction"/>s and their
/// <see cref="Split"/>s need no edit, but they are refused on a read-only book, journaled as "slots.changed"
/// (key, old and new JSON, acting user) and raise <see cref="Book.SlotChanged"/>.
/// </summary>
[JsonConverter(typeof(SlotBagJsonConverter))]
public sealed class SlotBag : IEnumerable<KeyValuePair<string, string>>
{
    private readonly Dictionary<string, string> _raw = new(StringComparer.Ordinal);
    /// <summary>Invoked before any change (owner's writability check).</summary>
    internal Action? BeforeChange;
    /// <summary>Invoked after a slot changed: key, old raw JSON (null = absent), new raw JSON (null = removed).</summary>
    internal Action<string, string?, string?>? Changed;

    /// <summary>Number of slots.</summary>
    public int Count => _raw.Count;
    /// <summary>All keys.</summary>
    public IEnumerable<string> Keys => _raw.Keys;
    /// <summary>True when the key is present.</summary>
    public bool Contains(string key) => _raw.ContainsKey(key);

    /// <summary>Stores a value (serialised with <see cref="BookSerializer.JsonOptions"/>). A null value removes the slot.</summary>
    public void Set<T>(string key, T value)
    {
        if (string.IsNullOrEmpty(key)) throw new AccountingException(ErrorCode.InvalidArgument, "Slot key is required.");
        if (value is null) { Remove(key); return; }
        string json = JsonSerializer.Serialize(value, BookSerializer.JsonOptions);
        _raw.TryGetValue(key, out var old);
        if (old == json) return;
        BeforeChange?.Invoke();
        _raw[key] = json;
        Changed?.Invoke(key, old, json);
    }

    /// <summary>Reads a value, or <paramref name="fallback"/> when the slot is absent.</summary>
    public T? Get<T>(string key, T? fallback = default) =>
        _raw.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<T>(json, BookSerializer.JsonOptions) : fallback;

    /// <summary>Reads a value if present.</summary>
    public bool TryGet<T>(string key, out T? value)
    {
        if (_raw.TryGetValue(key, out var json)) { value = JsonSerializer.Deserialize<T>(json, BookSerializer.JsonOptions); return true; }
        value = default;
        return false;
    }

    /// <summary>Reads a string slot (null when absent).</summary>
    public string? GetString(string key) => Get<string>(key);
    /// <summary>The raw JSON text of a slot (null when absent).</summary>
    public string? GetRawJson(string key) => _raw.TryGetValue(key, out var j) ? j : null;

    /// <summary>Removes a slot.</summary>
    public bool Remove(string key)
    {
        if (!_raw.TryGetValue(key, out var old)) return false;
        BeforeChange?.Invoke();
        _raw.Remove(key);
        Changed?.Invoke(key, old, null);
        return true;
    }

    /// <summary>Removes every slot whose key starts with <paramref name="prefix"/>.</summary>
    public int RemoveByPrefix(string prefix)
    {
        var keys = _raw.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (keys.Count > 0) BeforeChange?.Invoke();
        foreach (var k in keys) { var old = _raw[k]; _raw.Remove(k); Changed?.Invoke(k, old, null); }
        return keys.Count;
    }

    internal void SetRaw(string key, string json) => _raw[key] = json;
    internal Dictionary<string, string> CopyRaw() => new(_raw, StringComparer.Ordinal);
    internal void RestoreRaw(Dictionary<string, string> raw) { _raw.Clear(); foreach (var kv in raw) _raw[kv.Key] = kv.Value; }
    internal void CopyFrom(SlotBag other) => RestoreRaw(other._raw);
    internal static SlotBag FromRaw(Dictionary<string, string> raw) { var b = new SlotBag(); b.RestoreRaw(raw); return b; }

    /// <summary>Enumerates key / raw-JSON pairs.</summary>
    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _raw.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Serialises a <see cref="SlotBag"/> as a JSON object.</summary>
public sealed class SlotBagJsonConverter : JsonConverter<SlotBag>
{
    /// <inheritdoc/>
    public override SlotBag Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var bag = new SlotBag();
        using var doc = JsonDocument.ParseValue(ref reader);
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
            foreach (var p in doc.RootElement.EnumerateObject()) bag.SetRaw(p.Name, p.Value.GetRawText());
        return bag;
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, SlotBag value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var kv in value.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            writer.WritePropertyName(kv.Key);
            writer.WriteRawValue(kv.Value);
        }
        writer.WriteEndObject();
    }
}

/// <summary>Anything stored in a book entity collection: identified by a Guid.</summary>
public interface IEntity
{
    /// <summary>Stable identity.</summary>
    Guid Id { get; }
}

/// <summary>An entity whose creation and last modification are attributed to a user by the kernel.</summary>
public interface IAuditedEntity : IEntity
{
    /// <summary>User who created the entity (stamped by <see cref="EntityCollection{T}.Add"/>).</summary>
    string EnteredBy { get; set; }
    /// <summary>When the entity was created.</summary>
    DateTimeOffset EnteredAt { get; set; }
    /// <summary>User who last changed the entity (stamped by Add/Update).</summary>
    string ModifiedBy { get; set; }
    /// <summary>When the entity was last changed.</summary>
    DateTimeOffset ModifiedAt { get; set; }
}

/// <summary>Optional hook: entities implementing this are notified after a book has been fully loaded.</summary>
public interface IBookLoadAware
{
    /// <summary>Called once per entity after load; resolve references to accounts etc. here.</summary>
    void OnBookLoaded(Book book);
}

/// <summary>Convenient base class for module entities: Guid identity, user attribution and a slot bag.</summary>
public abstract class ModuleEntity : IAuditedEntity
{
    /// <inheritdoc/>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <inheritdoc/>
    public string EnteredBy { get; set; } = "";
    /// <inheritdoc/>
    public DateTimeOffset EnteredAt { get; set; }
    /// <inheritdoc/>
    public string ModifiedBy { get; set; } = "";
    /// <inheritdoc/>
    public DateTimeOffset ModifiedAt { get; set; }
    /// <summary>Free-form extra data.</summary>
    public SlotBag Slots { get; set; } = new();
}

/// <summary>What happened to an entity.</summary>
public enum ChangeKind
{
    /// <summary>Newly created.</summary>
    Added,
    /// <summary>Existing entity changed.</summary>
    Modified,
    /// <summary>Removed from the book.</summary>
    Removed,
}

internal interface IEntityCollection
{
    Type EntityType { get; }
    int Count { get; }
    IEnumerable<IEntity> Items { get; }
    IEntity? FindUntyped(Guid id);
    bool ContainsId(Guid id);
    void AddLoaded(object entity);
}

/// <summary>
/// A typed, Guid-keyed collection of module entities owned by a <see cref="Book"/>; obtain it with
/// <see cref="Book.Collection{T}"/>. Collections whose type is registered with
/// <see cref="BookSerializer.RegisterModule(string, Type)"/> are saved and loaded with the book.
/// </summary>
public sealed class EntityCollection<T> : IEnumerable<T>, IEntityCollection where T : class, IEntity
{
    private readonly Book _book;
    private readonly Dictionary<Guid, T> _items = new();
    private readonly List<T> _order = new();

    internal EntityCollection(Book book) => _book = book;

    /// <summary>Number of entities.</summary>
    public int Count => _items.Count;

    /// <summary>Adds an entity, stamping user attribution on <see cref="IAuditedEntity"/> and raising <see cref="Book.EntityChanged"/>.</summary>
    /// <exception cref="AccountingException">Duplicate id or read-only book.</exception>
    public T Add(T entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        _book.EnsureWritable();
        if (entity.Id == Guid.Empty) throw new AccountingException(ErrorCode.InvalidArgument, "Entity id must not be empty.");
        if (_items.ContainsKey(entity.Id)) throw new AccountingException(ErrorCode.Duplicate, $"{typeof(T).Name} {entity.Id} already exists.");
        if (entity is IAuditedEntity a)
        {
            a.EnteredBy = _book.CurrentUser; a.EnteredAt = _book.Clock.Now;
            a.ModifiedBy = a.EnteredBy; a.ModifiedAt = a.EnteredAt;
        }
        _items[entity.Id] = entity; _order.Add(entity);
        _book.RaiseEntityChanged(entity, typeof(T), ChangeKind.Added);
        return entity;
    }

    /// <summary>Declares that an entity was changed: stamps ModifiedBy/At, marks the book dirty, raises <see cref="Book.EntityChanged"/>.</summary>
    public void Update(T entity)
    {
        _book.EnsureWritable();
        if (!_items.TryGetValue(entity.Id, out var existing) || !ReferenceEquals(existing, entity))
            throw new AccountingException(ErrorCode.NotFound, $"{typeof(T).Name} {entity.Id} is not in this book.");
        if (entity is IAuditedEntity a) { a.ModifiedBy = _book.CurrentUser; a.ModifiedAt = _book.Clock.Now; }
        _book.RaiseEntityChanged(entity, typeof(T), ChangeKind.Modified);
    }

    /// <summary>Removes an entity by id.</summary>
    public bool Remove(Guid id)
    {
        _book.EnsureWritable();
        if (!_items.Remove(id, out var entity)) return false;
        _order.Remove(entity);
        _book.RaiseEntityChanged(entity, typeof(T), ChangeKind.Removed);
        return true;
    }

    /// <summary>Removes an entity.</summary>
    public bool Remove(T entity) => Remove(entity.Id);

    /// <summary>Finds by id; null when absent.</summary>
    public T? Find(Guid id) => _items.TryGetValue(id, out var e) ? e : null;

    /// <summary>Gets by id.</summary>
    /// <exception cref="AccountingException">Not found.</exception>
    public T Get(Guid id) => Find(id) ?? throw new AccountingException(ErrorCode.NotFound, $"{typeof(T).Name} {id} not found.");

    /// <summary>True when the id is present.</summary>
    public bool Contains(Guid id) => _items.ContainsKey(id);

    /// <summary>Enumerates in insertion order.</summary>
    public IEnumerator<T> GetEnumerator() => _order.ToList().GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    Type IEntityCollection.EntityType => typeof(T);
    IEnumerable<IEntity> IEntityCollection.Items => _order;
    IEntity? IEntityCollection.FindUntyped(Guid id) => Find(id);
    bool IEntityCollection.ContainsId(Guid id) => _items.ContainsKey(id);
    void IEntityCollection.AddLoaded(object entity)
    {
        var e = (T)entity;
        if (!_items.TryAdd(e.Id, e)) throw new AccountingException(ErrorCode.DataCorrupt, $"Duplicate {typeof(T).Name} id {e.Id}.");
        _order.Add(e);
    }
}

/// <summary>A read-only, untyped view of one module entity collection (see <see cref="Book.EntityCollections"/>).</summary>
public sealed class EntityCollectionInfo
{
    private readonly IEntityCollection _collection;
    internal EntityCollectionInfo(IEntityCollection collection, string? discriminator) { _collection = collection; Discriminator = discriminator; }
    /// <summary>The persistence discriminator (e.g. "business.invoice"); null when the type is not registered.</summary>
    public string? Discriminator { get; }
    /// <summary>The CLR entity type.</summary>
    public Type EntityType => _collection.EntityType;
    /// <summary>Number of entities.</summary>
    public int Count => _collection.Count;
    /// <summary>The entities in insertion order. Cast to <see cref="IAuditedEntity"/> for the attribution stamps.</summary>
    public IEnumerable<IEntity> Items => _collection.Items.ToList();
    /// <summary>Finds an entity by id; null when absent.</summary>
    public IEntity? Find(Guid id) => _collection.FindUntyped(id);
}

/// <summary>What a transaction commit / delete did. Carried by journal records and transaction events.</summary>
public enum TransactionOperation
{
    /// <summary>First commit of a new transaction.</summary>
    Create,
    /// <summary>Ordinary content edit (BeginEdit / Edit).</summary>
    Edit,
    /// <summary>The transaction was deleted (also: emptied of all splits at commit).</summary>
    Delete,
    /// <summary>Only split reconcile states / dates changed (<see cref="Split.SetReconcileState"/> outside an edit).</summary>
    Reconcile,
    /// <summary>Approval recorded.</summary>
    Approve,
    /// <summary>Approval removed.</summary>
    ClearApproval,
    /// <summary>Explicit read-only reason set.</summary>
    SetReadOnly,
    /// <summary>Explicit read-only reason cleared.</summary>
    ClearReadOnly,
    /// <summary>Voided.</summary>
    Void,
    /// <summary>Un-voided.</summary>
    Unvoid,
    /// <summary>First commit of a reversing transaction created by <see cref="Transaction.Reverse"/>.</summary>
    Reverse,
    /// <summary>Only the ReversedBy link of the original changed (set by Reverse, cleared when the reversal is deleted).</summary>
    ReversalLink,
    /// <summary>Metadata edit: lot ids, online ids, document references, due date (<see cref="Transaction.EditMetadata"/>).</summary>
    Metadata,
    /// <summary>Repair by the scrubber.</summary>
    Scrub,
    /// <summary>Splits moved or removed because an account was deleted or merged.</summary>
    AccountMaintenance,
}

/// <summary>Event data for transaction events raised after the change.</summary>
public sealed class TransactionEventArgs : EventArgs
{
    internal TransactionEventArgs(Transaction t, ChangeKind kind, string user, DateTimeOffset time, IReadOnlyCollection<Account> accounts,
        TransactionOperation operation, JournalEntry? before, IReadOnlyList<Guid> removed, IReadOnlyList<Guid> added, IReadOnlyCollection<Guid> lots)
    {
        Transaction = t; Kind = kind; User = user; Time = time; AffectedAccounts = accounts;
        Operation = operation; Before = before; RemovedSplitIds = removed; AddedSplitIds = added; AffectedLotIds = lots;
    }
    /// <summary>The transaction (for deletions: the detached object in its last state).</summary>
    public Transaction Transaction { get; }
    /// <summary>Added (first commit), Modified (later commits) or Removed.</summary>
    public ChangeKind Kind { get; }
    /// <summary>What kind of commit this was; lets handlers ignore e.g. <see cref="TransactionOperation.Reconcile"/> ticks.</summary>
    public TransactionOperation Operation { get; }
    /// <summary>The acting user.</summary>
    public string User { get; }
    /// <summary>When it happened.</summary>
    public DateTimeOffset Time { get; }
    /// <summary>Accounts whose split lists changed (before and after the edit).</summary>
    public IReadOnlyCollection<Account> AffectedAccounts { get; }
    /// <summary>Image of the transaction before the change (null for Added; for Removed: the last image).</summary>
    public JournalEntry? Before { get; }
    /// <summary>Ids of splits that were in the transaction before the change and are no longer (all of them for Removed).</summary>
    public IReadOnlyList<Guid> RemovedSplitIds { get; }
    /// <summary>Ids of splits that are new in the transaction.</summary>
    public IReadOnlyList<Guid> AddedSplitIds { get; }
    /// <summary>
    /// Ids of lots whose membership or member amounts changed: a split with that <see cref="Split.LotId"/> was added,
    /// removed, re-assigned (also when the kernel cleared it because the account changed) or changed amount/value.
    /// </summary>
    public IReadOnlyCollection<Guid> AffectedLotIds { get; }
}

/// <summary>
/// Event data raised before a transaction commit or delete is applied; handlers may veto, which fails the
/// operation with <see cref="ErrorCode.Vetoed"/>.
/// </summary>
public sealed class TransactionChangingEventArgs : EventArgs
{
    private readonly List<string> _vetoes = new();
    internal TransactionChangingEventArgs(Transaction t, ChangeKind kind, TransactionOperation operation, string user, JournalEntry? before)
    { Transaction = t; Kind = kind; Operation = operation; User = user; Before = before; }
    /// <summary>The transaction in the state about to be committed (for deletions: its current committed state).</summary>
    public Transaction Transaction { get; }
    /// <summary>Added, Modified or Removed.</summary>
    public ChangeKind Kind { get; }
    /// <summary>What kind of commit this is.</summary>
    public TransactionOperation Operation { get; }
    /// <summary>The acting user.</summary>
    public string User { get; }
    /// <summary>Image before the edit (null for a new transaction and for deletions).</summary>
    public JournalEntry? Before { get; }
    /// <summary>Reasons given by vetoing handlers.</summary>
    public IReadOnlyList<string> Vetoes => _vetoes;
    /// <summary>Refuses the operation.</summary>
    public void Veto(string reason) => _vetoes.Add(reason);
}

/// <summary>Event data raised before an approval is recorded; handlers may veto (e.g. approver must differ from the enterer).</summary>
public sealed class TransactionApprovingEventArgs : EventArgs
{
    private readonly List<string> _vetoes = new();
    internal TransactionApprovingEventArgs(Transaction t, string approver, string user) { Transaction = t; Approver = approver; User = user; }
    /// <summary>The transaction.</summary>
    public Transaction Transaction { get; }
    /// <summary>The name about to be recorded as ApprovedBy.</summary>
    public string Approver { get; }
    /// <summary>The acting user (<see cref="Book.CurrentUser"/>), which may differ from <see cref="Approver"/>.</summary>
    public string User { get; }
    /// <summary>Reasons given by vetoing handlers.</summary>
    public IReadOnlyList<string> Vetoes => _vetoes;
    /// <summary>Refuses the approval.</summary>
    public void Veto(string reason) => _vetoes.Add(reason);
}

/// <summary>Event data for account events.</summary>
public sealed class AccountEventArgs : EventArgs
{
    internal AccountEventArgs(Account a, ChangeKind kind, string user, DateTimeOffset time, string? property = null, string? oldValue = null, string? newValue = null, Account? mergedInto = null)
    { Account = a; Kind = kind; User = user; Time = time; Property = property; OldValue = oldValue; NewValue = newValue; MergedInto = mergedInto; }
    /// <summary>The account.</summary>
    public Account Account { get; }
    /// <summary>Added, Modified (any property, re-parenting included) or Removed.</summary>
    public ChangeKind Kind { get; }
    /// <summary>The acting user.</summary>
    public string User { get; }
    /// <summary>When it happened.</summary>
    public DateTimeOffset Time { get; }
    /// <summary>For Modified: the property that changed ("Name", "Code", "Type", "Parent", "Commodity", ...).</summary>
    public string? Property { get; }
    /// <summary>For Modified: the previous value as invariant text (parent: its id).</summary>
    public string? OldValue { get; }
    /// <summary>For Modified: the new value as invariant text.</summary>
    public string? NewValue { get; }
    /// <summary>For Removed by <see cref="Account.MergeDuplicateChildren"/>: the surviving account that received the contents.</summary>
    public Account? MergedInto { get; }
}

/// <summary>Event data raised before an account is deleted; handlers may veto.</summary>
public sealed class AccountDeletingEventArgs : EventArgs
{
    private readonly List<string> _vetoes = new();
    internal AccountDeletingEventArgs(Account a, Account? mergedInto = null) { Account = a; MergedInto = mergedInto; }
    /// <summary>The account about to be deleted (raised for each descendant too).</summary>
    public Account Account { get; }
    /// <summary>When the account is removed by a duplicate merge: the account that will receive its splits and children.</summary>
    public Account? MergedInto { get; }
    /// <summary>Reasons given by vetoing handlers.</summary>
    public IReadOnlyList<string> Vetoes => _vetoes;
    /// <summary>Refuses the deletion, e.g. "Referenced by invoice 000123".</summary>
    public void Veto(string reason) => _vetoes.Add(reason);
}

/// <summary>Event data for module entity collection changes.</summary>
public sealed class EntityChangedEventArgs : EventArgs
{
    internal EntityChangedEventArgs(object e, Type t, ChangeKind k, string user, DateTimeOffset time, string? discriminator)
    { Entity = e; EntityType = t; Kind = k; User = user; Time = time; Discriminator = discriminator; }
    /// <summary>The entity.</summary>
    public object Entity { get; }
    /// <summary>The collection's element type.</summary>
    public Type EntityType { get; }
    /// <summary>The persistence discriminator of the collection; null when the type is not registered.</summary>
    public string? Discriminator { get; }
    /// <summary>What happened.</summary>
    public ChangeKind Kind { get; }
    /// <summary>The acting user.</summary>
    public string User { get; }
    /// <summary>When it happened.</summary>
    public DateTimeOffset Time { get; }
}

/// <summary>Event data for a slot write on the book, an account, a committed transaction or one of its splits.</summary>
public sealed class SlotChangedEventArgs : EventArgs
{
    internal SlotChangedEventArgs(object owner, string key, string? oldJson, string? newJson, string user, DateTimeOffset time)
    { Owner = owner; Key = key; OldJson = oldJson; NewJson = newJson; User = user; Time = time; }
    /// <summary>The <see cref="Book"/>, <see cref="Account"/>, <see cref="Transaction"/> or <see cref="Split"/> owning the bag.</summary>
    public object Owner { get; }
    /// <summary>The slot key.</summary>
    public string Key { get; }
    /// <summary>Previous raw JSON; null when the slot did not exist.</summary>
    public string? OldJson { get; }
    /// <summary>New raw JSON; null when the slot was removed.</summary>
    public string? NewJson { get; }
    /// <summary>The acting user.</summary>
    public string User { get; }
    /// <summary>When it happened.</summary>
    public DateTimeOffset Time { get; }
}

/// <summary>
/// Slot keys, collection discriminators and journal categories shared between modules. A module that owns a key
/// writes it; every other module may read it. Keys not listed here must be prefixed with the owning module's name.
/// </summary>
public static class WellKnownSlots
{
    /// <summary>Account slot (DateOnly): statement date of the last completed reconciliation. Owner: Reconciliation.</summary>
    public const string ReconcileLastDate = "reconcile.lastDate";
    /// <summary>Account slot (Rational): statement ending balance of the last completed reconciliation. Owner: Reconciliation.</summary>
    public const string ReconcileLastBalance = "reconcile.lastBalance";
    /// <summary>Account slot (DateOnly): statement date of a postponed reconciliation. Owner: Reconciliation.</summary>
    public const string ReconcilePostponeDate = "reconcile.postponeDate";
    /// <summary>Account slot (Rational): ending balance of a postponed reconciliation. Owner: Reconciliation.</summary>
    public const string ReconcilePostponeBalance = "reconcile.postponeBalance";
    /// <summary>Account slot (bool): reconcile together with sub-accounts. Owner: Reconciliation.</summary>
    public const string ReconcileIncludeChildren = "reconcile.includeChildren";
    /// <summary>Account slot (int months) / (int days): statement interval. Owner: Reconciliation.</summary>
    public const string ReconcileIntervalMonths = "reconcile.intervalMonths";
    /// <summary>See <see cref="ReconcileIntervalMonths"/>.</summary>
    public const string ReconcileIntervalDays = "reconcile.intervalDays";
    /// <summary>Transaction slot (string "invoice" | "payment" | "link"): business role of the transaction. Owner: Business.</summary>
    public const string BusinessTransactionType = "business.txnType";
    /// <summary>Transaction slot (Guid): the invoice / bill / voucher this transaction posts. Owner: Business.</summary>
    public const string BusinessInvoiceId = "business.invoiceId";
    /// <summary>Transaction or lot slot (Guid): the customer / vendor / employee / job concerned. Owner: Business.</summary>
    public const string BusinessOwnerId = "business.ownerId";
    /// <summary>Transaction slot (Guid): the scheduled transaction that created this transaction. Owner: Scheduling.</summary>
    public const string ScheduledTransactionId = "sched.sxId";
    /// <summary>Split slot (Guid): the split whose sale this capital-gains split records. Owner: Investments.</summary>
    public const string InvestmentsGainsSourceSplitId = "invest.gainsSourceSplitId";
    /// <summary>Transaction slot (bool): true on a generated realized gain/loss transaction. Owner: Investments.</summary>
    public const string InvestmentsGainsTransaction = "invest.gainsTxn";
    /// <summary>Transaction slot (string): kind of a stock transaction (buy, sell, dividend, ...). Owner: Investments.</summary>
    public const string InvestmentsStockTransactionKind = "invest.kind";
    /// <summary>Split slot (bool): the realized gain of this split was entered by hand in the same transaction. Owner: Investments.</summary>
    public const string InvestmentsManualGains = "invest.manualGains";
    /// <summary>Split slot (Guid): on the balancing split of a hand-entered gain, the trade split it belongs to. Owner: Investments.</summary>
    public const string InvestmentsManualGainsFor = "invest.manualGainsFor";
    /// <summary>Account slot (bool): open the interest transfer automatically when a reconciliation starts. Owner: Reconciliation.</summary>
    public const string ReconcileAutoInterest = "reconcile.autoInterest";
    /// <summary>Account slot (string): the bank/online account id an account is mapped to for imports. Owner: ImportExport.</summary>
    public const string ImportOnlineAccountId = "import.onlineAccountId";
    /// <summary>Account slot (string): tax form line code of a tax-related account. Owner: Reports (tax report).</summary>
    public const string TaxCode = "tax.code";
    /// <summary>Discriminator of the kernel's own <see cref="Lot"/> collection.</summary>
    public const string LotDiscriminator = "core.lot";
}
