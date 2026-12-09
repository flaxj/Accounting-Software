using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport.Tests;

public class OfxTests
{
    private const string Sgml = """
        OFXHEADER:100
        DATA:OFXSGML
        VERSION:102
        SECURITY:NONE
        ENCODING:USASCII
        CHARSET:1252
        COMPRESSION:NONE
        OLDFILEUID:NONE
        NEWFILEUID:NONE

        <OFX>
        <SIGNONMSGSRSV1>
        <SONRS>
        <STATUS><CODE>0<SEVERITY>INFO</STATUS>
        <DTSERVER>20260610120000
        <LANGUAGE>ENG
        <FI><ORG>First Bank<FID>4711</FI>
        </SONRS>
        </SIGNONMSGSRSV1>
        <BANKMSGSRSV1>
        <STMTTRNRS>
        <TRNUID>1
        <STATUS><CODE>0<SEVERITY>INFO</STATUS>
        <STMTRS>
        <CURDEF>USD
        <BANKACCTFROM>
        <BANKID>123456789
        <ACCTID>000111222
        <ACCTTYPE>CHECKING
        </BANKACCTFROM>
        <BANKTRANLIST>
        <DTSTART>20260601
        <DTEND>20260610
        <STMTTRN>
        <TRNTYPE>DEBIT
        <DTPOSTED>20260602120000[-5:EST]
        <DTAVAIL>20260603
        <TRNAMT>-45.10
        <FITID>2026060201
        <NAME>SUPERMARKET &amp; CO
        <MEMO>Card 1234
        </STMTTRN>
        <STMTTRN>
        <TRNTYPE>CHECK
        <DTPOSTED>20260603
        <TRNAMT>-200.00
        <FITID>2026060301
        <CHECKNUM>1001
        <MEMO>
        <SIC>5411
        </STMTTRN>
        <STMTTRN>
        <TRNTYPE>DIRECTDEP
        <DTPOSTED>20260605
        <TRNAMT>2500,00
        <FITID>2026060501
        <REFNUM>null
        <PAYEE><NAME>Employer Inc<CITY>Springfield</PAYEE>
        <MEMO>June salary
        </STMTTRN>
        <STMTTRN>
        <TRNTYPE>OTHER
        <DTPOSTED>20260606
        <FITID>2026060601
        <NAME>No amount
        </STMTTRN>
        </BANKTRANLIST>
        <LEDGERBAL>
        <BALAMT>2254.90
        <DTASOF>20260610
        </LEDGERBAL>
        <AVAILBAL><BALAMT>2200.00<DTASOF>20260610</AVAILBAL>
        </STMTRS>
        </STMTTRNRS>
        </BANKMSGSRSV1>
        </OFX>
        """;

    private const string Xml = """
        <?xml version="1.0" encoding="UTF-8" standalone="no"?>
        <?OFX OFXHEADER="200" VERSION="211" SECURITY="NONE" OLDFILEUID="NONE" NEWFILEUID="NONE"?>
        <OFX>
          <SIGNONMSGSRSV1><SONRS><STATUS><CODE>0</CODE><SEVERITY>INFO</SEVERITY></STATUS><DTSERVER>20260610</DTSERVER><LANGUAGE>ENG</LANGUAGE></SONRS></SIGNONMSGSRSV1>
          <CREDITCARDMSGSRSV1>
            <CCSTMTTRNRS>
              <TRNUID>2</TRNUID>
              <CCSTMTRS>
                <CURDEF>USD</CURDEF>
                <CCACCTFROM><ACCTID>4111000011112222</ACCTID></CCACCTFROM>
                <BANKTRANLIST>
                  <DTSTART>20260601</DTSTART><DTEND>20260610</DTEND>
                  <STMTTRN>
                    <TRNTYPE>DEBIT</TRNTYPE><DTPOSTED>20260604080000.000[0:GMT]</DTPOSTED><TRNAMT>-19.99</TRNAMT>
                    <FITID>CC-1</FITID><NAME>Caf&#233; M&#252;ller</NAME><MEMO></MEMO>
                  </STMTTRN>
                  <STMTTRN>
                    <TRNTYPE>CREDIT</TRNTYPE><DTUSER>20260607</DTUSER><TRNAMT>100.00</TRNAMT>
                    <FITID>CC-2</FITID><MEMO>Payment received</MEMO><REFNUM>R-77</REFNUM>
                  </STMTTRN>
                </BANKTRANLIST>
                <LEDGERBAL><BALAMT>-319.99</BALAMT><DTASOF>20260610</DTASOF></LEDGERBAL>
              </CCSTMTRS>
            </CCSTMTTRNRS>
          </CREDITCARDMSGSRSV1>
        </OFX>
        """;

