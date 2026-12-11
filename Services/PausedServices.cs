using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.ServiceProcess;
using Microsoft.Win32;

namespace WinGovernor.Services
{
    /// <summary>
    /// Pauses services for a boost and keeps the list in HKLM until each one is running again, so an exit, an update
    /// or a crash can't leave them stopped.
    /// </summary>
    public sealed class PausedServices(RegistryKey root, string keyPath, IReadOnlyCollection<string> known)
    {
        private const string ValueName = "PausedServices";
        private const int ERROR_SERVICE_DISABLED = 1058, ERROR_SERVICE_DOES_NOT_EXIST = 1060;

        private readonly object _lock = new();
        private readonly Func<string, Action, bool> _pauseService = PauseService;
        private readonly Action<string> _restoreService = RestoreService;
        private bool _shuttingDown;

        internal PausedServices(RegistryKey root, string keyPath, IReadOnlyCollection<string> known,
            Func<string, Action, bool> pauseService, Action<string> restoreService)
            : this(root, keyPath, known)
        {
            _pauseService = pauseService;
            _restoreService = restoreService;
        }

        public IReadOnlyList<string> Names
        {
            get
            {
                using var key = root.OpenSubKey(keyPath);
                // Only services a boost can pause are ever started, whatever the stored list says.
                return key?.GetValue(ValueName) is string[] names ? names.Intersect(known, StringComparer.OrdinalIgnoreCase).ToList() : [];
            }
        }

        /// <summary>Asks a running service to stop. Returns false if it wasn't running, isn't installed or refused.</summary>
        public bool Pause(string name)
        {
            lock (_lock)
            {
                if (_shuttingDown || !known.Contains(name, StringComparer.OrdinalIgnoreCase)) return false;
                bool recorded = false;
                try
                {
                    return _pauseService(name, () =>
                    {
                        Save(Names.Append(name)); // before stopping it, so a crash in between is covered
                        recorded = true;
                    });
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PausedServices] Could not pause {name}: {ex.Message}");
                    if (recorded) Save(Names.Where(n => !StringComparer.OrdinalIgnoreCase.Equals(n, name)));
                    return false;
                }
            }
        }

        /// <summary>Starts every paused service without waiting for it to finish starting. Ones that fail stay listed for the next launch.</summary>
        public List<string> RestoreAll(bool shuttingDown = false)
        {
            lock (_lock)
            {
                _shuttingDown |= shuttingDown;
                var restored = new List<string>();
                var failed = new List<string>();
                foreach (var name in Names)
                {
                    try
                    {
                        _restoreService(name);
                        restored.Add(name);
                    }
                    catch (Exception ex) when (ex.InnerException is Win32Exception { NativeErrorCode: ERROR_SERVICE_DISABLED or ERROR_SERVICE_DOES_NOT_EXIST })
                    {
                        // Disabled or uninstalled since: nothing to restore.
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[PausedServices] Could not restart {name}: {ex.Message}");
                        failed.Add(name);
                    }
                }
                Save(failed);
                return restored;
            }
        }

        private static bool PauseService(string name, Action recordBeforeStop)
        {
            using var service = new ServiceController(name);
            // Switching boosts restarts services just before this, so give one that is still starting a moment.
            if (service.Status == ServiceControllerStatus.StartPending)
                service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(2));
            if (service.Status != ServiceControllerStatus.Running) return false;
            recordBeforeStop();
            service.Stop();
            return true;
        }

        private static void RestoreService(string name)
        {
            using var service = new ServiceController(name);
            // It may still be stopping from the boost, and can't be started until it has.
            if (service.Status == ServiceControllerStatus.StopPending)
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(2));
            if (service.Status == ServiceControllerStatus.Stopped) service.Start();
        }

        private void Save(IEnumerable<string> names)
        {
            var list = names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (list.Length == 0)
            {
                using var existing = root.OpenSubKey(keyPath, writable: true);
                existing?.DeleteValue(ValueName, throwOnMissingValue: false);
                return;
            }
            using var key = root.CreateSubKey(keyPath);
            key.SetValue(ValueName, list, RegistryValueKind.MultiString);
        }
    }
}
