using System.Text.Json;

namespace SilverDasher;

// The overlay's event list (useOverlayLog.ts): what is up now, and what has ended.
internal sealed class LiveFeed(Catalog catalog)
{
    // Reports come every 20 s: after three missed ones the reporter has left. A kill stays for a minute.
    internal const long Stale = 60000, Linger = 60000;
    private readonly Dictionary<string, Entry> current = [];
    private readonly List<Entry> history = [];
    public Entry[] History => history.ToArray();
    // The last hunt that appeared, was pulled or died, for the pages that have no list.
    public Entry? Notice { get; private set; }
    public void ClearHistory() => history.Clear();
    public void Clear() { current.Clear(); Notice = null; }

    private void Retire(Entry e)
    {
        current.Remove(e.Id);
        history.Insert(0, e);
        if (history.Count > 100) history.RemoveAt(100);
    }
    public void Dismiss(string id)
    {
        if (!current.TryGetValue(id, out var e)) return;
        Retire(e.Finished ? e : e with { Ended = Json.Now, Reason = "移除" });
    }
    public Entry[] Live(long now)
    {
        foreach (var e in current.Values.ToArray())
            if (e.Finished) { if (now - e.Ended >= Linger) Retire(e); }
            else if (now - e.At > Stale) Retire(e with { Ended = now, Reason = "消失" });
        return current.Values.ToArray();
    }

    // On the player's map first, then the ranks chosen to come first, then the most advanced;
    // untouched ones by when they last changed, so that a mere repeat never moves a row.
    public static Entry[] Order(IEnumerable<Entry> entries, int map, ICollection<string> hidden, ICollection<string> first, bool hideIslandFates) => entries
        .Where(e => !hidden.Contains(e.Class) && !(hideIslandFates && e.Kind == "f" && Catalog.IsIsland(e.Map)))
        .OrderBy(e => e.Map == map ? 0 : 1).ThenBy(e => first.Contains(e.Class) ? 0 : 1).ThenByDescending(e => e.Done)
        .ThenByDescending(e => e.Changed).ThenBy(e => e.Id, StringComparer.Ordinal).ToArray();

    public Notice? Decode(string topic, JsonElement data)
    {
        var parts = topic.Split('/');
        if (parts.Length != 4 || !int.TryParse(parts[1], out var first) || !int.TryParse(parts[2], out var world) ||
            !int.TryParse(parts[3], out var id)) return null;
        var kind = parts[0];
        if (kind == "ce")
        {
            if (catalog.Ces.GetValueOrDefault(id)?.Map != first || data.Num("st", -1) is < 0 or > 3 ||
                data.Num("p", -1) is < 0 or > 100 || data.Num("n") is < 0 or > 1000) return null;
            return new(kind, id, 0, first, world, data.Num("p"), Stage: data.Num("st"), Participants: data.Num("n"), Ends: data.Long("e"));
        }
        var target = kind == "h" ? catalog.Hunts.GetValueOrDefault(id) : kind == "f" ? catalog.Fates.GetValueOrDefault(id) : null;
        if (target == null) return null;
        var map = data.Num("m", target.Map);
        var hp = data.Num("hp", 100);
        var c = data.Field("c");
        if (map <= 0 || target.Map != 0 && target.Map != map || hp is < 0 or > 100 ||
            (world == 0 ? !Catalog.IsIsland(map) : catalog.Worlds.GetValueOrDefault(world)?.Dc != first)) return null;
        return new(kind, id, world, map, data.Num("i"), kind == "h" ? hp : 100 - hp, (uint)data.Long("a"),
            c.Field("x").ValueKind == JsonValueKind.Number ? c.Num("x") : null,
            c.Field("y").ValueKind == JsonValueKind.Number ? c.Num("y") : null);
    }

    public void Accept(Notice b, ReceiveOptions o, Frame frame, bool local = false)
    {
        if (!o.Enabled) return;
        var target = (b.Kind == "h" ? catalog.Hunts : b.Kind == "f" ? catalog.Fates : catalog.Ces).GetValueOrDefault(b.Id);
        var island = Catalog.IsIsland(b.Map);
        var match = o.Selected.Contains(b.Kind + b.Id);
        if (island && b.Kind != "h") match |= o.Zone && b.Map == frame.Territory;
        else match &= catalog.Worlds.ContainsKey(b.World) && o.Scope switch
        {
            "here" => frame.World == b.World,
            "dc" => catalog.Worlds.GetValueOrDefault(frame.World)?.Dc == catalog.Worlds[b.World].Dc,
            "custom" => o.Servers.Contains(b.World),
            _ => true
        };
        if (!match && !(local && b.Kind == "f" && o.Local)) return;
        var name = target?.Name ?? frame.Fates.FirstOrDefault(f => f.Id == b.Id)?.Name;
        if (string.IsNullOrEmpty(name)) return;
        var rank = b.Kind == "h" ? target!.Rank : b.Kind == "ce" ? "CE" : "FATE";
        var id = $"{b.Kind}-{b.Id}-{b.World}-{b.Map}-{b.Instance}-{(rank == "SSMinion" ? b.Actor : 0)}";
        bool finished = b.Kind == "h" ? b.Value == 0 : b.Kind == "ce" ? b.Stage == 0 : b.Value == 100;
        float? x = b.X / 100f, y = b.Y / 100f;
        if (x is null or 0 || y is null or 0) x = y = null;
        if (b.Kind == "ce" && Islands.Rules(b.Map).FirstOrDefault(r => r.Type == "ce" && r.Id == b.Id)?.Coords is { Length: 2 } spot) (x, y) = (spot[0], spot[1]);
        var now = Json.Now;
        var e = new Entry(id, b.Kind, b.Id, name, rank, b.World, b.World == 0 ? "陆行鸟" : catalog.WorldName(b.World), b.Map, catalog.MapName(b.Map), b.Instance,
            x, y, b.Value, now)
        {
            Changed = now, Special = target?.Special == true, Stage = b.Stage, Players = b.Participants, StageEnds = b.Ends * 1000, StageFrom = now,
            Crystal = x is { } px && y is { } py ? Navigation.Nearest(b.Map, px, py) : "",
            Ended = finished ? now : 0, Reason = !finished ? "" : b.Kind switch { "h" => "死亡", "ce" => "结束", _ => "完成" }
        };
        if (o.Overlay)
        {
            current.TryGetValue(id, out var old);
            // A CE that comes round again is a new one. One that was gone and is reported ended is no news.
            if (old is { Finished: true, Kind: "ce" } && !finished) { Retire(old); old = null; }
            if (b.Kind == "h" && (old == null || Health(old.Progress) != Health(b.Value))) Notice = e;
            if (old != null)
                e = e with
                {
                    X = e.X ?? old.X, Y = e.Y ?? old.Y, Crystal = e.X != null ? e.Crystal : old.Crystal,
                    Changed = old.Progress != e.Progress || old.Stage != e.Stage || !old.Finished && finished ? now : old.Changed,
                    StageFrom = old.Stage == e.Stage ? old.StageFrom : now,
                    Ended = old.Finished ? old.Ended : e.Ended, Reason = old.Finished ? old.Reason : e.Reason
                };
            current[id] = e;
        }
    }
    private static int Health(int hp) => hp <= 0 ? 0 : hp <= 95 ? 1 : hp < 100 ? 2 : 3;
}
