using AccountingSoftware.Reconciliation;
using AccountingSoftware.Web.Ledger.Pages;
using TransactionPage = AccountingSoftware.Web.Ledger.Pages.Transaction;

namespace AccountingSoftware.Web.Ledger.Tests;

/// <summary>Approval (four eyes) and the protection of read-only transactions with its override.</summary>
public class ApprovalAndReadOnlyTests : LedgerTest
{
    private const string OverrideBox = "Override the read-only protection";

    private T Txn<T>(Guid id, Func<Core.Transaction, T> read) => Read(b => read(b.FindTransaction(id)!));

    // ---------------------------------------------------------------- approval

    [Fact]
    public void An_approver_approves_a_transaction_entered_by_a_bookkeeper()
    {
        LoadDemoCompany(user: "manager");
        var id = Post("Toner cartridge", OfficeSupplies, Checking, 60m, user: "clerk");
        RenderPageWith<TransactionPage>(new { Id = id });
        AssertText("Not approved");

        Click("Approve");

        AssertSuccess("Transaction approved.");
        Assert.Equal("manager", Txn(id, t => t.ApprovedBy));
        Assert.NotNull(Txn(id, t => t.ApprovedAt));
        AssertText("manager,");                                      // "Approval: manager, <time>"
        Assert.False(HasButton("Approve"));
        Assert.True(IsEnabled("Clear approval"));

        ClearToasts();
        Click("Clear approval");
        AssertSuccess("Approval cleared.");
        Assert.Null(Txn(id, t => t.ApprovedBy));
        Assert.True(IsEnabled("Approve"));
    }

    [Fact]
    public void A_bookkeeper_cannot_approve()
    {
        LoadDemoCompany(user: "clerk");
        var id = Post("Toner cartridge", OfficeSupplies, Checking, 60m, user: "cashier");
        RenderPageWith<TransactionPage>(new { Id = id });

        Assert.False(IsEnabled("Approve"));
        Assert.True(HasButton("Only an approver or administrator can approve"));   // the button's tooltip says why
        Assert.Null(Txn(id, t => t.ApprovedBy));
        AssertNoErrors();
    }

    [Fact]
    public void An_approver_cannot_approve_a_transaction_he_entered_himself()
    {
        LoadDemoCompany(user: "manager");
        RenderPageWith<Register>(new { AccountId = AccountId(Checking) });
        Fill("Date", Today);
        Fill("Description", "Entered by the manager");
        Fill("Transfer", OfficeSupplies);
        Fill("Withdrawal", "2500");
        Click("Enter transaction");
        AssertSuccess("Transaction entered.");
        var id = Read(b => b.Transactions.Single(t => t.Description == "Entered by the manager").Id);
        Assert.Equal("manager", Txn(id, t => t.EnteredBy));
        ClearToasts();

        Navigate("/ledger/transactions/" + id);
        Click("Approve");

        AssertInlineError("entered this transaction yourself");
        Assert.Contains(ErrorToasts, m => m.Contains("another approver"));
        Assert.Null(Txn(id, t => t.ApprovedBy));
        AssertText("Not approved");
        Assert.True(HasButton("Approve"));
        AssertNoErrorPanel();

        // another approver can
        SignIn("controller");
        ClearToasts();
        Click("Approve");
        AssertToast("Transaction approved.", ToastLevel.Success);
        Assert.Equal("controller", Txn(id, t => t.ApprovedBy));
        Assert.Empty(InlineErrors);
    }

    [Fact]
    public void Approving_the_selected_register_row_follows_the_same_rule()
    {
        LoadDemoCompany(user: "manager");
        var own = Post("Entered by the manager", OfficeSupplies, Checking, 10m, user: "manager");
        var other = Post("Entered by the clerk", OfficeSupplies, Checking, 20m, user: "clerk");
        RenderPageWith<Register>(new { AccountId = AccountId(Checking) });
        Assert.False(IsEnabled("Approve"));

        ClickRow("Entered by the manager");
        Click("Approve");
        AssertInlineError("entered this transaction yourself");
        Assert.Null(Txn(own, t => t.ApprovedBy));

        ClearToasts();
        ClickRow("Entered by the clerk");
        Click("Approve");
        AssertToast("Transaction approved.", ToastLevel.Success);
        Assert.Equal("manager", Txn(other, t => t.ApprovedBy));
        var row = Assert.Single(TableRows("Register of " + Checking), r => r[2] == "Entered by the clerk");
        Assert.Contains("Approved", row[8]);
        Assert.False(IsEnabled("Approve"));                          // the selected row is approved now
        Assert.Empty(InlineErrors);                                  // the refusal of the other row is no longer shown
        AssertNoErrorPanel();
    }

