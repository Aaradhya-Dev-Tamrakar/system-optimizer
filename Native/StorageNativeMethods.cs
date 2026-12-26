using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinGovernor.Native
{
    internal readonly record struct StorageDirectoryEntry(string Name, uint Attributes, long FileSize)
    {
        public bool IsDirectory => (Attributes & StorageNativeMethods.FILE_ATTRIBUTE_DIRECTORY) != 0;
    }

    internal sealed class PinnedDirectoryHandle : IDisposable
    {
        private readonly SafeFileHandle _handle;

        internal PinnedDirectoryHandle(SafeFileHandle handle, bool matchesRequestedPath)
        {
            _handle = handle;
            MatchesRequestedPath = matchesRequestedPath;
        }

        public bool MatchesRequestedPath { get; }

        public void Dispose() => _handle.Dispose();
    }

    internal sealed class WindowsJobObject : SafeHandleZeroOrMinusOneIsInvalid
    {
        public WindowsJobObject() : base(ownsHandle: true)
        {
            IntPtr handle = StorageNativeMethods.CreateJobObjectW(IntPtr.Zero, null);
            if (handle == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            SetHandle(handle);
            ConfigureKillOnClose();
        }

        private void ConfigureKillOnClose()
        {
            var info = new StorageNativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new StorageNativeMethods.JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = StorageNativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                }
            };

            int size = Marshal.SizeOf<StorageNativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, ptr, fDeleteOld: false);
                if (!StorageNativeMethods.SetInformationJobObject(
                    handle,
                    StorageNativeMethods.JobObjectExtendedLimitInformation,
                    ptr,
                    (uint)size))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        public bool TryAssignProcess(Process process)
        {
            if (IsInvalid || IsClosed) return false;
            try
            {
                return StorageNativeMethods.AssignProcessToJobObject(handle, process.Handle);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (Win32Exception)
            {
                return false;
            }
        }

        protected override bool ReleaseHandle() => StorageNativeMethods.CloseHandle(handle);
    }

    internal static class StorageNativeMethods
    {
        public const uint FILE_LIST_DIRECTORY = 0x00000001;
        public const uint FILE_SHARE_READ = 0x00000001;
        public const uint FILE_SHARE_WRITE = 0x00000002;
        public const uint OPEN_EXISTING = 3;
        public const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

        public const uint FILE_ATTRIBUTE_HIDDEN = 0x00000002;
        public const uint FILE_ATTRIBUTE_SYSTEM = 0x00000004;
        public const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
        public const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;
        public const uint FILE_ATTRIBUTE_OFFLINE = 0x00001000;
        public const uint FILE_ATTRIBUTE_ENCRYPTED = 0x00004000;
        public const uint FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x00040000;
        public const uint FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x00400000;
        public const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;

        public const int JobObjectExtendedLimitInformation = 9;
        public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

        private const int FindExInfoBasic = 1;
        private const int FindExSearchNameMatch = 0;
        private const int FIND_FIRST_EX_LARGE_FETCH = 2;
        private const int ERROR_NO_MORE_FILES = 18;
        private const uint VOLUME_NAME_DOS = 0x0;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct WIN32_FIND_DATAW
        {
            public uint dwFileAttributes;
            public NativeMethods.FILETIME ftCreationTime;
            public NativeMethods.FILETIME ftLastAccessTime;
            public NativeMethods.FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;

            public readonly long FileSize => ((long)nFileSizeHigh << 32) | nFileSizeLow;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetLongPathNameW(string lpszShortPath, StringBuilder lpszLongPath, uint cchBuffer);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            SafeFileHandle hFile,
            StringBuilder lpszFilePath,
            uint cchFilePath,
            uint dwFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetFileAttributesW(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFileExW(
            string lpFileName,
            int fInfoLevelId,
            out WIN32_FIND_DATAW lpFindFileData,
            int fSearchOp,
            IntPtr lpSearchFilter,
            int dwAdditionalFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATAW lpFindFileData);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FindClose(IntPtr hFindFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool SetInformationJobObject(
            IntPtr hJob,
            int jobObjectInfoClass,
            IntPtr lpJobObjectInfo,
            uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool CloseHandle(IntPtr hObject);

        public static string ExpandLongPath(string path)
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal))
                return path; // refused later; never touch the network

            var buffer = new StringBuilder(32768);
            uint length = GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
            return length > 0 && length < buffer.Capacity ? buffer.ToString() : path;
        }

        public static bool TryGetFileAttributes(string path, out uint attributes)
        {
            attributes = GetFileAttributesW(path);
            return attributes != INVALID_FILE_ATTRIBUTES;
        }

        public static PinnedDirectoryHandle PinDirectory(string path)
        {
            SafeFileHandle handle = CreateFileW(
                path,
                FILE_LIST_DIRECTORY,
                FILE_SHARE_READ | FILE_SHARE_WRITE, // deny FILE_SHARE_DELETE
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error);
            }

            try
            {
                var buffer = new StringBuilder(32768);
                uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, VOLUME_NAME_DOS);
                if (length == 0 || length >= buffer.Capacity)
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                string opened = StripExtendedPrefix(buffer.ToString());
                bool same = string.Equals(NormalizeForComparison(opened), NormalizeForComparison(path), StringComparison.OrdinalIgnoreCase);
                return new PinnedDirectoryHandle(handle, same);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        public static List<StorageDirectoryEntry> EnumerateDirectoryEntries(string directoryPath)
        {
            var entries = new List<StorageDirectoryEntry>();
            string pattern = directoryPath.EndsWith('\\') ? directoryPath + "*" : directoryPath + @"\*";
            IntPtr findHandle = FindFirstFileExW(
                pattern,
                FindExInfoBasic,
                out WIN32_FIND_DATAW data,
                FindExSearchNameMatch,
                IntPtr.Zero,
                FIND_FIRST_EX_LARGE_FETCH);

            if (findHandle == new IntPtr(-1))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == ERROR_NO_MORE_FILES) return entries;
                throw new Win32Exception(error);
            }

            try
            {
                do
                {
                    string name = data.cFileName;
                    if (name is "." or "..") continue;
                    entries.Add(new StorageDirectoryEntry(name, data.dwFileAttributes, data.FileSize));
                }
                while (FindNextFileW(findHandle, out data));

                int lastError = Marshal.GetLastWin32Error();
                if (lastError != 0 && lastError != ERROR_NO_MORE_FILES)
                    throw new Win32Exception(lastError);
            }
            finally
            {
                FindClose(findHandle);
            }

            return entries;
        }

        private static string StripExtendedPrefix(string path)
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                return path.Substring(4);
            return path;
        }

        private static string NormalizeForComparison(string path)
        {
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (root != null && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                return full;
            return full.TrimEnd('\\', '/');
        }
    }
}
