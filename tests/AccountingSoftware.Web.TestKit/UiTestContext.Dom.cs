using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;

namespace AccountingSoftware.Web.TestKit;

// Finding and operating controls the way a user does: by label, by button text, by row text.
//
// Elements are looked up again for every action: bUnit re-parses the markup after each render, so an IElement kept
// across a render is stale. Keep texts and ids in tests, not elements.
public partial class UiTestContext
{
    private const string ControlSelector = "input, select, textarea, [role=combobox]";
    private const string ClickableSelector = "button, a, [role=button], [role=tab], input[type=submit], input[type=button], summary, label.btn";

    private readonly Stack<string> _scopes = new();

    // ------------------------------------------------------------------ scope

    /// <summary>
    /// Restricts the helpers to the first element matching <paramref name="cssSelector"/> until the returned
    /// object is disposed: <c>using (Within("#payments")) Click("Edit");</c>
    /// </summary>
    public IDisposable Within(string cssSelector)
    {
        _scopes.Push(cssSelector);
        return new ScopeLease(_scopes);
    }

    /// <summary>The open modal dialog (the topmost when nested), or null.</summary>
    public IElement? Dialog => App.FindAll(".modal[role=dialog]").LastOrDefault();

    /// <summary>Title of the open modal dialog, or null when none is open.</summary>
    public string? DialogTitle => Dialog?.QuerySelector(".modal-header h2") is { } h ? Norm(h.TextContent) : null;

    /// <summary>
    /// Where the helpers look: the <see cref="Within"/> scope when one is set; else the open modal dialog (it
    /// covers the page, a user cannot reach anything else); else everything rendered.
    /// </summary>
    private IReadOnlyList<IElement> ScopeRoots()
    {
        if (_scopes.Count > 0)
        {
            var scoped = App.FindAll(_scopes.Peek());
            if (scoped.Count == 0) throw new UiTestException($"Within(\"{_scopes.Peek()}\"): no such element.\n{Clip(Markup)}");
            return new[] { scoped[0] };
        }
        if (Dialog is { } dialog) return new[] { dialog };
        return App.Nodes.OfType<IElement>().ToList();
    }

    private List<IElement> Query(string selector)
    {
        var result = new List<IElement>();
        foreach (var root in ScopeRoots())
        {
            if (root.Matches(selector)) result.Add(root);
            result.AddRange(root.QuerySelectorAll(selector));
        }
        return result;
    }

    /// <summary>All elements matching a CSS selector in the current scope.</summary>
    public IReadOnlyList<IElement> FindAll(string cssSelector) => Query(cssSelector);

    /// <summary>The first element matching a CSS selector in the current scope; fails when there is none.</summary>
    public IElement Find(string cssSelector) =>
        Query(cssSelector).FirstOrDefault() ?? throw new UiTestException($"No element matches \"{cssSelector}\".\n{Clip(Markup)}");

    /// <summary>True when an element matching the selector exists in the current scope.</summary>
    public bool Exists(string cssSelector) => Query(cssSelector).Count > 0;

    /// <summary>The visible text of the current scope, whitespace collapsed.</summary>
    public string Text => Norm(string.Join(" ", ScopeRoots().Select(VisibleText)));

    /// <summary>The visible text of the whole page (without the toasts), also while a dialog is open.</summary>
    public string PageText => Norm(string.Join(" ", App.FindAll(".testkit-app").Select(VisibleText)));

