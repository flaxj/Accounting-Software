using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AccountingSoftware.Core;
using AccountingSoftware.Reconciliation;
using AccountingSoftware.Scheduling;
using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web.Banking;

/// <summary>
/// Base class of the Banking pages and components. Adds, on top of <see cref="BookComponentBase"/>, the edit
/// permission check, gate helpers that return an inline message instead of a toast (for dialogs with their own
/// error line) and the book identity check that protects engine sessions (reconcile, import, since-last-run) kept
/// in a component from being used after another book was opened.
/// </summary>
public abstract class BankingPage : BookComponentBase
{
    /// <summary>True when the signed-in user may change the open book.</summary>
    protected bool CanEdit => HasBook && !Host.IsReadOnly && User.CanEditLedger;

    /// <summary>Why editing is disabled, or null when it is allowed.</summary>
    protected string? ReadOnlyReason =>
        !HasBook ? null
        : Host.IsReadOnly ? "The book is open read-only; nothing can be changed."
        : !User.CanEditLedger ? $"{User.DisplayName} ({User.RoleLabel}) may not change the ledger. Switch to a bookkeeper, approver or admin."
        : null;

    /// <summary>Runs a mutation as the signed-in user. Returns null, or the friendly message when it failed.</summary>
    protected string? Exec(Action<Book> work)
    {
        try { User.Execute(work); return null; }
        catch (Exception ex) when (Errors.IsExpected(ex)) { return Errors.Friendly(ex); }
    }

    /// <summary>Runs a read inside the gate. Returns null, or the friendly message when it failed.</summary>
    protected string? Peek(Action<Book> work)
    {
        try { Host.Read(work); return null; }
        catch (Exception ex) when (Errors.IsExpected(ex)) { return Errors.Friendly(ex); }
    }

    /// <summary>An opaque token identifying the open book instance (null when none). Never dereferenced.</summary>
    protected object? BookToken() => ReadOr<object?>(null, b => b);

    /// <summary>True when <paramref name="token"/> was taken from the book that is open now.</summary>
    protected bool IsCurrentBook(object? token) => token is not null && ReferenceEquals(token, BookToken());
}

