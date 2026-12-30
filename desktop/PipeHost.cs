using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace RingAlarm
{
    internal sealed class PipeHost : IDisposable
    {
        const int Capacity = 4;
        const int TokenLogonSid = 28;
        readonly Func<string,string> handle;
        readonly PipeSecurity security = new PipeSecurity();
        readonly HashSet<NamedPipeServerStream> streams = new HashSet<NamedPipeServerStream>();
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        volatile bool stopping;

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr data, int length, out int needed);

        static SecurityIdentifier CurrentLogon()
        {
            // TokenLogonSid returns TOKEN_GROUPS with one SID_AND_ATTRIBUTES entry.
            // WindowsIdentity.Groups omits the special logon group on .NET Framework.
            using (var identity = WindowsIdentity.GetCurrent())
            {
                int size;
                GetTokenInformation(identity.Token, TokenLogonSid, IntPtr.Zero, 0, out size);
                if (size <= 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                IntPtr data = Marshal.AllocHGlobal(size);
                try
                {
                    if (!GetTokenInformation(identity.Token, TokenLogonSid, data, size, out size))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    if (Marshal.ReadInt32(data) != 1) throw new UnauthorizedAccessException("Missing Windows logon SID.");
                    return new SecurityIdentifier(Marshal.ReadIntPtr(data, IntPtr.Size));
                }
                finally { Marshal.FreeHGlobal(data); }
            }
        }

        public PipeHost(Func<string,string> handle)
        {
            this.handle = handle;
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            security.AddAccessRule(new PipeAccessRule(CurrentLogon(), PipeAccessRights.FullControl, AccessControlType.Allow));
            // Multiple pre-created slots allow another agent or the launcher to
            // connect while the desktop is processing a slow request.
            try
            {
                for (int i = 0; i < Capacity; i++)
                {
                    var stream = Open();
                    Task.Run(() => Listen(stream));
                }
            }
            catch { Dispose(); throw; }
        }

        NamedPipeServerStream Open()
        {
            lock (streams)
            {
                if (stopping) return null;
                var pipe = new NamedPipeServerStream(PipeName.Value, PipeDirection.InOut, Capacity,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 8192, 8192, security);
                streams.Add(pipe);
                return pipe;
            }
        }

        static async Task<string> ReadLine(Stream stream)
        {
            byte[] bytes = new byte[65536];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int n = await stream.ReadAsync(bytes, offset, bytes.Length - offset).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException();
                int end = Array.IndexOf(bytes, (byte)10, offset, n);
                if (end >= 0) return Utf8.GetString(bytes, 0, end).TrimEnd('\r');
                offset += n;
            }
            return null;
        }

        async Task Listen(NamedPipeServerStream stream)
        {
            while (stream != null)
            {
                try
                {
                    await stream.WaitForConnectionAsync().ConfigureAwait(false);
                    var read = ReadLine(stream);
                    if (await Task.WhenAny(read, Task.Delay(3000)) == read && !stopping)
                    {
                        string line = await read;
                        string reply;
                        try
                        {
                            reply = line == null ? "{\"error\":\"TOO_LARGE\",\"message\":\"Request exceeds 64 KiB.\"}" : handle(line);
                        }
                        catch (Exception)
                        {
                            reply = "{\"error\":\"INTERNAL_ERROR\",\"message\":\"Could not process request.\"}";
                        }
                        var data = Utf8.GetBytes(reply + "\n");
                        var write = stream.WriteAsync(data, 0, data.Length);
                        if (await Task.WhenAny(write, Task.Delay(3000)) == write) await write;
                    }
                }
                catch (IOException) { }
                catch (DecoderFallbackException) { }
                catch (ObjectDisposedException) { }
                finally
                {
                    lock (streams)
                    {
                        streams.Remove(stream);
                        stream.Dispose();
                    }
                }
                stream = null;
                while (!stopping && stream == null)
                {
                    try { stream = Open(); }
                    catch (IOException) { }
                    if (stream == null && !stopping) await Task.Delay(250);
                }
            }
        }

        public static bool ShowExisting()
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", PipeName.Value, PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
                {
                    client.Connect(2500);
                    byte[] request = Utf8.GetBytes("{\"tool\":\"show\"}\n");
                    if (!client.WriteAsync(request, 0, request.Length).Wait(1500)) return false;
                    var reply = ReadLine(client);
                    return reply.Wait(2000) && !String.IsNullOrEmpty(reply.Result);
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (TimeoutException) { return false; }
            catch (AggregateException) { return false; }
        }

        public void Dispose()
        {
            stopping = true;
            lock (streams)
            {
                foreach (var stream in streams) stream.Dispose();
                streams.Clear();
            }
        }
    }
}
