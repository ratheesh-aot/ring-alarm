using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace RingAlarm
{
    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RingAlarm");
            try
            {
                bool first;
                using (var mutex = new Mutex(true, @"Local\" + PipeName.Value, out first))
                {
                    if (!first)
                    {
                        if (!PipeHost.ShowExisting()) MessageBox.Show("Ring Alarm is already starting. Use the tray icon to open it.");
                        return 0;
                    }
                    Directory.CreateDirectory(folder);
                    using (var file = new FileStream(Path.Combine(folder,"session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                    using (var app = new Controller(folder, Array.IndexOf(args, "--tray") >= 0))
                        Application.Run();
                    mutex.ReleaseMutex();
                }
                return 0;
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message + "\n\nCheck your alarm data in " + folder, "Ring Alarm could not run", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
    }
}
