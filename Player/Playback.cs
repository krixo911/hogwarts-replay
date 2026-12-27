using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Diagnostics;

namespace ReplayLab;

internal sealed class Playback : Form {
    readonly Session log;
    readonly string mode;
    readonly Options options;
    readonly bool qa;
    readonly bool fixture;
    readonly SleepGuard power=new();
    readonly Recovery recovery=new();
    readonly CancellationTokenSource stop=new();
    readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    readonly Bridge bridge=new();
    readonly ObsSession recorder;
    readonly long launch=Environment.TickCount64;
    readonly Rectangle area;
    Channel? channel;
    WatchWindow? watch;
    bool direct,observing,watchDoc;
    long watchNext,watchSince;
    long fitAt; int fitCount;
    bool diagnosed;
    double? watchFirst;
    static string OfficialUrl(double at) => "https://www.youtube.com/watch?v="+Session.Video+"&t="+(int)at+"s&autoplay=1";
    WebView2? view;
    string? brave;
    Task? synthetic;
    bool closing,readyToClose,starting,played,simulationStarted;
    bool retryTest, retrySucceeded, fullObserved;
    int retryCount;
    long opened,progress,checkAt,lastPacket,firstPlayed,stamp;
    double position=Session.Start,checkpoint=Session.Start;
    string status="",reason="exit";
    public int Result {get;private set;}

    public Playback(Session session, Options settings, string command) {
        log=session;options=settings;mode=command;
        qa=command.StartsWith("--qa-",StringComparison.Ordinal);
        fixture=command is "--qa-video" or "--qa-stop" or "--qa-recover" or "--qa-brave" or "--qa-relaunch";
        recorder=new(options,log);
        Text=Session.Title;
        Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        FormBorderStyle=FormBorderStyle.None;
        BackColor=Color.Black;
        StartPosition=FormStartPosition.Manual;
        AutoScaleMode=AutoScaleMode.None;
        area=(Screen.PrimaryScreen??Screen.AllScreens[0]).Bounds;
        Bounds=area;
        KeyPreview=true;
        Shown+=async(_,_)=>await Boot();
        timer.Tick+=(_,_)=>TickSession();
    }
    async Task Boot() {
        try {
            Bounds=area;
            log.Log("window",new { borderless=FormBorderStyle==FormBorderStyle.None, fullscreen=Bounds==area,
                width=Width,height=Height, process=Path.GetFileName(Environment.ProcessPath),x64=Environment.Is64BitProcess });
            await bridge.Start();
            if(closing)return;
            if ((!qa || mode=="--qa-brave" || mode=="--qa-brave-live") && !options.Native && !(options.AuthorizedTesting && options.RecordObs))
                brave=Engines.Brave(qa);
            if (mode=="--qa-brave" && brave==null) {Finish("brave_unavailable",32);return;}
            Environment.SetEnvironmentVariable("REPLAY_OBS_PASSWORD",null);
            timer.Start();
            await Open();
        } catch(Exception ex) {Fault("initialization",ex);}
    }

