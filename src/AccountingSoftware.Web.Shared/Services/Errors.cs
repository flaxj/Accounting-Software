using AccountingSoftware.Core;

namespace AccountingSoftware.Web.Shared.Services;

/// <summary>Turns exceptions into text that is fit to show inline next to a form.</summary>
public static class Errors
{
    /// <summary>
    /// A friendly message for any exception: the engine's own message for an <see cref="AccountingException"/>
    /// (they are written for users), a generic sentence for everything else.
    /// </summary>
    public static string Friendly(Exception ex) => ex switch
    {
        AccountingException a => Prefix(a.Code) + Sentence(a.Message),
        OperationCanceledException => "The operation was cancelled.",
        FormatException or OverflowException => "That value is not valid: " + Sentence(ex.Message),
        ArgumentException => "That input is not valid: " + Sentence(ex.Message),
        IOException or UnauthorizedAccessException => "The file could not be read or written: " + Sentence(ex.Message),
        _ => "Something went wrong: " + Sentence(ex.Message),
    };

    private static string Prefix(ErrorCode code) => code switch
    {
        ErrorCode.ReadOnly => "Read-only: ",
        ErrorCode.Locked => "Locked: ",
        ErrorCode.Vetoed => "Not allowed: ",
        ErrorCode.NotFound => "Not found: ",
        ErrorCode.Duplicate => "Already exists: ",
        ErrorCode.DataCorrupt => "The file is damaged: ",
        ErrorCode.TooNew => "Newer file format: ",
        _ => "",
    };

    private static string Sentence(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return "no details available.";
        return char.IsLetterOrDigit(text[^1]) || text[^1] is ')' or '\'' or '"' ? text + "." : text;
    }

    /// <summary>Runs <paramref name="work"/> and returns null, or the friendly message when it throws.</summary>
    public static string? Try(Action work)
    {
        try { work(); return null; }
        catch (Exception ex) when (IsExpected(ex)) { return Friendly(ex); }
    }

    /// <summary>
    /// Exceptions a form should show inline rather than let crash the circuit: engine rule violations, bad input
    /// and file problems. Programming errors (null references and the like) are not swallowed.
    /// </summary>
    public static bool IsExpected(Exception ex) =>
        ex is AccountingException or FormatException or OverflowException or ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException;
}
