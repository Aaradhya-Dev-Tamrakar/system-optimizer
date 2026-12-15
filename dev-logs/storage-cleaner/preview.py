"""Windows metadata pilot for synthetic fixtures. No cleanup operations."""

import argparse
import os
import re
import stat
from collections import Counter
from concurrent.futures import ProcessPoolExecutor

SENSITIVE = re.compile(
    r"secret|cred|vault|private|token|pass|key|cert|auth|wallet|config|login|"
    r"secure|cookie|session|ssh|gpg|gnupg|keystore|kube|bitwarden|keepass|"
    r"recovery|mnemonic|seed|encryp|sensitive|confidential|personal|"
    r"(^|[_.-])(env|otp|mfa|totp|pgp|rsa|id_ed25519|id_dsa|id_ecdsa|pat)([_.-]|$)|"
    r"\.(pem|pfx|p12|kdbx?|jks|ppk|crt|cer|der|ovpn|asc|age|gpg|p7b|p8|rdp)$",
    re.IGNORECASE,
)
GROUPS = {
    "node_modules": "Node dependencies",
    "venv": "Python environments",
    ".venv": "Python environments",
    "__pycache__": "Python bytecode",
    ".pytest_cache": "Test/lint caches",
    ".ruff_cache": "Test/lint caches",
    ".mypy_cache": "Test/lint caches",
    "cache": "Cache folders",
    "caches": "Cache folders",
    ".cache": "Cache folders",
    "build": "Build/dist/target",
    "dist": "Build/dist/target",
    "target": "Build/dist/target",
    "temp": "Temporary",
    "tmp": "Temporary",
}
MASK = 2 | 4 | 1024 | 4096 | 16384 | 0x40000 | 0x400000
SKIP = {
    "system volume information",
    "appdata",
    "programdata",
    "users",
    "windows",
    "orchestrator-state",
    "profiles",
    "secrets",
    "passwords",
}
TYPES = {
    "Python environments": "env",
    "Cache folders": "cache",
    "Python bytecode": "cache",
    "Test/lint caches": "cache",
    "Build/dist/target": "build",
}


def inspect(job):
    path, root, kind = job
    children, stats = [], Counter()
    try:
        if os.lstat(path).st_file_attributes & MASK:
            stats["excluded"] += 1
            return children, stats
        with os.scandir(path) as entries:
            stats["dirs"] += 1
            for entry in entries:
                name = entry.name.casefold()
                if (
                    SENSITIVE.search(name)
                    or name.startswith("$")
                    or name in SKIP
                    or (name.startswith(".") and name not in GROUPS)
                ):
                    stats["excluded"] += 1
                    continue
                try:
                    meta = entry.stat(follow_symlinks=False)
                    if meta.st_file_attributes & MASK:
                        stats["excluded"] += 1
                    elif stat.S_ISDIR(meta.st_mode):
                        child_kind = kind or TYPES.get(GROUPS.get(name))
                        children.append(
                            (
                                entry.path,
                                root or (entry.path if child_kind else None),
                                child_kind,
                            )
                        )
                    elif stat.S_ISREG(meta.st_mode):
                        stats["files"] += 1
                        if kind:
                            stats[kind + "_bytes"] += meta.st_size
                except OSError:
                    stats["errors"] += 1
    except OSError:
        stats["errors"] += 1
    return children, stats


def partition(jobs):
    totals = Counter()
    while jobs:
        job = jobs.pop()
        children, counts = inspect(job)
        totals.update(counts)
        jobs.extend(children)
    return totals


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixture")
    parser.add_argument("--workers", type=int, choices=range(1, 7), default=6)
    args = parser.parse_args()
    if os.name != "nt":
        parser.error("Requires Windows file attributes")
    jobs, total = inspect((args.fixture, None, None))
    pending = []
    for job in jobs:
        if job[2]:
            pending.append(job)
        else:
            children, counts = inspect(job)
            total.update(counts)
            pending.extend(children)
    with ProcessPoolExecutor(args.workers) as pool:
        for counts in pool.map(
            partition, [pending[i :: args.workers] for i in range(args.workers)]
        ):
            total.update(counts)
    print(dict(sorted(total.items())))
    raise SystemExit(int(bool(total["errors"])))
