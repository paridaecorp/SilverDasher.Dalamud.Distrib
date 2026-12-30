namespace SilverDasher;

// The game message supplies names. The overlay also needs the exact actor id.
// Wait for both sources and refuse ambiguous matches, including simultaneous kills.
internal sealed class Attribution
{
    internal record Hit(string Victim, uint Killer, string Name, uint Home, long At);
    internal record Death(uint Actor, string Victim, long At)
    {
        public bool Checked;
    }
    private readonly Dictionary<uint, uint> alive = [];
    private readonly List<Hit> hits = [];
    private readonly List<Death> deaths = [];
    private const int Skew = 1200;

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

    public IEnumerable<(Hit, uint)> Matches(long now)
    {
        foreach (var death in deaths)
        {
            if (death.Checked || now - death.At < 2 * Skew) continue;
            death.Checked = true;
            var matches = hits.Where(h => h.Victim == death.Victim && Math.Abs(h.At - death.At) <= Skew).ToArray();
            if (matches.Length != 1) continue;
            var hit = matches[0];
            if (deaths.Any(d => d.Actor != death.Actor && d.Victim == hit.Victim && Math.Abs(d.At - hit.At) <= Skew)) continue;
            yield return (hit, death.Actor);
        }
        deaths.RemoveAll(d => now - d.At >= 5 * Skew);
        hits.RemoveAll(h => now - h.At >= 5 * Skew);
    }
}
