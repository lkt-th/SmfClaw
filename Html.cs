using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SmfClaw;

/// <summary>A start or end tag located in the page source.</summary>
public sealed class Tag
{
    private static readonly Regex AttrPattern = new(
        @"([^\s=/>""'][^\s=/>]*)(?:\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>""']+)))?", RegexOptions.Compiled);

    public required string Name { get; init; }
    public required bool IsEnd { get; init; }
    public required int Start { get; init; }
    public required int End { get; init; }
    public bool SelfClosing { get; init; }
    public List<KeyValuePair<string, string?>> Attributes { get; } = [];

    public string? this[string name]
    {
        get => Attributes.FirstOrDefault(a => a.Key == name).Value;
        set
        {
            var i = Attributes.FindIndex(a => a.Key == name);
            if (value is null) { if (i >= 0) Attributes.RemoveAt(i); }
            else if (i >= 0) Attributes[i] = new(name, value);
            else Attributes.Add(new(name, value));
        }
    }

    public bool HasClass(string name) =>
        this["class"]?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(name) == true;

    public void ReadAttributes(string source)
    {
        foreach (Match m in AttrPattern.Matches(source))
        {
            var g = m.Groups[2].Success ? m.Groups[2] : m.Groups[3].Success ? m.Groups[3] : m.Groups[4];
            Attributes.Add(new(m.Groups[1].Value.ToLowerInvariant(), g.Success ? WebUtility.HtmlDecode(g.Value) : null));
        }
    }

    public override string ToString()
    {
        var sb = new StringBuilder("<").Append(Name);
        foreach (var (key, value) in Attributes)
        {
            sb.Append(' ').Append(key);
            if (value is not null)
                sb.Append("=\"").Append(value.Replace("&", "&amp;").Replace("\"", "&quot;")
                    .Replace("<", "&lt;").Replace(">", "&gt;")).Append('"');
        }
        return sb.Append(SelfClosing ? " />" : ">").ToString();
    }
}

/// <summary>
/// Small tag scanner. It leaves text between tags untouched, which is all this
/// job needs and avoids a dependency on an HTML parser package.
/// </summary>
public static class Html
{
    // As in browsers, a quote only starts a quoted value right after '='.
    private static readonly Regex TagPattern = new(
        @"<!--.*?-->|<(?<end>/)?(?<name>[a-zA-Z][\w:-]*)(?<attrs>(?>=\s*""[^""]*""|=\s*'[^']*'|[^>])*)>",
        RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>Contents of these are not markup, so they are skipped over.</summary>
    private static readonly HashSet<string> RawText = ["script", "style", "textarea", "title"];

    public static IEnumerable<Tag> Tags(string html)
    {
        var pos = 0;
        while (TagPattern.Match(html, pos) is { Success: true } m)
        {
            pos = m.Index + m.Length;
            if (!m.Groups["name"].Success) continue; // comment
            var attrs = m.Groups["attrs"].Value;
            var tag = new Tag
            {
                Name = m.Groups["name"].Value.ToLowerInvariant(),
                IsEnd = m.Groups["end"].Success,
                Start = m.Index,
                End = pos,
                SelfClosing = attrs.EndsWith('/'),
            };
            if (!tag.IsEnd) tag.ReadAttributes(attrs);
            yield return tag;
            if (!tag.IsEnd && RawText.Contains(tag.Name)) pos = CloseIndex(html, tag);
        }
    }

    /// <summary>Position of the matching end tag for an element that cannot nest.</summary>
    public static int CloseIndex(string html, Tag tag)
    {
        var i = html.IndexOf("</" + tag.Name, tag.End, StringComparison.OrdinalIgnoreCase);
        return i < 0 ? html.Length : i;
    }

    /// <summary>Tags inside the first element matched, or null when there is none.</summary>
    public static List<Tag>? Inside(IReadOnlyList<Tag> tags, Func<Tag, bool> match)
    {
        List<Tag>? found = null;
        var depth = 0;
        var name = "";
        foreach (var t in tags)
        {
            if (found is null)
            {
                if (t.IsEnd || !match(t)) continue;
                (found, name, depth) = ([], t.Name, 1);
                continue;
            }
            if (t.Name == name && !t.SelfClosing && (depth += t.IsEnd ? -1 : 1) == 0) break;
            found.Add(t);
        }
        return found;
    }
}
