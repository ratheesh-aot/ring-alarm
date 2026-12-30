using System.Diagnostics;
using System.Security.Principal;

namespace RingAlarm
{
    internal static class PipeName
    {
        public static string Value
        {
            get
            {
#if CHECK
                return "RingAlarm.test." + System.Environment.GetEnvironmentVariable("RING_TEST_ID");
#else
                using (var user = WindowsIdentity.GetCurrent())
                using (var process = Process.GetCurrentProcess())
                    return "RingAlarm.v1." + user.User.Value + "." + process.SessionId;
#endif
            }
        }
    }
}
