using AccountingSoftware.Web.Shared.Services;
using AngleSharp.Dom;
using Bunit;
using Xunit;

namespace AccountingSoftware.Web.TestKit;

// Reading what the page tells the user (toasts, inline errors, dialogs) and asserting on it.
public partial class UiTestContext
{
    // ------------------------------------------------------------------ toasts

    /// <summary>
    /// Every toast shown since the page was rendered (or since <see cref="ClearToasts"/>), oldest first, including
    /// those already dismissed. Each has <c>Message</c> and <c>Level</c>.
    /// </summary>
    public IReadOnlyList<Toast> Toasts
    {
        get
        {
            _ = ToastService;
            RecordToasts();
            lock (_toastLog) return _toastLog.ToList();
        }
    }

    /// <summary>The messages of <see cref="Toasts"/>.</summary>
    public IReadOnlyList<string> ToastMessages => Toasts.Select(t => t.Message).ToList();

    /// <summary>The messages of the error toasts.</summary>
    public IReadOnlyList<string> ErrorToasts => Toasts.Where(t => t.Level == ToastLevel.Error).Select(t => t.Message).ToList();

    /// <summary>Forgets the toasts seen so far and dismisses the ones on screen.</summary>
    public void ClearToasts()
    {
        var service = ToastService;
        foreach (var toast in service.Toasts) service.Dismiss(toast.Id);
        lock (_toastLog) _toastLog.Clear();
        Settle();
    }

    /// <summary>Asserts that a toast containing <paramref name="text"/> was shown (optionally of a given level).</summary>
    public void AssertToast(string text, ToastLevel? level = null)
    {
        var toasts = Toasts;
        if (!toasts.Any(t => t.Message.Contains(text, StringComparison.OrdinalIgnoreCase) && (level is null || t.Level == level)))
            Assert.Fail($"Expected a {(level is null ? "" : level + " ")}toast containing '{text}'. Toasts: {Describe(toasts)}");
    }

    /// <summary>Asserts that a success toast containing <paramref name="text"/> was shown, and no error of any kind.</summary>
    public void AssertSuccess(string text)
    {
        AssertToast(text, ToastLevel.Success);
        AssertNoErrors();
    }

    private static string Describe(IReadOnlyList<Toast> toasts) =>
        toasts.Count == 0 ? "(none)" : string.Join(" | ", toasts.Select(t => $"[{t.Level}] {t.Message}"));

    // ------------------------------------------------------------------ inline errors

    /// <summary>
    /// The inline error messages on screen in the current scope: form error summaries (<c>FormError</c>, any
    /// <c>alert-danger</c>) and field messages (<c>FormField.Error</c>, <c>AmountInput</c>). Toasts and the error
    /// panel are not included.
    /// </summary>
    public IReadOnlyList<string> InlineErrors =>
        Query(".alert-danger, .field-error").Where(e => e.Closest(".toast") is null && e.Closest(".error-panel") is null)
            .Select(e => Norm(e.TextContent)).Where(t => t.Length > 0).ToList();

    /// <summary>The form error summaries on screen (<c>&lt;FormError&gt;</c>).</summary>
    public IReadOnlyList<string> FormErrors =>
        Query(".alert-danger").Where(e => e.Closest(".toast") is null).Select(e => Norm(e.TextContent)).Where(t => t.Length > 0).ToList();

    /// <summary>The validation message shown under the field labelled <paramref name="label"/>, or null.</summary>
    public string? FieldError(string label, int? nth = null)
    {
        var control = Field(label, nth);
        IElement? message = null;
        if (control.Id is { Length: > 0 } id)
            message = App.FindAll($"[id='{id}-error'], [id='{id}-amount-error']").FirstOrDefault();
        message ??= control.Closest(".field")?.QuerySelector(".field-error");
        message ??= control.Closest(".amount-input")?.QuerySelector(".field-error");
        return message is null ? null : Norm(message.TextContent);
    }

