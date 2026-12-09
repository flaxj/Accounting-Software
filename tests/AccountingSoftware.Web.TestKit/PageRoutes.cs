using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;

namespace AccountingSoftware.Web.TestKit;

/// <summary>Builds the URL of a routed page from its <c>@page</c> templates.</summary>
public static class PageRoutes
{
    private static readonly Regex Parameter = new(@"\{\*?(?<name>[A-Za-z_][A-Za-z0-9_]*)(:[^}?]+)?(?<optional>\?)?\}", RegexOptions.Compiled);

    /// <summary>The <c>@page</c> templates of a component.</summary>
    public static IReadOnlyList<string> TemplatesOf(Type page) =>
        page.GetCustomAttributes<RouteAttribute>(inherit: false).Select(r => r.Template).ToList();

    /// <summary>
    /// The URL of <paramref name="page"/> with the route values of <paramref name="routeValues"/> (an anonymous
    /// object or a dictionary; names are case-insensitive). The template whose parameters are exactly the given
    /// values is used; without values, the first template without parameters.
    /// </summary>
    public static string UrlOf(Type page, object? routeValues = null)
    {
        var templates = TemplatesOf(page);
        if (templates.Count == 0) throw new UiTestException($"{page.Name} has no @page route; it is not a page.");
        var values = ToDictionary(routeValues);
        foreach (var template in templates.OrderBy(t => t.Length))
        {
            var names = Parameter.Matches(template).Select(m => m.Groups["name"].Value).ToList();
            if (names.Count != values.Count || !names.All(values.ContainsKey)) continue;
            return Parameter.Replace(template, m => Uri.EscapeDataString(Format(values[m.Groups["name"].Value])));
        }
        throw new UiTestException(values.Count == 0
            ? $"Every route of {page.Name} has parameters ({string.Join(", ", templates)}): pass a URL or use RenderPageWith."
            : $"No route of {page.Name} ({string.Join(", ", templates)}) takes exactly the values {string.Join(", ", values.Keys)}.");
    }

    private static Dictionary<string, object?> ToDictionary(object? values)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        switch (values)
        {
            case null: break;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                foreach (var kv in pairs) result[kv.Key] = kv.Value;
                break;
            default:
                foreach (var p in values.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)) result[p.Name] = p.GetValue(values);
                break;
        }
        return result;
    }

    internal static string Format(object? value) => value switch
    {
        null => "",
        string s => s,
        Guid g => g.ToString("D"),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}
