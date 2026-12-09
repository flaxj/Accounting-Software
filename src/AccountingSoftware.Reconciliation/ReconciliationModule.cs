using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation;

/// <summary>
/// Entry point of the Reconciliation module: registers the module's persisted entity types and its per-book
/// event handlers (period lock, upkeep of history and loans when accounts are removed or merged).
/// Call <see cref="Register"/> once at start-up (it is idempotent); the module's tests call it too.
/// </summary>
public static class ReconciliationModule
{
    /// <summary>Module name.</summary>
    public const string Name = "Reconciliation";

    /// <summary>Discriminator of <see cref="ReconcileHistoryEntry"/>.</summary>
    public const string HistoryDiscriminator = "reconciliation.history";
    /// <summary>Discriminator of <see cref="Loan"/>.</summary>
    public const string LoanDiscriminator = "reconciliation.loan";
    /// <summary>Discriminator of <see cref="PeriodCloseRecord"/>.</summary>
    public const string PeriodCloseDiscriminator = "reconciliation.periodclose";

    /// <summary>Slot keys written by this module (besides the reconcile keys in <see cref="WellKnownSlots"/>).</summary>
    public static class Slots
    {
        /// <summary>Account slot (bool): open the interest transfer automatically when a reconciliation starts.</summary>
        public const string AutoInterest = WellKnownSlots.ReconcileAutoInterest;
        /// <summary>Book slot: <see cref="ReconcilePreferences"/>.</summary>
        public const string Preferences = "reconciliation.preferences";
        /// <summary>Book slot: user variables of the expression parser (name -> rational).</summary>
        public const string ExpressionVariables = "reconciliation.expr.variables";
        /// <summary>Book slot: <see cref="FiscalYearEnd"/>.</summary>
        public const string FiscalYearEnd = "reconciliation.fiscalYearEnd";
        /// <summary>Book slot (date): transactions posted on or before this date are locked by a period close.</summary>
        public const string PeriodLockDate = "reconciliation.period.lockDate";
        /// <summary>Account slot: saved <see cref="RegisterOptions"/> of the account's register.</summary>
        public const string RegisterOptions = "reconciliation.register.options";
    }

    private static readonly object Gate = new();
    private static bool _registered;

    /// <summary>Registers entity types and the per-book initializer. Safe to call any number of times.</summary>
    public static void Register()
    {
        lock (Gate)
        {
            if (_registered) return;
            BookSerializer.RegisterModule<ReconcileHistoryEntry>(HistoryDiscriminator);
            BookSerializer.RegisterModule<Loan>(LoanDiscriminator);
            BookSerializer.RegisterModule<PeriodCloseRecord>(PeriodCloseDiscriminator);
            BookSerializer.RegisterModuleInitializer("reconciliation", Attach);
            _registered = true;
        }
    }

    private static void Attach(Book book)
    {
        book.TransactionCommitting += (_, e) => PeriodLock.OnCommitting(book, e);
        book.TransactionDeleting += (_, e) => PeriodLock.OnDeleting(book, e);
        book.AccountChanged += (_, e) =>
        {
            if (e.Kind != ChangeKind.Removed) return;
            try { OnAccountRemoved(book, e.Account.Id, e.MergedInto?.Id); }
            catch (AccountingException) { /* handlers must not throw */ }
        };
    }

    private static void OnAccountRemoved(Book book, Guid removed, Guid? mergedInto)
    {
        if (BookSerializer.IsRegistered(typeof(ReconcileHistoryEntry)))
        {
            var history = book.Collection<ReconcileHistoryEntry>();
            foreach (var h in history.Where(h => h.AccountId == removed).ToList())
            {
                if (mergedInto is { } target) { h.AccountId = target; history.Update(h); }
                else history.Remove(h.Id);
            }
        }
        if (BookSerializer.IsRegistered(typeof(Loan)))
        {
            var loans = book.Collection<Loan>();
            foreach (var loan in loans.ToList())
                if (loan.RepointAccount(removed, mergedInto)) loans.Update(loan);
        }
    }
}
