using System.Net;
using System.Text.Json;

namespace SilverDasher;

// Names, maps and rules that change with the game's patches. The plugin brings a copy for the first
// start; newer ones come from the files the ACT plugin updates itself from, and are kept in `folder`.
internal sealed class OnlineData : IDisposable
{
    internal const string Lists = "https://garlandtools.cn/silv/", RulesUrl = "https://nest.garlandtools.cn/exploration-rules.json";
    // What this plugin understands. A file of another format is left alone.
    private const int RulesFormat = 1;
    private static readonly string[] Names = ["worlds", "territories", "patches", "hunts", "fates", "spfates", "ces"];
    private readonly string folder;
    private readonly HttpClient http;
    private string CatalogFile => Path.Combine(folder, "catalog.json");
    private string RulesFile => Path.Combine(folder, "islands.json");
    private sealed record SavedRules(string Tag, IslandRule[] Data);
    private string rulesTag = "";

    public OnlineData(string folder, HttpMessageHandler? handler = null)
    {
        this.folder = folder;
        http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 8 * 1024 * 1024
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(SiteClient.UserAgent);
    }

    // The bundled copy, with whatever an earlier update brought that is newer.
    public Catalog Load()
    {
        var catalog = Catalog.Bundled();
        if (Read<Catalog>(CatalogFile) is { Hunts: not null, Fates: not null, Worlds: not null, Territories: not null, Ces: not null, Patches: not null } saved)
            foreach (var name in Names)
                if (saved.Version(name) > catalog.Version(name)) catalog.Take(name, saved);
        if (Read<SavedRules>(RulesFile) is { Tag: { } tag, Data: var rules } && Islands.Use(rules)) rulesTag = tag;
        return catalog;
    }
    private static T? Read<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json.Web) : null; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }
    private void Write(string file, object data)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(data, data.GetType(), Json.Web));
        File.Move(file + ".tmp", file, true);
    }

    private async Task<JsonElement> Get(string name, CancellationToken token)
    {
        using var response = await http.GetAsync(Lists + name + ".json", token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<JsonElement>((await response.Content.ReadAsStringAsync(token).ConfigureAwait(false)).TrimStart('\uFEFF'));
    }

    // Null when nothing is newer. Never touches `current`: the caller takes the result over on its own thread.
    public async Task<Catalog?> Newer(Catalog current, CancellationToken token)
    {
        var remote = await Get("versions", token).ConfigureAwait(false);
        var names = Names.Where(n => remote.Num(n) > current.Version(n)).ToHashSet();
        if (names.Count == 0) return null;
        // Which FATEs are special is a list of its own.
        if (names.Contains("fates") || names.Contains("spfates")) names.UnionWith(["fates", "spfates"]);
        var fresh = current.Copy();
        var special = names.Contains("spfates") ? Special((await Get("spfates", token).ConfigureAwait(false)).Rows("data")) : [];
        foreach (var name in names)
        {
            if (name != "spfates") fresh.Put(name, (await Get(name, token).ConfigureAwait(false)).Field("data"), special);
            fresh.Versions[name] = remote.Num(name);
        }
        Write(CatalogFile, fresh);
        return fresh;
    }
    private static HashSet<int> Special(IEnumerable<JsonElement> groups)
    {
        var ids = new HashSet<int>();
        foreach (var g in groups)
        {
            ids.UnionWith(g.Rows("items").Select(Json.Int));
            ids.UnionWith(Special(g.Rows("subGroups")));
        }
        return ids;
    }

    // Null when they are the same, or the site has none that this plugin understands.
    public async Task<IslandRule[]?> NewerRules(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, RulesUrl);
        if (rulesTag.Length > 0) request.Headers.TryAddWithoutValidation("If-None-Match", rulesTag);
        using var response = await http.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotModified) return null;
        response.EnsureSuccessStatusCode();
        // A site without the file answers with its start page.
        if (response.Content.Headers.ContentType?.MediaType != "application/json") return null;
        var data = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        if (data.Num("format") != RulesFormat) return null;
        var rules = data.Field("data").Deserialize<IslandRule[]>(Json.Web);
        if (!Islands.Valid(rules)) throw new InvalidDataException("exploration rules");
        rulesTag = response.Headers.ETag?.ToString() ?? "";
        Write(RulesFile, new SavedRules(rulesTag, rules!));
        return rules;
    }
    public void Dispose() => http.Dispose();
}
