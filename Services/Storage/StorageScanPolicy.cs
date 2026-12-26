using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using WinGovernor.Native;

namespace WinGovernor.Services.Storage
{
    public static class StorageScanPolicy
    {
        public const uint BlockedAttributesMask =
            StorageNativeMethods.FILE_ATTRIBUTE_HIDDEN |
            StorageNativeMethods.FILE_ATTRIBUTE_SYSTEM |
            StorageNativeMethods.FILE_ATTRIBUTE_REPARSE_POINT |
            StorageNativeMethods.FILE_ATTRIBUTE_OFFLINE |
            StorageNativeMethods.FILE_ATTRIBUTE_ENCRYPTED |
            StorageNativeMethods.FILE_ATTRIBUTE_RECALL_ON_OPEN |
            StorageNativeMethods.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS;

        private static readonly Regex SensitivePattern = new(
            @"secret|cred|vault|private|token|pass|key|cert|auth|wallet|config|login|" +
            @"secure|cookie|session|ssh|gpg|gnupg|keystore|kube|bitwarden|keepass|" +
            @"recovery|mnemonic|seed|encryp|sensitive|confidential|personal|" +
            @"(^|[_.-])(env|otp|mfa|totp|pgp|rsa|id_ed25519|id_dsa|id_ecdsa|pat)([_.-]|$)|" +
            @"\.(pem|pfx|p12|kdbx?|jks|ppk|crt|cer|der|ovpn|asc|age|gpg|p7b|p8|rdp)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Dictionary<string, string> Groups = new(StringComparer.OrdinalIgnoreCase)
        {
            ["node_modules"] = "Node dependencies",
            ["venv"] = "Python environments",
            [".venv"] = "Python environments",
            ["__pycache__"] = "Python bytecode",
            [".pytest_cache"] = "Test/lint caches",
            [".ruff_cache"] = "Test/lint caches",
            [".mypy_cache"] = "Test/lint caches",
            ["cache"] = "Cache folders",
            ["caches"] = "Cache folders",
            [".cache"] = "Cache folders",
            ["build"] = "Build/dist/target",
            ["dist"] = "Build/dist/target",
            ["target"] = "Build/dist/target",
            ["temp"] = "Temporary",
            ["tmp"] = "Temporary",
        };

        private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "system volume information",
            "appdata",
            "programdata",
            "users",
            "windows",
            "orchestrator-state",
            "profiles",
            "secrets",
            "passwords",
        };

        private static readonly Dictionary<string, string> CategoryTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Python environments"] = "env",
            ["Cache folders"] = "cache",
            ["Python bytecode"] = "cache",
            ["Test/lint caches"] = "cache",
            ["Build/dist/target"] = "build",
        };

