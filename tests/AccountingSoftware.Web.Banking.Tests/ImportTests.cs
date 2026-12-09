using AccountingSoftware.Web.Banking.Pages;

namespace AccountingSoftware.Web.Banking.Tests;

public class ImportTests : BankingTest
{
    private const string OfficeSupplies = "Expenses:Office Supplies";
    private const string Parking = "Expenses:Auto:Parking";
    private const string Meals = "Expenses:Travel and Entertainment:Meals";

    /// <summary>The demo's financial year: the year of the December that is still open on the checking account.</summary>
    private int Fy() => Read(book => book.Accounts.Single(a => a.FullName == Checking).Splits
        .Where(s => s.OnlineId is { } id && id.StartsWith("FEE-", StringComparison.Ordinal)).Max(s => s.Transaction.PostedDate.Year));

    private (DateOnly Date, Rational Amount, Guid SplitId) OpenCheckingLine(string description)
    {
        int fy = Fy();
        return Read(book =>
        {
            var s = book.Accounts.Single(a => a.FullName == Checking).Splits
                .Single(x => x.Transaction.Description == description && x.Transaction.PostedDate.Year == fy && x.Transaction.PostedDate.Month == 12);
            return (s.Transaction.PostedDate, s.Amount, s.Id);
        });
    }

    private int Count(string description) => Read(book => book.Transactions.Count(t => t.Description == description));

    private static string Ofx(int fy) => $@"OFXHEADER:100
DATA:OFXSGML
VERSION:102
SECURITY:NONE
ENCODING:USASCII
CHARSET:1252
COMPRESSION:NONE
OLDFILEUID:NONE
NEWFILEUID:NONE

<OFX>
<SIGNONMSGSRSV1><SONRS><STATUS><CODE>0<SEVERITY>INFO</STATUS><DTSERVER>{fy + 1}0105120000<LANGUAGE>ENG<FI><ORG>Harbor Bank<FID>1234</FI></SONRS></SIGNONMSGSRSV1>
<BANKMSGSRSV1><STMTTRNRS><TRNUID>1<STATUS><CODE>0<SEVERITY>INFO</STATUS>
<STMTRS><CURDEF>USD
<BANKACCTFROM><BANKID>021000021<ACCTID>000123456<ACCTTYPE>CHECKING</BANKACCTFROM>
<BANKTRANLIST><DTSTART>{fy}1201<DTEND>{fy}1231
<STMTTRN><TRNTYPE>FEE<DTPOSTED>{fy}1231<TRNAMT>-12.50<FITID>FEE-{fy}12<NAME>ACCOUNT FEE</STMTTRN>
<STMTTRN><TRNTYPE>CHECK<DTPOSTED>{fy}1223<TRNAMT>-292.95<FITID>CHK-1091<CHECKNUM>1091<NAME>CHECK 1091</STMTTRN>
<STMTTRN><TRNTYPE>DEBIT<DTPOSTED>{fy}1228<TRNAMT>-45.20<FITID>POS-77001<NAME>COFFEE ROASTERS<MEMO>Card purchase</STMTTRN>
</BANKTRANLIST>
<LEDGERBAL><BALAMT>-72090.85<DTASOF>{fy}1231</LEDGERBAL>
</STMTRS></STMTTRNRS></BANKMSGSRSV1>
</OFX>";

    private const string StatementAccount = "Account for statement 021000021 000123456";

    // ------------------------------------------------------------------ OFX

