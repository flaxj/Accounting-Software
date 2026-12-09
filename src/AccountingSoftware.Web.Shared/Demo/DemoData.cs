using System.Globalization;
using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.ImportExport;
using AccountingSoftware.Investments;
using AccountingSoftware.Reconciliation;
using AccountingSoftware.Scheduling;

namespace AccountingSoftware.Web.Shared.Services;

/// <summary>
/// Builds the demo company: the books of a small consulting firm ("Harbor Lane Consulting Ltd") for a prior year
/// and a full financial year, plus the first weeks of the following year, kept with every engine module and
/// entered by different users with approvals. See <c>docs/ui/demo-data.md</c>.
/// <para>
/// With FY = the financial year and P = FY - 1:
/// chart of accounts from the Reconciliation templates <c>business</c>, <c>fixedassets</c> and <c>brokerage</c>;
/// opening balances on P-01-01; every month four sales invoices (Business, 5 % sales tax, Net 30) that are collected
/// 20 to 40 days later, vendor bills paid by numbered cheque, payroll, credit-card purchases settled the next month,
/// the office rent as a scheduled transaction (Scheduling), a bank fee imported from the statement (ImportExport),
/// depreciation and month-end share prices; quarterly sales-tax remittances, transfers to savings, savings
/// interest, accountancy bills and dividends; a share purchase in P and a sale in FY (Investments); an equipment
/// purchase in FY; a budget for FY; monthly reconciliations of the checking account, the credit card and (quarterly)
/// the savings account by the controller; the close of P with closing entries and a period lock.
/// </para>
/// <para>
/// Users: <c>admin</c> sets the book up, <c>clerk</c> enters documents and journal entries, <c>cashier</c> records
/// receipts and payments, <c>manager</c> approves, <c>controller</c> reconciles and closes the year.
/// </para>
/// <para><b>Seeded audit defects</b> (all in FY; their ids are in the book slot <see cref="DefectsSlot"/>):</para>
/// <list type="number">
/// <item><c>unapprovedPayment</c> - FY-09-18: cheque of 18,750.00 to Harborview Fitouts, entered by the cashier, never approved.</item>
/// <item><c>selfApproved</c> - FY-06-27: cheque of 6,420.00 to Brightside Marketing, entered and approved by the clerk.</item>
/// <item><c>unreconciledFinalMonth</c> - the checking account is reconciled to FY-11-30 only; December is open.</item>
/// <item><c>offPriceInvoice</c> - FY-08: an invoice bills "Workshop day" at 1,350.00 instead of the list price 1,500.00 (4 days).</item>
/// <item><c>duplicatePayment</c> - FY-10: the October printer bill of Paperclip Office Supply is paid twice on the same day (two cheques).</item>
/// <item><c>invoiceNumberGap</c> - FY-05: an invoice was saved and deleted again, leaving a hole in the invoice numbers.</item>
/// <item><c>cutoffInvoice</c> - an invoice dated (FY+1)-01-05 is posted on FY-12-30, pulling revenue into the audited year.</item>
/// <item><c>roundPeriodEndEntry</c> - FY-12-31: journal entry of exactly 25,000.00 (prepaid expenses to other income) without a supporting document.</item>
/// </list>
/// </summary>
public static class DemoData
{
    public const string CompanyName = "Harbor Lane Consulting Ltd";

    /// <summary>Book slot: the financial year (int) the demo was built for; present only in demo books.</summary>
    public const string FiscalYearSlot = "web.demo.fiscalYear";
    /// <summary>Book slot: defect name -> id of the transaction, invoice or account concerned.</summary>
    public const string DefectsSlot = "web.demo.defects";
    /// <summary>Book slot: the approved price list as a list of <see cref="DemoPrice"/> (for the audit's pricing test).</summary>
    public const string PriceListSlot = "web.demo.priceList";

    /// <summary>An item of the company's approved price list.</summary>
    public sealed record DemoPrice(string Item, decimal UnitPrice);

    /// <summary>The approved price list; invoice lines use these item names as their description.</summary>
    public static IReadOnlyList<DemoPrice> PriceList { get; } = new[]
    {
        new DemoPrice("Consulting hour", 120.00m),
        new DemoPrice("Support plan (monthly)", 450.00m),
        new DemoPrice("Workshop day", 1500.00m),
        new DemoPrice("Site survey", 780.00m),
    };

    /// <summary>Names of the seeded defects, as used in <see cref="DefectsSlot"/>.</summary>
    public static IReadOnlyList<string> DefectNames { get; } = new[]
    {
        "unapprovedPayment", "selfApproved", "unreconciledFinalMonth", "offPriceInvoice",
        "duplicatePayment", "invoiceNumberGap", "cutoffInvoice", "roundPeriodEndEntry",
    };

    /// <summary>The financial year a demo is built for by default: the last complete calendar year.</summary>
    public static int DefaultFiscalYear => DateTime.UtcNow.Year - 1;

