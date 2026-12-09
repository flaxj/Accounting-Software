namespace AccountingSoftware.Core;

/// <summary>
/// A double-entry transaction: a set of <see cref="Split"/>s whose values (in <see cref="Currency"/>) sum to zero.
/// <para>Life-cycle: <see cref="Book.NewTransaction"/> returns a transaction already in an edit; mutate it and call
/// <see cref="Commit"/> (or <see cref="Rollback"/>). To change a committed transaction call <see cref="BeginEdit"/> first.
/// Every commit is attributed to <see cref="Book.CurrentUser"/>, time-stamped with the book clock and journaled.</para>
/// <para>Isolation: while an edit of a committed transaction is open, account balances, split ordering,
/// <see cref="Book.Transactions"/> ordering, the lot / online-id indexes and persistence keep using the state at
/// <see cref="BeginEdit"/>; the properties of this object and its splits show the working state.</para>
/// </summary>
public sealed class Transaction : IEntity
{
    /// <summary>Notes text given to voided transactions.</summary>
    public const string VoidedNotes = "Voided transaction";
    /// <summary>Read-only reason given to voided transactions.</summary>
    public const string VoidedReadOnlyReason = "Transaction Voided";

    private readonly List<Split> _splits = new();
    private readonly List<string> _documentReferences = new();
    private Commodity _currency;
    private DateOnly _postedDate;
    private string _num = "", _description = "";
    private string? _notes;
    private bool _isClosing;
    private DateOnly? _dueDate;
    private EditContext? _edit;

    private sealed class EditContext
    {
        public int Level = 1;
        public Snapshot? Pre;            // null for a never-committed transaction
        public bool Override, WasReadOnly, System, PreserveApproval, ForceScrub, MetadataOnly, BeginJournaled;
        public TransactionOperation Operation = TransactionOperation.Edit;
        public JournalEntry? BeginRecord;
        public string? Note;
    }

    internal sealed class Snapshot
    {
        public Commodity Currency = null!;
        public DateOnly PostedDate; public string Num = "", Description = ""; public string? Notes; public bool IsClosing; public DateOnly? DueDate;
        public string? ReadOnlyReason, VoidReason, VoidedBy, VoidFormerNotes, ApprovedBy; public DateTimeOffset? VoidedAt, ApprovedAt;
        public Guid? ReversedBy, ReversalOf;
        public List<string> Docs = new();
        public Dictionary<string, string> Slots = new();
        public List<(Split Split, Split.State State)> Splits = new();
        public Dictionary<Split, Split.State> ByOwner = new();
    }

    internal Transaction(Book book, Guid id, Commodity currency)
    {
        Book = book; Id = id; _currency = currency;
        Book.HookSlots(Slots, this);
    }

    /// <summary>The owning book.</summary>
    public Book Book { get; }
    /// <inheritdoc/>
    public Guid Id { get; }
    /// <summary>
    /// Module data attached to this transaction. May be changed without an edit; every change on a committed
    /// transaction is journaled ("slots.changed") and raises <see cref="Book.SlotChanged"/>. Not copied by <see cref="Reverse"/>.
    /// </summary>
    public SlotBag Slots { get; } = new();

    // ---------------------------------------------------------------- attribution

    /// <summary>User who first committed the transaction.</summary>
    public string EnteredBy { get; internal set; } = "";
    /// <summary>When the transaction was first committed.</summary>
    public DateTimeOffset EnteredAt { get; internal set; }
    /// <summary>
    /// Entry time carried over from the system the transaction originally came from (import, journal replay, migration);
    /// null for transactions entered here. Set with <see cref="SetOriginalEntry"/>. <see cref="EnteredAt"/> stays the true local entry time.
    /// </summary>
    public DateTimeOffset? OriginalEnteredAt { get; internal set; }
    /// <summary>Entering user carried over from the originating system; null when unknown.</summary>
    public string? OriginalEnteredBy { get; internal set; }
    /// <summary><see cref="OriginalEnteredAt"/> when set, else <see cref="EnteredAt"/>. Used by the standard ordering and "date entered" reports.</summary>
    public DateTimeOffset EffectiveEnteredAt => OriginalEnteredAt ?? EnteredAt;

    /// <summary>
    /// Records the original entry time (and optionally user) of an imported / replayed transaction. Allowed only
    /// before the first commit; the values are journaled with the commit.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> once the transaction has been committed.</exception>
    public void SetOriginalEntry(DateTimeOffset enteredAt, string? enteredBy = null)
    {
        if (!IsNew || _edit is null) throw new AccountingException(ErrorCode.InvalidState, "The original entry time can only be set on a new, uncommitted transaction.");
        OriginalEnteredAt = enteredAt;
        OriginalEnteredBy = string.IsNullOrWhiteSpace(enteredBy) ? null : enteredBy;
    }

    /// <summary>User of the most recent commit (metadata edits do not change it).</summary>
    public string ModifiedBy { get; internal set; } = "";
    /// <summary>Time of the most recent commit.</summary>
    public DateTimeOffset ModifiedAt { get; internal set; }
    /// <summary>User who approved the transaction; null when not approved. Any later ordinary edit clears the approval.</summary>
    public string? ApprovedBy { get; internal set; }
    /// <summary>When the transaction was approved.</summary>
    public DateTimeOffset? ApprovedAt { get; internal set; }