    [Fact]
    public void An_ofx_statement_is_assigned_reviewed_and_imported_with_a_cleared_match_and_a_known_duplicate()
    {
        LoadDemoCompany(user: "clerk");
        int fy = Fy();
        var cheque = OpenCheckingLine("Paperclip Office Supply");
        Assert.Equal(Rational.Parse("-292.95"), cheque.Amount);
        int transactions = Read(book => book.Transactions.Count);
        Rational checking = Read(book => book.Accounts.Single(a => a.FullName == Checking).Balance);
        RenderPage<Import>();

        Upload("december.ofx", Ofx(fy));

        AssertNoErrors();
        AssertText("File: december.ofx");
        AssertText("OFX/QFX statement");
        AssertText("Financial institution: Harbor Bank");
        AssertText($"Bank checking 021000021 000123456 USD 3 {fy}-12-01 to {fy}-12-31 -72,090.85 on {fy}-12-31 not assigned");
        Assert.False(IsEnabled("Continue to review"));         // no account yet

        PickAccount(StatementAccount, Checking);
        AssertNoText("not assigned");
        Assert.True(IsEnabled("Continue to review"));
        Click("Continue to review");

        // the fee was imported before (same bank id): recognised and dropped; the cheque matches; the purchase is new
        AssertText("Review: december.ofx");
        AssertText("To add 1 new transactions");
        AssertText("To clear 1 matched and marked cleared");
        AssertText("1 previously imported transaction(s) were recognised by their bank id and left out.");
        AssertText("1 transaction(s) to add have no destination account yet");
        var rows = TableRows("Review: december.ofx");
        Assert.Equal(2, rows.Count);
        Assert.Equal($"{fy}-12-23", rows[0][0]);
        Assert.Equal("1091", rows[0][1]);
        Assert.Equal("-292.95", rows[0][4]);
        Assert.Equal("Clear", ValueOf("Action for CHECK 1091"));
        Assert.Contains($"High (10) {fy}-12-23 Paperclip Office Supply", rows[0][6]);
        Assert.Equal("Add", ValueOf("Action for COFFEE ROASTERS"));
        Assert.Equal("no match", rows[1][6]);
        Assert.Equal("none (imbalance)", rows[1][7]);
        Assert.Equal(transactions, Read(book => book.Transactions.Count));     // nothing written by reviewing

        // give the new purchase its other side
        ClickInRow("COFFEE ROASTERS", "Edit");
        AssertDialog("Review imported transaction");
        AssertText("The matcher found no existing transaction that resembles this one.");
        PickAccount("Destination account", Meals);
        Click("Done");
        AssertNoDialog();
        Assert.Equal(Meals, TableRows("Review: december.ofx")[1][7]);
        AssertNoText("have no destination account yet");

        Click("Import 2 transaction(s)");

        AssertSuccess("The transactions were imported. Remember to save the book.");
        AssertText("Import finished");
        AssertText("1 added, 1 cleared, 0 updated, 0 skipped, 0 failed.");
        AssertText("1 previously imported transaction(s) were left out.");
        Read(book =>
        {
            var account = book.Accounts.Single(a => a.FullName == Checking);
            Assert.Equal(transactions + 1, book.Transactions.Count);
            Assert.Equal(checking - Rational.Parse("45.20"), account.Balance);
            var added = book.Transactions.Single(t => t.Description == "COFFEE ROASTERS");
            Assert.Equal(new DateOnly(fy, 12, 28), added.PostedDate);
            Assert.Equal(2, added.Splits.Count);
            var own = added.Splits.Single(s => s.Account == account);
            Assert.Equal(Rational.Parse("-45.20"), own.Amount);
            Assert.Equal("POS-77001", own.OnlineId);
            Assert.Equal(ReconcileState.Cleared, own.ReconcileState);
            Assert.Equal(Meals, added.Splits.Single(s => s.Account != account).Account!.FullName);
            var matched = account.Splits.Single(s => s.Id == cheque.SplitId);
            Assert.Equal(ReconcileState.Cleared, matched.ReconcileState);
            Assert.Equal("CHK-1091", matched.OnlineId);
            Assert.Equal("Paperclip Office Supply", matched.Transaction.Description);    // cleared, not rewritten
            Assert.Single(account.Splits, s => s.OnlineId == $"FEE-{fy}12");
            return 0;
        });

        Click("Continue");

        AssertText("OFX import finished");
        AssertText($"{Checking}: the statement shows a ledger balance of -72,090.85 on {fy}-12-31.");

        // the imported lines are waiting in the reconcile window, already ticked because the bank confirmed them
        Click("Reconcile " + Checking);
        Page<ReconcileWindow>();
        Click("Start reconciling");
        Assert.Contains(FindAll(".bk-rec-table tbody tr.bk-marked"), r => r.TextContent.Contains("COFFEE ROASTERS"));
        Assert.Contains(FindAll(".bk-rec-table tbody tr.bk-marked"), r => r.TextContent.Contains("Paperclip Office Supply") && r.TextContent.Contains("292.95"));
        AssertNoErrors();
    }

