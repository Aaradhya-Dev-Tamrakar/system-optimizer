import copy
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
KIT = ROOT / "scripts" / "validation" / "recovery_kit.py"
MATRIX_JSON = ROOT / "docs" / "testing" / "compatibility-matrix.json"
MATRIX_MD = ROOT / "docs" / "testing" / "compatibility-matrix.md"


def make_snapshot(label: str = "baseline", captured_at: str = "2026-12-12T10:00:00+00:00") -> dict:
    return {
        "schemaVersion": 1,
        "label": label,
        "capturedAtUtc": captured_at,
        "host": {
            "osCaption": "Microsoft Windows 11 Pro",
            "osVersion": "10.0.26100",
            "osBuild": "26100",
            "osUbr": 1,
            "architecture": "x64",
            "isVm": True,
            "vmVendor": "VirtualBox",
            "cpuName": "Virtual CPU",
            "totalRamMb": 8192,
            "powerSource": "AC",
            "drivers": [],
        },
        "install": {
            "installDir": "<PROGRAMFILES>\\WinGovernor",
            "exeExists": True,
            "fileVersion": "2.6.4",
            "sha256": "a" * 64,
            "aclProtected": True,
            "staleFiles": [],
            "uninstallEntry": {
                "DisplayName": "WinGovernor",
                "DisplayVersion": "2.6.4",
                "InstallDate": "20261212",
                "UninstallString": "\"<PROGRAMFILES>\\WinGovernor\\WinGovernor.exe\" --uninstall",
            },
            "shortcuts": [
                {
                    "scope": "CommonPrograms",
                    "name": "WinGovernor.lnk",
                    "target": "<PROGRAMFILES>\\WinGovernor\\WinGovernor.exe",
                }
            ],
            "scheduledTasks": {
                "WinGovernor_Autostart": {
                    "exists": True,
                    "enabled": True,
                    "execute": "<PROGRAMFILES>\\WinGovernor\\WinGovernor.exe",
                    "arguments": "--autostart",
                    "workingDirectory": "<PROGRAMFILES>\\WinGovernor",
                },
                "NovaOptimizer_Autostart": {
                    "exists": False,
                    "enabled": False,
                    "execute": None,
                    "arguments": None,
                    "workingDirectory": None,
                },
            },
            "legacyRunEntries": {"WinGovernor": None, "NovaOptimizer": None},
        },
        "registry": {
            "tweaks": {
                "GameDVR": {"GameDVR_Enabled": 1, "AllowGameDVR": None},
                "NetworkThrottling": {"NetworkThrottlingIndex": 10},
                "SystemResponsiveness": {"SystemResponsiveness": 20},
                "Telemetry": {"AllowTelemetry": None},
                "SchedulerMmcssLatency": {"Win32PrioritySeparation": 2},
                "WifiAdapters": [],
            },
            "winGovernorHklm": {
                "originalsKeys": [],
                "pausedServices": [],
                "validationCanary": None,
            },
            "winGovernorHkcu": {
                "telemetryInstallIdPresent": False,
                "values": {"Theme": "Dark"},
            },
        },
        "services": {
            "DiagTrack": {"exists": True, "startType": 2, "status": "Running"},
            "SysMain": {"exists": True, "startType": 2, "status": "Running"},
        },
        "power": {
            "activeSchemeGuid": "381b4222-f694-41f0-9685-ff5bb260df2e",
            "activeSchemeName": "Balanced",
            "acMinProcessorStatePercent": 5,
        },
        "runtime": {
            "runningProcessCount": 0,
            "crashLogExists": False,
            "crashLogLines": 0,
            "hangLogExists": False,
            "hangLogLines": 0,
            "diagnosticsMemory": {"status": "ok", "inUseBytes": 4000 * 1024 * 1024},
            "diagnosticsHangs": {"status": "ok", "records": []},
        },
    }


def write_json(path: Path, data: dict) -> Path:
    path.write_text(json.dumps(data, indent=2), encoding="utf-8")
    return path


def run_kit(*args: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [sys.executable, str(KIT), *args],
        capture_output=True,
        text=True,
        timeout=20,
        check=False,
    )


