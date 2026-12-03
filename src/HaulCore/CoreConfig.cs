using System;
using System.IO;

namespace HaulCore
{
    /// <summary>
    /// Settings the app using HaulCore fills in at startup (HaulDeck, 2nd|Seat...), so the
    /// shared code writes to that app's own folders and log.
    /// </summary>
    public static class CoreConfig
    {
        /// <summary>Folder name under %AppData% / %LocalAppData%, e.g. "HaulDeck".</summary>
        public static string AppFolderName { get; set; } = "HaulCore";

        /// <summary>Sent to web servers when downloading (SCS's tools), e.g. "HaulDeck/0.9.0".</summary>
        public static string UserAgent { get; set; } = "HaulCore/1.0";

        /// <summary>Where the app writes its log. Default: nowhere.</summary>
        public static Action<string> Log { get; set; } = _ => { };

        /// <summary>%AppData%\&lt;AppFolderName&gt;, created if missing.</summary>
        public static string DataDir
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppFolderName);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }
    }
}
