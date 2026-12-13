import copy
import hashlib
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
GATE = ROOT / "scripts" / "validation" / "release_gate.py"
LIVE_MATRIX = ROOT / "docs" / "testing" / "compatibility-matrix.json"


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest().lower()


def write_csproj(path: Path, version: str = "2.6.5") -> Path:
    path.write_text(
        f"<Project><PropertyGroup><Version>{version}</Version></PropertyGroup></Project>\n",
        encoding="utf-8",
    )
    return path


def create_artifacts(root: Path) -> tuple[Path, str, str]:
    art_dir = root / "artifacts"
    x64_dir = art_dir / "win-x64"
    x86_dir = art_dir / "win-x86"
    x64_dir.mkdir(parents=True, exist_ok=True)
    x86_dir.mkdir(parents=True, exist_ok=True)

    x64_bytes = b"wingovernor-x64-candidate-binary"
    x86_bytes = b"wingovernor-x86-candidate-binary"
    x64_sha = sha256_bytes(x64_bytes)
    x86_sha = sha256_bytes(x86_bytes)

    (x64_dir / "WinGovernor.exe").write_bytes(x64_bytes)
    (x64_dir / "WinGovernor.exe.sha256").write_text(x64_sha, encoding="ascii")
    (x86_dir / "WinGovernor-x86.exe").write_bytes(x86_bytes)
    (x86_dir / "WinGovernor-x86.exe.sha256").write_text(x86_sha, encoding="ascii")
    return art_dir, x64_sha, x86_sha


def make_manifest(x64_sha: str, x86_sha: str, version: str = "2.6.5") -> dict:
    return {
        "schemaVersion": 1,
        "version": version,
        "candidateCommitSha": "2f63214",
        "artifacts": {
            "win-x64": {"filename": "WinGovernor.exe", "sha256": x64_sha},
            "win-x86": {"filename": "WinGovernor-x86.exe", "sha256": x86_sha},
        },
        "evidence": [
            {
                "environmentType": "vm",
                "environmentId": "win11-x64-vm",
                "architecture": "x64",
                "osEdition": "Windows 11 Pro",
                "osBuild": "26100",
                "artifactSha256": x64_sha,
                "scenarios": ["clean-install-acl", "uninstall-revert"],
                "status": "pass",
                "recoveryVerified": True,
                "noCrashOrDataLoss": True,
                "issueRef": "#141",
            },
            {
                "environmentType": "physical",
                "environmentId": "win11-x64-laptop-26300",
                "architecture": "x64",
                "osEdition": "Windows 11 Home Single Language",
                "osBuild": "26300",
                "artifactSha256": x64_sha,
                "scenarios": ["tweak-apply-revert", "turbo-boost-recovery"],
                "status": "pass",
                "recoveryVerified": True,
                "noCrashOrDataLoss": True,
                "issueRef": "#140",
            },
        ],
    }


def write_json(path: Path, data: dict) -> Path:
    path.write_text(json.dumps(data, indent=2), encoding="utf-8")
    return path


def run_gate(*args: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [sys.executable, str(GATE), *args],
        capture_output=True,
        text=True,
        timeout=20,
        check=False,
    )