    [Fact]
    public void Importing_the_same_ofx_file_again_remembers_the_account_and_finds_nothing_new()
    {
        LoadDemoCompany(user: "clerk");
        int fy = Fy();
        RenderPage<Import>();
        Upload("december.ofx", Ofx(fy));
        PickAccount(StatementAccount, Checking);
        Click("Continue to review");
        Click("Import 2 transaction(s)");
        Click("Continue");
        int transactions = Read(book => book.Transactions.Count);

        Click("Import another file");
        AssertText("Choose a file");
        Upload("december-again.ofx", Ofx(fy));

        AssertText("remembered");
        Assert.Equal(Checking, ValueOf(StatementAccount));
        Click("Continue to review");
        AssertText("3 previously imported transaction(s) were recognised by their bank id and left out.");
        AssertText("There is nothing to review: every transaction of the file was already imported.");
        Assert.False(IsEnabled("Import 0 transaction(s)"));
        Assert.Equal(transactions, Read(book => book.Transactions.Count));
        AssertNoErrors();
    }

    [Fact]
    public void An_ofx_statement_can_get_a_new_account()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Import>();
        Upload("december.ofx", Ofx(Fy()));

        Click("New account");
        AssertDialog("New account for the statement");
        Fill("Account name", "");
        Click("Create and assign");
        Assert.Equal("Enter a name for the account.", FieldError("Account name"));
        Fill("Account name", "Harbor Bank Checking");
        PickAccount("Parent account", "Assets:Current Assets");
        Click("Create and assign");

        AssertNoDialog();
        AssertSuccess("Account 'Harbor Bank Checking' created.");
        Assert.Equal("Assets:Current Assets:Harbor Bank Checking", ValueOf(StatementAccount));
        Assert.Equal(AccountType.Bank, Read(book => book.Accounts.Single(a => a.FullName == "Assets:Current Assets:Harbor Bank Checking").Type));

