using System;
using System.Collections.Generic;
using System.Drawing;

namespace RingAlarm
{
    internal sealed class Alarm
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public bool FromAgent { get; set; }
        public bool Enabled { get; set; }
        public DateTime Once { get; set; }
        public TimeSpan Time { get; set; }
        public int[] Days { get; set; }
        public DateTime? Next { get; set; }
        public string State { get; set; }
    }

    internal sealed class Settings
    {
        public bool Startup { get; set; }
        public bool Visual { get; set; }
        public bool Sound { get; set; }
        public bool Fallback { get; set; }
        public bool Ai { get; set; }
        public string Endpoint { get; set; }
        public string EndpointName { get; set; }
        public string Tone { get; set; }
        public string SoundFile { get; set; }
        public string SoundName { get; set; }
        public Settings() { Visual = Sound = Ai = true; Endpoint = EndpointName = Tone = SoundFile = SoundName = ""; }
    }

    internal interface IController
    {
        List<Alarm> Alarms { get; }
        List<Alarm> Ringing { get; }
        Settings Options { get; }
        string Warning { get; }
        string LastConnection { get; }
        string McpPath { get; }
        Dictionary<string,string> Devices { get; }
        Icon Icon { get; }
        DateTime? PreviewNext(Alarm a);
        void Save(Alarm a);
        void Delete(string id);
        void SetEnabled(string id, bool enabled);
        void SaveSettings(Settings s);
        void Preview(Settings s);
        void StopPreview();
        void Snooze(string id);
        void Dismiss(string id);
    }
}