    [Fact]
    public void Sgml_files_with_unclosed_tags_are_parsed()
    {
        var doc = OfxParser.Parse(Sgml);
        Assert.Equal("100", doc.Header["OFXHEADER"]);
        Assert.Equal("1252", doc.Header["CHARSET"]);
        Assert.Equal("First Bank", doc.Organization);
        Assert.Equal("4711", doc.InstitutionId);
        var st = Assert.Single(doc.Statements);
        Assert.Equal(OfxStatementKind.Bank, st.Kind);
        Assert.Equal("123456789", st.BankId);
        Assert.Equal("000111222", st.AccountNumber);
        Assert.Equal("CHECKING", st.AccountType);
        Assert.Equal("USD", st.Currency);
        Assert.Equal("123456789 000111222", st.OnlineAccountId);
        Assert.Equal(TestBook.R("2254.90"), st.LedgerBalance);
        Assert.Equal(TestBook.R("2200"), st.AvailableBalance);
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), st.StartDate);

        Assert.Equal(4, st.Transactions.Count);
        var a = st.Transactions[0];
        Assert.Equal("DEBIT", a.Type);
        Assert.Equal(TestBook.R("-45.10"), a.Amount);
        Assert.Equal("2026060201", a.FitId);
        Assert.Equal("SUPERMARKET & CO", a.Name);
        Assert.Equal("Card 1234", a.Memo);
        Assert.Equal(new DateTimeOffset(2026, 6, 2, 12, 0, 0, TimeSpan.FromHours(-5)), a.DatePosted);
        var b = st.Transactions[1];
        Assert.Equal("1001", b.CheckNumber);
        Assert.Null(b.Memo);                       // empty leaf without a close tag
        Assert.Equal("5411", b.Sic);
        var c = st.Transactions[2];
        Assert.Equal(TestBook.R("2500"), c.Amount);
        Assert.Equal("Employer Inc", c.Name);       // PAYEE aggregate
        Assert.Equal("June salary", c.Memo);
        Assert.Null(st.Transactions[3].Amount);
    }

    [Fact]
    public void Xml_files_and_credit_card_statements_are_parsed()
    {
        var doc = OfxParser.Parse(Xml);
        Assert.Equal("200", doc.Header["OFXHEADER"]);
        var st = Assert.Single(doc.Statements);
        Assert.Equal(OfxStatementKind.CreditCard, st.Kind);
        Assert.Equal("CREDITCARD", st.AccountType);
        Assert.Equal("4111000011112222", st.OnlineAccountId);
        Assert.Equal(TestBook.R("-319.99"), st.LedgerBalance);
        Assert.Equal(2, st.Transactions.Count);
        Assert.Equal("Café Müller", st.Transactions[0].Name);
        Assert.Null(st.Transactions[0].Memo);
        Assert.Equal(new DateTimeOffset(2026, 6, 4, 8, 0, 0, TimeSpan.Zero), st.Transactions[0].DatePosted);
        Assert.Null(st.Transactions[1].DatePosted);
        Assert.Equal("R-77", st.Transactions[1].ReferenceNumber);
    }

    [Fact]
    public void Bytes_are_decoded_with_the_charset_named_in_the_header()
    {
        string text = Sgml.Replace("SUPERMARKET &amp; CO", "CAFÉ ZÜRICH");
        var doc = OfxParser.Parse(Encoding.Latin1.GetBytes(text));
        Assert.Equal("CAFÉ ZÜRICH", doc.Statements[0].Transactions[0].Name);
        var utf8 = OfxParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(Xml.Replace("Caf&#233; M&#252;ller", "Café Müller"))));
        Assert.Equal("Café Müller", utf8.Statements[0].Transactions[0].Name);
    }

    [Fact]
    public void Text_without_an_ofx_element_is_rejected()
    {
        var ex = Assert.Throws<AccountingException>(() => OfxParser.Parse("Date,Amount\n2026-06-01,5\n"));
        Assert.Equal(ErrorCode.DataCorrupt, ex.Code);
    }

    [Theory]
    [InlineData("20260602", 2026, 6, 2, 0, 0)]
    [InlineData("20260602133000", 2026, 6, 2, 13, 0)]
    [InlineData("20260602133000.123[-5:EST]", 2026, 6, 2, 13, -300)]
    [InlineData("20260602133000[+5.5]", 2026, 6, 2, 13, 330)]
    public void Ofx_dates_parse_with_time_and_offset(string text, int y, int m, int d, int hour, int offsetMinutes)
    {
        var date = OfxParser.ParseDate(text)!.Value;
        Assert.Equal(new DateTime(y, m, d, hour, hour == 0 ? 0 : 30, 0), date.DateTime);
        Assert.Equal(TimeSpan.FromMinutes(offsetMinutes), date.Offset);
    }

    [Fact]
    public void Unreadable_ofx_values_give_null()
    {
        Assert.Null(OfxParser.ParseDate("2026"));
        Assert.Null(OfxParser.ParseDate("20261301"));
        Assert.Null(OfxParser.ParseAmount("abc"));
        Assert.Equal(TestBook.R("-1234.56"), OfxParser.ParseAmount("-1.234,56"));
        Assert.Equal(TestBook.R("1234.56"), OfxParser.ParseAmount("+1,234.56"));
    }

    [Fact]
    public void A_statement_account_is_chosen_once_and_found_by_its_online_id_afterwards()
    {
        var t = new TestBook();
        var importer = new OfxImporter(t.Book);
        var batch = importer.Prepare(OfxParser.Parse(Sgml));
        var st = Assert.Single(batch.Statements);
        Assert.Null(st.Account);
        Assert.Equal("Unknown OFX checking account \"000111222\"", st.DefaultAccountName);
        Assert.Equal(AccountType.Bank, st.DefaultAccountType);
        Assert.Equal("USD", st.DefaultCommodity!.Mnemonic);
        Assert.Equal(TestBook.R("2254.90"), st.EndingBalance);
        Assert.Equal(new DateOnly(2026, 6, 10), st.EndingBalanceDate);

        importer.CreateDrafts(batch);
        Assert.Empty(batch.Drafts);
        Assert.Equal(4, batch.SkippedTransactions);

        importer.AssignAccount(st, t.Bank);
        Assert.Equal("123456789 000111222", AccountImportMap.GetOnlineId(t.Bank));

        var again = importer.Prepare(OfxParser.Parse(Sgml));
        Assert.Same(t.Bank, again.Statements[0].Account);
        Assert.True(again.Statements[0].AccountMatchedAutomatically);
    }

    [Fact]
    public void A_new_account_can_be_created_from_the_statement_defaults_and_currency_mismatch_is_rejected()
    {
        var t = new TestBook();
        var importer = new OfxImporter(t.Book);
        var batch = importer.Prepare(OfxParser.Parse(Xml));
        var st = batch.Statements[0];
        Assert.Equal(AccountType.Credit, st.DefaultAccountType);

        var eur = t.Book.Commodities.Currency("EUR");
        var euro = t.Book.CreateAccount("Euro", AccountType.Bank, eur, t.Assets);
        Assert.Throws<AccountingException>(() => importer.AssignAccount(st, euro));

        var created = importer.CreateAccount(st, t.Liabilities);
        Assert.Equal("Liabilities:Unknown OFX credit card account \"4111000011112222\"", created.FullName);
        Assert.Equal(AccountType.Credit, created.Type);
        Assert.Same(created, st.Account);
        Assert.Equal("4111000011112222", AccountImportMap.GetOnlineId(created));
    }

    [Fact]
    public void Bank_transactions_become_drafts_with_fitid_number_notes_and_original_entry_time()
    {
        var t = new TestBook();
        AccountImportMap.SetOnlineId(t.Bank, "123456789 000111222");
        var batch = new OfxImporter(t.Book).Read(Sgml);
        Assert.Equal(3, batch.Drafts.Count);
        Assert.Equal(1, batch.SkippedTransactions);
        Assert.Contains(batch.Warnings, w => w.Contains("no amount"));

        var a = batch.Drafts[0];
        Assert.Equal(new DateOnly(2026, 6, 2), a.PostedDate);
        Assert.Equal("SUPERMARKET & CO", a.Description);
        Assert.Equal("OFX ext. info: |Trans type:Generic debit|Memo:Card 1234|Date funds available:2026-06-03", a.Notes);
        Assert.Equal("ofx", a.Source);
        Assert.Equal("ofx:123456789", a.OriginalEnteredBy);
        Assert.Equal(new DateTimeOffset(2026, 6, 2, 12, 0, 0, TimeSpan.FromHours(-5)), a.OriginalEnteredAt);
        var split = Assert.Single(a.Splits);
        Assert.Same(t.Bank, split.Account);
        Assert.Equal(TestBook.R("-45.10"), split.Amount);
        Assert.Equal("2026060201", split.OnlineId);
        Assert.Equal("Card 1234", split.Memo);

        var b = batch.Drafts[1];
        Assert.Equal("1001", b.Num);
        Assert.Equal("", b.Description);
        Assert.Equal("OFX ext. info: |Trans type:Check|Standard Industrial Code:5411", b.Notes);

        var c = batch.Drafts[2];
        Assert.Equal("", c.Num);                                  // literal "null" reference number
        Assert.Equal("Employer Inc", c.Description);
        Assert.Equal(TestBook.R("2500"), c.FirstSplit!.Value);
    }

    [Fact]
    public void Importing_the_same_file_twice_adds_nothing_the_second_time()
    {
        var t = new TestBook();
        AccountImportMap.SetOnlineId(t.Bank, "123456789 000111222");
        var importer = new OfxImporter(t.Book);

        var session = new ImportSession(t.Book);
        var rows = session.AddDrafts(importer.Read(Sgml).Drafts);
        session.SetDestination(rows[0], t.Food);
        session.SetDestination(rows[2], t.Salary);
        var result = session.Apply();
        Assert.Equal(3, result.Added);
        Assert.Equal(TestBook.R("2254.90"), t.Bank.Balance);       // equals the statement's ledger balance
        var first = result.CreatedTransactions[0];
        Assert.Equal("2026060201", first.FindSplit(t.Bank)!.OnlineId);
        Assert.Equal(new DateTimeOffset(2026, 6, 2, 12, 0, 0, TimeSpan.FromHours(-5)), first.OriginalEnteredAt);
        Assert.Equal("ofx:123456789", first.OriginalEnteredBy);
        Assert.Equal("alice", first.EnteredBy);

        var second = new ImportSession(t.Book);
        Assert.Empty(second.AddDrafts(importer.Read(Sgml).Drafts));
        Assert.Equal(3, second.DuplicatesDropped);
        Assert.Equal(3, t.Book.Transactions.Count);
    }

    [Fact]
    public void A_manually_entered_transaction_is_matched_and_updated_by_the_download()
    {
        var t = new TestBook();
        AccountImportMap.SetOnlineId(t.Bank, "123456789 000111222");
        var manual = t.Book.Post(new DateOnly(2026, 6, 1), "Supermarket", (t.Food, TestBook.R("45.10")), (t.Bank, TestBook.R("-45.10")));
        var session = new ImportSession(t.Book);
        var rows = session.AddDrafts(new OfxImporter(t.Book).Read(Sgml).Drafts);
        Assert.Equal(6, rows[0].SelectedMatch!.Probability);       // 3 (amount) + 2 (one day off) + 1 (description prefix)
        Assert.Equal(ImportAction.Update, rows[0].Action);         // the date differs, so an update is proposed
        session.SetAction(rows[0], ImportAction.Clear);            // the user prefers to keep the manual entry as it is
        session.Apply();
        Assert.Equal("2026060201", manual.FindSplit(t.Bank)!.OnlineId);
        Assert.Equal(ReconcileState.Cleared, manual.FindSplit(t.Bank)!.ReconcileState);
        Assert.Equal(new DateOnly(2026, 6, 1), manual.PostedDate);
        Assert.Equal("Supermarket", manual.Description);
        Assert.Equal(3, t.Book.Transactions.Count);
    }

    [Fact]
    public void Credit_card_purchases_credit_the_liability_account()
    {
        var t = new TestBook();
        AccountImportMap.SetOnlineId(t.Visa, "4111000011112222");
        var batch = new OfxImporter(t.Book).Read(Xml);
        Assert.Equal(2, batch.Drafts.Count);
        Assert.Equal(new DateOnly(2026, 6, 7), batch.Drafts[1].PostedDate);        // falls back to the initiation date
        Assert.Equal("Payment received", batch.Drafts[1].Description);
        Assert.Equal("R-77", batch.Drafts[1].Num);
        Assert.Equal("OFX ext. info: |Trans type:Generic credit", batch.Drafts[1].Notes);

        var session = new ImportSession(t.Book);
        var rows = session.AddDrafts(batch.Drafts);
        session.SetDestination(rows[0], t.Food);
        session.SetDestination(rows[1], t.Bank);
        session.Apply();
        Assert.Equal(TestBook.R("80.01"), t.Visa.Balance);
        Assert.Equal(TestBook.R("19.99"), t.Food.Balance);
    }

    [Fact]
    public void The_second_leg_of_a_transfer_between_two_accounts_of_one_file_is_held_back()
    {
        const string two = """
            <OFX><BANKMSGSRSV1>
            <STMTTRNRS><STMTRS><CURDEF>USD<BANKACCTFROM><BANKID>1<ACCTID>AAA<ACCTTYPE>CHECKING</BANKACCTFROM>
            <BANKTRANLIST><STMTTRN><TRNTYPE>XFER<DTPOSTED>20260605<TRNAMT>-300.00<FITID>A1<NAME>To savings</STMTTRN>
            <STMTTRN><TRNTYPE>DEBIT<DTPOSTED>20260605<TRNAMT>-300.00<FITID>A2<NAME>Rent share</STMTTRN></BANKTRANLIST></STMTRS></STMTTRNRS>
            <STMTTRNRS><STMTRS><CURDEF>USD<BANKACCTFROM><BANKID>1<ACCTID>BBB<ACCTTYPE>SAVINGS</BANKACCTFROM>
            <BANKTRANLIST><STMTTRN><TRNTYPE>XFER<DTPOSTED>20260605<TRNAMT>300.00<FITID>B1<NAME>From checking</STMTTRN></BANKTRANLIST></STMTRS></STMTTRNRS>
            </BANKMSGSRSV1></OFX>
            """;
        var t = new TestBook();
        AccountImportMap.SetOnlineId(t.Bank, "1 AAA");
        AccountImportMap.SetOnlineId(t.Savings, "1 BBB");
        var batch = new OfxImporter(t.Book).Read(two);
        Assert.Equal(2, batch.Statements.Count);
        Assert.Equal(2, batch.Drafts.Count);                       // same key in the same account is not held back
        var held = Assert.Single(batch.HeldBackDrafts);
        Assert.Same(t.Savings, held.FirstSplit!.Account);

        // first pass: add the checking side with the savings account as destination
        var first = new ImportSession(t.Book);
        var rows = first.AddDrafts(batch.Drafts);
        first.SetDestination(rows[0], t.Savings);
        first.SetDestination(rows[1], t.Food);
        first.Apply();

        // second pass: the held-back leg now matches the transaction just added
        var second = new ImportSession(t.Book);
        var row = Assert.Single(second.AddDrafts(batch.HeldBackDrafts));
        Assert.Equal(ImportAction.Clear, row.Action);
        second.Apply();
        Assert.Equal(2, t.Book.Transactions.Count);
        Assert.Equal(TestBook.R("300"), t.Savings.Balance);
        Assert.Equal("B1", t.Savings.Splits.Single().OnlineId);
    }

    [Fact]
    public void Investment_statements_are_reported_as_unsupported()
    {
        var t = new TestBook();
        var batch = new OfxImporter(t.Book).Read("<OFX><INVSTMTMSGSRSV1><INVSTMTTRNRS><INVSTMTRS><CURDEF>USD</INVSTMTRS></INVSTMTTRNRS></INVSTMTMSGSRSV1></OFX>");
        Assert.Empty(batch.Statements);
        Assert.Contains(batch.Warnings, w => w.Contains("investment"));
    }
}