    /// <summary>The text of an element without the content of style and script elements.</summary>
    public static string VisibleText(IElement element)
    {
        var text = new System.Text.StringBuilder();
        void Walk(INode node)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child is IText t) text.Append(t.Data);
                else if (child is IElement e && e.LocalName is not ("style" or "script" or "template" or "title"))
                {
                    Walk(e);
                    if (e.LocalName is not ("span" or "b" or "i" or "strong" or "em" or "a" or "small" or "code")) text.Append(' ');
                }
            }
        }
        Walk(element);
        return Norm(text.ToString());
    }

    // ------------------------------------------------------------------ fields

    /// <summary>
    /// The form control labelled <paramref name="label"/>: by <c>&lt;label for&gt;</c> (FormField), a label wrapped
    /// around the control, <c>aria-label</c> or the placeholder. The text must match exactly (ignoring case and
    /// the required mark); when nothing matches exactly, a unique label containing the text is accepted.
    /// <paramref name="nth"/> (zero-based) picks one of several controls with the same label.
    /// </summary>
    public IElement Field(string label, int? nth = null)
    {
        var matches = FieldCandidates(label, exact: true);
        if (matches.Count == 0) matches = FieldCandidates(label, exact: false);
        if (matches.Count == 0)
            throw new UiTestException($"No field is labelled '{label}'. Fields: {string.Join(" | ", AllFieldNames())}");
        if (nth is { } n)
            return n < matches.Count ? matches[n] : throw new UiTestException($"Only {matches.Count} field(s) are labelled '{label}'; nth: {n} does not exist.");
        if (matches.Count > 1)
            throw new UiTestException($"{matches.Count} fields are labelled '{label}'. Pass nth: or narrow the scope with Within(...).");
        return matches[0];
    }

    /// <summary>True when a field with this label exists in the current scope.</summary>
    public bool HasField(string label) => FieldCandidates(label, exact: true).Count > 0 || FieldCandidates(label, exact: false).Count > 0;

    private List<IElement> FieldCandidates(string label, bool exact)
    {
        bool Match(string? candidate) => candidate is not null && candidate.Length > 0 &&
            (exact ? string.Equals(LabelText(candidate), label, StringComparison.OrdinalIgnoreCase)
                   : LabelText(candidate).Contains(label, StringComparison.OrdinalIgnoreCase));

        var found = new List<IElement>();
        void Add(IElement? control) { if (control is not null && !found.Contains(control)) found.Add(control); }

        foreach (var l in Query("label"))
        {
            if (!Match(OwnLabelText(l))) continue;
            string? target = l.GetAttribute("for");
            if (!string.IsNullOrEmpty(target))
            {
                var element = App.FindAll("[id='" + target.Replace("'", "\\'") + "']").FirstOrDefault();
                Add(element is null ? null : element.Matches(ControlSelector) ? element : element.QuerySelector(ControlSelector));
            }
            else Add(l.QuerySelector(ControlSelector));
        }
        foreach (var control in Query(ControlSelector))
            if (Match(control.GetAttribute("aria-label")) || Match(control.GetAttribute("placeholder"))) Add(control);
        return found;
    }

    private IEnumerable<string> AllFieldNames()
    {
        var names = new List<string>();
        foreach (var l in Query("label")) names.Add(LabelText(OwnLabelText(l)));
        foreach (var c in Query(ControlSelector))
            if (c.GetAttribute("aria-label") is { Length: > 0 } a) names.Add(a);
        return names.Where(n => n.Length > 0).Distinct().Take(60);
    }

    /// <summary>The current value of the field (for a select: the value of the selected option).</summary>
    public string ValueOf(string label, int? nth = null)
    {
        var el = Field(label, nth);
        if (el.LocalName == "select")
        {
            var options = el.QuerySelectorAll("option");
            var selected = options.FirstOrDefault(o => o.HasAttribute("selected")) ?? options.FirstOrDefault(o => o.GetAttribute("value") == el.GetAttribute("value"));
            return selected?.GetAttribute("value") ?? el.GetAttribute("value") ?? "";
        }
        if (el.GetAttribute("type") is "checkbox" or "radio") return el.HasAttribute("checked") ? "true" : "false";
        return el.LocalName == "textarea" ? el.GetAttribute("value") ?? el.TextContent : el.GetAttribute("value") ?? "";
    }

    /// <summary>
    /// Types <paramref name="value"/> into the field labelled <paramref name="label"/> and leaves it: raises
    /// <c>input</c> and <c>change</c>, whichever the control listens to. Dates (<see cref="DateOnly"/>), numbers and
    /// booleans are written the way the browser sends them. Works for text boxes, <c>DateInput</c>,
    /// <c>AmountInput</c>, check boxes, selects (by option text or value) and the <c>AccountPicker</c> (by account
    /// name or full path).
    /// </summary>
    public void Fill(string label, object? value, int? nth = null)
    {
        var el = Field(label, nth);
        string text = PageRoutes.Format(value);
        if (el.LocalName == "select") { SelectOption(label, text, nth); return; }
        if (el.GetAttribute("role") == "combobox") { PickAccount(label, text, nth); return; }
        if (el.GetAttribute("type") is "checkbox" or "radio") { Check(label, value is bool b ? b : bool.Parse(text), nth); return; }
        EnsureEnabled(el, label);

        bool input = el.HasAttribute("blazor:oninput"), change = el.HasAttribute("blazor:onchange");
        if (!input && !change) throw new UiTestException($"The field '{label}' is not bound: it has neither an input nor a change handler.");
        if (input)
        {
            el.Input(text);
            Settle();
            if (!change) return;
            el = Field(label, nth);
            if (!el.HasAttribute("blazor:onchange")) return;
        }
        el.Change(text);
        Settle();
    }

    /// <summary>Chooses the option with the given text (or value) in the select labelled <paramref name="label"/>.</summary>
    public void SelectOption(string label, string option, int? nth = null)
    {
        var el = Field(label, nth);
        if (el.LocalName != "select") throw new UiTestException($"The field '{label}' is a <{el.LocalName}>, not a select.");
        EnsureEnabled(el, label);
        var options = el.QuerySelectorAll("option").ToList();
        var chosen = options.FirstOrDefault(o => string.Equals(Norm(o.TextContent), option, StringComparison.OrdinalIgnoreCase))
                     ?? options.FirstOrDefault(o => string.Equals(o.GetAttribute("value"), option, StringComparison.OrdinalIgnoreCase));
        if (chosen is null)
        {
            var partial = options.Where(o => Norm(o.TextContent).Contains(option, StringComparison.OrdinalIgnoreCase)).ToList();
            if (partial.Count == 1) chosen = partial[0];
        }
        if (chosen is null)
            throw new UiTestException($"The select '{label}' has no option '{option}'. Options: {string.Join(" | ", options.Select(o => Norm(o.TextContent)))}");
        if (chosen.HasAttribute("disabled")) throw new UiTestException($"The option '{option}' of '{label}' is disabled.");
        el.Change(chosen.GetAttribute("value") ?? Norm(chosen.TextContent));
        Settle();
    }

    /// <summary>The option texts of the select labelled <paramref name="label"/>.</summary>
    public IReadOnlyList<string> OptionsOf(string label, int? nth = null) =>
        Field(label, nth).QuerySelectorAll("option").Select(o => Norm(o.TextContent)).ToList();

    /// <summary>Ticks or clears the check box (or chooses the radio button) labelled <paramref name="label"/>.</summary>
    public void Check(string label, bool on = true, int? nth = null)
    {
        var el = Field(label, nth);
        if (el.GetAttribute("type") is not ("checkbox" or "radio")) throw new UiTestException($"The field '{label}' is not a check box or radio button.");
        EnsureEnabled(el, label);
        if (el.HasAttribute("blazor:onchange"))
        {
            if (el.GetAttribute("type") == "radio") el.Change(el.GetAttribute("value") ?? "on");
            else el.Change(on);
        }
        else if (el.HasAttribute("blazor:onclick")) el.Click();
        else throw new UiTestException($"The check box '{label}' is not bound.");
        Settle();
    }

    /// <summary>
    /// Chooses an account in the <c>AccountPicker</c> labelled <paramref name="label"/>: focuses it, types
    /// <paramref name="account"/> (name, full path or code) and picks the matching option from the list.
    /// </summary>
    public void PickAccount(string label, string account, int? nth = null)
    {
        var el = Field(label, nth);
        if (el.GetAttribute("role") != "combobox") throw new UiTestException($"The field '{label}' is not an account picker.");
        EnsureEnabled(el, label);
        if (el.HasAttribute("blazor:onfocus")) { el.Focus(); Settle(); el = Field(label, nth); }
        el.Input(account);
        Settle();
        el = Field(label, nth);
        string listId = el.GetAttribute("aria-controls") ?? "";
        var list = App.FindAll("[id='" + listId + "']").FirstOrDefault()
                   ?? throw new UiTestException($"The account list of '{label}' did not open.");
        var options = list.QuerySelectorAll("[role=option]").Where(o => o.GetAttribute("aria-disabled") != "true").ToList();
        string Main(IElement o) => Norm(o.QuerySelector(".combo-main")?.TextContent ?? o.TextContent);
        var chosen = options.FirstOrDefault(o => string.Equals(Main(o), account, StringComparison.OrdinalIgnoreCase))
                     ?? options.FirstOrDefault(o => string.Equals(Main(o).Split(':')[^1], account, StringComparison.OrdinalIgnoreCase))
                     ?? options.FirstOrDefault(o => o.QuerySelectorAll(".combo-meta").Any(m => string.Equals(Norm(m.TextContent), account, StringComparison.OrdinalIgnoreCase)))
                     ?? (options.Count == 1 ? options[0] : null);
        if (chosen is null && list.QuerySelectorAll("[role=option][aria-disabled=true]").Any(o => o.QuerySelector(".combo-main") is not null && string.Equals(Main(o), account, StringComparison.OrdinalIgnoreCase)))
            throw new UiTestException($"'{account}' is a placeholder account and cannot be chosen in '{label}'.");
        if (chosen is null)
            throw new UiTestException(options.Count == 0
                ? $"No selectable account matches '{account}' in '{label}'."
                : $"'{account}' is ambiguous in '{label}': {string.Join(" | ", options.Select(Main))}. Use the full account path.");
        chosen.MouseDown();
        Settle();
    }

    /// <summary>Presses a key in the field (<c>"Enter"</c>, <c>"Escape"</c>, <c>"ArrowDown"</c>...).</summary>
    public void Press(string label, string key, int? nth = null)
    {
        Field(label, nth).KeyDown(new KeyboardEventArgs { Key = key, Code = key });
        Settle();
    }

    /// <summary>
    /// Chooses a file in a <c>FileUpload</c> / <c>InputFile</c> (the <paramref name="nth"/> one on the page) and
    /// waits until the page has read it.
    /// </summary>
    public void Upload(string fileName, string content, int nth = 0, string? contentType = null)
    {
        var inputs = App.FindComponents<InputFile>();
        if (nth >= inputs.Count) throw new UiTestException($"The page has {inputs.Count} file input(s); nth: {nth} does not exist.");
        inputs[nth].UploadFiles(InputFileContent.CreateFromText(content, fileName, null, contentType));
        Settle();
    }

    /// <summary>Like <see cref="Upload(string, string, int, string?)"/> with binary content.</summary>
    public void Upload(string fileName, byte[] content, int nth = 0, string? contentType = null)
    {
        var inputs = App.FindComponents<InputFile>();
        if (nth >= inputs.Count) throw new UiTestException($"The page has {inputs.Count} file input(s); nth: {nth} does not exist.");
        inputs[nth].UploadFiles(InputFileContent.CreateFromBinary(content, fileName, null, contentType));
        Settle();
    }

    // ------------------------------------------------------------------ clicking

    /// <summary>
    /// Clicks the button, link or tab with the given text (its visible text, <c>aria-label</c> or <c>title</c>;
    /// exact match first, else a unique one containing the text). Like a browser it then submits the form of a
    /// submit button and follows the <c>href</c> of a link (inside the area: the next page is rendered; outside:
    /// see <see cref="IsNotFound"/> and <see cref="Url"/>). Disabled controls cannot be clicked.
    /// </summary>
    public void Click(string text, int? nth = null)
    {
        var el = Clickable(text, nth);
        if (IsDisabled(el)) throw new UiTestException($"'{text}' is disabled{(el.GetAttribute("title") is { Length: > 0 } t ? $" ({t})" : "")}.");
        ClickElement(el);
    }

    /// <summary>Clicks the first element matching a CSS selector (use when there is no text to go by).</summary>
    public void ClickSelector(string cssSelector, int nth = 0)
    {
        var all = Query(cssSelector);
        if (nth >= all.Count) throw new UiTestException($"{all.Count} element(s) match \"{cssSelector}\"; nth: {nth} does not exist.");
        if (IsDisabled(all[nth])) throw new UiTestException($"\"{cssSelector}\" is disabled.");
        ClickElement(all[nth]);
    }

    /// <summary>True when a button, link or tab with this text exists in the current scope.</summary>
    public bool HasButton(string text) => ClickCandidates(text).Count > 0;

    /// <summary>True when the button, link or tab exists and is enabled.</summary>
    public bool IsEnabled(string text, int? nth = null) => !IsDisabled(Clickable(text, nth));

    /// <summary>
    /// Clicks the table row that contains <paramref name="text"/> (a row of a <c>DataTable</c> with
    /// <c>OnRowClick</c>). Only the rows of the current page of the table exist: filter or page first.
    /// </summary>
    public void ClickRow(string text, int? nth = null)
    {
        var rows = Query("tbody tr").Where(r => Norm(r.TextContent).Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rows.Count == 0) throw new UiTestException($"No table row contains '{text}'.");
        if (nth is null && rows.Count > 1) throw new UiTestException($"{rows.Count} table rows contain '{text}'. Pass nth: or use a more specific text.");
        rows[nth ?? 0].Click();
        Settle();
    }

    /// <summary>
    /// Clicks the button or link with the given text inside the table row that contains <paramref name="rowText"/>.
    /// </summary>
    public void ClickInRow(string rowText, string text)
    {
        var rows = Query("tbody tr").Where(r => Norm(r.TextContent).Contains(rowText, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rows.Count == 0) throw new UiTestException($"No table row contains '{rowText}'.");
        if (rows.Count > 1) throw new UiTestException($"{rows.Count} table rows contain '{rowText}'. Use a more specific text.");
        var matches = rows[0].QuerySelectorAll(ClickableSelector).Where(e => NamesOf(e).Any(n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase))).ToList();
        if (matches.Count == 0) matches = rows[0].QuerySelectorAll(ClickableSelector).Where(e => NamesOf(e).Any(n => n.Contains(text, StringComparison.OrdinalIgnoreCase))).ToList();
        if (matches.Count != 1) throw new UiTestException($"The row '{rowText}' has {matches.Count} controls named '{text}'.");
        if (IsDisabled(matches[0])) throw new UiTestException($"'{text}' in the row '{rowText}' is disabled.");
        ClickElement(matches[0]);
    }

    /// <summary>Submits a form (the only one in the current scope, or the one matching the selector), as Enter does.</summary>
    public void Submit(string formSelector = "form")
    {
        var forms = Query(formSelector);
        if (forms.Count != 1) throw new UiTestException($"{forms.Count} forms match \"{formSelector}\" in the current scope.");
        forms[0].Submit();
        Settle();
    }

    /// <summary>Closes the open dialog with Escape.</summary>
    public void PressEscape()
    {
        var dialog = Dialog ?? throw new UiTestException("No dialog is open.");
        dialog.KeyDown(new KeyboardEventArgs { Key = "Escape", Code = "Escape" });
        Settle();
    }

    private IElement Clickable(string text, int? nth)
    {
        var matches = ClickCandidates(text);
        if (matches.Count == 0)
        {
            var names = Query(ClickableSelector).Select(e => NamesOf(e).FirstOrDefault() ?? "").Where(n => n.Length > 0).Distinct().Take(60);
            throw new UiTestException($"Nothing to click is named '{text}'{(Dialog is not null && _scopes.Count == 0 ? $" in the open dialog '{DialogTitle}'" : "")}. Available: {string.Join(" | ", names)}");
        }
        if (nth is { } n)
            return n < matches.Count ? matches[n] : throw new UiTestException($"Only {matches.Count} control(s) are named '{text}'; nth: {n} does not exist.");
        if (matches.Count > 1)
            throw new UiTestException($"{matches.Count} controls are named '{text}'. Pass nth: or narrow the scope with Within(...).");
        return matches[0];
    }

    private List<IElement> ClickCandidates(string text)
    {
        var all = Query(ClickableSelector);
        var exact = all.Where(e => NamesOf(e).Any(n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase))).ToList();
        return exact.Count > 0 ? exact : all.Where(e => NamesOf(e).Any(n => n.Contains(text, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private static IEnumerable<string> NamesOf(IElement e)
    {
        string text = Norm(e.TextContent);
        if (text.Length > 0) yield return text;
        foreach (var attribute in new[] { "aria-label", "title", "value" })
            if (e.GetAttribute(attribute) is { Length: > 0 } v) yield return Norm(v);
    }

    private void ClickElement(IElement el)
    {
        // what a browser does with one click: the click handlers (bubbling), then the default action
        string? href = el.LocalName == "a" ? el.GetAttribute("href") : null;
        bool preventDefault = el.HasAttribute("blazor:onclick:preventdefault");
        bool submits = el.LocalName is "button" or "input" && (el.GetAttribute("type") ?? (el.LocalName == "button" ? "submit" : "")) == "submit";
        bool handled = HasClickHandler(el);
        string description = $"<{el.LocalName}> '{Norm(el.TextContent)}'";
        string? labelFor = el.LocalName == "label" ? el.GetAttribute("for") : null;
        string before = Nav.Uri;

        if (submits)
        {
            ClickSubmitButton(el, handled, description);
            return;
        }
        if (handled)
        {
            el.Click();
            Settle();
        }

        if (href is not null && !preventDefault)
        {
            if (Nav.Uri != before) return;                                       // the handler navigated already
            if (href.StartsWith('#') || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) return;
            Navigate(href);
        }
        else if (!handled && labelFor is not null)
        {
            throw new UiTestException($"{description} is the label of the file input #{labelFor}: use Upload(...).");
        }
        else if (!handled && el.LocalName != "summary")
        {
            throw new UiTestException($"{description} has no click handler.");
        }
    }

    /// <summary>
    /// Click handlers first, then the submit of the button's form: the enclosing one, or the one named by the
    /// <c>form="id"</c> attribute (a modal's footer button submitting the form in its body). bUnit submits the form
    /// by itself only when AngleSharp knows the button's form; otherwise the kit raises the submit.
    /// </summary>
    private void ClickSubmitButton(IElement el, bool handled, string description)
    {
        bool bunitSubmits = el switch
        {
            AngleSharp.Html.Dom.IHtmlButtonElement b => b.Form is not null,
            AngleSharp.Html.Dom.IHtmlInputElement i => i.Form is not null,
            _ => false,
        };
        if (bunitSubmits)
        {
            el.Click();
            Settle();
            return;
        }

        string? formId = el.GetAttribute("form");
        var forms = App.FindAll("form").ToList();
        var form = formId is { Length: > 0 } ? forms.FirstOrDefault(f => f.Id == formId) : el.Closest("form");
        int index = form is null ? -1 : forms.IndexOf(form);
        if (form is null && !handled)
            throw new UiTestException($"{description} is a submit button without a click handler and without a form{(formId is null ? "" : $" (there is no form with the id '{formId}')")}.");
        if (handled)
        {
            el.Click();
            Settle();
            if (form is null) return;
            forms = App.FindAll("form").ToList();                               // the click may have re-rendered
            form = formId is { Length: > 0 } ? forms.FirstOrDefault(f => f.Id == formId) : index < forms.Count ? forms[index] : null;
            if (form is null) return;                                           // the handler removed the form
        }
        if (!form!.HasAttribute("blazor:onsubmit")) throw new UiTestException($"The form of {description} has no submit handler.");
        form.Submit();
        Settle();
    }

    /// <summary>True when a click on the element reaches a handler: on itself or on an ancestor, unless propagation is stopped before.</summary>
    private static bool HasClickHandler(IElement el)
    {
        for (IElement? e = el; e is not null; e = e.ParentElement)
        {
            if (e.HasAttribute("blazor:onclick")) return true;
            if (e.HasAttribute("blazor:onclick:stoppropagation")) return false;
        }
        return false;
    }

    private static bool IsDisabled(IElement el) =>
        el.HasAttribute("disabled") || el.GetAttribute("aria-disabled") == "true" || el.Closest("fieldset[disabled]") is not null;

    private static void EnsureEnabled(IElement el, string label)
    {
        if (IsDisabled(el)) throw new UiTestException($"The field '{label}' is disabled.");
        if (el.HasAttribute("readonly")) throw new UiTestException($"The field '{label}' is read-only.");
    }

    // ------------------------------------------------------------------ tables

    /// <summary>
    /// The body rows of a table as cell texts: the table with the given caption (<c>DataTable.Caption</c>), or the
    /// first table of the current scope (a hand-written table is found by its <c>aria-label</c>). Only the rendered page of a paged table is returned.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> TableRows(string? caption = null) =>
        TableOf(caption).QuerySelectorAll("tbody tr").Where(r => !r.ClassList.Contains("table-empty"))
            .Select(r => (IReadOnlyList<string>)r.QuerySelectorAll("td, th").Select(c => Norm(c.TextContent)).ToList()).ToList();

    /// <summary>The column titles of the table (see <see cref="TableRows"/>).</summary>
    public IReadOnlyList<string> TableHeaders(string? caption = null) =>
        TableOf(caption).QuerySelectorAll("thead th").Select(c => Norm(c.TextContent)).ToList();

    private IElement TableOf(string? caption)
    {
        static string CaptionOf(IElement t) => Norm(t.QuerySelector("caption")?.TextContent ?? t.GetAttribute("aria-label") ?? "");
        var tables = Query("table");
        var table = caption is null ? tables.FirstOrDefault()
            : tables.FirstOrDefault(t => string.Equals(CaptionOf(t), caption, StringComparison.OrdinalIgnoreCase));
        return table ?? throw new UiTestException(caption is null ? "There is no table."
            : $"There is no table with the caption '{caption}'. Captions: {string.Join(" | ", tables.Select(CaptionOf))}");
    }

    // ------------------------------------------------------------------ text helpers

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Collapses whitespace and trims.</summary>
    public static string Norm(string? text) => Whitespace.Replace(text ?? "", " ").Trim();

    private static string LabelText(string text)
    {
        text = Norm(text);
        if (text.EndsWith('*')) text = text[..^1].TrimEnd();
        return text.TrimEnd(':').TrimEnd();
    }

    /// <summary>The text of a label without the text of controls nested in it (options of a select, for example).</summary>
    private static string OwnLabelText(IElement label)
    {
        if (label.QuerySelector("select, textarea, button") is null) return label.TextContent;
        var clone = (IElement)label.Clone(true);
        foreach (var nested in clone.QuerySelectorAll("select, textarea, button").ToList()) nested.Remove();
        return clone.TextContent;
    }

    private sealed class ScopeLease : IDisposable
    {
        private Stack<string>? _scopes;
        public ScopeLease(Stack<string> scopes) => _scopes = scopes;
        public void Dispose()
        {
            _scopes?.Pop();
            _scopes = null;
        }
    }
}