    // ---------------------------------------------------------------- fields

    /// <summary>The currency in which all split values are denominated. Change with <see cref="SetCurrency"/>.</summary>
    public Commodity Currency => _currency;
    /// <summary>Posting date (a calendar date, time-zone proof).</summary>
    public DateOnly PostedDate { get => _postedDate; set { RequireEditing(); _postedDate = value; } }
    /// <summary>The posting date as an instant at 10:59:00 UTC, which falls on the same calendar day in every time zone.</summary>
    public DateTimeOffset PostedTimestamp => new(_postedDate.Year, _postedDate.Month, _postedDate.Day, 10, 59, 0, TimeSpan.Zero);
    /// <summary>Cheque / reference number.</summary>
    public string Num { get => _num; set { RequireEditing(); _num = value ?? ""; } }
    /// <summary>Description / payee.</summary>
    public string Description { get => _description; set { RequireEditing(); _description = value ?? ""; } }
    /// <summary>Notes.</summary>
    public string? Notes { get => _notes; set { RequireEditing(); _notes = value; } }
    /// <summary>True for period-closing entries (sorted after ordinary transactions of the same day; excluded from no-closing balances).</summary>
    public bool IsClosing { get => _isClosing; set { RequireEditing(); _isClosing = value; } }
    /// <summary>Due date (invoices); falls back to <see cref="PostedDate"/>.</summary>
    public DateOnly DueDate { get => _dueDate ?? _postedDate; set { RequireEditing(); _dueDate = value; } }
    /// <summary>References to supporting documents / attachments (URIs, file ids, document numbers).</summary>
    public IReadOnlyList<string> DocumentReferences => _documentReferences;
    /// <summary>Adds a document / attachment reference.</summary>
    public void AddDocumentReference(string reference)
    {
        RequireEditing();
        if (string.IsNullOrWhiteSpace(reference)) throw new AccountingException(ErrorCode.InvalidArgument, "Document reference is required.");
        if (!_documentReferences.Contains(reference)) _documentReferences.Add(reference);
    }
    /// <summary>Removes a document / attachment reference.</summary>
    public bool RemoveDocumentReference(string reference) { RequireEditing(); return _documentReferences.Remove(reference); }

    /// <summary>Non-null when the transaction is explicitly read-only (voided, posted invoice, ...).</summary>
    public string? ReadOnlyReason { get; private set; }
    /// <summary>Reason given when voiding; null when not voided.</summary>
    public string? VoidReason { get; private set; }
    /// <summary>When the transaction was voided; null when not voided.</summary>
    public DateTimeOffset? VoidedAt { get; private set; }
    /// <summary>User who voided the transaction.</summary>
    public string? VoidedBy { get; private set; }
    /// <summary>Notes before voiding.</summary>
    public string? VoidFormerNotes { get; private set; }
    /// <summary>True when voided.</summary>
    public bool IsVoided => VoidedAt is not null;
    /// <summary>Id of the transaction that reverses this one.</summary>
    public Guid? ReversedBy { get; private set; }
    /// <summary>Id of the transaction this one reverses.</summary>
    public Guid? ReversalOf { get; private set; }
    /// <summary>True once deleted from the book.</summary>
    public bool IsDeleted { get; private set; }
    /// <summary>True while the transaction has never been committed.</summary>
    public bool IsNew { get; private set; } = true;

    /// <summary>The splits (during an edit: the working set; otherwise the committed set).</summary>
    public IReadOnlyList<Split> Splits => _splits;

    // ---------------------------------------------------------------- read-only rules

    /// <summary>True when the posted date is strictly before the book's auto-read-only threshold.</summary>
    public bool IsReadOnlyByPostedDate => Book.AutoReadOnlyThreshold() is { } t && _postedDate < t;
    /// <summary>True when explicitly read-only or read-only by age. (Whole-book read-only is checked separately.)</summary>
    public bool IsReadOnly => ReadOnlyReason is not null || IsReadOnlyByPostedDate;
    /// <summary>The effective reason the transaction is read-only, or null.</summary>
    public string? EffectiveReadOnlyReason => ReadOnlyReason ?? (IsReadOnlyByPostedDate
        ? $"Posted before the read-only threshold ({Iso(Book.AutoReadOnlyThreshold()!.Value)})." : null);

    internal static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>True when any split (optionally only those in <paramref name="account"/>) is reconciled or frozen.</summary>
    public bool HasReconciledSplits(Account? account = null) =>
        _splits.Any(s => (account is null || ReferenceEquals(s.Account, account)) && s.ReconcileState is ReconcileState.Reconciled or ReconcileState.Frozen
            && (account is null || ReferenceEquals(s.Account, account)));

    /// <summary>Marks the transaction explicitly read-only (e.g. posted invoice). Works outside an edit.</summary>
    public void SetReadOnly(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new AccountingException(ErrorCode.InvalidArgument, "A read-only reason is required.");
        if (IsEditing) ReadOnlyReason = reason; else SystemEdit("set-read-only", () => ReadOnlyReason = reason, TransactionOperation.SetReadOnly);
    }

