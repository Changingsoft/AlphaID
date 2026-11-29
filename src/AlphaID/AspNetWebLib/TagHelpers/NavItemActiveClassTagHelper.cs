using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace AspNetWebLib.TagHelpers;

/// <summary>
/// Marks the current navigation item with Tabler's <c>active</c> class and an
/// <c>aria-current="page"</c> accessibility marker.
/// Use <c>asp-path</c> to match by URL path, or <c>asp-active-page</c> to match
/// by Razor page name (handy when the route contains ids/anchors).
/// </summary>
[HtmlTargetElement("*", Attributes = "asp-path")]
[HtmlTargetElement("*", Attributes = "asp-active-page")]
public class NavItemActiveClassTagHelper : TagHelper
{
    /// <summary>
    /// Path to match. Must start with "/"; a trailing "!" means exact match,
    /// otherwise a segment-boundary prefix match is used.
    /// </summary>
    [HtmlAttributeName("asp-path")]
    public string? Path { get; set; }

    /// <summary>
    /// Razor page name to match, e.g. <c>Index</c> or <c>Secrets</c>.
    /// </summary>
    [HtmlAttributeName("asp-active-page")]
    public string? ActivePage { get; set; }

    [HtmlAttributeNotBound]
    [ViewContext]
    public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (!IsMatch()) return;

        // Merge with any existing classes; never duplicate "active".
        var classes = (output.Attributes["class"]?.Value?.ToString() ?? string.Empty)
            .Split(' ', System.StringSplitOptions.RemoveEmptyEntries)
            .ToList();
        if (!classes.Contains("active", System.StringComparer.Ordinal))
            classes.Add("active");
        output.Attributes.SetAttribute("class", string.Join(' ', classes));

        // WAI-ARIA: identify the current page for assistive technology.
        if (!output.Attributes.ContainsName("aria-current"))
            output.Attributes.SetAttribute("aria-current", "page");
    }

    private bool IsMatch()
    {
        if (!string.IsNullOrEmpty(ActivePage))
        {
            var page = ViewContext.RouteData.Values["page"]?.ToString()
                       ?? ViewContext.HttpContext.Request.Path.Value
                       ?? string.Empty;
            return page.Equals(ActivePage, System.StringComparison.OrdinalIgnoreCase)
                   || page.EndsWith("/" + ActivePage, System.StringComparison.OrdinalIgnoreCase)
                   || page.EndsWith("/" + ActivePage + ".cshtml", System.StringComparison.OrdinalIgnoreCase);
        }

        var current = ViewContext.HttpContext.Request.Path.Value;
        if (string.IsNullOrEmpty(current) || string.IsNullOrEmpty(Path)) return false;

        var exact = Path.EndsWith('!');
        var target = Normalize(exact ? Path[..^1] : Path);
        var path = Normalize(current);

        return exact
            ? string.Equals(target, path, System.StringComparison.OrdinalIgnoreCase)
            : path.Equals(target, System.StringComparison.OrdinalIgnoreCase)
              || (target != "/" && path.StartsWith(target + "/", System.StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string value)
    {
        var v = value.TrimEnd('/');
        return v.Length == 0 ? "/" : v;
    }
}
