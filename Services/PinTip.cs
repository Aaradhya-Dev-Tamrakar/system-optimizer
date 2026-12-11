using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace WinGovernor.Services
{
    /// <summary>Decides when to suggest pinning to the taskbar: once, the second time the installed app's window is opened.</summary>
    internal static class PinTip
    {
        private const string ValueName = "PinTip"; // 1 = opened once, 2 = nothing left to show

        private static string PinnedFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

        /// <summary>Call each time the window opens. True only for the opening that should show the tip.</summary>
        public static bool ShouldShow()
        {
            try
            {
                return ManagedInstall.IsManagedExecutable(Environment.ProcessPath) &&
                    ShouldShow(Registry.CurrentUser, @"Software\WinGovernor", PinnedFolder);
            }
            catch (Exception ex) // a tip must never stop the window from opening
            {
                Debug.WriteLine($"[PinTip] {ex.Message}");
                return false;
            }
        }

        internal static bool ShouldShow(RegistryKey root, string keyPath, string pinnedFolder)
        {
            using var key = root.CreateSubKey(keyPath);
            int state = key.GetValue(ValueName) as int? ?? 0;
            if (state >= 2) return false;

            // shortcut: finds the pin by its file name, so a renamed pin still gets the one tip.
            bool pinned = Directory.Exists(pinnedFolder) && Directory.EnumerateFiles(pinnedFolder, "WinGovernor*.lnk").Any();
            key.SetValue(ValueName, pinned ? 2 : state + 1, RegistryValueKind.DWord);
            return !pinned && state == 1;
        }
    }
}