    /// <summary>Clears the explicit read-only reason. Works outside an edit; journaled.</summary>
    public void ClearReadOnly()
    {
        if (ReadOnlyReason is null) return;
        if (IsEditing) ReadOnlyReason = null; else SystemEdit("clear-read-only", () => ReadOnlyReason = null, TransactionOperation.ClearReadOnly);
    }

    /// <summary>
    /// Records an approval (who and when). The approver defaults to <see cref="Book.CurrentUser"/>; when a different
    /// name is passed, the acting user is still recorded as the journal record's User and as <see cref="ModifiedBy"/>.
    /// Policies such as "approver must differ from the enterer" are enforced by modules through the vetoable
    /// <see cref="Book.TransactionApproving"/> event.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.Vetoed"/> when a handler refuses the approval.</exception>
    public void Approve(string? approver = null)
    {
        approver = string.IsNullOrWhiteSpace(approver) ? Book.CurrentUser : approver;
        Book.EnsureWritable();
        Book.RaiseTransactionApproving(this, approver);
        void Apply() { ApprovedBy = approver; ApprovedAt = Book.Clock.Now; }
        if (IsEditing) { Apply(); _edit!.PreserveApproval = true; } else SystemEdit("approve", Apply, TransactionOperation.Approve);
    }

    /// <summary>Removes the approval.</summary>
    public void ClearApproval()
    {
        if (ApprovedBy is null) return;
        void Apply() { ApprovedBy = null; ApprovedAt = null; }
        if (IsEditing) Apply(); else SystemEdit("clear-approval", Apply, TransactionOperation.ClearApproval);
    }

    // ---------------------------------------------------------------- edit life-cycle

    /// <summary>True while an edit is open.</summary>
    public bool IsEditing => _edit is not null;

    internal void RequireEditing()
    {
        if (_edit is null) throw new AccountingException(ErrorCode.NotEditing, "Call BeginEdit() before modifying a committed transaction.");
    }

    /// <summary>
    /// Opens an edit (nestable): takes a snapshot for <see cref="Rollback"/> and journals the pre-image.
    /// </summary>
    /// <param name="overrideReadOnly">Bypass the transaction-level read-only rules (journaled as an override). Never bypasses a read-only book.</param>
    /// <exception cref="AccountingException"><see cref="ErrorCode.ReadOnly"/> when read-only and not overridden.</exception>
    public void BeginEdit(bool overrideReadOnly = false) => BeginEditInternal(overrideReadOnly, preserveApproval: false);

    internal void BeginEditInternal(bool overrideReadOnly, bool preserveApproval, bool system = false, string? note = null, bool forceScrub = false,
        TransactionOperation operation = TransactionOperation.Edit, bool metadataOnly = false, bool journalBegin = true)
    {
        Book.EnsureWritable();
        if (IsDeleted) throw new AccountingException(ErrorCode.InvalidState, "The transaction has been deleted.");
        if (_edit is not null) { _edit.Level++; return; }
        bool readOnly = IsReadOnly;
        if (readOnly && !overrideReadOnly && !system)
            throw new AccountingException(ErrorCode.ReadOnly, $"Transaction is read-only: {EffectiveReadOnlyReason}");
        var ctx = new EditContext
        {
            Override = overrideReadOnly, WasReadOnly = readOnly, System = system, PreserveApproval = preserveApproval, Note = note,
            ForceScrub = forceScrub, Operation = operation, MetadataOnly = metadataOnly, BeginJournaled = journalBegin,
        };
        if (!IsNew)
        {
            ctx.Pre = TakeSnapshot();
            // journal first: if the journal fails, no edit is left open behind the caller's back
            ctx.BeginRecord = Book.Journal.RecordTransaction(JournalKind.Begin, this, false, note, operation, append: journalBegin);
        }
        _edit = ctx;
        if (!IsNew) Book.TrackOpenEdit(this, true);
    }

    internal void StartNew(bool overrideReadOnly, TransactionOperation operation = TransactionOperation.Create) =>
        _edit = new EditContext { Override = overrideReadOnly, Operation = operation };

    /// <summary>
    /// A kernel life-cycle edit: bypasses transaction-level read-only rules without being an override and keeps the
    /// approval. Edits that cannot change split amounts do not journal a Begin record (the previous Commit record
    /// already holds the pre-image).
    /// </summary>
    internal void SystemEdit(string note, Action change, TransactionOperation operation, bool metadataOnly = false, bool journalBegin = false)
    {
        BeginEditInternal(overrideReadOnly: true, preserveApproval: true, system: true, note: note, operation: operation, metadataOnly: metadataOnly, journalBegin: journalBegin);
        try { change(); Commit(); }
        catch { if (IsEditing) Rollback(); throw; }
    }

    /// <summary>Runs <paramref name="change"/> inside BeginEdit/Commit, rolling back if it throws.</summary>
    public void Edit(Action<Transaction> change, bool overrideReadOnly = false)
    {
        BeginEdit(overrideReadOnly);
        try { change(this); Commit(); }
        catch { if (IsEditing) Rollback(); throw; }
    }

