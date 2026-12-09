using AccountingSoftware.Web.Ledger.Pages;
using TransactionPage = AccountingSoftware.Web.Ledger.Pages.Transaction;

namespace AccountingSoftware.Web.Ledger.Tests;

/// <summary>Life cycle of one transaction: edit, duplicate, reverse, void / unvoid, delete, document references.</summary>
public class TransactionActionsTests : LedgerTest
{
    private Guid _id;

    /// <summary>Demo company plus one fresh transaction of today (60.00 Office Supplies from Checking, entered by clerk).</summary>
    private void OpenOwnTransaction(string user = "clerk")
    {
        LoadDemoCompany(user: user);
        _id = Post("Toner cartridge", OfficeSupplies, Checking, 60m);
        RenderPageWith<TransactionPage>(new { Id = _id });
    }

    private T OfTxn<T>(Func<Core.Transaction, T> read) => Read(b => read(b.FindTransaction(_id)!));

    [Fact]
    public void The_transaction_page_shows_details_splits_and_status()
    {
        OpenOwnTransaction();

        AssertText("Toner cartridge");
        AssertText("Not approved");
        var splits = TableRows("Splits");
        Assert.Equal(2, splits.Count);
        Assert.Contains(splits, r => r[0] == OfficeSupplies && r[4] == "60.00" && r[5] == "");
        Assert.Contains(splits, r => r[0] == Checking && r[4] == "" && r[5] == "60.00");
        AssertNoErrors();
    }

    [Fact]
    public void Editing_a_transaction_changes_its_amounts_and_description()
    {
        OpenOwnTransaction();
        decimal checking = Balance(Checking);

        Click("Edit");
        Assert.Equal("Toner cartridge", ValueOf("Description"));
        Fill("Description", "Toner cartridges (2)");
        Fill("Split 1 debit", "120");
        Fill("Split 2 credit", "120");
        Click("Save changes");

        AssertSuccess("Transaction saved.");
        Assert.Equal("Toner cartridges (2)", OfTxn(t => t.Description));
        Assert.Equal(checking - 60m, Balance(Checking));
        AssertText("Toner cartridges (2)");                          // back on the details
        Assert.Contains(TableRows("Splits"), r => r[0] == Checking && r[5] == "120.00");
        Assert.True(HasButton("Edit"));
    }

    [Fact]
    public void Cancelling_an_edit_keeps_the_transaction()
    {
        OpenOwnTransaction();

        Click("Edit");
        Fill("Description", "Should not be saved");
        Click("Cancel");

        Assert.Equal("Toner cartridge", OfTxn(t => t.Description));
        AssertText("Toner cartridge");
        AssertNoText("Should not be saved");
        AssertNoErrors();
    }

    [Fact]
    public void Duplicating_creates_a_copy_on_the_chosen_date_and_opens_it()
    {
        OpenOwnTransaction();
        int count = TransactionCount;
        var date = Today.AddDays(-3);

        Click("Duplicate");
        AssertText("Duplicate transaction");
        Fill("Date of the copy", date);
        Fill("Number", "COPY-1");
        Click("Create copy");

        AssertSuccess("Transaction duplicated.");
        Assert.Equal(count + 1, TransactionCount);
        var copy = Read(b =>
        {
            var t = b.Transactions.Single(x => x.Num == "COPY-1");
            return (t.Id, t.PostedDate, t.Description, t.EnteredBy, Splits: t.Splits.Select(s => (s.Account!.FullName, s.Value.ToDecimal())).OrderBy(x => x.Item2).ToList());
        });
        Assert.NotEqual(_id, copy.Id);
        Assert.Equal((date, "Toner cartridge", "clerk"), (copy.PostedDate, copy.Description, copy.EnteredBy));
        Assert.Equal(new[] { (Checking, -60m), (OfficeSupplies, 60m) }, copy.Splits);
        AssertUrl("/ledger/transactions/" + copy.Id);                // the copy is shown
        AssertText("COPY-1");
        AssertText(Iso(date));
    }

    [Fact]
    public void Reversing_creates_the_opposite_entry_and_links_both()
    {
        OpenOwnTransaction();
        decimal checkingBefore = Balance(Checking);

        Click("Reverse");
        AssertText("Add reversing transaction");
        Fill("Date of the reversal", Today);
        Click("Create reversal");

        AssertSuccess("Reversing transaction created.");
        var reversal = OfTxn(t => t.ReversedBy);
        Assert.NotNull(reversal);
        Assert.Equal(checkingBefore + 60m, Balance(Checking));
        var splits = Read(b => b.FindTransaction(reversal!.Value)!.Splits.Select(s => (s.Account!.FullName, s.Value.ToDecimal())).OrderBy(x => x.Item2).ToList());
        Assert.Equal(new[] { (OfficeSupplies, -60m), (Checking, 60m) }, splits);
        Assert.Equal(_id, Read(b => b.FindTransaction(reversal!.Value)!.ReversalOf));
        AssertUrl("/ledger/transactions/" + reversal);
        AssertText("Reversal of");

        // the original now names its reversal and cannot be reversed again
        Navigate("/ledger/transactions/" + _id);
        AssertText("Reversed by");
        Assert.False(IsEnabled("Reverse"));
        AssertNoErrors();
    }