/// <summary>Small formatting and parsing helpers of the Banking area (all culture-invariant).</summary>
public static class Bk
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Int(int value) => value.ToString(Inv);
    public static string Int(long value) => value.ToString(Inv);

    /// <summary>A double for display with up to <paramref name="places"/> decimals.</summary>
    public static string Num(double value, int places = 2) => value.ToString("N" + places.ToString(Inv), Inv);

    /// <summary>A double for an input box (no grouping, round-trip safe up to 10 decimals).</summary>
    public static string NumInput(double? value) => value is { } v ? v.ToString("0.##########", Inv) : "";

    public static bool TryDouble(string? text, out double value) =>
        double.TryParse((text ?? "").Trim().Replace(",", ""), NumberStyles.Float, Inv, out value) && !double.IsNaN(value) && !double.IsInfinity(value);

    public static bool TryInt(string? text, out int value) => int.TryParse((text ?? "").Trim(), NumberStyles.AllowLeadingSign, Inv, out value);

    /// <summary>A rational without trailing zeros (formula variables, rates): 7.5, 0.0625, 1/3.</summary>
    public static string Plain(Rational value)
    {
        var r = value.Reduce();
        var pow = System.Numerics.BigInteger.One;
        for (int places = 0; places <= 12; places++, pow *= 10)
            if ((pow % r.Denominator).IsZero) return r.ToDecimalString(places);
        return r.ToString();
    }

    /// <summary>Parses a plain number typed by the user ("1,250.5", "7.5", "1/3").</summary>
    public static bool TryRational(string? text, out Rational value) => Rational.TryParse((text ?? "").Replace(",", "").Trim(), out value);

    public static string TypeName(AccountType type) => type switch
    {
        AccountType.Bank => "Bank",
        AccountType.Cash => "Cash",
        AccountType.Credit => "Credit card",
        AccountType.Asset => "Asset",
        AccountType.Liability => "Liability",
        AccountType.Stock => "Stock",
        AccountType.Mutual => "Mutual fund",
        AccountType.Income => "Income",
        AccountType.Expense => "Expense",
        AccountType.Equity => "Equity",
        AccountType.Receivable => "A/Receivable",
        AccountType.Payable => "A/Payable",
        _ => type.ToString(),
    };

    public static string StateLetter(ReconcileState state) => state switch
    {
        ReconcileState.NotReconciled => "n",
        ReconcileState.Cleared => "c",
        ReconcileState.Reconciled => "y",
        ReconcileState.Frozen => "f",
        ReconcileState.Voided => "v",
        _ => state.ToString(),
    };

    public static string StateName(ReconcileState state) => state switch
    {
        ReconcileState.NotReconciled => "Not reconciled",
        ReconcileState.Cleared => "Cleared",
        ReconcileState.Reconciled => "Reconciled",
        ReconcileState.Frozen => "Frozen",
        ReconcileState.Voided => "Voided",
        _ => state.ToString(),
    };

    /// <summary>Words for an enum member name: "DayMonthYear" -> "Day month year".</summary>
    public static string Words(string name)
    {
        var sb = new StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (i > 0 && char.IsUpper(c) && !char.IsUpper(name[i - 1])) { sb.Append(' '); sb.Append(char.ToLowerInvariant(c)); }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Labels of the two columns of a reconcile window or register for an account type.</summary>
    public static (string Debit, string Credit) ColumnLabels(AccountType type) => type switch
    {
        AccountType.Bank or AccountType.Cash => ("Deposits (funds in)", "Withdrawals (funds out)"),
        AccountType.Credit => ("Payments", "Charges"),
        AccountType.Liability or AccountType.Payable => ("Decreases", "Increases"),
        AccountType.Asset or AccountType.Receivable => ("Increases", "Decreases"),
        _ => ("Debits", "Credits"),
    };

    /// <summary>The value a transaction shows for an account: the largest absolute split value (for lists).</summary>
    public static Rational Magnitude(Transaction t) =>
        t.Splits.Count == 0 ? Rational.Zero : t.Splits.Where(s => !s.Value.IsNegative).Aggregate(Rational.Zero, (a, s) => a + s.Value);

    /// <summary>Escapes one CSV field (quotes when needed).</summary>
    public static string Csv(string? field)
    {
        field ??= "";
        return field.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
    }

    // ------------------------------------------------------------------ recurrences

    /// <summary>The Scheduling recurrence equivalent to a Reconciliation period recurrence anchored at a date.</summary>
    public static Recurrence ToRecurrence(PeriodRecurrence period, DateOnly start) => Recurrence.Create(
        Math.Max(1, period.Multiplier),
        period.Unit switch { PeriodUnit.Day => PeriodType.Day, PeriodUnit.Week => PeriodType.Week, PeriodUnit.Year => PeriodType.Year, _ => PeriodType.Month },
        start);

    public static string Describe(PeriodRecurrence period)
    {
        string unit = period.Unit.ToString().ToLowerInvariant();
        return period.Multiplier <= 1 ? "Every " + unit : $"Every {Int(period.Multiplier)} {unit}s";
    }

    // ------------------------------------------------------------------ loan formulas

    private static readonly Regex LoanCall = new(@"\b(pmt|ipmt|ppmt)\s*\(([^()]*)\)", RegexOptions.CultureInvariant);

    /// <summary>
    /// Rewrites a formula written for the Reconciliation expression parser (<c>pmt( rate : n : pv : fv : type )</c>,
    /// arguments separated by <c>:</c>, with a payment-timing argument) into the Scheduling formula syntax
    /// (<c>pmt(rate; n; pv; fv)</c>). The loan functions are wrapped in <c>abs()</c> because the two parsers do not
    /// promise the same sign for a payment, while a template split needs the positive amount, and rounded to
    /// <paramref name="places"/> decimals (those of the loan account's commodity);
    /// the principal part is written as payment minus interest (as the loan assistant computes it), so the splits
    /// of every instance balance to the cent.
    /// </summary>
    public static string ToSchedulingFormula(string? loanFormula, int places = 2)
    {
        if (string.IsNullOrWhiteSpace(loanFormula)) return "";
        return LoanCall.Replace(loanFormula, m =>
        {
            string name = m.Groups[1].Value;
            var args = m.Groups[2].Value.Split(':').Select(a => a.Trim()).ToList();
            int max = name == "pmt" ? 4 : 5;                     // drop the trailing "type" argument
            if (args.Count > max) args = args.Take(max).ToList();
            string Call(string fn, IEnumerable<string> a) => $"round(abs({fn}({string.Join("; ", a)})); {Int(Math.Clamp(places, 0, 9))})";
            if (name != "ppmt" || args.Count < 4) return Call(name, args);
            var paymentArgs = args.Where((_, i) => i != 1);      // ppmt(rate; per; n; pv; fv) -> pmt(rate; n; pv; fv)
            return $"({Call("pmt", paymentArgs)} - {Call("ipmt", args)})";
        });
    }
}