    /// <summary>
    /// Runs a <em>metadata edit</em>: a journaled, attributed commit for changes that do not alter the ledger -
    /// <see cref="Split.LotId"/>, <see cref="Split.OnlineId"/>, document references, <see cref="DueDate"/>.
    /// Unlike an ordinary edit it works on read-only transactions without counting as an override, keeps the approval,
    /// does not scrub and does not change <see cref="ModifiedBy"/>. Modules use it for lot assignment, payment
    /// application and import matching. Inside an already open edit the change simply becomes part of that edit.
    /// </summary>
    /// <param name="note">Short note stored as the journal record's Message (e.g. "lot-assign").</param>
    /// <param name="change">The change. It must not add or remove splits nor change currency, posted date, number,
    /// description, notes, closing flag, or any split's account, amount, value, memo, action or stock-split flag.</param>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when ledger content was changed (everything is rolled back).</exception>
    public void EditMetadata(string note, Action<Transaction> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (_edit is not null) { change(this); return; }
        SystemEdit(string.IsNullOrWhiteSpace(note) ? "metadata" : note, () => change(this), TransactionOperation.Metadata, metadataOnly: true);
    }

    private Snapshot TakeSnapshot()
    {
        var snap = new Snapshot
        {
            Currency = _currency, PostedDate = _postedDate, Num = _num, Description = _description, Notes = _notes, IsClosing = _isClosing, DueDate = _dueDate,
            ReadOnlyReason = ReadOnlyReason, VoidReason = VoidReason, VoidedAt = VoidedAt, VoidedBy = VoidedBy, VoidFormerNotes = VoidFormerNotes,
            ApprovedBy = ApprovedBy, ApprovedAt = ApprovedAt, ReversedBy = ReversedBy, ReversalOf = ReversalOf,
            Docs = _documentReferences.ToList(), Slots = Slots.CopyRaw(), Splits = _splits.Select(s => (s, s.Capture())).ToList(),
        };
        foreach (var (sp, st) in snap.Splits) snap.ByOwner[sp] = st;
        return snap;
    }

    private void RestoreSnapshot(Snapshot p)
    {
        _currency = p.Currency; _postedDate = p.PostedDate; _num = p.Num; _description = p.Description; _notes = p.Notes; _isClosing = p.IsClosing; _dueDate = p.DueDate;
        ReadOnlyReason = p.ReadOnlyReason; VoidReason = p.VoidReason; VoidedAt = p.VoidedAt; VoidedBy = p.VoidedBy; VoidFormerNotes = p.VoidFormerNotes;
        ApprovedBy = p.ApprovedBy; ApprovedAt = p.ApprovedAt; ReversedBy = p.ReversedBy; ReversalOf = p.ReversalOf;
        _documentReferences.Clear(); _documentReferences.AddRange(p.Docs);
        Slots.RestoreRaw(p.Slots);
        _splits.Clear();
        foreach (var (s, st) in p.Splits) { s.Restore(st); _splits.Add(s); }
    }

    // ---- committed view (state at BeginEdit while an edit of a committed transaction is open) -------------

    /// <summary>The pre-image while an edit of a committed transaction is open; null otherwise.</summary>
    internal Snapshot? CommittedSnapshot => _edit?.Pre;
    internal bool HasCommittedView => _edit?.Pre is not null;
    internal DateOnly CommittedPostedDate => _edit?.Pre?.PostedDate ?? _postedDate;
    internal bool CommittedIsClosing => _edit?.Pre?.IsClosing ?? _isClosing;
    internal string CommittedNum => _edit?.Pre?.Num ?? _num;
    internal string CommittedDescription => _edit?.Pre?.Description ?? _description;
    internal bool TryGetCommittedState(Split s, out Split.State state)
    {
        if (_edit?.Pre is { } p && p.ByOwner.TryGetValue(s, out state)) return true;
        state = default;
        return false;
    }

    private void CheckMetadataOnly(Snapshot p)
    {
        bool same = ReferenceEquals(_currency, p.Currency) && _postedDate == p.PostedDate && _num == p.Num && _description == p.Description
            && _notes == p.Notes && _isClosing == p.IsClosing && _splits.Count == p.Splits.Count;
        for (int i = 0; same && i < _splits.Count; i++)
        {
            var s = _splits[i];
            var (ps, st) = p.Splits[i];
            same = ReferenceEquals(s, ps) && ReferenceEquals(s.Account, st.Account) && s.Amount == st.Amount && s.Value == st.Value
                && s.Amount.Denominator == st.Amount.Denominator && s.Value.Denominator == st.Value.Denominator
                && s.Memo == st.Memo && s.Action == st.Action && s.IsStockSplit == st.StockSplit;
        }
        if (!same)
            throw new AccountingException(ErrorCode.InvalidState,
                "A metadata edit must not add or remove splits or change currency, date, number, description, notes, accounts, amounts, values, memos or actions. Use BeginEdit for that.");
    }

