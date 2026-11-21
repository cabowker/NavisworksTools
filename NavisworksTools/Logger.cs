using System;
using System.IO;

namespace NavisworksClashGrouping
{
    internal static class Logger
    {
        private static readonly string LogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NavisworksTools", "debug.log");

        static Logger()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        }

        public static void Info(string message) => Write("INFO ", message);
        public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

        private static void Write(string level, string message, Exception? ex = null)
        {
            try
            {
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
                if (ex != null)
                {
                    line += Environment.NewLine + FormatException(ex);
                }

                File.AppendAllText(LogPath, line + Environment.NewLine);
            }
            catch
            {
                /* never crash because of logging */
            }
        }

        private static string FormatException(Exception ex)
        {
            var sb = new System.Text.StringBuilder();
            var current = ex;
            int depth = 0;
            while (current != null)
            {
                sb.AppendLine(depth == 0
                    ? $"Exception: {current.GetType().FullName}: {current.Message}"
                    : $"  ---> InnerException[{depth}]: {current.GetType().FullName}: {current.Message}");
                sb.AppendLine(current.StackTrace);
                current = current.InnerException;
                depth++;
            }

            return sb.ToString();
        }

        public static string LogFilePath => LogPath;
    }
}