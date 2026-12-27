using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ReplayLab;

// Optional loopback obs-websocket v5 adapter. Never reconfigures a user's scene or inputs.
internal sealed class ObsSession(Options o, Session session) : IAsyncDisposable {
    readonly ClientWebSocket socket = new();
    readonly string? password=o.AuthorizedTesting && o.RecordObs ? Environment.GetEnvironmentVariable("REPLAY_OBS_PASSWORD") : null;
    bool owns;
    bool stopped;
    Task? setup;
    readonly CancellationTokenSource life = new();

    bool ending;
    internal Task WaitForSetup()=>setup??Task.CompletedTask;
    public void Start() {
        if (!o.AuthorizedTesting || !o.RecordObs || setup!=null) return;
        setup=StartAsync();
    }
    static string Digest(string value) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    static string Required(JsonElement el, string key) => el.GetProperty(key).GetString() ?? throw new InvalidDataException(key);

    async Task<JsonElement> Receive(CancellationToken ct) {
        using var buffer=new MemoryStream();
        var chunk=new byte[8192];
        WebSocketReceiveResult part;
        do {
            part=await socket.ReceiveAsync(new ArraySegment<byte>(chunk),ct);
            if(part.MessageType!=WebSocketMessageType.Text || buffer.Length+part.Count>1024*1024)
                throw new InvalidDataException("Unexpected OBS message");
            buffer.Write(chunk,0,part.Count);
        } while(!part.EndOfMessage);
        using var doc=JsonDocument.Parse(buffer.ToArray());
        return doc.RootElement.Clone();
    }
    Task Send(object data, CancellationToken ct) => socket.SendAsync(
        new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(data)),WebSocketMessageType.Text,true,ct);
    async Task<JsonElement> Call(string name, CancellationToken ct, object? fields=null) {
        var id=Guid.NewGuid().ToString("N");
        await Send(new { op=6, d=new {requestType=name, requestId=id, requestData=fields??new {}} },ct);
        while(true) {
            var reply=await Receive(ct);
            var packet=reply.GetProperty("d");
            var op=reply.GetProperty("op").GetInt32();
            if(op==5) {
                if(Required(packet,"eventType")=="RecordStateChanged" &&
                   Required(packet.GetProperty("eventData"),"outputState")=="OBS_WEBSOCKET_OUTPUT_STOPPED")
                    stopped=true;
                continue;
            }
            if(op!=7 || Required(packet,"requestId")!=id) continue;
            if(!packet.GetProperty("requestStatus").GetProperty("result").GetBoolean())
                throw new InvalidOperationException(name+" failed");
            return packet.TryGetProperty("responseData",out var data)? data:default;
        }
    }
    internal static bool MatchesWindow(string locator) {
        string[] parts=locator.Split(':');
        return parts.Length==3 && parts[0]==Session.Title &&
            parts[2].Equals("Hogwarts Legacy.exe",StringComparison.OrdinalIgnoreCase);
    }
    async Task StartAsync() {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var ct=timeout.Token;
        try {
            socket.Options.Proxy=null;
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{o.ObsPort}/"),ct);
            var hello=await Receive(ct);
            if(hello.GetProperty("op").GetInt32()!=0) throw new InvalidDataException();
            var request=new Dictionary<string,object>{{"rpcVersion",1},{"eventSubscriptions",64}};
            if(hello.GetProperty("d").TryGetProperty("authentication",out var auth)) {
                if(string.IsNullOrEmpty(password)) {session.Log("obs_password_missing");return;}
                request.Add("authentication",Digest(Digest(password+Required(auth,"salt"))+Required(auth,"challenge")));
            }
            await Send(new {op=1,d=request},ct);
            if((await Receive(ct)).GetProperty("op").GetInt32()!=2) throw new InvalidDataException();
            if((await Call("GetRecordStatus",ct)).GetProperty("outputActive").GetBoolean()) {
                session.Log("obs_already_recording");return;
            }
            var scene=await Call("GetCurrentProgramScene",ct);
            if(Required(scene,"currentProgramSceneName")!=o.ObsScene){session.Log("obs_wrong_scene");return;}
            var list=await Call("GetSceneItemList",ct,new {sceneName=o.ObsScene});
            var items=list.GetProperty("sceneItems").EnumerateArray()
                .Where(x=>x.GetProperty("sceneItemEnabled").GetBoolean()).ToList();
            if(items.Count!=1 || Required(items[0],"sourceName")!=o.ObsSource) {
                session.Log("obs_verify_scene_sources");return;
            }
            var settings=await Call("GetInputSettings",ct,new {inputName=o.ObsSource});
            if(Required(settings,"inputKind")!="window_capture" ||
                !MatchesWindow(Required(settings.GetProperty("inputSettings"),"window"))) {
                session.Log("obs_wrong_target");return;
            }
            if(ending||life.IsCancellationRequested)return;
            stopped=false;
            await Call("StartRecord",ct);
            owns=true;
            session.Log("obs_started",new { replay=true, category=Session.Title });
        } catch(Exception e) {session.Log("obs_unavailable",e.GetType().Name);}
    }
    public async ValueTask DisposeAsync() {
        ending=true;
        if(setup!=null) {
            // Allow an in-flight start to be acknowledged so it can be paired with a stop.
            await setup;
            if(owns) {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try {
                    var status=await Call("GetRecordStatus",timeout.Token);
                    if(!stopped && status.GetProperty("outputActive").GetBoolean()) {
                        var result=await Call("StopRecord",timeout.Token);
                        session.Log("obs_finalized",new { file=Required(result,"outputPath") });
                    } else session.Log("obs_ended_externally");
                } catch(Exception e) {session.Log("obs_check_finalization",e.GetType().Name);}
            }
        }
        life.Cancel(); socket.Dispose();life.Dispose();
    }
}
