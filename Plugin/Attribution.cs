namespace SilverDasher;

// The game's message says who killed it, the object table which one died: 2 s apart, the message last
// (2.03 to 2.10 s, measured 2026-12-30). Where two killers would fit one death, nobody gets it.
internal sealed class Attribution
{
    internal record Hit(string Victim, uint Killer, string Name, uint Home, long At);
    internal record Death(uint Actor, string Victim, long At);
    private readonly Dictionary<uint, uint> alive = [];
    private readonly List<Hit> hits = [];
    private readonly List<Death> deaths = [];
    private const int Usual = 2050, Close = 400, Early = -1200, Late = 3500;

    public void HitBy(Hit hit) => hits.Add(hit);

    public void Observe(Dictionary<uint, (string Name, uint Hp)> nearby, long now)
    {
        foreach (var (id, mob) in nearby)
        {
            if (mob.Hp == 0 && alive.GetValueOrDefault(id) > 0)
                deaths.Add(new(id, mob.Name, now));
            alive[id] = mob.Hp;
        }
        foreach (var id in alive.Keys.Where(id => !nearby.ContainsKey(id)).ToArray()) alive.Remove(id);
    }

    public List<(Hit Hit, Death Death)> Matches(long now)
    {
        var found = new List<(Hit, Death)>();
        while (deaths.FirstOrDefault(d => now - d.At > Late) is { } death)
        {
            // Everything that may belong to this death or to one at the same moment.
            var same = deaths.Where(d => d.Victim == death.Victim && d.At - death.At <= Close).ToArray();
            int Off(Hit h, Death? d = null) => (int)Math.Abs(h.At - (d ?? death).At - Usual);
            var fits = hits.Where(h => h.Victim == death.Victim && h.At - death.At is >= Early and <= Late &&
                !deaths.Any(d => d.Victim == h.Victim && Off(h, d) < Off(h) - Close)).ToArray();
            var best = fits.Length == 0 ? 0 : fits.Min(h => Off(h));
            var near = fits.Where(h => Off(h) <= best + Close).ToArray();
            deaths.Remove(death);
            if (near.Length == 0) continue;
            if (near.Length < same.Length || near.Any(h => h.Killer != near[0].Killer))
            {
                deaths.RemoveAll(same.Contains);
                hits.RemoveAll(near.Contains);
                continue;
            }
            var hit = near.MinBy(h => h.At)!;
            hits.Remove(hit);
            found.Add((hit, death));
        }
        hits.RemoveAll(h => now - h.At > 2 * Late);
        return found;
    }
}