    /// <summary>True when the book was built by <see cref="Build"/>.</summary>
    public static bool IsDemo(Book book) => book.Slots.Contains(FiscalYearSlot);

    /// <summary>The financial year of a demo book, or null.</summary>
    public static int? FiscalYearOf(Book book) => book.Slots.Contains(FiscalYearSlot) ? book.Slots.Get<int>(FiscalYearSlot) : null;

    /// <summary>The seeded defects of a demo book (name -> id).</summary>
    public static IReadOnlyDictionary<string, Guid> DefectsOf(Book book) =>
        book.Slots.Get<Dictionary<string, Guid>>(DefectsSlot) ?? new Dictionary<string, Guid>();

    /// <summary>
    /// Builds the demo book in memory. It is created with its own clock that moves through the two years, so
    /// that entry dates, approvals and the journal look as if the books had been kept day by day; the caller saves
    /// it and re-opens it with the system clock (<c>BookHost.LoadDemoCompany</c> does).
    /// </summary>
    public static Book Build(int? fiscalYear = null)
    {
        BookHost.RegisterModules();
        return new Builder(fiscalYear ?? DefaultFiscalYear).Run();
    }

    private sealed class Builder
    {
        private const string Admin = "admin", Clerk = "clerk", Cashier = "cashier", Manager = "manager", Controller = "controller";

        private readonly int _fy, _py;
        private readonly ManualClock _clock;
        private readonly Book _book;
        private readonly PriorityQueue<Action, (int Day, int Seq)> _queue = new();
        private readonly Dictionary<string, Guid> _defects = new();
        private int _seq, _cheque = 1000;
        private bool _extraEquipment;

        private BusinessService _biz = null!;
        private Account _checking = null!, _savings = null!, _card = null!, _receivable = null!, _payable = null!, _salesTax = null!;
        private Account _sales = null!, _interestIncome = null!, _otherIncome = null!, _dividends = null!, _gains = null!;
        private Account _rent = null!, _payroll = null!, _fica = null!, _supplies = null!, _electric = null!, _phone = null!, _accounting = null!,
            _insurance = null!, _bankCharge = null!, _depreciation = null!, _travel = null!, _meals = null!, _dues = null!, _outside = null!, _commissions = null!;
        private Account _vehicle = null!, _equipment = null!, _accumulated = null!, _prepaid = null!, _stock = null!;
        private Commodity _acme = null!;
        private Customer[] _customers = null!;
        private Vendor _paperclip = null!, _power = null!, _telelink = null!, _cpa = null!, _insurer = null!;

        public Builder(int fiscalYear)
        {
            _fy = fiscalYear;
            _py = fiscalYear - 1;
            _clock = new ManualClock(new DateTimeOffset(_py, 1, 2, 9, 0, 0, TimeSpan.Zero));
            _book = new Book(_clock, "USD") { CurrentUser = Admin };
        }

        // ------------------------------------------------------------------ helpers

        private static Rational R(decimal v) => v;

        /// <summary>Deterministic pseudo-random number in [0, mod).</summary>
        private static int Rnd(int a, int b, int c, int mod)
        {
            unchecked
            {
                uint h = (uint)(a * 73856093) ^ (uint)(b * 19349663) ^ (uint)(c * 83492791);
                h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
                return (int)(h % (uint)mod);
            }
        }

        /// <summary>The date itself, or the following Monday when it falls on a weekend.</summary>
        private static DateOnly W(DateOnly d)
        {
            while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(1);
            return d;
        }

        private static DateOnly W(int year, int month, int day) => W(new DateOnly(year, month, Math.Min(day, DateTime.DaysInMonth(year, month))));

        private static DateOnly MonthEnd(int year, int month) => new(year, month, DateTime.DaysInMonth(year, month));

        /// <summary>The last weekday of a month.</summary>
        private static DateOnly LastW(int year, int month)
        {
            var d = MonthEnd(year, month);
            while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(-1);
            return d;
        }

        private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        private static string YearMonth(DateOnly d) => d.ToString("yyMM", CultureInfo.InvariantCulture);

        /// <summary>Moves the clock to working hours of the date (never backwards).</summary>
        private void At(DateOnly date)
        {
            var t = new DateTimeOffset(date.Year, date.Month, date.Day, 9, 0, 0, TimeSpan.Zero);
            if (t > _clock.Now) _clock.Now = t; else _clock.Advance(TimeSpan.FromSeconds(41));
        }

        private void As(string user, Action work) => _book.Execute(user, _ => work());
        private T As<T>(string user, Func<T> work) => _book.Execute(user, _ => work());

        /// <summary>Queues work for a working day; the queue is run in date order.</summary>
        private void On(DateOnly date, Action work) => _queue.Enqueue(work, (W(date).DayNumber, _seq++));

