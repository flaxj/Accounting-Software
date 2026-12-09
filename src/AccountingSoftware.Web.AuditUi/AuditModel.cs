using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AccountingSoftware.Audit;
using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.Web.Shared.Services;
using Microsoft.AspNetCore.Components;

namespace AccountingSoftware.Web.AuditUi;

/// <summary>One line of the engagement list.</summary>
public sealed record EngagementSummary(Guid Id, string Client, DateOnly From, DateOnly To, string Framework, string Lead,
    EngagementStatus Status, int StepsDone, string CurrentStep, OpinionType? Opinion, DateTimeOffset LastActivity, int OpenFindings, int TeamSize);

/// <summary>
/// A detached snapshot of one engagement, taken inside the book's read gate: a deep copy of the engagement (so the
/// UI never touches the live entity) plus everything the service computes for display.
/// </summary>
public sealed class EngagementView
{
    public AuditEngagement E { get; init; } = new();
    public Dictionary<AuditStepId, IReadOnlyList<string>> Blockers { get; init; } = new();
    public Dictionary<AuditStepId, IReadOnlyList<string>> Issues { get; init; } = new();
    public MisstatementSummary Summary { get; init; } = default!;
    public IReadOnlyList<string> IssueBlockers { get; init; } = Array.Empty<string>();
    public EvidenceSufficiency Sufficiency { get; init; } = new(true, Array.Empty<string>());
    public OpinionRecommendation Recommendation { get; init; } = new(OpinionType.Unqualified, Array.Empty<string>());
    public Dictionary<Guid, string> Accounts { get; init; } = new();
    /// <summary>Natural sign per account: +1 for debit-normal accounts (assets, expenses), -1 for credit-normal ones.</summary>
    public Dictionary<Guid, int> Signs { get; init; } = new();
    /// <summary>Something other than the accumulation of misstatements (which forming the opinion does itself) is still outstanding.</summary>
    public bool OpinionBlocked { get; init; }
    public string Currency { get; init; } = "";
    public int Fraction { get; init; } = 100;
    public bool? ReportValid { get; init; }
    public long Version { get; init; }
    public DateOnly Today { get; init; }

    private static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, BookSerializer.JsonOptions), BookSerializer.JsonOptions)!;

    /// <summary>Builds the snapshot. Call inside <c>Host.Read</c>.</summary>
    public static EngagementView? Load(Book book, Guid id, long version)
    {
        var audit = book.Audit();
        var e = audit.Engagements.Find(id);
        if (e is null) return null;
        var steps = AuditWorkflow.Steps.Select(d => d.Step).ToList();
        var sufficiency = audit.CheckEvidenceSufficiency(e);
        return new EngagementView
        {
            E = Clone(e),
            Blockers = steps.ToDictionary(s => s, s => audit.GetBlockers(e, s)),
            Issues = steps.ToDictionary(s => s, s => L.Issues(audit.GetCompletionIssues(e, s))),
            Summary = audit.GetMisstatementSummary(e),
            IssueBlockers = L.Issues(audit.GetIssueBlockers(e)),
            Sufficiency = new EvidenceSufficiency(sufficiency.IsSufficient, L.Issues(sufficiency.Issues)),
            OpinionBlocked = sufficiency.Issues.Any(i => !L.IsAccumulationIssue(i)),
            Recommendation = audit.RecommendOpinion(e, e.Opinion?.MisstatementsPervasive ?? false),
            Accounts = book.Accounts.ToDictionary(a => a.Id, a => a.FullName),
            Signs = book.Accounts.ToDictionary(a => a.Id, a => FinancialData.NaturalSign(a.Type)),
            Currency = book.DefaultCurrency.Mnemonic,
            Fraction = book.DefaultCurrency.Fraction,
            ReportValid = e.Report is null ? null : audit.VerifyReport(e),
            Version = version,
            Today = book.Clock.Today(),
        };
    }

    /// <summary>The engagement list. Call inside <c>Host.Read</c>.</summary>
    public static List<EngagementSummary> List(Book book) =>
        book.Audit().Engagements.Select(e =>
        {
            int done = e.Steps.Count(s => s.IsDone);
            var current = AuditWorkflow.Steps.FirstOrDefault(d => !e.Step(d.Step).IsDone);
            return new EngagementSummary(e.Id, e.ClientName, e.PeriodStart, e.PeriodEnd, e.ReportingFramework, e.LeadAuditor, e.Status, done,
                current?.Title ?? "Report issued", e.Report?.Opinion ?? e.Opinion?.Selected,
                e.Trail.Count > 0 ? e.Trail[^1].At : e.EnteredAt,
                e.Findings.Count(f => f.Disposition == FindingDisposition.Open && f.Severity != FindingSeverity.Info), e.Team.Count);
        }).OrderByDescending(s => s.LastActivity).ToList();
}