    /// <summary>
    /// Commits the outermost edit: scrubs and auto-balances (unless <see cref="Book.AutoScrub"/> is off), raises the
    /// vetoable <see cref="Book.TransactionCommitting"/>, stamps user attribution, journals the post-image, updates
    /// account balances and raises <see cref="Book.TransactionCommitted"/>. A transaction left with no splits (also
    /// when the scrub removed the last one) is deleted. When the commit fails the edit stays open.
    /// </summary>
    /// <exception cref="AccountingException">Not editing; the posted date is before the auto-read-only threshold and the edit was not opened with override; or vetoed.</exception>
    public void Commit()
    {
        RequireEditing();
        var ctx = _edit!;
        if (ctx.Level > 1) { ctx.Level--; return; }
        Book.EnsureWritable();

        if (_splits.Count > 0)
        {
            if (!ctx.Override && !ctx.System && Book.AutoReadOnlyThreshold() is { } threshold && _postedDate < threshold)
                throw new AccountingException(ErrorCode.ReadOnly, $"Posted date {Iso(_postedDate)} is before the read-only threshold {Iso(threshold)}.");
            if (ctx.MetadataOnly && ctx.Pre is not null) CheckMetadataOnly(ctx.Pre);
            else if (Book.AutoScrub || ctx.ForceScrub) Scrubber.ScrubForCommit(this);
        }

        if (_splits.Count == 0)
        {
            // emptied by the caller or by the scrub (e.g. the balancing split netted to zero): the transaction goes away
            if (IsNew) { _edit = null; IsDeleted = true; return; }
            if (ctx.MetadataOnly) CheckMetadataOnly(ctx.Pre!);
            Book.RaiseTransactionDeleting(this);                       // may veto; the edit then stays open
            _edit = null;
            Book.TrackOpenEdit(this, false);
            RestoreSnapshot(ctx.Pre!);                                 // the delete record and the account detach see the committed state
            DeleteCore(ctx.Override && ctx.WasReadOnly, "emptied");
            return;
        }

        bool wasNew = IsNew;
        var operation = wasNew && ctx.Operation == TransactionOperation.Edit ? TransactionOperation.Create : ctx.Operation;
        Book.RaiseTransactionCommitting(this, wasNew ? ChangeKind.Added : ChangeKind.Modified, operation, ctx.BeginRecord);

        var now = Book.Clock.Now;
        if (wasNew) { EnteredBy = Book.CurrentUser; EnteredAt = now; }
        if (!ctx.MetadataOnly) { ModifiedBy = Book.CurrentUser; ModifiedAt = now; }
        if (!wasNew && !ctx.PreserveApproval && ApprovedBy is not null) { ApprovedBy = null; ApprovedAt = null; }

        // update the accounts' committed split lists
        var affected = new HashSet<Account>();
        var lots = new HashSet<Guid>();
        var removedIds = new List<Guid>();
        var addedIds = new List<Guid>();
        var current = new HashSet<Split>(_splits);
        if (ctx.Pre is not null)
            foreach (var (s, st) in ctx.Pre.Splits)
            {
                bool gone = !current.Contains(s);
                if (gone) { removedIds.Add(s.Id); Book.UnindexSplit(s); }
                if (st.LotId is { } oldLot && (gone || s.LotId != oldLot || s.Amount != st.Amount || s.Value != st.Value)) lots.Add(oldLot);
                if (st.Account is not { } oldAccount) continue;
                affected.Add(oldAccount);
                if (gone || !ReferenceEquals(s.Account, oldAccount)) oldAccount.RemoveSplitInternal(s);
            }
        foreach (var s in _splits)
        {
            Split.State pre = default;
            bool existed = ctx.Pre is not null && ctx.Pre.ByOwner.TryGetValue(s, out pre);
            if (!existed) { addedIds.Add(s.Id); Book.IndexSplit(s); }
            if (s.LotId is { } lot && (!existed || pre.LotId != lot || pre.Amount != s.Amount || pre.Value != s.Value)) lots.Add(lot);
            if (s.Account is null) continue;
            affected.Add(s.Account);
            if (!existed || !ReferenceEquals(pre.Account, s.Account)) s.Account.AddSplitInternal(s);
            else s.Account.MarkUnsorted();
        }

        IsNew = false;
        _edit = null;
        if (!wasNew) Book.TrackOpenEdit(this, false);
        Book.RegisterCommitted(this, wasNew);
        Book.Journal.RecordTransaction(JournalKind.Commit, this, ctx.Override && (ctx.WasReadOnly || IsReadOnlyByPostedDate) && !ctx.System, ctx.Note, operation);
        Book.RaiseTransactionCommitted(this, wasNew ? ChangeKind.Added : ChangeKind.Modified, affected, operation, ctx.BeginRecord, removedIds, addedIds, lots);
    }

    /// <summary>Abandons the edit (all nesting levels), restoring the state at <see cref="BeginEdit"/>. A never-committed transaction is discarded.</summary>
    public void Rollback()
    {
        RequireEditing();
        var ctx = _edit!;
        _edit = null;
        if (ctx.Pre is null) { _splits.Clear(); IsDeleted = true; return; }
        Book.TrackOpenEdit(this, false);
        // every account touched by the working set or by the pre-image recomputes from the restored state
        foreach (var s in _splits) s.Account?.MarkUnsorted();
        RestoreSnapshot(ctx.Pre);
        foreach (var s in _splits) s.Account?.MarkUnsorted();
        Book.InvalidateTransactionOrder();
        if (ctx.BeginJournaled) Book.Journal.RecordTransaction(JournalKind.Rollback, this, false, ctx.Note, ctx.Operation);
    }

