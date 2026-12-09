using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling;

/// <summary>
/// Entry point of the Scheduling module (recurrences, scheduled transactions, budgets). The host and tests call
/// <see cref="Register"/> once at start-up; the services call it too, so forgetting is harmless.
/// </summary>
public static class SchedulingModule
{
    private static readonly object Gate = new();
    private static bool _registered;

    /// <summary>Module name.</summary>
    public const string Name = "Scheduling";

    /// <summary>Module name used for the kernel module initializer.</summary>
    public const string ModuleKey = "sched";

    /// <summary>Discriminator of <see cref="ScheduledTransaction"/> in the book file.</summary>
    public const string ScheduledTransactionDiscriminator = "sched.sx";

    /// <summary>Discriminator of <see cref="Budget"/> in the book file.</summary>
    public const string BudgetDiscriminator = "sched.budget";

    /// <summary>Book slot holding the id of the default budget.</summary>
    public const string DefaultBudgetSlot = "sched.defaultBudget";

    /// <summary>
    /// Transaction slot holding the occurrence date (ISO) a generated transaction was created for. The id of the
    /// scheduled transaction is in <see cref="WellKnownSlots.ScheduledTransactionId"/>.
    /// </summary>
    public const string InstanceDateSlot = "sched.instanceDate";

    /// <summary>Name of the predefined formula variable holding the instance number.</summary>
    public const string InstanceVariable = "i";

    /// <summary>
    /// Registers the module's entity types and its book initializer (idempotent). The initializer keeps module data
    /// consistent with the chart of accounts: deleting an account that a scheduled-transaction template posts to is
    /// vetoed; budget amounts of a deleted account are removed; when accounts are merged, template splits and budget
    /// amounts move to the surviving account.
    /// </summary>
    public static void Register()
    {
        if (_registered) return;
        lock (Gate)
        {
            if (_registered) return;
            BookSerializer.RegisterModule<ScheduledTransaction>(ScheduledTransactionDiscriminator);
            BookSerializer.RegisterModule<Budget>(BudgetDiscriminator);
            BookSerializer.RegisterModuleInitializer(ModuleKey, Attach);
            _registered = true;
        }
    }

    private static void Attach(Book book)
    {
        book.AccountDeleting += (_, e) =>
        {
            if (e.MergedInto is not null) return;
            var users = book.Collection<ScheduledTransaction>().Where(s => s.ReferencesAccount(e.Account.Id)).Select(s => s.Name).ToList();
            if (users.Count > 0)
                e.Veto($"Account '{e.Account.FullName}' is used by scheduled transaction(s): {string.Join(", ", users)}.");
        };

        book.AccountChanged += (_, e) =>
        {
            if (e.Kind != ChangeKind.Removed) return;
            try
            {
                var id = e.Account.Id;
                if (e.MergedInto is { } target)
                {
                    var sxes = book.Collection<ScheduledTransaction>();
                    foreach (var sx in sxes)
                    {
                        if (!sx.ReferencesAccount(id)) continue;
                        foreach (var split in sx.Templates.SelectMany(t => t.Splits))
                            if (split.AccountId == id) split.AccountId = target.Id;
                        sxes.Update(sx);
                    }
                }
                var budgets = book.Collection<Budget>();
                foreach (var budget in budgets)
                {
                    bool changed = e.MergedInto is { } into ? budget.MoveAccount(id, into.Id) : budget.RemoveAccount(id);
                    if (changed) budgets.Update(budget);
                }
            }
            catch (AccountingException)
            {
                // event handlers must not throw (e.g. a read-only book); the data is repaired lazily on next use
            }
        };
    }
}
