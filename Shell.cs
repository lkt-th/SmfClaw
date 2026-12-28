using System.Text.RegularExpressions;

namespace SmfClaw;

/// <summary>
/// Interactive prompt. Fills in the forum address and hands each line to the
/// same code that runs one-off commands.
/// </summary>
public sealed class Shell(Func<string[], Task<int>> run)
{
    private const string Help = """
          /login [forum-url]             Log in (asks for what it needs)
          /topic <number or link>...     Download only these topics
          /board <number>...             Download whole boards
          /check [number or link]...     Look for new posts in these topics, or in all saved ones
          /logout                        Delete the saved session
          /help                          Show this list
          /exit                          Close the app (or Ctrl+C)

        Pictures in posts are not downloaded unless you add --include-images.
        /topic and /board also accept --out, --delay, --parallel, --attachments, --cookie-file and --user-agent;
        /topic also accepts --refresh (get new posts), /board --max-topics.
        /check accepts --out, --delay, --parallel, --cookie-file and --user-agent. Ctrl+C stops a running download.
        """;

    private string? _forum, _user;

    public async Task<int> RunAsync()
    {
        Console.WriteLine("SmfClaw - save SMF forum topics for offline reading\n");
        Console.WriteLine(Help + "\n");
        (_forum, _user) = SessionStore.LoadLast();
        if (_forum is not null)
            Console.WriteLine($"Forum: {_forum}\n" + (_user is null ? "" : $"User:  {_user}\n")
                + (SessionStore.Load(new Uri(_forum)) is null ? "Not logged in: use /login." : "Saved session found: no need to log in again."));

        while (Ask("smfclaw> ") is { } line)
        {
            var words = Regex.Matches(line, "\"([^\"]*)\"|\\S+")
                .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value).ToList();
            if (words.Count == 0) continue;
            var command = words[0].TrimStart('/').ToLowerInvariant();
            words.RemoveAt(0);
            switch (command)
            {
                case "exit" or "quit": return 0;
                case "help" or "?": Console.WriteLine(Help); break;
                case "login" or "logout" or "topic" or "board" or "check": await ForwardAsync(command, words); break;
                default: Console.Error.WriteLine($"Unknown command: {command}. Type /help for the list."); break;
            }
        }
        return 0;
    }

    private async Task ForwardAsync(string command, List<string> words)
    {
        if (command is "topic" or "board" && words.Count == 0)
        {
            Console.Error.WriteLine($"Usage: /{command} <number>...");
            return;
        }
        if (command == "login" && words.Count > 0 && !words[0].StartsWith('-'))
        {
            if (!SetForum(words[0])) return;
            words.RemoveAt(0);
        }
        if (_forum is null && !(Ask("Forum address: ") is { } typed && SetForum(typed))) return;
        if (command == "login" && !words.Contains("--user"))
        {
            var user = Ask(_user is null ? "Username: " : $"Username [{_user}]: ")?.Trim();
            if (user == "") user = _user; // Enter keeps the remembered name
            if (string.IsNullOrEmpty(user)) return;
            words.AddRange(["--user", user]);
        }
        if (await run([command, _forum!, .. words]) != 0) return;
        if (command == "login") (_forum, _user) = SessionStore.LoadLast();
        else if (command != "logout") SessionStore.SaveLast(_forum!, _user);
    }

    private bool SetForum(string text)
    {
        try
        {
            var forum = Options.ForumUrl(text.Trim()).AbsoluteUri;
            if (forum != _forum) _user = null; // the name belongs to the other forum
            _forum = forum;
            return true;
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine($"Error: {e.Message}");
            return false;
        }
    }

    private static string? Ask(string prompt)
    {
        Console.Write(prompt);
        return Console.ReadLine();
    }
}
