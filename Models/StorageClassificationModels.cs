using System.Collections.Generic;

namespace WinGovernor.Models
{
    public enum StorageArtifactRole
    {
        Unknown,
        SourceCode,
        InstalledDependency,
        GeneratedOutput,
        ApplicationCache,
        PythonEnvironment,
        TestLintCache,
        Temporary,
    }

    public enum StorageConfidence
    {
        Unknown,
        Inferred,
        Confirmed,
    }

    public sealed record StorageClassificationResult(
        string Owner,
        StorageArtifactRole Role,
        StorageConfidence Confidence,
        bool ProtectedSource,
        IReadOnlyList<string> Evidence);

    public sealed record StorageClassificationItem(
        string RelativeLabel,
        StorageClassificationResult Classification,
        long LogicalBytes,
        long FileCount);
}
