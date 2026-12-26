using System;
using Microsoft.Win32;
using WinGovernor.Models;

namespace WinGovernor.Services
{
    internal static class AppPreferences
    {
        internal const string DefaultKeyPath = @"Software\WinGovernor";
        internal const string MinimizeToTrayValueName = "MinimizeToTray";
        internal const string AutoUpdateValueName = "AutoUpdate";
        internal const string StorageMaxWorkersValueName = "StorageMaxWorkers";
        internal const string StorageWorkerTimeoutSecondsValueName = "StorageWorkerTimeoutSeconds";

        internal const int DefaultStorageMaxWorkers = 3;
        internal const int MinTimeoutSeconds = 30;
        internal const int MaxTimeoutSeconds = 600;
        internal const int DefaultTimeoutSeconds = 120;

        public static bool MinimizeToTray
        {
            get => GetMinimizeToTray(Registry.CurrentUser, DefaultKeyPath);
            set => SetMinimizeToTray(Registry.CurrentUser, DefaultKeyPath, value);
        }

        public static bool AutoUpdate
        {
            get => GetAutoUpdate(Registry.CurrentUser, DefaultKeyPath);
            set => SetAutoUpdate(Registry.CurrentUser, DefaultKeyPath, value);
        }

        public static int StorageMaxWorkers
        {
            get => GetStorageMaxWorkers(Registry.CurrentUser, DefaultKeyPath);
            set => SetStorageMaxWorkers(Registry.CurrentUser, DefaultKeyPath, value);
        }

        public static int StorageWorkerTimeoutSeconds
        {
            get => GetStorageWorkerTimeoutSeconds(Registry.CurrentUser, DefaultKeyPath);
            set => SetStorageWorkerTimeoutSeconds(Registry.CurrentUser, DefaultKeyPath, value);
        }

        public static StorageScanOptions BuildScanOptions() =>
            BuildScanOptions(Registry.CurrentUser, DefaultKeyPath);

        internal static bool GetMinimizeToTray(RegistryKey root, string subKeyPath) =>
            GetInt(root, subKeyPath, MinimizeToTrayValueName, 1) != 0;

        internal static void SetMinimizeToTray(RegistryKey root, string subKeyPath, bool value) =>
            _ = TrySetMinimizeToTray(root, subKeyPath, value);

        internal static bool TrySetMinimizeToTray(RegistryKey root, string subKeyPath, bool value) =>
            TrySetInt(root, subKeyPath, MinimizeToTrayValueName, value ? 1 : 0);

        internal static bool GetAutoUpdate(RegistryKey root, string subKeyPath) =>
            GetInt(root, subKeyPath, AutoUpdateValueName, 1) != 0;

        internal static void SetAutoUpdate(RegistryKey root, string subKeyPath, bool value) =>
            _ = TrySetAutoUpdate(root, subKeyPath, value);

        internal static bool TrySetAutoUpdate(RegistryKey root, string subKeyPath, bool value) =>
            TrySetInt(root, subKeyPath, AutoUpdateValueName, value ? 1 : 0);

        internal static int GetStorageMaxWorkers(RegistryKey root, string subKeyPath) =>
            Math.Clamp(
                GetInt(root, subKeyPath, StorageMaxWorkersValueName, DefaultStorageMaxWorkers),
                StorageScanOptions.MinWorkers,
                StorageScanOptions.MaxSupportedWorkers);

        internal static void SetStorageMaxWorkers(RegistryKey root, string subKeyPath, int value) =>
            SetInt(
                root,
                subKeyPath,
                StorageMaxWorkersValueName,
                Math.Clamp(value, StorageScanOptions.MinWorkers, StorageScanOptions.MaxSupportedWorkers));

        internal static int GetStorageWorkerTimeoutSeconds(RegistryKey root, string subKeyPath) =>
            Math.Clamp(
                GetInt(root, subKeyPath, StorageWorkerTimeoutSecondsValueName, DefaultTimeoutSeconds),
                MinTimeoutSeconds,
                MaxTimeoutSeconds);

        internal static void SetStorageWorkerTimeoutSeconds(RegistryKey root, string subKeyPath, int value) =>
            SetInt(
                root,
                subKeyPath,
                StorageWorkerTimeoutSecondsValueName,
                Math.Clamp(value, MinTimeoutSeconds, MaxTimeoutSeconds));

        internal static StorageScanOptions BuildScanOptions(RegistryKey root, string subKeyPath) => new()
        {
            MaxWorkers = GetStorageMaxWorkers(root, subKeyPath),
            WorkerTimeout = TimeSpan.FromSeconds(GetStorageWorkerTimeoutSeconds(root, subKeyPath))
        };

        private static int GetInt(RegistryKey root, string subKeyPath, string valueName, int defaultValue)
        {
            try
            {
                using RegistryKey? key = root.OpenSubKey(subKeyPath);
                return key?.GetValue(valueName) is int value ? value : defaultValue;
            }
            catch
            {
                return defaultValue;
            }
        }

        private static void SetInt(RegistryKey root, string subKeyPath, string valueName, int value) =>
            _ = TrySetInt(root, subKeyPath, valueName, value);

        internal static bool TrySetInt(RegistryKey root, string subKeyPath, string valueName, int value)
        {
            try
            {
                using RegistryKey? key = root.CreateSubKey(subKeyPath);
                if (key == null) return false;
                key.SetValue(valueName, value, RegistryValueKind.DWord);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
