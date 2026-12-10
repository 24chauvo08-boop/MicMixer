using System;
using System.Threading;
using System.Windows;

namespace MicMixer
{
    internal static class Program
    {
        private const string MutexName = "Global\\MicMixer_SingleInstance_Mutex_v1";
        private const string ShowEventName = "Global\\MicMixer_ShowWindow_Event_v1";

        [STAThread]
        public static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    try
                    {
                        using (var ev = EventWaitHandle.OpenExisting(ShowEventName))
                            ev.Set();
                    }
                    catch { }
                    return;
                }

                EventWaitHandle showEvent = null;
                try { showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName); }
                catch { }

                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;

                var win = new MainWindow();
                app.MainWindow = win;

                if (showEvent != null)
                {
                    var waiter = new Thread(() =>
                    {
                        try
                        {
                            while (showEvent.WaitOne())
                            {
                                win.RestoreFromTray();
                            }
                        }
                        catch { }
                    })
                    { IsBackground = true };
                    waiter.Start();
                }

                app.Run(win);

                if (showEvent != null)
                {
                    try { showEvent.Dispose(); } catch { }
                }
            }
        }
    }
}
