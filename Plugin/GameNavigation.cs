using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace SilverDasher;

internal static class GameNavigation
{
    private const byte Teleport = 3;

    public static ((int, float, float, string)[] Crystals, Dictionary<int, (float, float, float)> Maps) Read(ExcelModule game)
    {
        var maps = new Dictionary<int, (float, float, float)>();
        foreach (var place in game.GetSheet<TerritoryType>())
            if (place.Map.ValueNullable is { RowId: > 0, SizeFactor: > 0 } map) maps[(int)place.RowId] = (map.SizeFactor, map.OffsetX, map.OffsetY);
        var markers = game.GetSubrowSheet<MapMarker>();
        var crystals = new List<(int, float, float, string)>();
        foreach (var stone in game.GetSheet<Aetheryte>())
        {
            if (!stone.IsAetheryte || stone.Territory.ValueNullable is not { RowId: > 0 } place || place.Map.ValueNullable is not { SizeFactor: > 0 } map ||
                !markers.HasRow(map.MapMarkerRange)) continue;
            var name = stone.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
            foreach (var mark in markers.GetRow(map.MapMarkerRange))
                if (mark.DataType == Teleport && mark.DataKey.RowId == stone.RowId && name.Length > 0)
                {
                    float Shown(int at) => MathF.Round(41f / (map.SizeFactor / 100f) * at / 2048 + 1, 2);
                    crystals.Add(((int)place.RowId, Shown(mark.X), Shown(mark.Y), name));
                    break;
                }
        }
        return ([.. crystals], maps);
    }
}
