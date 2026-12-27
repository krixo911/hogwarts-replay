using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace ReplayLab;

// Scope observation to a dedicated browser app window. No system mouse or keyboard actions.
internal sealed class WatchWindow {
    delegate bool Visit(nint h, nint p);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit fn,nint p);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint h,StringBuilder text,int capacity);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h,out uint id);
    [DllImport("user32.dll")] static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool PostMessage(nint h, uint message,nint w,nint l);
    [StructLayout(LayoutKind.Sequential)] struct Rect {public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h,out Rect bounds);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
    public string Geometry() {
        try {
            var app=AutomationElement.FromHandle(handle);
            var doc=app.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document));
            if(doc==null)return "no document";
            var r=doc.Current.BoundingRectangle;
            var hints=new List<string>();
            var parts=app.FindAll(TreeScope.Descendants,Condition.TrueCondition);
            foreach(AutomationElement item in parts) {
                var b=item.Current.BoundingRectangle;
                if(b.IsEmpty||b.Bottom>r.Top+1||b.Top<0 ||item.Current.IsOffscreen) continue;
                var label=item.Current.Name;
                if(!string.IsNullOrWhiteSpace(label) && label.Length<250 && !label.Contains("http") && !label.Contains("Replay-"))
                    hints.Add(label);
                if(hints.Count>=12)break;
            }
            return $"Document {r.Left},{r.Top} {r.Width}x{r.Height}, bar {string.Join(", ",hints.Distinct())}";
        } catch{return "unavailable";}
    }
    public string Measure() {
        return GetWindowRect(handle,out var r)?$"{r.Left},{r.Top} {r.Right-r.Left}x{r.Bottom-r.Top}":"closed";
    }
    readonly uint pid;
    // Position only the new app window, accounting for its own non-client border.
    public bool Fit(Rectangle screen,int width,int height,double scale) {
        if(!external || !Alive || IsIconic(handle) || !GetWindowRect(handle,out Rect r) ||
            scale is <0.5 or >5 || width<200 || height<100)return false;
        int dx=r.Right-r.Left-(int)Math.Round(scale*width);
        int dy=r.Bottom-r.Top-(int)Math.Round(scale*height);
        if(dx is <0 or >100 || dy is <0 or >300 || dy<dx/2) return false;
        return SetWindowPos(handle,0,screen.X-dx/2,screen.Y-(dy-dx/2),screen.Width+dx,screen.Height+dy,0x0014);
    }
    readonly nint handle;
    readonly bool external;
    bool fullscreenAttempted,captionsAttempted,playAttempted;
    public WatchWindow(nint hwnd,bool brave) {
        handle=hwnd;
        external=brave;
        GetWindowThreadProcessId(hwnd,out pid);
    }
    public static WatchWindow? Locate(string uniqueTitle, string path) {
        WatchWindow? found=null;
        EnumWindows((h,unused)=>{
            var title=new StringBuilder(512);
            if(GetWindowText(h,title,title.Capacity)==0 || !title.ToString().Contains(uniqueTitle,StringComparison.Ordinal))return true;
            try {
                GetWindowThreadProcessId(h,out uint id);
                using var process=Process.GetProcessById((int)id);
                if(!string.Equals(process.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase))return true;
                found=new(h,true);return false;
            } catch { return true; }
        },0);
        return found;
    }
    public bool Alive {
        get {
            if(!IsWindow(handle))return false;
            GetWindowThreadProcessId(handle,out uint current);
            return current==pid;
        }
    }
    public void CloseOwned() {if(external&&Alive)PostMessage(handle,0x10,0,0);}
    public sealed record Snapshot(bool Document,bool Playing,bool Ended,bool Full,bool Paused,double? Seconds,bool? Muted);
    static bool Active(AutomationElement e) {
        if(e.TryGetCurrentPattern(TogglePattern.Pattern,out object t))
            return ((TogglePattern)t).Current.ToggleState==ToggleState.On;
        return false;
    }
    static bool Activate(AutomationElement e) {
        if(e.TryGetCurrentPattern(InvokePattern.Pattern,out object i)){((InvokePattern)i).Invoke();return true;}
        if(e.TryGetCurrentPattern(TogglePattern.Pattern,out object t)){((TogglePattern)t).Toggle();return true;}
        return false;
    }
    // Use normal accessible button actions only, on the expected watch document.
    public Snapshot? Read(bool controls,CancellationToken stop,Session? diagnostic) {
        try {
            if(stop.IsCancellationRequested || !Alive || IsIconic(handle))return null;
            var root=AutomationElement.FromHandle(handle);
            var doc=root.FindFirst(TreeScope.Descendants,new PropertyCondition(
                AutomationElement.ControlTypeProperty,ControlType.Document));
            if(doc==null)return null;
            if(diagnostic!=null) {
                var texts=doc.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text));
                var issues=new HashSet<string>();
                foreach(AutomationElement e in texts) {
                    var text=e.Current.Name;
                    foreach(var phrase in new[]{"video unavailable","not a bot","confirm your age","ad blockers","Something went wrong","playback error","this video is private","video has been removed","isn't available","before you continue","Sign in to confirm","content isn't available","connect to the Internet","video is unavailable","not available in your country"}) {
                        if(text.Contains(phrase,StringComparison.OrdinalIgnoreCase))issues.Add(phrase);
                    }
                    if(issues.Count>0)break;
                }
                diagnostic.Log("qa_watch_check",new{ textCount=texts.Count,issues,videoTitleMatches=doc.Current.Name.Contains("Hogwarts",StringComparison.OrdinalIgnoreCase)});
            }
            if(doc.TryGetCurrentPattern(ValuePattern.Pattern,out object v)) {
                string address=((ValuePattern)v).Current.Value;
                if(!string.IsNullOrEmpty(address) && Uri.TryCreate(address,UriKind.Absolute,out var uri)
                    && (uri.Scheme!="https" || uri.Host!="www.youtube.com" || uri.AbsolutePath!="/watch"
                      || !uri.Query.Contains("v="+Session.Video,StringComparison.Ordinal)))return null;
            }
            bool playing=false,ended=false,full=false,paused=false;
            bool? muted=null;double? seconds=null;
            bool foreground=controls && GetForegroundWindow()==handle;
            var cache=new CacheRequest();
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.IsEnabledProperty);
            using var scope=cache.Activate();
            var elements=doc.FindAll(TreeScope.Descendants,new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Slider)));
            foreach(AutomationElement item in elements) {
                var name=item.Cached.Name?.Trim()??"";
                if(name.Length>100)continue;
                if(name.Equals("Pause (k)",StringComparison.OrdinalIgnoreCase))playing=true;
                if(name=="Replay" || name=="Replay (k)")ended=true;
                if(name=="Exit full screen (f)" || name=="Exit fullscreen (f)")full=true;
                if(name=="Mute (m)")muted=false;
                if(name=="Unmute (m)")muted=true;
                if(name=="Play (k)")paused=true;
                if(name.Contains("Seek",StringComparison.OrdinalIgnoreCase) &&
                    item.TryGetCurrentPattern(RangeValuePattern.Pattern,out object range)) {
                    var values=((RangeValuePattern)range).Current;
                    if(values.Maximum>Session.Start && values.Value>=Session.Start-3)seconds=values.Value;
                }
                if(stop.IsCancellationRequested || !foreground || !item.Cached.IsEnabled)continue;
                if(!playAttempted && name=="Play (k)")playAttempted=Activate(item);
                if(!captionsAttempted && name.Contains("captions (c)",StringComparison.OrdinalIgnoreCase) && Active(item))
                    captionsAttempted=Activate(item);
                if(!fullscreenAttempted && (name=="Full screen (f)" || name=="Fullscreen (f)"))
                    fullscreenAttempted=Activate(item);
            }
            if(playing)playAttempted=true;
            return new(true,playing,ended,full,paused,seconds,muted);
        } catch {return null;}
    }
}
