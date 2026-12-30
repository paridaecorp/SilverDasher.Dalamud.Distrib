using System.Collections.Immutable;

namespace SilverDasher;

// The bare points of the map the player looks at, for when there is no live board: another map, or
// a line not known yet. They come from the site, so a new patch needs no new plugin.
internal sealed partial class ClientSession
{
    internal const int ZoneKeepMs = 6 * 3600_000, ZoneRetryMs = 60000;
    // On the player's own map the live board usually arrives first.
    internal int ZoneWaitMs = 300, ZoneWaitHereMs = 2000;
    private ImmutableDictionary<uint, Marker[]> zones = ImmutableDictionary<uint, Marker[]>.Empty;
    private readonly Dictionary<uint, long> zoneNext = [];
    private uint shownMap;
    private long shownAt;

    private void Look(uint displayed)
    {
        if (displayed == shownMap) return;
        shownMap = displayed; shownAt = Json.Now;
    }
    private void LoadZone(Frame f)
    {
        var id = shownMap;
        if (id == 0 || !Catalog.HuntMaps.Contains((int)id) || f.At < zoneNext.GetValueOrDefault(id)) return;
        var here = id == f.Territory;
        if (f.At - shownAt < (here ? ZoneWaitHereMs : ZoneWaitMs)) return;
        if (here && board is { Instance: >= 0, KnownCycle: true, Points.Length: > 0 } && error.Length == 0) return;
        if (pending.Contains("zone")) return;
        zoneNext[id] = f.At + ZoneRetryMs;
        Request("zone", $"api/hunts/zones/{id}", data =>
        {
            zones = zones.SetItem(id, Scout.LocalMarkers(data));
            zoneNext[id] = Json.Now + ZoneKeepMs;
        }, fail: _ => { });
    }
}