        private string NextCheque() => (++_cheque).ToString(CultureInfo.InvariantCulture);

        private Account Acc(string path) => _book.FindAccountByFullName(path) ?? throw new InvalidOperationException($"Demo data: account '{path}' is missing.");

        private Account Ensure(string parentPath, string name, AccountType type, Commodity? commodity = null, string code = "") =>
            Acc(parentPath).FindChild(name) ?? _book.CreateAccount(name, type, commodity, Acc(parentPath), code);

        /// <summary>Attaches the supporting document and has it approved by someone other than the person who entered it.</summary>
        private void Support(Transaction txn, string user, string? document, string? approver = Manager)
        {
            if (document is not null) As(user, () => txn.Edit(t => t.AddDocumentReference(document)));
            if (approver is not null) As(approver, () => txn.Approve());
        }

        /// <summary>A manual entry (journal, cheque, card purchase) with document and approval.</summary>
        private Transaction Entry(string user, DateOnly date, string description, string? num, string? document, string? approver, params (Account Account, Rational Value)[] splits)
        {
            var txn = As(user, () =>
            {
                var t = _book.NewTransaction(_book.DefaultCurrency, date, description);
                if (!string.IsNullOrEmpty(num)) t.Num = num;
                foreach (var (account, value) in splits) t.AddSplit(account, value);
                if (document is not null) t.AddDocumentReference(document);
                t.Commit();
                return t;
            });
            if (approver is not null) As(approver, () => txn.Approve());
            return txn;
        }

        // ------------------------------------------------------------------ the run

        public Book Run()
        {
            Setup();
            for (int year = _py; year <= _fy; year++)
                for (int month = 1; month <= 12; month++) PlanMonth(year, month);
            PlanMonth(_fy + 1, 1);
            PlanSpecials();
            PlanDefects();

            int cutoff = new DateOnly(_fy + 1, 2, 10).DayNumber;
            while (_queue.TryDequeue(out var work, out var key))
            {
                if (key.Day > cutoff) continue;          // has not happened yet when the demo "stops"
                At(DateOnly.FromDayNumber(key.Day));
                work();
            }

            At(new DateOnly(_fy + 1, 2, 10));
            As(Admin, () =>
            {
                _book.Slots.Set(FiscalYearSlot, _fy);
                _book.Slots.Set(DefectsSlot, _defects);
                _book.Slots.Set(PriceListSlot, PriceList.ToList());
            });
            _book.CurrentUser = "system";
            _book.Clock = SystemClock.Instance;
            return _book;
        }

        // ------------------------------------------------------------------ set-up (admin, P-01-02)