        Click("Continue to review");
        AssertText("To add 3 new transactions");                // nothing known in the new account
        Click("Import 3 transaction(s)");
        AssertText("3 added, 0 cleared, 0 updated, 0 skipped, 0 failed.");
        Assert.Equal(Rational.Parse("-350.65"), Read(book => book.Accounts.Single(a => a.Name == "Harbor Bank Checking").Balance));
        AssertNoErrorPanel();
    }

    // ------------------------------------------------------------------ CSV

    [Fact]
    public void A_csv_file_is_detected_mapped_reviewed_and_imported()
    {
        LoadDemoCompany(user: "clerk");
        int fy = Fy();
        var payroll = OpenCheckingLine("Payroll");
        int transactions = Read(book => book.Transactions.Count);
        Rational checking = Read(book => book.Accounts.Single(a => a.FullName == Checking).Balance);
        RenderPage<Import>();

        Upload("bank.csv", $"Date,Description,Amount\n{Iso(payroll.Date)},Payroll,{Plain2(payroll.Amount)}\n{fy}-12-27,Parking garage,-18.00\n{fy}-12-28,Refund Paperclip,25.50\n{fy}-12-29,Bank test line,-1.00\n");

        AssertText("CSV / delimited text");
        AssertText("Detected: comma-separated, 3 column(s), one header line, dates year month day, decimal point.");
        Assert.Equal("Date", ValueOf("Content of column 1"));
        Assert.Equal("Description", ValueOf("Content of column 2"));
        Assert.Equal("Amount", ValueOf("Content of column 3"));
        AssertText("5 line(s), 1 skipped, 0 with errors.");
        AssertText("The file cannot be imported yet");
        AssertText("Please select an account column or set a base account.");
        Assert.False(IsEnabled("Continue to review"));

        PickAccount("Account to import into", Checking);
        AssertNoText("The file cannot be imported yet");
        Click("Continue to review");

        AssertText("Review: bank.csv");
        AssertText("To add 3 new transactions");
        AssertText("To clear 1 matched and marked cleared");
        Assert.Equal("Clear", ValueOf("Action for Payroll"));  // the duplicate of an existing entry is matched, not added
        var rows = TableRows("Review: bank.csv");
        Assert.Equal(4, rows.Count);
        Assert.Contains($"{Iso(payroll.Date)} Payroll", rows[0][6]);

        // one line is left out, one gets its other side, one goes to the imbalance account
        SelectOption("Action for Bank test line", "Skip");
        AssertText("To skip 1 left out");
        ClickInRow("Parking garage", "Edit");
        PickAccount("Destination account", Parking);
        Click("Done");
        AssertText("1 transaction(s) to add have no destination account yet");

        Click("Import 3 transaction(s)");

        AssertText("2 added, 1 cleared, 0 updated, 1 skipped, 0 failed.");
        Read(book =>
        {
            var account = book.Accounts.Single(a => a.FullName == Checking);
            Assert.Equal(transactions + 2, book.Transactions.Count);
            Assert.Equal(checking + Rational.Parse("7.50"), account.Balance);
            Assert.Single(book.Transactions, t => t.Description == "Payroll" && t.PostedDate == payroll.Date);
            Assert.Equal(ReconcileState.Cleared, account.Splits.Single(s => s.Id == payroll.SplitId).ReconcileState);
            var parking = book.Transactions.Single(t => t.Description == "Parking garage");
            Assert.Equal(new DateOnly(fy, 12, 27), parking.PostedDate);
            Assert.Equal(Rational.Parse("18"), parking.Splits.Single(s => s.Account!.FullName == Parking).Amount);
            var refund = book.Transactions.Single(t => t.Description == "Refund Paperclip");
            Assert.Equal(Rational.Parse("25.50"), refund.Splits.Single(s => s.Account == account).Amount);
            Assert.DoesNotContain(book.Transactions, t => t.Description == "Bank test line");
            return 0;
        });
        // the result replaces the action selectors
        Assert.False(HasField("Action for Payroll"));
        Assert.Equal(4, TableRows("Review: bank.csv").Count);

        Click("Continue");
        AssertText("Import finished");
        Click("Import another file");
        AssertText("Choose a file");
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_matched_csv_line_can_be_imported_as_new_instead()
    {
        LoadDemoCompany(user: "clerk");
        var payroll = OpenCheckingLine("Payroll");
        RenderPage<Import>();
        Upload("bank.csv", $"Date,Description,Amount\n{Iso(payroll.Date)},Payroll,{Plain2(payroll.Amount)}\n");
        PickAccount("Account to import into", Checking);
        Click("Continue to review");

        ClickInRow("Payroll", "Edit");
        AssertText("Possible matches in " + Checking);
        Check("No match");
        Click("Done");
        Assert.Equal("Add", ValueOf("Action for Payroll"));
        AssertText("To add 1 new transactions");
        AssertText("To clear 0 matched");

        // and back again through the row's selector: the best match is taken
        SelectOption("Action for Payroll", "Clear");
        AssertText("To clear 1 matched");
        SelectOption("Action for Payroll", "Add");
        Click("Import 1 transaction(s)");

        AssertText("1 added, 0 cleared, 0 updated, 0 skipped, 0 failed.");
        Assert.Equal(2, Read(book => book.Transactions.Count(t => t.Description == "Payroll" && t.PostedDate == payroll.Date)));
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_semicolon_file_with_decimal_commas_is_imported_after_mapping_its_columns()
    {
        LoadDemoCompany(user: "clerk");
        int fy = Fy();
        RenderPage<Import>();
        Fill("Format", "CSV / delimited text");
        Upload("umsatz.txt", $"27.12.{fy};x1;Parkhaus;-1.018,50\n28.12.{fy};x2;Erstattung;25,50\n");

        // whatever was detected, the user can set everything
        Fill("Date format", "day-month-year");
        Fill("Number format", "1.234,56 (decimal comma)");
        Fill("Header lines to skip", "0");
        SelectOption("Content of column 1", "Date");
        SelectOption("Content of column 2", "Number");
        SelectOption("Content of column 3", "Description");
        SelectOption("Content of column 4", "Amount");
        PickAccount("Account to import into", Checking);
        AssertText("2 line(s), 0 skipped, 0 with errors.");
        Click("Continue to review");
        Click("Import 2 transaction(s)");

        AssertText("2 added, 0 cleared, 0 updated, 0 skipped, 0 failed.");
        Read(book =>
        {
            var t = book.Transactions.Single(x => x.Description == "Parkhaus");
            Assert.Equal(new DateOnly(fy, 12, 27), t.PostedDate);
            Assert.Equal("x1", t.Num);
            Assert.Equal(Rational.Parse("-1018.50"), t.Splits.Single(s => s.Account!.FullName == Checking).Amount);
            return 0;
        });
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_csv_line_with_a_bad_date_blocks_the_import_until_it_is_skipped()
    {
        LoadDemoCompany(user: "clerk");
        int fy = Fy();
        RenderPage<Import>();
        Upload("bank.csv", $"Date,Description,Amount\n{fy}-12-27,Good line,-18.00\n{fy}-13-45,Bad line,-1.00\n");
        PickAccount("Account to import into", Checking);

        AssertText("3 line(s), 1 skipped, 1 with errors.");
        Assert.False(IsEnabled("Continue to review"));
        Assert.Single(FindAll("table.bk-preview tr.bk-bad"));

        Check("Skip lines with errors");
        Assert.True(IsEnabled("Continue to review"));
        Click("Continue to review");
        Assert.Single(TableRows("Review: bank.csv"));
        Click("Import 1 transaction(s)");
        Assert.Equal(1, Count("Good line"));
        Assert.Equal(0, Count("Bad line"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_csv_preset_is_saved_and_loaded_for_the_next_file()
    {
        LoadDemoCompany(user: "clerk");
        int fy = Fy();
        RenderPage<Import>();
        Upload("bank.csv", $"{fy}-12-27|Line one|-18.00\n");
        Fill("Header lines to skip", "0");
        SelectOption("Content of column 1", "Date");
        SelectOption("Content of column 2", "Description");
        SelectOption("Content of column 3", "Amount (negated)");
        PickAccount("Account to import into", Checking);

        Click("Save preset");
        AssertInlineError("Enter a name for the preset.");
        Fill("Save current settings as", "My bank");
        Click("Save preset");
        AssertToast("Preset 'My bank' saved.", ToastLevel.Success);
        Assert.Contains(OptionsOf("Preset"), o => o.Contains("My bank"));

        Click("Choose another file");
        Upload("bank2.csv", $"{fy}-12-28|Line two|-20.00\n");
        Fill("Preset", "My bank");
        Click("Load preset");

        Assert.Equal("AmountNeg", ValueOf("Content of column 3"));       // "Amount (negated)"
        Assert.Equal(Checking, ValueOf("Account to import into"));
        Click("Continue to review");
        Click("Import 1 transaction(s)");
        Assert.Equal(Rational.Parse("20"), Read(book => book.Transactions.Single(t => t.Description == "Line two").Splits.Single(s => s.Account!.FullName == Checking).Amount));
        AssertNoErrorPanel();
    }

    // ------------------------------------------------------------------ QIF

    private static string Qif(int fy, DateOnly payrollDate, Rational payrollAmount) =>
        $"!Account\nNChecking Account\nTBank\n^\n!Type:Bank\nD{payrollDate.Month}/{payrollDate.Day}/{fy}\nT{Plain2(payrollAmount)}\nPPayroll\nLSalaries\n^\n" +
        $"D12/27/{fy}\nT-18.00\nN2001\nPParking garage\nLAuto:Parking\n^\nD12/28/{fy}\nT25.50\nPRefund Paperclip\nLOffice Supplies\n^\n";

    [Fact]
    public void A_qif_file_is_mapped_previewed_with_its_duplicate_and_imported()
    {
        LoadDemoCompany(user: "clerk");
        int fy = Fy();
        var payroll = OpenCheckingLine("Payroll");
        int transactions = Read(book => book.Transactions.Count);
        int accounts = Read(book => book.Accounts.Count());
        Rational checking = Read(book => book.Accounts.Single(a => a.FullName == Checking).Balance);
        RenderPage<Import>();

        Upload("old-program.qif", Qif(fy, payroll.Date, payroll.Amount));

        AssertText("QIF file");
        AssertText("Transactions 3");
        AssertText("Detected: dates month-day-year, numbers 1,234.56 (decimal point).");
        Assert.Equal("old-program", ValueOf("Account when the file names none"));
        Fill("Equity account for opening balances", "");
        Click("Next: accounts and categories");
        Assert.Equal("Enter the equity account path.", FieldError("Equity account for opening balances"));
        Fill("Equity account for opening balances", "Equity:Opening Balances");
        Click("Next: accounts and categories");

        // the file's account is found by name; categories are proposed as expense accounts
        Assert.Equal(Checking, ValueOf("Account path for Checking Account"));
        Assert.Equal(Parking, ValueOf("Account path for category Auto:Parking"));
        Assert.Equal(OfficeSupplies, ValueOf("Account path for category Office Supplies"));
        Assert.Equal("Expenses:Salaries", ValueOf("Account path for category Salaries"));
        Assert.EndsWith("will be created", string.Join(" ", TableRows("QIF categories and their book accounts").Single(r => r[0] == "Salaries")));
        Fill("Account path for category Salaries", "Expenses:Payroll Expenses");
        Assert.EndsWith("existing account", string.Join(" ", TableRows("QIF categories and their book accounts").Single(r => r[0] == "Salaries")));
        Click("Next: preview");

        AssertText("Transactions to import 2 of 3 in the file, in USD");
        AssertText("Accounts to create 0");
        AssertText("Possible duplicates 1");
        var rows = TableRows("Transactions of the file");
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { Iso(payroll.Date), "", "Payroll", Checking, "Expenses:Payroll Expenses", Money2(payroll.Amount) }, rows[0].Skip(1).Take(6));
        Assert.Contains("possible duplicate", rows[0][7]);
        Assert.Contains($"{Iso(payroll.Date)} Payroll", rows[0][7]);
        Assert.False(Field("Import Payroll").HasAttribute("checked"));
        Assert.True(Field("Import Parking garage").HasAttribute("checked"));
        Assert.Equal(transactions, Read(book => book.Transactions.Count));

        Click("Import");

        AssertSuccess("The QIF file was imported. Remember to save the book.");
        AssertText("QIF import finished");
        AssertText("2 transaction(s) imported, 1 left out.");
        AssertText("0 account(s) and 0 security(ies) created, 0 price(s) added.");
        Read(book =>
        {
            var account = book.Accounts.Single(a => a.FullName == Checking);
            Assert.Equal(transactions + 2, book.Transactions.Count);
            Assert.Equal(accounts, book.Accounts.Count());
            Assert.Equal(checking + Rational.Parse("7.50"), account.Balance);
            Assert.Single(book.Transactions, t => t.Description == "Payroll" && t.PostedDate == payroll.Date);
            var parking = book.Transactions.Single(t => t.Description == "Parking garage");
            Assert.Equal(new DateOnly(fy, 12, 27), parking.PostedDate);
            Assert.Equal("2001", parking.Num);
            Assert.Equal(Rational.Parse("-18"), parking.Splits.Single(s => s.Account == account).Amount);
            Assert.Equal(Rational.Parse("18"), parking.Splits.Single(s => s.Account!.FullName == Parking).Amount);
            var refund = book.Transactions.Single(t => t.Description == "Refund Paperclip");
            Assert.Equal(Rational.Parse("-25.50"), refund.Splits.Single(s => s.Account!.FullName == OfficeSupplies).Amount);
            return 0;
        });
        Click("Import another file");
        AssertText("Choose a file");
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_qif_duplicate_is_imported_when_the_user_ticks_it_and_new_categories_become_accounts()
    {
        LoadDemoCompany(user: "clerk");
        int fy = Fy();
        var payroll = OpenCheckingLine("Payroll");
        RenderPage<Import>();
        Upload("old-program.qif", Qif(fy, payroll.Date, payroll.Amount));
        Click("Next: accounts and categories");
        Click("Next: preview");
        AssertText("Accounts to create 1");
        AssertText("Expenses:Salaries (Expense, USD)");

        Check("Import Payroll");
        Check("Import Refund Paperclip", false);
        Click("Import");

        AssertText("2 transaction(s) imported, 1 left out.");
        AssertText("1 account(s) and 0 security(ies) created");
        Assert.Equal(2, Read(book => book.Transactions.Count(t => t.Description == "Payroll" && t.PostedDate == payroll.Date)));
        Assert.Equal(-payroll.Amount, Read(book => book.Accounts.Single(a => a.FullName == "Expenses:Salaries").Balance));
        Assert.Equal(0, Count("Refund Paperclip"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void Qif_mappings_survive_going_back_and_the_buttons_set_all_rows()
    {
        LoadDemoCompany(user: "clerk");
        int fy = Fy();
        var payroll = OpenCheckingLine("Payroll");
        RenderPage<Import>();
        Upload("old-program.qif", Qif(fy, payroll.Date, payroll.Amount));
        Click("Next: accounts and categories");
        Fill("Account path for category Salaries", "Expenses:Payroll Expenses");
        Click("Back");
        Click("Next: accounts and categories");
        Assert.Equal("Expenses:Payroll Expenses", ValueOf("Account path for category Salaries"));

        Fill("Account path for category Auto:Parking", "");
        Click("Next: preview");
        AssertInlineError("Enter an account path for 'Auto:Parking'.");
        Fill("Account path for category Auto:Parking", Parking);
        Click("Next: preview");

        Click("Import all");
        AssertText("Transactions to import 3 of 3");
        Assert.True(Field("Import Payroll").HasAttribute("checked"));
        Click("Leave out possible duplicates");
        AssertText("Transactions to import 2 of 3");
        Assert.False(Field("Import Payroll").HasAttribute("checked"));
        AssertNoErrorPanel();
    }

    // ------------------------------------------------------------------ wizard

    [Fact]
    public void Unreadable_and_empty_files_are_refused_with_a_message()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Import>();
        long version = Host.Version;

        Upload("empty.csv", "");
        AssertInlineError("The file is empty.");
        AssertText("Choose a file");

        Fill("Format", "OFX / QFX");
        Upload("notes.ofx", "this is not a statement");
        Assert.False(IsEnabled("Continue to review"));
        Assert.True(Text.Contains("No statements found") || Text.Contains("could not be read as OFX"), Text);
        Click("Choose another file");
        AssertText("Choose a file");
        Assert.Equal(version, Host.Version);
        AssertNoErrorPanel();
    }

    [Fact]
    public void Matcher_settings_are_validated_and_applied()
    {
        LoadDemoCompany(user: "clerk");
        var payroll = OpenCheckingLine("Payroll");
        string csv = $"Date,Description,Amount\n{Iso(payroll.Date)},Payroll,{Plain2(payroll.Amount)}\n";
        RenderPage<Import>();

        Fill("Clear at or above score", "2");
        Upload("bank.csv", csv);
        AssertText("Correct the matcher settings, then choose the file again.");
        Assert.Equal("The clear score must be above the add score, and the no-match days above the likely-match days.", FieldError("Clear at or above score"));

        // with a clear threshold nothing reaches, the line is proposed as new although a match is shown
        Fill("Clear at or above score", "20");
        Fill("Add at or below score", "19");
        Upload("bank.csv", csv);
        PickAccount("Account to import into", Checking);
        Click("Continue to review");
        Assert.Equal("Add", ValueOf("Action for Payroll"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void An_auditor_can_preview_a_file_but_not_import_it()
    {
        LoadDemoCompany(user: "auditor");
        var payroll = OpenCheckingLine("Payroll");
        RenderPage<Import>();
        long version = Host.Version;
        AssertText("You can preview a file but not import it.");
        Upload("bank.csv", $"Date,Description,Amount\n{Iso(payroll.Date)},Something new,-5.00\n");
        PickAccount("Account to import into", Checking);
        Click("Continue to review");

        Assert.False(IsEnabled("Import 1 transaction(s)"));
        Assert.Equal(version, Host.Version);
        AssertNoErrorPanel();
    }
}
