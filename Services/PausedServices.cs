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
        private bool _shuttingDown;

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
                if (_shuttingDown) return false;
                bool recorded = false;
                try
                {
                    using var sc = new ServiceController(name);
                    // Switching boosts restarts services just before this, so give one that is still starting a moment.
                    if (sc.Status == ServiceControllerStatus.StartPending)
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(2));
                    if (sc.Status != ServiceControllerStatus.Running) return false;
                    Save(Names.Append(name)); // before stopping it, so a crash in between is covered
                    recorded = true;
                    sc.Stop();
                    return true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PausedServices] Could not pause {name}: {ex.Message}");
                    if (recorded) Save(Names.Where(n => n != name));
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
                        using var sc = new ServiceController(name);
                        // It may still be stopping from the boost, and can't be started until it has.
                        if (sc.Status == ServiceControllerStatus.StopPending)
                            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(2));
                        if (sc.Status == ServiceControllerStatus.Stopped) sc.Start();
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
