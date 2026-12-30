namespace SilverDasher;

// Teleport points and map scales, from the player's own game (GameNavigation).
internal static class Navigation
{
    private static (int Map, float X, float Y, string Name)[] Crystals = [];
    private static Dictionary<int, (float Scale, float X, float Y)> Maps = [];
    // Once, before the first session starts.
    internal static void Use((int Map, float X, float Y, string Name)[] crystals, Dictionary<int, (float Scale, float X, float Y)> maps) => (Crystals, Maps) = (crystals, maps);
    public static (float X, float Y, string Name)[] On(int map) => Crystals.Where(c => c.Map == map).Select(c => (c.X, c.Y, c.Name)).ToArray();
    public static string Nearest(int map, float x, float y) => Crystals.Where(c => c.Map == map)
        .OrderBy(c => (c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y)).Select(c => c.Name).FirstOrDefault() ?? "";
    public static float Scale(int map) => Maps.TryGetValue(map, out var m) && m.Scale > 0 ? m.Scale / 100 : 1;

    // The game's own number, 100 = whole map; 0 = unknown map.
    public static float Factor(int map) => Maps.TryGetValue(map, out var m) ? m.Scale : 0;

    // Where the player stands, in the coordinates the game shows.
    public static (float X, float Y)? Position(int map, float worldX, float worldY)
    {
        if (!Maps.TryGetValue(map, out var m)) return null;
        var c = m.Scale > 0 ? m.Scale / 100 : 1;
        float Shown(float value, float offset) => 41 / c * (((value + offset) * c + 1024) / 2048) + 1;
        return (Shown(worldX, m.X), Shown(worldY, m.Y));
    }
    // Radians clockwise for an arrow that points up: up means straight ahead of the player.
    // The game's heading: 0 is south, growing counterclockwise.
    public static float Arrow(float x, float y, float toX, float toY, float heading) => MathF.Atan2(toY - y, toX - x) - (MathF.PI / 2 - heading);
}