    [Fact]
    public void Editing_an_approved_transaction_clears_its_approval()
    {
        LoadDemoCompany(user: "clerk");
        var id = Post("Toner cartridge", OfficeSupplies, Checking, 60m, user: "clerk");
        ExecuteElsewhere(b => b.FindTransaction(id)!.Approve(), "manager");
        RenderPageWith<TransactionPage>(new { Id = id });
        AssertNoText("Not approved");

        Click("Edit");
        Fill("Split 1 debit", "61");
        Fill("Split 2 credit", "61");
        Click("Save changes");

        AssertSuccess("Transaction saved.");
        Assert.Null(Txn(id, t => t.ApprovedBy));
        AssertText("Not approved");
    }

    // ---------------------------------------------------------------- read-only: closed period

    /// <summary>A transaction of the closed year without reconciled splits and without a business document behind it.</summary>
    private Guid ClosedPeriodTransaction() => Read(b =>
    {
        var locked = PeriodLock.GetLockDate(b)!.Value;
        return b.Transactions.Where(t => t.PostedDate <= locked && !t.IsVoided && !t.IsClosing && t.ReadOnlyReason is null
                && t.Splits.Count == 2 && t.Splits.All(s => s.ReconcileState == ReconcileState.NotReconciled && s.Account is not null)
                && !t.Slots.Contains(WellKnownSlots.BusinessTransactionType))
            .OrderBy(t => t.PostedDate).ThenBy(t => t.Description).First().Id;
    });

    [Fact]
    public void A_transaction_of_the_closed_period_is_read_only_and_a_bookkeeper_cannot_change_it()
    {
        LoadDemoCompany(user: "clerk");
        var id = ClosedPeriodTransaction();
        var locked = Read(b => PeriodLock.GetLockDate(b)!.Value);
        string description = Txn(id, t => t.Description);
        RenderPageWith<TransactionPage>(new { Id = id });

        AssertText("Read-only: The accounting period is closed through " + Iso(locked));
        Assert.True(Field(OverrideBox).HasAttribute("disabled"));
        AssertText("Only an approver or administrator can override. Signed in as Carl Clerk (Bookkeeper).");

        Click("Edit");
        AssertText("This transaction is read-only");
        Fill("Description", "Changed in the closed year");
        Click("Save changes");

        AssertInlineError("Read-only");
        Assert.DoesNotContain(Toasts, t => t.Level == ToastLevel.Success);
        Assert.Equal(description, Txn(id, t => t.Description));
        Assert.True(Field(OverrideBox).HasAttribute("disabled"));

        // deleting is refused as well
        Click("Cancel");
        Click("Delete");
        Click("Delete", nth: 1);
        Assert.NotEmpty(InlineErrors);
        Assert.True(Read(b => b.FindTransaction(id) is not null));
        AssertNoErrorPanel();
    }

    [Fact]
    public void An_approver_changes_a_closed_period_transaction_with_the_override_and_a_reason()
    {
        LoadDemoCompany(user: "manager");
        var id = ClosedPeriodTransaction();
        var locked = Read(b => PeriodLock.GetLockDate(b)!.Value);
        string description = Txn(id, t => t.Description);
        RenderPageWith<TransactionPage>(new { Id = id });

        Click("Edit");
        Fill("Description", description + " (corrected)");
        Click("Save changes");
        AssertInlineError("Read-only");                              // not without the override
        Assert.Equal(description, Txn(id, t => t.Description));

        Check(OverrideBox);
        Click("Save changes");
        AssertInlineError("Enter the reason for the override.");     // and not without a reason
        Assert.Equal(description, Txn(id, t => t.Description));

        Fill("Reason for the override", "Typing error found by the auditor");
        ClearToasts();
        Click("Save changes");

        AssertSuccess("Transaction saved.");
        Assert.Equal(description + " (corrected)", Txn(id, t => t.Description));
        Assert.Equal("manager", Txn(id, t => t.ModifiedBy));
        AssertText(description + " (corrected)");
        Assert.True(Read(b => b.Journal.Entries.Any(e => e.Category == "reconciliation.period.lock-override" && e.User == "manager"
            && (e.Message ?? "").Contains("Typing error found by the auditor"))));
        Assert.Equal(locked, Read(b => PeriodLock.GetLockDate(b)));   // the lock itself stays
    }

    [Fact]
    public void A_new_transaction_dated_in_the_closed_period_needs_the_override()
    {
        LoadDemoCompany(user: "manager");
        var locked = Read(b => PeriodLock.GetLockDate(b)!.Value);
        int count = TransactionCount;
        RenderPageWith<Register>(new { AccountId = AccountId(Checking) });

        Fill("Date", locked);
        Fill("Description", "Late entry for the closed year");
        Fill("Transfer", OfficeSupplies);
        Fill("Withdrawal", "15");
        Click("Enter transaction");

        AssertInlineError("The accounting period is closed through " + Iso(locked));
        Assert.Equal(count, TransactionCount);

        Check(OverrideBox);
        Fill("Reason for the override", "Invoice arrived late");
        ClearToasts();
        Click("Enter transaction");

        AssertSuccess("Transaction entered.");
        Assert.Equal(locked, Read(b => b.Transactions.Single(t => t.Description == "Late entry for the closed year").PostedDate));
    }

