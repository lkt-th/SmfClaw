using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SmfClaw;

public readonly record struct PageKey(string Kind, int Id, int Offset)
{
    public string FileName => $"{Kind}_{Id}_{Offset}.html";
    public Uri Url(Uri forum) => new($"{forum}?{Kind}={Id}.{Offset}");
}

public sealed class ForumPage
{
    // Matches both index.php?topic=5.20 and index.php/topic,5.20.html
    public static readonly Regex Link = new(@"[?/;&](topic|board)[=,](\d{1,9})(?:\.(msg\d{1,9}|new|\d{1,9}))?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex MessageId = new(@"^(?:msg_?|subject_)(\d{1,9})$", RegexOptions.Compiled);

    public List<int> MessageIds { get; }
    /// <summary>Each post with the content that counts as its version; empty when the theme hides where that is.</summary>
    public IEnumerable<(int Id, string Body)> Versions => MessageIds.Select(id => (id, _bodies.Value.GetValueOrDefault(id, "")));
    private readonly Lazy<Dictionary<int, string>> _bodies;
    public List<int> TopicIds { get; }
    public string Title { get; }
    private readonly List<Tag> _tags;

    public ForumPage(string html)
    {
        _tags = Html.Tags(html).ToList();
        MessageIds = _tags.Select(t => MessageId.Match(t["id"] ?? "")).Where(m => m.Success)
            .Select(m => int.Parse(m.Groups[1].Value)).Distinct().ToList();
        _bodies = new(() => Bodies(html));
        // The fallback covers themes without the standard #messageindex wrapper.
        var area = Html.Inside(_tags, t => t["id"] == "messageindex") ?? SubjectLinks().ToList();
        TopicIds = Links(area, "topic").Select(l => l.Id).Distinct().ToList();
        var title = _tags.FirstOrDefault(t => t is { Name: "title", IsEnd: false });
        Title = title is null ? "" : WebUtility.HtmlDecode(html[title.End..Html.CloseIndex(html, title)]).Trim();
    }

    /// <summary>Number of the post whose text this element holds.</summary>
    public static int? BodyId(Tag tag) =>
        !tag.IsEnd && tag["id"] is { } id && id.StartsWith("msg_") && int.TryParse(id.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>Text, links and pictures of each post.</summary>
    private Dictionary<int, string> Bodies(string html)
    {
        var bodies = new Dictionary<int, string>();
        for (var i = 0; i < _tags.Count; i++)
        {
            // Some forums insert blocks that repeat the number of the post above; the first is the post.
            if (BodyId(_tags[i]) is not { } id || bodies.ContainsKey(id)) continue;
            var (name, depth, quote) = (_tags[i].Name, 1, 0);
            var text = new StringBuilder();
            for (var j = i + 1; j < _tags.Count; j++)
            {
                var tag = _tags[j];
                if (quote == 0) text.Append(html, _tags[j - 1].End, tag.Start - _tags[j - 1].End).Append(' ');
                if (tag.Name == name && !tag.SelfClosing) depth += tag.IsEnd ? -1 : 1;
                if (depth == 0)
                {
                    bodies[id] = Regex.Replace(WebUtility.HtmlDecode(text.ToString()), @"\s+", " ").Trim();
                    break;
                }
                // Quote headers show dates such as "today", which change by themselves.
                if (quote > 0) { if (depth < quote) quote = 0; }
                else if (!tag.IsEnd && tag.Name == name && tag.HasClass("quoteheader")) quote = depth;
                else if (!tag.IsEnd && (tag["src"] ?? tag["href"]) is { } link && !link.Contains("action="))
                    text.Append(Exporter.SessionId.Replace(link, "")).Append(' ');
            }
        }
        return bodies;
    }

    private IEnumerable<Tag> SubjectLinks()
    {
        for (var i = 1; i < _tags.Count; i++)
            if (_tags[i].Name == "a" && _tags[i - 1] is { Name: "span", IsEnd: false } s
                && s["id"]?.StartsWith("msg_") == true)
                yield return _tags[i];
    }

    private static IEnumerable<(int Id, string Position)> Links(IEnumerable<Tag> tags, string kind) =>
        from t in tags
        where t is { Name: "a", IsEnd: false }
        let m = Link.Match(t["href"] ?? "")
        where m.Success && m.Groups[1].Value.Equals(kind, StringComparison.OrdinalIgnoreCase)
        select (int.Parse(m.Groups[2].Value), m.Groups[3].Value);

    public int? NextOffset(PageKey page) =>
        Offsets(page).Where(o => o > page.Offset).Select(o => (int?)o).Min();

    /// <summary>Offset of the last page, which SMF always links to.</summary>
    public int LastOffset(PageKey page) => Offsets(page).Append(page.Offset).Max();

    private IEnumerable<int> Offsets(PageKey page)
    {
        var nav = _tags.Where(t => t.HasClass("navPages"))
            .Concat(Html.Inside(_tags, t => t.HasClass("pagelinks")) ?? []);
        return Links(nav, page.Kind).Where(l => l.Id == page.Id)
            .Select(l => int.TryParse(l.Position, out var o) ? o : -1);
    }
}

public sealed class Exporter
{
    private static readonly Regex CssUrl = new(@"url\(\s*['""]?([^'"")]+)['""]?\s*\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CssImport = new(@"@import\s+['""]([^'""]+)['""]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    internal static readonly Regex SessionId = new(@"PHPSESSID=[^;&#]*[;&]?", RegexOptions.Compiled);
    private static readonly Regex Action = new(@"[?;&]action=|/action,", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly HashSet<string> DropElement = ["script", "noscript", "textarea", "button"];
    private static readonly HashSet<string> DropTag = ["form", "input", "base"];
    private static readonly HashSet<string> DropRel = ["search", "alternate", "canonical", "prev", "next", "contents", "index", "help"];
    private static readonly Dictionary<string, string> Extensions = new()
    {
        ["image/jpeg"] = ".jpg", ["image/png"] = ".png", ["image/gif"] = ".gif", ["image/webp"] = ".webp",
        ["image/svg+xml"] = ".svg", ["text/css"] = ".css", ["image/x-icon"] = ".ico",
        ["image/vnd.microsoft.icon"] = ".ico", ["application/pdf"] = ".pdf", ["application/zip"] = ".zip",
    };

    private readonly Options _options;
    private readonly ForumClient _client;
    private readonly string _cache, _assets;
    private readonly Dictionary<PageKey, string> _pages = [];
    private readonly Dictionary<int, PageKey> _messagePage = [];
    private readonly Dictionary<PageKey, Task<ForumPage>> _loads = [];
    private readonly Dictionary<string, string> _savedAssets;
    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _assetNames = [];
    private readonly ConcurrentQueue<Task> _styles = [];
    private readonly ConcurrentQueue<string> _failed = [];
    /// <summary>Earlier versions of pages, kept because they hold posts since edited or deleted.</summary>
    private readonly List<(string File, PageKey Key, string Saved)> _old = [];
    /// <summary>Earlier versions of posts, newest first.</summary>
    private readonly Dictionary<int, List<(string File, string Saved)>> _versions = [];
    private Action _showBuild = () => { };
    private int _files, _filesDone;

    public Exporter(Options options, ForumClient client)
    {
        (_options, _client) = (options, client);
        _cache = Directory.CreateDirectory(Path.Combine(options.Out, "_cache")).FullName;
        _assets = Directory.CreateDirectory(Path.Combine(options.Out, "assets")).FullName;
        _savedAssets = Directory.EnumerateFiles(_assets).Select(f => Path.GetFileName(f)!).Where(f => !f.EndsWith(".tmp"))
            .GroupBy(f => f.Split('.')[0]).ToDictionary(g => g.Key, g => g.First());
        // Cached pages are named by number only, so two forums must not share a folder.
        var owner = Path.Combine(_cache, "forum.txt");
        if (!File.Exists(owner)) File.WriteAllText(owner, options.BaseUrl.AbsoluteUri);
        else if (File.ReadAllText(owner) is var other && other != options.BaseUrl.AbsoluteUri)
            throw new FetchException($"{Path.GetFullPath(options.Out)} already holds pages from {other}; choose another folder with --out");
    }

    public async Task<int> RunAsync(CancellationToken outer)
    {
        // Ends downloads that were started ahead but turned out not to be needed.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(outer);
        try { return await ExportAsync(stop.Token); }
        finally
        {
            _showBuild = () => { };
            stop.Cancel();
        }
    }

    private async Task<int> ExportAsync(CancellationToken ct)
    {
        var topics = _options.Topics.Distinct().ToList();
        var seen = topics.ToHashSet();
        foreach (var board in _options.Boards)
        {
            Console.WriteLine($"Board {board}: listing topics");
            Progress.Start(_client.BytesReceived);
            await foreach (var (_, page) in WalkAsync("board", board, 0, 1, ct))
            {
                topics.AddRange(page.TopicIds.Where(seen.Add));
                if (_options.MaxTopics > 0 && topics.Count >= _options.MaxTopics) break;
            }
            Progress.Clear();
        }
        if (_options.MaxTopics > 0) topics = topics.Take(_options.MaxTopics).ToList();

        Progress.Start(_client.BytesReceived);
        for (var i = 0; i < topics.Count; i++)
        {
            foreach (var ahead in topics.Skip(i).Take(2 * _options.Parallel))
                _ = StartLoad(new PageKey("topic", ahead, 0), ct);
            var pages = 0;
            var complete = false;
            HashSet<(int, string)> live = [];
            await foreach (var (key, page) in WalkAsync("topic", topics[i], i, topics.Count, ct))
            {
                pages++;
                foreach (var id in page.MessageIds) _messagePage[id] = key;
                live.UnionWith(page.Versions);
                complete = page.NextOffset(key) is null;
            }
            Progress.Clear();
            if (pages == 0) continue;
            Console.WriteLine($"[{i + 1}/{topics.Count}] topic {topics[i]}: {_pages[new PageKey("topic", topics[i], 0)]} ({pages} pages)");
            await KeepVersionsAsync(topics[i], live, complete, ct);
        }

        Console.WriteLine($"Building {_pages.Count} static pages (downloading {(_options.Images ? "images and " : "")}theme files)");
        var start = _client.BytesReceived;
        Progress.Start(start);
        _showBuild = () =>
        {
            var (done, all, bytes) = (_filesDone, _files, _client.BytesReceived);
            if (all > 0) Progress.Show((double)done / all, $"file {done}/{all}, {(bytes - start) / 1048576.0:0.0} MB", bytes);
        };
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = _options.Parallel, CancellationToken = ct };
        var work = _pages.Keys.Select(k => (File: k.FileName, Key: k, Banner: Banner(k)))
            .Concat(_old.Select(o => (o.File, o.Key, Banner: OldBanner(o.Key, o.Saved)))).ToList();
        await Parallel.ForEachAsync(work, parallel, async (page, token) =>
        {
            // A first pass only starts the downloads: they run together and their number is known early.
            await RewriteAsync(await File.ReadAllTextAsync(Path.Combine(_cache, page.File), token), page.Key, page.File, "", (uri, image) =>
            {
                _ = AssetAsync(uri, image, ct);
                return Task.FromResult<string?>(null);
            });
        });
        await Parallel.ForEachAsync(work, parallel, async (page, token) =>
        {
            var source = await File.ReadAllTextAsync(Path.Combine(_cache, page.File), token);
            await WriteAsync(Path.Combine(_options.Out, page.File), await RewriteAsync(source, page.Key, page.File, page.Banner, (uri, image) => AssetAsync(uri, image, ct)), token);
        });
        // Rewriting one stylesheet can add another to the queue.
        while (_styles.TryDequeue(out var style)) await style;
        Progress.Clear();
        await WriteIndexAsync(ct);

        var log = Path.Combine(_options.Out, "failed.txt");
        File.Delete(log);
        if (_failed.Count > 0) await File.WriteAllLinesAsync(log, _failed, ct);
        Console.WriteLine($"Done: {topics.Count} topics, {_pages.Count} pages, {_failed.Count} failures -> "
                          + Path.GetFullPath(Path.Combine(_options.Out, "index.html")));
        return _pages.Count > 0 ? 0 : 1;
    }

    // ---------- crawling ----------
    private async IAsyncEnumerable<(PageKey, ForumPage)> WalkAsync(string kind, int id, int index, int count,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var (number, total) = (1, 1);
        for (int? offset = 0; offset is not null; number++)
        {
            Progress.Show((index + (number - 1.0) / total) / count,
                (count > 1 ? $"[{index + 1}/{count}] " : "") + $"{kind} {id}: page {number}" + (number > 1 ? $"/{total}" : ""), _client.BytesReceived);
            var key = new PageKey(kind, id, offset.Value);
            ForumPage page;
            try { page = await StartLoad(key, ct); }
            catch (FetchException e)
            {
                Progress.Clear();
                Console.Error.WriteLine($"  ! {kind} {id}.{offset}: {e.Message}");
                _failed.Enqueue($"{kind} {id}.{offset}: {e.Message}");
                yield break;
            }
            finally { _loads.Remove(key); }
            _pages[key] = page.Title.Length > 0 ? page.Title : $"{kind} {id}";
            yield return (key, page);
            offset = page.NextOffset(key);
            // Offsets rise by a fixed page size, so the last one tells how many pages remain.
            if (offset is not { } next) continue;
            var (step, last) = (next - key.Offset, page.LastOffset(key));
            total = number + (last - key.Offset + step - 1) / step;
            // Load ahead. The walk itself still follows the links on each page.
            if (kind == "topic" || _options.MaxTopics == 0)
                for (var n = 0; n < 2 * _options.Parallel && next + n * step <= last; n++)
                    _ = StartLoad(new PageKey(kind, id, next + n * step), ct);
        }
    }

    private Task<ForumPage> StartLoad(PageKey key, CancellationToken ct) =>
        _loads.TryGetValue(key, out var load) ? load : _loads[key] = LoadAsync(key, ct);

    private async Task<ForumPage> LoadAsync(PageKey key, CancellationToken ct)
    {
        var file = Path.Combine(_cache, key.FileName);
        // A failed refresh throws before the write below, so the saved copy survives.
        if (!_options.Refresh && File.Exists(file)) return new ForumPage(await File.ReadAllTextAsync(file, ct));
        var html = ForumClient.Decode(await _client.GetAsync(PageUrl(key), ct));
        var page = new ForumPage(html);
        if ((key.Kind == "board" ? page.TopicIds : page.MessageIds).Count == 0)
            throw new FetchException("no topics/posts found (login required, empty, or unusual theme)");
        // Set aside before it is overwritten, so stopping at any point loses nothing. KeepVersionsAsync sorts it out.
        if (key.Kind == "topic" && File.Exists(file)
            && new ForumPage(await File.ReadAllTextAsync(file, ct)).Versions.Except(page.Versions).Any())
            File.Copy(file, OldPath(key));
        await WriteAsync(file, html, ct);
        return page;
    }

    // ---------- post versions ----------
    // Invariant, because a Thai calendar's years would not sort with the others.
    private string OldPath(PageKey key) => Path.Combine(_cache,
        string.Create(CultureInfo.InvariantCulture, $"old_topic_{key.Id}_{key.Offset}_{DateTime.Now:yyyyMMdd-HHmmss-fff}.html"));

    /// <summary>
    /// Keeps the earlier pages that hold a post, or a version of one, found nowhere else. The others
    /// only differ because posts moved to another page, and are removed.
    /// </summary>
    private async Task KeepVersionsAsync(int topic, HashSet<(int Id, string Body)> seen, bool complete, CancellationToken ct)
    {
        foreach (var file in Directory.GetFiles(_cache, $"topic_{topic}_*.html"))
        {
            var key = new PageKey("topic", topic, int.Parse(Path.GetFileNameWithoutExtension(file).Split('_')[2]));
            if (_pages.ContainsKey(key)) continue;
            if (complete) // the topic got shorter
            {
                File.Move(file, OldPath(key));
                File.Delete(Path.Combine(_options.Out, key.FileName));
            }
            else seen.UnionWith(new ForumPage(await File.ReadAllTextAsync(file, ct)).Versions);
        }
        var live = seen.Select(v => v.Id).ToHashSet();
        var (versions, deleted) = (0, 0);
        // Newest first, so a version that was saved twice is listed once.
        foreach (var path in Directory.GetFiles(_cache, $"old_topic_{topic}_*.html").OrderByDescending(f => f.Split('_')[^1]))
        {
            var name = Path.GetFileName(path);
            var kept = new ForumPage(await File.ReadAllTextAsync(path, ct)).Versions.Where(seen.Add).Select(v => v.Id).ToList();
            if (kept.Count == 0)
            {
                File.Delete(path);
                File.Delete(Path.Combine(_options.Out, name));
                continue;
            }
            // Copying keeps the time of the original, which is when the page was downloaded.
            var saved = File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            _old.Add((name, new PageKey("topic", topic, int.Parse(name.Split('_')[3])), saved));
            foreach (var id in kept)
            {
                if (!_versions.TryGetValue(id, out var list))
                {
                    _versions[id] = list = [];
                    if (!live.Contains(id)) deleted++;
                }
                list.Add((name, saved));
                versions++;
            }
        }
        if (versions > 0) Console.WriteLine($"  kept {versions} earlier post versions; {deleted} posts are deleted from the forum");
    }

    private const string NoteStyle = "border:1px solid #c90;background:#fff8dc;color:#000";

    /// <summary>Lists the topic's deleted and edited posts, at the top of each of its pages.</summary>
    private string Banner(PageKey key)
    {
        if (key.Kind != "topic") return "";
        var files = _old.Where(o => o.Key.Id == key.Id).Select(o => o.File).ToHashSet();
        var posts = _versions.Where(v => files.Contains(v.Value[0].File)).OrderBy(v => v.Key).ToList();
        var parts = new[]
        {
            Links("โพสต์ที่ถูกลบจากเว็บแล้ว แต่ยังเก็บไว้", posts.Where(p => !_messagePage.ContainsKey(p.Key)).Select(p => (p.Key, p.Value[0].File))),
            Links("โพสต์ที่มีเวอร์ชันเดิม", posts.Where(p => _messagePage.ContainsKey(p.Key)).Select(p => (p.Key, _messagePage[p.Key].FileName))),
        }.Where(p => p != "").ToList();
        return parts.Count == 0 ? "" : $"<div style=\"padding:8px;margin:8px;{NoteStyle}\">{string.Join("<br>", parts)}</div>";

        static string Links(string caption, IEnumerable<(int Id, string File)> targets)
        {
            var links = targets.Select((t, i) => $"<a href=\"{t.File}#msg{t.Id}\">[{i + 1}]</a>").ToList();
            return links.Count == 0 ? "" : $"{caption} {links.Count} โพสต์: {string.Join(" ", links)}";
        }
    }

    private static string OldBanner(PageKey key, string saved) =>
        $"<div style=\"padding:8px;margin:8px;{NoteStyle}\">หน้านี้เป็นสำเนาเดิมที่โหลดเมื่อ {saved} "
        + $"<a href=\"{new PageKey(key.Kind, key.Id, 0).FileName}\">กลับไปที่กระทู้</a></div>";

    /// <summary>Links to every version of a post, shown above its text. The one on this page is bold.</summary>
    private string VersionNote(int id, string file)
    {
        if (!_versions.TryGetValue(id, out var list)) return "";
        var all = list.Select(v => (v.File, Text: v.Saved)).ToList();
        if (_messagePage.TryGetValue(id, out var now)) all.Insert(0, (now.FileName, "ปัจจุบัน"));
        var links = all.Select(v => v.File == file ? $"<b>[{v.Text}]</b>" : $"<a href=\"{v.File}#msg{id}\">[{v.Text}]</a>");
        return $"<div style=\"padding:4px;margin-bottom:8px;{NoteStyle}\">"
            + (now == default ? "ถูกลบจากเว็บแล้ว " : "") + $"เวอร์ชันของโพสต์นี้: {string.Join(" ", links)}</div>";
    }

    private Uri PageUrl(PageKey k) => k.Url(_options.BaseUrl);

    /// <summary>Writes via a temporary file so that stopping never leaves half a page.</summary>
    private static async Task WriteAsync(string path, string text, CancellationToken ct)
    {
        await File.WriteAllTextAsync(path + ".tmp", text, ct);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    // ---------- assets ----------
    private static string Stem(string url) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url)))[..16].ToLowerInvariant();

    /// <summary>
    /// File name of the saved asset, or null. Each address is downloaded once.
    /// Post images are only downloaded on request, but copies from earlier runs are used.
    /// </summary>
    private Task<string?> AssetAsync(Uri uri, bool postImage, CancellationToken ct)
    {
        if (uri.Scheme is not ("http" or "https")) return Task.FromResult<string?>(null);
        var url = SessionId.Replace(uri.AbsoluteUri, "").Split('#')[0];
        if (postImage && !_options.Images) return Task.FromResult(_savedAssets.GetValueOrDefault(Stem(url)));
        return _assetNames.GetOrAdd(url, u => new Lazy<Task<string?>>(() => DownloadAssetAsync(u, ct))).Value;
    }

    private async Task<string?> DownloadAssetAsync(string url, CancellationToken ct)
    {
        var stem = Stem(url);
        if (_savedAssets.TryGetValue(stem, out var existing)) return existing;

        Interlocked.Increment(ref _files);
        Download d;
        try { d = await _client.GetAsync(new Uri(url), ct); }
        catch (FetchException e) { _failed.Enqueue($"asset {url}: {e.Message}"); return null; }
        finally
        {
            Interlocked.Increment(ref _filesDone);
            _showBuild();
        }
        if (d.ContentType == "text/html") // an error or login page, not a file
        {
            _failed.Enqueue($"asset {url}: got HTML");
            return null;
        }

        var ext = Extensions.GetValueOrDefault(d.ContentType);
        if (ext is null)
        {
            var named = Regex.Match(d.Disposition, @"filename=""?[^"";]*(\.\w{1,8})""?");
            var fromUrl = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant();
            ext = named.Success ? named.Groups[1].Value
                : fromUrl != ".php" && Regex.IsMatch(fromUrl, @"^\.\w{1,8}$") ? fromUrl : ".bin";
        }
        var path = Path.Combine(_assets, stem + ext);
        // The name is known already, so nobody waits for a stylesheet's own files;
        // waiting would lock up when two stylesheets import each other.
        if (ext == ".css") _styles.Enqueue(SaveStyleAsync());
        else await SaveAsync(d.Data);
        return stem + ext;

        async Task SaveStyleAsync() => await SaveAsync(Encoding.UTF8.GetBytes(
            await CssAsync(ForumClient.Decode(d), new Uri(url), "", (uri, _) => AssetAsync(uri, false, ct))));

        async Task SaveAsync(byte[] data)
        {
            await File.WriteAllBytesAsync(path + ".tmp", data, ct);
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }

    private async Task<string> CssAsync(string css, Uri baseUrl, string prefix, Func<Uri, bool, Task<string?>> asset, bool postImage = false)
    {
        foreach (var (pattern, format) in new[] { (CssUrl, "url(\"{0}\")"), (CssImport, "@import \"{0}\"") })
        {
            var sb = new StringBuilder();
            var pos = 0;
            foreach (Match m in pattern.Matches(css))
            {
                var target = m.Groups[1].Value.Trim();
                sb.Append(css, pos, m.Index - pos);
                pos = m.Index + m.Length;
                if (target.StartsWith("data:") || target.StartsWith('#') || !Uri.TryCreate(baseUrl, target, out var full))
                    sb.Append(m.Value);
                else
                    sb.AppendFormat(format, await asset(full, postImage) is { } name ? prefix + name : SessionId.Replace(full.AbsoluteUri, ""));
            }
            css = sb.Append(css, pos, css.Length - pos).ToString();
        }
        return css;
    }

    // ---------- rewriting ----------
    private async Task<string> RewriteAsync(string html, PageKey page, string file, string banner, Func<Uri, bool, Task<string?>> asset)
    {
        var here = PageUrl(page);
        var sb = new StringBuilder(html.Length);
        var pos = 0;
        var charsetDone = false;
        HashSet<int> noted = [];

        async Task<string> Local(string reference, bool postImage) =>
            !Uri.TryCreate(here, reference.Trim(), out var full) ? reference
            : await asset(full, postImage) is { } name ? "assets/" + name : SessionId.Replace(full.AbsoluteUri, "");

        foreach (var tag in Html.Tags(html))
        {
            if (tag.Start < pos) continue; // inside an element already dropped
            sb.Append(html, pos, tag.Start - pos);
            pos = tag.End;

            // Dead offline; forms and action links can also hold session tokens.
            if (DropTag.Contains(tag.Name)) continue;
            if (DropElement.Contains(tag.Name))
            {
                if (tag.IsEnd) continue;
                var close = html.IndexOf('>', Math.Min(Html.CloseIndex(html, tag), html.Length - 1));
                pos = close < 0 ? html.Length : close + 1;
                continue;
            }
            if (tag.IsEnd) { sb.Append(html, tag.Start, tag.End - tag.Start); continue; }

            tag.Attributes.RemoveAll(a => a.Key.StartsWith("on"));
            if (tag["style"] is { } style && style.Contains("url(", StringComparison.OrdinalIgnoreCase))
                tag["style"] = await CssAsync(style, here, "assets/", asset, postImage: true);

            switch (tag.Name)
            {
                case "meta" when tag["charset"] is not null
                                 || "content-type".Equals(tag["http-equiv"], StringComparison.OrdinalIgnoreCase):
                    continue;
                case "link":
                    if ((tag["rel"] ?? "").ToLowerInvariant().Split(' ').Any(DropRel.Contains)) continue;
                    if (tag["href"] is { } css) tag["href"] = await Local(css, false);
                    break;
                case "img":
                    tag["srcset"] = null;
                    if (tag["src"] is { } src) tag["src"] = await Local(src, true);
                    break;
                case "a" when tag["href"] is { } href && !href.StartsWith('#'):
                    var wrapsImage = html.AsSpan(tag.End).TrimStart().StartsWith("<img", StringComparison.OrdinalIgnoreCase);
                    tag["href"] = await AnchorAsync(href.Trim(), here, wrapsImage, asset);
                    break;
            }
            sb.Append(tag);
            if (ForumPage.BodyId(tag) is { } post && noted.Add(post)) sb.Append(VersionNote(post, file));

            if (tag.Name == "head" && !charsetDone)
            {
                sb.Append("<meta charset=\"utf-8\">");
                charsetDone = true;
            }
            else if (tag.Name == "body")
            {
                sb.Append(banner);
                banner = "";
            }
            else if (tag.Name == "style")
            {
                var close = Html.CloseIndex(html, tag);
                sb.Append(await CssAsync(html[tag.End..close], here, "assets/", asset));
                pos = close;
            }
        }
        sb.Append(html, pos, html.Length - pos);
        // The scanner skips comments; conditional ones may still hold scripts.
        var result = Regex.Replace(sb.ToString(), "<!--.*?-->", "", RegexOptions.Singleline);
        result = banner + result; // no body tag
        return charsetDone ? result : "<meta charset=\"utf-8\">" + result;
    }

    /// <summary>New address for a link, or null to leave plain text.</summary>
    private async Task<string?> AnchorAsync(string href, Uri here, bool wrapsImage, Func<Uri, bool, Task<string?>> asset)
    {
        if (href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) return null;
        if (!Uri.TryCreate(here, href, out var full)) return href;
        if (full.Host != here.Host) return href;
        var url = SessionId.Replace(full.AbsoluteUri, "");
        if (url.Contains("action=dlattach"))
        {
            var image = wrapsImage || url.Contains(";image");
            return (image || _options.Attachments) && await asset(full, image) is { } name ? "assets/" + name : url;
        }
        if (Action.IsMatch(url)) return null;
        return LocalPage(url) ?? url;
    }

    private string? LocalPage(string url)
    {
        var m = ForumPage.Link.Match(url);
        if (!m.Success) return null;
        var kind = m.Groups[1].Value.ToLowerInvariant();
        var id = int.Parse(m.Groups[2].Value);
        var position = m.Groups[3].Value.ToLowerInvariant();
        var hash = url.IndexOf('#');
        var fragment = hash < 0 ? "" : url[hash..];
        PageKey key;
        if (position.StartsWith("msg"))
        {
            if (!_messagePage.TryGetValue(int.Parse(position[3..]), out key))
                return _versions.TryGetValue(int.Parse(position[3..]), out var old) ? $"{old[0].File}#{position}" : null;
            if (fragment == "") fragment = "#" + position;
        }
        else if (position == "new")
        {
            key = _pages.Keys.Where(k => k.Kind == kind && k.Id == id).OrderBy(k => k.Offset).LastOrDefault();
            fragment = "";
        }
        else key = new PageKey(kind, id, position == "" ? 0 : int.Parse(position));
        return _pages.ContainsKey(key) ? key.FileName + fragment : null;
    }

    private Task WriteIndexAsync(CancellationToken ct)
    {
        var host = WebUtility.HtmlEncode(_options.BaseUrl.Host);
        var items = _pages.Where(p => p.Key.Offset == 0)
            .Select(p => $"<li><a href=\"{p.Key.FileName}\">{WebUtility.HtmlEncode(p.Value)}</a></li>").ToList();
        // Keep what earlier runs saved in this folder.
        var path = Path.Combine(_options.Out, "index.html");
        if (File.Exists(path))
            items.InsertRange(0, Library.IndexItem.Matches(File.ReadAllText(path))
                .Where(m => _pages.Keys.All(k => k.FileName != m.Groups[1].Value)).Select(m => m.Value));
        return WriteAsync(path,
            $"<!DOCTYPE html><meta charset=\"utf-8\"><title>{host}</title><h1>{host}</h1><ul>{string.Join("\n", items)}</ul>", ct);
    }
}
