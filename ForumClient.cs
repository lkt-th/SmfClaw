using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;

namespace SmfClaw;

public sealed record Download(byte[] Data, string ContentType, string? Charset, string Disposition);

/// <summary>Throttled HTTP client that sends the login cookie to the forum host only.</summary>
public sealed class ForumClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly TimeSpan _delay;
    private readonly Dictionary<string, string> _cookies = [];
    private readonly SemaphoreSlim _slots;
    private readonly Lock _gate = new(); // guards _cookies and _nextStart
    private DateTime _nextStart;
    private long _received;

    public long BytesReceived => Interlocked.Read(ref _received);

    public ForumClient(Options options, string? cookieHeader = null)
    {
        _base = options.BaseUrl;
        _delay = options.Delay;
        _slots = new SemaphoreSlim(options.Parallel);
        // Redirects and cookies are handled below: HttpClient would otherwise
        // forward a manual Cookie header to whatever host it is redirected to.
        _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
        }) { Timeout = TimeSpan.FromSeconds(100) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);

        if (cookieHeader is null) return;
        var text = cookieHeader.Trim();
        if (text.StartsWith("cookie:", StringComparison.OrdinalIgnoreCase)) text = text[7..];
        foreach (var part in text.Split(';')) StoreCookie(part);
    }

    private void StoreCookie(string pair)
    {
        var eq = pair.IndexOf('=');
        if (eq <= 0) return;
        lock (_gate) _cookies[pair[..eq].Trim()] = pair[(eq + 1)..].Trim();
    }

    public string CookieHeader
    {
        get { lock (_gate) return string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")); }
    }

    /// <summary>Spaces out requests to the forum, however many run at once. Other hosts are not delayed.</summary>
    private async Task WaitTurnAsync(Uri url, CancellationToken ct)
    {
        if (url.Host != _base.Host) return;
        TimeSpan wait;
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            var start = _nextStart > now ? _nextStart : now;
            _nextStart = start + _delay;
            wait = start - now;
        }
        if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
    }

    /// <summary>When the forum says it is overloaded, every download backs off, not just one.</summary>
    private void Pause(Uri url, TimeSpan time)
    {
        if (url.Host != _base.Host) return;
        lock (_gate)
            if (DateTime.UtcNow + time is var until && until > _nextStart) _nextStart = until;
    }

    private bool IsForum(Uri url) =>
        url.Host == _base.Host && (url.Scheme == "https" || _base.Scheme == "http");

    /// <summary>Submits SMF's own login form and checks that it worked.</summary>
    public async Task LoginAsync(string user, string password, CancellationToken ct)
    {
        var page = await GetAsync(new Uri($"{_base}?action=login"), ct);
        var tags = Html.Tags(Decode(page)).ToList();
        static bool Submits(Tag t) => t is { Name: "form", IsEnd: false } && t["action"]?.Contains("login2") == true;
        var form = tags.FirstOrDefault(t => Submits(t) && t["id"] == "frmLogin") ?? tags.FirstOrDefault(Submits)
            ?? throw new FetchException("login form not found; use board --cookie-file instead");

        var target = new Uri(_base, form["action"]!);
        // Never hand the password to a host other than the one the user named.
        if (!IsForum(target))
            throw new FetchException($"the login form points to {target.GetLeftPart(UriPartial.Authority)}; use that address as the forum URL if it is correct");
        if (target.Scheme == "http")
            Console.Error.WriteLine("Warning: this forum uses plain http, so the password is sent unencrypted.");

        // Hidden fields include the session token that SMF checks.
        var fields = Html.Inside(tags, t => ReferenceEquals(t, form))!
            .Where(t => t.Name == "input" && t["name"] is not null && "hidden".Equals(t["type"], StringComparison.OrdinalIgnoreCase))
            .GroupBy(t => t["name"]!).ToDictionary(g => g.Key, g => g.Last()["value"] ?? "");
        fields["user"] = user;
        fields["passwrd"] = password;
        fields["cookieneverexp"] = "on";

        // Encode as the page does, so Thai names work on TIS-620 forums.
        var encoding = GetEncoding(page);
        var body = string.Join("&", fields.Select(f =>
            $"{HttpUtility.UrlEncode(f.Key, encoding)}={HttpUtility.UrlEncode(f.Value, encoding)}"));
        // Sent once, without retries, to avoid tripping a failed-login lockout.
        string reply;
        try
        {
            using var r = await SendAsync(target, ct, body);
            reply = Decode(await ReadAsync(r, ct));
        }
        catch (HttpRequestException e) { throw new FetchException($"login failed: {e.Message}"); }

        if (await IsLoggedInAsync(ct)) return;
        var error = Regex.Match(reply, @"<(p|div)[^>]*class=""[^""]*error[^""]*""[^>]*>(.*?)</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        var reason = error.Success ? WebUtility.HtmlDecode(Regex.Replace(error.Groups[2].Value, "<[^>]+>", " ")).Trim() : "";
        throw new FetchException("login failed: " + (reason != "" ? reason : "wrong username/password, or the forum needs an extra step such as a CAPTCHA (use board --cookie-file)"));
    }

    /// <summary>SMF shows a logout link to members only.</summary>
    public async Task<bool> IsLoggedInAsync(CancellationToken ct) =>
        Html.Tags(Decode(await GetAsync(_base, ct)))
            .Any(t => t.Name == "a" && t["href"]?.Contains("action=logout") == true);

    private static async Task<Download> ReadAsync(HttpResponseMessage r, CancellationToken ct)
    {
        var type = r.Content.Headers.ContentType;
        var disposition = r.Content.Headers.TryGetValues("Content-Disposition", out var d) ? string.Join(";", d) : "";
        return new Download(await r.Content.ReadAsByteArrayAsync(ct),
            type?.MediaType?.ToLowerInvariant() ?? "", type?.CharSet?.Trim('"'), disposition);
    }

    public async Task<Download> GetAsync(Uri url, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            string error;
            try
            {
                using var r = await SendAsync(url, ct);
                var status = (int)r.StatusCode;
                if (status is not (429 or 500 or 502 or 503 or 504))
                {
                    if (!r.IsSuccessStatusCode) throw new FetchException($"HTTP {status}");
                    var download = await ReadAsync(r, ct);
                    Interlocked.Add(ref _received, download.Data.Length);
                    return download;
                }
                error = $"HTTP {status}";
                if (status is 429 or 503) Pause(url, TimeSpan.FromSeconds(5 << attempt));
            }
            catch (Exception e) when (e is HttpRequestException or IOException
                                      || e is TaskCanceledException && !ct.IsCancellationRequested)
            {
                error = e.Message;
            }
            if (attempt == 3) throw new FetchException(error);
            await Task.Delay(TimeSpan.FromSeconds(5 << attempt), ct);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(Uri url, CancellationToken ct, string? form = null)
    {
        for (var hop = 0; hop < 10; hop++)
        {
            using var request = new HttpRequestMessage(form is null ? HttpMethod.Get : HttpMethod.Post, url);
            if (form is not null)
                request.Content = new StringContent(form, Encoding.ASCII, "application/x-www-form-urlencoded");
            form = null; // a redirect is followed with GET, so the password is never re-sent
            var isForum = IsForum(url);
            if (isForum && CookieHeader is { Length: > 0 } cookies)
                request.Headers.TryAddWithoutValidation("Cookie", cookies);

            HttpResponseMessage response;
            await _slots.WaitAsync(ct);
            try
            {
                await WaitTurnAsync(url, ct);
                response = await _http.SendAsync(request, ct);
            }
            finally { _slots.Release(); }

            if (isForum && response.Headers.TryGetValues("Set-Cookie", out var set))
                foreach (var c in set) StoreCookie(c.Split(';')[0]);

            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } next)
                return response;
            response.Dispose();
            url = new Uri(url, next);
            if (url.Scheme is not ("http" or "https")) throw new FetchException("redirected to an unsupported address");
        }
        throw new FetchException("too many redirects");
    }

    public static string Decode(Download d) => GetEncoding(d).GetString(d.Data).TrimStart('\uFEFF');

    private static Encoding GetEncoding(Download d)
    {
        var name = d.Charset;
        if (string.IsNullOrEmpty(name))
        {
            var head = Encoding.Latin1.GetString(d.Data, 0, Math.Min(d.Data.Length, 4096));
            var m = Regex.Match(head, @"charset=[""']?([\w-]+)", RegexOptions.IgnoreCase);
            name = m.Success ? m.Groups[1].Value : "utf-8";
        }
        // Older Thai boards declare TIS-620 but really contain Windows-874.
        if (name.ToLowerInvariant() is "tis-620" or "tis620" or "iso-8859-11") name = "windows-874";
        try { return Encoding.GetEncoding(name); }
        catch (ArgumentException) { return Encoding.UTF8; }
    }

    public void Dispose() => _http.Dispose();
}

public class FetchException(string message) : Exception(message);

public sealed class SessionExpiredException(string message) : FetchException(message);
