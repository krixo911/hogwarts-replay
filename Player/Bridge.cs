using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace ReplayLab;

internal sealed record Heartbeat(string Status, double Position, string? Quality, bool Audio,
    int Code, bool Full, int Width, int Height, bool Visible, double Scale);
internal sealed record Reading(Heartbeat Pulse, long Timestamp);
internal sealed class Channel(string page, string address, bool brave) {
    public readonly bool Brave = brave;
    public readonly string Path = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) + "/";
    public string Url => address + Path;
    public string Page => page.Replace("__BRAVE_TITLE__",Marker);
    public volatile Reading? Latest;
    public volatile bool Closed, Bound, Direct;
    public readonly string Marker="Replay-"+Guid.NewGuid().ToString("N");
}

internal sealed class Bridge : IAsyncDisposable {
    readonly WebApplication app;
    readonly string template;
    string origin = "";
    volatile Channel? current;

    public Bridge() {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("ReplayLab.player.html")!;
        using var reader = new StreamReader(resource);
        template = reader.ReadToEnd();
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions {
            Args = [], ApplicationName = Assembly.GetExecutingAssembly().GetName().Name,
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore().ConfigureKestrel(k => {
            k.AddServerHeader=false;
            k.Limits.MaxRequestBodySize=2048;
            k.Limits.MaxConcurrentConnections=24;
            k.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(5);
            k.Limits.KeepAliveTimeout=TimeSpan.FromSeconds(12);
            k.Listen(IPAddress.Loopback, 0);
        });
        app=builder.Build();
        app.Run(Serve);
    }

    public async Task Start() {
        await app.StartAsync();
        origin=app.Urls.Single().TrimEnd('/');
    }
    public Channel Open(double seconds,bool brave,bool fixture,bool hold,Rectangle bounds) {
        var cfg=JsonSerializer.Serialize(new { video=Session.Video, at=seconds, brave, fixture, hold, pixelWidth=bounds.Width, pixelHeight=bounds.Height });
        var ch=new Channel(template.Replace("__REPLAY_CONFIG__",cfg),origin,brave);
        current=ch; return ch;
    }
    public void Retire(){current=null;}
    private static readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web);
    async Task Serve(HttpContext ctx) {
        var req=ctx.Request; var res=ctx.Response;
        var ch=current;
        res.Headers["Cache-Control"]="no-store";
        res.Headers["X-Content-Type-Options"]="nosniff";
        res.Headers["X-Frame-Options"]="DENY";
        res.Headers["Referrer-Policy"]="strict-origin-when-cross-origin";
        if (ch==null || "http://"+req.Host.Value!=origin) { res.StatusCode=410; return; }
        if (req.Path.Value==ch.Path && HttpMethods.IsGet(req.Method)) {
            res.ContentType="text/html; charset=utf-8";
            res.Headers["Permissions-Policy"]="autoplay=(self \"https://www.youtube.com\")";
            await res.WriteAsync(ch.Page); return;
        }
        if (!HttpMethods.IsPost(req.Method) || req.Headers.Origin.ToString()!=origin) {
            res.StatusCode=404;return;
        }
        if (req.Path.Value==ch.Path+"close") {ch.Closed=true;res.StatusCode=204;return;}
        if (req.Path.Value!=ch.Path+"pulse" || !req.HasJsonContentType()) {res.StatusCode=410;return;}
        try {
            var h=await JsonSerializer.DeserializeAsync<Heartbeat>(req.Body,json,ctx.RequestAborted);
            if(h==null || string.IsNullOrEmpty(h.Status) || h.Status.Length>24 || h.Quality?.Length>32
                || h.Position is <0 or >864000 || !double.IsFinite(h.Position)) {
                res.StatusCode=400;return;
            }
            ch.Latest=new(h,Environment.TickCount64);
            await res.WriteAsync(current!=ch?"stop":ch.Direct?"watch":ch.Bound?"bound":"ok");
        } catch(JsonException){res.StatusCode=400;}
    }

    public async ValueTask DisposeAsync() {
        Retire();
        using var stop=new CancellationTokenSource(2500);
        try { await app.StopAsync(stop.Token); } catch(OperationCanceledException) {}
        await app.DisposeAsync();
    }
}
