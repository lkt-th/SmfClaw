using System.Globalization;
using System.Text.RegularExpressions;

namespace SmfClaw;

public sealed class Options
{
    public const string Help = """
        Export SMF 2.0 boards and topics to static, offline-browsable HTML.

        Usage:
          SmfClaw                                       Interactive prompt (/login, /topic, ...)
          SmfClaw login  <forum-url> --user <name> [--pass <password>]
          SmfClaw board  <forum-url> <board-number>... [options]
          SmfClaw topic  <forum-url> <topic-number or link>... [options]
          SmfClaw check  <forum-url> [<topic-number or link>...] [options]
          SmfClaw logout <forum-url>

        login   Logs in and saves the session for this forum automatically.
                Without --pass, SMF_PASSWORD or a prompt is used.
        board   Exports boards (the 5 in board=5.0), using the saved session if any.
        topic   Exports only the given topics (the 12 in topic=12.0).
        check   Tells which saved topics have new posts, without downloading them.
                Without numbers, checks every topic in the output folder.
        logout  Deletes the saved session from this computer.

        Options for board and topic:
          --out <dir>            Output folder (default: forum_static)
          --max-topics <n>       Stop after n topics (default: 0 = all; board only)
          --refresh              Download the topics again to get new posts (topic only)
          --delay <seconds>      Pause between requests to the forum (default: 0.2)
          --parallel <n>         Downloads at the same time, 1-16 (default: 8)
          --include-images       Also download the pictures in posts (default: link to the originals)
          --attachments          Also download non-image attachments
          --cookie-file <file>   Use this Cookie header instead of the saved session

        check accepts --out, --delay, --parallel and --cookie-file.

        Options for login, board, topic and check:
          --user-agent <text>    Override the User-Agent header

        Re-running resumes: pages in <out>/_cache are not downloaded again
        unless --refresh is given.
        """;

    public required string Command { get; init; }
    public required Uri BaseUrl { get; init; }
    public List<int> Boards { get; } = [];
    public List<int> Topics { get; } = [];
    public string? User { get; private set; }
    public string? Password { get; private set; }
    public string Out { get; private set; } = "forum_static";
    public string? CookieFile { get; private set; }
    public int MaxTopics { get; private set; }
    public TimeSpan Delay { get; private set; } = TimeSpan.FromSeconds(0.2);
    public int Parallel { get; private set; } = 8;
    public bool Attachments { get; private set; }
    public bool Images { get; private set; }
    public bool Refresh { get; private set; }
    public string UserAgent { get; private set; } = "Mozilla/5.0 (compatible; SmfClaw/1.0)";

    public static Options Parse(string[] args)
    {
        var command = args[0];
        if (command is not ("login" or "board" or "topic" or "check" or "logout"))
            throw new ArgumentException($"Unknown command: {command}");
        var o = new Options { Command = command, BaseUrl = ForumUrl(args.Length > 1 ? args[1] : "") };
        for (var i = 2; i < args.Length; i++)
        {
            var name = args[i];
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"{name} needs a value.");
            switch (command, name)
            {
                case ("login", "--user"): o.User = Value(); break;
                case ("login", "--pass"): o.Password = Value(); break;
                case ("login" or "board" or "topic" or "check", "--user-agent"): o.UserAgent = Value(); break;
                case ("board" or "topic" or "check", "--out"): o.Out = Value(); break;
                case ("board" or "topic" or "check", "--cookie-file"): o.CookieFile = Value(); break;
                case ("board" or "topic", "--attachments"): o.Attachments = true; break;
                case ("board" or "topic", "--include-images"): o.Images = true; break;
                case ("topic", "--refresh"): o.Refresh = true; break;
                case ("board", "--max-topics"):
                    o.MaxTopics = Number(Value()) ?? throw new ArgumentException("--max-topics needs a whole number.");
                    break;
                case ("board" or "topic" or "check", "--parallel"):
                    o.Parallel = Number(Value()) is { } p and >= 1 and <= 16 ? p
                        : throw new ArgumentException("--parallel needs a whole number from 1 to 16.");
                    break;
                case ("board" or "topic" or "check", "--delay"):
                    if (!double.TryParse(Value(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var s) || s > 3600)
                        throw new ArgumentException("--delay needs a number of seconds.");
                    o.Delay = TimeSpan.FromSeconds(s);
                    break;
                case ("board", _) when Number(name) is { } board: o.Boards.Add(board); break;
                case ("topic" or "check", _) when TopicId(name, o.BaseUrl) is { } topic: o.Topics.Add(topic); break;
                default: throw new ArgumentException($"{command} does not accept: {name}");
            }
        }
        if (command == "login" && o.User is null) throw new ArgumentException("login needs --user.");
        if (command == "board" && o.Boards.Count == 0) throw new ArgumentException("board needs at least one board number.");
        if (command == "topic" && o.Topics.Count == 0) throw new ArgumentException("topic needs at least one topic number or link.");
        if (o.CookieFile is not null && !File.Exists(o.CookieFile))
            throw new ArgumentException($"Cookie file not found: {o.CookieFile}");
        return o;
    }

    public static Uri ForumUrl(string text)
    {
        var url = text.Split('?', '#')[0];
        if (!url.EndsWith(".php", StringComparison.OrdinalIgnoreCase))
            url = url.TrimEnd('/') + "/index.php";
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is ("http" or "https") ? uri
            : throw new ArgumentException("The forum's address must start with http:// or https://.");
    }

    /// <summary>Accepts 12, 12.0 or a link to the topic on the same forum.</summary>
    private static int? TopicId(string text, Uri forum)
    {
        if (Regex.Match(text, @"^(\d{1,9})(\.\w+)?$") is { Success: true } plain) return Number(plain.Groups[1].Value);
        if (!Uri.TryCreate(text, UriKind.Absolute, out var link)) return null;
        if (link.Host != forum.Host) throw new ArgumentException($"That link is not on {forum.Host}: {text}");
        var m = ForumPage.Link.Match(text);
        return m.Success && m.Groups[1].Value.Equals("topic", StringComparison.OrdinalIgnoreCase) ? Number(m.Groups[2].Value) : null;
    }

    private static int? Number(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
}
