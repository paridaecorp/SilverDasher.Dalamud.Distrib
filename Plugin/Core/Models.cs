using System.Text.Json;

namespace SilverDasher;

internal static class Json
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    public static JsonElement Field(this JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var result) ? result : default;
    public static JsonElement[] Rows(this JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().ToArray() : [];
    public static JsonElement[] Rows(this JsonElement e, string key) => e.Field(key).Rows();
    public static string Text(this JsonElement e, string key) => e.Field(key).ToString();
    public static int Num(this JsonElement e, string key, int fallback = 0) =>
        e.Field(key) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n) ? n : fallback;
    public static long Long(this JsonElement e, string key) =>
        e.Field(key) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt64(out var n) ? n : 0;
    // The online lists write some numbers as text.
    public static int Int(JsonElement v) => int.TryParse(v.ToString(), out var n) ? n : 0;
    public static double Number(this JsonElement v) => v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    public static bool Flag(this JsonElement e, string key) => e.Field(key).ValueKind == JsonValueKind.True;
    public static long Time(this JsonElement e, string key) =>
        DateTimeOffset.TryParse(e.Text(key), out var t) ? t.ToUnixTimeMilliseconds() : 0;
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

internal record Mob(uint Actor, int Id, uint Base, uint Hp, uint Max, int Level, float X, float Y, float Z);
internal record Fate(int Id, long Start, int Progress, string Name, int Duration, float X, float Y, bool Ended);
internal record Ce(int Id, int Stage, int Players, int Progress, long Stamp, long Left, long Duration);
internal record Travel(int To, int State, int Position, int Wait);
internal record Player(uint Id, string Name, uint Home, uint Hp, float X, float Y, uint Pet);
internal record Frame(long At, int Visit, int World, int Territory, int Instance, uint Id, string Name, uint Home,
    string Server, float X, float Y, bool Taxi, List<Player> Players, Fate[] Fates, object[] Events, List<Mob>? Nearby,
    uint? Dummy, Ce[]? Ce, Travel? Travel)
{
    public bool Island => Catalog.IsIsland(Territory);
}
internal record Away(bool Loading);
internal record Update(string Status, string Topic = "", string Payload = "");

