using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;
using WinGovernor.Native;

namespace WinGovernor.Services
{
    /// <summary>One system value: a registry value ("HKLM"/"HKCU"), or a power plan's AC minimum processor state ("POWER", Path = plan GUID).</summary>
    public sealed record TweakLocation(string Hive, string Path, string Name);

    /// <summary>A value before a tweak changed it. A null Kind means it did not exist.</summary>
    public sealed record OriginalValue(TweakLocation Location, string? Kind, string? Data);

    /// <summary>Target and Fallback are int or string; a null Fallback deletes the value.</summary>
    public sealed record TweakChange(TweakLocation Location, object Target, object? Fallback, Func<object?, bool> IsSatisfied);

    /// <summary>
    /// Writes tweak values, recording what each one was first so a revert restores this PC rather than assumed defaults.
    /// Records live in HKLM: the app writes them back while elevated, so a standard user must not be able to edit them.
    /// </summary>
    public sealed class TweakSnapshot(RegistryKey root, string recordPath)
    {
        public const string PowerHive = "POWER";

        public static TweakSnapshot CreateDefault() => new(Registry.LocalMachine, @"SOFTWARE\WinGovernor\Originals");

        public bool HasRecord(string tweakId) => Load(tweakId).Count > 0;

        /// <summary>Writes every change not already satisfied and returns those locations. A failure puts back what was recorded, then throws.</summary>
        public List<TweakLocation> Apply(string tweakId, IEnumerable<TweakChange> changes)
        {
            var pending = changes.Where(c => !c.IsSatisfied(Read(c.Location))).ToList();

            // Save every original before the first write. The first recording wins, so re-applying keeps the true original.
            var originals = Load(tweakId);
            foreach (var change in pending)
            {
                if (!originals.Any(o => o.Location == change.Location)) originals.Add(Capture(change.Location));
            }
            Save(tweakId, originals);

            try
            {
                foreach (var change in pending) Write(change.Location, change.Target, createKey: true);
            }
            catch
            {
                try { Restore(tweakId); }
                catch { } // the record is kept, so Revert can retry; the original failure is the one to report
                throw;
            }
            return pending.Select(c => c.Location).ToList();
        }

        /// <summary>Puts every recorded value back, then drops the record. If one fails, the record is kept so the revert can be retried.</summary>
        public List<OriginalValue> Restore(string tweakId)
        {
            var originals = Load(tweakId);
            Exception? firstError = null;
            foreach (var o in originals)
            {
                try
                {
                    if (Capture(o.Location) != o) Write(o.Location, Parse(o), createKey: false);
                }
                catch (Exception ex) { firstError ??= ex; } // still restore the rest
            }
            if (firstError != null) throw firstError;

            using var key = root.OpenSubKey(recordPath, writable: true);
            key?.DeleteValue(tweakId, throwOnMissingValue: false);
            return originals;
        }

        public static object? Read(TweakLocation loc)
        {
            if (loc.Hive == PowerHive) return NativeMethods.GetAcMinProcessorState(Guid.Parse(loc.Path));
            using var key = Hive(loc).OpenSubKey(loc.Path);
            return key?.GetValue(loc.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }

        /// <summary>Null deletes the value. Without createKey, a key that is gone (say, an uninstalled service) is left alone.</summary>
        public static void Write(TweakLocation loc, object? value, bool createKey)
        {
            if (loc.Hive == PowerHive)
            {
                if (value is int percent) NativeMethods.SetAcMinProcessorState(Guid.Parse(loc.Path), percent);
                return;
            }

            using var key = createKey ? Hive(loc).CreateSubKey(loc.Path) : Hive(loc).OpenSubKey(loc.Path, writable: true);
            if (key == null) return;
            switch (value)
            {
                case null: key.DeleteValue(loc.Name, throwOnMissingValue: false); break;
                case int: key.SetValue(loc.Name, value, RegistryValueKind.DWord); break;
                case long: key.SetValue(loc.Name, value, RegistryValueKind.QWord); break;
                case ExpandString expand: key.SetValue(loc.Name, expand.Value, RegistryValueKind.ExpandString); break;
                default: key.SetValue(loc.Name, value, RegistryValueKind.String); break;
            }
        }

        private sealed record ExpandString(string Value);

        private static OriginalValue Capture(TweakLocation loc)
        {
            object? value = Read(loc);
            if (value == null) return new OriginalValue(loc, null, null);

            var kind = RegistryValueKind.DWord;
            if (loc.Hive != PowerHive)
            {
                using var key = Hive(loc).OpenSubKey(loc.Path)!;
                kind = key.GetValueKind(loc.Name);
            }
            if (kind is not (RegistryValueKind.DWord or RegistryValueKind.QWord or RegistryValueKind.String or RegistryValueKind.ExpandString))
                throw new InvalidDataException($"{loc.Name} has an unexpected type ({kind}), so nothing was changed.");
            return new OriginalValue(loc, kind.ToString(), Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        private static object? Parse(OriginalValue o) => o.Kind switch
        {
            null => null,
            nameof(RegistryValueKind.DWord) => int.Parse(o.Data!, CultureInfo.InvariantCulture),
            nameof(RegistryValueKind.QWord) => long.Parse(o.Data!, CultureInfo.InvariantCulture),
            nameof(RegistryValueKind.ExpandString) => new ExpandString(o.Data ?? ""),
            _ => o.Data ?? ""
        };

        private static RegistryKey Hive(TweakLocation loc) => loc.Hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;

        private List<OriginalValue> Load(string tweakId)
        {
            using var key = root.OpenSubKey(recordPath);
            return key?.GetValue(tweakId) is string json ? JsonSerializer.Deserialize<List<OriginalValue>>(json) ?? new() : new();
        }

        private void Save(string tweakId, List<OriginalValue> originals)
        {
            if (originals.Count == 0) return;
            using var key = root.CreateSubKey(recordPath);
            key.SetValue(tweakId, JsonSerializer.Serialize(originals), RegistryValueKind.String);
        }
    }
}