/// <summary>
/// What a page hands down (as a cascading value) to the parts of the engagement workspace: the snapshot, who the
/// current user is in the engagement, and the two gates (query and act) that run against the live engagement.
/// </summary>
public sealed class AuditContext
{
    private readonly Func<Action<Book>, string?, string?> _try;
    private readonly Func<Func<Book, object?>, object?> _read;

    public AuditContext(EngagementView view, string user, bool hostReadOnly, bool canAudit,
        Func<Action<Book>, string?, string?> tryExecute, Func<Func<Book, object?>, object?> read)
    {
        V = view; UserName = user; HostReadOnly = hostReadOnly; CanAudit = canAudit; _try = tryExecute; _read = read;
    }

    public EngagementView V { get; }
    public AuditEngagement E => V.E;
    public Guid Id => V.E.Id;
    public string UserName { get; }
    public bool HostReadOnly { get; }
    /// <summary>The application role of the signed-in user allows audit work (auditor, audit reviewer, administrator).</summary>
    public bool CanAudit { get; }
    public bool IsMember => E.Team.Any(t => t.User == UserName);
    public bool IsLead => E.LeadAuditor == UserName;
    /// <summary>The current user may change the engagement.</summary>
    public bool CanEdit => !HostReadOnly && !E.IsLocked && IsMember && CanAudit;
    /// <summary>
    /// The message of the last failed <see cref="Act"/> made through this instance (null after a success). A
    /// component reads it from the context it called, which is the one that carries the message of that call.
    /// </summary>
    public string? Error { get; set; }

    /// <summary>Why nothing can be changed, or null.</summary>
    public string? ReadOnlyReason =>
        E.IsLocked ? "The audit report has been issued; the engagement is locked and can only be read."
        : HostReadOnly ? "The book is open read-only; the engagement cannot be changed."
        : !IsMember ? $"You are signed in as '{UserName}', who is not a member of the engagement team. Switch user in the top bar, or ask the lead auditor ({E.LeadAuditor}) to add you under Engagement settings."
        : !CanAudit ? $"You are signed in as '{UserName}', whose application role does not allow audit work: only auditors, audit reviewers and administrators can work on an engagement. Switch user in the top bar."
        : null;

    /// <summary>The step can be worked on by the current user now.</summary>
    public bool StepOpen(AuditStepId step) => CanEdit && !E.Step(step).IsDone && V.Blockers[step].Count == 0;

    /// <summary>Runs a change as the signed-in user; engine errors go to <see cref="Error"/> and a toast.</summary>
    public bool Act(Action<AuditService, AuditEngagement> work, string? success = null)
    {
        var id = Id;
        // the gate returns the engine's message; it is kept on this instance, the one the caller holds (the page
        // replaces its own context during the call, so the caller must not look for the message anywhere else)
        Error = _try(book => { var a = book.Audit(); work(a, a.Engagements.Get(id)); }, success);
        return Error is null;
    }