    /// <summary>Deletes the transaction from the book (journaled). Modules may veto through <see cref="Book.TransactionDeleting"/>.</summary>
    /// <param name="overrideReadOnly">Bypass the transaction-level read-only rules (journaled as an override).</param>
    /// <exception cref="AccountingException">Read-only and not overridden; an edit is open; or vetoed.</exception>
    public void Delete(bool overrideReadOnly = false) => DeleteInternal(overrideReadOnly, raiseDeleting: true, note: null);

    internal void DeleteInternal(bool overrideReadOnly, bool raiseDeleting, string? note)
    {
        Book.EnsureWritable();
        if (IsDeleted) return;
        if (IsEditing) throw new AccountingException(ErrorCode.InvalidState, "Commit or roll back the edit before deleting.");
        bool readOnly = IsReadOnly;
        if (readOnly && !overrideReadOnly) throw new AccountingException(ErrorCode.ReadOnly, $"Transaction is read-only: {EffectiveReadOnlyReason}");
        if (raiseDeleting) Book.RaiseTransactionDeleting(this);
        DeleteCore(readOnly, note);
    }

    private void DeleteCore(bool overrode, string? note)
    {
        var record = Book.Journal.RecordTransaction(JournalKind.Delete, this, overrode, note, TransactionOperation.Delete);
        var affected = new HashSet<Account>();
        var lots = new HashSet<Guid>();
        foreach (var s in _splits)
        {
            if (s.Account is { } a) { a.RemoveSplitInternal(s); affected.Add(a); }
            if (s.LotId is { } lot) lots.Add(lot);
            Book.UnindexSplit(s);
        }
        IsDeleted = true;
        Book.UnregisterDeleted(this);
        // deleting a reversal makes the original reversible again
        if (ReversalOf is { } originalId && Book.FindTransaction(originalId) is { } original && original.ReversedBy == Id)
        {
            if (original.IsEditing) original.ReversedBy = null;
            else original.SystemEdit("reversal deleted", () => original.ReversedBy = null, TransactionOperation.ReversalLink);
        }
        Book.RaiseTransactionDeleted(this, affected, record, _splits.Select(s => s.Id).ToList(), lots);
    }

    /// <summary>Scrubber repair: drops ReversedBy / ReversalOf links that point to transactions no longer in the book. Requires an open edit.</summary>
    internal bool ClearDanglingReversalLinks()
    {
        RequireEditing();
        bool changed = false;
        if (ReversedBy is { } rb && Book.FindTransaction(rb) is null) { ReversedBy = null; changed = true; }
        if (ReversalOf is { } ro && Book.FindTransaction(ro) is null) { ReversalOf = null; changed = true; }
        return changed;
    }

    // ---------------------------------------------------------------- splits

    /// <summary>Adds a split whose amount equals its value. The account must be denominated in the transaction currency (or null = orphan).</summary>
    public Split AddSplit(Account? account, Rational value, string memo = "")
    {
        if (account?.Commodity is { } c && !c.Equiv(_currency))
            throw new AccountingException(ErrorCode.InvalidArgument, $"Account '{account.FullName}' is in {c.Mnemonic}, not {_currency.Mnemonic}: specify amount and value.");
        return AddSplit(account, value, value, memo);
    }

    /// <summary>Adds a split with separate amount (account commodity) and value (transaction currency).</summary>
    public Split AddSplit(Account? account, Rational amount, Rational value, string memo = "", string action = "")
    {
        RequireEditing();
        var s = new Split(this, Guid.NewGuid());
        _splits.Add(s);
        try
        {
            s.Account = account;
            s.Amount = amount;
            s.Value = value;
            s.Memo = memo;
            s.Action = action;
        }
        catch { _splits.Remove(s); throw; }
        return s;
    }

    /// <summary>Removes a split from the working set.</summary>
    public bool RemoveSplit(Split split) { RequireEditing(); return _splits.Remove(split); }

    internal void RemoveSplitInternal(Split split) => _splits.Remove(split);

    /// <summary>First split posted to <paramref name="account"/>; null when none.</summary>
    public Split? FindSplit(Account account) => _splits.FirstOrDefault(s => ReferenceEquals(s.Account, account));

    // ---------------------------------------------------------------- balancing

    /// <summary>Exact sum of all split values (zero when balanced without trading accounts).</summary>
    public Rational ImbalanceValue() => _splits.Aggregate(new Rational(0, _currency.Fraction), (acc, s) => acc + s.Value);

