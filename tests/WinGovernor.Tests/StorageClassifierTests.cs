using WinGovernor.Models;
using WinGovernor.Native;
using WinGovernor.Services.Storage;

namespace WinGovernor.Tests;

public sealed class StorageClassifierTests : IDisposable
{
    private readonly string _root;

    public StorageClassifierTests()
    {
        string raw = Path.Combine(Path.GetTempPath(), $"fx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(raw);
        _root = StorageNativeMethods.ExpandLongPath(Path.GetFullPath(raw));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void Protects_android_smali_source_even_inside_cache_or_build_folders()
    {
        string apkDir = Path.Combine(_root, "app-decompiled");
        string smaliCache = Path.Combine(apkDir, "cache");
        string smaliBuild = Path.Combine(apkDir, "build", "pkg");
        string smaliClasses2 = Path.Combine(apkDir, "smali_classes2");
        Directory.CreateDirectory(smaliCache);
        Directory.CreateDirectory(smaliBuild);
        Directory.CreateDirectory(smaliClasses2);

        File.WriteAllText(Path.Combine(apkDir, "apktool.yml"), "version: 2.9");
        File.WriteAllText(Path.Combine(smaliCache, "MainActivity.smali"), ".class public LMainActivity;");
        File.WriteAllText(Path.Combine(smaliBuild, "Helper.smali"), ".class public LHelper;");

        StorageClassificationResult cacheResult = StorageClassifier.ClassifyDirectory(smaliCache, apkDir);
        StorageClassificationResult buildResult = StorageClassifier.ClassifyDirectory(Path.Combine(apkDir, "build"), apkDir);
        StorageClassificationResult classes2Result = StorageClassifier.ClassifyDirectory(smaliClasses2, apkDir);

        Assert.All(new[] { cacheResult, buildResult, classes2Result }, result =>
        {
            Assert.Equal("Android Smali", result.Owner);
            Assert.Equal(StorageArtifactRole.SourceCode, result.Role);
            Assert.Equal(StorageConfidence.Confirmed, result.Confidence);
            Assert.True(result.ProtectedSource);
        });
    }

    [Fact]
    public void Protects_source_files_inside_misleading_cache_folder()
    {
        string cacheDir = Path.Combine(_root, "cache");
        Directory.CreateDirectory(cacheDir);
        File.WriteAllText(Path.Combine(cacheDir, "engine.cs"), "class Engine {}");

        StorageClassificationResult result = StorageClassifier.ClassifyDirectory(cacheDir, _root);

        Assert.Equal(StorageArtifactRole.SourceCode, result.Role);
        Assert.Equal(StorageConfidence.Confirmed, result.Confidence);
        Assert.True(result.ProtectedSource);
        Assert.Contains("layout:source-files-present", result.Evidence);
    }

    [Fact]
    public void Distinguishes_installed_dependencies_from_generated_outputs()
    {
        string jsProj = Path.Combine(_root, "web");
        string nodeModules = Path.Combine(jsProj, "node_modules");
        string dist = Path.Combine(jsProj, "dist");
        Directory.CreateDirectory(nodeModules);
        Directory.CreateDirectory(dist);
        File.WriteAllText(Path.Combine(jsProj, "package.json"), "{}");
        File.WriteAllBytes(Path.Combine(dist, "bundle.bin"), [1, 2, 3]);

        string pyProj = Path.Combine(_root, "py");
        string venvScripts = Path.Combine(pyProj, ".venv", "Scripts");
        string pycache = Path.Combine(pyProj, "__pycache__");
        Directory.CreateDirectory(venvScripts);
        Directory.CreateDirectory(pycache);
        File.WriteAllText(Path.Combine(pyProj, ".venv", "pyvenv.cfg"), "home = C:\\Python");
        File.WriteAllBytes(Path.Combine(pycache, "app.cpython-312.pyc"), [4, 5]);

        string netProj = Path.Combine(_root, "dotnet");
        string binDir = Path.Combine(netProj, "bin");
        Directory.CreateDirectory(binDir);
        File.WriteAllText(Path.Combine(netProj, "App.csproj"), "<Project />");

        string rustProj = Path.Combine(_root, "rust");
        string targetDir = Path.Combine(rustProj, "target");
        Directory.CreateDirectory(targetDir);
        File.WriteAllText(Path.Combine(rustProj, "Cargo.toml"), "[package]");

        StorageClassificationResult nm = StorageClassifier.ClassifyDirectory(nodeModules, jsProj);
        StorageClassificationResult jsDist = StorageClassifier.ClassifyDirectory(dist, jsProj);
        StorageClassificationResult venv = StorageClassifier.ClassifyDirectory(Path.Combine(pyProj, ".venv"), pyProj);
        StorageClassificationResult pc = StorageClassifier.ClassifyDirectory(pycache, pyProj);
        StorageClassificationResult netBin = StorageClassifier.ClassifyDirectory(binDir, netProj);
        StorageClassificationResult rustTarget = StorageClassifier.ClassifyDirectory(targetDir, rustProj);

        Assert.Equal(StorageArtifactRole.InstalledDependency, nm.Role);
        Assert.Equal("Node.js / npm", nm.Owner);
        Assert.Equal(StorageArtifactRole.GeneratedOutput, jsDist.Role);
        Assert.Equal("Node.js", jsDist.Owner);
        Assert.Equal(StorageArtifactRole.PythonEnvironment, venv.Role);
        Assert.Equal(StorageArtifactRole.GeneratedOutput, pc.Role);
        Assert.Equal(".NET / MSBuild", netBin.Owner);
        Assert.Equal(StorageArtifactRole.GeneratedOutput, netBin.Role);
        Assert.Equal("Rust / Cargo", rustTarget.Owner);
        Assert.Equal(StorageArtifactRole.GeneratedOutput, rustTarget.Role);
    }

    [Fact]
    public void Falls_back_to_unknown_without_owner_or_layout_evidence()
    {
        string bareCache = Path.Combine(_root, "cache");
        string bareBuild = Path.Combine(_root, "build");
        Directory.CreateDirectory(bareCache);
        Directory.CreateDirectory(bareBuild);
        File.WriteAllBytes(Path.Combine(bareCache, "blob.bin"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(bareBuild, "artifact.dat"), [4, 5, 6]);

        StorageClassificationResult cacheResult = StorageClassifier.ClassifyDirectory(bareCache, _root);
        StorageClassificationResult buildResult = StorageClassifier.ClassifyDirectory(bareBuild, _root);

        Assert.All(new[] { cacheResult, buildResult }, result =>
        {
            Assert.Equal("Unknown", result.Owner);
            Assert.Equal(StorageArtifactRole.Unknown, result.Role);
            Assert.Equal(StorageConfidence.Unknown, result.Confidence);
            Assert.False(result.ProtectedSource);
        });
    }

    [Fact]
    public void Standard_cache_and_pytest_cache_confirm_with_cachedir_tag()
    {
        string stdCache = Path.Combine(_root, ".cache");
        string pytestCache = Path.Combine(_root, ".pytest_cache");
        Directory.CreateDirectory(stdCache);
        Directory.CreateDirectory(pytestCache);
        File.WriteAllText(Path.Combine(stdCache, "CACHEDIR.TAG"), "Signature: 8a477f597d28d172789f06886806bc55");
        File.WriteAllText(Path.Combine(pytestCache, "CACHEDIR.TAG"), "Signature: 8a477f597d28d172789f06886806bc55");

        StorageClassificationResult std = StorageClassifier.ClassifyDirectory(stdCache, _root);
        StorageClassificationResult py = StorageClassifier.ClassifyDirectory(pytestCache, _root);

        Assert.Equal(StorageArtifactRole.ApplicationCache, std.Role);
        Assert.Equal(StorageConfidence.Confirmed, std.Confidence);
        Assert.Equal(StorageArtifactRole.TestLintCache, py.Role);
        Assert.Equal(StorageConfidence.Confirmed, py.Confidence);
    }

    [Fact]
    public void ClassifyTopLevelGroups_is_read_only_and_classifies_nested_project_items()
    {
        string proj = Path.Combine(_root, "sample-app");
        string dist = Path.Combine(proj, "dist");
        Directory.CreateDirectory(dist);
        File.WriteAllText(Path.Combine(proj, "package.json"), "{}");
        File.WriteAllBytes(Path.Combine(dist, "out.bin"), [1, 2, 3, 4]);

        string mystery = Path.Combine(_root, "mystery");
        Directory.CreateDirectory(mystery);
        File.WriteAllBytes(Path.Combine(mystery, "data.bin"), [5, 6]);

        string[] before = SnapshotFixture(_root);
        IReadOnlyList<StorageClassificationItem> items = StorageClassifier.ClassifyTopLevelGroups(_root);
        string[] after = SnapshotFixture(_root);

        Assert.Equal(before, after);
        Assert.Contains(items, i => i.RelativeLabel == "sample-app/dist"
            && i.Classification.Role == StorageArtifactRole.GeneratedOutput
            && i.LogicalBytes == 4
            && i.FileCount == 1);
        Assert.Contains(items, i => i.RelativeLabel == "mystery"
            && i.Classification.Role == StorageArtifactRole.Unknown
            && i.LogicalBytes == 2
            && i.FileCount == 1);
    }

    private static string[] SnapshotFixture(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .Select(static p => File.Exists(p) ? $"{p}|{new FileInfo(p).Length}|{File.GetLastWriteTimeUtc(p).Ticks}" : p)
            .ToArray();
}