    async Task Open() {
        if (closing || starting) return;
        starting=true;
        try {
            bool external=brave!=null;
            status="";lastPacket=0;
            channel=bridge.Open(position,external,fixture,mode=="--qa-stop",area);
            var active=channel;
            opened=progress=Environment.TickCount64;
            checkAt=0;
            log.Log("open_player",new { engine=external?"Brave":"WebView2", at=position, attempt=retryCount });
            if (external) {
                Engines.StartBrave(brave!,active.Url,area,qa);
            } else {
                if (view==null) {
                    if (!await Engines.PrepareRuntime(qa,stop.Token)) {
                        Finish("webview2_missing",30);return;
                    }
                    if (closing)return;
                    var browser=new WebView2 {Dock=DockStyle.Fill,DefaultBackgroundColor=Color.Black};
                    view=browser;
                    Controls.Add(browser);
                    var env=await CoreWebView2Environment.CreateAsync(null,
                        Path.Combine(Session.Root,qa?"QA-WebView2":"WebView2"),
                        new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
                    if (closing||view!=browser)return;
                    await browser.EnsureCoreWebView2Async(env);
                    if (closing||view!=browser)return;
                    var core=browser.CoreWebView2;
                    core.Settings.AreDefaultContextMenusEnabled=false;
                    core.Settings.AreBrowserAcceleratorKeysEnabled=false;
                    core.Settings.IsZoomControlEnabled=false;
                    core.Settings.IsStatusBarEnabled=false;
                    core.Settings.AreDevToolsEnabled=false;
                    core.Settings.IsBuiltInErrorPageEnabled=false;
                    core.NewWindowRequested+=(_,e)=> {
                        e.Handled=true;
                        if(!qa && e.IsUserInitiated && Uri.TryCreate(e.Uri,UriKind.Absolute,out var target)
                            && target.Scheme==Uri.UriSchemeHttps)
                            try {Process.Start(new ProcessStartInfo(target.AbsoluteUri){UseShellExecute=true});}catch{}
                    };
                    core.NavigationStarting+=(_,e)=> {
                        if (direct && Uri.TryCreate(e.Uri,UriKind.Absolute,out var p) && p.Scheme=="https"
                            && p.Host is "www.youtube.com" or "accounts.google.com" or "consent.youtube.com" or "consent.google.com")
                            return;
                        if(e.Uri!=channel?.Url && e.Uri!="about:blank")e.Cancel=true;
                    };
                    core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
                    core.ProcessFailed+=(_,e)=> {
                        if(closing || browser!=view) return;
                        if(e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                           CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                            BeginInvoke(new Action(()=>{if(view==browser&&!closing) Retry("engine_failed");}));
                    };
                    log.Log("webview_ready",core.Environment.BrowserVersionString);
                }
                Show();Bounds=area;
                view.CoreWebView2.Navigate(active.Url);
                view.Focus();
            }
        } catch(Exception ex) {
            if (!closing) {
                log.Log("engine_start_error",new { exception=ex.GetType().Name, ex.Message });
                if(brave!=null) NativeFallback("launch_failed");
                else Retry("start_failed");
            }
        } finally {starting=false;}
    }

    void NativeFallback(string cause) {
        if(closing)return;
        if (mode=="--qa-brave"){Finish("brave_"+cause,33);return;}
        log.Log("native_fallback",cause);
        watch?.CloseOwned(); watch=null;
        brave=null;
        bridge.Retire();
        channel=null;
        checkAt=Environment.TickCount64+1200;
        Show();Bounds=area;
    }
    void DisposeView() {
        var v=view;view=null;
        if(v==null)return;
        try {v.CoreWebView2?.Stop();}catch{}
        Controls.Remove(v);
        v.Dispose();
    }
    void Retry(string cause) {
        if(closing || checkAt!=0)return;
        var now=Environment.TickCount64;
        var wait=recovery.Backoff(now);
        if(wait<0){Finish("retries_exhausted",14);return;}
        retryCount++;
        log.Log("retry",new {cause,wait,at=position});
        watch?.CloseOwned();watch=null;direct=false;watchDoc=false;
        checkAt=now+wait*1000L;
        bridge.Retire();channel=null;
        DisposeView();
        if(brave!=null) {brave=null; Show(); Bounds=area;}
    }
    void TickSession() {
        if(closing)return;
        long now=Environment.TickCount64;
        if (qa && now-launch>55000) {Finish("qa_timeout",40);return;}
        if(starting)return;
        if(checkAt!=0) {
            if(now>=checkAt) _=Open();
            return;
        }
        var ch=channel;
        if(ch==null)return;
        if(ch.Brave && watch==null && brave!=null) {
            watch=WatchWindow.Locate(ch.Marker,brave);
            if(watch!=null) {ch.Bound=true;log.Log("brave_owned_window");}
        }
        if(ch.Brave && watch!=null && !watch.Alive){ Finish("brave_closed",0);return; }
        if(direct) {
            if(watch==null || !watch.Alive){Finish("watch_closed",0);return;}
            if(now>=watchNext && !observing) _=ObserveWatch(now);
            return;
        }
        if (ch.Closed) {Finish("window_closed",0);return;}
        var reading=ch.Latest;
        if (reading==null) {
            if (now-opened>(ch.Brave?14000:30000)) {
                if(ch.Brave)NativeFallback("no_handshake");
                else Retry("page_timeout");
            }
            return;
        }
        if(now-reading.Timestamp>30000) {
            if(ch.Brave) Finish("brave_window_gone",0);
            else Retry("engine_unresponsive");
            return;
        }
        var h=reading.Pulse;
        if(ch.Brave && watch!=null && !h.Full && h.Status=="starting" && fitCount<4 && now>=fitAt) {
            fitCount++;fitAt=now+1000;
            var before=watch.Measure();
            var fitted=watch.Fit(area,h.Width,h.Height,h.Scale);
            log.Log("size_brave",new {fitted,h.Width,h.Height,h.Scale,before,after=watch.Measure()});
        }
        if(ch.Brave && h.Status=="windowed") {
            if(qa && fixture && watch!=null)log.Log("qa_viewport",new { frame=watch.Measure(),client=watch.Geometry(),h.Width,h.Height });
            if(!fixture && watch!=null) OpenWatch("windowed");
            else NativeFallback("fullscreen_unavailable");
            return;
        }
        if(ch.Brave && h.Full && Visible)Hide();
        if(h.Full)fullObserved=true;
        if (lastPacket==reading.Timestamp)return;
        lastPacket=reading.Timestamp;
        if (h.Status!=status) {
            status=h.Status;
            log.Log("state",new {h.Status,h.Position,h.Audio,h.Quality,h.Code,h.Full,h.Width,h.Height,h.Visible});
            if (status is "paused" or "blocked")recovery.Break(now);
            if (status=="playing" && !played) {
                played=true; firstPlayed=now;
                log.Log("first_playback",new { h.Position, h.Audio, h.Quality, h.Full });
            }
        }
        if (status=="restricted") {
            if(ch.Brave && watch==null && now-opened<5000)return;
            OpenWatch("embed_"+h.Code);return;
        }
        if (status=="transient") {Retry("network_or_player");return;}
        if(status=="ended") {
            Finish("ended",fixture&&(!played||!fullObserved||(mode=="--qa-recover"&&!retrySucceeded))?41:0);
            return;
        }
        if(status=="blocked" && ch.Brave) {OpenWatch("autoplay_blocked");return;}
        if(status=="blocked" && qa) {Finish("autoplay_blocked",42);return;}
        if (status=="playing") {
            if (h.Position>=Session.Start-2.5 && Math.Abs(h.Position-checkpoint)>=0.1) {
                position=Math.Max(Session.Start,h.Position);
                checkpoint=h.Position;
                progress=now;
                recovery.Progress(now);
            }
            if(now-stamp>30000 || stamp==0) {
                stamp=now;
                log.Log("progress",new {h.Position,h.Audio,h.Quality,h.Visible});
            }
            if(!simulationStarted) {
                simulationStarted=true;
                recorder.Start();
                synthetic=InputTest.Run(options,log,stop.Token);
            }
            if(mode=="--qa-recover") {
                if(!retryTest && position>Session.Start+1) {retryTest=true;Retry("qa_simulated_interruption");return;}
                if(retryTest && position>Session.Start+1 && retryCount==1)retrySucceeded=true;
            }
            if((mode=="--qa-live" || mode=="--qa-brave-live") && now-firstPlayed>7000 && position>Session.Start+3) {
                log.Log("live_probe",new { h.Position, h.Audio,h.Quality,h.Full });
                Finish("live_probe_complete",0);return;
            }
        }
        if (status is "paused" or "blocked") progress=now;
        if (now-progress>60000 && status is "playing" or "buffering" or "starting") {
            Retry("playback_stalled");return;
        }
        bool awake=status is "playing" or "buffering";
        if(!power.Set(awake))log.Log("sleep_guard_failed");
    }
    void OpenWatch(string cause) {
        if(channel==null || closing || direct)return;
        if(channel.Brave && watch==null){NativeFallback("no_dedicated_window");return;}
        log.Log("official_watch",new {cause,engine=channel.Brave?"Brave":"WebView2",at=position});
        direct=true;
        watchSince=Environment.TickCount64;
        watchNext=watchSince+1800;
        if(channel.Brave) {
            Hide();channel.Direct=true;
        } else {
            watch=new WatchWindow(Handle,false);
            view!.CoreWebView2.Navigate(OfficialUrl(position));
        }
    }
    async Task ObserveWatch(long now) {
        observing=true;
        var target=watch!;
        try {
            bool inspect=qa&&!diagnosed&&now-watchSince>8500;
            if(inspect)diagnosed=true;
            var observed=await Task.Run(()=>target.Read((!played || now-firstPlayed<30000),stop.Token,inspect?log:null));
            if(closing || !direct || target!=watch)return;
            watchNext=now+(now-watchSince<20000?2000:5000);
            if(observed==null) {
                if(qa && now-watchSince>20000)Finish("watch_unconfirmed",44);
                return;
            }
            if(!watchDoc) {
                watchDoc=true;
                log.Log("watch_document",observed);
            }
            if(observed.Full)fullObserved=true;
            if(observed.Ended) {Finish("ended",0);return;}
            if(observed.Seconds is double at) {
                watchFirst??=at;
                position=Math.Max(Session.Start,at);
            }
            if (observed.Playing && !played) {
                played=true; firstPlayed=now;
                log.Log("watch_playback",observed);
            }
            if(observed.Playing && !simulationStarted) {
                simulationStarted=true;
                recorder.Start();
                synthetic=InputTest.Run(options,log,stop.Token);
            }
            if(now-stamp>=30000){stamp=now;log.Log("watch_progress",observed);}
            power.Set(observed.Playing || (now-watchSince<30000&&!observed.Paused));
            if(qa && played && watchFirst.HasValue && position-watchFirst.Value>3 && Math.Abs(watchFirst.Value-Session.Start)<15) {
                log.Log("live_probe",observed);Finish("live_probe_complete",0);return;
            }
            if(qa && now-watchSince>20000)Finish("watch_unconfirmed",44);
        } catch(OperationCanceledException){} finally {observing=false;}
    }

    void Fault(string part, Exception e) {
        log.Log("error",new {part,type=e.GetType().Name,e.Message});
        Finish("error",10);
    }

    public void Finish(string why,int result) {
        if (closing)return;
        reason=why;Result=result;
        Close();
    }
    protected override void OnFormClosing(FormClosingEventArgs e) {
        if(!readyToClose) {
            e.Cancel=true;
            if(!closing) {
                closing=true;
                watch?.CloseOwned();
                timer.Stop();
                power.Set(false);
                stop.Cancel();
                bridge.Retire();
                DisposeView();
                Hide();
                BeginInvoke(new Action(async()=>await Shutdown()));
            }
        }
        base.OnFormClosing(e);
    }
    async Task Shutdown() {
        try {
            if(synthetic!=null)await synthetic;
            await recorder.DisposeAsync();
            await bridge.DisposeAsync();
        } catch(Exception e) {
            log.Log("cleanup_error",e.GetType().Name);
            if(Result==0)Result=20;
        } finally {
            power.Set(false);
            log.Log("closed",new {reason,exit=Result,position,retryCount,played,fullObserved,retrySucceeded});
            readyToClose=true;
            Close();
        }
    }
    protected override void Dispose(bool disposing) {
        if(disposing){timer.Dispose();stop.Dispose();}
        base.Dispose(disposing);
    }
}
