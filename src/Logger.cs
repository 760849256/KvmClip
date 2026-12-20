using System;
using System.IO;
using System.Text;

namespace KvmClip
{
    public static class Logger
    {
        private static readonly object SyncRoot = new object();
        private static string _logPath;
        private const long MaxLogBytes = 2 * 1024 * 1024;

        public static string LogPath
        {
            get
            {
                lock (SyncRoot)
                {
                    if (string.IsNullOrEmpty(_logPath))
                    {
                        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                        _logPath = Path.Combine(appData, "KvmClip", "kvmclip.log");
                    }
                    return _logPath;
                }
            }
        }

        public static void Init(string customLogPath)
        {
            lock (SyncRoot)
            {
                _logPath = customLogPath;
                EnsureDir();
            }
        }

        public static void Info(string message)
        {
            Write("INFO", message);
        }

        public static void Warn(string message)
        {
            Write("WARN", message);
        }

        public static void Error(string message, Exception ex = null)
        {
            if (ex != null)
                Write("ERROR", message + " | " + ex.GetType().Name + ": " + ex.Message);
            else
                Write("ERROR", message);
        }

        private static void Write(string level, string message)
        {
            try
            {
                lock (SyncRoot)
                {
                    string path = LogPath;
                    EnsureDir();
                    RotateIfNeeded(path);
                    string line = string.Format("{0:yyyy-MM-dd HH:mm:ss.fff} [{1}] {2}{3}",
                        DateTime.Now, level, message, Environment.NewLine);
                    File.AppendAllText(path, line, Encoding.UTF8);
                }
            }
            catch
            {
                // Logging must never crash the tray app.
            }
        }

        private static void EnsureDir()
        {
            string dir = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        private static void RotateIfNeeded(string path)
        {
            FileInfo info = new FileInfo(path);
            if (info.Exists && info.Length > MaxLogBytes)
            {
                string old = path + ".old";
                if (File.Exists(old))
                    File.Delete(old);
                File.Move(path, old);
            }
        }
    }
}
