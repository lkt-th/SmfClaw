using System.Net;
using System.Text.RegularExpressions;

namespace SmfClaw;

public sealed record SavedTopic(int Id, string Title, int Pages, DateTime Saved, string Path);

/// <summary>
/// What is saved in an output folder. smfclaw.db lists it and index.html is written from that. Both follow the
/// files, so pages from before the database, or copied in, are added, and a lost database is made again.
/// </summary>
public static class Library
{
    public const string FileName = "smfclaw.db";

    /// <param name="WithBoard">The topic was first downloaded as part of a board, not asked for by itself.</param>
    private sealed record Item(string Kind, int Id, string Title, int Pages, long Saved, bool WithBoard)
    {
        public string File => $"{Kind}_{Id}_0.html";
        public DateTime Time => DateTimeOffset.FromUnixTimeMilliseconds(Saved).LocalDateTime;
    }

    /// <summary>What the database holds. Origins, by topic, are the items' WithBoard; they are recorded before the pages are written.</summary>
    private sealed record Known(Dictionary<(string Kind, int Id), Item> Items, Dictionary<int, bool> Origins);

    /// <summary>The link of one line of index.html; also matches the plain list that versions up to 1.2.0 wrote.</summary>
    private static readonly Regex IndexItem = new(@"<li( hidden)?><a href=""((?:board|topic)_\d+_0\.html)"">(.*?)</a>",
        RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex PageFile = new(@"^(board|topic)_(\d{1,9})_(\d+)\.html$", RegexOptions.Compiled);
    private static readonly Regex FirstPageLink = new(@"href=""topic_(\d{1,9})_0\.html", RegexOptions.Compiled);
    private static readonly Dictionary<string, string> NoTitles = [];

    /// <summary>Saved topics, most recently saved first. Writes to the folder only when its files are not listed correctly yet.</summary>
    public static List<SavedTopic> Topics(string folder)
    {
        // The folder may be any path the user is still typing.
        var index = Path.Combine(folder, "index.html");
        if (!File.Exists(Path.Combine(folder, FileName)) && !Directory.Exists(Path.Combine(folder, "_cache"))
            && !(File.Exists(index) && IndexItem.IsMatch(File.ReadAllText(index)))) return [];
        List<Item> items;
        try { items = Sync(folder, NoTitles, always: false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            items = List(folder, new Known([], []), NoTitles, new Lazy<HashSet<int>>([])); // a folder that cannot be written to can still be read
        }
        return items.Where(t => t.Kind == "topic")
            .Select(t => new SavedTopic(t.Id, t.Title, t.Pages, t.Time, Path.Combine(folder, t.File))).ToList();
    }

    /// <summary>
    /// Call before downloading: adds what the folder already holds, while it can still be told apart from what
    /// is about to be saved, and fails now rather than after a long download if the database cannot be used.
    /// </summary>
    public static void Prepare(string folder) => Sync(folder, NoTitles, always: false, create: true);

    /// <summary>Records how topics were asked for. Call before writing their pages. Topics already saved keep what they have.</summary>
    public static void SetOrigins(string folder, IEnumerable<int> topics, bool withBoard)
    {
        using var db = Open(Path.Combine(folder, FileName));
        db.Run("BEGIN IMMEDIATE");
        foreach (var id in topics)
            db.Run($"INSERT OR {(File.Exists(Path.Combine(folder, $"topic_{id}_0.html")) ? "IGNORE" : "REPLACE")} INTO origins (topic, with_board) VALUES (?, ?)", id, withBoard);
        db.Run("COMMIT");
    }

    /// <summary>Brings the database and index.html up to date with the folder's files.</summary>
    /// <param name="titles">Titles of the first pages just saved, by file name.</param>
    public static void Update(string folder, IReadOnlyDictionary<string, string> titles) => Sync(folder, titles, always: true);

    private static List<Item> Sync(string folder, IReadOnlyDictionary<string, string> titles, bool always, bool create = false)
    {
        var path = Path.Combine(folder, FileName);
        if (!always && !create && !File.Exists(path) && !Directory.EnumerateFiles(folder, "*_*.html").Any()) return [];
        try { return SyncOnce(folder, path, titles, always); }
        catch (DatabaseException e) when (e.Damaged)
        {
            File.Move(path, path + ".bad", overwrite: true); // index.html and the pages have all that was in it
            return SyncOnce(folder, path, titles, always);
        }
    }

    private static List<Item> SyncOnce(string folder, string path, IReadOnlyDictionary<string, string> titles, bool always)
    {
        var index = Path.Combine(folder, "index.html");
        using var db = Open(path);
        if (!always)
        {
            var (now, before) = Compare();
            if (now.SequenceEqual(Sorted(before.Items.Values))
                && (now.Count == 0 || File.Exists(index))) return now;
        }
        // Again from the start, as another SmfClaw may have saved topics while this one waited for its turn.
        db.Run("BEGIN IMMEDIATE");
        var linked = Linked(folder);
        var (items, known) = Compare(linked);
        foreach (var old in known.Items.Values.ExceptBy(items.Select(t => (t.Kind, t.Id)), t => (t.Kind, t.Id)))
        {
            db.Run("DELETE FROM items WHERE kind = ? AND id = ?", old.Kind, old.Id);
            if (old.Kind == "topic") db.Run("DELETE FROM origins WHERE topic = ?", old.Id);
        }
        foreach (var t in items.Where(t => known.Items.GetValueOrDefault((t.Kind, t.Id)) != t))
        {
            db.Run("INSERT OR REPLACE INTO items (kind, id, title, pages, saved) VALUES (?, ?, ?, ?, ?)", t.Kind, t.Id, t.Title, t.Pages, t.Saved);
            if (t.Kind == "topic") db.Run("INSERT OR IGNORE INTO origins (topic, with_board) VALUES (?, ?)", t.Id, t.WithBoard);
        }
        WriteIndex(folder, index, items, linked); // before the commit: if it fails, the next run sees the changes again
        db.Run("COMMIT");
        return items;

        (List<Item>, Known) Compare(HashSet<int>? linked = null)
        {
            var origins = db.Run("SELECT topic, with_board FROM origins").ToDictionary(r => int.Parse(r[0]), r => r[1] != "0");
            var known = new Known(db.Run("SELECT kind, id, title, pages, saved FROM items")
                .Select(r => new Item(r[0], int.Parse(r[1]), r[2], int.Parse(r[3]), long.Parse(r[4]),
                    r[0] == "topic" && origins.GetValueOrDefault(int.Parse(r[1])))).ToDictionary(t => (t.Kind, t.Id)), origins);
            return (List(folder, known, titles, new Lazy<HashSet<int>>(() => linked ?? Linked(folder))), known);
        }
    }

    /// <summary>Opens the database, with its tables made when missing.</summary>
    private static Database Open(string path)
    {
        const string version = "1";
        var db = new Database(path);
        try
        {
            if (Version() == version) return db;
            db.Run("BEGIN IMMEDIATE");
            if (Version() != version) // another SmfClaw may just have made them
            {
                db.Run("DROP TABLE IF EXISTS items");
                db.Run("DROP TABLE IF EXISTS origins");
                // saved: Unix time in milliseconds
                db.Run("CREATE TABLE items (kind TEXT NOT NULL, id INTEGER NOT NULL, title TEXT NOT NULL, pages INTEGER NOT NULL, saved INTEGER NOT NULL, PRIMARY KEY (kind, id))");
                db.Run("CREATE TABLE origins (topic INTEGER PRIMARY KEY, with_board INTEGER NOT NULL)");
                db.Run($"PRAGMA user_version = {version}");
            }
            db.Run("COMMIT");
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }

        string Version() => db.Run("PRAGMA user_version")[0][0];
    }

    /// <summary>Topics that the saved board pages link to in this folder, rather than on the forum.</summary>
    private static HashSet<int> Linked(string folder) => Directory.EnumerateFiles(folder, "board_*.html")
        .SelectMany(f => FirstPageLink.Matches(File.ReadAllText(f))).Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();

    /// <summary>What the folder's files are, most recently saved first, with the details files do not tell from the database or index.html.</summary>
    private static List<Item> List(string folder, Known known, IReadOnlyDictionary<string, string> titles, Lazy<HashSet<int>> linked)
    {
        var files = Directory.EnumerateFiles(folder, "*_*.html").Select(f => PageFile.Match(Path.GetFileName(f))).Where(m => m.Success)
            .GroupBy(m => (Kind: m.Groups[1].Value, Id: int.Parse(m.Groups[2].Value)))
            .ToDictionary(g => g.Key, g => (Pages: g.Count(), First: g.Any(m => m.Groups[3].Value == "0")));
        // Indexes with a search box tell which topics came with a board; older ones do not.
        var listed = new Lazy<(Dictionary<string, (string Title, bool Hidden)> Items, bool Tells)>(() =>
        {
            var index = Path.Combine(folder, "index.html");
            var html = File.Exists(index) ? File.ReadAllText(index) : "";
            return (IndexItem.Matches(html).GroupBy(m => m.Groups[2].Value)
                .ToDictionary(g => g.Key, g => (WebUtility.HtmlDecode(g.First().Groups[3].Value), g.First().Groups[1].Success)), html.Contains(Search));
        });

        List<Item> items = [];
        foreach (var ((kind, id), (pages, first)) in files)
        {
            var old = known.Items.GetValueOrDefault((kind, id));
            // Without its first page, a topic is what a stopped deletion left. It stays listed so that it can be deleted again.
            if (!first && old is null) continue;
            var item = new Item(kind, id, "", pages, old?.Saved ?? 0, false);
            var file = Path.Combine(folder, item.File);
            items.Add(item with
            {
                Title = titles.GetValueOrDefault(item.File) ?? old?.Title
                    ?? (listed.Value.Items.TryGetValue(item.File, out var line) ? line.Title : new ForumPage(File.ReadAllText(file)).Title),
                Saved = first ? new DateTimeOffset(File.GetLastWriteTimeUtc(file)).ToUnixTimeMilliseconds() : item.Saved,
                WithBoard = kind == "topic" && (known.Origins.TryGetValue(id, out var origin) ? origin
                    : !(listed.Value.Tells && listed.Value.Items.TryGetValue(item.File, out var shown) && !shown.Hidden) && linked.Value.Contains(id)),
            });
        }
        return Sorted(items);
    }

    private static List<Item> Sorted(IEnumerable<Item> items) =>
        items.OrderByDescending(t => t.Saved).ThenByDescending(t => t.Id).ThenBy(t => t.Kind).ToList();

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
        Update(folder, NoTitles);
        return count;

        List<string> Find(string where) => !Directory.Exists(where) ? [] : topics.SelectMany(id =>
            Directory.GetFiles(where, $"topic_{id}_*.html").Concat(Directory.GetFiles(where, $"old_topic_{id}_*.html"))).ToList();
    }

    /// <summary>
    /// Topics that came with a board are hidden until a search finds them, provided a board's page leads to them.
    /// Every item is in the page as a plain link, so it works without scripts; the script then shows it in parts and
    /// searches it. It cannot read the database: browsers do not let a page opened from disk load other files.
    /// </summary>
    private static void WriteIndex(string folder, string path, List<Item> items, HashSet<int> linked)
    {
        var boards = items.Where(t => t.Kind == "board").ToList();
        var topics = items.Where(t => t.Kind == "topic").ToList();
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
            {(items.Count == 0 ? "" : Search)}{Section("board", "บอร์ด", boards)}{Section("topic", "กระทู้", topics)}{(items.Count == 0 ? "<p>ยังไม่มีกระทู้ที่เก็บไว้ ดาวน์โหลดกระทู้แล้วรายชื่อจะแสดงที่นี่</p>\n" : $"<script>{IndexScript}</script>\n")}</body>
            </html>
            """);

        bool Hidden(Item t) => t.WithBoard && linked.Contains(t.Id);

        string Section(string id, string name, List<Item> items) => items.Count == 0 ? "" :
            $"<section id=\"{id}\"{(items.All(Hidden) ? " hidden" : "")}>\n<h2>{name} <small role=\"status\">{items.Count(t => !Hidden(t)):N0} รายการ</small></h2>\n<ul>\n{string.Join("\n", items.Select(Line))}\n</ul>\n"
            + $"<nav aria-label=\"หน้าของรายการ{name}\" hidden></nav>\n</section>\n";

        // The bar before a title is a book's spine: the more pages, the thicker, up to about 100 pages.
        string Line(Item t) =>
            $"<li{(Hidden(t) ? " hidden" : "")}><a href=\"{t.File}\">{WebUtility.HtmlEncode(t.Title)}</a>"
            + $"<i style=\"width:{Math.Min(24, 3 + (int)(3 * Math.Log2(Math.Max(1, t.Pages))))}px\"></i>"
            + $"<span>{t.Pages:N0} หน้า</span><time>{t.Time.Day} {Months[t.Time.Month - 1]} {t.Time.Year}</time></li>";
    }

    // Spelled out, because the command line runs without Thai culture data.
    private static readonly string[] Months = ["ม.ค.", "ก.พ.", "มี.ค.", "เม.ย.", "พ.ค.", "มิ.ย.", "ก.ค.", "ส.ค.", "ก.ย.", "ต.ค.", "พ.ย.", "ธ.ค."];

    private const string Search = "<input type=\"search\" aria-label=\"ค้นหา\" placeholder=\"ค้นหาชื่อหรือเลขกระทู้\" autocomplete=\"off\" hidden>\n";

    // The search and the page numbers are kept in the address, so coming back from a topic returns to the same place.
    private const string IndexScript = """

        (() => {
          const size = 50;
          const clean = s => s.normalize("NFKC").toLowerCase();
          const number = n => n.toLocaleString("en-US");
          const input = document.querySelector("input");
          const state = new URLSearchParams(location.hash.slice(1));
          const lists = [...document.querySelectorAll("section")].map(section => {
            const items = [...section.querySelectorAll("li")].map(row => {
              const a = row.querySelector("a");
              const inBoard = row.hidden;
              row.hidden = false; // from here on, rows not to be shown are taken out of the list
              return { row, inBoard, text: clean(a.textContent + " " + a.getAttribute("href").split("_")[1]) };
            });
            return { section, items, found: items, page: parseInt(state.get(section.id)) || 1,
              list: section.querySelector("ul"), nav: section.querySelector("nav"), count: section.querySelector("small") };
          });

          function show(l) {
            const pages = Math.max(1, Math.ceil(l.found.length / size));
            l.page = Math.min(Math.max(1, l.page), pages);
            l.list.replaceChildren(...l.found.slice((l.page - 1) * size, l.page * size).map(i => i.row));
            const searching = input.value.trim() !== "";
            l.section.hidden = !searching && l.found.length === 0;
            l.count.textContent = !searching ? `${number(l.found.length)} รายการ`
              : l.found.length ? `พบ ${number(l.found.length)} จาก ${number(l.items.length)} รายการ` : "ไม่พบรายการที่ค้นหา";
            l.nav.hidden = pages === 1;
            const button = (text, page, label) => {
              const b = document.createElement("button");
              b.type = "button";
              b.textContent = text;
              b.disabled = page < 1 || page > pages;
              if (label) b.setAttribute("aria-label", label);
              if (label && page === l.page) b.setAttribute("aria-current", "page");
              b.onclick = () => {
                l.page = page;
                show(l);
                save();
                l.nav.querySelector("[aria-current]").focus({ preventScroll: true });
                l.section.scrollIntoView();
              };
              return b;
            };
            const parts = [button("ก่อนหน้า", l.page - 1)];
            let last = 0;
            for (let p = 1; p <= pages; p++) {
              if (p > 1 && p < pages && Math.abs(p - l.page) > 1) continue;
              if (p > last + 1) parts.push("…");
              parts.push(button(number(p), p, `หน้า ${p}`));
              last = p;
            }
            l.nav.replaceChildren(...parts, button("ถัดไป", l.page + 1));
          }

          function search() {
            const words = clean(input.value).split(/\s+/).filter(Boolean);
            for (const l of lists) l.found = l.items.filter(i => words.length ? words.every(w => i.text.includes(w)) : !i.inBoard);
          }

          function save() {
            const now = new URLSearchParams();
            if (input.value.trim()) now.set("q", input.value.trim());
            for (const l of lists) if (l.page > 1) now.set(l.section.id, l.page);
            try { history.replaceState(null, "", "#" + now); } catch { } // only the way back is lost
          }

          input.value = state.get("q") ?? "";
          input.hidden = false;
          input.addEventListener("input", () => {
            search();
            for (const l of lists) { l.page = 1; show(l); }
            save();
          });
          search();
          lists.forEach(show);
        })();

        """;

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
        [hidden] { display: none !important; }
        input { box-sizing: border-box; width: 100%; margin-top: 1.5rem; padding: .65rem .9rem; border: 1px solid var(--quiet); border-radius: 4px;
          background: var(--lift); color: inherit; font: inherit; }
        nav { display: flex; flex-wrap: wrap; gap: .25rem; align-items: center; justify-content: center; margin-top: 1rem; color: var(--quiet); }
        button { min-width: 2.75rem; min-height: 2.75rem; padding: 0 .75rem; border: 0; border-radius: 4px; background: none; color: var(--ink);
          font: inherit; font-variant-numeric: tabular-nums; cursor: pointer; }
        button:hover:enabled { background: var(--lift); }
        button:disabled { opacity: .4; cursor: default; }
        button[aria-current] { background: var(--ink); color: var(--paper); font-weight: 600; }
        button[aria-current]:hover:enabled { background: var(--ink); }
        input:focus-visible, button:focus-visible { outline: 2px solid var(--spine); outline-offset: 2px; }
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
