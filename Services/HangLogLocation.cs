using System;
using System.IO;

namespace WinGovernor.Services;

internal static class HangLogLocation
{
    internal static string DirectoryPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinGovernor");

    internal static string FilePath { get; } = Path.Combine(DirectoryPath, "hung_process_log.jsonl");
}