    /// <summary>Like <see cref="Act"/>, returning the engine's message when the change was refused and null on success.</summary>
    public string? ActError(Action<AuditService, AuditEngagement> work, string? success = null) =>
        Act(work, success) ? null : Error ?? "The change was refused.";

    /// <summary>Reads from the live engagement inside the gate; copy what you need.</summary>
    public T Query<T>(Func<AuditService, AuditEngagement, T> query)
    {
        var id = Id;
        return (T)_read(book => { var a = book.Audit(); return query(a, a.Engagements.Get(id)); })!;
    }

    public string M(Rational value) => Money.Number(value, Money.Places(V.Fraction));
    public string M(Rational? value) => value is { } v ? M(v) : "";
    /// <summary>+1 when the account is debit-normal (asset, expense), -1 when credit-normal (liability, equity, income).</summary>
    public int Sign(Guid? id) => id is { } g && V.Signs.TryGetValue(g, out int n) ? n : 1;
    /// <summary>
    /// Converts between the raw debit/credit sign the engine stores and the account's natural sign shown to the
    /// user (a credit balance of a liability, equity or income account reads as a positive amount). The conversion
    /// is its own inverse: use it for display and for turning an entered value back into raw sign.
    /// </summary>
    public Rational Nat(Guid? accountId, Rational value) => Sign(accountId) < 0 ? -value : value;
    public Rational? Nat(Guid? accountId, Rational? value) => value is { } v ? Nat(accountId, v) : null;
    /// <summary>"Credits are shown as positive amounts" hint for an account, or the debit equivalent.</summary>
    public string SignHint(Guid? accountId) => Sign(accountId) < 0
        ? "Credit-normal account: credits are positive, debits negative."
        : "Debit-normal account: debits are positive, credits negative.";
    public string AccountName(Guid? id) => id is { } g && V.Accounts.TryGetValue(g, out var n) ? n : "";
    public string Href(string sub = "") => $"/audit/engagements/{Id:D}" + (sub.Length > 0 ? "/" + sub : "");
    public string StepHref(AuditStepId step) => Href("step/" + ((int)step).ToString(CultureInfo.InvariantCulture));
    public string UserLabel(string? user) => user is null or "" ? "" : E.Team.FirstOrDefault(t => t.User == user) is { } m && m.Name != user ? $"{m.Name} ({user})" : user;
}

/// <summary>Display texts.</summary>
public static partial class L
{
    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordBreak();

    /// <summary>"TestsOfDetailsEmphasis" -> "Tests of details emphasis".</summary>
    public static string Of(Enum value) => Words(value.ToString());

