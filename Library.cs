using System.Net;
using System.Text.RegularExpressions;

namespace SmfClaw;

public sealed record SavedTopic(int Id, string Title, int Pages, DateTime Saved, string Path);

/// <summary>Reads back, and deletes from, what is in an output folder.</summary>
public static class Library
{
    /// <summary>One line of index.html, as Exporter writes it.</summary>
    public static readonly Regex IndexItem = new(@"<li><a href=""((?:board|topic)_(\d+)_0\.html)"">(.*?)</a></li>",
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
        var index = Path.Combine(folder, "index.html");
        if (File.Exists(index))
            Write(index, Regex.Replace(IndexItem.Replace(File.ReadAllText(index), m =>
                m.Groups[1].Value.StartsWith("topic_") && topics.Contains(int.Parse(m.Groups[2].Value)) ? "" : m.Value), @"\n{2,}", "\n"));
        return count;

        List<string> Find(string where) => !Directory.Exists(where) ? [] : topics.SelectMany(id =>
            Directory.GetFiles(where, $"topic_{id}_*.html").Concat(Directory.GetFiles(where, $"old_topic_{id}_*.html"))).ToList();

        static void Write(string path, string text)
        {
            File.WriteAllText(path + ".tmp", text);
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }
}