        private void Setup()
        {
            var start = new DateOnly(_py, 1, 1);
            At(new DateOnly(_py, 1, 2));
            As(Admin, () =>
            {
                NewBookSetup.Apply(_book, new NewBookOptions
                {
                    Currency = "USD", TemplateIds = new[] { "business", "fixedassets", "brokerage" }, User = Admin, FiscalYearEnd = new FiscalYearEnd(12, 31),
                });
                UserDirectory.Save(_book, UserDirectory.Defaults);

                _checking = Acc("Assets:Current Assets:Checking Account"); _checking.Code = "1010";
                _savings = Acc("Assets:Current Assets:Savings Account"); _savings.Code = "1020";
                _receivable = Acc("Assets:Accounts Receivable"); _receivable.Code = "1200";
                _card = Acc("Liabilities:Credit Card"); _card.Code = "2100";
                _payable = Acc("Liabilities:Accounts Payable"); _payable.Code = "2000";
                _prepaid = Ensure("Assets:Current Assets", "Prepaid Expenses", AccountType.Asset, code: "1300");
                _vehicle = Acc("Assets:Fixed Assets:Vehicle"); _vehicle.Code = "1510";
                _equipment = Ensure("Assets:Fixed Assets", "Office Equipment", AccountType.Asset, code: "1520");
                _accumulated = Ensure("Assets:Fixed Assets", "Accumulated Depreciation", AccountType.Asset, code: "1590");
                _salesTax = Ensure("Liabilities", "Sales Tax Payable", AccountType.Liability, code: "2200");
                // unused so far: the accounts a loan needs (Banking > Loans and mortgages), so that one can be set up at once
                Ensure("Liabilities", "Bank Loan", AccountType.Liability, code: "2300");
                Ensure("Expenses", "Interest Expense", AccountType.Expense);
                _sales = Acc("Income:Sales"); _sales.Code = "4000";
                _interestIncome = Ensure("Income:Interest Income", "Savings Interest", AccountType.Income);
                _otherIncome = Acc("Income:Other Income");
                _dividends = Acc("Income:Dividend Income");
                _gains = Ensure("Income", "Capital Gains", AccountType.Income);
                _rent = Acc("Expenses:Rent");
                _payroll = Acc("Expenses:Payroll Expenses");
                _fica = Acc("Expenses:Taxes:FICA");
                _supplies = Acc("Expenses:Office Supplies");
                _electric = Acc("Expenses:Utilities:Electric");
                _phone = Acc("Expenses:Utilities:Cell Phone");
                _accounting = Acc("Expenses:Professional Fees:Accounting");
                _insurance = Acc("Expenses:Insurance:Liability Insurance");
                _bankCharge = Acc("Expenses:Bank Service Charge");
                _depreciation = Acc("Expenses:Depreciation");
                _travel = Acc("Expenses:Travel and Entertainment:Travel");
                _meals = Acc("Expenses:Travel and Entertainment:Meals");
                _dues = Acc("Expenses:Dues and Subscriptions");
                _outside = Acc("Expenses:Outside Services");
                _commissions = Acc("Expenses:Commissions");

                _acme = _book.Commodities.Add("NASDAQ", "ACME", "Acme Industries Inc.", 10000);
                _stock = Ensure("Assets:Investments:Brokerage Account:Stock", "ACME", AccountType.Stock, _acme);

                _biz = _book.Business();
                var o = _biz.Options;
                o.CompanyName = CompanyName;
                o.CompanyAddress = "12 Harbor Lane\nPortsmouth, NH 03801";
                o.CompanyContactPerson = "Mia Manager";
                o.CompanyPhone = "+1 603 555 0142";
                o.CompanyEmail = "accounts@harborlane.example";
                o.CompanyWebsite = "https://harborlane.example";
                o.CompanyId = "EIN 02-5550142";

                var net30 = _biz.Save(new BillTerm { Name = "Net 30", Description = "Payable within 30 days", DueDays = 30 });
                var net15 = _biz.Save(new BillTerm { Name = "Net 15", Description = "Payable within 15 days", DueDays = 15 });
                var tax = _biz.Save(new TaxTable { Name = "Sales Tax 5%", Entries = { new TaxTableEntry { AccountId = _salesTax.Id, Type = AmountType.Percent, Amount = 5 } } });
                o.DefaultCustomerTaxTableId = tax.Id;

                Customer C(string name, string city) => _biz.Save(new Customer { Name = name, TermsId = net30.Id, Address = new Address { Name = name, Line1 = city } });
                _customers = new[]
                {
                    C("Alder & Finch Architects", "Portsmouth, NH"), C("Blue Heron Logistics", "Dover, NH"),
                    C("Cobalt Dental Group", "Exeter, NH"), C("Dunmore Hotels", "Kittery, ME"),
                };
                Vendor V(string name) => _biz.Save(new Vendor { Name = name, TermsId = net15.Id, Address = new Address { Name = name } });
                _paperclip = V("Paperclip Office Supply"); _power = V("City Power & Light"); _telelink = V("TeleLink Mobile");
                _cpa = V("Baker & Finch CPAs"); _insurer = V("Shield Mutual Insurance");

                // Scheduling: the office rent, entered automatically by the "since last run" pass
                var sx = new ScheduledTransactionService(_book);
                var rent = sx.Create("Office rent", start, Recurrence.Create(1, PeriodType.Month, start),
                    new TemplateTransaction { Description = "Harbor Lane Properties - office rent" }.Debit(_rent, "2435.00").Credit(_checking, "2435.00"));
                rent.AutoCreate = true;
                sx.Update(rent);
                var renewalStart = new DateOnly(_fy + 1, 3, 1);
                var renewal = sx.Create("Software licences renewal", renewalStart, Recurrence.Create(1, PeriodType.Year, renewalStart),
                    new TemplateTransaction { Description = "DevTools Pro - annual licences" }.Debit(_dues, "1188.00").Credit(_card, "1188.00"));
                renewal.AdvanceRemindDays = 14;
                sx.Update(renewal);
            });

            // opening balances (Reconciliation module helper; counter-account Equity:Opening Balances)
            var openings = As(Admin, () => new[]
            {
                OpeningBalances.Post(_checking, R(185250.00m), start),
                OpeningBalances.Post(_savings, R(40000.00m), start),
                OpeningBalances.Post(_vehicle, R(28000.20m), start),
                OpeningBalances.Post(_equipment, R(12000.00m), start),
            });
            foreach (var t in openings) Support(t, Admin, "setup/opening-balances.pdf");
        }

        // ------------------------------------------------------------------ the monthly cycle

