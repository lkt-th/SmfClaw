using System.Net;
using System.Text.RegularExpressions;

namespace SmfClaw;

public sealed record SavedTopic(int Id, string Title, int Pages, DateTime Saved, string Path);

/// <summary>Reads back what is in an output folder.</summary>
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
}