    public static string Words(string name)
    {
        var words = WordBreak().Split(name);
        var sb = new StringBuilder();
        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i];
            bool acronym = w.Length > 1 && w.All(char.IsUpper);
            if (i > 0) sb.Append(' ');
            sb.Append(i == 0 || acronym ? w : w.ToLowerInvariant());
        }
        return sb.ToString();
    }

    // The engine words some outstanding matters for a programmer (method names); the UI names its own actions instead.
    private static readonly (string From, string To)[] IssueWords =
    {
        ("; run AccumulateMisstatements.", "; bring the summary of identified misstatements up to date with its update button (forming the opinion does this too)."),
        ("quantify it with AddMisstatement (SourceFindingId = the finding) or change its disposition", "open the finding and enter its amount or its assessment by nature, or change its disposition"),
        ("; use AssessMisstatement.", "; open it in the summary of identified misstatements and save its assessment."),
        ("(RecordAlternativeProcedures)", "(\"Alternative procedures\" in the confirmations log of step 11)"),
        ("(RecordConfirmationScopeLimitation)", "(\"Scope limitation\" in the same log)"),
    };

    /// <summary>An outstanding matter reported by the engine, worded with the actions of this UI.</summary>
    public static string Issue(string text)
    {
        foreach (var (from, to) in IssueWords) text = text.Replace(from, to, StringComparison.Ordinal);
        return text;
    }

    public static IReadOnlyList<string> Issues(IEnumerable<string> texts) => texts.Select(Issue).ToList();

    /// <summary>The matter only says that the summary of misstatements must be brought up to date, which forming the opinion does.</summary>
    public static bool IsAccumulationIssue(string engineText) => engineText.EndsWith("run AccumulateMisstatements.", StringComparison.Ordinal);

    /// <summary>An open finding that "accumulate" would disposition as a misstatement: a substantive exception with an amount.</summary>
    public static bool IsOpenMonetaryException(AuditFinding f) =>
        f.Disposition == FindingDisposition.Open && IsSubstantive(f) && f.Amount is { IsZero: false };

    /// <summary>A finding of a substantive procedure that can be a misstatement (not a control deviation, not informational).</summary>
    public static bool IsSubstantive(AuditFinding f) =>
        !f.IsControlDeviation && f.Severity != FindingSeverity.Info
        && f.Step is AuditStepId.PerformSubstantiveTestsOfTransactions or AuditStepId.PerformTestsOfDetailsOfBalances;

    public static string Step(AuditStepId step) => AuditWorkflow.Definition(step).Title;
    public static string Area(AccountArea area) => area == AccountArea.None ? "All areas" : Of(area);
    public static string Pct(Rational fraction, int places = 1) => (fraction * 100).ToDecimalString(places) + " %";
    public static string Pct(Rational? fraction, int places = 1) => fraction is { } f ? Pct(f, places) : "";
    public static string Num(Rational value, int places = 2) => Money.Number(value, places);
    public static string Time(DateTimeOffset? at) => at is { } t ? Money.DateTime(t) : "";
    public static string Int(int value) => value.ToString("#,0", CultureInfo.InvariantCulture);

    public static string Kind(StepStatus s) => s switch
    {
        StepStatus.Completed => "success", StepStatus.InProgress => "info", StepStatus.NotApplicable => "neutral", _ => "neutral",
    };
    public static string Kind(FindingSeverity s) => s switch
    {
        FindingSeverity.High => "danger", FindingSeverity.Medium => "warning", FindingSeverity.Low => "info", _ => "neutral",
    };
    public static string Kind(FindingDisposition d) => d switch
    {
        FindingDisposition.Open => "warning", FindingDisposition.Misstatement => "danger", FindingDisposition.ControlDeficiency => "danger",
        FindingDisposition.Explained => "success", _ => "neutral",
    };
    public static string Kind(RiskLevel? r) => r switch
    {
        RiskLevel.Low => "success", RiskLevel.Moderate => "info", RiskLevel.High => "warning", RiskLevel.Maximum => "danger", _ => "neutral",
    };
    public static string Kind(Likelihood? r) => r switch
    {
        Likelihood.Low => "success", Likelihood.Moderate => "warning", Likelihood.High => "danger", _ => "neutral",
    };
    public static string Kind(ProcedureStatus s) => s switch
    {
        ProcedureStatus.Performed => "success", ProcedureStatus.NotPerformed => "danger", _ => "neutral",
    };
    public static string Kind(OpinionType o) => o switch
    {
        OpinionType.Unqualified => "success", OpinionType.Qualified or OpinionType.QualifiedScopeLimitation => "warning", _ => "danger",
    };

    public static string Opinion(OpinionType o) => o switch
    {
        OpinionType.Unqualified => "Unqualified opinion",
        OpinionType.Qualified => "Qualified opinion (material misstatement)",
        OpinionType.QualifiedScopeLimitation => "Qualified opinion (scope limitation)",
        OpinionType.Adverse => "Adverse opinion",
        _ => "Disclaimer of opinion",
    };

    /// <summary>The article's wording of each evidence-collection method.</summary>
    public static string Method(EvidenceMethod m) => m switch
    {
        EvidenceMethod.PostingChecking => "Posting checking",
        EvidenceMethod.TestingOfManagementControls => "Testing the existence and effectiveness of management controls",
        EvidenceMethod.CastingChecking => "Casting checking",
        EvidenceMethod.PhysicalExaminationAndCount => "Physical examination and count",
        EvidenceMethod.Confirmation => "Confirmation",
        EvidenceMethod.Inquiry => "Inquiry",
        EvidenceMethod.Observation => "Observation",
        EvidenceMethod.Inspection => "Inspection",
        EvidenceMethod.YearEndScrutiny => "Year-end scrutiny",
        EvidenceMethod.Recomputation => "Re-computation",
        EvidenceMethod.TracingInSubsequentPeriod => "Tracing in subsequent period",
        EvidenceMethod.BankReconciliation => "Bank reconciliation",
        EvidenceMethod.Vouching => "Vouching",
        _ => "Verification of existence, ownership, title and value of assets; extent and nature of liabilities",
    };

    public static string Test(AuditTest t) => t switch
    {
        AuditTest.ITGeneralControls => "IT general controls",
        AuditTest.Custom => "Auditor-defined procedure",
        AuditTest.BankReconciliationReperformance => "Bank reconciliation re-performance",
        AuditTest.Recomputation => "Re-computation",
        AuditTest.DepreciationRecomputation => "Depreciation re-computation",
        _ => Of(t),
    };

    public static string Understanding(UnderstandingArea a) => a switch
    {
        UnderstandingArea.ExternalEnvironment => "Industry, regulatory and other external factors",
        UnderstandingArea.ReportingFramework => "Applicable financial reporting framework",
        UnderstandingArea.NatureOfTheEntity => "Nature of the entity",
        UnderstandingArea.AccountingPolicies => "Selection and application of accounting policies",
        UnderstandingArea.ObjectivesStrategiesAndRelatedBusinessRisks => "Objectives, strategies and related business risks",
        UnderstandingArea.MeasurementAndReviewOfFinancialPerformance => "Measurement and review of financial performance",
        _ => "Internal control relevant to the audit",
    };
}

