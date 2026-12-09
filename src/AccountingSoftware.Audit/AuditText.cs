using System.Text;
using System.Text.RegularExpressions;

namespace AccountingSoftware.Audit;

/// <summary>
/// Readable wording for the module's enumeration values in texts meant for people: the audit report, the
/// management letter, the audit plan and the analytics labels. (Trail events and exceptions for programmers keep
/// the raw names.)
/// </summary>
public static partial class AuditText
{
    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordBreak();

    /// <summary>
    /// "CashAndBank" -> "Cash and bank", "TotalRevenue" -> "Total revenue", "ITGeneralControls" -> "IT general
    /// controls", "NonAuditServices" -> "Non-audit services".
    /// </summary>
    public static string Label(Enum value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value is IndependenceThreatType.NonAuditServices) return "Non-audit services";
        var words = WordBreak().Split(value.ToString());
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

    /// <summary>Like <see cref="Label"/> but starting in lower case, for use inside a sentence ("1% of total revenue"). Acronyms keep their capitals.</summary>
    public static string Phrase(Enum value)
    {
        string label = Label(value);
        return label.Length > 1 && char.IsUpper(label[1]) ? label : char.ToLowerInvariant(label[0]) + label[1..];
    }

    /// <summary>The label of an account area; "Entity level" for <see cref="AccountArea.None"/>.</summary>
    public static string Area(AccountArea area) => area == AccountArea.None ? "Entity level" : Label(area);

    /// <summary>The addressee after "To": a leading article is not capitalised in the middle of the line ("To the members of ...").</summary>
    public static string AfterTo(string addressee) =>
        addressee.StartsWith("The ", StringComparison.Ordinal) ? "the " + addressee[4..] : addressee;
}