        public static bool IsExcludedName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            return SensitivePattern.IsMatch(name)
                || name.StartsWith('$')
                || SkipNames.Contains(name)
                || (name.StartsWith('.') && !Groups.ContainsKey(name));
        }

        public static string? ClassifyFolderName(string name)
        {
            if (!Groups.TryGetValue(name, out string? group))
                return null;
            return CategoryTypes.TryGetValue(group, out string? kind) ? kind : null;
        }

        public static bool IsBlockedAttributes(uint attributes, bool isDriveRoot)
        {
            uint ignored = isDriveRoot
                ? StorageNativeMethods.FILE_ATTRIBUTE_HIDDEN | StorageNativeMethods.FILE_ATTRIBUTE_SYSTEM
                : 0;
            return (attributes & BlockedAttributesMask & ~ignored) != 0;
        }

        public static bool IsDriveRoot(string path)
        {
            string? root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root)) return false;
            return string.Equals(path.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsRefusedStartPath(
            string path,
            Func<string, string?>? getEnvironmentVariable = null,
            Func<string, string>? resolveRealPath = null)
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
                return true;

            string normalized = path.Replace('/', '\\');
            string? root = Path.GetPathRoot(normalized);
            if (string.IsNullOrEmpty(root)) return true;

            // Reject drive-relative or NTFS alternate data stream syntax after the drive letter (e.g. C:foo::$DATA).
            string afterDrive = normalized.Length > root.Length
                ? normalized.Substring(root.Length)
                : string.Empty;
            if (root.Length == 2 && root[1] == ':' && !normalized.StartsWith(root + @"\", StringComparison.Ordinal))
                return true;
            if (afterDrive.Contains(':'))
                return true;

            // Reject Windows device names such as NUL, CON, PRN, AUX, COM1..COM9, LPT1..LPT9.
            if (IsDeviceNamePath(normalized))
                return true;

            getEnvironmentVariable ??= Environment.GetEnvironmentVariable;
            resolveRealPath ??= ResolveRealPath;

            string Location(string variableName)
            {
                string? raw = getEnvironmentVariable(variableName);
                if (string.IsNullOrWhiteSpace(raw))
                    throw new KeyNotFoundException(variableName);
                return NormalizeDirectory(resolveRealPath(raw));
            }

            string candidate = NormalizeDirectory(normalized);
            string profile = Location("USERPROFILE");
            string temp = NormalizeDirectory(Path.Combine(profile, "AppData", "Local", "Temp"));

            string[] below;
            if (IsEqualOrSubpath(candidate, temp))
            {
                below = SplitRelativeParts(candidate, temp);
            }
            else if (IsProfileParentCheckable(profile, out string? usersDir) && IsEqualOrSubpath(candidate, usersDir!))
            {
                string[] parts = SplitRelativeParts(candidate, usersDir!);
                if (parts.Length <= 1)
                    return true; // all profiles, or a whole profile
                below = parts[1..];
            }
            else if (PathsEqual(candidate, profile)
                || IsEqualOrSubpath(candidate, Location("SystemRoot"))
                || IsEqualOrSubpath(candidate, Location("ProgramData")))
            {
                return true;
            }
            else
            {
                below = SplitRelativeParts(candidate, NormalizeDirectory(root));
            }

            foreach (string part in below)
            {
                if (IsExcludedName(part))
                    return true;
            }

            return false;
        }

        private static bool IsProfileParentCheckable(string profile, out string? usersDir)
        {
            string? parent = Path.GetDirectoryName(profile);
            if (string.IsNullOrEmpty(parent))
            {
                usersDir = null;
                return false;
            }

            string? grandParent = Path.GetDirectoryName(parent);
            if (string.IsNullOrEmpty(grandParent) || PathsEqual(parent, grandParent))
            {
                usersDir = null;
                return false;
            }

            usersDir = NormalizeDirectory(parent);
            return true;
        }

        private static bool IsDeviceNamePath(string path)
        {
            string leaf = Path.GetFileName(path.TrimEnd('\\'));
            if (string.IsNullOrEmpty(leaf)) return false;
            int dot = leaf.IndexOf('.');
            string stem = dot >= 0 ? leaf.Substring(0, dot) : leaf;
            return stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
                || (stem.Length == 4
                    && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                        || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                    && stem[3] is >= '1' and <= '9');
        }

        private static string ResolveRealPath(string rawPath)
        {
            string full = Path.GetFullPath(rawPath);
            if (!Directory.Exists(full)) return full;
            try
            {
                using PinnedDirectoryHandle pin = StorageNativeMethods.PinDirectory(full);
                return StorageNativeMethods.ExpandLongPath(full);
            }
            catch
            {
                return full;
            }
        }

        private static string NormalizeDirectory(string path)
        {
            string full = Path.GetFullPath(path.Replace('/', '\\'));
            string? root = Path.GetPathRoot(full);
            if (root != null && string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return root;
            return full.TrimEnd('\\');
        }

        private static bool PathsEqual(string a, string b) =>
            string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static bool IsEqualOrSubpath(string candidate, string ancestor)
        {
            if (PathsEqual(candidate, ancestor)) return true;
            string prefix = ancestor.EndsWith('\\') ? ancestor : ancestor + @"\";
            return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static string[] SplitRelativeParts(string candidate, string baseDir)
        {
            if (PathsEqual(candidate, baseDir)) return Array.Empty<string>();
            string prefix = baseDir.EndsWith('\\') ? baseDir : baseDir + @"\";
            string rel = candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? candidate.Substring(prefix.Length)
                : candidate;
            return rel.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        }
    }
}
