using System.Text.Json;

namespace SilverDasher;

internal record Policy(Dictionary<int, int[]> Allowed, long Until, int Hunt = 6, int Ordinary = 24, int Exploration = 6);
internal record Notice(string Kind, int Id, int World, int Map, int Instance, int Value, uint Actor = 0,
    int? X = null, int? Y = null, int Stage = 0, int Participants = 0, long Ends = 0);

internal sealed class Reports(Catalog catalog)
{
    private readonly HashSet<uint> known = [];
    private readonly Dictionary<uint, long> dead = [];
    private readonly Dictionary<uint, (long At, int Hp)> mobs = [];
    private readonly Dictionary<int, (long Start, long At, long Seen, bool Finished)> runs = [];
    private readonly Dictionary<int, (Ce Row, long At)> ces = [];
    private string fingerprint = "";
    private long lastFp, seenQueue, lastQueue;
    private int visit, lastIsland;
    private Travel? queue;
    internal static int Coord(float x) => (int)((x * .02 + 21.5) * 100);
    internal static long Deadline(Ce c, long now)
    {
        foreach (var end in new[] { c.Stamp, c.Stamp + c.Duration })
            if (end > now - 5 && end < now + 7200 && Math.Abs(end - now - c.Left) <= 3) return end;
        return 0;
    }
    public void Scan(Frame frame, int island, Policy policy, bool share, Action<object> send, Action<Notice> accept)
    {
        if (frame.Nearby == null || !catalog.Worlds.ContainsKey(frame.World)) return;
        var now = frame.At / 1000;
        int w = frame.World, m = frame.Territory, i = frame.Island ? island : frame.Instance;
        var ts = now.ToString();
        if (visit != frame.Visit)
        {
            visit = frame.Visit; lastIsland = 0; lastFp = 0; fingerprint = "";
            dead.Clear(); mobs.Clear(); known.Clear(); runs.Clear(); ces.Clear();
        }
        var identified = frame.Island && island > 0 && lastIsland != island;
        lastIsland = island;
        var current = frame.Fates.Where(e => !catalog.Fates.TryGetValue(e.Id, out var f) || f.Map == 0 || f.Map == m).ToArray();
        var dynamicEvents = (frame.Ce ?? []).Where(c => catalog.Ces.GetValueOrDefault(c.Id)?.Map == m &&
            c.Progress is >= 0 and <= 100 && c.Stage is >= 1 and <= 3).ToArray();
        if (frame.Island)
        {
            var f = current.Where(e => !e.Ended && e.Progress < 100 && e.Start >= now - 86400 && e.Start <= now + 60)
                .Select(e => new long[] { e.Id, e.Start, e.Duration }).OrderBy(a => a[0]).ToArray();
            var ce = dynamicEvents.Select(c => new long[] { catalog.Ces[c.Id].Index, c.Stage, Deadline(c, now) })
                .Where(a => a[0] >= 0 && a[2] != 0).OrderBy(a => a[0]).ToArray();
            var value = JsonSerializer.Serialize(new { f, ce, d = frame.Dummy });
            if (now - lastFp >= 60 || (fingerprint != value && now - lastFp >= 2))
            {
                if (frame.Dummy is > 0) send(new { t = "fp", m, w, i, ts, vis = visit, f, ce, d = frame.Dummy });
                else send(new { t = "fp", m, w, i, ts, vis = visit, f, ce });
                fingerprint = value; lastFp = now;
            }
        }
        var allowed = policy.Until > frame.At ? policy.Allowed.GetValueOrDefault(m) : null;
        var records = new List<object>();
        foreach (var mob in frame.Nearby)
        {
            var a = mob.Actor; var id = mob.Id;
            if (a == 0 || id == 0 || mob.Max == 0 || mob.Hp > mob.Max) continue;
            if (share && known.Add(a))
                records.Add(new { n = id, b = mob.Base, chp = mob.Hp, mhp = mob.Max, lv = mob.Level, x = mob.X, y = mob.Y, z = mob.Z });
            if (allowed?.Contains(id) == true)
            {
                if (mob.Hp > 0 && now - dead.GetValueOrDefault(a) >= 15) dead.Remove(a);
                if (mob.Hp == 0 && dead.TryAdd(a, now))
                {
                    var body = new Dictionary<string, object>{{"t","die"},{"m",m},{"id",id},{"a",a},{"at",frame.At},
                        {frame.Island ? "vis" : "w",frame.Island ? visit : w}};
                    if (i != 0) body["i"] = i;
                    send(body);
                }
            }
            if (!catalog.Hunts.TryGetValue(id, out var h) || h.Map != 0 && h.Map != m) continue;
            int hp = (int)Math.Ceiling(100.0 * mob.Hp / mob.Max);
            var previous = mobs.GetValueOrDefault(a);
            if (hp == 0 ? previous.Hp == 0 : now - previous.At < policy.Hunt) continue;
            mobs[a] = (now, hp);
            var c = new { x = Coord(mob.X), y = Coord(mob.Y) };
            send(new { t = "hunt", m, w, i, ts, id, a, hp, c });
            accept(new("h", id, w, m, i, hp, a, c.x, c.y));
        }
        foreach (var r in records.Chunk(200)) send(new { t = "catalog", m, w, i, ts, scan = 0, r });
        foreach (var row in current)
        {
            int id = row.Id, p = row.Progress;
            bool finished = row.Ended || p == 100;
            if (runs.TryGetValue(id, out var old) && old.Start == row.Start)
            {
                runs[id] = (old.Start, old.At, now, old.Finished);
                if (old.Finished || !identified && !finished && now - old.At < (frame.Island ? policy.Exploration : policy.Ordinary)) continue;
            }
            else if (finished) continue;
            runs[id] = (row.Start, now, now, finished);
            var c = new { x = Coord(row.X), y = Coord(row.Y) };
            var t = finished && p < 100 ? "fend" : "fate";
            if (row.Start > 0) send(new { t, m, w, i, ts, id, p, c, st = row.Start, du = row.Duration });
            else send(new { t, m, w, i, ts, id, p, c });
        }
        foreach (var (id, old) in runs.ToArray())
        {
            if (now - old.Seen < 3) continue;
            if (!old.Finished) send(new { t = "fend", m, w, i, ts, id, p = 0 });
            runs.Remove(id);
        }
        if (frame.Island && island > 0 && frame.Ce != null)
        {
            foreach (var row in dynamicEvents)
            {
                int id = row.Id, st = row.Stage, n = row.Players, p = row.Progress;
                if (!identified && ces.TryGetValue(id, out var prev) && prev.Row.Stage == st && now - prev.At < 6) continue;
                var e = Deadline(row, now);
                if (catalog.Ces[id].Index == 0 && st == 1 && n == 0 && p == 0 && e == 0) continue;
                ces[id] = (row, now);
                send(new { t = "ce", m, w, i, ts, id, st, n, p, e });
            }
            foreach (var (id, old) in ces.ToArray())
            {
                if (dynamicEvents.Any(c => c.Id == id) || now - old.At < 2) continue;
                send(new { t = "ce", m, w, i, ts, id, st = 0, n = old.Row.Players, p = old.Row.Progress, e = 0 });
                ces.Remove(id);
            }
        }
        if (frame.Travel is { } q && catalog.Worlds.ContainsKey(q.To) && q.Position >= (q.State == 1 ? 1 : 0) && q.Position <= 5000 && q.Wait <= 600)
        {
            if (queue?.To != q.To || queue.State != q.State || now - lastQueue >= 10)
            {
                send(new { t = "queue", to = q.To, st = q.State, n = q.Position, wt = q.Wait });
                lastQueue = now; queue = q;
            }
            seenQueue = now;
        }
        else if (queue != null && (queue.To == w || now - seenQueue >= 5))
        {
            send(new { t = "queue", to = queue.To, st = queue.To == w ? 3 : 4, n = 0, wt = 0 });
            queue = null;
        }
    }
}
