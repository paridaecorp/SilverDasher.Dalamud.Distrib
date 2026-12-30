namespace SilverDasher;

internal static class SpawnAtlas
{
    // Only the current visit can contribute live state. Never carry a line's
    // exclusions to a different map, an unresolved line or an offline view.
    public static Board? Online(uint displayed, uint current, Snapshot? state, long now)
    {
        if (displayed == 0 || displayed != current || state == null || state.Territory != displayed ||
            state.Error.Length != 0 || state.Fetched <= 0 || now - state.Fetched is < 0 or > 120000 ||
            state.Board is not { Instance: >= 0, Mob: > 0, KnownCycle: true, Points.Length: > 0 } board ||
            !board.Lines.Contains(board.Instance)) return null;
        return board;
    }
}
