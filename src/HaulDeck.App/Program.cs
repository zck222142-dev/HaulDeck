using System;
using System.Threading;
using System.Windows;

namespace HaulDeck
{
    public static class Program
    {
        private static Mutex _singleInstance;

        [STAThread]
        public static int Main(string[] args)
        {
            // Shared map code (HaulCore) writes into HaulDeck's own folders and log.
            HaulCore.CoreConfig.AppFolderName = "HaulDeck";
            HaulCore.CoreConfig.UserAgent = "HaulDeck/" + AppInfo.Version.ToString(3);
            HaulCore.CoreConfig.Log = Log.Write;

            if (Array.Exists(args, a => a == "--uninstall"))
            {
                var answer = MessageBox.Show("Remove HaulDeck from this PC?\n\n(The game plugin inside your game folder can be deleted by hand: bin\\win_x64\\plugins\\hauldeck.dll)",
                    "HaulDeck", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Yes) Services.SelfInstaller.Uninstall();
                return 0;
            }

            // Only one HaulDeck per PC (both would fight over the same ports).
            _singleInstance = new Mutex(true, @"Local\HaulDeck.SingleInstance", out bool isNew);
            if (!isNew)
            {
                MessageBox.Show("HaulDeck is already running.", "HaulDeck", MessageBoxButton.OK, MessageBoxImage.Information);
                return 0;
            }

            Services.KeepAwake.Start();

            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (_, e) =>
            {
                Log.Write("Unhandled: " + e.Exception);
                MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message, "HaulDeck", MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };

            var window = new MainWindow();
            if (Array.Exists(args, a => a == "--minimized"))
                window.WindowState = WindowState.Minimized;
            return app.Run(window);
        }
    }
}