    /// <summary>
    /// Per-commodity imbalances (used with trading accounts): once any split is in a foreign commodity or has
    /// amount ≠ value, amounts are summed per account commodity. Zero entries are omitted.
    /// </summary>
    public IReadOnlyDictionary<Commodity, Rational> Imbalances()
    {
        var map = new Dictionary<Commodity, Rational>();
        bool listMode = false;
        var valueSum = new Rational(0, _currency.Fraction);
        foreach (var s in _splits)
        {
            var c = s.Account?.Commodity ?? _currency;
            if (!listMode && (!c.Equiv(_currency) || s.Amount != s.Value))
            {
                listMode = true;
                map[_currency] = valueSum;
            }
            if (listMode) map[c] = (map.TryGetValue(c, out var v) ? v : new Rational(0, c.Fraction)) + s.Amount;
            else valueSum += s.Value;
        }
        if (!listMode && !valueSum.IsZero) map[_currency] = valueSum;
        foreach (var k in map.Where(kv => kv.Value.IsZero).Select(kv => kv.Key).ToList()) map.Remove(k);
        return map;
    }

    /// <summary>
    /// True when the transaction balances. With trading accounts enabled, ordinary splits and trading splits must
    /// each sum to zero and no per-commodity imbalance may remain.
    /// </summary>
    public bool IsBalanced
    {
        get
        {
            if (!Book.UseTradingAccounts) return ImbalanceValue().IsZero;
            Rational normal = Rational.Zero, trading = Rational.Zero;
            foreach (var s in _splits)
                if (s.Account?.Type == AccountType.Trading) trading += s.Value; else normal += s.Value;
            return normal.IsZero && trading.IsZero && Imbalances().Count == 0;
        }
    }

    /// <summary>Sum of the values this transaction posts to <paramref name="account"/>.</summary>
    public Rational GetAccountValue(Account account) =>
        _splits.Where(s => ReferenceEquals(s.Account, account)).Aggregate(new Rational(0, _currency.Fraction), (a, s) => a + s.Value);

    /// <summary>Sum of the amounts this transaction posts to <paramref name="account"/>.</summary>
    public Rational GetAccountAmount(Account account) =>
        _splits.Where(s => ReferenceEquals(s.Account, account)).Aggregate(new Rational(0, account.Scu), (a, s) => a + s.Amount);

    /// <summary>
    /// Conversion rate from the transaction currency into <paramref name="account"/>'s commodity: 1 when they are the
    /// same; else amount ÷ value of the first non-zero split in that commodity; 0 when none.
    /// </summary>
    public Rational GetConversionRate(Account account)
    {
        if (account.Commodity is null) return Rational.Zero;
        if (account.Commodity.Equiv(_currency)) return Rational.One;
        foreach (var s in _splits)
            if (s.Account?.Commodity is { } c && c.Equiv(account.Commodity) && !s.Amount.IsZero && !s.Value.IsZero)
                return s.Amount / s.Value;
        return Rational.Zero;
    }

    /// <summary>
    /// Changes the transaction currency, re-expressing every split value: splits in the new currency get
    /// value = amount; others are converted with the rate implied by such a split. Without an implied rate the
    /// values are only re-rounded to the new fraction.
    /// </summary>
    public void SetCurrency(Commodity newCurrency)
    {
        RequireEditing();
        ArgumentNullException.ThrowIfNull(newCurrency);
        Book.RequireRegistered(newCurrency, "transaction currency");
        if (newCurrency.Equiv(_currency)) return;
        var old = _currency;
        Rational rate = Rational.Zero; // new-currency units per one old-currency unit
        foreach (var s in _splits)
            if (s.Account?.Commodity is { } c && c.Equiv(newCurrency) && !s.Value.IsZero && !s.Amount.IsZero) { rate = s.Amount / s.Value; break; }
        _currency = newCurrency;
        foreach (var s in _splits)
        {
            var c = s.Account?.Commodity;
            if (c is not null && c.Equiv(newCurrency)) s.SetValueLenient(s.Amount);
            else if (rate.IsZero) s.RerollValueFraction();
            else s.SetValueLenient(s.Value * rate);
        }
    }

    // ---------------------------------------------------------------- void / reverse

    /// <summary>
    /// Voids the transaction: amounts and values become zero (remembered for <see cref="Unvoid"/>), splits get state
    /// Voided, notes become "Voided transaction" and the transaction becomes read-only.
    /// </summary>
    /// <exception cref="AccountingException">Empty reason, or the transaction is already read-only.</exception>
    public void Void(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new AccountingException(ErrorCode.InvalidArgument, "A void reason is required.");
        Book.EnsureWritable();
        if (IsEditing) throw new AccountingException(ErrorCode.InvalidState, "Commit or roll back the edit before voiding.");
        if (IsReadOnly) throw new AccountingException(ErrorCode.ReadOnly, $"Transaction is read-only: {EffectiveReadOnlyReason}");
        BeginEditInternal(overrideReadOnly: false, preserveApproval: false, system: true, note: "void: " + reason, operation: TransactionOperation.Void);
        try
        {
            VoidFormerNotes = _notes;
            _notes = VoidedNotes;
            VoidReason = reason; VoidedAt = Book.Clock.Now; VoidedBy = Book.CurrentUser;
            foreach (var s in _splits) s.VoidInternal();
            ReadOnlyReason = VoidedReadOnlyReason;
            Commit();
        }
        catch { if (IsEditing) Rollback(); throw; }
    }

