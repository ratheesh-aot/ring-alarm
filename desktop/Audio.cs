using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace RingAlarm
{
    // Each playback owns its WASAPI stream on one background thread. The UI
    // never waits for a driver to start, stop, or recover after a disconnect.
    internal sealed class AlarmAudio : IDisposable
    {
        private int generation;

        public static Dictionary<string, string> Devices()
        {
            var devices = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IDeviceEnumerator enumerator = null;
            IDeviceCollection collection = null;
            try
            {
                enumerator = (IDeviceEnumerator)new MMDeviceEnumerator();
                enumerator.EnumAudioEndpoints(0, 1, out collection); // render, active
                int count;
                collection.GetCount(out count);
                for (int i = 0; i < count; ++i)
                {
                    IDevice device = null;
                    IProperties properties = null;
                    try
                    {
                        collection.Item(i, out device);
                        string id;
                        device.GetId(out id);
                        device.OpenPropertyStore(0, out properties);
                        string name = ReadName(properties, "a45c254e-df1c-4efd-8020-67d146a850e0", 14);
                        if (String.IsNullOrWhiteSpace(name))
                        {
                            string port = ReadName(properties, "a45c254e-df1c-4efd-8020-67d146a850e0", 2);
                            string adapter = ReadName(properties, "026e516e-b814-414b-83cd-856d6fef4822", 2);
                            name = String.IsNullOrEmpty(adapter) ? port : port + " (" + adapter + ")";
                        }
                        devices[id] = String.IsNullOrWhiteSpace(name) ? id : name;
                    }
                    catch (COMException) { /* Endpoint vanished during enumeration. */ }
                    finally { Release(properties); Release(device); }
                }
            }
            catch (COMException) { /* No audio service. Visual alerts remain available. */ }
            finally { Release(collection); Release(enumerator); }
            return devices;
        }

        private static string ReadName(IProperties properties, string format, int key)
        {
            var property = new PropertyKey { Format = new Guid(format), Key = key };
            Variant value;
            properties.GetValue(ref property, out value);
            try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null; }
            finally { PropVariantClear(ref value); }
        }

        public void Stop() { Interlocked.Increment(ref generation); }
        public void Dispose() { Stop(); }

        public void Play(string endpointId, bool fallback, bool preview, Action<string> warning)
        {
            int ticket = Interlocked.Increment(ref generation);
            Thread worker = new Thread(delegate()
            {
                var clock = Stopwatch.StartNew();
                Func<bool> active = () => Volatile.Read(ref generation) == ticket &&
                    (!preview || clock.ElapsedMilliseconds < 2000);
                string previous = null;
                Action<string> report = message =>
                {
                    if (!active() || message == previous || warning == null) return;
                    previous = message;
                    try { warning(message); }
                    catch (InvalidOperationException) { /* Window has closed. */ }
                };
                while (active())
                {
                    try { Render(endpointId, fallback, active, report); }
                    catch (Exception ex)
                    {
                        report("Cannot play alarm. Check the selected output (" +
                            ex.HResult.ToString("X8") + ").");
                        Thread.Sleep(500);
                    }
                }
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        // Always resolve the saved ID first. A new default must never take
        // over a pinned route unless fallback was explicitly enabled.
        private static IDevice Resolve(IDeviceEnumerator enumerator, string id,
            bool fallback, out bool redirected)
        {
            redirected = false;
            if (!String.IsNullOrEmpty(id))
            {
                IDevice selected = null;
                try
                {
                    enumerator.GetDevice(id, out selected);
                    int state;
                    selected.GetState(out state);
                    if (state == 1) return selected;
                }
                catch (COMException) { }
                catch (System.IO.FileNotFoundException) { }
                Release(selected);
                if (!fallback) return null;
                redirected = true;
            }
            IDevice current;
            enumerator.GetDefaultAudioEndpoint(0, 1, out current); // eRender, eMultimedia
            return current;
        }

        private static void Render(string id, bool fallback, Func<bool> active, Action<string> report)
        {
            IDeviceEnumerator enumerator = null;
            IDevice device = null;
            IAudioClient client = null;
            IRenderClient renderer = null;
            IEndpointVolume volume = null;
            ISessionVolume session = null;
            bool started = false;
            try
            {
                enumerator = (IDeviceEnumerator)new MMDeviceEnumerator();
                bool redirected;
                device = Resolve(enumerator, id, fallback, out redirected);
                if (device == null)
                {
                    report("Selected speakers unavailable. Reconnect them or change the alarm output.");
                    Thread.Sleep(500);
                    return;
                }
                string opened;
                device.GetId(out opened);
                object result;
                Guid iid = typeof(IAudioClient).GUID;
                device.Activate(ref iid, 23, IntPtr.Zero, out result);
                client = (IAudioClient)result;

                // Shared mode, automatic PCM conversion to the device mix format.
                var format = new WaveFormat { Tag = 1, Channels = 2, Rate = Rate,
                    BytesPerSecond = Rate * 4, BlockAlign = 4, Bits = 16 };
                client.Initialize(0, 0x80000000u, 1500000L, 0, ref format, IntPtr.Zero);
                iid = typeof(IRenderClient).GUID;
                client.GetService(ref iid, out result);
                renderer = (IRenderClient)result;
                iid = typeof(IEndpointVolume).GUID;
                device.Activate(ref iid, 23, IntPtr.Zero, out result);
                volume = (IEndpointVolume)result;
                iid = typeof(ISessionVolume).GUID;
                client.GetService(ref iid, out result);
                session = (ISessionVolume)result;

                int capacity;
                client.GetBufferSize(out capacity);
                short[] samples = new short[capacity * 2];
                int cursor = 0;
                var check = new Stopwatch();
                while (active())
                {
                    if (!started || check.ElapsedMilliseconds >= 500)
                    {
                        if (started)
                        {
                            bool nowRedirected;
                            var latest = Resolve(enumerator, id, fallback, out nowRedirected);
                            if (latest == null) return;
                            string current;
                            try { latest.GetId(out current); }
                            finally { Release(latest); }
                            if (current != opened || nowRedirected != redirected) return;
                        }
                        int mute, appMute;
                        float level, appLevel;
                        volume.GetMute(out mute);
                        volume.GetMasterVolumeLevelScalar(out level);
                        session.GetMute(out appMute);
                        session.GetMasterVolume(out appLevel);
                        string status = redirected ? "Speakers unavailable. Using Windows default. " : "";
                        if (mute != 0 || appMute != 0 || level <= 0 || appLevel <= 0)
                            status += "Alarm audio is muted or at zero volume.";
                        report(status.Trim());
                        check.Restart();
                    }
                    int padding;
                    client.GetCurrentPadding(out padding);
                    int frames = capacity - padding;
                    if (frames > 0)
                    {
                        for (int i = 0; i < frames; ++i)
                        {
                            samples[2 * i] = samples[2 * i + 1] = Pulse[cursor++];
                            if (cursor == Pulse.Length) cursor = 0;
                        }
                        IntPtr destination;
                        renderer.GetBuffer(frames, out destination);
                        Marshal.Copy(samples, 0, destination, frames * 2);
                        renderer.ReleaseBuffer(frames, 0);
                        if (!started && active()) { client.Start(); started = true; }
                    }
                    Thread.Sleep(15);
                }
            }
            finally
            {
                // Releasing the client also stops an invalidated stream.
                try { if (started) client.Stop(); }
                finally
                {
                    Release(session); Release(volume); Release(renderer);
                    Release(client); Release(device); Release(enumerator);
                }
            }
        }

        private const int Rate = 48000;
        private static readonly short[] Pulse = MakePulse();

        // Two short beeps with a gentle attack and release, then a pause.
        private static short[] MakePulse()
        {
            short[] wave = new short[Rate * 3 / 2];
            for (int i = 0; i < Rate / 4; ++i)
            {
                double t = (double)i / Rate;
                double envelope = Math.Min(1, Math.Min(t, .25 - t) / .015);
                wave[i] = wave[i + Rate * 2 / 5] =
                    (short)(9500 * envelope * Math.Sin(2 * Math.PI * 880 * t));
            }
            return wave;
        }

        private static void Release(object value)
        {
            if (value != null) Marshal.ReleaseComObject(value);
        }

        // COM vtable slots follow mmdeviceapi.h, audioclient.h and endpointvolume.h.
        // Unused methods keep their positions and are never invoked.
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormat
        {
            public ushort Tag, Channels;
            public int Rate, BytesPerSecond;
            public ushort BlockAlign, Bits, Extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey { public Guid Format; public int Key; }
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct Variant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Pointer;
        }
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref Variant value);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, int states, out IDeviceCollection collection);
            void GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
        }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceCollection
        {
            void GetCount(out int count);
            void Item(int index, out IDevice device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            void Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
            void OpenPropertyStore(int mode, out IProperties properties);
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            void GetState(out int state);
        }
        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IProperties
        {
            void GetCount(); void GetAt();
            void GetValue(ref PropertyKey key, out Variant value);
        }
        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            void Initialize(int mode, uint flags, long duration, long period, ref WaveFormat format, IntPtr session);
            void GetBufferSize(out int size);
            void GetStreamLatency();
            void GetCurrentPadding(out int frames);
            void IsFormatSupported(); void GetMixFormat(); void GetDevicePeriod();
            void Start(); void Stop(); void Reset(); void SetEventHandle();
            void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }
        [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IRenderClient
        {
            void GetBuffer(int frames, out IntPtr buffer);
            void ReleaseBuffer(int frames, int flags);
        }
        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEndpointVolume
        {
            void RegisterControlChangeNotify(); void UnregisterControlChangeNotify();
            void GetChannelCount(); void SetMasterVolumeLevel(); void SetMasterVolumeLevelScalar();
            void GetMasterVolumeLevel();
            void GetMasterVolumeLevelScalar(out float level);
            void SetChannelVolumeLevel(); void SetChannelVolumeLevelScalar();
            void GetChannelVolumeLevel(); void GetChannelVolumeLevelScalar(); void SetMute();
            void GetMute(out int muted);
        }
        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionVolume
        {
            void SetMasterVolume(); void GetMasterVolume(out float level);
            void SetMute(); void GetMute(out int muted);
        }
    }
}
