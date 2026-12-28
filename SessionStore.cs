using System.Text.RegularExpressions;

namespace SmfClaw;

/// <summary>
/// Keeps one login cookie per forum in the user's own profile, away from the
/// project and output folders so it is not committed or shared by accident.
/// </summary>
public static class SessionStore
{
    // SMFCLAW_DATA lets the tests stay out of the real profile.
    public static string Folder => Environment.GetEnvironmentVariable("SMFCLAW_DATA") is { Length: > 0 } custom ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "SmfClaw");

    /// <summary>
    /// Forum and user name last used, so the prompt need not ask again. The file
    /// holds the address on the first line and the user name, if known, on the second.
    /// </summary>
    public static (string? Forum, string? User) LoadLast()
    {
        var path = Path.Combine(Folder, "last-forum.txt");
        var lines = File.Exists(path) ? File.ReadAllLines(path) : [];
        if (lines.Length == 0 || !Uri.TryCreate(lines[0].Trim(), UriKind.Absolute, out var uri)) return (null, null);
        return (uri.AbsoluteUri, lines.Length > 1 && lines[1].Trim() is { Length: > 0 } user ? user : null);
    }

    public static void SaveLast(string forum, string? user)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllLines(Path.Combine(Folder, "last-forum.txt"), user is null ? [forum] : [forum, user]);
    }

    public static string PathFor(Uri forum)
    {
        var name = Regex.Replace($"{forum.Scheme}_{forum.Authority}{forum.AbsolutePath}", @"[^\w.-]", "_");
        return Path.Combine(Folder, name + ".cookie");
    }

    public static string? Load(Uri forum) =>
        PathFor(forum) is var path && File.Exists(path) ? File.ReadAllText(path) : null;

    public static string Save(Uri forum, string cookie)
    {
        var path = PathFor(forum);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Delete(path);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        // Windows profiles are already private to the user.
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var writer = new StreamWriter(path, options);
        writer.Write(cookie);
        return path;
    }

    public static bool Delete(Uri forum)
    {
        var path = PathFor(forum);
        var existed = File.Exists(path);
        if (existed) File.Delete(path);
        return existed;
    }
}
