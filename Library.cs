using System.Net;
using System.Text.RegularExpressions;

namespace SmfClaw;

public sealed record SavedTopic(int Id, string Title, int Pages, DateTime Saved, string Path);

/// <summary>Reads back, and deletes from, what is in an output folder.</summary>
public static class Library
{
    /// <summary>The link of one line of index.html; also matches the plain list that versions up to 1.2.0 wrote.</summary>
    public static readonly Regex IndexItem = new(@"<li><a href=""((?:board|topic)_(\d+)_0\.html)"">(.*?)</a>",
        RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>Topics listed in the folder's index, most recently saved first.</summary>
    public static List<SavedTopic> Topics(string folder)
    {
        var index = Path.Combine(folder, "index.html");
        if (!File.Exists(index)) return [];
        var pages = Directory.EnumerateFiles(folder, "topic_*.html")
            .GroupBy(f => Path.GetFileName(f).Split('_')[1]).ToDictionary(g => g.Key, g => g.Count());
        return IndexItem.Matches(File.ReadAllText(index))
            .Where(m => m.Groups[1].Value.StartsWith("topic_") && pages.ContainsKey(m.Groups[2].Value))
            .Select(m =>
            {
                var path = Path.Combine(folder, m.Groups[1].Value);
                return new SavedTopic(int.Parse(m.Groups[2].Value), WebUtility.HtmlDecode(m.Groups[3].Value),
                    pages[m.Groups[2].Value], File.GetLastWriteTime(path), path);
            })
            .OrderByDescending(t => t.Saved).ToList();
    }

    private static readonly Regex Asset = new(@"assets/([0-9a-f]{16}\.\w+)", RegexOptions.Compiled);
    private static readonly Regex TopicLink = new(@"href=""(?:old_)?topic_(\d+)_(\d+)(?:_[\d-]+)?\.html", RegexOptions.Compiled);

    /// <summary>
    /// Deletes topics with their cached pages, earlier post versions, and the pictures and attachments no other
    /// page uses. Links to them from other saved pages go to the forum instead. The index changes last, so a
    /// stopped or failed run can be repeated. Returns the number of files removed.
    /// </summary>
    /// <param name="remove">Removes one file, given its full path.</param>
    public static int Delete(string folder, IReadOnlySet<int> topics, Action<string> remove, CancellationToken ct)
    {
        folder = Path.GetFullPath(folder);
        var (cache, assets) = (Path.Combine(folder, "_cache"), Path.Combine(folder, "assets"));
        var pages = Find(folder);

        // Stylesheets stay: they are the theme's, and may use each other.
        var unused = pages.SelectMany(f => Asset.Matches(File.ReadAllText(f))).Select(m => m.Groups[1].Value)
            .Where(n => !n.EndsWith(".css")).ToHashSet();
        var owner = Path.Combine(cache, "forum.txt");
        var forum = File.Exists(owner) ? WebUtility.HtmlEncode(File.ReadAllText(owner)) : null;
        foreach (var file in Directory.GetFiles(folder, "*.html").Except(pages).Where(f => Path.GetFileName(f) != "index.html"))
        {
            ct.ThrowIfCancellationRequested();
            var html = File.ReadAllText(file);
            unused.ExceptWith(Asset.Matches(html).Select(m => m.Groups[1].Value));
            if (forum is null) continue;
            var changed = TopicLink.Replace(html, m => topics.Contains(int.Parse(m.Groups[1].Value))
                ? $"href=\"{forum}?topic={m.Groups[1].Value}.{m.Groups[2].Value}" : m.Value);
            if (changed == html) continue;
            var saved = File.GetLastWriteTimeUtc(file); // shown as the time the topic was downloaded
            Write(file, changed);
            File.SetLastWriteTimeUtc(file, saved);
        }
        if (unused.Count > 0 && Directory.Exists(assets))
            foreach (var style in Directory.EnumerateFiles(assets, "*.css"))
            {
                var css = File.ReadAllText(style);
                unused.RemoveWhere(css.Contains);
            }

        var count = 0;
        foreach (var file in unused.Select(n => Path.Combine(assets, n)).Where(File.Exists).Concat(Find(cache)).Concat(pages))
        {
            ct.ThrowIfCancellationRequested();
            remove(file);
            count++;
        }
        WriteIndex(folder, new Dictionary<string, string>(), topics);
        return count;

        List<string> Find(string where) => !Directory.Exists(where) ? [] : topics.SelectMany(id =>
            Directory.GetFiles(where, $"topic_{id}_*.html").Concat(Directory.GetFiles(where, $"old_topic_{id}_*.html"))).ToList();
    }

    /// <summary>
    /// Writes index.html: what it listed before, plus the added first pages (file name and title), without the
    /// removed topics. Most recently saved first.
    /// </summary>
    public static void WriteIndex(string folder, IReadOnlyDictionary<string, string> added, IReadOnlySet<int> removed)
    {
        var path = Path.Combine(folder, "index.html");
        var titles = new Dictionary<string, string>();
        if (File.Exists(path))
            foreach (Match m in IndexItem.Matches(File.ReadAllText(path)))
                if (!(m.Groups[1].Value.StartsWith("topic_") && removed.Contains(int.Parse(m.Groups[2].Value))))
                    titles[m.Groups[1].Value] = WebUtility.HtmlDecode(m.Groups[3].Value);
        foreach (var (file, title) in added) titles[file] = title;

        var pages = Directory.EnumerateFiles(folder, "*_*.html").GroupBy(f => Stem(Path.GetFileName(f))).ToDictionary(g => g.Key, g => g.Count());
        var items = titles.Select(t => (File: t.Key, Title: t.Value, Pages: pages.GetValueOrDefault(Stem(t.Key)),
            Saved: File.GetLastWriteTime(Path.Combine(folder, t.Key)))).OrderByDescending(t => t.Saved).ToList();
        var boards = items.Where(t => t.File.StartsWith("board_")).ToList();
        var topics = items.Except(boards).ToList();
        var owner = Path.Combine(folder, "_cache", "forum.txt");
        var host = WebUtility.HtmlEncode(File.Exists(owner) && Uri.TryCreate(File.ReadAllText(owner), UriKind.Absolute, out var forum) ? forum.Host : "SmfClaw");
        Write(path, $"""
            <!DOCTYPE html>
            <html lang="th">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="light dark">
            <title>{host}</title>
            <style>{IndexStyle}</style>
            </head>
            <body>
            <h1>{host}</h1>
            {Section("บอร์ด", boards)}{Section("กระทู้", topics)}{(items.Count == 0 ? "<p>ยังไม่มีกระทู้ที่เก็บไว้ ดาวน์โหลดกระทู้แล้วรายชื่อจะแสดงที่นี่</p>\n" : "")}</body>
            </html>
            """);

        static string Stem(string file) => file[..file.LastIndexOf('_')];

        static string Section(string name, List<(string File, string Title, int Pages, DateTime Saved)> items) => items.Count == 0 ? "" :
            $"<h2>{name} <small>{items.Count:N0} รายการ</small></h2>\n<ul>\n{string.Join("\n", items.Select(Item))}\n</ul>\n";

        // The bar before a title is a book's spine: the more pages, the thicker, up to about 100 pages.
        static string Item((string File, string Title, int Pages, DateTime Saved) t) =>
            $"<li><a href=\"{t.File}\">{WebUtility.HtmlEncode(t.Title)}</a>"
            + $"<i style=\"width:{Math.Min(24, 3 + (int)(3 * Math.Log2(Math.Max(1, t.Pages))))}px\"></i>"
            + $"<span>{t.Pages:N0} หน้า</span><time>{t.Saved.Day} {Months[t.Saved.Month - 1]} {t.Saved.Year}</time></li>";
    }

    // Spelled out, because the command line runs without Thai culture data.
    private static readonly string[] Months = ["ม.ค.", "ก.พ.", "มี.ค.", "เม.ย.", "พ.ค.", "มิ.ย.", "ก.ค.", "ส.ค.", "ก.ย.", "ต.ค.", "พ.ย.", "ธ.ค."];

    private const string IndexStyle = """

        :root { color-scheme: light dark; --paper: #eef4f4; --ink: #12302f; --quiet: #4a6665; --line: #cbdcdb; --spine: #0d7f7c; --lift: #fff; }
        @media (prefers-color-scheme: dark) {
          :root { --paper: #122322; --ink: #dfeceb; --quiet: #9db7b5; --line: #2b4442; --spine: #4fbdb6; --lift: #1b3231; }
        }
        body { margin: 0 auto; max-width: 56rem; padding: clamp(1.5rem, 5vw, 4rem) clamp(1rem, 4vw, 2rem);
          background: var(--paper); color: var(--ink); font: 1rem/1.6 "Leelawadee UI", "Noto Sans Thai", Thonburi, sans-serif; }
        h1 { margin: 0; font-size: clamp(1.75rem, 6vw, 3rem); line-height: 1.2; overflow-wrap: anywhere; }
        h2 { margin: 2.5rem 0 .5rem; font-size: 1.25rem; }
        small { margin-left: .5rem; font-size: .875rem; font-weight: 400; color: var(--quiet); }
        ul { margin: 0; padding: 0; list-style: none; border-top: 1px solid var(--line); }
        li { position: relative; display: grid; grid-template-columns: 24px 1fr 5.5rem 7rem; column-gap: 1rem; align-items: center;
          padding: .7rem .5rem; border-bottom: 1px solid var(--line); }
        li:hover { background: var(--lift); }
        li > * { grid-row: 1; }
        i { grid-column: 1; height: 1.75rem; border-radius: 2px; background: var(--spine); }
        a { grid-column: 2; min-width: 0; overflow-wrap: anywhere; color: inherit; font-weight: 600; text-decoration: none; }
        a::after { content: ""; position: absolute; inset: 0; }
        a:hover { text-decoration: underline; text-underline-offset: .25em; }
        a:visited { color: var(--quiet); }
        a:focus-visible { outline: none; }
        a:focus-visible::after { outline: 2px solid var(--spine); outline-offset: -2px; }
        span, time { font-size: .875rem; color: var(--quiet); text-align: right; font-variant-numeric: tabular-nums; }
        @media (max-width: 36rem) {
          li { grid-template-columns: 24px auto 1fr; }
          a { grid-column: 2 / -1; }
          i { grid-row: 1 / 3; height: 100%; }
          span, time { grid-row: 2; text-align: left; }
        }

        """;

    private static void Write(string path, string text)
    {
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
