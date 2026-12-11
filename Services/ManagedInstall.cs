using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace WinGovernor.Services
{
    internal static class ManagedInstall
    {
        private const string Administrators = "S-1-5-32-544";
        private const string LocalSystem = "S-1-5-18";
        private const string TrustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

        private const int ModificationRights =
            (int)(FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes |
            FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership) |
            0x40000000 | 0x10000000; // GENERIC_WRITE and GENERIC_ALL

        public static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        public static string DirectoryPath => Path.Combine(ProgramFiles, "WinGovernor");
        public static string ExecutablePath => Path.Combine(DirectoryPath, "WinGovernor.exe");

        public static bool IsManagedExecutable(string? path) =>
            !string.IsNullOrEmpty(ProgramFiles) && string.Equals(path, ExecutablePath, StringComparison.OrdinalIgnoreCase);

        public static bool IsProtectedExecutable(string? path)
        {
            if (!IsManagedExecutable(path)) return false;

            try
            {
                var programFiles = new DirectoryInfo(ProgramFiles);
                var installDirectory = new DirectoryInfo(DirectoryPath);
                var executable = new FileInfo(ExecutablePath);
                return IsRegular(programFiles) && IsProtected(programFiles.GetAccessControl()) &&
                    IsRegular(installDirectory) && IsProtected(installDirectory.GetAccessControl()) &&
                    IsRegular(executable) && IsProtected(executable.GetAccessControl());
            }
            catch (SystemException)
            {
                return false;
            }
        }

        // A replacement file can receive a different owner from the installer or updater token.
        // Carry the protected executable's ACL and owner over before it becomes the task target.
        public static void ProtectStagedExecutable(string path)
        {
            var staged = new FileInfo(path);
            if (!IsRegular(staged)) throw new IOException("The staged update is not a regular file.");

            const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner;
            var currentSecurity = new FileInfo(ExecutablePath).GetAccessControl(sections);
            if (!IsProtected(currentSecurity)) throw new UnauthorizedAccessException("WinGovernor's install permissions are unsafe.");

            var stagedSecurity = new FileSecurity();
            stagedSecurity.SetSecurityDescriptorBinaryForm(currentSecurity.GetSecurityDescriptorBinaryForm(), sections);
            staged.SetAccessControl(stagedSecurity);
            if (!IsProtected(staged.GetAccessControl()))
                throw new UnauthorizedAccessException("The staged update could not be protected.");
        }

        private static bool IsRegular(FileSystemInfo entry) =>
            entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) == 0;

        private static bool IsTrustedWriter(string? sid) =>
            sid is Administrators or LocalSystem or TrustedInstaller;

        private static bool IsProtected(FileSystemSecurity security)
        {
            if (!IsTrustedWriter(security.GetOwner(typeof(SecurityIdentifier))?.Value)) return false;

            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Allow &&
                    (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0 &&
                    ((int)rule.FileSystemRights & ModificationRights) != 0 &&
                    !IsTrustedWriter(rule.IdentityReference.Value))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
