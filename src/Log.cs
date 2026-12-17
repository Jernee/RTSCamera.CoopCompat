using System;
using System.Collections.Concurrent;
using System.IO;

namespace RTSCamera.CoopCompat
{
    /// <summary>
    /// File logger. Bannerlord's own logging is noisy and Coop turns MBDebug logging on, so a
    /// dedicated file is the only way to see what this module decided.
    /// </summary>
    internal static class Log
    {
        private static readonly object Gate = new object();
        private static string _path;
        private static bool _failed;

        public static string Path_
        {
            get
            {
                if (_path != null) return _path;
                try
                {
                    string dir = System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                        "Mount and Blade II Bannerlord", "Configs");
                    Directory.CreateDirectory(dir);
                    _path = System.IO.Path.Combine(dir, "RTSCamera.CoopCompat.log");
                }
                catch
                {
                    _path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RTSCamera.CoopCompat.log");
                }
                return _path;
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

        public static void Error(string message)
        {
            Write("ERROR", message);
        }

        public static void Once(string key, string message)
        {
            if (!Settings.LoggedOnce.TryAdd(key, 0)) return;
            Info(message);
        }

        private static void Write(string level, string message)
        {
            if (_failed) return;
            try
            {
                lock (Gate)
                {
                    string path = Path_;
                    if (File.Exists(path) && new FileInfo(path).Length > 4 * 1024 * 1024)
                        File.WriteAllText(path, string.Empty);
                    File.AppendAllText(path,
                        string.Format("{0:yyyy-MM-dd HH:mm:ss.fff} [{1}] {2}{3}",
                            DateTime.Now, level, message, Environment.NewLine));
                }
            }
            catch
            {
                _failed = true; // never throw out of a Harmony patch because of logging
            }
        }
    }
}
