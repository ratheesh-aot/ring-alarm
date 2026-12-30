using System;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace RingAlarm
{
    internal static class Check
    {
        static void Assert(bool ok, string name)
        {
            if (!ok) throw new Exception(name);
            Console.WriteLine("PASS " + name);
        }
        static void Pump(Func<bool> done)
        {
            var watch = Stopwatch.StartNew();
            do {
                Application.DoEvents();
                if (done()) return;
                Thread.Sleep(10);
            } while (watch.ElapsedMilliseconds < 12000);
            throw new TimeoutException("No response in 12 seconds.");
        }
        static void Render(Form f, string name)
        {
            f.ShowInTaskbar = false;
            f.Opacity = 0;
            f.Show();
            Application.DoEvents();
            using (var b = new Bitmap(f.Width,f.Height)) {
                f.DrawToBitmap(b,new Rectangle(Point.Empty,b.Size));
                b.Save(".build/"+name+".png");
            }
        }
        static string Client(string label)
        {
            var json = new JavaScriptSerializer();
            var start = new ProcessStartInfo(".build/Agent.exe") {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true
            };
            using (var p = Process.Start(start))
            {
                p.StandardInput.WriteLine(json.Serialize(new { jsonrpc="2.0", id=1, method="initialize",
                    @params=new { protocolVersion="2025-11-25", capabilities=new {}, clientInfo=new {name="check",version="1"} }}));
                p.StandardInput.WriteLine(json.Serialize(new { jsonrpc="2.0", method="notifications/initialized" }));
                var args = new { request_id="coffee-1", label, schedule = new { kind="weekly", time="08:30", days=new int[]{1,2,3,4,5} }};
                p.StandardInput.WriteLine(json.Serialize(new { jsonrpc="2.0", id=2, method="tools/call",
                    @params=new { name="alarm_create", arguments=args }}));
                p.StandardInput.WriteLine(json.Serialize(new { jsonrpc="2.0", id=3, method="tools/call",
                    @params=new { name="alarm_list", arguments=new {} }}));
                p.StandardInput.Close();
                var read = p.StandardOutput.ReadToEndAsync();
                Pump(() => read.IsCompleted);
                return read.Result;
            }
        }
        [STAThread]
        public static int Main()
        {
            try { Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        static void Run()
        {
            var nonce = Guid.NewGuid().ToString("N");
            Environment.SetEnvironmentVariable("RING_TEST_ID",nonce);
            var folder = Path.GetFullPath(".build/test-"+nonce);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
#if !NATIVE_BLOOD
            Engine.CheckRules();
#endif
            for(int mask=1;mask<=127;mask++)
                for(int day=0;day<7;day++)
                {
                    var now = DateTime.Today.AddDays(day);
                    var due = Engine.Local(Engine.Next(new Entry { Mask=mask,Minute=540 },Engine.Resolve(now)));
                    if (due < now || due > now.AddDays(7) || (mask & (1 << (((int)due.DayOfWeek+6)%7)))==0)
                        throw new Exception("Calendar mismatch");
                }
            Assert(true,"889 weekday combinations");
            var missed = new Entry { Enabled=true, State="scheduled",Due=1 };
            Assert(missed.Advance(600002) && !missed.Enabled && missed.State=="missed","late alarm missed");
            var store = new Store(folder);
            var initial = new Snapshot();
            initial.Options.Sound = false;
            store.Save(initial);
            string id;
            using (var app = new Controller(folder,true))
            {
                var reply = Client("Morning stand-up");
                if(app.Alarms.Count!=1) Console.WriteLine(reply);
                Assert(app.Alarms.Count==1 && reply.Contains("Morning stand-up") && reply.Contains("next_cursor"),"MCP create and list over stdio and pipe");
                id = app.Alarms.First().Id;
                Assert(Client("Morning stand-up").Contains(id) && app.Alarms.Count==1,"idempotent create");
                Assert(Client("Changed").Contains("REQUEST_CONFLICT"),"idempotency conflict");
                Assert(app.Handle("{\"tool\":\"alarm_get\",\"arguments\":{\"id\":\""+id+"\"}}").Contains("Morning stand-up"),"MCP get by ID");
                var json = new JavaScriptSerializer();
                string once = json.Serialize(new {tool="alarm_create",arguments=new {request_id="once",schedule=new {kind="once",at=DateTime.UtcNow.AddHours(3).ToString("o")}}});
                Assert(app.Handle(once).Contains("next_utc"),"one-time UTC schedule");
                app.Delete(app.Alarms.Last().Id);
                app.Save(new Alarm { Once=DateTime.Now.AddHours(2), Label="Lunch break", Enabled=true });
                Assert(app.Handle("{\"tool\":\"alarm_list\"}").Contains("Lunch break"),"manual alarm visible to agent");
                using (var f = new MainWindow(app)) { f.RefreshData(); Render(f,"home"); }
                using (var f = new AlarmEditor(app,null)) Render(f,"editor");
                using (var f = new SettingsWindow(app)) Render(f,"settings");
                app.SetEnabled(id,false);
                app.Save(new Alarm { Once=DateTime.Now.AddSeconds(2), Label="Short break", Enabled=true });
                var target = app.Alarms.Last();
                Pump(() => app.Ringing.Count==1);
                Assert(app.Ringing[0].Id==target.Id && (DateTime.Now-target.Next.Value).TotalSeconds < 2,"live timer and on-screen alert");
                using (var f = new AlertWindow(app)) { f.RefreshData(); Render(f,"ringing"); }
                app.Snooze(target.Id);
                Assert(app.Ringing.Count==0 && app.Alarms.Last().State=="snoozed","snooze");
            }
            using (var app = new Controller(folder,true))
            {
                Assert(app.Alarms.Last().State=="snoozed" && !app.Alarms.Single(a => a.Id==id).Enabled,"restore snooze and disabled alarm");
                Assert(Client("Morning stand-up").Contains(id) && app.Alarms.Count==3,"receipt survives restart");
                app.SaveSettings(new Settings {Sound=false, Ai=false, Startup=app.Options.Startup});
                Assert(Client("Morning stand-up").Contains("AI_DISABLED"),"access disabled");
                app.Delete(id);
            }
            var tomorrow = DateTime.Now.AddDays(1);
            long start = Engine.Now;
            var repeating = Entry.Make(new Alarm { Enabled=true, Days=new[]{1,2,3,4,5,6,7}, Time=tomorrow.TimeOfDay },start);
            var firstDue = repeating.Due;
            Assert(repeating.Advance(firstDue) && !repeating.Advance(firstDue) && repeating.Advance(firstDue+300000)
                && repeating.State=="missed" && repeating.Due > firstDue,"one ring per occurrence, timeout and advance");
            var first = Entry.Make(new Alarm {Enabled=true, Once=tomorrow},start);
            var second = Entry.Make(new Alarm {Enabled=true, Once=tomorrow},start);
            first.Advance(first.Due);
            second.Advance(first.Due);
            first.Finish(first.Due,"dismissed");
            Assert(!first.Enabled && second.State=="ringing","independent simultaneous alarms");
            var data = store.Load();
            data.Entries.Last().Due=Engine.Now-1000;
            store.Save(data);
            using (var app = new Controller(folder,true))
            {
                Assert(app.Ringing.Count==1,"recover due snooze");
                app.Dismiss(app.Ringing[0].Id);
                Assert(app.Ringing.Count==0 && !app.Alarms.Last().Enabled,"dismiss");
            }
            File.WriteAllText(Path.Combine(folder,"state.json"),"broken");
            Assert(store.Load().Entries.Count==2 && store.Notice!="","damaged snapshot recovery");
        }
    }
}
