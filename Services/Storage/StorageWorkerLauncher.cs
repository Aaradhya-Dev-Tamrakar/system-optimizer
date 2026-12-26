using System;
using System.IO;
using WinGovernor.Services.Storage;

namespace WinGovernor.Services.Storage
{
    public readonly record struct StorageWorkerCommand(string FileName, string Arguments);

    public static class StorageWorkerLauncher
    {
        public static StorageWorkerCommand ResolveDefault()
        {
            string? processPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(processPath))
            {
                string exeName = Path.GetFileName(processPath);
                bool isHostProcess =
                    exeName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
                    exeName.Equals("testhost.exe", StringComparison.OrdinalIgnoreCase) ||
                    exeName.Equals("testhost.x86.exe", StringComparison.OrdinalIgnoreCase) ||
                    exeName.Equals("vstest.console.exe", StringComparison.OrdinalIgnoreCase);

                if (!isHostProcess)
                {
                    return new StorageWorkerCommand(processPath, StorageInventoryWorker.WorkerArgument);
                }
            }

            string assemblyPath = Path.Combine(AppContext.BaseDirectory, "WinGovernor.dll");
            if (!File.Exists(assemblyPath))
                throw new InvalidOperationException("Unable to locate WinGovernor assembly for worker launch.");

            return new StorageWorkerCommand("dotnet", $"\"{assemblyPath}\" {StorageInventoryWorker.WorkerArgument}");
        }
    }
}