        private void PlanMonth(int year, int month)
        {
            bool afterYearEnd = year > _fy;
            int index = (year - _py) * 12 + month;          // running month number, 1..
            var (prevYear, prevMonth) = month == 1 ? (year - 1, 12) : (year, month - 1);

            // rent: the scheduled transaction is entered on the first working day
            On(new DateOnly(year, month, 1), () =>
            {
                var run = As(Clerk, () => new ScheduledTransactionService(_book).RunSinceLastRun());
                foreach (var id in run.AutoCreated.CreatedTransactionIds)
                    Support(_book.FindTransaction(id)!, Clerk, $"leases/rent-{year}-{month:00}.pdf");
            });

            // sales invoices, collected 20 to 40 days later
            for (int week = 0; week < 4; week++)
            {
                int w = week;
                var date = W(year, month, 5 + 7 * w);
                var customer = _customers[(index + w) % _customers.Length];
                var lines = new List<(string Item, int Quantity, decimal Price)>();
                switch (w)
                {
                    case 0: lines.Add(("Support plan (monthly)", 2 + Rnd(index, w, 1, 3), 450.00m)); lines.Add(("Consulting hour", 16 + Rnd(index, w, 2, 30), 120.00m)); break;
                    case 1: lines.Add(("Workshop day", 2 + Rnd(index, w, 3, 3), 1500.00m)); lines.Add(("Consulting hour", 6 + Rnd(index, w, 4, 12), 120.00m)); break;
                    case 2: lines.Add(("Consulting hour", 38 + Rnd(index, w, 5, 45), 120.00m)); break;
                    default: lines.Add(("Site survey", 2 + Rnd(index, w, 6, 4), 780.00m)); lines.Add(("Consulting hour", 10 + Rnd(index, w, 7, 25), 120.00m)); break;
                }
                int collectAfter = 20 + Rnd(index, w, 8, 21);
                On(date, () =>
                {
                    var invoice = Invoice(customer, date, date, lines);
                    On(date.AddDays(collectAfter), () => Collect(invoice, W(date.AddDays(collectAfter))));
                });
            }

            // vendor bills, paid by cheque about two weeks later
            Bill(_paperclip, year, month, 8, _supplies, new[] { ("Copy paper and toner", 1, 184.60m + Rnd(index, 1, 9, 160)), ("Stationery", 1, 96.35m + Rnd(index, 2, 9, 90)) }, 12 + Rnd(index, 3, 9, 5));
            Bill(_power, year, month, 12, _electric, new[] { ("Electricity", 1, 176.42m + Rnd(index, 4, 9, 110)) }, 13);
            Bill(_telelink, year, month, 14, _phone, new[] { ("Mobile plan, 6 lines", 6, 16.40m) }, 12);
            if (month % 3 == 0) Bill(_cpa, year, month, 20, _accounting, new[] { ("Quarterly bookkeeping review", 1, 1250.00m + Rnd(index, 5, 9, 6) * 25) }, 14);
            if (month == 2) Bill(_insurer, year, month, 3, _insurance, new[] { ("Professional liability insurance, annual premium", 1, 3640.00m + (year - _py) * 180) }, 14);

            // payroll (bank transfer, no cheque)
            var payday = W(year, month, 25);
            On(payday, () =>
            {
                decimal gross = 15236.40m + (year - _py) * 612.75m + Rnd(index, 6, 9, 400) + index * 0.35m;
                decimal employer = Math.Round(gross * 0.0765m, 2);
                Entry(Clerk, payday, "Payroll", null, $"payroll/{year}-{month:00}-register.pdf", Manager, (_payroll, R(gross)), (_fica, R(employer)), (_checking, R(-(gross + employer))));
            });

            // credit-card purchases; the statement is settled from the checking account in the following month
            CardPurchase(year, month, 6, "Skyline Air", _travel, 310.20m + Rnd(index, 7, 9, 330), approve: true);
            CardPurchase(year, month, 16, "Corner Bistro", _meals, 44.75m + Rnd(index, 8, 9, 75), approve: false);
            CardPurchase(year, month, 22, "DevTools Pro", _dues, 59.00m, approve: false);
            if (index > 1)
                On(new DateOnly(year, month, 15), () =>
                {
                    var owed = _card.GetBalanceAsOf(MonthEnd(prevYear, prevMonth)).Negate();
                    if (!owed.IsPositive) return;
                    Entry(Cashier, W(year, month, 15), "Credit card payment", null, $"statements/card-{prevYear}-{prevMonth:00}.pdf", Manager, (_card, owed), (_checking, owed.Negate()));
                });

            if (afterYearEnd) return;       // the books "stop" early in the following year: no month-end work for it

            // month end: bank fee from the imported statement line, depreciation, share price
            var last = LastW(year, month);
            On(last, () =>
            {
                string fitid = $"FEE-{year}{month:00}";
                As(Clerk, () =>
                {
                    var draft = new ImportDraft { PostedDate = last, Description = "ACCOUNT FEE", Currency = _book.DefaultCurrency, Source = "ofx" };
                    draft.AddSplit(_checking, amount: -12.50m, value: -12.50m).OnlineId = fitid;
                    var import = new ImportSession(_book, ImportSettings.Default);
                    var row = import.AddDrafts(new[] { draft })[0];
                    import.SetDestination(row, _bankCharge);
                    import.SetAction(row, ImportAction.Add);
                    import.Apply();
                });
                Support(_checking.FindSplitByOnlineId(fitid)!.Transaction, Clerk, $"statements/checking-{year}-{month:00}.pdf", approver: null);

                decimal dep = 466.67m + 250.00m + (_extraEquipment ? 135.00m : 0m);
                Entry(Clerk, MonthEnd(year, month), "Depreciation", null, $"schedules/depreciation-{year}.xlsx", Controller, (_depreciation, R(dep)), (_accumulated, R(-dep)));

                decimal price = 22.40m + index * 0.38m + (Rnd(index, 9, 9, 240) - 120) / 100m;
                As(Clerk, () => _book.Prices.Add(_acme, _book.DefaultCurrency, last, R(price)));
            });

            // quarter end: a transfer to savings and the savings interest
            if (month % 3 == 0)
            {
                On(W(year, month, 27), () => Entry(Cashier, W(year, month, 27), "Transfer to savings", null, $"transfers/{year}-Q{month / 3}.pdf", Manager,
                    (_savings, R(18250.00m)), (_checking, R(-18250.00m))));
                On(last, () =>
                {
                    var interest = (_savings.GetBalanceAsOf(last) * new Rational(45, 10000)).Round(2);
                    var txn = As(Clerk, () => new ReconciliationService(_book).EnterInterest(_savings, _interestIncome, interest, last, "Interest"));
                    Support(txn, Clerk, $"statements/savings-{year}-Q{month / 3}.pdf", approver: null);
                });
            }

            // sales tax of the previous quarter, remitted on the 20th of the following month
            if (month % 3 == 1 && index > 1)
                On(new DateOnly(year, month, 20), () =>
                {
                    var due = _salesTax.GetBalanceAsOf(MonthEnd(prevYear, prevMonth)).Negate();
                    if (!due.IsPositive) return;
                    Entry(Cashier, W(year, month, 20), "State Department of Revenue", NextCheque(), $"tax/sales-tax-{prevYear}-Q{prevMonth / 3}.pdf", Manager, (_salesTax, due), (_checking, due.Negate()));
                });

            // reconciliations by the controller in the first week of the following month
            var (nextYear, nextMonth) = month == 12 ? (year + 1, 1) : (year, month + 1);
            var statement = MonthEnd(year, month);
            On(new DateOnly(nextYear, nextMonth, 5), () =>
            {
                if (year == _fy && month == 12)
                    _defects["unreconciledFinalMonth"] = _checking.Id;      // SEEDED DEFECT 3: December of the audited year stays open
                else
                    Reconcile(_checking, statement);
                Reconcile(_card, statement);
                if (month % 3 == 0) Reconcile(_savings, statement);
            });
        }