    /// <summary>Reverses <see cref="Void"/>: restores notes, amounts and values; splits become not-reconciled. No-op when not voided.</summary>
    /// <param name="overrideReadOnly">
    /// Required when the posted date is before the auto-read-only threshold: un-voiding changes the balances of that
    /// locked period. The commit is then journaled as an override.
    /// </param>
    /// <exception cref="AccountingException"><see cref="ErrorCode.ReadOnly"/> when posted in the locked period and not overridden.</exception>
    public void Unvoid(bool overrideReadOnly = false)
    {
        if (!IsVoided) return;
        Book.EnsureWritable();
        if (IsEditing) throw new AccountingException(ErrorCode.InvalidState, "Commit or roll back the edit before unvoiding.");
        bool locked = IsReadOnlyByPostedDate;
        if (locked && !overrideReadOnly)
            throw new AccountingException(ErrorCode.ReadOnly, $"Posted date {Iso(_postedDate)} is before the read-only threshold; un-voiding needs an explicit override.");
        // a locked-period unvoid is an ordinary override edit (so the journal flags it); otherwise a system edit
        BeginEditInternal(overrideReadOnly: true, preserveApproval: false, system: !locked, note: "unvoid", operation: TransactionOperation.Unvoid);
        try
        {
            _notes = VoidFormerNotes;
            VoidFormerNotes = null; VoidReason = null; VoidedAt = null; VoidedBy = null;
            foreach (var s in _splits) s.UnvoidInternal();
            ReadOnlyReason = null;
            Commit();
        }
        catch { if (IsEditing) Rollback(); throw; }
    }

    /// <summary>
    /// Creates and commits a reversing transaction: a copy with every amount and value negated, all splits
    /// not-reconciled, writable even if this one is read-only. The two are linked through
    /// <see cref="ReversedBy"/> / <see cref="ReversalOf"/>. Lot ids, online ids and <em>slots</em> (of the transaction
    /// and of its splits) are not copied: a module that wants its links on the reversal copies them in a
    /// <see cref="Book.TransactionCommitted"/> handler for <see cref="TransactionOperation.Reverse"/>.
    /// Deleting the reversal clears the link, after which the transaction can be reversed again.
    /// </summary>
    /// <param name="postedDate">Posting date of the reversal (default: same date as the original).</param>
    /// <exception cref="AccountingException">Already reversed, voided, or currently being edited.</exception>
    public Transaction Reverse(DateOnly? postedDate = null)
    {
        Book.EnsureWritable();
        if (IsEditing || IsNew || IsDeleted) throw new AccountingException(ErrorCode.InvalidState, "Only a committed transaction that is not being edited can be reversed.");
        if (ReversedBy is { } existing && Book.FindTransaction(existing) is not null)
            throw new AccountingException(ErrorCode.InvalidState, "The transaction has already been reversed.");
        if (IsVoided) throw new AccountingException(ErrorCode.InvalidState, "A voided transaction cannot be reversed.");
        var r = Book.NewTransaction(_currency, postedDate ?? _postedDate, _description);
        r._edit!.Operation = TransactionOperation.Reverse;
        r._num = _num; r._notes = _notes; r._isClosing = _isClosing; r._dueDate = _dueDate;
        r._documentReferences.AddRange(_documentReferences);
        r.ReversalOf = Id;
        foreach (var s in _splits)
        {
            var n = new Split(r, Guid.NewGuid());
            n.Restore(s.Capture() with
            {
                Amount = s.Amount.Negate(), Value = s.Value.Negate(), Reconcile = ReconcileState.NotReconciled, ReconciledDate = null,
                LotId = null, OnlineId = null, FormerAmount = null, FormerValue = null, Slots = new Dictionary<string, string>(),
            });
            r._splits.Add(n);
        }
        try { r.Commit(); }
        catch { if (r.IsEditing) r.Rollback(); throw; }
        SystemEdit("reversed", () => ReversedBy = r.Id, TransactionOperation.ReversalLink);
        return r;
    }

    // ---------------------------------------------------------------- loading plumbing

    internal Split LoadSplit(Guid id, Split.State state)
    {
        var s = new Split(this, id);
        s.Restore(state);
        _splits.Add(s);
        Book.IndexSplit(s);
        return s;
    }

    internal void LoadFields(DateOnly posted, string num, string description, string? notes, bool closing, DateOnly? due, IEnumerable<string>? docs,
        string? readOnlyReason, string? voidReason, DateTimeOffset? voidedAt, string? voidedBy, string? voidFormerNotes, Guid? reversedBy, Guid? reversalOf)
    {
        _postedDate = posted; _num = num; _description = description; _notes = notes; _isClosing = closing; _dueDate = due;
        if (docs is not null) _documentReferences.AddRange(docs);
        ReadOnlyReason = readOnlyReason; VoidReason = voidReason; VoidedAt = voidedAt; VoidedBy = voidedBy; VoidFormerNotes = voidFormerNotes;
        ReversedBy = reversedBy; ReversalOf = reversalOf;
        IsNew = false;
    }

    internal DateOnly? DueDateRaw => _dueDate;
    internal void SetCurrencyRaw(Commodity c) => _currency = c;

    /// <inheritdoc/>
    public override string ToString() => $"{Iso(_postedDate)} {_description}";
}
