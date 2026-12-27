using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;

namespace ReplayLab;

// Offline contract check. No installed OBS instance or desktop capture is used.
internal static class ObsTests {
    public static async Task Run(Session session) {
        var b=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory});
        b.Logging.ClearProviders();
        b.WebHost.UseKestrelCore().ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
        await using var app=b.Build();
        int starts=0,stops=0;
        bool recording=false;
        bool wrong=false;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct=timeout.Token;
        app.UseWebSockets();
        app.Run(async ctx=>{
            if(!ctx.WebSockets.IsWebSocketRequest){ctx.Response.StatusCode=400;return;}
            using var ws=await ctx.WebSockets.AcceptWebSocketAsync();
            Task Send(object pkt)=>ws.SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(pkt)),
                WebSocketMessageType.Text,true,ct);
            await Send(new{op=0,d=new{rpcVersion=1,obsWebSocketVersion="5.0.0"}});
            var buf=new byte[8192];
            try {
                while(ws.State==WebSocketState.Open) {
                    var read=await ws.ReceiveAsync(new ArraySegment<byte>(buf),ct);
                    if(read.MessageType!=WebSocketMessageType.Text)return;
                    using var doc=JsonDocument.Parse(buf.AsMemory(0,read.Count));
                    var msg=doc.RootElement;
                    if(msg.GetProperty("op").GetInt32()==1){await Send(new{op=2,d=new{negotiatedRpcVersion=1}});continue;}
                    var d=msg.GetProperty("d");
                    var request=d.GetProperty("requestType").GetString();
                    var id=d.GetProperty("requestId").GetString();
                    object data=new{};
                    switch(request) {
                        case "GetRecordStatus":data=new{outputActive=recording};break;
                        case "GetCurrentProgramScene":data=new{currentProgramSceneName="Hogwarts Legacy Replay"};break;
                        case "GetSceneItemList":data=new{sceneItems=new[]{new{sceneItemEnabled=true,sourceName="Replay Window"}}};break;
                        case "GetInputSettings":
                            data=new{inputKind="window_capture",inputSettings=new{window=wrong?
                                "Other:App:Other.exe":"Hogwarts Legacy:WindowsForms:Hogwarts Legacy.exe"}};break;
                        case "StartRecord":recording=true;starts++;break;
                        case "StopRecord":recording=false;stops++;data=new{outputPath="fixture.mkv"};break;
                        default:throw new InvalidDataException(request);
                    }
                    await Send(new{op=7,d=new{requestType=request,requestId=id,requestStatus=new{result=true,code=100},responseData=data}});
                }
            }catch(WebSocketException){}
        });
        await app.StartAsync(ct);
        var options=new Options { AuthorizedTesting=true,RecordObs=true,ObsPort=new Uri(app.Urls.Single()).Port };
        async Task Exercise() {
            await using var recorder=new ObsSession(options,session);
            recorder.Start();
            await recorder.WaitForSetup().WaitAsync(ct);
        }
        await Exercise();
        if(starts!=1 || stops!=1 || recording)throw new Exception("OBS start and stop");
        recording=true;
        await Exercise();
        if(starts!=1 || stops!=1 || !recording)throw new Exception("OBS active recording");
        recording=false;wrong=true;
        await Exercise();
        if(starts!=1 || stops!=1 || recording)throw new Exception("OBS mismatched capture");
        session.Log("obs_contract_passed", new { simulated=true,starts,stops });
        await app.StopAsync(ct);
    }
}