/// <summary>What a finding, sample item or evidence link points at, read from the book for the drill-down.</summary>
public sealed class SourceInfo
{
    public sealed record SplitLine(Guid Id, Guid? AccountId, string Account, Rational Value, string Memo, string Reconciled, bool Highlight);
    public sealed record Txn(Guid Id, DateOnly Date, string Num, string Description, string EnteredBy, DateTimeOffset EnteredAt, string? ApprovedBy,
        DateTimeOffset? ApprovedAt, IReadOnlyList<string> Documents, bool Voided, string? Notes, int Places, List<SplitLine> Splits);
    public sealed record DocLine(string Description, Rational Quantity, Rational Price);
    public sealed record Doc(Guid Id, string Type, string Number, string Party, DateOnly? Opened, DateOnly? Posted, Guid? TransactionId, Rational Total, string Notes, List<DocLine> Lines);
    public sealed record Acct(Guid Id, string Name, string Code, string Type, Rational Balance, int Places);

    public Txn? Transaction { get; init; }
    public Doc? Document { get; init; }
    public Acct? Account { get; init; }
    public string? Party { get; init; }
    public bool Any => Transaction is not null || Document is not null || Account is not null || Party is not null;

    /// <summary>Reads the linked records. Call inside the read gate.</summary>
    public static SourceInfo Load(Book book, Guid? transactionId, Guid? splitId, Guid? accountId, Guid? entityId)
    {
        Txn? txn = null; Doc? doc = null; Acct? acct = null; string? party = null;
        var split = splitId is { } sid ? book.FindSplit(sid) : null;
        var t = transactionId is { } tid ? book.FindTransaction(tid) : split?.Transaction;
        if (entityId is { } eid)
        {
            switch (book.FindEntity(eid))
            {
                case Invoice inv:
                    var biz = book.Business();
                    Rational total = Rational.Zero;
                    try { total = biz.GetTotals(inv).Total; } catch (AccountingException) { }
                    doc = new Doc(inv.Id, biz.TypeString(inv), inv.Number, biz.NameOf(inv.Owner), inv.DateOpened, inv.DatePosted, inv.PostedTransactionId, total, inv.Notes,
                        inv.Entries.Select(x => new DocLine(x.Description, x.Quantity, x.Price)).ToList());
                    t ??= inv.PostedTransactionId is { } pid ? book.FindTransaction(pid) : null;
                    break;
                case IOwner owner:
                    party = owner.Name;
                    break;
            }
        }
        if (t is not null)
            txn = new Txn(t.Id, t.PostedDate, t.Num, t.Description, t.OriginalEnteredBy ?? t.EnteredBy, t.EffectiveEnteredAt, t.ApprovedBy, t.ApprovedAt,
                t.DocumentReferences.ToList(), t.IsVoided, t.Notes, Money.Places(t.Currency),
                t.Splits.Select(s => new SplitLine(s.Id, s.Account?.Id, s.Account?.FullName ?? "(no account)", s.Value, s.Memo,
                    s.ReconcileState.ToString(), s.Id == splitId || (splitId is null && s.Account?.Id == accountId))).ToList());
        var a = accountId is { } aid ? book.FindAccount(aid) : null;
        if (a is not null)
            acct = new Acct(a.Id, a.FullName, a.Code, a.Type.ToString(), a.ToDisplaySign(a.Balance), Money.Places(a.Commodity));
        return new SourceInfo { Transaction = txn, Document = doc, Account = acct, Party = party };
    }
}