class ReleaseGateTests(unittest.TestCase):
    def test_classify_changes_detects_sensitive_areas_and_docs_only(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp) / "cls.json"
            res = run_gate(
                "classify-changes",
                "--files",
                "Services/SystemTweakService.cs",
                "Services/StartupManagerService.cs",
                "install.ps1",
                "Services/UpdateService.cs",
                "--json-out",
                str(out),
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            report = json.loads(out.read_text(encoding="utf-8"))
            self.assertEqual(report["changedAreas"], ["install", "optimization", "startup", "updates"])
            self.assertTrue(report["requiresDeviceEvidence"])

            docs_out = Path(tmp) / "docs.json"
            res_docs = run_gate(
                "classify-changes",
                "--files",
                "README.md",
                "docs/testing/validation.md",
                "--json-out",
                str(docs_out),
            )
            self.assertEqual(res_docs.returncode, 0)
            docs_report = json.loads(docs_out.read_text(encoding="utf-8"))
            self.assertEqual(docs_report["changedAreas"], [])
            self.assertFalse(docs_report["requiresDeviceEvidence"])

    def test_verify_manifest_passes_with_valid_evidence_matrix_and_artifacts(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            art_dir, x64_sha, x86_sha = create_artifacts(root)
            csproj = write_csproj(root / "WinGovernor.csproj", "2.6.5")
            manifest = write_json(root / "v2.6.5.json", make_manifest(x64_sha, x86_sha))

            res = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(manifest),
                "--csproj",
                str(csproj),
                "--matrix",
                str(LIVE_MATRIX),
                "--changed-file",
                "Services/UpdateService.cs",
                "--artifact-dir",
                str(art_dir),
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            self.assertIn("PASS", res.stdout)

    def test_verify_manifest_passes_docs_only_without_device_evidence(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            art_dir, x64_sha, x86_sha = create_artifacts(root)
            csproj = write_csproj(root / "WinGovernor.csproj", "2.6.5")
            manifest_data = make_manifest(x64_sha, x86_sha)
            manifest_data["evidence"] = []
            manifest = write_json(root / "v2.6.5.json", manifest_data)

            res = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(manifest),
                "--csproj",
                str(csproj),
                "--changed-file",
                "README.md",
                "--artifact-dir",
                str(art_dir),
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)

    def test_verify_manifest_rejects_missing_evidence_or_csproj_mismatch(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            art_dir, x64_sha, x86_sha = create_artifacts(root)
            csproj = write_csproj(root / "WinGovernor.csproj", "2.6.4")
            base = make_manifest(x64_sha, x86_sha)

            # Missing manifest
            res_missing = run_gate("verify-manifest", "--version", "2.6.5", "--manifest", str(root / "none.json"))
            self.assertNotEqual(res_missing.returncode, 0)

            # Version mismatch with .csproj
            m_path = write_json(root / "m.json", base)
            res_ver = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(m_path),
                "--csproj",
                str(csproj),
                "--changed-file",
                "README.md",
            )
            self.assertNotEqual(res_ver.returncode, 0)
            self.assertIn("does not match 2.6.5", res_ver.stdout)

            # Missing physical device evidence for sensitive change
            csproj_ok = write_csproj(root / "WinGovernorOk.csproj", "2.6.5")
            vm_only = copy.deepcopy(base)
            vm_only["evidence"] = [e for e in vm_only["evidence"] if e["environmentType"] == "vm"]
            res_no_phys = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(write_json(root / "vm_only.json", vm_only)),
                "--csproj",
                str(csproj_ok),
                "--changed-file",
                "Services/RamOptimizerService.cs",
            )
            self.assertNotEqual(res_no_phys.returncode, 0)
            self.assertIn("physical-device evidence", res_no_phys.stdout)

            # Missing VM evidence for sensitive change
            phys_only = copy.deepcopy(base)
            phys_only["evidence"] = [e for e in phys_only["evidence"] if e["environmentType"] == "physical"]
            res_no_vm = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(write_json(root / "phys_only.json", phys_only)),
                "--csproj",
                str(csproj_ok),
                "--changed-file",
                "Services/StartupManagerService.cs",
            )
            self.assertNotEqual(res_no_vm.returncode, 0)
            self.assertIn("VM evidence", res_no_vm.stdout)

            # Failed recovery flag
            bad_rec = copy.deepcopy(base)
            bad_rec["evidence"][0]["recoveryVerified"] = False
            res_rec = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(write_json(root / "bad_rec.json", bad_rec)),
                "--changed-file",
                "install.ps1",
                "--artifact-dir",
                str(art_dir),
            )
            self.assertNotEqual(res_rec.returncode, 0)
            self.assertIn("did not verify recovery", res_rec.stdout)

    def test_verify_manifest_rejects_mismatched_artifacts_matrix_fail_and_leaks(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            art_dir, x64_sha, x86_sha = create_artifacts(root)
            base = make_manifest(x64_sha, x86_sha)
            manifest = write_json(root / "m.json", base)

            # Evidence artifactSha256 mismatch
            bad_ev_sha = copy.deepcopy(base)
            bad_ev_sha["evidence"][0]["artifactSha256"] = "0" * 64
            res_ev_sha = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(write_json(root / "bad_ev_sha.json", bad_ev_sha)),
                "--changed-file",
                "install.ps1",
            )
            self.assertNotEqual(res_ev_sha.returncode, 0)
            self.assertIn("does not match approved win-x64 digest", res_ev_sha.stdout)

            # Matrix failure for candidate SHA
            matrix = json.loads(LIVE_MATRIX.read_text(encoding="utf-8"))
            matrix["results"][0]["status"] = "fail"
            matrix["results"][0]["commitSha"] = "2f63214"
            matrix["results"][0]["artifactSha256"] = x64_sha
            matrix["results"][0]["testedAtUtc"] = "2026-12-13T05:00:00Z"
            bad_matrix = write_json(root / "matrix.json", matrix)
            res_matrix = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(manifest),
                "--matrix",
                str(bad_matrix),
                "--changed-file",
                "README.md",
            )
            self.assertNotEqual(res_matrix.returncode, 0)
            self.assertIn("Compatibility matrix records a failure", res_matrix.stdout)

            # Privacy leak or synthetic SHA token (assembled dynamically)
            leaky = copy.deepcopy(base)
            leaky["notes"] = "C:\\Users\\alice\\Desktop\\build and " + "dummy_" + "sha"
            res_leak = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(write_json(root / "leaky.json", leaky)),
                "--changed-file",
                "README.md",
            )
            self.assertNotEqual(res_leak.returncode, 0)

            # Tampered binary SHA-256
            (art_dir / "win-x64" / "WinGovernor.exe").write_bytes(b"tampered-binary")
            res_tampered = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(manifest),
                "--changed-file",
                "README.md",
                "--artifact-dir",
                str(art_dir),
            )
            self.assertNotEqual(res_tampered.returncode, 0)
            self.assertIn("does not match approved manifest SHA-256", res_tampered.stdout)

            # Restore binary, tamper sidecar .sha256
            (art_dir / "win-x64" / "WinGovernor.exe").write_bytes(b"wingovernor-x64-candidate-binary")
            (art_dir / "win-x64" / "WinGovernor.exe.sha256").write_text("f" * 64, encoding="ascii")
            res_sidecar = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(manifest),
                "--changed-file",
                "README.md",
                "--artifact-dir",
                str(art_dir),
            )
            self.assertNotEqual(res_sidecar.returncode, 0)
            self.assertIn("does not match binary", res_sidecar.stdout)

            # Missing win-x86 binary
            (art_dir / "win-x64" / "WinGovernor.exe.sha256").write_text(x64_sha, encoding="ascii")
            (art_dir / "win-x86" / "WinGovernor-x86.exe").unlink()
            res_missing_x86 = run_gate(
                "verify-manifest",
                "--version",
                "2.6.5",
                "--manifest",
                str(manifest),
                "--changed-file",
                "README.md",
                "--artifact-dir",
                str(art_dir),
            )
            self.assertNotEqual(res_missing_x86.returncode, 0)
            self.assertIn("Missing candidate binary for win-x86", res_missing_x86.stdout)


if __name__ == "__main__":
    unittest.main()