        private Invoice Invoice(Customer customer, DateOnly documentDate, DateOnly postDate, IEnumerable<(string Item, int Quantity, decimal Price)> lines, string? reference = null)
        {
            var invoice = As(Clerk, () =>
            {
                var i = _biz.NewInvoice(customer.Ref, dateOpened: documentDate);
                i.BillingId = reference ?? $"PO-{YearMonth(documentDate)}-{Rnd(documentDate.DayNumber, customer.Name.Length, 3, 900) + 100}";
                foreach (var (item, quantity, price) in lines) _biz.AddEntry(i, item, quantity, R(price), _sales, documentDate);
                _biz.Post(i, new PostRequest { PostAccount = _receivable, PostDate = postDate, AutoPay = false });
                return i;
            });
            As(Manager, () => _biz.GetPostedTransaction(invoice)!.Approve());
            return invoice;
        }

        private void Collect(Invoice invoice, DateOnly date)
        {
            var txn = As(Cashier, () => _biz.PayInvoice(invoice, _checking, _biz.GetAmountDue(invoice), date, memo: "Bank transfer " + invoice.Number).Transaction!);
            As(Manager, () => txn.Approve());
        }

        private void Bill(Vendor vendor, int year, int month, int day, Account expense, (string Item, int Quantity, decimal Price)[] lines, int payAfter)
        {
            var date = W(year, month, day);
            On(date, () =>
            {
                var bill = PostBill(vendor, date, expense, lines);
                On(date.AddDays(payAfter), () => PayBill(bill, W(date.AddDays(payAfter))));
            });
        }

        private Invoice PostBill(Vendor vendor, DateOnly date, Account expense, (string Item, int Quantity, decimal Price)[] lines)
        {
            var bill = As(Clerk, () =>
            {
                var b = _biz.NewInvoice(vendor.Ref, dateOpened: date);
                b.BillingId = $"{vendor.Name[..2].ToUpperInvariant()}-{YearMonth(date)}-{Rnd(date.DayNumber, vendor.Name.Length, 5, 9000) + 1000}";
                foreach (var (item, quantity, price) in lines) _biz.AddEntry(b, item, quantity, R(price), expense, date);
                _biz.Post(b, new PostRequest { PostAccount = _payable, PostDate = date, AutoPay = false });
                return b;
            });
            As(Manager, () => _biz.GetPostedTransaction(bill)!.Approve());
            return bill;
        }

