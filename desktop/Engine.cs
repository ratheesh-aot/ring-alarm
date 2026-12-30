using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace RingAlarm
{
    internal static partial class Engine
    {
#if NATIVE_BLOOD
        [DllImport("ring.dll", CallingConvention=CallingConvention.Cdecl)]
        static extern int ring_day(int mask, int weekday, int skip);
        [DllImport("ring.dll", CallingConvention=CallingConvention.Cdecl)]
        static extern int ring_step(int active, long due, long now);
        [DllImport("ring.dll", CallingConvention=CallingConvention.Cdecl)]
        static extern long ring_deadline(long now);
#endif

        public static int Step(bool active, long due, long now)
        {
            return ring_step(active ? 1 : 0, due, now);
        }

        public static long Deadline(long now) { return ring_deadline(now); }
        public static long Now { get { return DateTime.UtcNow.Ticks / 10000; } }
        public static DateTime Local(long ticks) { return new DateTime(ticks * 10000, DateTimeKind.Utc).ToLocalTime(); }

        public static long Resolve(DateTime local)
        {
            var zone = TimeZoneInfo.Local;
            var wall = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            while (zone.IsInvalidTime(wall)) wall = wall.AddMinutes(1);
            var offset = zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall);
            return new DateTimeOffset(wall, offset).UtcTicks / 10000;
        }

        public static long Next(Entry e, long now)
        {
            if (e.Mask == 0) return e.Once;
            var date = Local(now).Date;
            int weekday = ((int)date.DayOfWeek + 6) % 7 + 1;
            int delta = ring_day(e.Mask, weekday, 0);
            long due = Resolve(date.AddDays(delta).AddMinutes(e.Minute));
            if (delta == 0 && (due <= now || date.Ticks == e.LastDate))
                due = Resolve(date.AddDays(ring_day(e.Mask, weekday, 1)).AddMinutes(e.Minute));
            return due;
        }
    }

    internal sealed class Entry
    {
        public string Id, Label, State;
        public bool Agent, Enabled;
        public int Mask, Minute;
        public long Once, Due, Ends, LastDate;
        public Alarm View()
        {
            return new Alarm {
                Id = Id, Label = Label, FromAgent = Agent, Enabled = Enabled,
                Days = Enumerable.Range(1,7).Where(i => (Mask & (1 << (i-1))) != 0).ToArray(),
                Time = TimeSpan.FromMinutes(Minute), Once = Mask == 0 ? Engine.Local(Once) : DateTime.Today,
                State = State, Next = Enabled ? Engine.Local(Due) : (DateTime?)null
            };
        }

        public static Entry Make(Alarm a, long now)
        {
            var label = (a.Label ?? "").Trim();
            if (label.Length > 120 || label.Any(char.IsControl)) throw new ArgumentException("Enter a label of up to 120 characters without line breaks.");
            var e = new Entry { Id = a.Id ?? Guid.NewGuid().ToString("N"), Agent = a.FromAgent,
                Label = label, Enabled = a.Enabled, State = a.Enabled ? "scheduled" : "disabled" };
            foreach (int d in a.Days ?? new int[0])
            {
                if (d < 1 || d > 7) throw new ArgumentException("Select a valid weekday.");
                e.Mask |= 1 << (d-1);
            }
            if (e.Mask == 0)
                e.Once = a.Once.Kind == DateTimeKind.Utc ? a.Once.Ticks / 10000 : Engine.Resolve(a.Once);
            else
            {
                if (a.Time.TotalMinutes < 0 || a.Time.TotalMinutes >= 1440) throw new ArgumentException("Invalid time.");
                e.Minute = (int)a.Time.TotalMinutes;
            }
            e.Due = Engine.Next(e, now);
            if (e.Enabled && e.Due <= now) throw new ArgumentException("Choose a future time for this alarm.");
            return e;
        }

        public void Finish(long now, string reason)
        {
            Ends = 0;
            Enabled = Mask != 0;
            State = Enabled && reason != "missed" ? "scheduled" : reason;
            if (Enabled) Due = Engine.Next(this, now);
        }

        public bool Advance(long now)
        {
            if (!Enabled) return false;
            bool active = State == "ringing";
            // After a long absence the most recent selected day may still be within grace.
            if (!active && Mask != 0 && State != "snoozed" && now - Due > 600000)
            {
                var recent = Engine.Next(this, now - 600001);
                if (recent <= now && recent > Due) Due = recent;
            }
            switch (Engine.Step(active, active ? Ends : Due, now))
            {
                case 1:
                    if (State != "snoozed") LastDate = Engine.Local(Due).Date.Ticks;
                    State = "ringing";
                    Ends = Engine.Deadline(now);
                    return true;
                case 2:
                    Finish(now, "missed");
                    return true;
                default: return false;
            }
        }
    }

    internal sealed class Receipt
    {
        public long Until;
        public string Input, Response;
    }

    internal sealed class Snapshot
    {
        public int Version = 1;
        public string Zone = TimeZoneInfo.Local.Id;
        public Settings Options = new Settings();
        public List<Entry> Entries = new List<Entry>();
        public Dictionary<string, Receipt> Receipts = new Dictionary<string, Receipt>();
    }

    internal sealed class Store
    {
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16777216 };
        readonly string path;
        public string Notice = "";
        public Store(string directory)
        {
            Directory.CreateDirectory(directory);
            path = Path.Combine(directory, "state.json");
        }
        public Snapshot Copy(Snapshot s) { return json.Deserialize<Snapshot>(json.Serialize(s)); }
        Snapshot Read(string file)
        {
            string text = File.ReadAllText(file);
            var obj = json.Deserialize<Dictionary<string,object>>(text);
            if (obj == null || !obj.ContainsKey("Version") || !obj.ContainsKey("Entries") || !obj.ContainsKey("Options"))
                throw new InvalidDataException("Invalid alarm file.");
            if (!object.Equals(obj["Version"], 1)) throw new NotSupportedException("Unsupported alarm data version. Check for a newer Ring Alarm.");
            var s = json.Deserialize<Snapshot>(text);
            if (s.Options == null || s.Entries == null || s.Receipts == null ||
                s.Entries.Any(e => e == null || string.IsNullOrEmpty(e.Id) || e.Mask < 0 || e.Mask > 127 || e.Due < 1 || e.Due > DateTime.MaxValue.Ticks / 10000))
                throw new InvalidDataException("Invalid alarm data.");
            return s;
        }
        public Snapshot Load()
        {
            if (!File.Exists(path) && !File.Exists(path + ".bak")) return new Snapshot();
            try { return Read(path); }
            catch (NotSupportedException) { throw; }
            catch (Exception)
            {
                var s = Read(path + ".bak");
                if (File.Exists(path)) File.Move(path, path + ".damaged-" + DateTime.UtcNow.Ticks);
                Save(s);
                Notice = "Restored the previous backup. Check your alarm times.";
                return s;
            }
        }
        public void Save(Snapshot s)
        {
            string temp = path + ".tmp";
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json.Serialize(s));
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes, 0, bytes.Length);
                file.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
            else File.Move(temp, path);
        }
    }
}
