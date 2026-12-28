namespace SmfClaw;

/// <summary>
/// Looks for posts newer than the saved copy of each topic. Loads one or two pages per topic
/// and changes nothing in the output folder.
/// </summary>
public sealed class Checker(Options options, ForumClient client)
{
    private readonly string _cache = Path.Combine(options.Out, "_cache");

    /// <summary>When set, receives each topic's number of new posts, or null when it could not be checked.</summary>
    public static Action<int, int?>? Listener { get; set; }

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var owner = Path.Combine(_cache, "forum.txt");
        if (File.Exists(owner) && File.ReadAllText(owner) is var other && other != options.BaseUrl.AbsoluteUri)
            throw new FetchException($"{Path.GetFullPath(options.Out)} holds pages from {other}; choose another folder with --out");
        var topics = options.Topics.Count > 0 ? options.Topics.Distinct().ToList()
            : Library.Topics(options.Out).Select(t => t.Id).ToList();
        if (topics.Count == 0) throw new FetchException($"no saved topics in {Path.GetFullPath(options.Out)}");

        Console.WriteLine($"Checking {topics.Count} topics for new posts");
        Progress.Start(client.BytesReceived);
        var results = new (int? Count, string Error)[topics.Count];
        var done = 0;
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = options.Parallel, CancellationToken = ct };
        await Parallel.ForEachAsync(Enumerable.Range(0, topics.Count), parallel, async (i, token) =>
        {
            try { results[i] = (await CountAsync(topics[i], token), ""); }
            catch (FetchException e) { results[i] = (null, e.Message); }
            Listener?.Invoke(topics[i], results[i].Count);
            var n = Interlocked.Increment(ref done);
            Progress.Show((double)n / topics.Count, $"checked {n}/{topics.Count}", client.BytesReceived);
        });
        Progress.Clear();

        for (var i = 0; i < topics.Count; i++)
        {
            if (results[i].Count is not { } count) Console.Error.WriteLine($"  ! topic {topics[i]}: {results[i].Error}");
            else Console.WriteLine($"topic {topics[i]}: {(count == 0 ? "no new posts" : $"{count} new posts")}");
        }
        Console.WriteLine($"Done: {results.Count(r => r.Count > 0)} topics with new posts, {results.Count(r => r.Count is null)} failures");
        return results.Any(r => r.Count is not null) ? 0 : 1;
    }

    private async Task<int> CountAsync(int topic, CancellationToken ct)
    {
        // The saved page holding the newest post is the one to compare.
        var (offset, saved) = (-1, new List<int>());
        if (Directory.Exists(_cache))
            foreach (var file in Directory.EnumerateFiles(_cache, $"topic_{topic}_*.html"))
            {
                var ids = new ForumPage(await File.ReadAllTextAsync(file, ct)).MessageIds;
                if (ids.Count == 0 || saved.Count > 0 && ids.Max() <= saved.Max()) continue;
                (offset, saved) = (int.Parse(Path.GetFileNameWithoutExtension(file).Split('_')[2]), ids);
            }
        if (offset < 0) throw new FetchException("not saved in this folder");

        var newest = saved.Max();
        var key = new PageKey("topic", topic, offset);
        var page = await LoadAsync(key, ct);
        var count = page.MessageIds.Count(id => id > newest);
        // Members can choose to see the newest post first; new posts are then on the first page, already counted.
        if (saved.Count > 1 && saved[0] == newest) return count;
        var last = page.LastOffset(key);
        if (last <= offset) return count;
        // Offsets count posts, so the pages in between need not be loaded.
        var end = await LoadAsync(key with { Offset = last }, ct);
        var newer = end.MessageIds.Count(id => id > newest);
        return newer == 0 ? count : Math.Max(count + newer, last + end.MessageIds.Count - offset - saved.Count);
    }

    private async Task<ForumPage> LoadAsync(PageKey key, CancellationToken ct)
    {
        var page = new ForumPage(ForumClient.Decode(await client.GetAsync(key.Url(options.BaseUrl), ct)));
        return page.MessageIds.Count > 0 ? page
            : throw new FetchException("no posts found (login required, deleted, or unusual theme)");
    }
}
