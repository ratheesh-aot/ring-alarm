using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace RingAlarm
{
    // Every clip is 48 kHz, 16-bit, interleaved stereo and plays in a loop.
    internal static class Sounds
    {
        public const string Custom = "custom";
        public const string Filter = "Audio files|*.mp3;*.wav;*.m4a;*.aac;*.wma;*.flac|All files|*.*";
        public const int Rate = 48000;
        const int MaxSamples = Rate * 2 * 300; // An alert never rings longer than five minutes.
        const long MaxBytes = 100L * 1024 * 1024;

        // The empty ID is the original beep, so older settings keep their sound.
        public static readonly KeyValuePair<string,string>[] BuiltIn = {
            new KeyValuePair<string,string>("", "Classic beep"),
            new KeyValuePair<string,string>("digital", "Digital"),
            new KeyValuePair<string,string>("chime", "Chime"),
            new KeyValuePair<string,string>("bell", "Bell"),
            new KeyValuePair<string,string>("gentle", "Gentle rise")
        };

        // A damaged or missing custom file must never leave an alarm silent.
        public static short[] Load(string tone, string file, Func<bool> active, out string notice)
        {
            notice = "";
            if (tone != Custom) return Make(tone);
            try { return Decode(file, active); }
            catch (Exception)
            {
                notice = "Custom sound unavailable. Using Classic beep. ";
                return Make("");
            }
        }

        // Media Foundation runs in the multithreaded apartment, away from the UI thread.
        public static void Check(string file)
        {
            if (new FileInfo(file).Length > MaxBytes)
                throw new InvalidDataException("Choose a sound file smaller than 100 MB.");
            short[] clip;
            try { clip = Task.Run(() => Decode(file, () => true)).Result; }
            catch (AggregateException)
            {
                throw new InvalidDataException("Windows cannot play this file. Choose another file, such as an MP3 or WAV.");
            }
            if (!clip.Any(s => s > 300 || s < -300))
                throw new InvalidDataException("This file is silent. Choose another sound.");
        }

        static short[] Make(string tone)
        {
            double[] wave;
            switch (tone)
            {
                case "digital":
                    wave = new double[Rate];
                    for (int i = 0; i < 4; i++)
                    {
                        Note(wave, i * .13, .08, 1000, 1, 0);
                        Note(wave, i * .13, .08, 3000, .3, 0);
                    }
                    break;
                case "chime":
                    wave = new double[Rate * 3];
                    double[] chime = { 783.99, 659.26, 523.25 };
                    for (int i = 0; i < chime.Length; i++)
                    {
                        Note(wave, i * .45, 1.6, chime[i], 1, 3);
                        Note(wave, i * .45, 1.6, chime[i] * 2, .3, 5);
                    }
                    break;
                case "bell":
                    wave = new double[Rate * 5 / 2];
                    double[] partials = { 1, 2, 2.4, 3, 4.5 };
                    for (int i = 0; i < partials.Length; i++)
                        Note(wave, 0, 2.4, 587.33 * partials[i], 1.0 / (i + 1), 1.5 + i);
                    break;
                case "gentle":
                    wave = new double[Rate * 3];
                    double[] rise = { 392, 493.88, 587.33, 783.99 };
                    for (int i = 0; i < rise.Length; i++)
                        Note(wave, i * .35, 1.4, rise[i], .5 + i * .15, 2.5);
                    break;
                default:
                    wave = new double[Rate * 3 / 2];
                    Note(wave, 0, .25, 880, 1, 0);
                    Note(wave, .4, .25, 880, 1, 0);
                    break;
            }
            double peak = wave.Max(s => Math.Abs(s));
            var clip = new short[wave.Length * 2];
            for (int i = 0; i < wave.Length; i++)
                clip[2 * i] = clip[2 * i + 1] = (short)(9500 * wave[i] / peak);
            return clip;
        }

        // Mix one sine note with a soft attack and release into the clip.
        static void Note(double[] wave, double start, double length, double pitch, double gain, double decay)
        {
            int offset = (int)(start * Rate);
            for (int i = 0; i < (int)(length * Rate); i++)
            {
                double t = (double)i / Rate;
                double envelope = Math.Min(1, Math.Min(t, length - t) / .015) * Math.Exp(-decay * t);
                wave[offset + i] += gain * envelope * Math.Sin(2 * Math.PI * pitch * t);
            }
        }

        internal static short[] Decode(string file, Func<bool> active)
        {
            if (!File.Exists(file)) throw new FileNotFoundException("Sound file not found.");
            ISourceReader reader = null;
            IAttributes type = null;
            bool started = false;
            try
            {
                MFStartup(0x20070, 1);
                started = true;
                MFCreateSourceReaderFromURL(Path.GetFullPath(file), IntPtr.Zero, out reader);
                MFCreateMediaType(out type);
                // Windows adds the decoder and resampler needed for this format.
                SetGuid(type, "48eba18e-f8c9-4687-bf11-0a74c9f96a8f", "73647561-0000-0010-8000-00aa00389b71"); // audio
                SetGuid(type, "f7e34c9a-42e8-4714-b74b-cb29d72c35e5", "00000001-0000-0010-8000-00aa00389b71"); // PCM
                SetNumber(type, "5faeeae7-0290-4c31-9e8a-c534f68d9dba", Rate);
                SetNumber(type, "37e48bf5-645e-4c5b-89de-ada9e29b696a", 2);
                SetNumber(type, "f2deb57f-40fa-4764-aa33-ed4f2d1ff669", 16);
                SetNumber(type, "322de230-9eeb-43bd-ab7a-ff412251541d", 4); // block alignment
                SetNumber(type, "1aab75c8-cfef-451c-ab95-ac034b8e1731", Rate * 4); // bytes per second
                reader.SetStreamSelection(AllStreams, false);
                reader.SetStreamSelection(FirstAudio, true);
                reader.SetCurrentMediaType(FirstAudio, IntPtr.Zero, type);

                var parts = new List<short[]>();
                int total = 0;
                while (active() && total < MaxSamples)
                {
                    int index, flags;
                    long time;
                    ISample sample;
                    reader.ReadSample(FirstAudio, 0, out index, out flags, out time, out sample);
                    if (sample != null)
                    {
                        try
                        {
                            var part = Read(sample);
                            parts.Add(part);
                            total += part.Length;
                        }
                        finally { Marshal.ReleaseComObject(sample); }
                    }
                    if ((flags & 1) != 0) throw new InvalidDataException("The sound file is damaged.");
                    if ((flags & 2) != 0) break; // end of stream
                }
                if (total == 0 && active()) throw new InvalidDataException("The sound file is empty.");
                var clip = new short[total];
                int at = 0;
                foreach (var part in parts) { part.CopyTo(clip, at); at += part.Length; }
                return clip;
            }
            finally
            {
                if (type != null) Marshal.ReleaseComObject(type);
                if (reader != null) Marshal.ReleaseComObject(reader);
                if (started) MFShutdown();
            }
        }

        static short[] Read(ISample sample)
        {
            IMediaBuffer buffer;
            sample.ConvertToContiguousBuffer(out buffer);
            try
            {
                IntPtr data;
                int max, length;
                buffer.Lock(out data, out max, out length);
                try
                {
                    var part = new short[length / 4 * 2]; // whole stereo frames
                    Marshal.Copy(data, part, 0, part.Length);
                    return part;
                }
                finally { buffer.Unlock(); }
            }
            finally { Marshal.ReleaseComObject(buffer); }
        }

        static void SetGuid(IAttributes type, string key, string value)
        {
            Guid k = new Guid(key), v = new Guid(value);
            type.SetGUID(ref k, ref v);
        }
        static void SetNumber(IAttributes type, string key, int value)
        {
            var k = new Guid(key);
            type.SetUINT32(ref k, value);
        }

        const int AllStreams = -2, FirstAudio = -3;
        [DllImport("mfplat.dll", PreserveSig = false)] static extern void MFStartup(int version, int flags);
        [DllImport("mfplat.dll")] static extern int MFShutdown();
        [DllImport("mfplat.dll", PreserveSig = false)] static extern void MFCreateMediaType(out IAttributes type);
        [DllImport("mfreadwrite.dll", PreserveSig = false)]
        static extern void MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url,
            IntPtr attributes, out ISourceReader reader);

        // COM vtable slots follow mfobjects.h and mfreadwrite.h.
        // Unused methods keep their positions and are never invoked.
        [ComImport, Guid("2CD2D921-C447-44A7-A13C-4ADABFC247E3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAttributes
        {
            void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32();
            void GetUINT64(); void GetDouble(); void GetGUID(); void GetStringLength(); void GetString();
            void GetAllocatedString(); void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown();
            void SetItem(); void DeleteItem(); void DeleteAllItems();
            void SetUINT32(ref Guid key, int value);
            void SetUINT64(); void SetDouble();
            void SetGUID(ref Guid key, ref Guid value);
        }
        [ComImport, Guid("70AE66F2-C809-4E4F-8915-BDCB406B7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISourceReader
        {
            void GetStreamSelection();
            void SetStreamSelection(int stream, [MarshalAs(UnmanagedType.Bool)] bool selected);
            void GetNativeMediaType(); void GetCurrentMediaType();
            void SetCurrentMediaType(int stream, IntPtr reserved, IAttributes type);
            void SetCurrentPosition();
            void ReadSample(int stream, int control, out int index, out int flags, out long time, out ISample sample);
        }
        [ComImport, Guid("C40A00F2-B93A-4D80-AE8C-5A1C634F58E4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISample
        {
            // IMFAttributes, 30 slots.
            void A1(); void A2(); void A3(); void A4(); void A5(); void A6(); void A7(); void A8(); void A9(); void A10();
            void A11(); void A12(); void A13(); void A14(); void A15(); void A16(); void A17(); void A18(); void A19(); void A20();
            void A21(); void A22(); void A23(); void A24(); void A25(); void A26(); void A27(); void A28(); void A29(); void A30();
            void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime(); void SetSampleTime();
            void GetSampleDuration(); void SetSampleDuration(); void GetBufferCount(); void GetBufferByIndex();
            void ConvertToContiguousBuffer(out IMediaBuffer buffer);
        }
        [ComImport, Guid("045FA593-8799-42B8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMediaBuffer
        {
            void Lock(out IntPtr data, out int max, out int length);
            void Unlock();
        }
    }
}
