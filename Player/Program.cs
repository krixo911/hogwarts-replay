using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace ReplayLab;

internal static class Program {
    [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

    [STAThread]
    static int Main(string[] args) {
        const string appId="ReplayLab.HogwartsLegacy.Video";
        SetCurrentProcessExplicitAppUserModelID(appId);
        ApplicationConfiguration.Initialize();
        var mode=args.FirstOrDefault()??"play";
        bool qa=mode.StartsWith("--qa-",StringComparison.Ordinal);
        using var gate=new Mutex(false,@"Local\ReplayLab.HogwartsLegacy.Video"+(qa?".QA":""));
        try {
            if (mode=="--shortcut") return Shortcut();
            if (!Environment.Is64BitProcess || !OperatingSystem.IsWindowsVersionAtLeast(10)) return 3;
            try { if (!gate.WaitOne(0)) return 4; } catch (AbandonedMutexException) {}
            using var session=new Session(qa?mode:"playback");
            if(mode=="--qa-unit")return Tests.Run(session);
            Options options;
            try { options=qa?new Options():Options.Load(); }
            catch { session.Log("config_invalid_using_defaults");options=new(); }
            using var screen=new Playback(session,options,mode);
            Application.ThreadException+=(_,e)=>{session.Log("ui_error",e.Exception.GetType().Name);screen.Finish("ui_error",5);};
            Application.Run(screen);
            return screen.Result;
        } catch(Exception e) {
            if(!qa) MessageBox.Show("The replay could not start. "+e.Message,Session.Title,
                MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return 6;
        }
    }

    static int Shortcut() {
        string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "Hogwarts Legacy - Replay.lnk");
        if(File.Exists(path))return 0;
        dynamic wsh=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        dynamic link=wsh.CreateShortcut(path);
        link.TargetPath=Environment.ProcessPath!;
        link.WorkingDirectory=AppContext.BaseDirectory;
        link.IconLocation=Environment.ProcessPath!+",0";
        link.Description="Hogwarts Legacy video replay";
        link.Save();
        return File.Exists(path)?0:2;
    }
}

internal static class Engines {
    public static string? Brave(bool qa) {
        if (qa && Environment.GetEnvironmentVariable("REPLAY_QA_BRAVE") is string qaPath
            && File.Exists(qaPath) && Path.GetFileName(qaPath).Equals("brave.exe",StringComparison.OrdinalIgnoreCase))
            return qaPath;
        foreach (var area in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,
                                   Environment.SpecialFolder.LocalApplicationData}) {
            var path=Path.Combine(Environment.GetFolderPath(area),"BraveSoftware","Brave-Browser","Application","brave.exe");
            if (File.Exists(path)) return path;
        }
        return null;
    }
    public static void StartBrave(string exe,string url,Rectangle area,bool qa) {
        var launch=new ProcessStartInfo(exe){UseShellExecute=false};
        launch.Environment.Remove("REPLAY_OBS_PASSWORD");
        string variant = qa ? Environment.GetEnvironmentVariable("REPLAY_QA_MODE")??"normal" : "normal";
        if (qa) {
            launch.ArgumentList.Add("--user-data-dir="+Path.Combine(Session.Root,"QA-Brave-"+variant));
            launch.ArgumentList.Add("--no-first-run");
            launch.ArgumentList.Add("--no-default-browser-check");
        }
        if(variant!="fresh")launch.ArgumentList.Add("--app="+url);
        if(variant!="framed")launch.ArgumentList.Add("--start-fullscreen");
        launch.ArgumentList.Add("--force-renderer-accessibility");
        launch.ArgumentList.Add("--window-position="+area.X+","+area.Y);
        launch.ArgumentList.Add("--window-size="+area.Width+","+area.Height);
        if(variant=="fresh"){launch.ArgumentList.Add("--new-window");launch.ArgumentList.Add(url);}
        using var started=Process.Start(launch)??throw new InvalidOperationException("Brave could not launch");
        // An existing Brave profile can take ownership. Never kill or enumerate other tabs.
    }
    public static bool RuntimeReady() {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch(WebView2RuntimeNotFoundException){return false;}
    }
    public static async Task<bool> PrepareRuntime(bool qa,CancellationToken ct) {
        if(RuntimeReady())return true;
        if(qa)return false;
        using var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("ReplayLab.RuntimeSetup");
        if(resource==null)return false;
        if(MessageBox.Show("Microsoft Edge WebView2 Runtime is required for the built-in player. Install it now?",
            Session.Title,MessageBoxButtons.YesNo,MessageBoxIcon.Information)!=DialogResult.Yes)return false;
        string file=Path.Combine(Session.Root,"WebView2-"+Guid.NewGuid().ToString("N")+".exe");
        try {
            await using(var dest=File.Open(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                await resource.CopyToAsync(dest,ct);
            using var setup=Process.Start(new ProcessStartInfo(file,"/silent /install"){UseShellExecute=false});
            if(setup!=null) await setup.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromMinutes(3),ct);
            return RuntimeReady();
        } finally {try{File.Delete(file);}catch(IOException){}}
    }
}
