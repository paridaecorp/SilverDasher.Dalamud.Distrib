namespace SilverDasher;

// UI snapshots contain neither credentials nor game pointers.
// A row of the live list. Kind: h, f or ce. Progress: a hunt's HP, else how much is done.
internal sealed record Entry(string Id, string Kind, int Target, string Name, string Rank, int World, string WorldName, int Map, string MapName, int Instance,
    float? X, float? Y, int Progress, long At)
{
    public long Changed { get; init; }
    public bool Special { get; init; }
    public int Stage { get; init; }
    public int Players { get; init; }
    public long StageEnds { get; init; }
    public long StageFrom { get; init; }
    public string Crystal { get; init; } = "";
    public long Ended { get; init; }
    public string Reason { get; init; } = "";
    // Players still queueing to the world of an S: -1 unknown, 0 everybody is there.
    public int Queue { get; init; } = -1;
    public string QueueText { get; init; } = "";
    public string[] Thanks { get; init; } = [];

    public bool Finished => Ended > 0;
    public string Class => Rank == "SSMinion" ? "SS" : Rank;
    public string Badge => Rank == "SSMinion" ? "SS" : Rank;
    public int Done => Kind == "h" ? 100 - Progress : Kind == "ce" && Stage != 3 ? 0 : Progress;
    private string Line => Instance <= 0 ? "" : Catalog.IsIsland(Map) ? Instance + "号岛" : Instance.ToString();
    public string Place => Kind == "ce" || Line == "" ? MapName : MapName + " " + Line;
    public string Where => Kind == "ce" && Line != "" ? Line : WorldName;
    public string Coords => X is { } x && Y is { } y ? FormattableString.Invariant($"{x:0.0}, {y:0.0}") : "";
    // Of the row: a hunt's HP, a FATE's progress, a CE's time left or progress.
    public float Fill(long now)
    {
        if (Kind != "ce" || Stage == 3) return Progress / 100f;
        return Stage == 0 || StageEnds <= StageFrom ? 0 : Math.Clamp((float)(StageEnds - now) / (StageEnds - StageFrom), 0, 1);
    }
    public uint Color => Kind == "ce" ? Stage switch { 1 => 0x16a34a, 2 => 0xeab308, _ => 0xdc2626 } :
        (Kind == "h" ? Progress : 100 - Progress) switch { 100 => 0x16a34a, > 70 => 0xeab308, _ => 0xdc2626u };
    public string Status(long now)
    {
        var left = Math.Max(0, (Ended + LiveFeed.Linger - now + 999) / 1000);
        if (Kind == "ce")
        {
            if (Finished) return $"已结束，{left}秒后移除";
            var seconds = Math.Max(0, (StageEnds - now + 999) / 1000);
            return (Stage switch { 1 => "报名中", 2 => "追加报名", _ => $"战斗中 · {Progress}%" }) + $" · {Players}" + (StageEnds > 0 ? $" · {seconds / 60}:{seconds % 60:00}" : "");
        }
        if (Kind == "f") return Finished ? $"已完成 · {left} 秒" : Progress + "%";
        return Finished ? $"挂了 {left}s" : (Progress == 100 ? "健康" : Progress > 70 ? "开怪" : "暴打") + $" {Progress}%";
    }
}
internal sealed record Marker(float X, float Y, string Kind, string Ranks, string Tip = "", string Occupant = "");
internal sealed record Mark(float X, float Y, string Rank, string Name);
internal sealed record Board(int[] Lines, int Instance, bool Detected, int Mob, string Name, string Info, Marker[] Points,
    long Since, long Until, int Attempts, bool KnownCycle = false)
{
    public Status? Status { get; init; }
    public long Anchor { get; init; }
    public long LastKill { get; init; }
    public int Left { get; init; } = -1;
    public int Total { get; init; }
    public bool Lost { get; init; }
    public long LostAt { get; init; }
    public (int Count, long Last, int Lost, long LostAt) Tries { get; init; }
    public Mark[] Marks { get; init; } = [];
}
internal sealed record IslandSlot(string Kind, string Name, int Icon, string Time);
// Fill is 0 to 1; Kills is -1 where nothing is counted; Step is the place in a chain: done, current, next.
internal sealed record IslandLine(string Key, string Name, int Icon, bool Ce, string Trigger, int Kills, string KillsTip, string State, string Text,
    bool Spawned, string Age, float Fill, uint Color, string Step, bool First, bool Last)
{
    // Its trigger mob can be marked on the map.
    public bool HasMob { get; init; }
}
internal sealed record IslandGroup(int Number, IslandLine[] Lines);
internal sealed record Exploration(int Island, int Auto, int Manual, int[] Islands, string Place, IslandSlot[] Weather, IslandGroup[] Groups,
    string Hint, int Clients, bool CanShare);