/// <summary>
/// Finds the pages of the other areas (ledger, business) that show a transaction, an account or a business document,
/// by looking at the routes that are actually registered. A link is offered only when such a page exists, so the
/// audit area never points at a route that is not there.
/// </summary>
public static partial class LedgerLinks
{
    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Param();

    private static readonly Lazy<List<string>> Templates = new(() =>
    {
        var list = new List<string>();
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("AccountingSoftware.Web", StringComparison.Ordinal) == true))
        {
            Type[] types;
            try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(x => x is not null).ToArray()!; }
            foreach (var type in types)
                list.AddRange(type.GetCustomAttributes<RouteAttribute>(false).Select(r => r.Template));
        }
        return list;
    });

    private static string? Find(Guid id, string prefix, params string[] words)
    {
        foreach (string word in words)
        {
            var hit = Templates.Value
                .Where(t => t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && t.Contains(word, StringComparison.OrdinalIgnoreCase))
                .Where(t => Param().Matches(t).Count == 1 && !Param().Match(t).Value.Contains(":int", StringComparison.OrdinalIgnoreCase)
                            && !Param().Match(t).Value.Contains('*') && t.TrimEnd('/').EndsWith('}'))
                .OrderBy(t => t.Length).FirstOrDefault();
            if (hit is not null) return Param().Replace(hit, id.ToString("D"));
        }
        return null;
    }

    public static string? Transaction(Guid id) => Find(id, "/ledger", "transaction", "journal");
    public static string? Account(Guid id) => Find(id, "/ledger", "account", "register");
    public static string? Document(Guid id) => Find(id, "/business", "invoice", "document", "bill");
}

/// <summary>Small parsing helpers for text inputs.</summary>
public static class Parse
{
    public static bool TryRational(string? text, out Rational value)
    {
        value = Rational.Zero;
        text = (text ?? "").Trim().Replace(",", "", StringComparison.Ordinal);
        if (text.Length == 0) return false;
        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) { value = d; return true; }
        return false;
    }

    public static string Raw(Rational value, int places = 2) => Money.Number(value, places, group: false);

    /// <summary>Trims trailing zeros: 5.00 -> 5, 7.50 -> 7.5.</summary>
    public static string Short(Rational value, int places = 4)
    {
        string s = Money.Number(value, places, group: false);
        return s.Contains('.') ? s.TrimEnd('0').TrimEnd('.') : s;
    }
}
