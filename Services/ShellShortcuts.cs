using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace WinGovernor.Services
{
    /// <summary>Manages the process AppUserModelID and Start Menu / pin shortcuts.</summary>
    internal static class ShellShortcuts
    {
        public const string AppId = "AaradhyaDT.WinGovernor";
        internal const string ShortcutName = "WinGovernor.lnk";
        private const int StgmRead = 0x00000000;
        private const int StgmReadWrite = 0x00000002;
        private const ushort VtLpwstr = 31;

        private static readonly PropertyKey AppUserModelIdKey = new(
            new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

        public static void SetProcessAppId()
        {
            try
            {
                SetCurrentProcessExplicitAppUserModelID(AppId);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellShortcuts] Could not set process AppUserModelID: {ex.Message}");
            }
        }

        public static void Repair()
        {
            if (ManagedInstall.IsProtectedExecutable(Environment.ProcessPath)) RepairInstalledShortcuts();
        }

        internal static void RepairInstalledShortcuts()
        {
            try
            {
                if (!ManagedInstall.IsProtectedExecutable(ManagedInstall.ExecutablePath)) return;

                string commonPrograms = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
                string userPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                string[] pinFolders =
                [
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")
                ];
                Repair(commonPrograms, userPrograms, pinFolders, ManagedInstall.ExecutablePath, ManagedInstall.LegacyExecutablePath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellShortcuts] Could not repair shortcuts: {ex.Message}");
            }
        }

        internal static void Repair(string commonPrograms, string userPrograms, IEnumerable<string> pinFolders,
            string exe, string? legacyExe = null)
        {
            string workingDir = Path.GetDirectoryName(exe)!;
            bool IsWinGovernorTarget(string? target) =>
                string.Equals(target, exe, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(legacyExe) && string.Equals(target, legacyExe, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(commonPrograms))
            {
                Directory.CreateDirectory(commonPrograms);
                string commonLnk = Path.Combine(commonPrograms, ShortcutName);
                if (!File.Exists(commonLnk) ||
                    !string.Equals(GetTarget(commonLnk), exe, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(GetAppId(commonLnk), AppId, StringComparison.Ordinal))
                {
                    CreateOrUpdate(commonLnk, exe, workingDir);
                }
            }

            if (!string.IsNullOrEmpty(userPrograms))
            {
                string userLnk = Path.Combine(userPrograms, ShortcutName);
                if (File.Exists(userLnk) &&
                    IsWinGovernorTarget(GetTarget(userLnk)))
                {
                    try { File.Delete(userLnk); }
                    catch (Exception ex) { Debug.WriteLine($"[ShellShortcuts] Could not remove user Start Menu shortcut: {ex.Message}"); }
                }
            }

            foreach (string folder in pinFolders)
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
                foreach (string lnk in Directory.EnumerateFiles(folder, "*.lnk"))
                {
                    try
                    {
                        string? target = GetTarget(lnk);
                        if (!IsWinGovernorTarget(target)) continue;
                        bool retarget = !string.Equals(target, exe, StringComparison.OrdinalIgnoreCase);
                        if (!retarget && string.Equals(GetAppId(lnk), AppId, StringComparison.Ordinal)) continue;
                        StampAppId(lnk, retarget ? exe : null);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[ShellShortcuts] Could not update pin {lnk}: {ex.Message}");
                    }
                }
            }
        }

        internal static void CreateOrUpdate(string lnkPath, string target, string workingDir)
        {
            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(target);
                link.SetWorkingDirectory(workingDir);
                SetAppIdProperty((IPropertyStore)link, AppId);
                ((IPersistFile)link).Save(lnkPath, true);
            }
            finally
            {
                Marshal.FinalReleaseComObject(link);
            }
        }

        internal static void StampAppId(string lnkPath, string? target = null)
        {
            var link = (IShellLinkW)new ShellLink();
            try
            {
                var file = (IPersistFile)link;
                file.Load(lnkPath, StgmReadWrite);
                if (target != null)
                {
                    link.SetPath(target);
                    link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
                }
                SetAppIdProperty((IPropertyStore)link, AppId);
                file.Save(lnkPath, true);
            }
            finally
            {
                Marshal.FinalReleaseComObject(link);
            }
        }

        internal static string? GetTarget(string lnkPath)
        {
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)link).Load(lnkPath, StgmRead);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                return sb.ToString();
            }
            catch
            {
                return null;
            }
            finally
            {
                Marshal.FinalReleaseComObject(link);
            }
        }

        internal static string? GetAppId(string lnkPath)
        {
            var link = (IShellLinkW)new ShellLink();
            var pv = default(PropVariant);
            try
            {
                ((IPersistFile)link).Load(lnkPath, StgmRead);
                var key = AppUserModelIdKey;
                ((IPropertyStore)link).GetValue(ref key, out pv);
                return pv.vt == VtLpwstr && pv.ptr != IntPtr.Zero
                    ? Marshal.PtrToStringUni(pv.ptr)
                    : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                PropVariantClear(ref pv);
                if (link != null) Marshal.FinalReleaseComObject(link);
            }
        }

        private static void SetAppIdProperty(IPropertyStore store, string appId)
        {
            var key = AppUserModelIdKey;
            var pv = new PropVariant
            {
                vt = VtLpwstr,
                ptr = Marshal.StringToCoTaskMemUni(appId)
            };
            try
            {
                store.SetValue(ref key, ref pv);
                store.Commit();
            }
            finally
            {
                PropVariantClear(ref pv);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SetCurrentProcessExplicitAppUserModelID(string appId);

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant pvar);

        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out ushort pwHotkey);
            void SetHotkey(ushort wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        private interface IPropertyStore
        {
            void GetCount(out uint cProps);
            void GetAt(uint iProp, out PropertyKey pkey);
            void GetValue(ref PropertyKey key, out PropVariant pv);
            void SetValue(ref PropertyKey key, ref PropVariant pv);
            void Commit();
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PropertyKey
        {
            public Guid fmtid;
            public uint pid;

            public PropertyKey(Guid fmtid, uint pid)
            {
                this.fmtid = fmtid;
                this.pid = pid;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PropVariant
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public IntPtr ptr;
            public IntPtr ptr2;
        }
    }
}