        private Transaction PayBill(Invoice bill, DateOnly date)
        {
            var txn = As(Cashier, () => _biz.PayInvoice(bill, _checking, _biz.GetAmountDue(bill), date, num: NextCheque()).Transaction!);
            As(Manager, () => txn.Approve());
            return txn;
        }

        private void CardPurchase(int year, int month, int day, string payee, Account expense, decimal amount, bool approve)
        {
            var date = W(year, month, day);
            On(date, () => Entry(Clerk, date, payee, null, $"receipts/{Iso(date)}-{payee.Replace(' ', '-').ToLowerInvariant()}.pdf", approve ? Manager : null,
                (expense, R(amount)), (_card, R(-amount))));
        }

        private void Reconcile(Account account, DateOnly statementDate)
        {
            As(Controller, () =>
            {
                var rec = new ReconciliationService(_book);
                var session = rec.Begin(account, statementDate, account.GetBalanceAsOf(statementDate), includeChildren: false, balanceIsDisplaySign: false);
                rec.SetAllMarked(session, true, upToStatementDateOnly: true);
                if (!rec.GetTotals(session).IsBalanced)
                    throw new InvalidOperationException($"Demo data: reconciliation of {account.FullName} to {Iso(statementDate)} does not balance.");
                rec.Finish(session);
            });
        }

        // ------------------------------------------------------------------ one-off events

        private void PlanSpecials()
        {
            StockTransactions Trades() => new(_book, new LotService(_book));

            // Investments: two purchases in the prior year, a partial sale in the financial year, dividends
            void Buy(DateOnly date, int shares, decimal price) => On(date, () =>
            {
                var r = As(Clerk, () => Trades().Buy(_stock, _checking, date, shares, R(price), commission: R(9.95m), feesAccount: _commissions));
                Support(r.Transaction, Clerk, $"broker/confirmation-{Iso(date)}.pdf");
            });
            Buy(W(_py, 3, 10), 200, 24.50m);
            Buy(W(_py, 9, 15), 100, 27.10m);
            On(W(_fy, 6, 16), () =>
            {
                var date = W(_fy, 6, 16);
                var r = As(Clerk, () => Trades().Sell(_stock, _checking, date, 80, R(31.40m), commission: R(9.95m), feesAccount: _commissions, gainsAccount: _gains));
                Support(r.Transaction, Clerk, $"broker/confirmation-{Iso(date)}.pdf");
                foreach (var g in r.GainsTransactions)
                    if (!ReferenceEquals(g, r.Transaction)) Support(g, Clerk, $"broker/confirmation-{Iso(date)}.pdf");
            });
            foreach (var (year, month) in new[] { (_py, 6), (_py, 9), (_py, 12), (_fy, 3), (_fy, 6), (_fy, 9), (_fy, 12) })
            {
                var date = W(year, month, 20);
                On(date, () =>
                {
                    var amount = (_stock.GetBalanceAsOf(date) * new Rational(22, 100)).Round(2);
                    if (!amount.IsPositive) return;
                    var r = As(Clerk, () => Trades().Dividend(_stock, _checking, _dividends, date, amount));
                    Support(r.Transaction, Clerk, $"broker/dividend-{year}-{month:00}.pdf", approver: null);
                });
            }

            // fixed assets: new office equipment in April of the financial year, depreciated from May
            On(W(_fy, 4, 14), () =>
            {
                Entry(Cashier, W(_fy, 4, 14), "Summit Office Interiors", NextCheque(), "assets/summit-invoice-2291.pdf", Manager, (_equipment, R(6480.00m)), (_checking, R(-6480.00m)));
                _extraEquipment = true;
            });

            // Scheduling: the budget of the financial year, set up by the admin in December of the prior year
            On(W(_py, 12, 15), () => As(Admin, () =>
            {
                var budgets = new BudgetService(_book);
                var budget = budgets.Create($"Budget {_fy}", Recurrence.Create(1, PeriodType.Month, new DateOnly(_fy, 1, 1)), numPeriods: 12, description: "Operating budget approved by management");
                for (int p = 0; p < 12; p++)
                {
                    budgets.SetDisplayValue(budget, _sales, p, R(p is 6 or 7 ? 33000 : 37500));
                    budgets.SetValue(budget, _rent, p, R(2435));
                    budgets.SetValue(budget, _payroll, p, R(16200));
                    budgets.SetValue(budget, _fica, p, R(1240));
                    budgets.SetValue(budget, _supplies, p, R(420));
                    budgets.SetValue(budget, _electric, p, R(230));
                    budgets.SetValue(budget, _phone, p, R(100));
                    if (p % 3 == 2) budgets.SetValue(budget, _accounting, p, R(1300));
                    if (p == 1) budgets.SetValue(budget, _insurance, p, R(3800));
                    budgets.SetValue(budget, _depreciation, p, R(720));
                    budgets.SetValue(budget, _travel, p, R(480));
                    budgets.SetValue(budget, _meals, p, R(85));
                    budgets.SetValue(budget, _dues, p, R(59));
                    budgets.SetValue(budget, _bankCharge, p, R(12.50m));
                }
                budgets.SetDefault(budget);
            }));

            // Reconciliation: the prior year is closed (closing entries to retained earnings) and locked
            On(W(_fy, 1, 12), () => As(Controller, () =>
            {
                new PeriodCloseAssistant(_book).Close(new PeriodCloseRequest { ClosingDate = new DateOnly(_py, 12, 31), Title = $"FY {_py}", Notes = "Year-end close", LockPeriod = true });
            }));
        }