// The box in the map's corner, as on the overlay: what triggers this S, how far it is, who did it.
// Tone: muted, text, good, amber, red, orange. Colors are 0xRRGGBB.
internal sealed record HudLine(string Text, string Tone);
internal sealed record HudBar(string Name, uint Color, int? Count, int Goal, string Note = "", bool Dot = false);
internal sealed record HudPart(string Name, uint Color, int Count);
internal sealed record HudPerson(string Name, string Server, int Count, int Short, HudPart[] Parts, string Ago);
internal sealed record HudTrigger(string Name, string Server, string Time);
internal sealed record HudTotal(string Label, int All, HudPart[] Parts);
internal sealed record Hud(string Kind, string Tab, int Line, HudLine[] Head, HudBar[] Bars, HudLine[] Tail)
{
    public bool HasPeople { get; init; }
    public string Mine { get; init; } = "";
    public string From { get; init; } = "";
    public bool Reset { get; init; }
    public HudTrigger[] Triggers { get; init; } = [];
    public HudPerson[] People { get; init; } = [];
    public HudTotal[] Totals { get; init; } = [];
    public string Empty { get; init; } = "";
    public string Copy { get; init; } = "";
}
// World coordinates (yalms).
internal sealed record Area(float X, float Y, float Radius, uint Color, string Title);
internal sealed record Reporting(bool Allowed, bool Attempts, bool PrivacyChosen, bool Mine, string[] Working, string Failures);
internal sealed record ScoutExtras(string[] Workers, Area[] Areas, (float X, float Y)[] Visited, Reporting? Reporting,
    int Queue, string QueueText, string Fates)
{
    public static readonly ScoutExtras None = new([], [], [], null, -1, "", "");
    // The island event whose trigger mob the player picked: Areas are that mob's.
    public string Picked { get; init; } = "";
    public string PickedName { get; init; } = "";
    public string PickedMob { get; init; } = "";
    public uint PickedColor { get; init; }
}
internal sealed record ReceiveOptions(bool Enabled, bool Catalog, bool Overlay, bool Local, bool Zone,
    string Scope, int[] Servers, HashSet<string> Selected);
internal sealed record Snapshot(int Visit, uint Territory, long At, string World, string Map, string Status,
    Board? Board, long Fetched, Exploration? Exploration, string Error, string Note, bool Busy, string Account,
    ReceiveOptions Options, Entry[] Live, Entry[] History, int Minutes, Hud? Hud, ScoutExtras Extras)
{
    // Text for the clipboard: each new number is one event.
    public (int Id, string Text) Share { get; init; }
    public int WorldId { get; init; }
    public Entry? Notice { get; init; }
    // Points of the maps looked at so far, without any live state.
    public IReadOnlyDictionary<uint, Marker[]> Zones { get; init; } = new Dictionary<uint, Marker[]>();
}
internal sealed record TreeItem(string Name, string[] Keys, TreeItem[] Children);
internal sealed record Category(string Name, TreeItem[] Nodes);
internal sealed record Server(int Id, string Name, int Dc);
internal sealed record Menu(Category[] Groups, Server[] Servers);
