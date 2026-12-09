namespace AccountingSoftware.Reports;

/// <summary>Builds the registry of standard reports.</summary>
public static class StandardReports
{
    /// <summary>A new registry holding every standard report.</summary>
    public static ReportRegistry CreateRegistry()
    {
        var r = new ReportRegistry();
        r.Register(BalanceSheetReport.Definition);
        r.Register(IncomeStatementReport.Definition(IncomeStatementReport.Id, "Income Statement"));
        r.Register(IncomeStatementReport.Definition(IncomeStatementReport.ProfitAndLossId, "Profit & Loss"));
        r.Register(TrialBalanceReport.Definition);
        r.Register(CashFlowReport.Definition);
        r.Register(EquityStatementReport.Definition);
        r.Register(AccountSummaryReport.Definition(false));
        r.Register(AccountSummaryReport.Definition(true));
        r.Register(TransactionReports.TransactionReport);
        r.Register(TransactionReports.GeneralLedger);
        r.Register(TransactionReports.GeneralJournal);
        r.Register(TransactionReports.Reconciliation);
        r.Register(TransactionReports.Gst);
        r.Register(ChartReports.NetChart(ChartReports.NetWorthBarId, "Net Worth Barchart", false, ChartKind.Bar));
        r.Register(ChartReports.NetChart(ChartReports.NetWorthLineId, "Net Worth Linechart", false, ChartKind.Line));
        r.Register(ChartReports.NetChart(ChartReports.IncomeExpenseBarId, "Income/Expense Barchart", true, ChartKind.Bar));
        r.Register(ChartReports.NetChart(ChartReports.IncomeExpenseLineId, "Income/Expense Linechart", true, ChartKind.Line));
        foreach (var d in ChartReports.CategoryCharts()) r.Register(d);
        foreach (var d in ChartReports.PieCharts()) r.Register(d);
        r.Register(ChartReports.BalanceForecast);
        r.Register(ChartReports.CashFlowBar);
        r.Register(BudgetReports.BudgetReport);
        r.Register(BudgetReports.IncomeStatement);
        r.Register(BudgetReports.BalanceSheet);
        r.Register(BudgetReports.Flow);
        r.Register(BudgetReports.Chart);
        r.Register(BusinessReports.Aging(true));
        r.Register(BusinessReports.Aging(false));
        r.Register(BusinessReports.OwnerReport(BusinessReports.CustomerReportId, "Customer Report", AccountingSoftware.Business.OwnerType.Customer));
        r.Register(BusinessReports.OwnerReport(BusinessReports.VendorReportId, "Vendor Report", AccountingSoftware.Business.OwnerType.Vendor));
        r.Register(BusinessReports.OwnerReport(BusinessReports.EmployeeReportId, "Employee Report", AccountingSoftware.Business.OwnerType.Employee));
        r.Register(BusinessReports.OwnerReport(BusinessReports.JobReportId, "Job Report", AccountingSoftware.Business.OwnerType.Job));
        r.Register(BusinessReports.CustomerSummary);
        r.Register(BusinessReports.PrintableInvoiceReport);
        r.Register(InvestmentReports.Portfolio);
        r.Register(InvestmentReports.AdvancedPortfolio);
        r.Register(InvestmentReports.Lots);
        r.Register(TaxReports.Definition);
        r.Register(DashboardReports.Container(DashboardReports.MulticolumnId, "Multicolumn View", ""));
        r.Register(DashboardReports.Container(DashboardReports.DashboardId, "Dashboard", DashboardReports.DashboardDefault));
        return r;
    }
}