    [Fact]
    public void Voiding_needs_a_reason()
    {
        OpenOwnTransaction();

        Click("Void");
        AssertText("Void transaction");
        Click("Void", nth: 1);                                       // the confirming button of the void box

        AssertInlineError("Enter the reason for voiding.");
        Assert.False(OfTxn(t => t.IsVoided));
        Assert.Empty(Toasts);
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_voided_transaction_keeps_zero_amounts_and_can_be_restored()
    {
        OpenOwnTransaction();
        decimal withTxn = Balance(Checking);

        Click("Void");
        Fill("Reason (required)", "Entered twice");
        Click("Void", nth: 1);

        AssertSuccess("Transaction voided.");
        var voided = OfTxn(t => (t.IsVoided, t.VoidReason, t.VoidedBy, t.IsReadOnly));
        Assert.Equal((true, "Entered twice", "clerk", true), voided);
        Assert.Equal(withTxn + 60m, Balance(Checking));
        AssertText("Voided by clerk");
        AssertText("Entered twice");
        Assert.False(IsEnabled("Edit"));
        Assert.False(IsEnabled("Reverse"));
        Assert.DoesNotContain(FindAll("button"), b => Norm(b.TextContent) == "Void");
        Assert.True(IsEnabled("Unvoid"));

        ClearToasts();
        Click("Unvoid");

        AssertSuccess("Transaction restored.");
        Assert.False(OfTxn(t => t.IsVoided));
        Assert.Equal(withTxn, Balance(Checking));
        AssertNoText("Voided by");
        Assert.True(IsEnabled("Edit"));
        Assert.Contains(TableRows("Splits"), r => r[0] == Checking && r[5] == "60.00");
    }

    [Fact]
    public void Deleting_asks_first_and_then_removes_the_transaction()
    {
        OpenOwnTransaction();
        decimal withTxn = Balance(Checking);
        int count = TransactionCount;

        Click("Delete");
        Assert.True(Exists("[role=alertdialog][aria-label='Delete transaction']"));
        Assert.Equal(count, TransactionCount);                       // only asked so far
        Click("Cancel");
        Assert.False(Exists("[role=alertdialog]"));
        Assert.Equal(count, TransactionCount);

        Click("Delete");
        Click("Delete", nth: 1);

        AssertSuccess("Transaction deleted.");
        Assert.Equal(count - 1, TransactionCount);
        Assert.True(Read(b => b.FindTransaction(_id) is null));
        Assert.Equal(withTxn + 60m, Balance(Checking));
        AssertUrl("/ledger/journal");                                // the page of a deleted transaction is left
        Page<Journal>();
    }

    [Fact]
    public void A_transaction_deleted_elsewhere_is_reported_as_not_found()
    {
        OpenOwnTransaction();

        ExecuteElsewhere(b => b.FindTransaction(_id)!.Delete());

        AssertText("Transaction not found");
        AssertNoErrors();
    }

    [Fact]
    public void Document_references_are_added_and_removed_without_touching_the_approval()
    {
        OpenOwnTransaction();
        ExecuteElsewhere(b => b.FindTransaction(_id)!.Approve(), "manager");

        Fill("New document reference", "invoices/toner-4711.pdf");
        Click("Add reference");

        AssertSuccess("Document reference added.");
        Assert.Equal(new[] { "invoices/toner-4711.pdf" }, OfTxn(t => t.DocumentReferences.ToArray()));
        Assert.Equal("manager", OfTxn(t => t.ApprovedBy));
        Assert.Equal("", ValueOf("New document reference"));
        AssertText("invoices/toner-4711.pdf");

        Fill("New document reference", "invoices/toner-4711.pdf");
        Click("Add reference");
        AssertInlineError("This document reference is already attached.");

        Click("Remove reference invoices/toner-4711.pdf");
        Assert.Empty(OfTxn(t => t.DocumentReferences.ToArray()));
        Assert.Equal("manager", OfTxn(t => t.ApprovedBy));
        AssertNoErrorPanel();
    }

    [Fact]
    public void The_history_lists_every_change_with_its_user()
    {
        OpenOwnTransaction();
        ExecuteElsewhere(b => b.FindTransaction(_id)!.Approve(), "manager");

        Click("History");

        var history = TableRows("Transaction history");
        Assert.Contains(history, r => r[2] == "clerk" && r[4] == "Create");
        Assert.Contains(history, r => r[2] == "manager" && r[4] == "Approve");
        Click("Open in the transaction journal");
        AssertUrl("/ledger/trail?txn=" + _id);
        Page<Trail>();
        AssertNoErrors();
    }

    [Fact]
    public void An_auditor_sees_the_transaction_with_every_action_disabled()
    {
        OpenOwnTransaction(user: "auditor");

        foreach (var action in new[] { "Edit", "Duplicate", "Reverse", "Void", "Approve", "Mark read-only", "Delete" })
            Assert.False(IsEnabled(action), action);
        Assert.False(HasField("New document reference"));
        Assert.True(IsEnabled("History"));
        AssertNoErrors();
    }

    // ---------------------------------------------------------------- the same actions from a register

    private const string Table = "Register of " + Checking;

    private void OpenRegisterWithOwnTransaction()
    {
        LoadDemoCompany(user: "clerk");
        _id = Post("Toner cartridge", OfficeSupplies, Checking, 60m);
        RenderPageWith<Register>(new { AccountId = AccountId(Checking) });
    }

    [Fact]
    public void A_register_row_is_selected_and_voided_and_unvoided_through_the_dialog()
    {
        OpenRegisterWithOwnTransaction();
        decimal withTxn = Balance(Checking);
        Assert.False(IsEnabled("Void"));                             // nothing selected yet

        ClickRow("Toner cartridge");
        AssertText("Selected: " + Iso(Today) + " Toner cartridge");
        Click("Void");
        AssertDialog("Transaction");
        Fill("Reason (required)", "Wrong vendor");
        Click("Void", nth: 1);

        AssertSuccess("Transaction voided.");
        Assert.True(OfTxn(t => t.IsVoided));
        Click("Close dialog");
        AssertNoDialog();
        Assert.Equal(withTxn + 60m, TileAmount("Ending balance"));
        var row = Assert.Single(TableRows(Table), r => r[2] == "Toner cartridge");
        Assert.Contains("Void", row[8]);
        Assert.False(IsEnabled("Void"));                             // a voided row cannot be voided again
        Assert.False(IsEnabled("Edit"));

        Click("Open");
        AssertDialog("Transaction");
        Click("Unvoid");
        Assert.False(OfTxn(t => t.IsVoided));
        Click("Close dialog");
        Assert.Equal(withTxn, TileAmount("Ending balance"));
        AssertNoErrors();
    }

    [Fact]
    public void Deleting_from_the_register_closes_the_dialog_and_removes_the_row()
    {
        OpenRegisterWithOwnTransaction();
        decimal withTxn = Balance(Checking);

        ClickRow("Toner cartridge");
        Click("Delete");
        AssertDialog("Transaction");
        Click("Delete", nth: 1);

        AssertNoDialog();
        AssertSuccess("Transaction deleted.");
        Assert.True(Read(b => b.FindTransaction(_id) is null));
        Assert.DoesNotContain(TableRows(Table), r => r[2] == "Toner cartridge");
        Assert.Equal(withTxn + 60m, TileAmount("Ending balance"));
        AssertText("Select a row");                                  // the selection is gone with the row
        Assert.False(IsEnabled("Open"));
    }

    [Fact]
    public void Duplicating_from_the_register_shows_the_copy_in_the_dialog()
    {
        OpenRegisterWithOwnTransaction();
        decimal withTxn = Balance(Checking);

        ClickRow("Toner cartridge");
        Click("Duplicate");
        AssertDialog("Transaction");
        Fill("Date of the copy", Today);
        Fill("Number", "COPY-2");
        Click("Create copy");

        AssertSuccess("Transaction duplicated.");
        AssertDialog("Transaction");
        AssertText("COPY-2");
        Click("Close dialog");
        Assert.Equal(withTxn - 60m, TileAmount("Ending balance"));
        Assert.Equal(2, TableRows(Table).Count(r => r[2] == "Toner cartridge"));
    }

    [Fact]
    public void Editing_from_the_register_changes_the_running_balance()
    {
        OpenRegisterWithOwnTransaction();
        decimal withTxn = Balance(Checking);

        ClickRow("Toner cartridge");
        Click("Edit");
        AssertDialog("Transaction");
        Fill("Split 1 debit", "90");
        Fill("Split 2 credit", "90");
        Click("Save changes");

        AssertSuccess("Transaction saved.");
        Click("Close dialog");
        Assert.Equal(withTxn - 30m, TileAmount("Ending balance"));
        var row = Assert.Single(TableRows(Table), r => r[2] == "Toner cartridge");
        Assert.Equal("90.00", row[6]);
        Assert.Equal(withTxn - 30m, Amount(row[7]));
    }

    [Fact]
    public void The_reconcile_column_toggles_a_split_between_not_reconciled_and_cleared()
    {
        OpenRegisterWithOwnTransaction();
        decimal cleared = Read(b => b.FindAccountByFullName(Checking)!.GetBalance(new BalanceQuery { Kind = BalanceKind.Cleared }).ToDecimal());
        Assert.Equal(cleared, TileAmount("Cleared"));

        ClickInRow("Toner cartridge", "Reconcile state: Not reconciled. Change");

        Assert.Equal(ReconcileState.Cleared, OfTxn(t => t.Splits.Single(s => s.Account!.FullName == Checking).ReconcileState));
        Assert.Equal(cleared - 60m, TileAmount("Cleared"));
        ClickInRow("Toner cartridge", "Reconcile state: Cleared. Change");
        Assert.Equal(ReconcileState.NotReconciled, OfTxn(t => t.Splits.Single(s => s.Account!.FullName == Checking).ReconcileState));
        Assert.Equal(cleared, TileAmount("Cleared"));
        AssertNoErrors();
    }
}
