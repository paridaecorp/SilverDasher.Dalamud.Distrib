using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace SilverDasher;

internal sealed class Preferences(string folder)
{
    private string FilePath => Path.Combine(folder, "receive.json");
    internal string Name = "";
    internal string Token = "";
    internal string Guest = Guid.NewGuid().ToString("N");
    // 清零: since when the player counts kills, by world, map and line.
    internal Dictionary<string, long> Resets = [];
    internal int Minutes;
    private record Saved(ReceiveOptions Options, string Name, string ProtectedToken, string Guest, Dictionary<string, long>? Resets = null, int Minutes = 0);
    internal ReceiveOptions Read(Catalog catalog)
    {
        if (!File.Exists(FilePath)) return catalog.Default;
        try
        {
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath))!;
            if (saved.Guest?.Length == 32) Guest = saved.Guest;
            if (saved.Minutes is 60 or 90) Minutes = saved.Minutes;
            foreach (var (key, at) in saved.Resets ?? []) if (Json.Now - at < 6 * 3600_000) Resets[key] = at;
            if (saved.ProtectedToken.Length > 0)
            {
                Token = Encoding.UTF8.GetString(Protect(Convert.FromBase64String(saved.ProtectedToken), false));
                Name = saved.Name;
            }
            if (saved.Options is { Selected: not null, Servers: not null, Scope: "all" or "dc" or "here" or "custom" })
                return saved.Options;
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidDataException or FormatException or NullReferenceException) { }
        return catalog.Default;
    }
    internal void Save(ReceiveOptions options)
    {
        Directory.CreateDirectory(folder);
        var blob = Token == "" ? "" : Convert.ToBase64String(Protect(Encoding.UTF8.GetBytes(Token), true));
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(new Saved(options, Name, blob, Guest, Resets, Minutes)));
        File.Move(FilePath + ".tmp", FilePath, true);
    }
    // The site binding is independent of /wake. Only the former is persisted, under the current user.
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public nint Data; }
    [DllImport("crypt32.dll")] private static extern bool CryptProtectData(ref Blob input, nint desc, nint entropy, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("crypt32.dll")] private static extern bool CryptUnprotectData(ref Blob input, nint desc, nint entropy, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint p);
    private static unsafe byte[] Protect(byte[] value, bool save)
    {
        fixed (byte* ptr = value)
        {
            var input = new Blob { Size = value.Length, Data = (nint)ptr };
            Blob output;
            if (!(save ? CryptProtectData(ref input, 0, 0, 0, 0, 1, out output) : CryptUnprotectData(ref input, 0, 0, 0, 0, 1, out output)))
                throw new InvalidDataException("无法读取或保存网站绑定");
            try { return new ReadOnlySpan<byte>((void*)output.Data, output.Size).ToArray(); }
            finally { LocalFree(output.Data); }
        }
    }
}
