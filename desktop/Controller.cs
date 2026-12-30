using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RingAlarm
{
    internal sealed partial class Controller : IController, IDisposable
    {
        readonly Store store;
        readonly string folder;
        Snapshot state;
        readonly AlarmAudio audio = new AlarmAudio();
        readonly Timer clock = new Timer();
        readonly MainWindow main;
        readonly AlertWindow alert;
        readonly NotifyIcon tray;
        readonly PipeHost pipe;
        readonly ToolStripMenuItem active;
        readonly string startupCommand = "\"" + Application.ExecutablePath + "\" --tray";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        string audioWarning = "", writeWarning = "", currentRoute;
        string zone = TimeZoneInfo.Local.Id;
        Dictionary<string,string> outputs;
        long outputsUntil;
        bool disposed, explained;
        int generation;

        public Icon Icon { get; private set; }
        public string McpPath { get { return Path.Combine(Application.StartupPath, "RingAlarm.Mcp.exe"); } }
        public string LastConnection { get; private set; }
        public Settings Options { get { return state.Options; } }
        public List<Alarm> Alarms { get { return state.Entries.Select(e => e.View()).ToList(); } }
        public List<Alarm> Ringing { get { return Alarms.Where(a => a.State == "ringing").ToList(); } }
        public string Warning
        {
            get { return new[] {writeWarning, audioWarning, store.Notice}.FirstOrDefault(s => !String.IsNullOrEmpty(s)) ?? ""; }
        }
        public Dictionary<string,string> Devices
        {
            get
            {
                long now = Engine.Now;
                if (outputs == null || now >= outputsUntil || outputsUntil - now > 2000)
                {
                    outputs = AlarmAudio.Devices();
                    outputsUntil = now + 2000;
                }
                return outputs;
            }
        }

        public Controller(string folder, bool hidden)
        {
            this.folder = Path.GetFullPath(folder);
            store = new Store(folder);
            state = store.Load();
            zone = state.Zone ?? zone;
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
                Options.Startup = run != null && (run.GetValue("RingAlarm") as string) == startupCommand;

            main = new MainWindow(this);
            var handle = main.Handle;
            alert = new AlertWindow(this);
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open Ring Alarm", null, delegate { ShowMain(); });
            menu.Items.Add("Add alarm", null, delegate { ShowMain(); main.AddAlarm(); });
            active = new ToolStripMenuItem("Ringing");
            menu.Items.Add(active);
            menu.Items.Add("Test sound", null, delegate {
                try { Preview(Options); }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Ring Alarm"); }
            });
            menu.Items.Add("Settings", null, delegate { ShowMain(); main.ShowSettings(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, delegate { Quit(); });
            tray = new NotifyIcon { Icon = Icon, ContextMenuStrip = menu, Visible = true, Text = "Ring Alarm" };
            tray.MouseClick += (sender,e) => { if (e.Button == MouseButtons.Left) ShowMain(); };
            main.VisibleChanged += delegate {
                if (!main.Visible && !explained && !disposed) {
                    explained = true;
                    tray.ShowBalloonTip(3000, "Ring Alarm", "Alarms continue in the tray. Choose Quit to stop.", ToolTipIcon.Info);
                }
            };
            pipe = new PipeHost(line => (string)main.Invoke(new Func<string>(() => Handle(line))));
            clock.Tick += delegate { Tick(); };
            SystemEvents.TimeChanged += OnTimeChanged;
            SystemEvents.PowerModeChanged += OnPower;
            SystemEvents.SessionSwitch += OnSession;
            Tick();
            Refresh();
            if (!hidden) ShowMain();
        }

        void Post(Action action)
        {
            if (disposed) return;
            try { main.BeginInvoke(new Action(() => { if (!disposed) action(); })); }
            catch (InvalidOperationException) { }
        }
        void OnPower(object sender, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) Post(Tick); }
        void OnSession(object sender, SessionSwitchEventArgs e) { if (e.Reason == SessionSwitchReason.SessionUnlock) Post(Tick); }
        void OnTimeChanged(object sender, EventArgs e) { Post(() => { TimeZoneInfo.ClearCachedData(); Tick(); }); }
        public void ShowMain()
        {
            if (!main.Visible) main.Show();
            if (main.WindowState == FormWindowState.Minimized) main.WindowState = FormWindowState.Normal;
            main.Activate();
        }
        void Quit()
        {
            if (state.Entries.Any(e => e.Enabled) && MessageBox.Show("Alarms will stop until you reopen Ring Alarm. Quit?",
                "Ring Alarm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Application.ExitThread();
        }

        void Refresh()
        {
            var ringing = Ringing;
            bool has = ringing.Count != 0;
            string route = has && Options.Sound ?
                String.Join("/", Options.Endpoint, Options.Fallback, Options.Tone, Options.SoundFile) : null;
            if (currentRoute != route)
            {
                currentRoute = route;
                if (route == null) StopAudio();
                else Play(Options, false);
            }
            active.Visible = has;
            var old = active.DropDownItems.Cast<ToolStripItem>().ToArray();
            active.DropDownItems.Clear();
            foreach (var item in old) item.Dispose();
            foreach (var a in ringing)
            {
                string name = String.IsNullOrEmpty(a.Label) ? "Alarm" : a.Label.Replace("&","&&");
                active.DropDownItems.Add("Snooze 5 min - " + name, null, delegate { Snooze(a.Id); });
                active.DropDownItems.Add("Dismiss - " + name, null, delegate { Dismiss(a.Id); });
            }
            DateTime? next = Alarms.Where(a => a.Enabled).Select(a => a.Next).Min();
            tray.Text = Warning.Length > 0 ? "Ring Alarm - Check settings" : has ? "Ring Alarm - Ringing" :
                next.HasValue ? "Ring Alarm - " + next.Value.ToString("g") : "Ring Alarm - No upcoming alarms";
            if (main.Visible) main.RefreshData();
            if (has && (Options.Visual || Warning.Length > 0))
            {
                alert.RefreshData();
                if (!alert.Visible) alert.Show();
            }
            else if (alert.Visible) alert.Hide();
            Arm();
        }

        void Arm()
        {
            var deadline = state.Entries.Where(e => e.Enabled)
                .Select(e => e.State == "ringing" ? e.Ends : e.Due).DefaultIfEmpty(long.MaxValue).Min();
            clock.Stop();
            clock.Interval = (int)Math.Max(1, Math.Min(writeWarning == "" ? 30000 : 5000, deadline - Engine.Now));
            clock.Start();
        }

        void Tick()
        {
            long now = Engine.Now;
            bool changed = false, missed = false;
            var newZone = TimeZoneInfo.Local.Id;
            foreach (var e in state.Entries)
            {
                if (newZone != zone && e.Enabled && e.Mask != 0 && e.State != "ringing" && e.State != "snoozed" && e.Due > now)
                {
                    e.Due = Engine.Next(e, now);
                    changed = true;
                }
                if (!e.Advance(now)) continue;
                changed = true;
                if (e.State == "missed") missed = true;
            }
            zone = newZone;
            if (changed || writeWarning != "" || state.Zone != zone)
            {
                state.Zone = zone;
                try { store.Save(state); writeWarning = ""; }
                catch (Exception) { writeWarning = "Alarm changes could not be saved. Retrying."; }
                if (missed) tray.ShowBalloonTip(5000, "Missed alarms", "Open Ring Alarm to review missed alarms.", ToolTipIcon.Warning);
                Refresh();
            }
            else Arm();
        }

        void Commit(Snapshot next)
        {
            store.Save(next);
            state = next;
            writeWarning = "";
            Refresh();
        }
        public DateTime? PreviewNext(Alarm a)
        {
            var entry = Entry.Make(a, Engine.Now);
            return Engine.Local(entry.Due);
        }
        public void Save(Alarm a)
        {
            var next = store.Copy(state);
            var entry = Entry.Make(a, Engine.Now);
            if (a.Id == null) next.Entries.Add(entry);
            else next.Entries[next.Entries.IndexOf(Find(next,a.Id))] = entry;
            Commit(next);
        }
        static Entry Find(Snapshot s, string id)
        {
            var e = s.Entries.FirstOrDefault(item => item.Id == id);
            if (e == null) throw new InvalidOperationException("Alarm no longer exists.");
            return e;
        }
        public void Delete(string id)
        {
            var next = store.Copy(state);
            next.Entries.Remove(Find(next,id));
            Commit(next);
        }
        public void SetEnabled(string id, bool enabled)
        {
            var next = store.Copy(state);
            var e = Find(next,id);
            long now = Engine.Now;
            e.Due = Engine.Next(e, now);
            if (enabled && e.Due <= now) throw new InvalidOperationException("Edit the alarm to choose a future date.");
            e.Enabled = enabled;
            e.State = enabled ? "scheduled" : "disabled";
            e.Ends = 0;
            Commit(next);
        }
        public void Snooze(string id) { Silence(id, true); }
        public void Dismiss(string id) { Silence(id, false); }
        void Silence(string id, bool snooze)
        {
            var e = Find(state,id);
            if (e.State != "ringing") return;
            if (snooze)
            {
                e.Due = Engine.Deadline(Engine.Now);
                e.Ends = 0;
                e.State = "snoozed";
            }
            else e.Finish(Engine.Now, "dismissed");
            try { store.Save(state); }
            catch (Exception) { writeWarning = "Alarm changes could not be saved. Retrying."; }
            Refresh();
        }
        string GetReceipt(string key, string input)
        {
            Receipt r;
            if (!state.Receipts.TryGetValue(key,out r) || r.Until <= Engine.Now) return null;
            if (r.Input != input) throw new InvalidOperationException("Request already used.");
            return r.Response;
        }
        void CreateFromAgent(Alarm a, string key, string input, Func<Alarm,string> format)
        {
            var next = store.Copy(state);
            long now = Engine.Now;
            var e = Entry.Make(a, now);
            next.Entries.Add(e);
            foreach (string k in next.Receipts.Keys.Where(k => next.Receipts[k].Until <= now).ToArray()) next.Receipts.Remove(k);
            next.Receipts.Add(key, new Receipt { Input = input, Response = format(e.View()), Until = now + 86400000 });
            Commit(next);
        }

        void Startup(bool enable)
        {
            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enable) run.SetValue("RingAlarm", startupCommand);
                else if ((run.GetValue("RingAlarm") as string) == startupCommand) run.DeleteValue("RingAlarm", false);
            }
        }
        public void SaveSettings(Settings s)
        {
            if (!s.Sound && !s.Visual) throw new ArgumentException("Enable sound or visual alerts.");
            if (s.Tone == Sounds.Custom && !File.Exists(s.SoundFile))
                throw new ArgumentException("The custom sound file is missing. Browse for it again or choose another sound.");
            bool previous = Options.Startup;
            string old = Options.SoundFile, added = Import(s, old);
            var next = store.Copy(state);
            next.Options = s;
            try
            {
                if (s.Startup != previous) Startup(s.Startup);
                Commit(next);
            }
            catch
            {
                Remove(added);
                if (s.Startup != previous) Startup(previous);
                throw;
            }
            if (s.SoundFile != old) Remove(old);
        }

        // Keep a private copy so moving or deleting the original cannot break an alarm.
        string Import(Settings s, string old)
        {
            if (String.IsNullOrEmpty(s.SoundFile) || s.SoundFile == old) return null;
            string copy = Path.Combine(folder, "sound-" + Guid.NewGuid().ToString("N") + Path.GetExtension(s.SoundFile));
            try
            {
                File.Copy(s.SoundFile, copy);
                File.SetAttributes(copy, FileAttributes.Normal);
            }
            catch { Remove(copy); throw; }
            s.SoundFile = copy;
            return copy;
        }
        void Remove(string sound)
        {
            // Only delete copies made by Import.
            if (String.IsNullOrEmpty(sound) || Path.GetDirectoryName(sound) != folder ||
                !Path.GetFileName(sound).StartsWith("sound-", StringComparison.Ordinal)) return;
            try { File.Delete(sound); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        public void Preview(Settings s)
        {
            if (Ringing.Count != 0) throw new InvalidOperationException("Dismiss the ringing alarm before testing.");
            Play(s, true);
        }
        void Play(Settings s, bool preview)
        {
            int token = ++generation;
            audioWarning = "";
            audio.Play(s.Endpoint, s.Fallback, s.Tone, s.SoundFile, preview, warning => Post(() => {
                if (token != generation || warning == audioWarning) return;
                audioWarning = warning;
                if (warning != "") tray.ShowBalloonTip(4000, "Ring Alarm", warning, ToolTipIcon.Warning);
                Refresh();
            }));
        }
        void StopAudio() { generation++; audio.Stop(); audioWarning = ""; }
        public void StopPreview() { if (currentRoute == null) StopAudio(); }
        public void Dispose()
        {
            disposed = true;
            SystemEvents.TimeChanged -= OnTimeChanged;
            SystemEvents.PowerModeChanged -= OnPower;
            SystemEvents.SessionSwitch -= OnSession;
            clock.Dispose();
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Dispose();
            pipe.Dispose();
            audio.Dispose();
            alert.Dispose();
            main.Dispose();
            Icon.Dispose();
        }
    }
}
