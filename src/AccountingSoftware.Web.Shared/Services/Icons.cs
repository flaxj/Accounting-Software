namespace AccountingSoftware.Web.Shared.Services;

/// <summary>
/// Inline SVG icon set (24x24, stroked, no external assets). Each value is the inner markup of the
/// <c>&lt;svg&gt;</c>; render with the <c>Icon</c> component: <c>&lt;Icon Name="bank" /&gt;</c>.
/// </summary>
public static class Icons
{
    public static IReadOnlyDictionary<string, string> All { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["dot"] = "<circle cx='12' cy='12' r='3'/>",
        ["home"] = "<path d='M3 11l9-8 9 8'/><path d='M5 10v10h14V10'/><path d='M10 20v-6h4v6'/>",
        ["book"] = "<path d='M4 4h11a3 3 0 0 1 3 3v13H7a3 3 0 0 1-3-3z'/><path d='M4 17a3 3 0 0 1 3-3h11'/>",
        ["ledger"] = "<rect x='4' y='3' width='16' height='18' rx='2'/><path d='M8 8h8M8 12h8M8 16h5'/>",
        ["accounts"] = "<path d='M6 3v18'/><path d='M6 7h6M6 12h10M6 17h8'/><circle cx='14' cy='7' r='1.6'/><circle cx='18' cy='12' r='1.6'/><circle cx='16' cy='17' r='1.6'/>",
        ["invoice"] = "<path d='M6 3h12v18l-3-2-3 2-3-2-3 2z'/><path d='M9 8h6M9 12h6'/>",
        ["people"] = "<circle cx='9' cy='8' r='3'/><path d='M3 20c0-3.3 2.7-6 6-6s6 2.7 6 6'/><circle cx='17' cy='9' r='2.3'/><path d='M16 14.2c2.8.3 5 2.7 5 5.8'/>",
        ["bank"] = "<path d='M3 10l9-6 9 6'/><path d='M5 10v8M9.5 10v8M14.5 10v8M19 10v8'/><path d='M3 21h18M4 18h16'/>",
        ["reconcile"] = "<path d='M4 7h13l-3-3'/><path d='M20 17H7l3 3'/><path d='M9 12l2 2 4-4'/>",
        ["import"] = "<path d='M12 3v12'/><path d='M7 10l5 5 5-5'/><path d='M4 20h16'/>",
        ["export"] = "<path d='M12 15V3'/><path d='M7 8l5-5 5 5'/><path d='M4 20h16'/>",
        ["download"] = "<path d='M12 3v12'/><path d='M7 10l5 5 5-5'/><path d='M4 20h16'/>",
        ["upload"] = "<path d='M12 15V3'/><path d='M7 8l5-5 5 5'/><path d='M4 20h16'/>",
        ["chart"] = "<path d='M4 20V4'/><path d='M4 20h16'/><rect x='7' y='11' width='3' height='6'/><rect x='12' y='7' width='3' height='10'/><rect x='17' y='13' width='3' height='4'/>",
        ["line"] = "<path d='M4 20V4'/><path d='M4 20h16'/><path d='M6 15l4-4 3 3 6-7'/>",
        ["pie"] = "<path d='M12 3a9 9 0 1 0 9 9h-9z'/><path d='M15 3.5A9 9 0 0 1 20.5 9H15z'/>",
        ["report"] = "<path d='M6 3h9l4 4v14H6z'/><path d='M15 3v4h4'/><path d='M9 12h7M9 16h7'/>",
        ["budget"] = "<circle cx='12' cy='12' r='9'/><path d='M12 7v5l3 2'/>",
        ["calendar"] = "<rect x='4' y='5' width='16' height='16' rx='2'/><path d='M4 10h16M8 3v4M16 3v4'/>",
        ["schedule"] = "<rect x='4' y='5' width='16' height='16' rx='2'/><path d='M4 10h16M8 3v4M16 3v4'/><path d='M9 15l2 2 4-4'/>",
        ["invest"] = "<path d='M3 17l6-6 4 4 8-8'/><path d='M15 7h6v6'/>",
        ["shield"] = "<path d='M12 3l8 3v6c0 4.5-3.2 8-8 9-4.8-1-8-4.5-8-9V6z'/><path d='M9 12l2 2 4-4'/>",
        ["audit"] = "<circle cx='11' cy='11' r='6'/><path d='M20 20l-4.5-4.5'/><path d='M8.5 11l2 2 3-3.5'/>",
        ["trail"] = "<path d='M5 4v16'/><circle cx='5' cy='7' r='2'/><circle cx='5' cy='13' r='2'/><path d='M10 7h9M10 13h9M10 18h6'/>",
        ["settings"] = "<circle cx='12' cy='12' r='3'/><path d='M12 3v3M12 18v3M3 12h3M18 12h3M5.6 5.6l2.1 2.1M16.3 16.3l2.1 2.1M5.6 18.4l2.1-2.1M16.3 7.7l2.1-2.1'/>",
        ["user"] = "<circle cx='12' cy='8' r='4'/><path d='M4 21c0-4.4 3.6-8 8-8s8 3.6 8 8'/>",
        ["save"] = "<path d='M5 3h11l3 3v15H5z'/><path d='M8 3v6h7V3'/><rect x='8' y='13' width='8' height='6'/>",
        ["plus"] = "<path d='M12 5v14M5 12h14'/>",
        ["edit"] = "<path d='M4 20h4L19 9l-4-4L4 16z'/><path d='M13 7l4 4'/>",
        ["trash"] = "<path d='M4 7h16'/><path d='M9 7V4h6v3'/><path d='M6 7l1 14h10l1-14'/>",
        ["check"] = "<path d='M5 12l5 5 9-10'/>",
        ["close"] = "<path d='M6 6l12 12M18 6L6 18'/>",
        ["warning"] = "<path d='M12 3l10 18H2z'/><path d='M12 10v5'/><circle cx='12' cy='18' r='.6'/>",
        ["info"] = "<circle cx='12' cy='12' r='9'/><path d='M12 11v6'/><circle cx='12' cy='7.5' r='.6'/>",
        ["search"] = "<circle cx='11' cy='11' r='6'/><path d='M20 20l-4.5-4.5'/>",
        ["lock"] = "<rect x='5' y='11' width='14' height='10' rx='2'/><path d='M8 11V8a4 4 0 0 1 8 0v3'/>",
        ["print"] = "<path d='M7 8V3h10v5'/><rect x='4' y='8' width='16' height='9' rx='2'/><rect x='7' y='14' width='10' height='7'/>",
        ["folder"] = "<path d='M3 6h6l2 2h10v11H3z'/>",
        ["calculator"] = "<rect x='5' y='3' width='14' height='18' rx='2'/><path d='M8 7h8'/><path d='M8 12h.01M12 12h.01M16 12h.01M8 16h.01M12 16h.01M16 16h.01'/>",
        ["tag"] = "<path d='M3 12V4h8l10 10-8 8z'/><circle cx='7.5' cy='8.5' r='1.3'/>",
        ["chevron-right"] = "<path d='M9 6l6 6-6 6'/>",
        ["chevron-down"] = "<path d='M6 9l6 6 6-6'/>",
        ["refresh"] = "<path d='M20 11a8 8 0 0 0-14-4L4 9'/><path d='M4 4v5h5'/><path d='M4 13a8 8 0 0 0 14 4l2-2'/><path d='M20 20v-5h-5'/>",
        ["empty"] = "<rect x='4' y='6' width='16' height='13' rx='2'/><path d='M4 11h5l1 2h4l1-2h5'/>",
    };

    /// <summary>The inner SVG markup of an icon; the dot for unknown names.</summary>
    public static string Markup(string? name) => name is not null && All.TryGetValue(name, out var m) ? m : All["dot"];
}
