using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace RingAlarm
{
    // Lay out in 96-DPI units. Small work areas can scroll rather than losing actions.
    internal class AlarmForm : Form
    {
        protected readonly IController app;
        protected readonly Panel body = new Panel();
        protected readonly int width;
        protected static readonly bool HC = SystemInformation.HighContrast;
        protected static readonly Color Paper = HC ? SystemColors.Window : Color.FromArgb(244, 247, 246);
        protected static readonly Color Card = HC ? SystemColors.Window : Color.White;
        protected static readonly Color Ink = HC ? SystemColors.WindowText : Color.FromArgb(22, 42, 49);
        protected static readonly Color Soft = HC ? Ink : Color.FromArgb(74, 99, 105);
        protected static readonly Color Teal = HC ? SystemColors.Highlight : Color.FromArgb(0, 109, 98);
        protected static readonly Color OnTeal = HC ? SystemColors.HighlightText : Color.White;
        protected static readonly Color Tint = HC ? Card : Color.FromArgb(218, 240, 235);
        protected static readonly Color Rust = HC ? Ink : Color.FromArgb(161, 49, 36);
        readonly Dictionary<int, Font> fonts = new Dictionary<int, Font>();
        readonly float scale;

        protected AlarmForm(IController owner, string title, int w, int h)
        {
            app = owner;
            Icon = app.Icon;
            Text = title;
            width = w;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96;
            AutoScaleMode = AutoScaleMode.None;
            Font = Face(10);
            BackColor = Paper;
            ForeColor = Ink;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            AutoScroll = true;
            body.Size = new Size(U(w), U(h));
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(area.Width - U(20), U(w) +
                (U(h + 60) > area.Height ? SystemInformation.VerticalScrollBarWidth : 0)),
                Math.Min(area.Height - U(60), U(h)));
            Controls.Add(body);
        }

        protected int U(int n) { return (int)Math.Round(n * scale); }
        protected Font Face(int size, bool bold = false)
        {
            Font font;
            int key = bold ? -size : size;
            if (!fonts.TryGetValue(key, out font))
                fonts.Add(key, font = new Font(bold ? "Segoe UI Semibold" : "Segoe UI", size));
            return font;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { foreach (var font in fonts.Values) font.Dispose(); fonts.Clear(); }
        }

        protected T Put<T>(T c, int x, int y, int w, int h, Control parent = null) where T : Control
        {
            c.SetBounds(U(x), U(y), U(w), U(h));
            (parent ?? body).Controls.Add(c);
            return c;
        }

        protected Label Caption(string text, int x, int y, int w, int h, int size = 10,
            bool strong = false, Color? color = null, Control parent = null)
        {
            return Put(new Label { Text = text, Font = Face(size, strong), UseMnemonic = false,
                ForeColor = color ?? Ink, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.Transparent }, x, y, w, h, parent);
        }

        protected Button ActionButton(string text, int x, int y, int w, int h, Action click,
            bool primary = false, Control parent = null)
        {
            var b = Put(new Button { Text = text, FlatStyle = FlatStyle.Flat, Font = Face(10, true),
                BackColor = primary ? Teal : Card, ForeColor = primary ? OnTeal : Ink,
                Cursor = Cursors.Hand }, x, y, w, h, parent);
            b.FlatAppearance.BorderSize = HC ? 1 : 0;
            if (!HC) b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(0, 84, 78) : Tint;
            b.Click += delegate { Try(click); };
            return b;
        }

        protected bool Try(Action action)
        {
            try { action(); return true; }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Ring Alarm",
                MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
        }

        protected static string NameOf(Alarm a)
        {
            return String.IsNullOrWhiteSpace(a.Label) ? "Alarm" : a.Label;
        }

        protected static string When(DateTime date)
        {
            if (date.Date == DateTime.Today) return "Today";
            if (date.Date == DateTime.Today.AddDays(1)) return "Tomorrow";
            return date.ToString(date.Year == DateTime.Today.Year ? "ddd, MMM d" : "d");
        }

        protected static bool Weekly(Alarm a) { return a.Days != null && a.Days.Length != 0; }
        protected static string Pattern(Alarm a)
        {
            if (!Weekly(a)) return "Once";
            if (a.Days.Length == 7) return "Daily";
            if (a.Days.SequenceEqual(new[] { 1, 2, 3, 4, 5 })) return "Weekdays";
            if (a.Days.SequenceEqual(new[] { 6, 7 })) return "Weekends";
            return String.Join(", ", a.Days.Select(d =>
                CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)(d % 7))));
        }

        protected static string Output(Settings options)
        {
            if (!options.Sound) return "On-screen alerts only";
            return String.IsNullOrEmpty(options.Endpoint) ? "Windows default" :
                String.IsNullOrEmpty(options.EndpointName) ? "Selected speakers" : options.EndpointName;
        }

        protected bool ConfirmChange(Alarm a)
        {
            var current = app.Alarms.FirstOrDefault(item => item.Id == a.Id);
            return current == null || (current.State != "ringing" && current.State != "snoozed") ||
                MessageBox.Show(this, "Changing this alarm will stop the active alert. Continue?", "Ring Alarm",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        }
    }

    internal sealed class MainWindow : AlarmForm
    {
        readonly Panel list;
        readonly Label heading, details, output, warning;
        readonly Button preview;
        readonly Timer ticker = new Timer { Interval = 10000 };
        readonly Timer stop = new Timer { Interval = AlarmAudio.PreviewTime + 100 };

        public MainWindow(IController controller) : base(controller, "Ring Alarm", 660, 538)
        {
            var header = Put(new Panel { BackColor = HC ? Teal : Color.FromArgb(20, 56, 64) },
                0, 0, width, 142);
            if (!HC) header.Paint += DrawDawn;
            var light = HC ? OnTeal : Color.FromArgb(167, 231, 213);
            Caption("R I N G   A L A R M", 22, 14, 190, 25, 9, true, light, header);
            heading = Caption("", 19, 39, 428, 54, 24, true, OnTeal, header);
            details = Caption("", 22, 94, 418, 27, 11, false, light, header);
            Caption("Alarms", 21, 159, 230, 38, 16, true);
            ActionButton("+  Add alarm", width - 148, 159, 124, 38, AddAlarm, true);
            ActionButton("Settings", width - 252, 159, 94, 38, ShowSettings);
            list = Put(new Panel { AutoScroll = true }, 24, 212, width - 48, 260);
            output = Caption("", 22, 482, 482, 43, 10, false, Soft);
            warning = Caption("", 22, 482, 482, 43, 10, true, Rust);
            preview = ActionButton("Test sound", width - 140, 484, 116, 38, delegate {
                if (stop.Enabled) EndPreview();
                else
                {
                    app.Preview(app.Options);
                    preview.Text = "Stop sound";
                    stop.Start();
                }
            });
            stop.Tick += delegate { EndPreview(); };
            ticker.Tick += delegate { UpdateSummary(); };
            VisibleChanged += delegate {
                if (Disposing) return;
                ticker.Enabled = Visible;
                if (Visible) RefreshData();
                else if (stop.Enabled) EndPreview();
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            };
        }

        void EndPreview()
        {
            stop.Stop();
            preview.Text = "Test sound";
            app.StopPreview();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { ticker.Dispose(); stop.Dispose(); }
            base.Dispose(disposing);
        }

        // A small illustration stays aligned to the right edge at any scaling factor.
        void DrawDawn(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(((Panel)sender).Width / 660f, ((Panel)sender).Height / 142f);
            using (var sun = new SolidBrush(Color.FromArgb(255, 192, 122)))
            using (var mist = new Pen(Color.FromArgb(44, 104, 108), 1.3f))
            using (var hill = new SolidBrush(Color.FromArgb(36, 112, 113)))
            using (var near = new SolidBrush(Color.FromArgb(26, 83, 88)))
            {
                for (int r = 54; r < 110; r += 17) g.DrawEllipse(mist, 564-r, 91-r, 2*r, 2*r);
                g.FillEllipse(sun, 524, 51, 80, 80);
                using (var path = new GraphicsPath())
                {
                    path.AddBezier(419, 144, 517, 139, 600, 48, 661, 69);
                    path.AddLine(661, 69, 661, 144);
                    g.FillPath(hill, path);
                    path.Reset();
                    path.AddBezier(362, 144, 491, 135, 471, 53, 663, 141);
                    path.AddLine(663, 141, 663, 145);
                    g.FillPath(near, path);
                }
            }
        }

        void UpdateSummary()
        {
            var next = app.Alarms.Where(a => a.Enabled && a.Next.HasValue).OrderBy(a => a.Next).FirstOrDefault();
            var ring = app.Ringing.FirstOrDefault();
            if (ring != null)
            {
                heading.Text = "Ringing now";
                details.Text = NameOf(ring);
            }
            else if (next != null)
            {
                var time = next.Next.Value;
                var remaining = TimeSpan.FromMinutes(Math.Ceiling((time - DateTime.Now).TotalMinutes));
                string distance = remaining.TotalMinutes <= 0 ? "due now" : "in " +
                    (remaining.Days > 0 ? remaining.Days + "d " : "") +
                    (remaining.Hours > 0 ? remaining.Hours + "h " : "") + remaining.Minutes + "m";
                heading.Text = remaining.Days > 30 ? "Next alarm on " + time.ToShortDateString() : "Next alarm " + distance;
                details.Text = When(time) + " at " + time.ToShortTimeString() + "   ·   " + NameOf(next);
            }
            else
            {
                heading.Text = app.Alarms.Count == 0 ? "No alarms yet" : "No upcoming alarms";
                details.Text = "Set an alarm here or ask your AI agent.";
            }
        }

        public void RefreshData()
        {
            if (IsDisposed || !Visible) return;
            UpdateSummary();
            warning.Text = app.Warning ?? "";
            warning.Visible = warning.Text.Length != 0;
            output.Visible = !warning.Visible;
            output.Text = (app.Options.Sound ? "Sound   /   " : "") + Output(app.Options);
            preview.Enabled = app.Options.Sound && app.Ringing.Count == 0;
            int offset = -list.AutoScrollPosition.Y;
            list.SuspendLayout();
            list.AutoScrollPosition = Point.Empty;
            while (list.Controls.Count > 0) list.Controls[0].Dispose();
            var rows = app.Alarms.OrderByDescending(a => a.State == "ringing")
                .ThenBy(a => a.Enabled ? a.Next ?? DateTime.MaxValue : DateTime.MaxValue).ToList();
            if (rows.Count == 0)
            {
                var empty = Put(new Panel { BackColor = Card }, 0, 0, 612, 258, list);
                Caption("Your first alarm", 24, 22, 550, 34, 15, true, Ink, empty);
                Caption("Choose a time and a label, then pick a day or a weekly routine.",
                    24, 60, 560, 34, 11, false, Soft, empty);
                Caption("Close to tray", 24, 116, 180, 28, 11, true, Ink, empty);
                Caption("Alarms keep running while your PC is awake.", 184, 116, 408, 28, 10, false, Soft, empty);
                Caption("Use speakers", 24, 157, 180, 28, 11, true, Ink, empty);
                Caption("Choose and test your speakers in Settings.", 184, 157, 408, 28, 10, false, Soft, empty);
                Caption("Connect an agent", 24, 198, 180, 28, 11, true, Ink, empty);
                Caption("Copy the local MCP command from Settings.", 184, 198, 408, 28, 10, false, Soft, empty);
            }
            for (int i = 0; i < rows.Count; i++) AddRow(rows[i], i, rows.Count > 3 ? 590 : 612);
            list.ResumeLayout(true);
            list.AutoScrollPosition = new Point(0, offset);
        }

        void AddRow(Alarm a, int index, int w)
        {
            var row = Put(new Panel { BackColor = Card }, 0, 89 * index, w, 81, list);
            DateTime at = Weekly(a) ? DateTime.Today + a.Time : a.Once;
            string status = a.State == "snoozed" && a.Next.HasValue ?
                "Snoozed to " + a.Next.Value.ToShortTimeString() : a.State == "ringing" ? "Ringing" :
                a.State == "missed" ? "Missed" : a.Next.HasValue && a.Enabled ? When(a.Next.Value) :
                a.State == "dismissed" ? "Dismissed" : "Off";
            Caption(at.ToShortTimeString(), 14, 14, 153, 50, 18, true, a.Enabled ? Ink : Soft, row);
            Caption((a.FromAgent ? "AI   ·   " : "") + NameOf(a), 170, 10, w - 320, 30, 12, true, Ink, row);
            Caption(status + "  ·  " + Pattern(a),
                170, 40, w - 320, 30, 9, false, Soft, row);
            var edit = ActionButton("Edit", w - 143, 21, 56, 38, () => Edit(a), false, row);
            edit.AccessibleName = "Edit " + NameOf(a);
            var toggle = ActionButton(a.Enabled ? "On" : "Off", w - 76, 21, 60, 38, delegate {
                if (ConfirmChange(a)) app.SetEnabled(a.Id, !a.Enabled);
            }, a.Enabled, row);
            if (!a.Enabled) toggle.BackColor = Paper;
            toggle.AccessibleName = (a.Enabled ? "Disable " : "Enable ") + NameOf(a);
        }

        void Edit(Alarm a)
        {
            using (var editor = new AlarmEditor(app, a)) editor.ShowDialog(this);
        }
        public void AddAlarm() { Edit(null); }
        public void ShowSettings()
        {
            if (stop.Enabled) EndPreview();
            using (var settings = new SettingsWindow(app)) settings.ShowDialog(this);
        }
    }

    internal sealed class AlarmEditor : AlarmForm
    {
        readonly Alarm original;
        readonly DateTimePicker time, date;
        readonly CheckBox[] days = new CheckBox[7];
        readonly ComboBox repeat;
        readonly Label summary;
        readonly TextBox label;
        readonly Button save;
        bool autoDate;

        public AlarmEditor(IController controller, Alarm alarm)
            : base(controller, alarm == null ? "Add alarm" : "Edit alarm", 460, 432)
        {
            original = alarm;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            Caption(Text, 20, 15, 410, 38, 18, true);
            var now = DateTime.Now.AddMinutes(5);
            bool weekly = alarm != null && Weekly(alarm);
            DateTime initial = alarm == null ? now : weekly ? DateTime.Today + alarm.Time : alarm.Once;
            autoDate = alarm == null || weekly;
            Caption("Time", 20, 63, 168, 27, 10, true);
            time = Put(new DateTimePicker { ShowUpDown = true, Font = Face(16, true),
                Format = DateTimePickerFormat.Custom, CustomFormat = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern,
                Value = initial }, 22, 94, 176, 44);
            Caption("Repeat", 215, 63, 206, 27, 10, true);
            repeat = Put(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                Font = Face(12) }, 218, 99, 220, 36);
            repeat.Items.AddRange(new object[] { "Once", "Every day", "Selected days" });
            repeat.SelectedIndex = weekly ? (alarm.Days.Length == 7 ? 1 : 2) : 0;
            date = Put(new DateTimePicker { Value = initial, Font = Face(11),
                Format = DateTimePickerFormat.Long }, 22, 154, 416, 39);
            for (int i = 0; i < 7; i++)
            {
                days[i] = Put(new CheckBox {
                    Text = CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((i+1)%7)),
                    TextAlign = ContentAlignment.MiddleCenter, Appearance = Appearance.Button,
                    FlatStyle = FlatStyle.Flat, Checked = weekly && alarm.Days.Contains(i+1),
                    Cursor = Cursors.Hand }, 22 + 60*i, 148, 56, 40);
                days[i].FlatAppearance.CheckedBackColor = Teal;
                days[i].CheckedChanged += delegate { UpdatePreview(); };
            }
            Caption("Label (optional)", 20, 205, 300, 25, 10, true);
            label = Put(new TextBox { Font = Face(12), MaxLength = 120,
                Text = alarm == null ? "" : alarm.Label }, 22, 235, 416, 34);
            summary = Caption("", 20, 276, 420, 60, 11, true, Teal);
            if (alarm != null)
                ActionButton("Delete", 22, 369, 88, 40, Remove).ForeColor = Rust;
            CancelButton = ActionButton("Cancel", 228, 369, 94, 40, Close);
            AcceptButton = save = ActionButton("Save", 332, 369, 106, 40, SaveAlarm, true);
            date.ValueChanged += delegate { autoDate = false; UpdatePreview(); };
            time.ValueChanged += delegate { UpdatePreview(); };
            repeat.SelectedIndexChanged += delegate { UpdatePreview(); };
            UpdatePreview();
        }

        Alarm Draft()
        {
            var pattern = repeat.SelectedIndex;
            var t = new TimeSpan(time.Value.Hour, time.Value.Minute, 0);
            if (autoDate && pattern == 0)
            {
                var target = DateTime.Today + t;
                if (target <= DateTime.Now) target = target.AddDays(1);
                if (date.Value.Date != target.Date) { date.Value = target; autoDate = true; }
            }
            var selected = Enumerable.Range(1, 7).Where(i =>
                pattern == 1 || (pattern == 2 && days[i-1].Checked)).ToArray();
            if (pattern == 2 && selected.Length == 0) throw new Exception("Select at least one day.");
            return new Alarm { Id = original == null ? null : original.Id, Label = label.Text.Trim(),
                Enabled = true, FromAgent = original != null && original.FromAgent, Time = t,
                Days = selected, Once = date.Value.Date + t };
        }

        void UpdatePreview()
        {
            date.Visible = repeat.SelectedIndex == 0;
            foreach (var d in days)
            {
                d.Visible = repeat.SelectedIndex != 0;
                d.Enabled = repeat.SelectedIndex == 2;
                d.BackColor = d.Checked || !d.Enabled ? Teal : Card;
                d.ForeColor = d.Checked || !d.Enabled ? OnTeal : Ink;
            }
            try
            {
                var next = app.PreviewNext(Draft());
                if (!next.HasValue || next.Value <= DateTime.Now) throw new Exception("Choose a future time.");
                summary.Text = "Next ring   ·   " + next.Value.ToString("f");
                summary.ForeColor = Teal;
                save.Enabled = true;
            }
            catch (Exception e)
            {
                summary.Text = e.Message;
                summary.ForeColor = Rust;
                save.Enabled = false;
            }
        }

        void SaveAlarm()
        {
            UpdatePreview();
            if (!save.Enabled) return;
            if (original != null && !ConfirmChange(original)) return;
            app.Save(Draft());
            Close();
        }

        void Remove()
        {
            if (MessageBox.Show(this, "Delete “" + NameOf(original) + "” and stop any active alert?",
                "Delete alarm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                != DialogResult.Yes) return;
            app.Delete(original.Id);
            Close();
        }
    }

    internal sealed class SettingsWindow : AlarmForm
    {
        readonly CheckBox startup, visual, sound, fallback, ai;
        readonly ComboBox device, tone;
        readonly List<string> ids = new List<string>();
        readonly Button test, browse;
        string soundFile, soundName;
        readonly Timer timer = new Timer { Interval = AlarmAudio.PreviewTime + 100 };
        readonly Label note;
        CheckBox Option(string text, bool value, int y)
        {
            return Put(new CheckBox { Text = text, Checked = value, Cursor = Cursors.Hand }, 24, y, 458, 29);
        }

        public SettingsWindow(IController controller) : base(controller, "Settings", 510, 642)
        {
            var options = app.Options;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            Caption("Settings", 20, 10, 454, 40, 18, true);
            startup = Option("Start in the system tray when I sign in", options.Startup, 53);
            Caption("Alerts", 21, 90, 400, 28, 12, true, Teal);
            visual = Option("Show an on-screen alert", options.Visual, 120);
            sound = Option("Play a sound", options.Sound, 150);
            Caption("Sound", 21, 182, 336, 22, 9, false, Soft);
            tone = Put(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                DropDownWidth = U(470), AccessibleName = "Alarm sound" }, 24, 206, 336, 32);
            foreach (var item in Sounds.BuiltIn) tone.Items.Add(item.Value);
            soundFile = options.SoundFile ?? "";
            soundName = options.SoundName ?? "";
            if (soundFile != "") tone.Items.Add("Custom · " + soundName);
            tone.SelectedIndex = options.Tone == Sounds.Custom && soundFile != "" ? Sounds.BuiltIn.Length :
                Math.Max(0, Array.FindIndex(Sounds.BuiltIn, item => item.Key == options.Tone));
            browse = ActionButton("Browse…", 370, 200, 116, 36, Browse);
            Caption("Play through", 21, 244, 336, 22, 9, false, Soft);
            device = Put(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                DropDownWidth = U(470) }, 24, 268, 336, 32);
            ids.Add("");
            device.Items.Add("Windows default");
            try
            {
                foreach (var pair in app.Devices)
                {
                    if (String.IsNullOrEmpty(pair.Key)) continue;
                    ids.Add(pair.Key);
                    device.Items.Add(pair.Value);
                }
            }
            catch (Exception e) { MessageBox.Show(this, e.Message, "Audio devices"); }
            if (!String.IsNullOrEmpty(options.Endpoint) && !ids.Contains(options.Endpoint))
            {
                ids.Add(options.Endpoint);
                device.Items.Add("Unavailable · " + options.EndpointName);
            }
            device.SelectedIndex = Math.Max(0, ids.IndexOf(options.Endpoint));
            device.AccessibleName = "Sound output";
            test = ActionButton("Test sound", 370, 262, 116, 36, TestSound);
            timer.Tick += delegate { EndPreview(); };
            fallback = Option("Use Windows default if the selected output is unavailable", options.Fallback, 307);
            Caption("Windows default may play through headphones. Choose your speakers and test with headphones connected.",
                21, 336, 467, 47, 10, false, Soft);
            Caption("Local AI access", 21, 394, 460, 28, 12, true, Teal);
            ai = Option("Allow local agents to create and read alarms via MCP", options.Ai, 423);
            var command = Put(new TextBox { Text = "\"" + app.McpPath + "\"", ReadOnly = true,
                AccessibleName = "MCP server command" }, 24, 464, 336, 30);
            ActionButton("Copy", 370, 458, 116, 36, () => Clipboard.SetText(command.Text));
            Caption("Last connection   ·   " + (String.IsNullOrEmpty(app.LastConnection) ? "None" : app.LastConnection),
                21, 498, 469, 28, 9, false, Soft);
            note = Caption("", 21, 528, 469, 46, 9, true, Rust);
            CancelButton = ActionButton("Cancel", 275, 581, 95, 38, Close);
            AcceptButton = ActionButton("Save", 380, 581, 106, 38, Commit, true);
            device.SelectedIndexChanged += delegate { Sync(); };
            tone.SelectedIndexChanged += delegate { Sync(); };
            sound.CheckedChanged += delegate { Sync(); };
            visual.CheckedChanged += delegate { Sync(); };
            Sync();
        }

        void Sync()
        {
            if (timer.Enabled) EndPreview();
            device.Enabled = tone.Enabled = browse.Enabled = test.Enabled = sound.Checked;
            fallback.Enabled = sound.Checked && device.SelectedIndex != 0;
            note.Text = !sound.Checked && !visual.Checked ? "Enable at least one alert." : app.Warning;
        }

        string Tone()
        {
            return tone.SelectedIndex < Sounds.BuiltIn.Length ? Sounds.BuiltIn[tone.SelectedIndex].Key : Sounds.Custom;
        }

        void Browse()
        {
            using (var dialog = new OpenFileDialog { Title = "Choose an alarm sound", Filter = Sounds.Filter })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                UseWaitCursor = true;
                Cursor.Current = Cursors.WaitCursor;
                try { Sounds.Check(dialog.FileName); }
                finally { UseWaitCursor = false; Cursor.Current = Cursors.Default; }
                soundFile = dialog.FileName;
                soundName = System.IO.Path.GetFileName(dialog.FileName);
            }
            if (tone.Items.Count > Sounds.BuiltIn.Length) tone.Items.RemoveAt(Sounds.BuiltIn.Length);
            tone.Items.Add("Custom · " + soundName);
            tone.SelectedIndex = Sounds.BuiltIn.Length;
        }

        void TestSound()
        {
            if (timer.Enabled) { EndPreview(); return; }
            app.Preview(new Settings { Endpoint = ids[device.SelectedIndex], Tone = Tone(), SoundFile = soundFile });
            test.Text = "Stop sound";
            timer.Start();
        }

        void EndPreview()
        {
            timer.Stop();
            test.Text = "Test sound";
            note.Text = app.Warning;
            app.StopPreview();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (timer.Enabled) EndPreview();
            timer.Dispose();
            base.OnFormClosed(e);
        }

        void Commit()
        {
            if (!sound.Checked && !visual.Checked) { Sync(); return; }
            app.SaveSettings(new Settings {
                Startup = startup.Checked, Visual = visual.Checked, Sound = sound.Checked, Ai = ai.Checked,
                Tone = Tone(), SoundFile = soundFile, SoundName = soundName,
                Fallback = fallback.Enabled && fallback.Checked, Endpoint = ids[device.SelectedIndex],
                EndpointName = ids[device.SelectedIndex] == app.Options.Endpoint ?
                    app.Options.EndpointName : device.Text
            });
            Close();
        }
    }

    internal sealed class AlertWindow : AlarmForm
    {
        readonly Panel rows;
        readonly Label status;
        protected override bool ShowWithoutActivation { get { return true; } }

        public AlertWindow(IController controller) : base(controller, "Alarm", 470, 270)
        {
            TopMost = true;
            MinimizeBox = false;
            Caption("R I N G   A L A R M", 18, 10, 425, 26, 10, true, Teal);
            status = Caption("", 18, 36, 430, 43, 10, false, Soft);
            rows = Put(new Panel { AutoScroll = true }, 18, 84, 434, 172);
            FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (e.CloseReason != CloseReason.UserClosing) return;
                e.Cancel = true;
                // A scrolled alert may show a later occurrence. Close only the most visible row.
                var current = rows.Controls.Cast<Control>().OrderByDescending(row =>
                    Rectangle.Intersect(row.Bounds, rows.ClientRectangle).Height).FirstOrDefault();
                if (current != null) Try(() => app.Dismiss((string)current.Tag));
                else Hide();
            };
        }

        public void RefreshData()
        {
            if (IsDisposed) return;
            var alarms = app.Ringing;
            Text = alarms.Count < 2 ? "Alarm" : alarms.Count + " alarms ringing";
            status.ForeColor = String.IsNullOrEmpty(app.Warning) ? Soft : Rust;
            status.Text = String.IsNullOrEmpty(app.Warning) ? Output(app.Options) : app.Warning;
            if (IsHandleCreated && !Screen.AllScreens.Any(s => s.WorkingArea.Contains(Bounds)))
                CenterToScreen();
            int offset = -rows.AutoScrollPosition.Y;
            rows.SuspendLayout();
            rows.AutoScrollPosition = Point.Empty;
            while (rows.Controls.Count > 0) rows.Controls[0].Dispose();
            int n = 0;
            foreach (var a in alarms)
            {
                var row = Put(new Panel { BackColor = Card, Tag = a.Id }, 0, n++ * 172, alarms.Count == 1 ? 434 : 412, 163, rows);
                var due = a.Next ?? (Weekly(a) ? DateTime.Today + a.Time : a.Once);
                Caption(due.ToShortTimeString(), 14, 4, 375, 49, 23, true, Ink, row);
                Caption(NameOf(a), 16, 53, 375, 39, 14, true, Ink, row);
                ActionButton("Snooze 5 min", 18, 102, 177, 43, () => app.Snooze(a.Id), true, row);
                var dismiss = ActionButton("Dismiss", 207, 102, 185, 43, () => app.Dismiss(a.Id), false, row);
                dismiss.BackColor = Tint;
            }
            rows.ResumeLayout(true);
            rows.AutoScrollPosition = new Point(0, offset);
        }
    }
}
