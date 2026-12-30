using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Packets;

namespace SilverDasher;

internal sealed class Relay(Action<Update> notify, SiteClient api, string libraryDirectory) : IDisposable
{
    internal static MqttClientOptionsBuilder Connection() => new MqttClientOptionsBuilder()
        .WithWebSocketServer("wss://tree.garlandtools.cn:8084/mqtt", new MqttClientOptionsBuilderWebSocketParameters
        {
            RequestHeaders = new Dictionary<string, string> { ["User-Agent"] = SiteClient.UserAgent }
        })
        .WithTls(o => o.SslProtocol = SslProtocols.Tls12);

    private sealed record Identity(uint Home, string Server, string Player);
    private sealed record Report(int Visit, long At, string Path, string Body);
    private readonly Channel<Report> pending = Channel.CreateBounded<Report>(
        new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly object gate = new();
    private static readonly Version Version = typeof(Relay).Assembly.GetName().Version!;
    internal static readonly int WireVersion = Version.Major << 24 | Version.Minor << 16 | Version.Build << 8 | Version.Revision;
    private volatile string[] topics = [];
    private volatile int visit;
    private Identity? identity;
    private volatile bool catalog;
    private CancellationTokenSource? run;

    internal static bool ValidTopic(string topic) =>
        Regex.IsMatch(topic, @"\A(?:[hf]/(?:\+|10[1-4])/(?:\+|\d{1,5})/\d{1,6}|ce/(?:\+|\d{1,5})/\+/(?:\+|\d{1,5}))\z");

    internal void Configure(string[] desired, bool share)
    {
        topics = desired.Where(ValidTopic).Distinct().Take(60000).ToArray();
        catalog = share;
    }
    // Nothing is reported between two maps; the connection only ends when that takes too long.
    internal void Away(bool over)
    {
        visit = 0;
        if (over) Stop();
    }
    internal void Observe(Frame frame)
    {
        var id = new Identity(frame.Home, frame.Server, frame.Name);
        if (identity != id) Stop();
        visit = frame.Visit;
        if (id.Home == 0 || id.Player.Length == 0 || id.Server.Length == 0 || identity != null) return;
        identity = id;
        run = new();
        var token = run.Token;
        _ = Task.Run(() => Run(id, token), token);
    }
    internal void Enqueue(object data)
    {
        if (visit == 0) return;
        var record = JsonSerializer.SerializeToNode(data)!.AsObject();
        var type = record["t"]?.GetValue<string>();
        if (type == "catalog" && !catalog) return;
        if (type is not ("hunt" or "fate" or "fend" or "ce" or "fp" or "die" or "queue" or "catalog")) return;
        record["v"] = WireVersion;
        if (type == "catalog") record.Remove("t");
        pending.Writer.TryWrite(new(visit, Environment.TickCount64, type == "catalog" ? "catalog" : "upload", record.ToJsonString()));
    }

    private async Task<string> Login(Identity id, Weaver weaver, CancellationToken token)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["i"] = weaver.Device(),
            ["n"] = id.Player,
            ["s"] = id.Home.ToString(),
            ["v"] = weaver.Sign(id.Server, id.Player),
            ["ve"] = WireVersion.ToString()
        });
        using var response = await api.Wake(content, token);
        var session = (await response.Content.ReadAsStringAsync(token)).Trim();
        if (session.StartsWith("Blocked", StringComparison.Ordinal)) throw new UnauthorizedAccessException("Blocked");
        if (session is "Banned" or "Left" or "Expired") throw new UnauthorizedAccessException(session);
        response.EnsureSuccessStatusCode();
        if (session.Length != 16 || !session.All(char.IsAsciiLetterOrDigit)) throw new InvalidDataException();
        return session;
    }

    private async Task Run(Identity id, CancellationToken token)
    {
        using var weaver = new Weaver(libraryDirectory);
        void Status(string status) { if (!token.IsCancellationRequested) notify(new(status)); }
        var delay = 30;
        string? session = null;
        var expires = 0L;
        var sent = new Queue<long>();
        while (!token.IsCancellationRequested)
        {
            try
            {
                Status("连接中");
                if (session == null || Environment.TickCount64 >= expires || !api.Ready)
                {
                    session = await Login(id, weaver, token);
                    expires = Environment.TickCount64 + 7 * 3600000;
                    lock (gate)
                    {
                        if (token.IsCancellationRequested) return;
                        api.Authorize(session);
                    }
                }
                var key = session;
                using var mqtt = new MqttFactory().CreateMqttClient();
                using var connection = CancellationTokenSource.CreateLinkedTokenSource(token);
                var active = connection.Token;
                mqtt.ApplicationMessageReceivedAsync += e =>
                {
                    var message = e.ApplicationMessage;
                    var topic = message.Topic;
                    if (topic == "isl/" + key) topic = "isl";
                    else if (!Regex.IsMatch(topic, @"\A(h|f|ce)/\d{1,5}/\d{1,10}/\d{1,6}\z")) return Task.CompletedTask;
                    var bytes = message.PayloadSegment;
                    if (bytes.Count is > 0 and < 4096 && !active.IsCancellationRequested)
                        notify(new("", topic, Encoding.UTF8.GetString(bytes.AsSpan())));
                    return Task.CompletedTask;
                };
                try
                {
                    var options = Connection().WithCredentials(key, weaver.Sign(key, id.Player + id.Server)).Build();
                    var result = await mqtt.ConnectAsync(options, token);
                    if (result.ResultCode != MqttClientConnectResultCode.Success) throw new UnauthorizedAccessException();
                    string[]? current = null;
                    while (!token.IsCancellationRequested && mqtt.IsConnected && api.Ready && Environment.TickCount64 < expires)
                    {
                        var wanted = topics;
                        if (!ReferenceEquals(current, wanted))
                        {
                            await Subscribe(mqtt, current, wanted, key, token);
                            if (current == null) Status("已连接");
                            current = wanted;
                        }
                        var now = Environment.TickCount64;
                        while (sent.TryPeek(out var at) && now - at >= 60000) sent.Dequeue();
                        for (int i = 0; i < 2 && sent.Count < 580 && pending.Reader.TryRead(out var report); i++)
                        {
                            if ((!catalog && report.Path == "catalog") ||
                                report.Visit != visit || now - report.At > 12000) continue;
                            var message = new MqttApplicationMessageBuilder().WithTopic(report.Path + "/u/" + key)
                                .WithPayload(weaver.Encode(report.Body, key)).Build();
                            sent.Enqueue(now);
                            await mqtt.PublishAsync(message, token);
                        }
                        await Task.Delay(200, token);
                        delay = 30;
                    }
                    if (!api.Ready || Environment.TickCount64 >= expires) continue;
                }
                finally { connection.Cancel(); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                Status("缺少 x64 组件"); return;
            }
            catch (UnauthorizedAccessException e) when (e.Message is "Blocked" or "Banned" or "Left" or "Expired")
            {
                Status("登录被拒绝 · " + e.Message); return;
            }
            catch (Exception) when (!token.IsCancellationRequested) { session = null; }
            Status($"连接中断 · {delay} 秒后重试");
            await Task.Delay(TimeSpan.FromSeconds(delay), token);
            delay = Math.Min(delay * 2, 300);
        }
    }

    private static async Task Subscribe(IMqttClient mqtt, string[]? current, string[] desired, string key, CancellationToken token)
    {
        foreach (var batch in (current ?? []).Except(desired).Chunk(40))
        {
            var remove = new MqttClientUnsubscribeOptions();
            remove.TopicFilters.AddRange(batch);
            await mqtt.UnsubscribeAsync(remove, token);
        }
        var additional = desired.Except(current ?? []);
        if (current == null) additional = additional.Prepend("isl/" + key);
        foreach (var batch in additional.Chunk(40))
        {
            var add = new MqttClientSubscribeOptions();
            foreach (var topic in batch) add.TopicFilters.Add(new MqttTopicFilter { Topic = topic });
            var result = await mqtt.SubscribeAsync(add, token);
            if (result.Items.Any(item => (int)item.ResultCode >= 128)) throw new InvalidOperationException();
        }
    }

    private void Stop()
    {
        lock (gate) { run?.Cancel(); api.Clear(); }
        run?.Dispose();
        run = null;
        identity = null;
        visit = 0;
        while (pending.Reader.TryRead(out _)) { }
    }
    public void Dispose() => Stop();
}

// A single connection worker owns all native calls and releases the module when it exits.
internal sealed class Weaver(string directory) : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint DeviceCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint Transform([MarshalAs(UnmanagedType.LPUTF8Str)] string a,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Release(nint value);
    private nint handle;
    private DeviceCall judge = null!;
    private Transform seal = null!, weave = null!;
    private Release release = null!;
    private T Export<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(handle, name));

    public string Device()
    {
        if (handle == 0)
        {
            handle = NativeLibrary.Load(Path.Combine(directory, "SilverDasher.Weaver.dll"));
            release = Export<Release>("ReleaseResult");
            judge = Export<DeviceCall>("Judge");
            seal = Export<Transform>("Seal");
            weave = Export<Transform>("Weave");
        }
        return Read(judge());
    }
    private string Read(nint ptr)
    {
        try { return Marshal.PtrToStringAnsi(ptr)?.Trim() ?? throw new InvalidDataException(); }
        finally { if (ptr != 0) release(ptr); }
    }
    public string Sign(string a, string b) => Read(seal(a, b));
    public string Encode(string a, string b) => Read(weave(a, b));
    public void Dispose() { if (handle != 0) NativeLibrary.Free(handle); }
}
