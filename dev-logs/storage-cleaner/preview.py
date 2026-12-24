"""Windows metadata pilot for synthetic fixtures. No cleanup operations."""

import argparse
import ctypes
import os
import re
import stat
import sys
from collections import Counter
from concurrent.futures import ProcessPoolExecutor
from contextlib import contextmanager
from ctypes import wintypes
from pathlib import PureWindowsPath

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


def excluded(name):
    name = name.casefold()
    return bool(
        SENSITIVE.search(name)
        or name.startswith("$")
        or name in SKIP
        or (name.startswith(".") and name not in GROUPS)
    )


def long_path(path):
    """Expand 8.3 names without following links."""
    if path.startswith("\\\\"):
        return path  # refused later; do not contact the network first
    buffer = ctypes.create_unicode_buffer(32768)
    found = ctypes.windll.kernel32.GetLongPathNameW(path, buffer, len(buffer))
    return buffer.value if found else path


def refused(path):
    """Whether an absolute path may not be a starting folder."""
    path = PureWindowsPath(path)
    text = str(path)
    if text.startswith("\\\\") or ":" in text[len(path.drive) :]:
        return True  # network, device or stream syntax

    def location(name):
        return PureWindowsPath(os.path.realpath(os.environ[name]))

    profile = location("USERPROFILE")
    temp = profile / "AppData" / "Local" / "Temp"
    if path.is_relative_to(temp):
        below = path.relative_to(temp).parts
    elif profile.parent != profile.parent.parent and path.is_relative_to(
        profile.parent
    ):
        below = path.relative_to(profile.parent).parts[1:]
        if not below:
            return True  # all profiles, or a whole one
    elif path == profile or any(
        path.is_relative_to(location(v)) for v in ("SystemRoot", "ProgramData")
    ):
        return True
    else:
        below = path.parts[1:]
    return any(excluded(part) for part in below)


@contextmanager
def pinned(path):
    """Hold a folder open so neither it nor a parent can be renamed.

    Yields whether the object opened is the folder that path names.
    """
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    create = kernel32.CreateFileW
    create.restype = wintypes.HANDLE
    create.argtypes = [
        wintypes.LPCWSTR,
        wintypes.DWORD,
        wintypes.DWORD,
        wintypes.LPVOID,
        wintypes.DWORD,
        wintypes.DWORD,
        wintypes.HANDLE,
    ]
    # List access; share read and write but not delete, so others can still save
    # files inside; open existing; a directory handle that does not follow links.
    handle = create(path, 0x1, 0x3, None, 3, 0x02200000, None)
    if handle == wintypes.HANDLE(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    handle = wintypes.HANDLE(handle)
    try:
        final = ctypes.create_unicode_buffer(32768)
        if not kernel32.GetFinalPathNameByHandleW(handle, final, len(final), 0):
            raise ctypes.WinError(ctypes.get_last_error())
        opened = final.value.removeprefix("\\\\?\\")
        yield os.path.normcase(opened) == os.path.normcase(path)
    finally:
        kernel32.CloseHandle(handle)


def blocked(path):
    # Windows marks some drive roots hidden and system.
    ignored = 2 | 4 if os.path.dirname(path) == path else 0
    return os.lstat(path).st_file_attributes & MASK & ~ignored


def inspect(job):
    path, root, kind = job
    children, stats = [], Counter()
    try:
        with pinned(path) as same:
            if not same or blocked(path):
                stats["excluded"] += 1
                return children, stats
            with os.scandir(path) as entries:
                stats["dirs"] += 1
                for entry in entries:
                    name = entry.name.casefold()
                    if excluded(name):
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
            # Write sharing lets an empty folder become a link in place.
            # shortcut: a swap and swap-back inside one listing goes unseen;
            # enumerate by handle if the scanner ever does more than count.
            if blocked(path):
                return [], Counter(excluded=1)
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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixture")
    parser.add_argument("--workers", type=int, choices=range(1, 7), default=6)
    # argparse would echo the offending argument, which may be a path.
    parser.error = lambda _: parser.exit(2, "invalid arguments\n")
    args = parser.parse_args()
    if os.name != "nt":
        sys.exit("Requires Windows file attributes")
    start = long_path(os.path.abspath(args.fixture))
    # abspath turns an empty argument into the current folder.
    if not args.fixture or refused(start):
        sys.exit("refused: protected or unsupported starting folder")
    jobs, total = inspect((start, None, None))
    if not total["dirs"]:
        sys.exit("refused: starting folder is linked, excluded or unreadable")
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


if __name__ == "__main__":
    try:
        main()
    except Exception as error:  # noqa: BLE001 - a traceback would print paths
        sys.exit(f"scan failed: {type(error).__name__}")
