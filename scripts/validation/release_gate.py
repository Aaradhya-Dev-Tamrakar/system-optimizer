#!/usr/bin/env python3
"""
Stable promotion gate for WinGovernor (#143).

Verifies that Stable release promotions (vX.Y.Z):
1. Match the approved release evidence manifest and WinGovernor.csproj version.
2. Include passing VM and physical-device evidence when optimization, startup,
   installation, or update code changed since the previous Stable release.
3. Have zero failures in docs/testing/compatibility-matrix.json for the candidate.
4. Match the exact SHA-256 digests of the candidate win-x64 and win-x86 binaries
   (and fail closed on any missing, tampered, or mismatched artifact/evidence).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

VALIDATION_DIR = Path(__file__).resolve().parent
if str(VALIDATION_DIR) not in sys.path:
    sys.path.insert(0, str(VALIDATION_DIR))

from recovery_kit import (
    HEX_SHA256_RE,
    HEX_SHA_SHORT_RE,
    find_privacy_or_integrity_violations,
    load_json,
    validate_matrix_data,
    write_json,
)

SENSITIVE_AREAS: dict[str, set[str]] = {
    "optimization": {
        "Services/RamOptimizerService.cs",
        "Services/CpuOptimizerService.cs",
        "Services/TurboBoostService.cs",
        "Services/SystemTweakService.cs",
        "Services/PowerPlanService.cs",
        "Services/TweakSnapshot.cs",
        "Services/PausedServices.cs",
        "Native/MemoryStatusReader.cs",
        "Native/StandbyMemoryCounters.cs",
        "Native/NativeMethods.cs",
        "Native/SystemProcessAllowlist.cs",
        "optimize-services.ps1",
    },
    "startup": {
        "Services/StartupManagerService.cs",
        "Services/ShellShortcuts.cs",
        "App.xaml.cs",
    },
    "install": {
        "install.ps1",
        "Services/Installer.cs",
        "Services/ManagedInstall.cs",
        "Services/Uninstaller.cs",
        "SetupWindow.xaml",
        "SetupWindow.xaml.cs",
        "app.manifest",
        "WinGovernor.csproj",
        "Publish-Release.bat",
    },
    "updates": {
        "Services/UpdateService.cs",
        ".github/workflows/release.yml",
        "scripts/release-plan.sh",
    },
}

EXPECTED_ARTIFACTS = {
    "win-x64": "WinGovernor.exe",
    "win-x86": "WinGovernor-x86.exe",
}

STABLE_VERSION_RE = re.compile(r"^\d+\.\d+\.\d+$")


def _normalize_repo_path(path: str) -> str:
    norm = path.strip().replace("\\", "/")
    while norm.startswith("./"):
        norm = norm[2:]
    return norm


def classify_changed_files(files: list[str]) -> dict[str, Any]:
    area_files: dict[str, list[str]] = {}
    for raw in files:
        norm = _normalize_repo_path(raw)
        if not norm:
            continue
        for area, paths in SENSITIVE_AREAS.items():
            if norm in paths:
                area_files.setdefault(area, []).append(norm)

    changed_areas = sorted(area_files.keys())
    return {
        "changedAreas": changed_areas,
        "areaFiles": {area: sorted(set(items)) for area, items in sorted(area_files.items())},
        "requiresDeviceEvidence": len(changed_areas) > 0,
    }


def _git_diff_files(base_ref: str, head_ref: str) -> list[str]:
    result = subprocess.run(
        ["git", "diff", "--name-only", f"{base_ref}..{head_ref}"],
        capture_output=True,
        text=True,
        timeout=20,
        check=False,
    )
    if result.returncode != 0:
        raise RuntimeError(f"git diff {base_ref}..{head_ref} failed: {result.stderr.strip()}")
    return [line.strip() for line in result.stdout.splitlines() if line.strip()]


def _read_csproj_version(csproj_path: Path) -> str:
    tree = ET.parse(csproj_path)
    root = tree.getroot()
    for elem in root.iter():
        tag = elem.tag.split("}")[-1]
        if tag == "Version" and elem.text:
            return elem.text.strip()
    raise ValueError(f"Could not find <Version> in {csproj_path}")


def _sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest().lower()


def _resolve_artifact_path(artifact_dir: Path, arch: str, filename: str) -> Path | None:
    nested = artifact_dir / arch / filename
    if nested.is_file():
        return nested
    flat = artifact_dir / filename
    if flat.is_file():
        return flat
    return None


def verify_manifest(
    version: str,
    manifest_path: Path,
    csproj_path: Path | None = None,
    matrix_path: Path | None = None,
    base_ref: str | None = None,
    head_ref: str | None = None,
    changed_files: list[str] | None = None,
    artifact_dir: Path | None = None,
) -> dict[str, Any]:
    errors: list[str] = []

    if not STABLE_VERSION_RE.match(version):
        errors.append(f"Expected Stable X.Y.Z version, got {version!r}.")

    if not manifest_path.is_file():
        return {
            "status": "fail",
            "version": version,
            "errors": [f"Release evidence manifest not found: {manifest_path}"],
        }

    manifest = load_json(manifest_path)
    if not isinstance(manifest, dict):
        return {
            "status": "fail",
            "version": version,
            "errors": ["Release evidence manifest must be a JSON object."],
        }

    if manifest.get("schemaVersion") != 1:
        errors.append(f"Unsupported manifest schemaVersion: {manifest.get('schemaVersion')!r}")

    manifest_version = str(manifest.get("version") or "")
    if manifest_version != version:
        errors.append(f"Manifest version {manifest_version!r} does not match expected version {version!r}.")

    if csproj_path is not None:
        try:
            csproj_version = _read_csproj_version(csproj_path)
            if csproj_version != version:
                errors.append(f"WinGovernor.csproj <Version> ({csproj_version}) does not match {version}.")
        except (OSError, ValueError, ET.ParseError) as exc:
            errors.append(f"Failed reading {csproj_path}: {exc}")

    candidate_sha = str(manifest.get("candidateCommitSha") or "").strip()
    if not HEX_SHA_SHORT_RE.match(candidate_sha):
        errors.append("candidateCommitSha must be an authentic 7-40 hex Git commit SHA.")

    artifacts = manifest.get("artifacts")
    approved_hashes: dict[str, str] = {}
    if not isinstance(artifacts, dict):
        errors.append("Manifest must contain an 'artifacts' object.")
    else:
        for arch, expected_filename in EXPECTED_ARTIFACTS.items():
            entry = artifacts.get(arch)
            if not isinstance(entry, dict):
                errors.append(f"Manifest artifacts missing required target {arch!r}.")
                continue
            fname = entry.get("filename")
            digest = str(entry.get("sha256") or "").lower()
            if fname != expected_filename:
                errors.append(f"Artifact {arch} filename must be {expected_filename!r}, got {fname!r}.")
            if not HEX_SHA256_RE.match(digest):
                errors.append(f"Artifact {arch} sha256 must be a 64-char hex digest.")
            else:
                approved_hashes[arch] = digest

    privacy_violations = find_privacy_or_integrity_violations(json.dumps(manifest))
    errors.extend(privacy_violations)

    classification: dict[str, Any]
    if changed_files is not None:
        classification = classify_changed_files(changed_files)
    elif base_ref and head_ref:
        try:
            diff_files = _git_diff_files(base_ref, head_ref)
            classification = classify_changed_files(diff_files)
        except RuntimeError as exc:
            errors.append(str(exc))
            classification = {"changedAreas": [], "areaFiles": {}, "requiresDeviceEvidence": True}
    else:
        declared = manifest.get("changedAreas")
        if not isinstance(declared, list):
            errors.append("Provide --base-ref/--head-ref, --changed-file, or manifest 'changedAreas'.")
            declared_areas: list[str] = []
        else:
            declared_areas = sorted({str(a) for a in declared})
            unknown = [a for a in declared_areas if a not in SENSITIVE_AREAS]
            if unknown:
                errors.append(f"Unknown changedAreas in manifest: {unknown}")
        classification = {
            "changedAreas": declared_areas,
            "areaFiles": {},
            "requiresDeviceEvidence": len(declared_areas) > 0,
        }

    evidence = manifest.get("evidence")
    vm_passes = 0
    physical_passes = 0
    if not isinstance(evidence, list):
        errors.append("Manifest must include an 'evidence' list.")
    else:
        required_keys = (
            "environmentType",
            "environmentId",
            "architecture",
            "osEdition",
            "osBuild",
            "artifactSha256",
            "scenarios",
            "status",
            "recoveryVerified",
            "noCrashOrDataLoss",
            "issueRef",
        )
        for idx, row in enumerate(evidence):
            if not isinstance(row, dict):
                errors.append(f"Evidence entry #{idx} must be an object.")
                continue
            missing = [k for k in required_keys if k not in row or row[k] in (None, "")]
            if missing:
                errors.append(f"Evidence entry #{idx} missing required field(s): {missing}")
                continue
            env_type = row["environmentType"]
            arch = row["architecture"]
            if env_type not in ("vm", "physical"):
                errors.append(f"Evidence entry #{idx} invalid environmentType: {env_type!r}")
            if arch not in ("x64", "x86"):
                errors.append(f"Evidence entry #{idx} invalid architecture: {arch!r}")
            if not isinstance(row["scenarios"], list) or not row["scenarios"]:
                errors.append(f"Evidence entry #{idx} must specify a non-empty scenarios list.")
            if row["status"] != "pass":
                errors.append(f"Evidence entry #{idx} ({row['environmentId']}) has non-pass status {row['status']!r}.")
            if row["recoveryVerified"] is not True:
                errors.append(f"Evidence entry #{idx} ({row['environmentId']}) did not verify recovery.")
            if row["noCrashOrDataLoss"] is not True:
                errors.append(f"Evidence entry #{idx} ({row['environmentId']}) reported crash or data loss.")

            row_sha = str(row["artifactSha256"]).lower()
            expected_arch_sha = approved_hashes.get(f"win-{arch}")
            if expected_arch_sha and row_sha != expected_arch_sha:
                errors.append(
                    f"Evidence entry #{idx} ({row['environmentId']}) artifactSha256 {row_sha} "
                    f"does not match approved win-{arch} digest {expected_arch_sha}."
                )

            if (
                row["status"] == "pass"
                and row["recoveryVerified"] is True
                and row["noCrashOrDataLoss"] is True
            ):
                if env_type == "vm":
                    vm_passes += 1
                elif env_type == "physical":
                    physical_passes += 1

    if classification["requiresDeviceEvidence"]:
        if vm_passes == 0:
            errors.append(
                "Changes affect sensitive areas "
                f"{classification['changedAreas']}, requiring at least one passing VM evidence entry."
            )
        if physical_passes == 0:
            errors.append(
                "Changes affect sensitive areas "
                f"{classification['changedAreas']}, requiring at least one passing physical-device evidence entry."
            )

    if matrix_path is not None:
        if not matrix_path.is_file():
            errors.append(f"Compatibility matrix not found: {matrix_path}")
        else:
            matrix_data = load_json(matrix_path)
            matrix_errors = validate_matrix_data(matrix_data)
            errors.extend(matrix_errors)
            approved_sha_set = set(approved_hashes.values())
            for row in matrix_data.get("results", []):
                row_sha = str(row.get("commitSha") or "").lower()
                row_art = str(row.get("artifactSha256") or "").lower()
                matches_candidate = (
                    (candidate_sha and row_sha and (
                        row_sha.startswith(candidate_sha.lower()) or candidate_sha.lower().startswith(row_sha)
                    ))
                    or (row_art in approved_sha_set)
                )
                if matches_candidate and row.get("status") == "fail":
                    errors.append(
                        f"Compatibility matrix records a failure for ({row.get('environmentId')}, {row.get('featureId')})."
                    )

    verified_artifacts: dict[str, str] = {}
    if artifact_dir is not None:
        if not artifact_dir.is_dir():
            errors.append(f"Artifact directory not found: {artifact_dir}")
        else:
            for arch, filename in EXPECTED_ARTIFACTS.items():
                expected_sha = approved_hashes.get(arch)
                bin_path = _resolve_artifact_path(artifact_dir, arch, filename)
                if bin_path is None:
                    errors.append(f"Missing candidate binary for {arch}: {filename} in {artifact_dir}")
                    continue
                sha_path = Path(str(bin_path) + ".sha256")
                if not sha_path.is_file():
                    errors.append(f"Missing candidate checksum file: {sha_path.name}")
                    continue

                actual_sha = _sha256_file(bin_path)
                sidecar_tokens = sha_path.read_text(encoding="utf-8").strip().split()
                sidecar_sha = sidecar_tokens[0].lower() if sidecar_tokens else ""

                if expected_sha and actual_sha != expected_sha:
                    errors.append(
                        f"Candidate binary {bin_path.name} SHA-256 ({actual_sha}) does not match "
                        f"approved manifest SHA-256 ({expected_sha})."
                    )
                if expected_sha and sidecar_sha != expected_sha:
                    errors.append(
                        f"Candidate checksum {sha_path.name} ({sidecar_sha}) does not match "
                        f"approved manifest SHA-256 ({expected_sha})."
                    )
                if actual_sha != sidecar_sha:
                    errors.append(
                        f"Candidate checksum {sha_path.name} ({sidecar_sha}) does not match binary ({actual_sha})."
                    )
                verified_artifacts[arch] = actual_sha

    return {
        "status": "pass" if not errors else "fail",
        "version": version,
        "candidateCommitSha": candidate_sha,
        "changedAreas": classification["changedAreas"],
        "requiresDeviceEvidence": classification["requiresDeviceEvidence"],
        "vmPasses": vm_passes,
        "physicalPasses": physical_passes,
        "verifiedArtifacts": verified_artifacts,
        "errors": errors,
    }


def cmd_classify_changes(args: argparse.Namespace) -> int:
    files = args.files if args.files is not None else _git_diff_files(args.base, args.head)
    report = classify_changed_files(files)
    if args.json_out:
        write_json(Path(args.json_out), report)
    print(f"Sensitive areas: {report['changedAreas']} (requiresDeviceEvidence={report['requiresDeviceEvidence']})")
    return 0


def cmd_verify_manifest(args: argparse.Namespace) -> int:
    report = verify_manifest(
        version=args.version,
        manifest_path=Path(args.manifest),
        csproj_path=Path(args.csproj) if args.csproj else None,
        matrix_path=Path(args.matrix) if args.matrix else None,
        base_ref=args.base_ref,
        head_ref=args.head_ref,
        changed_files=args.changed_file if args.changed_file else None,
        artifact_dir=Path(args.artifact_dir) if args.artifact_dir else None,
    )
    if args.json_out:
        write_json(Path(args.json_out), report)

    print(f"Stable promotion gate (v{report['version']}): {report['status'].upper()}")
    print(f"  Changed areas            : {report.get('changedAreas', [])}")
    print(f"  Device evidence required : {report.get('requiresDeviceEvidence')}")
    print(f"  VM passes                : {report.get('vmPasses', 0)}")
    print(f"  Physical passes          : {report.get('physicalPasses', 0)}")
    for err in report["errors"]:
        print(f"  [FAIL] {err}")
    return 0 if report["status"] == "pass" else 1


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="WinGovernor Stable promotion gate")
    sub = parser.add_subparsers(dest="command", required=True)

    p_cls = sub.add_parser("classify-changes", help="Classify changed files into sensitive validation areas")
    p_cls.add_argument("--base")
    p_cls.add_argument("--head", default="HEAD")
    p_cls.add_argument("--files", nargs="*")
    p_cls.add_argument("--json-out")

    p_ver = sub.add_parser("verify-manifest", help="Verify Stable release evidence manifest and candidate binaries")
    p_ver.add_argument("--version", required=True)
    p_ver.add_argument("--manifest", required=True)
    p_ver.add_argument("--csproj")
    p_ver.add_argument("--matrix")
    p_ver.add_argument("--base-ref")
    p_ver.add_argument("--head-ref")
    p_ver.add_argument("--changed-file", action="append", default=[])
    p_ver.add_argument("--artifact-dir")
    p_ver.add_argument("--json-out")

    return parser


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    if args.command == "classify-changes":
        return cmd_classify_changes(args)
    if args.command == "verify-manifest":
        return cmd_verify_manifest(args)
    return 1


if __name__ == "__main__":
    sys.exit(main())
