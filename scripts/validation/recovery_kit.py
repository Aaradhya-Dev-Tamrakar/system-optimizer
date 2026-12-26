#!/usr/bin/env python3
"""
Local recovery and compatibility validation kit for WinGovernor (#141).

Pure Python 3 standard-library CLI supporting:
- rehearse-snapshot: verify disposable VM snapshot restoration via canary & baseline parity
- diff: verify recovery and post-reboot state across lifecycle scenarios
- endurance-check: validate progressive endurance checkpoints and diagnostics growth
- matrix: validate, update, and deterministically render docs/testing/compatibility-matrix.md
- render-evidence: emit PR-ready Markdown matching docs/testing/validation.md with fail-closed PII checks
"""

from __future__ import annotations

import argparse
import json
import re
import statistics
import sys
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

VALID_SCENARIOS = (
    "none",
    "clean-install",
    "upgrade-rollback",
    "uninstall-revert",
    "interrupted-boost",
    "interrupted-tweak",
    "hardware-skip",
)

VALID_MATRIX_STATUSES = ("pass", "fail", "skipped_unsupported", "untested")

STATUS_LABELS = {
    "pass": "Pass",
    "fail": "Fail",
    "skipped_unsupported": "Skipped (Unsupported)",
    "untested": "Untested",
}

VOLATILE_PATHS = {
    "install.uninstallEntry.InstallDate",
    "registry.winGovernorHkcu.values.PinTip",
    "registry.winGovernorHkcu.values.AnnouncedUpdate",
}

SYNTHETIC_SHA_RE = re.compile(
    r"\b(?:rel\d+|upg\d+|xtool\d+|dummy_sha|fake_sha|placeholder_sha)\b",
    re.IGNORECASE,
)
RAW_WIN_USER_PATH_RE = re.compile(r"[A-Za-z]:\\Users\\[^\\/\s\"'`<>]+", re.IGNORECASE)
RAW_POSIX_USER_PATH_RE = re.compile(r"/(?:Users|home)/[^/\s\"'`<>]+")
TELEMETRY_ID_KV_RE = re.compile(
    r"(?:TelemetryInstallId|installId)\s*[:=]\s*['\"]?[0-9a-fA-F]{32}['\"]?",
    re.IGNORECASE,
)
SECRET_PATTERNS = (
    re.compile(r"AKIA[0-9A-Z]{16}"),
    re.compile(r"ghp_[A-Za-z0-9]{36}"),
    re.compile(r"github_pat_[A-Za-z0-9_]{20,}"),
    re.compile(r"AIza[0-9A-Za-z\-_]{35}"),
    re.compile(r"sk-[A-Za-z0-9]{20,}"),
)
EMAIL_RE = re.compile(r"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")
HEX_SHA_SHORT_RE = re.compile(r"^[0-9a-fA-F]{7,40}$")
HEX_SHA256_RE = re.compile(r"^[0-9a-fA-F]{64}$")


