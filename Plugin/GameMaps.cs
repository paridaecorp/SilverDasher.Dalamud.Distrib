using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using Lumina.Data.Files;
using Lumina.Excel.Sheets;

namespace SilverDasher;

// The game's own map pictures. Older maps come as a picture and a parchment that are multiplied.
internal sealed class GameMaps(IDataManager data, ITextureProvider textures) : IMapArt
{
    private readonly Dictionary<int, Task<IDalamudTextureWrap?>> maps = [];
    private readonly Queue<int> order = [];
    public IDalamudTextureWrap? Get(int territory)
    {
        if (!maps.TryGetValue(territory, out var load))
        {
            maps[territory] = load = Task.Run(() => Load(territory));
            order.Enqueue(territory);
            if (order.Count > 4 && maps.Remove(order.Dequeue(), out var old)) Drop(old);
        }
        return load.IsCompletedSuccessfully ? load.Result : null;
    }
    private static void Drop(Task<IDalamudTextureWrap?> load) => load.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result?.Dispose(); });
    private IDalamudTextureWrap? Load(int territory)
    {
        var id = data.GetExcelSheet<TerritoryType>().GetRowOrDefault((uint)territory)?.Map.ValueNullable?.Id.ExtractText() ?? "";
        if (!id.Contains('/')) return null;
        var name = $"ui/map/{id}/{id.Replace("/", "")}";
        if (data.GetFile<TexFile>(name + "_m.tex") is not { } picture) return null;
        var pixels = picture.ImageData;
        int width = picture.Header.Width, height = picture.Header.Height;
        if (data.FileExists(name + "m_m.tex") && data.GetFile<TexFile>(name + "m_m.tex")?.ImageData is { } paper && paper.Length == pixels.Length)
            for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i % 4 == 3 ? 255 : pixels[i] * paper[i] / 255);
        return textures.CreateFromRaw(RawImageSpecification.Bgra32(width, height), pixels, "SilverDasher map " + territory);
    }
    public void Dispose()
    {
        foreach (var load in maps.Values) Drop(load);
        maps.Clear();
    }
}
