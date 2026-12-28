using System.Text;

namespace SmfClaw;

/// <summary>Runs one command. Shared by the command line, the prompt and the window; reports through Console.</summary>
public static class Commands
{
    /// <summary>Exit code when the saved login no longer works.</summary>
    public const int SessionExpired = 3;

    public static async Task<int> RunAsync(string[] command, CancellationToken ct, bool showHelp = false)
    {
        Options options;
        try { options = Options.Parse(command); }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine($"Error: {e.Message}" + (showHelp ? $"\n\n{Options.Help}" : ""));
            return 2;
        }

        try
        {
            return options.Command switch
            {
                "login" => await LoginAsync(options, ct),
                "logout" => Logout(options),
                _ => await DownloadAsync(options, ct),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Progress.Clear();
            Console.Error.WriteLine("Stopped. Run the same command again to resume.");
            return 130;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FetchException or OperationCanceledException)
        {
            Progress.Clear();
            Console.Error.WriteLine($"Error: {e.Message}");
            return e is SessionExpiredException ? SessionExpired : 1;
        }
    }

    private static async Task<int> LoginAsync(Options options, CancellationToken ct)
    {
        var password = options.Password ?? Environment.GetEnvironmentVariable("SMF_PASSWORD") ?? ReadPassword(options.User!, ct);
        using var client = new ForumClient(options);
        await client.LoginAsync(options.User!, password, ct);
        var path = SessionStore.Save(options.BaseUrl, client.CookieHeader);
        SessionStore.SaveLast(options.BaseUrl.AbsoluteUri, options.User);
        Console.WriteLine($"Logged in as {options.User}. Session saved to {path}");
        return 0;
    }

    private static int Logout(Options options)
    {
        Console.WriteLine(SessionStore.Delete(options.BaseUrl) ? "Saved session deleted." : "No saved session for this forum.");
        return 0;
    }

    private static async Task<int> DownloadAsync(Options options, CancellationToken ct)
    {
        var cookie = options.CookieFile is null ? SessionStore.Load(options.BaseUrl) : File.ReadAllText(options.CookieFile);
        using var client = new ForumClient(options, cookie);
        Console.WriteLine(cookie is null ? "No saved session: continuing as a guest."
            : options.CookieFile is null ? "Using saved session." : "Using cookie file.");
        if (cookie is not null && !await client.IsLoggedInAsync(ct))
            throw new SessionExpiredException("the session has expired or is not valid; run the login command again (or logout to continue as a guest)");
        return options.Command == "check" ? await new Checker(options, client).RunAsync(ct)
            : await new Exporter(options, client).RunAsync(ct);
    }

    private static string ReadPassword(string user, CancellationToken ct)
    {
        Console.Error.Write($"Password for {user}: ");
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var typed = new StringBuilder();
        while (true)
        {
            while (!Console.KeyAvailable)
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(30);
            }
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) typed.Length = Math.Max(0, typed.Length - 1);
            else if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
        }
        Console.Error.WriteLine();
        return typed.ToString();
    }
}
