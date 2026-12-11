using System;
using System.IO;

namespace WinGovernor.Services
{
    /// <summary>Keeps the last crash on this PC until the next launch can offer to report it. Nothing here is sent.</summary>
    internal static class PendingCrash
    {
        private static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinGovernor", "last-crash.txt");

        public static void Save(string details, string? path = null) => File.WriteAllText(path ?? DefaultPath, details);

        public static string? Read(string? path = null)
        {
            try { return File.ReadAllText(path ?? DefaultPath) is { } s && !string.IsNullOrWhiteSpace(s) ? s : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        public static void Clear(string? path = null)
        {
            try { File.Delete(path ?? DefaultPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