    // ---------------------------------------------------------------- read-only: old transactions

    private Guid OldTransaction()
    {
        var id = Post("Old courier bill", OfficeSupplies, Checking, 33m, date: Today.AddDays(-90));
        ExecuteElsewhere(b => b.AutoReadOnlyDays = 30);
        Assert.True(Txn(id, t => t.IsReadOnly));
        return id;
    }

    [Fact]
    public void An_old_transaction_is_read_only_when_the_book_protects_old_entries()
    {
        LoadDemoCompany(user: "clerk");
        var id = OldTransaction();
        RenderPageWith<TransactionPage>(new { Id = id });

        AssertText("Read-only");
        Click("Edit");
        AssertText("This transaction is read-only");
        Fill("Split 1 debit", "34");
        Fill("Split 2 credit", "34");
        Click("Save changes");

        AssertInlineError("Read-only");
        Assert.Equal(33m, Txn(id, t => t.Splits.Single(s => s.Value.IsPositive).Value.ToDecimal()));
        Assert.DoesNotContain(Toasts, t => t.Level == ToastLevel.Success);
        Assert.True(Field(OverrideBox).HasAttribute("disabled"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void An_approver_overrides_the_protection_of_an_old_transaction_and_the_journal_records_it()
    {
        LoadDemoCompany(user: "controller");
        var id = OldTransaction();
        decimal checking = Balance(Checking);
        RenderPageWith<TransactionPage>(new { Id = id });

        Click("Edit");
        Fill("Split 1 debit", "34");
        Fill("Split 2 credit", "34");
        Click("Save changes");
        AssertInlineError("Read-only");
        Assert.Equal(checking, Balance(Checking));

        Check(OverrideBox);
        Fill("Reason for the override", "Bill was 34.00");
        ClearToasts();
        Click("Save changes");

        AssertSuccess("Transaction saved.");
        Assert.Equal(34m, Txn(id, t => t.Splits.Single(s => s.Value.IsPositive).Value.ToDecimal()));
        Assert.Equal(checking - 1m, Balance(Checking));
        Assert.True(Read(b => b.Journal.ForTransaction(id).Any(e => e.OverrodeReadOnly && e.User == "controller")));

        // the history flags the override
        Click("History");
        Assert.Contains(TableRows("Transaction history"), r => r[2] == "controller" && r[8] == "Override");
        AssertNoErrors();
    }

    [Fact]
    public void An_old_transaction_is_deleted_only_with_the_override()
    {
        LoadDemoCompany(user: "manager");
        var id = OldTransaction();
        RenderPageWith<TransactionPage>(new { Id = id });

        Click("Delete");
        Click("Delete", nth: 1);
        AssertInlineError("Read-only");
        Assert.True(Read(b => b.FindTransaction(id) is not null));

        Check(OverrideBox);                                          // the question stays open after a refusal
        Click("Delete", nth: 1);
        AssertInlineError("Enter the reason for the override.");
        Assert.True(Read(b => b.FindTransaction(id) is not null));

        Fill("Reason for the override", "Duplicate of another bill");
        ClearToasts();
        Click("Delete", nth: 1);

        AssertToast("Transaction deleted.", ToastLevel.Success);
        Assert.True(Read(b => b.FindTransaction(id) is null));
        AssertUrl("/ledger/journal");
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_transaction_marked_read_only_is_protected_until_the_mark_is_cleared()
    {
        LoadDemoCompany(user: "manager");
        var id = Post("Toner cartridge", OfficeSupplies, Checking, 60m, user: "clerk");
        RenderPageWith<TransactionPage>(new { Id = id });

        Click("Mark read-only");
        Click("Mark read-only", nth: 1);
        AssertInlineError("Enter a reason.");
        Fill("Reason (required)", "Audited");
        Click("Mark read-only", nth: 1);

        AssertSuccess("Transaction marked read-only.");
        Assert.Equal("Audited", Txn(id, t => t.ReadOnlyReason));
        AssertText("Read-only: Audited");

        SignIn("clerk");
        Click("Void");
        Fill("Reason (required)", "try");
        Click("Void", nth: 1);
        AssertInlineError("Read-only");
        Assert.False(Txn(id, t => t.IsVoided));

        SignIn("manager");
        ClearToasts();
        Click("Clear read-only");
        AssertToast("Read-only flag cleared.", ToastLevel.Success);
        Assert.Null(Txn(id, t => t.ReadOnlyReason));
        AssertNoErrorPanel();
    }
}