    /// <summary>Asserts that an inline error containing <paramref name="text"/> is shown.</summary>
    public void AssertInlineError(string text)
    {
        var errors = InlineErrors;
        if (!errors.Any(e => e.Contains(text, StringComparison.OrdinalIgnoreCase)))
            Assert.Fail($"Expected an inline error containing '{text}'. Inline errors: {(errors.Count == 0 ? "(none)" : string.Join(" | ", errors))}");
    }

    // ------------------------------------------------------------------ error panel

    /// <summary>The exceptions caught by an error boundary (<c>ErrorPanel</c>) so far, with their stack traces.</summary>
    public IReadOnlyList<Exception> BoundaryExceptions { get { lock (_boundaryErrors) return _boundaryErrors.ToList(); } }

    /// <summary>True when an error panel ("This page ran into a problem") is on screen.</summary>
    public bool HasErrorPanel => App.FindAll(".error-panel").Count > 0;

    /// <summary>
    /// Asserts that the page did not crash: no error panel is shown (neither the layout's nor one a page wraps
    /// around a part of itself), no error boundary caught an exception and the renderer has no unhandled exception.
    /// </summary>
    public void AssertNoErrorPanel()
    {
        var panels = App.FindAll(".error-panel");
        var caught = BoundaryExceptions;
        if (panels.Count > 0 || caught.Count > 0)
            Assert.Fail($"An error panel is shown at {Url}: {string.Join(" | ", panels.Select(p => Norm(p.QuerySelector("h2")?.TextContent) + " - " + Norm(p.QuerySelector("pre")?.TextContent)))}"
                        + string.Concat(caught.Select(e => "\n\n" + e)));
        var unhandled = Renderer.UnhandledException;
        if (unhandled.IsCompleted)
            Assert.Fail("The renderer reported an unhandled exception:\n" + (unhandled.IsFaulted ? unhandled.Exception : unhandled.Result));
    }

    /// <summary>Asserts no error panel, no error toast and no inline error anywhere on the page.</summary>
    public void AssertNoErrors()
    {
        AssertNoErrorPanel();
        var toasts = ErrorToasts;
        if (toasts.Count > 0) Assert.Fail("Error toast(s): " + string.Join(" | ", toasts));
        using (Within(".testkit-app"))
        {
            var inline = InlineErrors;
            if (inline.Count > 0) Assert.Fail("Inline error(s): " + string.Join(" | ", inline));
        }
    }

    // ------------------------------------------------------------------ dialogs and text

    /// <summary>Asserts that a modal dialog with this title is open.</summary>
    public void AssertDialog(string title)
    {
        if (!string.Equals(DialogTitle, title, StringComparison.OrdinalIgnoreCase))
            Assert.Fail(DialogTitle is null ? $"Expected the dialog '{title}', but no dialog is open." : $"Expected the dialog '{title}', but '{DialogTitle}' is open.");
    }

    /// <summary>Asserts that no modal dialog is open (for example after a successful save).</summary>
    public void AssertNoDialog()
    {
        if (Dialog is not null)
            Assert.Fail($"The dialog '{DialogTitle}' is still open. Inline errors: {string.Join(" | ", InlineErrors)}");
    }

    /// <summary>Asserts that the current scope shows <paramref name="text"/>.</summary>
    public void AssertText(string text)
    {
        string all = Text;
        if (!all.Contains(text, StringComparison.OrdinalIgnoreCase)) Assert.Fail($"Expected the text '{text}'. Text:\n{Clip(all)}");
    }

    /// <summary>Asserts that the current scope does not show <paramref name="text"/>.</summary>
    public void AssertNoText(string text)
    {
        if (Text.Contains(text, StringComparison.OrdinalIgnoreCase)) Assert.Fail($"The text '{text}' should not be shown.");
    }

    /// <summary>Asserts the current URL (path and query, e.g. <c>/ledger/accounts</c>).</summary>
    public void AssertUrl(string expected)
    {
        if (!string.Equals(Url, expected, StringComparison.OrdinalIgnoreCase)) Assert.Fail($"Expected the URL {expected}, but it is {Url}.");
    }
}