class RecoveryKitTests(unittest.TestCase):
    def test_rehearse_snapshot_passes_when_canary_reverts_cleanly(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base = make_snapshot("baseline")
            mutated = copy.deepcopy(base)
            mutated["label"] = "mutated"
            mutated["registry"]["winGovernorHklm"]["validationCanary"] = "canary-1"
            restored = copy.deepcopy(base)
            restored["label"] = "post-restore"

            res = run_kit(
                "rehearse-snapshot",
                "--baseline",
                str(write_json(root / "b.json", base)),
                "--mutated",
                str(write_json(root / "m.json", mutated)),
                "--restored",
                str(write_json(root / "r.json", restored)),
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            self.assertIn("PASS", res.stdout)

    def test_rehearse_snapshot_fails_on_noop_mutation_or_residual_drift(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base = make_snapshot("baseline")
            noop = copy.deepcopy(base)
            restored_dirty = copy.deepcopy(base)
            restored_dirty["registry"]["winGovernorHklm"]["validationCanary"] = "leftover"

            res_noop = run_kit(
                "rehearse-snapshot",
                "--baseline",
                str(write_json(root / "b.json", base)),
                "--mutated",
                str(write_json(root / "noop.json", noop)),
                "--restored",
                str(write_json(root / "r_clean.json", base)),
            )
            self.assertNotEqual(res_noop.returncode, 0)

            mutated = copy.deepcopy(base)
            mutated["registry"]["winGovernorHklm"]["validationCanary"] = "canary-1"
            res_dirty = run_kit(
                "rehearse-snapshot",
                "--baseline",
                str(root / "b.json"),
                "--mutated",
                str(write_json(root / "m.json", mutated)),
                "--restored",
                str(write_json(root / "r_dirty.json", restored_dirty)),
            )
            self.assertNotEqual(res_dirty.returncode, 0)

    def test_diff_detects_post_reboot_recovery_and_drift_failures(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            before = make_snapshot("before")
            after_dirty = copy.deepcopy(before)
            after_dirty["registry"]["winGovernorHklm"]["pausedServices"] = ["SysMain"]
            after_dirty["services"]["SysMain"]["status"] = "Stopped"
            after_reboot = copy.deepcopy(before)

            res_ok = run_kit(
                "diff",
                "--scenario",
                "interrupted-boost",
                "--before",
                str(write_json(root / "before.json", before)),
                "--after",
                str(write_json(root / "after.json", after_dirty)),
                "--after-reboot",
                str(write_json(root / "reboot.json", after_reboot)),
            )
            self.assertEqual(res_ok.returncode, 0, res_ok.stdout + res_ok.stderr)
            self.assertIn("Recovered after reboot       : 2", res_ok.stdout)

            still_dirty = copy.deepcopy(after_dirty)
            still_dirty["install"]["staleFiles"] = ["WinGovernor.exe.bak"]
            res_fail = run_kit(
                "diff",
                "--scenario",
                "interrupted-boost",
                "--before",
                str(root / "before.json"),
                "--after",
                str(root / "after.json"),
                "--after-reboot",
                str(write_json(root / "still_dirty.json", still_dirty)),
            )
            self.assertNotEqual(res_fail.returncode, 0)
            self.assertIn("PausedServices recovery list is not empty", res_fail.stdout)
            self.assertIn("Stale installer/updater files remain", res_fail.stdout)

    def test_diff_uninstall_revert_scenario(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            before = make_snapshot("before")
            uninstalled = copy.deepcopy(before)
            uninstalled["install"]["exeExists"] = False
            uninstalled["install"]["fileVersion"] = None
            uninstalled["install"]["sha256"] = None
            uninstalled["install"]["aclProtected"] = None
            uninstalled["install"]["uninstallEntry"] = None
            uninstalled["install"]["shortcuts"] = []
            uninstalled["install"]["scheduledTasks"]["WinGovernor_Autostart"] = {
                "exists": False,
                "enabled": False,
                "execute": None,
                "arguments": None,
                "workingDirectory": None,
            }
            uninstalled["registry"]["winGovernorHkcu"] = {
                "telemetryInstallIdPresent": False,
                "values": {},
            }

            res_ok = run_kit(
                "diff",
                "--scenario",
                "uninstall-revert",
                "--before",
                str(write_json(root / "before.json", before)),
                "--after",
                str(write_json(root / "uninstalled.json", uninstalled)),
            )
            self.assertEqual(res_ok.returncode, 0, res_ok.stdout + res_ok.stderr)

            leftover = copy.deepcopy(uninstalled)
            leftover["install"]["uninstallEntry"] = {"DisplayName": "WinGovernor"}
            res_fail = run_kit(
                "diff",
                "--scenario",
                "uninstall-revert",
                "--before",
                str(root / "before.json"),
                "--after",
                str(write_json(root / "leftover.json", leftover)),
            )
            self.assertNotEqual(res_fail.returncode, 0)

    def test_endurance_check_passes_and_catches_leaks(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cp_dir = root / "cps"
            cp_dir.mkdir()
            cp1 = make_snapshot("cp1", "2026-12-12T10:00:00+00:00")
            cp2 = make_snapshot("cp2", "2026-12-12T10:15:00+00:00")
            cp1["runtime"]["runningProcessCount"] = cp2["runtime"]["runningProcessCount"] = 1
            cp2["runtime"]["diagnosticsMemory"]["inUseBytes"] = 4020 * 1024 * 1024
            write_json(cp_dir / "checkpoint-001.json", cp1)
            write_json(cp_dir / "checkpoint-002.json", cp2)

            res_ok = run_kit(
                "endurance-check",
                "--checkpoints",
                str(cp_dir),
                "--max-memory-growth-mb",
                "50",
            )
            self.assertEqual(res_ok.returncode, 0, res_ok.stdout + res_ok.stderr)

            cp3 = make_snapshot("cp3", "2026-12-12T10:30:00+00:00")
            cp3["runtime"]["runningProcessCount"] = 1
            cp3["runtime"]["crashLogLines"] = 1
            cp3["runtime"]["diagnosticsMemory"]["inUseBytes"] = 4200 * 1024 * 1024
            write_json(cp_dir / "checkpoint-003.json", cp3)
            res_fail = run_kit(
                "endurance-check",
                "--checkpoints",
                str(cp_dir),
                "--max-memory-growth-mb",
                "50",
            )
            self.assertNotEqual(res_fail.returncode, 0)
            self.assertIn("crash.log increased", res_fail.stdout)
            self.assertIn("In-use memory grew", res_fail.stdout)

    def _endurance(self, mutate, *extra: str) -> subprocess.CompletedProcess[str]:
        """Run endurance-check on two healthy checkpoints after mutate(cp1, cp2)."""
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cps = [make_snapshot(f"cp{i}", f"2026-12-12T10:0{i}:00+00:00") for i in (1, 2)]
            for cp in cps:
                cp["runtime"]["runningProcessCount"] = 1
            mutate(*cps)
            for i, cp in enumerate(cps, 1):
                write_json(root / f"checkpoint-00{i}.json", cp)
            return run_kit("endurance-check", "--checkpoints", str(root), *extra)

    def _diff(self, mutate, scenario: str = "none") -> subprocess.CompletedProcess[str]:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            before, after = make_snapshot("before"), make_snapshot("after")
            mutate(before, after)
            return run_kit(
                "diff",
                "--scenario",
                scenario,
                "--before",
                str(write_json(root / "before.json", before)),
                "--after",
                str(write_json(root / "after.json", after)),
            )

    def test_windows_managed_service_changes_are_not_drift(self):
        def windows_noise(before, after):
            before["services"]["BITS"] = {"exists": True, "startType": 3, "status": "Running"}
            after["services"]["BITS"] = {"exists": True, "startType": 2, "status": "Stopped"}
            before["services"]["edgeupdate"] = {"exists": True, "startType": 2, "status": "Running"}
            after["services"]["edgeupdate"] = {"exists": True, "startType": 2, "status": "Stopped"}
            before["services"]["WerSvc"] = {"exists": True, "startType": 3, "status": "Running"}
            after["services"]["WerSvc"] = {"exists": True, "startType": 3, "status": "Stopped"}

        res = self._diff(windows_noise)
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)

        # Start types WinGovernor writes, and a disabled BITS, still count.
        for name, start_after in (("edgeupdate", 3), ("BITS", 4), ("SysMain", 3), ("WerSvc", 3)):

            def changed(before, after, name=name, start_after=start_after):
                before["services"][name] = {"exists": True, "startType": 2, "status": "Running"}
                after["services"][name] = {"exists": True, "startType": start_after, "status": "Running"}

            res = self._diff(changed)
            self.assertIn(f"services.{name}.startType", res.stdout)
            self.assertNotEqual(res.returncode, 0)

    def test_diff_ignores_process_count_and_ui_bookkeeping(self):
        def noise(before, after):
            before["runtime"]["runningProcessCount"] = 1
            before["registry"]["winGovernorHkcu"]["values"] = {}
            after["registry"]["winGovernorHkcu"]["values"] = {"PinTip": 1, "AnnouncedUpdate": "2.6.5"}

        res = self._diff(noise)
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)

    def test_endurance_counts_new_hang_records(self):
        old = {"timestamp": "2026-12-12T09:00:00+00:00", "pid": 10}
        new = {"timestamp": "2026-12-12T10:01:30+00:00", "pid": 11}

        def same(cp1, cp2):
            cp1["runtime"]["diagnosticsHangs"]["records"] = [old]
            cp2["runtime"]["diagnosticsHangs"]["records"] = [old]

        self.assertEqual(self._endurance(same).returncode, 0)

        # The CLI caps the list, so a new hang can replace an old one without changing the length.
        def replaced(cp1, cp2):
            cp1["runtime"]["diagnosticsHangs"]["records"] = [old]
            cp2["runtime"]["diagnosticsHangs"]["records"] = [new]

        res = self._endurance(replaced)
        self.assertNotEqual(res.returncode, 0)
        self.assertIn("1 new hang", res.stdout)

    def test_endurance_memory_gate_fails_without_samples(self):
        def no_memory(cp1, cp2):
            cp2["runtime"]["diagnosticsMemory"] = None

        self.assertEqual(self._endurance(no_memory).returncode, 0)
        res = self._endurance(no_memory, "--max-memory-growth-mb", "50")
        self.assertNotEqual(res.returncode, 0)
        self.assertIn("Memory growth gate", res.stdout)

    def test_endurance_fails_when_app_is_not_running(self):
        def died(cp1, cp2):
            cp2["runtime"]["runningProcessCount"] = 0

        res = self._endurance(died)
        self.assertNotEqual(res.returncode, 0)
        self.assertIn("not running at checkpoint(s): checkpoint-002.json", res.stdout)

    def test_endurance_ignores_other_json_in_checkpoint_folder(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for i in (1, 2):
                cp = make_snapshot(f"cp{i}", f"2026-12-12T10:0{i}:00+00:00")
                cp["runtime"]["runningProcessCount"] = 1
                write_json(root / f"checkpoint-00{i}.json", cp)
            write_json(root / "report.json", {"status": "pass"})
            res = run_kit("endurance-check", "--checkpoints", str(root))
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)

    def test_live_compatibility_matrix_is_valid_and_in_sync(self):
        res_val = run_kit("matrix", "--file", str(MATRIX_JSON), "validate")
        self.assertEqual(res_val.returncode, 0, res_val.stdout + res_val.stderr)

        res_chk = run_kit(
            "matrix",
            "--file",
            str(MATRIX_JSON),
            "render",
            "--output",
            str(MATRIX_MD),
            "--check",
        )
        self.assertEqual(res_chk.returncode, 0, res_chk.stdout + res_chk.stderr)

    def test_matrix_record_updates_copy(self):
        with tempfile.TemporaryDirectory() as tmp:
            copy_json = Path(tmp) / "matrix.json"
            copy_json.write_text(MATRIX_JSON.read_text(encoding="utf-8"), encoding="utf-8")
            res = run_kit(
                "matrix",
                "--file",
                str(copy_json),
                "record",
                "--env",
                "win11-x64-vm",
                "--feature",
                "clean-install-acl",
                "--status",
                "pass",
                "--commit-sha",
                "1488757",
                "--version",
                "2.6.1",
                "--sha256",
                "b" * 64,
                "--tested-at",
                "2026-12-12T15:00:00Z",
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            updated = json.loads(copy_json.read_text(encoding="utf-8"))
            row = next(
                r
                for r in updated["results"]
                if r["environmentId"] == "win11-x64-vm" and r["featureId"] == "clean-install-acl"
            )
            self.assertEqual(row["status"], "pass")

    def test_render_evidence_and_fail_closed_privacy_gate(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            bundle = {
                "feature": "Uninstaller",
                "scenario": "uninstall-revert",
                "issue": "#115",
                "commitSha": "1488757",
                "channel": "Stable",
                "version": "2.6.4",
                "sha256": "c" * 64,
                "osEdition": "Windows 11 Pro",
                "osBuild": "26100",
                "architecture": "x64",
                "hardwareClass": "Virtual Machine",
                "drivers": ["Net: Intel 1.0"],
                "environmentType": "Disposable VirtualBox VM",
                "workload": "Install -> Tweak -> Uninstall",
                "powerSource": "AC",
                "testSettings": "Default",
                "expectedResult": "Clean removal and restored tweaks.",
                "observedResult": "Removed cleanly with zero drift.",
                "status": "pass",
                "recoveryResult": "Verified against <PROGRAMFILES>\\WinGovernor.",
                "sanitizedLogs": ["diff status=pass"],
            }
            out_md = root / "evidence.md"
            res_ok = run_kit(
                "render-evidence",
                "--input",
                str(write_json(root / "bundle.json", bundle)),
                "--output",
                str(out_md),
            )
            self.assertEqual(res_ok.returncode, 0, res_ok.stdout + res_ok.stderr)
            text = out_md.read_text(encoding="utf-8")
            self.assertIn("Validation Evidence: Uninstaller", text)

            # Fail closed on raw user path
            bad_path_bundle = copy.deepcopy(bundle)
            bad_path_bundle["recoveryResult"] = "Checked C:\\Users\\alice\\AppData\\Local\\WinGovernor"
            blocked_md = root / "blocked1.md"
            res_bad_path = run_kit(
                "render-evidence",
                "--input",
                str(write_json(root / "bad_path.json", bad_path_bundle)),
                "--output",
                str(blocked_md),
            )
            self.assertNotEqual(res_bad_path.returncode, 0)
            self.assertFalse(blocked_md.exists())

            # Fail closed on raw TelemetryInstallId
            bad_id_bundle = copy.deepcopy(bundle)
            bad_id_bundle["sanitizedLogs"] = ["TelemetryInstallId=0123456789abcdef0123456789abcdef"]
            res_bad_id = run_kit(
                "render-evidence",
                "--input",
                str(write_json(root / "bad_id.json", bad_id_bundle)),
                "--output",
                str(root / "blocked2.md"),
            )
            self.assertNotEqual(res_bad_id.returncode, 0)

            # Fail closed on synthetic SHA token (assembled dynamically)
            bad_sha_bundle = copy.deepcopy(bundle)
            bad_sha_bundle["observedResult"] = "Tested build " + "dummy_" + "sha"
            res_bad_sha = run_kit(
                "render-evidence",
                "--input",
                str(write_json(root / "bad_sha.json", bad_sha_bundle)),
                "--output",
                str(root / "blocked3.md"),
            )
            self.assertNotEqual(res_bad_sha.returncode, 0)

    @unittest.skipUnless(sys.platform == "win32", "PowerShell AST parser check runs on Windows")
    def test_powershell_scripts_parse_cleanly(self):
        ps_scripts = [
            ROOT / "scripts" / "validation" / "Invoke-WinGovernorSnapshot.ps1",
            ROOT / "scripts" / "validation" / "Run-RecoveryRehearsal.ps1",
        ]
        for script_path in ps_scripts:
            self.assertTrue(script_path.exists(), f"Missing script: {script_path}")
            cmd = (
                "$errors = $null; $tokens = $null; "
                f"[void][System.Management.Automation.Language.Parser]::ParseFile('{script_path}', [ref]$tokens, [ref]$errors); "
                "if ($errors -and $errors.Count -gt 0) { $errors | ForEach-Object { Write-Error $_.Message }; exit 1 }"
            )
            res = subprocess.run(
                ["powershell", "-NoProfile", "-Command", cmd],
                capture_output=True,
                text=True,
                timeout=15,
                check=False,
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)


if __name__ == "__main__":
    unittest.main()
