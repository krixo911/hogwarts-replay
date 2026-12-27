using System.Text.Json;
namespace ReplayLab;

internal static class Tests {
    public static int Run(Session s) {
        int checks=0;
        void Assert(bool value,string what) {
            if (!value)throw new InvalidOperationException(what);
            s.Log("check",what); checks++;
        }
        try {
            Assert(Environment.Is64BitProcess,"native x64");
            Assert(Session.Start==3600 && Session.Video=="JHMHaIYK3ik","fixed entry point");
            Assert(!InputTest.Plan(new Options()).Any(),"synthetic activity off by default");
            Assert(!InputTest.Plan(new Options{SimulateWasd=true}).Any(),"authorization required");
            var o=new Options{AuthorizedTesting=true,SimulateWasd=true,Seed=9876,
                MinDownMs=40, MaxDownMs=65, MinUpMs=50,MaxUpMs=100};
            var plan=InputTest.Plan(o).Take(512).ToArray();
            Assert(plan.Length==512 && plan.SequenceEqual(InputTest.Plan(o).Take(512)),"repeatable seed");
            Assert(!plan.SequenceEqual(InputTest.Plan(o with { Seed=44 }).Take(512)),"independent seeds");
            Assert(plan.Select(x=>x.Key).Distinct().Count()==4 && plan.All(x=>
                "WASD".Contains(x.Key)&&x.DownMs is >=40 and <=65 && x.UpMs is >=50 and <=100),
                "all internal keys and duration limits");
            using(var cts=new CancellationTokenSource()) {
                var action=InputTest.Run(o,s,cts.Token);
                cts.Cancel();
                Assert(action.Wait(1500),"sampler cancellation");
            }
            using(var lines=new FileStream(s.FileName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
            using(var reader=new StreamReader(lines)) {
                string data=reader.ReadToEnd();
                Assert(data.Contains("\"action\":\"down\"") && data.Contains("\"action\":\"up\""),"balanced stop");
            }
            Assert(ObsSession.MatchesWindow("Hogwarts Legacy:WindowsForms10:hogwarts legacy.exe"),"own replay target");
            Assert(!ObsSession.MatchesWindow("Hogwarts Legacy:UnrealWindow:HogwartsLegacy.exe") &&
                !ObsSession.MatchesWindow("Other:window:Hogwarts Legacy.exe"),"reject game and other windows");
            var policy=new Recovery();
            Assert(new[]{1,2,4,8,16,30,-1}.SequenceEqual(Enumerable.Range(1,7).Select(i=>policy.Backoff(i))),"bounded retry");
            policy.Progress(130000);
            Assert(policy.Backoff(140000)==1,"re-arm after sustained playback");
            int cycles=0;
            for(long n=0;n<12*3600000;n+=750) {
                policy.Progress(150000+n);
                if(n%1800000==0 && n!=0) {
                    if(policy.Backoff(150000+n)!=1)throw new Exception("Long clock failure");
                    cycles++;
                }
            }
            Assert(cycles==23,"12 hour virtual recovery clock, 57600 steps");
            var guard=new SleepGuard();
            Assert(guard.Set(true)&&guard.Set(false),"acquire and release thread power request");
            Task.Run(()=>ObsTests.Run(s)).GetAwaiter().GetResult();
            Assert(true,"OBS local protocol fixture");
            s.Log("tests_passed",new{checks});return 0;
        } catch(Exception ex){s.Log("tests_failed",ex.Message);return 7;}
    }
}