        // ------------------------------------------------------------------ the seeded audit defects

        private void PlanDefects()
        {
            // 1. an unapproved large payment
            On(W(_fy, 9, 18), () => _defects["unapprovedPayment"] =
                Entry(Cashier, W(_fy, 9, 18), "Harborview Fitouts", NextCheque(), "invoices/harborview-0457.pdf", approver: null, (_outside, R(18750.00m)), (_checking, R(-18750.00m))).Id);

            // 2. an entry approved by the person who entered it
            On(W(_fy, 6, 27), () => _defects["selfApproved"] =
                Entry(Clerk, W(_fy, 6, 27), "Brightside Marketing", NextCheque(), "invoices/brightside-118.pdf", approver: Clerk, (_outside, R(6420.00m)), (_checking, R(-6420.00m))).Id);

            // 3. the unreconciled final month is left out in PlanMonth

            // 4. an invoice priced off the approved price list (Workshop day at 1,350.00 instead of 1,500.00)
            var offPrice = W(_fy, 8, 21);
            On(offPrice, () =>
            {
                var invoice = Invoice(_customers[2], offPrice, offPrice, new[] { ("Workshop day", 4, 1350.00m), ("Consulting hour", 12, 120.00m) });
                _defects["offPriceInvoice"] = invoice.Id;
                On(offPrice.AddDays(28), () => Collect(invoice, W(offPrice.AddDays(28))));
            });

            // 5. a vendor bill paid twice on the same day (the second cheque becomes a credit with the vendor)
            var billDate = W(_fy, 10, 9);
            On(billDate, () =>
            {
                var bill = PostBill(_paperclip, billDate, _supplies, new[] { ("Printer and consumables", 1, 1284.90m) });
                var payDate = W(billDate.AddDays(15));
                On(payDate, () =>
                {
                    var amount = _biz.GetAmountDue(bill);
                    PayBill(bill, payDate);
                    var second = As(Cashier, () => _biz.ApplyPayment(new PaymentRequest
                    {
                        Owner = _paperclip.Ref, PostAccount = _payable, TransferAccount = _checking, Amount = amount.Negate(), Date = payDate, Num = NextCheque(),
                    }).Transaction!);
                    As(Manager, () => second.Approve());
                    _defects["duplicatePayment"] = second.Id;
                });
            });

            // 6. a gap in the invoice numbers: an invoice is saved (taking a number) and deleted again
            On(W(_fy, 5, 13), () => As(Clerk, () =>
            {
                var draft = _biz.NewInvoice(_customers[0].Ref, dateOpened: W(_fy, 5, 13));
                _biz.AddEntry(draft, "Consulting hour", 40, R(120.00m), _sales);
                _biz.Save(draft);
                _defects["invoiceNumberGap"] = draft.Id;
                _biz.Delete(draft);
            }));

            // 7. a cutoff error: an invoice dated in January is posted on 30 December
            var early = W(_fy, 12, 30);
            On(early, () =>
            {
                var invoice = Invoice(_customers[3], new DateOnly(_fy + 1, 1, 5), early, new[] { ("Workshop day", 5, 1500.00m), ("Consulting hour", 14, 120.00m) }, reference: $"PO-{(_fy + 1) % 100:00}01-JAN");
                _defects["cutoffInvoice"] = invoice.Id;
                On(new DateOnly(_fy + 1, 2, 3), () => Collect(invoice, W(new DateOnly(_fy + 1, 2, 3))));
            });

            // 8. a round-amount journal entry on the last day of the year, without a supporting document
            On(LastW(_fy, 12), () => _defects["roundPeriodEndEntry"] =
                Entry(Controller, new DateOnly(_fy, 12, 31), "Year-end adjustment", null, document: null, approver: Manager, (_prepaid, R(25000.00m)), (_otherIncome, R(-25000.00m))).Id);
        }
    }
}
