using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using WinGovernor.Models;
using WinGovernor.Native;

namespace WinGovernor.Services.Storage
{
    public static class StorageClassifier
    {
        private static readonly HashSet<string> SourceExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".py", ".ts", ".js", ".java", ".kt", ".rs", ".go", ".cpp", ".c", ".h",
        };

        private static readonly HashSet<string> MisleadingFolderNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "cache", "caches", ".cache", "build", "dist", "target", "temp", "tmp",
        };

        private static readonly HashSet<string> CacheFolderNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "cache", "caches", ".cache",
        };

        private static readonly HashSet<string> TestLintCacheNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ".pytest_cache", ".ruff_cache", ".mypy_cache",
        };

        private static readonly StorageClassificationResult UnknownFallback = new(
            Owner: "Unknown",
            Role: StorageArtifactRole.Unknown,
            Confidence: StorageConfidence.Unknown,
            ProtectedSource: false,
            Evidence: new[] { "missing:owner-and-layout-evidence" });

        public static StorageClassificationResult ClassifyDirectory(
            string directoryPath,
            string? parentDirectoryPath = null)
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
                return UnknownFallback;

            string normalized = Path.GetFullPath(directoryPath).TrimEnd('\\', '/');
            string folderName = Path.GetFileName(normalized);
            if (string.IsNullOrEmpty(folderName) || StorageScanPolicy.IsExcludedName(folderName))
                return UnknownFallback;

            string? parent = string.IsNullOrWhiteSpace(parentDirectoryPath)
                ? Path.GetDirectoryName(normalized)
                : Path.GetFullPath(parentDirectoryPath).TrimEnd('\\', '/');

            List<StorageDirectoryEntry> entries = SafeEnumerateEntries(normalized);
            List<StorageDirectoryEntry> parentEntries = parent != null && !string.Equals(parent, normalized, StringComparison.OrdinalIgnoreCase)
                ? SafeEnumerateEntries(parent)
                : new List<StorageDirectoryEntry>();

            // 1. Highest priority: Android Smali source protection (overrides cache/build/dist names).
            bool isSmaliName = folderName.StartsWith("smali", StringComparison.OrdinalIgnoreCase);
            bool hasSmaliFiles = HasDirectExtension(entries, ".smali") || HasChildExtension(normalized, entries, ".smali");
            bool hasApktoolMarker = HasFile(parentEntries, "apktool.yml");
            bool hasManifestMarker = HasFile(parentEntries, "AndroidManifest.xml");

            if (hasSmaliFiles || (isSmaliName && (hasApktoolMarker || hasManifestMarker)))
            {
                var evidence = new List<string>();
                if (hasSmaliFiles) evidence.Add("layout:smali-files");
                if (hasApktoolMarker) evidence.Add("owner:apktool");
                if (hasManifestMarker) evidence.Add("owner:android-manifest");
                return new StorageClassificationResult(
                    Owner: "Android Smali",
                    Role: StorageArtifactRole.SourceCode,
                    Confidence: StorageConfidence.Confirmed,
                    ProtectedSource: true,
                    Evidence: evidence);
            }

            // 2. General source code protection inside misleading folder names.
            bool hasGitDir = entries.Any(static e => e.IsDirectory && e.Name.Equals(".git", StringComparison.OrdinalIgnoreCase));
            bool hasSourceFiles = HasDirectAnyExtension(entries, SourceExtensions);
            if (MisleadingFolderNames.Contains(folderName) && (hasGitDir || hasSourceFiles))
            {
                var evidence = new List<string>();
                if (hasSourceFiles) evidence.Add("layout:source-files-present");
                if (hasGitDir) evidence.Add("layout:git-repository");
                return new StorageClassificationResult(
                    Owner: "Source Code",
                    Role: StorageArtifactRole.SourceCode,
                    Confidence: StorageConfidence.Confirmed,
                    ProtectedSource: true,
                    Evidence: evidence);
            }

            // 3. Installed dependencies (distinct from generated output).
            if (folderName.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
            {
                bool parentPkg = HasFile(parentEntries, "package.json");
                bool lockMarker = HasFile(entries, ".package-lock.json");
                bool nestedPkg = HasNestedFile(normalized, entries, "package.json");
                if (parentPkg || lockMarker || nestedPkg)
                {
                    var evidence = new List<string>();
                    if (parentPkg) evidence.Add("owner:package.json");
                    if (lockMarker) evidence.Add("layout:package-lock-marker");
                    if (nestedPkg) evidence.Add("layout:nested-package-json");
                    return new StorageClassificationResult(
                        Owner: "Node.js / npm",
                        Role: StorageArtifactRole.InstalledDependency,
                        Confidence: StorageConfidence.Confirmed,
                        ProtectedSource: false,
                        Evidence: evidence);
                }
            }

            if (folderName.Equals("venv", StringComparison.OrdinalIgnoreCase)
                || folderName.Equals(".venv", StringComparison.OrdinalIgnoreCase))
            {
                bool hasCfg = HasFile(entries, "pyvenv.cfg");
                bool hasScripts = HasDirectory(entries, "Scripts");
                bool hasBin = HasDirectory(entries, "bin");
                if (hasCfg && (hasScripts || hasBin))
                {
                    return new StorageClassificationResult(
                        Owner: "Python",
                        Role: StorageArtifactRole.PythonEnvironment,
                        Confidence: StorageConfidence.Confirmed,
                        ProtectedSource: false,
                        Evidence: new[] { "owner:pyvenv.cfg", hasScripts ? "layout:scripts-dir" : "layout:bin-dir" });
                }
            }

            // 4. Generated outputs (distinct from installed dependencies).
            if (folderName.Equals("bin", StringComparison.OrdinalIgnoreCase)
                || folderName.Equals("obj", StringComparison.OrdinalIgnoreCase))
            {
                if (HasSiblingProjectFile(parentEntries))
                {
                    return new StorageClassificationResult(
                        Owner: ".NET / MSBuild",
                        Role: StorageArtifactRole.GeneratedOutput,
                        Confidence: StorageConfidence.Confirmed,
                        ProtectedSource: false,
                        Evidence: new[] { "owner:msbuild-project" });
                }
            }

            if (folderName.Equals("target", StringComparison.OrdinalIgnoreCase))
            {
                if (HasFile(parentEntries, "Cargo.toml"))
                {
                    return new StorageClassificationResult(
                        Owner: "Rust / Cargo",
                        Role: StorageArtifactRole.GeneratedOutput,
                        Confidence: StorageConfidence.Confirmed,
                        ProtectedSource: false,
                        Evidence: new[] { "owner:cargo.toml" });
                }

                if (HasFile(parentEntries, "pom.xml"))
                {
                    return new StorageClassificationResult(
                        Owner: "Java / Maven",
                        Role: StorageArtifactRole.GeneratedOutput,
                        Confidence: StorageConfidence.Confirmed,
                        ProtectedSource: false,
                        Evidence: new[] { "owner:pom.xml" });
                }
            }

            if ((folderName.Equals("dist", StringComparison.OrdinalIgnoreCase)
                 || folderName.Equals("build", StringComparison.OrdinalIgnoreCase))
                && !hasSourceFiles)
            {
                if (HasFile(parentEntries, "package.json"))
                {
                    return new StorageClassificationResult(
                        Owner: "Node.js",
                        Role: StorageArtifactRole.GeneratedOutput,
                        Confidence: StorageConfidence.Confirmed,
                        ProtectedSource: false,
                        Evidence: new[] { "owner:package.json", "layout:no-direct-source-files" });
                }

                if (HasFile(parentEntries, "pyproject.toml"))
                {
                    return new StorageClassificationResult(
                        Owner: "Python",
                        Role: StorageArtifactRole.GeneratedOutput,
                        Confidence: StorageConfidence.Confirmed,
                        ProtectedSource: false,
                        Evidence: new[] { "owner:pyproject.toml", "layout:no-direct-source-files" });
                }

                if (HasFile(parentEntries, "CMakeLists.txt"))
                {
                    return new StorageClassificationResult(
                        Owner: "CMake",
                        Role: StorageArtifactRole.GeneratedOutput,
                        Confidence: StorageConfidence.Confirmed,
                        ProtectedSource: false,
                        Evidence: new[] { "owner:cmakelists.txt", "layout:no-direct-source-files" });
                }
            }

            if (folderName.Equals("__pycache__", StringComparison.OrdinalIgnoreCase)
                && HasDirectExtension(entries, ".pyc"))
            {
                return new StorageClassificationResult(
                    Owner: "Python",
                    Role: StorageArtifactRole.GeneratedOutput,
                    Confidence: StorageConfidence.Confirmed,
                    ProtectedSource: false,
                    Evidence: new[] { "layout:pyc-bytecode" });
            }

            // 5. Test/lint caches and standard CACHEDIR.TAG caches.
            if (TestLintCacheNames.Contains(folderName))
            {
                bool hasTag = HasFile(entries, "CACHEDIR.TAG");
                bool hasToolMeta = HasDirectory(entries, "v")
                    || entries.Any(static e => e.IsDirectory && (e.Name.StartsWith("content-v", StringComparison.OrdinalIgnoreCase)
                        || e.Name.StartsWith("3.", StringComparison.OrdinalIgnoreCase)
                        || e.Name.Equals(".gitignore", StringComparison.OrdinalIgnoreCase)))
                    || HasFile(entries, "README.md")
                    || HasFile(entries, ".gitignore");
                if (hasTag || hasToolMeta)
                {
                    var evidence = new List<string>();
                    if (hasTag) evidence.Add("layout:cachedir-tag");
                    if (hasToolMeta) evidence.Add("layout:tool-cache-metadata");
                    return new StorageClassificationResult(
                        Owner: "Python Tooling",
                        Role: StorageArtifactRole.TestLintCache,
                        Confidence: StorageConfidence.Confirmed,
                        ProtectedSource: false,
                        Evidence: evidence);
                }
            }

            if (CacheFolderNames.Contains(folderName) && HasFile(entries, "CACHEDIR.TAG"))
            {
                return new StorageClassificationResult(
                    Owner: "Standard Cache",
                    Role: StorageArtifactRole.ApplicationCache,
                    Confidence: StorageConfidence.Confirmed,
                    ProtectedSource: false,
                    Evidence: new[] { "layout:cachedir-tag" });
            }

            // 6. Unknown fallback when owner and layout evidence are absent.
            return UnknownFallback;
        }

        public static IReadOnlyList<StorageClassificationItem> ClassifyTopLevelGroups(
            string scanRoot,
            CancellationToken cancellationToken = default)
        {
            string startPath = StoragePartitioner.PrepareStartPath(scanRoot);
            var items = new List<StorageClassificationItem>();

            List<StorageDirectoryEntry> rootEntries = SafeEnumerateEntries(startPath);
            foreach (StorageDirectoryEntry entry in rootEntries.OrderBy(static e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!entry.IsDirectory) continue;
                if (StorageScanPolicy.IsExcludedName(entry.Name)
                    || StorageScanPolicy.IsBlockedAttributes(entry.Attributes, isDriveRoot: false))
                    continue;

                string childPath = Path.Combine(startPath, entry.Name);
                StorageClassificationResult childResult = ClassifyDirectory(childPath, startPath);
                if (childResult.Role != StorageArtifactRole.Unknown)
                {
                    StorageInventorySummary summary = StorageDirectoryScanner.ScanPartition(
                        new[] { new StoragePartitionJob(childPath, childPath, StorageScanPolicy.ClassifyFolderName(entry.Name)) },
                        cancellationToken);
                    items.Add(new StorageClassificationItem(entry.Name, childResult, summary.TotalBytes, summary.Files));
                    continue;
                }

                // Check one level deeper for project artifacts so project-grouped layouts classify accurately.
                bool emittedNested = false;
                foreach (StorageDirectoryEntry grand in SafeEnumerateEntries(childPath).OrderBy(static e => e.Name, StringComparer.OrdinalIgnoreCase))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!grand.IsDirectory) continue;
                    if (StorageScanPolicy.IsExcludedName(grand.Name)
                        || StorageScanPolicy.IsBlockedAttributes(grand.Attributes, isDriveRoot: false))
                        continue;

                    string grandPath = Path.Combine(childPath, grand.Name);
                    StorageClassificationResult grandResult = ClassifyDirectory(grandPath, childPath);
                    if (grandResult.Role == StorageArtifactRole.Unknown) continue;

                    StorageInventorySummary summary = StorageDirectoryScanner.ScanPartition(
                        new[] { new StoragePartitionJob(grandPath, grandPath, StorageScanPolicy.ClassifyFolderName(grand.Name)) },
                        cancellationToken);
                    items.Add(new StorageClassificationItem($"{entry.Name}/{grand.Name}", grandResult, summary.TotalBytes, summary.Files));
                    emittedNested = true;
                }

                if (!emittedNested)
                {
                    StorageInventorySummary summary = StorageDirectoryScanner.ScanPartition(
                        new[] { new StoragePartitionJob(childPath, null, null) },
                        cancellationToken);
                    items.Add(new StorageClassificationItem(entry.Name, childResult, summary.TotalBytes, summary.Files));
                }
            }

            return items;
        }

        private static List<StorageDirectoryEntry> SafeEnumerateEntries(string directoryPath)
        {
            bool isDriveRoot = StorageScanPolicy.IsDriveRoot(directoryPath);
            try
            {
                using PinnedDirectoryHandle pin = StorageNativeMethods.PinDirectory(directoryPath);
                if (!pin.MatchesRequestedPath
                    || !StorageNativeMethods.TryGetFileAttributes(directoryPath, out uint attrs)
                    || StorageScanPolicy.IsBlockedAttributes(attrs, isDriveRoot))
                    return new List<StorageDirectoryEntry>();

                return StorageNativeMethods.EnumerateDirectoryEntries(directoryPath);
            }
            catch
            {
                return new List<StorageDirectoryEntry>();
            }
        }

        private static bool HasFile(List<StorageDirectoryEntry> entries, string fileName) =>
            entries.Any(e => !e.IsDirectory && e.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase));

        private static bool HasDirectory(List<StorageDirectoryEntry> entries, string dirName) =>
            entries.Any(e => e.IsDirectory && e.Name.Equals(dirName, StringComparison.OrdinalIgnoreCase));

        private static bool HasDirectExtension(List<StorageDirectoryEntry> entries, string extension) =>
            entries.Any(e => !e.IsDirectory && Path.GetExtension(e.Name).Equals(extension, StringComparison.OrdinalIgnoreCase));

        private static bool HasDirectAnyExtension(List<StorageDirectoryEntry> entries, HashSet<string> extensions) =>
            entries.Any(e => !e.IsDirectory && extensions.Contains(Path.GetExtension(e.Name)));

        private static bool HasSiblingProjectFile(List<StorageDirectoryEntry> parentEntries) =>
            parentEntries.Any(static e => !e.IsDirectory
                && (e.Name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                    || e.Name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
                    || e.Name.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase)));

        private static bool HasChildExtension(string directoryPath, List<StorageDirectoryEntry> entries, string extension)
        {
            foreach (StorageDirectoryEntry entry in entries)
            {
                if (!entry.IsDirectory || StorageScanPolicy.IsExcludedName(entry.Name)
                    || StorageScanPolicy.IsBlockedAttributes(entry.Attributes, isDriveRoot: false))
                    continue;

                string subPath = Path.Combine(directoryPath, entry.Name);
                if (HasDirectExtension(SafeEnumerateEntries(subPath), extension))
                    return true;
            }
            return false;
        }

        private static bool HasNestedFile(string directoryPath, List<StorageDirectoryEntry> entries, string fileName)
        {
            foreach (StorageDirectoryEntry entry in entries)
            {
                if (!entry.IsDirectory || StorageScanPolicy.IsExcludedName(entry.Name)
                    || StorageScanPolicy.IsBlockedAttributes(entry.Attributes, isDriveRoot: false))
                    continue;

                string subPath = Path.Combine(directoryPath, entry.Name);
                if (HasFile(SafeEnumerateEntries(subPath), fileName))
                    return true;
            }
            return false;
        }
    }
}
