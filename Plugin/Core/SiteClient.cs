using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SilverDasher;

internal sealed class SiteClient : IDisposable
{
    internal static readonly string UserAgent = "SilverDasher-Dalamud/" + typeof(SiteClient).Assembly.GetName().Version;
    private static readonly RequestPacing Shared = new(() => Environment.TickCount64);
    private readonly RequestPacing pacing;
    internal int TimerWait => pacing.WaitSeconds(RequestPacing.Timers);
    internal long Now => pacing.Now;
    private readonly HttpClient http;
    private string? credential;
    private long renewAfter;
    public bool Ready => Volatile.Read(ref credential) != null;

    public SiteClient(HttpMessageHandler? handler = null, RequestPacing? clock = null)
    {
        pacing = clock ?? Shared;
        http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri("https://nest.garlandtools.cn/"),
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 8 * 1024 * 1024
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        pacing.Reserve(path);
        var response = await http.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.TooManyRequests) return response;
        using (response)
        {
            var delay = pacing.Throttled(path, response.Headers.RetryAfter);
            throw new SiteError(429, false, $"HTTP 429 · 已限流，至少等待 {delay} 秒");
        }
    }

    internal async Task<HttpResponseMessage> Wake(HttpContent body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(http.BaseAddress!, "wake")) { Content = body };
        return await Send(request, token).ConfigureAwait(false);
    }

    internal void Authorize(string session)
    {
        if (session.Length != 16 || !session.All(char.IsAsciiLetterOrDigit)) throw new InvalidDataException();
        Volatile.Write(ref credential, session);
    }
    internal void Clear() => Volatile.Write(ref credential, null);

    internal async Task<JsonElement> Request(string path, object? body, CancellationToken token)
    {
        var key = Volatile.Read(ref credential) ?? throw new InvalidOperationException("尚未登录");
        var uri = new Uri(http.BaseAddress!, path);
        if (uri.Scheme != "https" || uri.Authority != http.BaseAddress!.Authority ||
            !(uri.AbsolutePath.StartsWith("/api/hunts/", StringComparison.Ordinal) ||
              uri.AbsolutePath is "/api/accounts/overlay/pair" or "/api/environment")) throw new InvalidOperationException("Unexpected endpoint");
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Accept.Add(new("application/json"));
        if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "text/plain");
        using var response = await Send(request, token).ConfigureAwait(false);
        // Login expiry is distinct from an expired account binding or a denied action.
        if (response.StatusCode == HttpStatusCode.Unauthorized && response.Headers.WwwAuthenticate.Any(h =>
            h.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)) && Environment.TickCount64 >= Interlocked.Read(ref renewAfter))
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref credential, null, key), key))
                Interlocked.Exchange(ref renewAfter, Environment.TickCount64 + 60000);
        }
        var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        JsonElement doc = default;
        try { doc = JsonSerializer.Deserialize<JsonElement>(text); }
        catch (JsonException) when (!response.IsSuccessStatusCode) { }
        if (!response.IsSuccessStatusCode)
            throw new SiteError((int)response.StatusCode, doc.Flag("unbound"), doc.Text("error"));
        if (doc.ValueKind != JsonValueKind.Object) throw new InvalidDataException("无效响应");
        return doc;
    }
    public void Dispose() { Clear(); http.Dispose(); }
}

internal sealed class SiteError(int status, bool unbound, string message) :
    Exception(message.Length is > 0 and < 120 ? message : $"HTTP {status}")
{
    public bool Unbound => unbound;
    public int Status => status;
}
