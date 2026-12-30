using System.Numerics;

namespace SilverDasher;

internal readonly record struct Box(Vector2 Min, Vector2 Max)
{
    public Vector2 Size => Max - Min;
    public Vector2 Center => (Min + Max) * .5f;
    public bool Valid => Size.X is > 8 and < 65536 && Size.Y is > 8 and < 65536;
    public bool Contains(Vector2 p) => p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y;
    public bool Overlaps(Box other) => Min.X < other.Max.X && Min.Y < other.Max.Y && Max.X > other.Min.X && Max.Y > other.Min.Y;
}

internal readonly record struct MapProjection(Box Texture, Box View, short SizeFactor)
{
    public bool Valid => Texture.Valid && View.Valid && SizeFactor > 0 && Texture.Overlaps(View) &&
        Math.Abs(Texture.Size.X - Texture.Size.Y) <= Math.Max(3, Texture.Size.X * .02f);

    // A selected, non-current zone can still show its own static points.
    // During map switches the client can briefly clear one or both IDs.
    public static uint Displayed(uint current, uint nativeTerritory, uint selected, uint currentId, uint selectedId)
    {
        if (current == 0) return 0;
        if (selected != 0 && selected != current)
            return selectedId != 0 && selectedId != currentId ? selected : 0;
        if (nativeTerritory != 0 && nativeTerritory != current) return 0;
        if (currentId != 0 && selectedId != 0 && currentId != selectedId) return 0;
        return selected == current || (currentId != 0 && currentId == selectedId) ? current : 0;
    }

    // AreaMap has a 2048-unit square texture. Prefer the native transformed
    // image. Some map modes replace the base image with a masked layer.
    public static MapProjection Resolve(Box view, Box image, short factor, float pixelsPerUnit,
        Vector2 offset, Vector2? playerPin, Vector2 playerFromCenter, out string source)
    {
        var native = new MapProjection(image, view, factor);
        var radius = pixelsPerUnit * 1024;
        var anchor = playerPin is { } pin && view.Contains(pin - new Vector2(16)) &&
            view.Contains(pin + new Vector2(16)) && float.IsFinite(playerFromCenter.LengthSquared());
        if (native.Valid && (!anchor || Vector2.Distance(
                image.Center + playerFromCenter * (image.Size.X / 2048), playerPin.GetValueOrDefault()) <= 10))
        {
            source = "底图";
            return native;
        }
        if (radius is > 8 and < 32768)
        {
            source = anchor ? "角色锚点" : "地图视口";
            var center = anchor ? playerPin.GetValueOrDefault() - playerFromCenter * pixelsPerUnit :
                view.Center + offset * pixelsPerUnit;
            var result = new MapProjection(new(center - new Vector2(radius), center + new Vector2(radius)), view, factor);
            if (result.Valid) return result;
        }
        source = native.Valid ? "底图" : "等待地图布局";
        return native;
    }

    public bool TryProject(float x, float y, out Vector2 point)
    {
        // The website already converted territory offsets into display units.
        var uv = (new Vector2(x, y) - Vector2.One) * (SizeFactor / 4100f);
        point = Texture.Min + uv * Texture.Size;
        return Valid && Texture.Contains(point) && View.Contains(point);
    }
}