internal record Target(string Name, int Map, int Patch, string Rank = "", bool Special = false, int Index = -1, bool Duty = false);
internal record World(string Name, int Dc);
internal record Catalog(Dictionary<int, World> Worlds, Dictionary<int, string> Territories, Dictionary<int, Target> Hunts,
    Dictionary<int, Target> Fates, Dictionary<int, Target> Ces, Dictionary<int, string> Patches)
{
    // Only the session's worker reads and replaces these (OnlineData).
    public Dictionary<int, World> Worlds { get; private set; } = Worlds;
    public Dictionary<int, string> Territories { get; private set; } = Territories;
    public Dictionary<int, Target> Hunts { get; private set; } = Hunts;
    public Dictionary<int, Target> Fates { get; private set; } = Fates;
    public Dictionary<int, Target> Ces { get; private set; } = Ces;
    public Dictionary<int, string> Patches { get; private set; } = Patches;
    public Dictionary<string, int> Versions { get; init; } = [];
    public int Version(string name) => Versions?.GetValueOrDefault(name) ?? 0;

    // The maps an S lives on, for every thread. Where it can appear there comes from the site (Zones.cs).
    private static volatile IReadOnlySet<int>? grounds;
    public static IReadOnlySet<int> HuntMaps => grounds ??= Bundled().Grounds();
    private HashSet<int> Grounds() => Hunts.Values.Where(h => h.Rank == "S").Select(h => h.Map).ToHashSet();
    public void Publish() => grounds = Grounds();

    public static Catalog Bundled()
    {
        using var resource = typeof(Catalog).Assembly.GetManifestResourceStream("SilverDasher.Catalog")!;
        return JsonSerializer.Deserialize<Catalog>(resource, Json.Web)!;
    }
    public Catalog Copy() => this with { Versions = new(Versions) };
    public void Take(string name, Catalog from)
    {
        switch (name)
        {
            case "worlds": Worlds = from.Worlds; break;
            case "territories": Territories = from.Territories; break;
            case "patches": Patches = from.Patches; break;
            case "hunts": Hunts = from.Hunts; break;
            case "fates": Fates = from.Fates; break;
            case "ces": Ces = from.Ces; break;
        }
        Versions[name] = from.Version(name);
    }
    // One online list in place of the old one. A list that lost half its rows is a broken one.
    public void Put(string name, JsonElement data, HashSet<int> special)
    {
        Dictionary<int, T> Read<T>(Dictionary<int, T> old, Func<int, JsonElement, T> row)
        {
            var rows = (data.ValueKind == JsonValueKind.Object ? data.EnumerateObject().Select(p => (Id: int.Parse(p.Name), p.Value))
                : data.Rows().Select(p => (Id: Json.Int(p.Field("code")), Value: p))).ToDictionary(p => p.Id, p => row(p.Id, p.Value));
            return rows.Count > 0 && rows.Count * 2 >= old.Count ? rows : throw new InvalidDataException(name);
        }
        static string Name(JsonElement e) => e.Field("name") is { ValueKind: JsonValueKind.Object } all
            ? all.Text("chs") is { Length: > 0 } chs ? chs : all.Text("en") : e.Text("name");
        static int Map(JsonElement e) => Json.Int(e.Field("territory"));
        static int Patch(JsonElement e) => Json.Int(e.Field("patch"));
        switch (name)
        {
            case "worlds": Worlds = Read(Worlds, (_, e) => new World(Name(e), e.Num("dc_id"))); break;
            case "territories": Territories = Read(Territories, (_, e) => Name(e)); break;
            case "patches": Patches = Read(Patches, (_, e) => Name(e)); break;
            case "hunts": Hunts = Read(Hunts, (_, e) => new Target(Name(e), Map(e), Patch(e), e.Text("rank"))); break;
            case "fates": Fates = Read(Fates, (id, e) => new Target(Name(e), Map(e), Patch(e), Special: special.Contains(id))); break;
            case "ces": Ces = Read(Ces, (_, e) => new Target(Name(e), Map(e), 0, Index: e.Num("index", -1), Duty: e.Flag("duty"))); break;
        }
    }
    internal static bool IsIsland(int t) => Islands.Has(t);
    public string MapName(int map) => Territories.GetValueOrDefault(map) ?? map.ToString();
    public string WorldName(int world) => Worlds.GetValueOrDefault(world)?.Name ?? (world == 0 ? "全区" : world.ToString());
    public ReceiveOptions Default => new(false, false, true, false, false, "all", [],
        Hunts.Where(p => p.Value.Rank is "S" or "SS" or "SSMinion").Select(p => "h" + p.Key).ToHashSet());

    public Menu BuildMenu()
    {
        TreeItem Group(string name, IEnumerable<TreeItem> rows)
        {
            var children = rows.Where(n => n.Keys.Length > 0).ToArray();
            return new(name, children.SelectMany(n => n.Keys).Distinct().ToArray(), children);
        }
        TreeItem Leaf(string prefix, int id, Target t, bool withMap = false) =>
            new((withMap ? MapName(t.Map) + " · " : "") + t.Name, [prefix + id], []);
        string Patch(int n) => Patches.GetValueOrDefault(n) ?? "其他";
        string Rank(Target t) => t.Rank == "SSMinion" ? "SS" : t.Rank;
        string[] ranks = ["SS", "S", "A", "B"];
        TreeItem ByRank(string rank, IEnumerable<KeyValuePair<int, Target>> rows) =>
            Group(rank, rows.Where(p => Rank(p.Value) == rank).Select(p => Leaf("h", p.Key, p.Value, true)));
        var patches = Hunts.GroupBy(p => p.Value.Patch).OrderBy(g => g.Key).ToArray();
        var hunts = Group("全部狩猎", patches.Select(p => Group(Patch(p.Key), ranks.Select(r => ByRank(r, p)))));
        var levels = Group("按等阶", ranks.Select(r => Group("全部 " + r, patches.Select(p => ByRank(r, p) with { Name = Patch(p.Key) }))));
        IEnumerable<TreeItem> ByMap(string prefix, IEnumerable<KeyValuePair<int, Target>> rows) =>
            rows.GroupBy(p => p.Value.Map).OrderBy(g => g.Key).Select(g => Group(MapName(g.Key), g.Select(p => Leaf(prefix, p.Key, p.Value))));
        var fate = Group("全部临危受命 (F.A.T.E.)", Fates.GroupBy(p => p.Value.Patch).OrderBy(g => g.Key)
            .Select(p => Group(Patch(p.Key), ByMap("f", p))));
        var special = Group("全部特殊 FATE", ByMap("f", Fates.Where(p => p.Value.Special)));
        var ce = Group("全部紧急遭遇战 (C.E.)", ByMap("ce", Ces.OrderByDescending(p => p.Value.Duty)));
        return new([new("狩猎", [hunts, levels]), new("FATE", [fate, special, ce])],
            Worlds.Select(p => new Server(p.Key, p.Value.Name, p.Value.Dc)).ToArray());
    }

    public string[] Topics(ReceiveOptions o, int world, int map)
    {
        if (!o.Enabled || !Worlds.TryGetValue(world, out var current)) return [];
        string[] paths = o.Scope switch
        {
            "here" => [current.Dc + "/" + world],
            "dc" => [current.Dc + "/+"],
            "custom" => Worlds.GroupBy(p => p.Value.Dc).SelectMany(g => g.All(p => o.Servers.Contains(p.Key))
                ? new[] { g.Key + "/+" } : g.Where(p => o.Servers.Contains(p.Key)).Select(p => g.Key + "/" + p.Key)).ToArray(),
            _ => ["+/+"]
        };
        var topics = new HashSet<string>();
        foreach (var (id, t) in Hunts) if (o.Selected.Contains("h" + id))
            foreach (var path in paths) topics.Add($"h/{path}/{id}");
        foreach (var (id, t) in Fates)
        {
            if (!o.Selected.Contains("f" + id) && !(o.Zone && t.Map == map && IsIsland(map))) continue;
            if (IsIsland(t.Map)) topics.Add($"f/+/0/{id}");
            else foreach (var path in paths) topics.Add($"f/{path}/{id}");
        }
        foreach (var group in Ces.GroupBy(p => p.Value.Map))
        {
            var ids = group.Where(p => o.Selected.Contains("ce" + p.Key) || o.Zone && p.Value.Map == map).ToArray();
            if (ids.Length == group.Count()) topics.Add($"ce/{group.Key}/+/+");
            else foreach (var p in ids) topics.Add($"ce/{group.Key}/+/{p.Key}");
        }
        return topics.ToArray();
    }
}