def load_json(path: Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8"))


def write_json(path: Path, payload: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8", newline="\n")


def find_privacy_or_integrity_violations(text: str) -> list[str]:
    violations: list[str] = []
    if RAW_WIN_USER_PATH_RE.search(text):
        violations.append("Raw Windows user profile path detected (must be sanitized to <USERPROFILE>).")
    if RAW_POSIX_USER_PATH_RE.search(text):
        violations.append("Raw POSIX user home path detected (must be sanitized to <USERPROFILE>).")
    if TELEMETRY_ID_KV_RE.search(text):
        violations.append("Raw TelemetryInstallId detected (omit install IDs from evidence).")
    if EMAIL_RE.search(text):
        violations.append("Email address detected (strip personal identifiers from evidence).")
    for pattern in SECRET_PATTERNS:
        if pattern.search(text):
            violations.append(f"Potential secret token detected ({pattern.pattern}).")
    if SYNTHETIC_SHA_RE.search(text):
        violations.append("Synthetic or placeholder SHA token detected.")
    return violations


def _flatten(value: Any, prefix: str, out: dict[str, Any]) -> None:
    if isinstance(value, dict):
        children = {(f"{prefix}.{key}" if prefix else str(key)): value[key] for key in sorted(value)}
        for volatile in VOLATILE_PATHS & children.keys():
            del children[volatile]
        if not children:
            out[prefix] = {}
        for child_prefix, child in children.items():
            _flatten(child, child_prefix, out)
    elif isinstance(value, list):
        if value and all(isinstance(item, dict) and "adapterIndex" in item for item in value):
            for item in sorted(value, key=lambda x: str(x["adapterIndex"])):
                idx = str(item["adapterIndex"])
                _flatten(item, f"{prefix}[{idx}]", out)
        elif value and all(isinstance(item, dict) and {"scope", "name"}.issubset(item.keys()) for item in value):
            norm = sorted(value, key=lambda x: (str(x.get("scope", "")), str(x.get("name", "")), str(x.get("target", ""))))
            out[prefix] = norm
        else:
            out[prefix] = value
    else:
        out[prefix] = value


def extract_tracked_state(snapshot: dict[str, Any]) -> dict[str, Any]:
    tracked: dict[str, Any] = {}
    for section in ("install", "registry", "services", "power"):
        if section in snapshot:
            _flatten(snapshot[section], section, tracked)

    runtime = snapshot.get("runtime") or {}
    if "crashLogLines" in runtime:
        tracked["runtime.crashLogLines"] = runtime["crashLogLines"]
    if "hangLogLines" in runtime:
        tracked["runtime.hangLogLines"] = runtime["hangLogLines"]
    return tracked


def _is_windows_managed_change(key: str, before: Any, after: Any) -> bool:
    """Windows changes these by itself, with or without WinGovernor installed."""
    parts = key.split(".")
    if len(parts) != 3 or parts[0] != "services":
        return False
    name, field = parts[1].lower(), parts[2]
    if field == "status":
        return name in ("bits", "dosvc", "edgeupdate", "wersvc")
    # Automatic (2) <-> Manual (3) only, on services whose start type WinGovernor never writes.
    return field == "startType" and name in ("bits", "dosvc") and {before, after} <= {2, 3}


def compare_flat(before: dict[str, Any], after: dict[str, Any]) -> list[dict[str, Any]]:
    deltas: list[dict[str, Any]] = []
    all_keys = sorted(set(before.keys()) | set(after.keys()))
    for key in all_keys:
        in_before = key in before
        in_after = key in after
        b_val = before.get(key)
        a_val = after.get(key)
        if not in_before or not in_after or (b_val != a_val and not _is_windows_managed_change(key, b_val, a_val)):
            deltas.append({"path": key, "before": b_val, "after": a_val})
    return deltas


def _matches_allow(path: str, allowed_prefixes: list[str]) -> bool:
    for prefix in allowed_prefixes:
        if path == prefix or path.startswith((prefix + ".", prefix + "[")):
            return True
    return False


def _scenario_allows(scenario: str, path: str) -> bool:
    if scenario == "clean-install":
        if path.startswith("install.") and path != "install.staleFiles":
            return True
        if path.startswith("registry.winGovernorHkcu."):
            return True
    elif scenario == "upgrade-rollback":
        if path.startswith("install.") and path != "install.staleFiles":
            return True
    elif scenario == "uninstall-revert":
        if path.startswith("install.") and path != "install.staleFiles":
            return True
        if path.startswith("registry.winGovernorHkcu."):
            return True
    return False


def _collect_invariant_failures(
    before: dict[str, Any],
    final: dict[str, Any],
    scenario: str,
) -> list[str]:
    failures: list[str] = []
    install = final.get("install") or {}
    hklm = (final.get("registry") or {}).get("winGovernorHklm") or {}
    runtime_before = before.get("runtime") or {}
    runtime_final = final.get("runtime") or {}

    stale = install.get("staleFiles") or []
    if stale:
        failures.append(f"Stale installer/updater files remain: {stale}")

    paused = hklm.get("pausedServices") or []
    if scenario != "none":
        if paused:
            failures.append(f"PausedServices recovery list is not empty: {paused}")
    else:
        before_paused = set(((before.get("registry") or {}).get("winGovernorHklm") or {}).get("pausedServices") or [])
        leaked_paused = [s for s in paused if s not in before_paused]
        if leaked_paused:
            failures.append(f"New PausedServices entries appeared: {leaked_paused}")

    if hklm.get("validationCanary") is not None:
        failures.append("ValidationCanary registry marker is still present.")

    if int(runtime_final.get("crashLogLines", 0)) > int(runtime_before.get("crashLogLines", 0)):
        failures.append(
            f"crash.log grew from {runtime_before.get('crashLogLines', 0)} to {runtime_final.get('crashLogLines', 0)} lines."
        )
    if int(runtime_final.get("hangLogLines", 0)) > int(runtime_before.get("hangLogLines", 0)):
        failures.append(
            f"hung_process_log.jsonl grew from {runtime_before.get('hangLogLines', 0)} to {runtime_final.get('hangLogLines', 0)} lines."
        )

    if scenario == "clean-install":
        if not install.get("exeExists"):
            failures.append("clean-install requires WinGovernor.exe to exist.")
        if install.get("aclProtected") is not True:
            failures.append("clean-install requires protected Program Files ACLs.")
        if not install.get("uninstallEntry"):
            failures.append("clean-install requires Programs and Features uninstall entry.")
    elif scenario == "upgrade-rollback":
        if not install.get("exeExists"):
            failures.append("upgrade-rollback requires WinGovernor.exe to remain usable.")
        if install.get("aclProtected") is False:
            failures.append("upgrade-rollback left unprotected install ACLs.")
    elif scenario == "uninstall-revert":
        if install.get("exeExists"):
            failures.append("uninstall-revert requires WinGovernor.exe to be removed.")
        if install.get("uninstallEntry") is not None:
            failures.append("uninstall-revert requires Uninstall registry entry to be removed.")
        if install.get("shortcuts"):
            failures.append(f"uninstall-revert left WinGovernor shortcuts behind: {install.get('shortcuts')}")
        tasks = install.get("scheduledTasks") or {}
        for task_name in ("WinGovernor_Autostart", "NovaOptimizer_Autostart"):
            if (tasks.get(task_name) or {}).get("exists"):
                failures.append(f"uninstall-revert left scheduled task {task_name} behind.")
        if hklm.get("originalsKeys"):
            failures.append(f"uninstall-revert left Originals records behind: {hklm.get('originalsKeys')}")
        if int(runtime_final.get("runningProcessCount", 0)) > 0:
            failures.append("uninstall-revert requires no WinGovernor process to remain running.")

    return failures


def evaluate_diff(
    before: dict[str, Any],
    after: dict[str, Any],
    after_reboot: dict[str, Any] | None = None,
    scenario: str = "none",
    allow_paths: list[str] | None = None,
) -> dict[str, Any]:
    allowed = allow_paths or []
    final = after_reboot if after_reboot is not None else after

    flat_before = extract_tracked_state(before)
    flat_after = extract_tracked_state(after)
    flat_final = extract_tracked_state(final)

    deltas_final = compare_flat(flat_before, flat_final)
    recovered_after_reboot: list[dict[str, Any]] = []
    if after_reboot is not None:
        final_paths = {d["path"] for d in deltas_final}
        for delta in compare_flat(flat_before, flat_after):
            if delta["path"] not in final_paths:
                recovered_after_reboot.append(delta)

    expected_for_scenario: list[dict[str, Any]] = []
    unrecovered_drift: list[dict[str, Any]] = []
    unexpected_persistent_change: list[dict[str, Any]] = []

    for delta in deltas_final:
        path = delta["path"]
        if _matches_allow(path, allowed) or _scenario_allows(scenario, path):
            expected_for_scenario.append(delta)
        elif (
            path.startswith(
                (
                    "registry.tweaks.",
                    "registry.winGovernorHklm.",
                    "services.",
                    "power.",
                    "install.scheduledTasks.",
                )
            )
            or path == "install.staleFiles"
        ):
            unrecovered_drift.append(delta)
        else:
            unexpected_persistent_change.append(delta)

    invariant_failures = _collect_invariant_failures(before, final, scenario)
    passed = not unrecovered_drift and not unexpected_persistent_change and not invariant_failures

    return {
        "status": "pass" if passed else "fail",
        "scenario": scenario,
        "rebootVerified": after_reboot is not None,
        "expectedForScenario": expected_for_scenario,
        "recoveredAfterReboot": recovered_after_reboot,
        "unrecoveredDrift": unrecovered_drift,
        "unexpectedPersistentChange": unexpected_persistent_change,
        "invariantFailures": invariant_failures,
    }


def cmd_rehearse_snapshot(args: argparse.Namespace) -> int:
    baseline = load_json(Path(args.baseline))
    mutated = load_json(Path(args.mutated))
    restored = load_json(Path(args.restored))

    flat_base = extract_tracked_state(baseline)
    flat_mut = extract_tracked_state(mutated)
    flat_rest = extract_tracked_state(restored)

    mutated_deltas = compare_flat(flat_base, flat_mut)
    restored_deltas = compare_flat(flat_base, flat_rest)
    canary_restored = ((restored.get("registry") or {}).get("winGovernorHklm") or {}).get("validationCanary")

    reasons: list[str] = []
    if not mutated_deltas:
        reasons.append("Mutated snapshot matched baseline exactly; canary or test mutation was not observed.")
    if restored_deltas:
        reasons.append(f"Restored snapshot has {len(restored_deltas)} unrecovered delta(s) against baseline.")
    if canary_restored is not None:
        reasons.append("ValidationCanary marker is still present after snapshot restore.")

    report = {
        "status": "pass" if not reasons else "fail",
        "mutatedChangesCount": len(mutated_deltas),
        "mutatedChanges": mutated_deltas,
        "restoredDriftCount": len(restored_deltas),
        "restoredDrift": restored_deltas,
        "canaryCleared": canary_restored is None,
        "reasons": reasons,
    }

    if args.json_out:
        write_json(Path(args.json_out), report)

    print(f"Snapshot rehearsal: {report['status'].upper()}")
    print(f"  Mutated changes observed : {len(mutated_deltas)}")
    print(f"  Restored drift count     : {len(restored_deltas)}")
    print(f"  ValidationCanary cleared : {report['canaryCleared']}")
    for reason in reasons:
        print(f"  [FAIL] {reason}")
    for delta in restored_deltas[:10]:
        print(f"  Drift: {delta['path']} (before={delta['before']!r}, after={delta['after']!r})")
    return 0 if not reasons else 1


def cmd_diff(args: argparse.Namespace) -> int:
    before = load_json(Path(args.before))
    after = load_json(Path(args.after))
    after_reboot = load_json(Path(args.after_reboot)) if args.after_reboot else None

    report = evaluate_diff(
        before=before,
        after=after,
        after_reboot=after_reboot,
        scenario=args.scenario,
        allow_paths=args.allow_path,
    )

    if args.json_out:
        write_json(Path(args.json_out), report)

    print(f"Recovery diff ({report['scenario']}): {report['status'].upper()}")
    print(f"  Expected scenario changes    : {len(report['expectedForScenario'])}")
    print(f"  Recovered after reboot       : {len(report['recoveredAfterReboot'])}")
    print(f"  Unrecovered drift            : {len(report['unrecoveredDrift'])}")
    print(f"  Unexpected persistent change : {len(report['unexpectedPersistentChange'])}")
    print(f"  Invariant failures           : {len(report['invariantFailures'])}")
    for msg in report["invariantFailures"]:
        print(f"  [INVARIANT FAIL] {msg}")
    for delta in report["unrecoveredDrift"] + report["unexpectedPersistentChange"]:
        print(f"  [DRIFT] {delta['path']}: {delta['before']!r} -> {delta['after']!r}")
    return 0 if report["status"] == "pass" else 1


def _parse_iso_utc(value: str) -> datetime:
    normalized = value.strip()
    if normalized.endswith("Z"):
        normalized = normalized[:-1] + "+00:00"
    return datetime.fromisoformat(normalized)


def _expand_checkpoints(paths: list[str]) -> list[Path]:
    files: list[Path] = []
    for raw in paths:
        p = Path(raw)
        if p.is_dir():
            files.extend(sorted(p.glob("checkpoint-*.json")))
        elif p.is_file():
            files.append(p)
        else:
            raise FileNotFoundError(f"Checkpoint path not found: {p}")
    return files


def cmd_endurance_check(args: argparse.Namespace) -> int:
    files = _expand_checkpoints(args.checkpoints)
    if len(files) < 2:
        print(f"[FAIL] endurance-check requires at least 2 checkpoints; found {len(files)}.")
        return 1

    snapshots = [(f, load_json(f)) for f in files]
    snapshots.sort(key=lambda item: _parse_iso_utc(item[1]["capturedAtUtc"]))

    first_path, first = snapshots[0]
    last_path, last = snapshots[-1]

    start_dt = _parse_iso_utc(first["capturedAtUtc"])
    end_dt = _parse_iso_utc(last["capturedAtUtc"])
    duration_seconds = max(0.0, (end_dt - start_dt).total_seconds())

    first_rt = first.get("runtime") or {}
    last_rt = last.get("runtime") or {}
    crash_delta = int(last_rt.get("crashLogLines", 0)) - int(first_rt.get("crashLogLines", 0))
    hang_delta = int(last_rt.get("hangLogLines", 0)) - int(first_rt.get("hangLogLines", 0))

    in_use_mb_samples: list[float] = []
    diag_hang_sets: list[set[tuple[Any, Any]]] = []
    not_running: list[str] = []
    intermediate_paused_leaks: list[str] = []

    for cp_path, snap in snapshots:
        rt = snap.get("runtime") or {}
        mem = rt.get("diagnosticsMemory")
        if isinstance(mem, dict) and isinstance(mem.get("inUseBytes"), (int, float)):
            in_use_mb_samples.append(float(mem["inUseBytes"]) / (1024.0 * 1024.0))
        hangs = rt.get("diagnosticsHangs")
        if isinstance(hangs, dict) and hangs.get("status") != "unavailable" and isinstance(hangs.get("records"), list):
            diag_hang_sets.append({(r.get("timestamp"), r.get("pid")) for r in hangs["records"]})
        if int(rt.get("runningProcessCount") or 0) < 1:
            not_running.append(cp_path.name)

        paused = ((snap.get("registry") or {}).get("winGovernorHklm") or {}).get("pausedServices") or []
        if paused:
            intermediate_paused_leaks.append(f"{cp_path.name}: {paused}")

    flat_first = extract_tracked_state(first)
    flat_last = extract_tracked_state(last)
    state_drift = compare_flat(flat_first, flat_last)

    failures: list[str] = []
    if crash_delta > 0:
        failures.append(f"crash.log increased by {crash_delta} line(s) during endurance run.")
    if hang_delta > 0:
        failures.append(f"hung_process_log.jsonl increased by {hang_delta} line(s) during endurance run.")
    # Compare record identities: the CLI returns only the newest few, so their count stops growing.
    new_hangs = set().union(*diag_hang_sets[1:]) - diag_hang_sets[0] if diag_hang_sets else set()
    if new_hangs:
        failures.append(f"Diagnostics recorded {len(new_hangs)} new hang(s) during endurance run.")
    if not_running:
        failures.append(f"WinGovernor was not running at checkpoint(s): {', '.join(not_running)}")
    if args.max_memory_growth_mb is not None and not all(
        isinstance(((snap.get("runtime") or {}).get("diagnosticsMemory") or {}).get("inUseBytes"), (int, float))
        for snap in (first, last)
    ):
        failures.append("Memory growth gate needs inUseBytes in the first and last checkpoints (-DiagnosticsExe).")

    last_paused = ((last.get("registry") or {}).get("winGovernorHklm") or {}).get("pausedServices") or []
    if last_paused:
        failures.append(f"Final checkpoint still has pausedServices: {last_paused}")

    last_stale = (last.get("install") or {}).get("staleFiles") or []
    if last_stale:
        failures.append(f"Final checkpoint has staleFiles: {last_stale}")

    if state_drift:
        failures.append(f"State drifted between {first_path.name} and {last_path.name} ({len(state_drift)} delta(s)).")

    mem_stats: dict[str, float] | None = None
    if in_use_mb_samples:
        growth_mb = round(in_use_mb_samples[-1] - in_use_mb_samples[0], 2)
        mem_stats = {
            "minInUseMb": round(min(in_use_mb_samples), 2),
            "medianInUseMb": round(statistics.median(in_use_mb_samples), 2),
            "maxInUseMb": round(max(in_use_mb_samples), 2),
            "growthMb": growth_mb,
        }
        if args.max_memory_growth_mb is not None and growth_mb > args.max_memory_growth_mb:
            failures.append(
                f"In-use memory grew by {growth_mb:.2f} MB (threshold {args.max_memory_growth_mb:.2f} MB)."
            )

    report = {
        "status": "pass" if not failures else "fail",
        "checkpointCount": len(snapshots),
        "durationSeconds": round(duration_seconds, 2),
        "crashLogDelta": crash_delta,
        "hangLogDelta": hang_delta,
        "intermediatePausedWarnings": intermediate_paused_leaks,
        "stateDrift": state_drift,
        "memoryStatsMb": mem_stats,
        "failures": failures,
    }

    if args.json_out:
        write_json(Path(args.json_out), report)

    print(f"Endurance check: {report['status'].upper()}")
    print(f"  Checkpoints : {report['checkpointCount']}")
    print(f"  Duration (s): {report['durationSeconds']}")
    print(f"  Crash delta : {crash_delta}")
    print(f"  Hang delta  : {hang_delta}")
    if mem_stats:
        print(
            "  Memory (MB) : min={minInUseMb} median={medianInUseMb} max={maxInUseMb} growth={growthMb}".format(
                **mem_stats
            )
        )
    for msg in failures:
        print(f"  [FAIL] {msg}")
    return 0 if not failures else 1


def validate_matrix_data(data: dict[str, Any]) -> list[str]:
    errors: list[str] = []
    if data.get("schemaVersion") != 1:
        errors.append(f"Unsupported matrix schemaVersion: {data.get('schemaVersion')!r}")

    environments = data.get("environments")
    features = data.get("features")
    results = data.get("results")
    if not isinstance(environments, list) or not environments:
        errors.append("Matrix must define a non-empty 'environments' list.")
        return errors
    if not isinstance(features, list) or not features:
        errors.append("Matrix must define a non-empty 'features' list.")
        return errors
    if not isinstance(results, list):
        errors.append("Matrix must define a 'results' list.")
        return errors

    env_ids = [e.get("id") for e in environments if isinstance(e, dict) and e.get("id")]
    feat_ids = [f.get("id") for f in features if isinstance(f, dict) and f.get("id")]
    if len(env_ids) != len(environments) or len(set(env_ids)) != len(env_ids):
        errors.append("Environment IDs must be unique and non-empty.")
    if len(feat_ids) != len(features) or len(set(feat_ids)) != len(feat_ids):
        errors.append("Feature IDs must be unique and non-empty.")

    seen_pairs: set[tuple[str, str]] = set()
    for row in results:
        if not isinstance(row, dict):
            errors.append("Every matrix result entry must be an object.")
            continue
        env_id = row.get("environmentId")
        feat_id = row.get("featureId")
        status = row.get("status")
        if env_id not in env_ids:
            errors.append(f"Unknown environmentId in results: {env_id!r}")
        if feat_id not in feat_ids:
            errors.append(f"Unknown featureId in results: {feat_id!r}")
        pair = (str(env_id), str(feat_id))
        if pair in seen_pairs:
            errors.append(f"Duplicate result entry for ({env_id}, {feat_id}).")
        seen_pairs.add(pair)

        if status not in VALID_MATRIX_STATUSES:
            errors.append(f"Invalid status {status!r} for ({env_id}, {feat_id}).")
        elif status != "untested":
            sha = str(row.get("commitSha") or "")
            art = str(row.get("artifactSha256") or "")
            if not HEX_SHA_SHORT_RE.match(sha):
                errors.append(f"Non-untested row ({env_id}, {feat_id}) requires authentic 7-40 hex commitSha.")
            if not HEX_SHA256_RE.match(art):
                errors.append(f"Non-untested row ({env_id}, {feat_id}) requires 64-hex artifactSha256.")
            if not row.get("testedAtUtc"):
                errors.append(f"Non-untested row ({env_id}, {feat_id}) requires testedAtUtc.")

    expected_pairs = {(e, f) for e in env_ids for f in feat_ids}
    missing_pairs = sorted(expected_pairs - seen_pairs)
    for env_id, feat_id in missing_pairs:
        errors.append(f"Missing coverage entry for ({env_id}, {feat_id}); mark untested explicitly.")

    violations = find_privacy_or_integrity_violations(json.dumps(data))
    errors.extend(violations)
    return errors


def render_matrix_markdown(data: dict[str, Any]) -> str:
    environments = data["environments"]
    features = data["features"]
    result_map = {(r["environmentId"], r["featureId"]): r for r in data["results"]}

    counts = {status: 0 for status in VALID_MATRIX_STATUSES}
    for r in data["results"]:
        counts[r["status"]] += 1

    lines = [
        "# WinGovernor Compatibility & Recovery Matrix",
        "",
        "Generated from [`docs/testing/compatibility-matrix.json`](compatibility-matrix.json) via `scripts/validation/recovery_kit.py matrix render`.",
        "",
        "## Coverage summary",
        "",
        "| Status | Count |",
        "| --- | --- |",
    ]
    for status in VALID_MATRIX_STATUSES:
        lines.append(f"| {STATUS_LABELS[status]} | {counts[status]} |")

    lines.extend(
        [
            "",
            "## Target environments",
            "",
            "| ID | Environment | OS & Build | Arch | Hardware Class | Notes |",
            "| --- | --- | --- | --- | --- | --- |",
        ]
    )
    for env in environments:
        lines.append(
            f"| `{env['id']}` | {env['name']} | {env['osTarget']} | `{env['architecture']}` | {env['hardwareClass']} | {env.get('notes', '')} |"
        )

    header_cols = ["Feature", "Tracking"] + [f"`{env['id']}`" for env in environments]
    lines.extend(
        [
            "",
            "## Feature coverage",
            "",
            "| " + " | ".join(header_cols) + " |",
            "| " + " | ".join(["---"] * len(header_cols)) + " |",
        ]
    )
    for feat in features:
        row_cells = [f"**{feat['name']}** (`{feat['id']}`)", feat.get("issueRef", "")]
        for env in environments:
            cell = result_map[(env["id"], feat["id"])]
            label = STATUS_LABELS[cell["status"]]
            if cell["status"] != "untested" and cell.get("version"):
                label = f"{label} ({cell['version']})"
            row_cells.append(label)
        lines.append("| " + " | ".join(row_cells) + " |")

    lines.append("")
    return "\n".join(lines)


def cmd_matrix(args: argparse.Namespace) -> int:
    matrix_path = Path(args.file)
    data = load_json(matrix_path)

    if args.matrix_action == "validate":
        errors = validate_matrix_data(data)
        if errors:
            for err in errors:
                print(f"[FAIL] {err}")
            return 1
        print(
            f"[PASS] Compatibility matrix valid ({len(data['environments'])} environments, "
            f"{len(data['features'])} features, {len(data['results'])} cells)."
        )
        return 0

    if args.matrix_action == "record":
        env_id = args.env
        feat_id = args.feature
        updated = False
        for row in data.get("results", []):
            if row.get("environmentId") == env_id and row.get("featureId") == feat_id:
                row["status"] = args.status
                row["commitSha"] = args.commit_sha
                row["version"] = args.version
                row["artifactSha256"] = args.sha256
                row["testedAtUtc"] = args.tested_at or datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
                if args.issue:
                    row["issueRef"] = args.issue
                if args.notes is not None:
                    row["notes"] = args.notes
                updated = True
                break
        if not updated:
            data.setdefault("results", []).append(
                {
                    "environmentId": env_id,
                    "featureId": feat_id,
                    "status": args.status,
                    "commitSha": args.commit_sha,
                    "version": args.version,
                    "artifactSha256": args.sha256,
                    "testedAtUtc": args.tested_at or datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
                    "issueRef": args.issue or "",
                    "notes": args.notes or "",
                }
            )
        errors = validate_matrix_data(data)
        if errors:
            for err in errors:
                print(f"[FAIL] {err}")
            return 1
        write_json(matrix_path, data)
        print(f"[PASS] Recorded ({env_id}, {feat_id}) = {args.status}.")
        return 0

    if args.matrix_action == "render":
        errors = validate_matrix_data(data)
        if errors:
            for err in errors:
                print(f"[FAIL] {err}")
            return 1
        rendered = render_matrix_markdown(data)
        out_path = Path(args.output)
        if args.check:
            if not out_path.exists():
                print(f"[FAIL] Rendered matrix file missing: {out_path}")
                return 1
            existing = out_path.read_text(encoding="utf-8").replace("\r\n", "\n")
            if existing != rendered.replace("\r\n", "\n"):
                print(f"[FAIL] {out_path} is out of sync with {matrix_path}. Run matrix render.")
                return 1
            print(f"[PASS] {out_path} matches {matrix_path}.")
            return 0
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(rendered, encoding="utf-8", newline="\n")
        print(f"[PASS] Rendered {out_path}.")
        return 0

    return 1


def render_evidence_markdown(bundle: dict[str, Any]) -> str:
    drivers = bundle.get("drivers") or []
    driver_text = ", ".join(drivers) if drivers else "None recorded"
    logs = bundle.get("sanitizedLogs") or []

    lines = [
        f"## Validation Evidence: {bundle['feature']} — {bundle['scenario']}",
        "",
        f"- **Feature, scenario, and issue:** {bundle['feature']} | `{bundle['scenario']}` | {bundle['issue']}",
        f"- **Build identity:** Commit `{bundle['commitSha']}` | Channel `{bundle['channel']}` | Version `{bundle['version']}` | SHA-256 `{bundle['sha256']}`",
        f"- **Environment & drivers:** {bundle['osEdition']} (build {bundle['osBuild']}, `{bundle['architecture']}`) | {bundle['hardwareClass']} | Drivers: {driver_text}",
        f"- **Test conditions:** {bundle['environmentType']} | Workload: {bundle['workload']} | Power: {bundle['powerSource']} | Settings: {bundle['testSettings']}",
        f"- **Outcome (`{bundle['status']}`):** Expected: {bundle['expectedResult']} Observed: {bundle['observedResult']}",
        f"- **Recovery & logs:** {bundle['recoveryResult']}",
    ]
    if logs:
        lines.extend(["", "### Sanitized Verification Logs", "", "```text", *logs, "```"])
    lines.append("")
    return "\n".join(lines)


def cmd_render_evidence(args: argparse.Namespace) -> int:
    bundle = load_json(Path(args.input))
    required_fields = (
        "feature",
        "scenario",
        "issue",
        "commitSha",
        "channel",
        "version",
        "sha256",
        "osEdition",
        "osBuild",
        "architecture",
        "hardwareClass",
        "environmentType",
        "workload",
        "powerSource",
        "testSettings",
        "expectedResult",
        "observedResult",
        "status",
        "recoveryResult",
    )
    missing = [field for field in required_fields if not bundle.get(field)]
    if missing:
        print(f"[FAIL] Evidence bundle missing required field(s): {missing}")
        return 1

    if bundle["status"] not in VALID_MATRIX_STATUSES:
        print(f"[FAIL] Invalid status: {bundle['status']!r}")
        return 1
    if not HEX_SHA_SHORT_RE.match(str(bundle["commitSha"])):
        print("[FAIL] commitSha must be an authentic 7-40 hex Git commit SHA.")
        return 1
    if not HEX_SHA256_RE.match(str(bundle["sha256"])):
        print("[FAIL] sha256 must be a 64-character hex SHA-256 digest.")
        return 1

    rendered = render_evidence_markdown(bundle)
    violations = find_privacy_or_integrity_violations(json.dumps(bundle) + "\n" + rendered)
    if violations:
        for v in violations:
            print(f"[FAIL] Privacy/Integrity gate blocked output: {v}")
        return 1

    out_path = Path(args.output)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(rendered, encoding="utf-8", newline="\n")
    print(f"[PASS] Wrote sanitized evidence report to {out_path}.")
    return 0


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="WinGovernor local recovery & compatibility test kit")
    sub = parser.add_subparsers(dest="command", required=True)

    p_reh = sub.add_parser("rehearse-snapshot", help="Verify snapshot restore against baseline and mutated snapshots")
    p_reh.add_argument("--baseline", required=True)
    p_reh.add_argument("--mutated", required=True)
    p_reh.add_argument("--restored", required=True)
    p_reh.add_argument("--json-out")

    p_diff = sub.add_parser("diff", help="Diff snapshots across recovery and reboot stages")
    p_diff.add_argument("--before", required=True)
    p_diff.add_argument("--after", required=True)
    p_diff.add_argument("--after-reboot")
    p_diff.add_argument("--scenario", choices=VALID_SCENARIOS, default="none")
    p_diff.add_argument("--allow-path", action="append", default=[])
    p_diff.add_argument("--json-out")

    p_end = sub.add_parser("endurance-check", help="Evaluate progressive endurance checkpoints")
    p_end.add_argument("--checkpoints", nargs="+", required=True)
    p_end.add_argument("--max-memory-growth-mb", type=float)
    p_end.add_argument("--json-out")

    p_mat = sub.add_parser("matrix", help="Validate, record, or render compatibility matrix")
    p_mat.add_argument("--file", required=True)
    mat_sub = p_mat.add_subparsers(dest="matrix_action", required=True)
    mat_sub.add_parser("validate")

    p_rec = mat_sub.add_parser("record")
    p_rec.add_argument("--env", required=True)
    p_rec.add_argument("--feature", required=True)
    p_rec.add_argument("--status", choices=VALID_MATRIX_STATUSES, required=True)
    p_rec.add_argument("--commit-sha", default="")
    p_rec.add_argument("--version", default="")
    p_rec.add_argument("--sha256", default="")
    p_rec.add_argument("--tested-at")
    p_rec.add_argument("--issue")
    p_rec.add_argument("--notes")

    p_ren = mat_sub.add_parser("render")
    p_ren.add_argument("--output", required=True)
    p_ren.add_argument("--check", action="store_true")

    p_ev = sub.add_parser("render-evidence", help="Render sanitized validation evidence Markdown")
    p_ev.add_argument("--input", required=True)
    p_ev.add_argument("--output", required=True)

    return parser


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    if args.command == "rehearse-snapshot":
        return cmd_rehearse_snapshot(args)
    if args.command == "diff":
        return cmd_diff(args)
    if args.command == "endurance-check":
        return cmd_endurance_check(args)
    if args.command == "matrix":
        return cmd_matrix(args)
    if args.command == "render-evidence":
        return cmd_render_evidence(args)
    return 1


if __name__ == "__main__":
    sys.exit(main())
