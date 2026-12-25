"""Safety guarantees for preview.py (#154, #161). Disposable fixtures only."""

import ctypes
import importlib.util
import os
import subprocess
import sys
from contextlib import contextmanager
from ctypes import wintypes
from pathlib import Path, PureWindowsPath

import pytest

pytestmark = pytest.mark.skipif(sys.platform != "win32", reason="Windows attributes")

SCANNER = Path(__file__).with_name("preview.py")
spec = importlib.util.spec_from_file_location("preview", SCANNER)
preview = importlib.util.module_from_spec(spec)
spec.loader.exec_module(preview)


@pytest.fixture
def root(tmp_path_factory):
    # A neutral name: the scanner refuses starting folders with sensitive names.
    return Path(os.path.realpath(tmp_path_factory.mktemp("fx")))


def scan(path, *extra, env=None, cwd=None):
    return subprocess.run(
        [sys.executable, "-I", "-S", "-B", str(SCANNER), str(path), "--workers", "1", *extra],
        check=False,
        capture_output=True,
        text=True,
        env=env,
        cwd=cwd,
    )


def folder(path, data=b"abc"):
    path.mkdir(parents=True)
    (path / "a.bin").write_bytes(data)
    return path


def junction(link, target):
    import _winapi

    _winapi.CreateJunction(str(target), str(link))


@contextmanager
def unreadable(path):
    everyone = "*S-1-1-0"
    subprocess.run(["icacls", str(path), "/deny", f"{everyone}:(RD)"], check=True, capture_output=True)
    try:
        yield
    finally:
        subprocess.run(["icacls", str(path), "/remove:d", everyone], check=True, capture_output=True)


def change_times(root):
    """NTFS change time of every entry: moves on any write, even if undone, not on reads."""
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.CreateFileW.restype = wintypes.HANDLE
    times = {}
    for path in [root, *root.rglob("*")]:
        # Attribute access only, full sharing, and do not follow links.
        handle = wintypes.HANDLE(kernel32.CreateFileW(str(path), 0x80, 7, None, 3, 0x02200000, None))
        info = (ctypes.c_longlong * 5)()  # FILE_BASIC_INFO; ChangeTime is the fourth field
        found = kernel32.GetFileInformationByHandleEx(handle, 0, info, ctypes.sizeof(info))
        error = ctypes.get_last_error()
        kernel32.CloseHandle(handle)
        assert found, ctypes.WinError(error)
        times[str(path.relative_to(root))] = info[3]
    return times


def assert_refused(result, root):
    assert result.returncode == 1
    assert result.stdout == ""
    assert "refused" in result.stderr
    assert root.name not in result.stderr


def test_start_folder_behind_link(root):
    folder(root / "real" / "proj")
    junction(root / "link", root / "real")
    assert_refused(scan(root / "link"), root)
    assert_refused(scan(root / "link" / "proj"), root)


@pytest.mark.parametrize("name", ["secrets", "my-credentials", ".ssh", ".aws", "AppData", "$old"])
def test_start_folder_by_name(root, name):
    assert_refused(scan(folder(root / name)), root)
    assert_refused(scan(folder(root / name / "inner")), root)


def test_start_folder_stream_syntax(root):
    plain = folder(root / "plain")
    assert_refused(scan(f"{plain}::$INDEX_ALLOCATION"), root)


@pytest.mark.parametrize(
    "path",
    [
        r"\\server\share\folder",
        r"\\?\C:\folder",
        "//server/share",
        "NUL",
    ],
)
def test_network_and_device_paths(path):
    assert preview.refused(os.path.abspath(path))


def test_profile_and_system_locations():
    profile = PureWindowsPath(os.path.realpath(os.environ["USERPROFILE"]))
    refused = [
        profile.parent,
        profile,
        profile.parent / "SomeoneElse",
        profile / "AppData",
        profile / "AppData" / "Roaming" / "app",
        profile / "AppData" / "Local",
        PureWindowsPath(os.environ["SystemRoot"]) / "Logs",
        PureWindowsPath(os.environ["ProgramData"]) / "app",
    ]
    allowed = [
        profile / "Documents" / "project",
        profile / "AppData" / "Local" / "Temp" / "build",
        PureWindowsPath(profile.anchor),
        PureWindowsPath(r"D:\work\project"),
    ]
    assert [str(p) for p in refused if not preview.refused(str(p))] == []
    assert [str(p) for p in allowed if preview.refused(str(p))] == []


def test_drive_root_ignores_hidden_and_system(monkeypatch):
    # Faked so no real drive is listed.
    class Meta:
        st_file_attributes = 0x16

    monkeypatch.setattr(preview.os, "lstat", lambda _: Meta())
    assert not preview.blocked("Q:\\")
    assert preview.blocked("Q:\\folder")


def test_profile_directly_under_a_drive(monkeypatch):
    monkeypatch.setenv("USERPROFILE", "Q:\\me")
    refused = [r"Q:\me", r"Q:\me\AppData\app", r"Q:\secrets\sub", r"Q:\AppData\x"]
    allowed = ["Q:\\", r"Q:\work", r"Q:\me\Documents"]
    assert [p for p in refused if not preview.refused(p)] == []
    assert [p for p in allowed if preview.refused(p)] == []


def test_empty_start_folder(root):
    folder(root / "cache")
    assert_refused(scan("", cwd=root), root)


def short_name(path):
    buffer = ctypes.create_unicode_buffer(32768)
    ctypes.windll.kernel32.GetShortPathNameW(str(path), buffer, len(buffer))
    if "~" not in buffer.value[len(str(path.parent)) - len(str(path)) :]:
        pytest.skip("8.3 names are disabled on this volume")
    return buffer.value


def test_short_name_start_folder(root):
    target = folder(root / "a-long-folder-name")
    junction(root / "a-long-link-name", target)
    assert scan(short_name(target)).returncode == 0
    assert_refused(scan(short_name(root / "a-long-link-name")), root)


@pytest.mark.parametrize("attribute", [0x2, 0x4])
def test_hidden_and_system_folders(root, attribute):
    marked = folder(root / "marked")
    assert ctypes.windll.kernel32.SetFileAttributesW(str(marked), attribute)
    assert scan(root).stdout.strip() == str({"dirs": 1, "excluded": 1})
    assert_refused(scan(marked), root)


def test_links_and_streams_inside_fixture(root):
    outside = folder(root / "outside")
    inside = folder(root / "inside" / "cache").parent
    junction(inside / "link", outside)
    Path(f"{inside / 'cache' / 'a.bin'}:extra").write_bytes(b"x" * 100)
    result = scan(inside)
    assert result.stdout.strip() == str(
        {"cache_bytes": 3, "dirs": 2, "excluded": 1, "files": 1}
    )


def test_parent_swapped_for_link_after_listing(root):
    folder(root / "start" / "sub" / "deeper")
    folder(root / "outside" / "deeper")
    children, _ = preview.inspect((str(root / "start"), None, None))
    grandchildren, _ = preview.inspect(children[0])
    os.rename(root / "start" / "sub", root / "moved")
    junction(root / "start" / "sub", root / "outside")
    _, stats = preview.inspect(grandchildren[0])
    assert (stats["files"], stats["excluded"]) == (0, 1)


def test_folder_and_parent_pinned_while_listed(root, monkeypatch):
    target = folder(root / "parent" / "held")
    real_scandir, renamed = os.scandir, []

    def swapping_scandir(path):
        for victim in (target, target.parent):
            try:
                os.rename(victim, f"{victim}-moved")
                renamed.append(victim.name)
            except OSError:
                pass
        # Saving a file by atomic replace must keep working while held.
        (target / "new").write_bytes(b"new")
        os.replace(target / "new", target / "a.bin")
        return real_scandir(path)

    monkeypatch.setattr(preview.os, "scandir", swapping_scandir)
    _, stats = preview.inspect((str(target), None, None))
    assert renamed == []
    assert (stats["files"], stats["errors"]) == (1, 0)


def test_folder_turned_into_link_while_listed(root, monkeypatch):
    target = folder(root / "held")
    real_lstat, calls = os.lstat, []

    class Linked:
        st_file_attributes = 0x400

    def lstat(path):
        calls.append(path)
        return real_lstat(path) if len(calls) == 1 else Linked()

    monkeypatch.setattr(preview.os, "lstat", lstat)
    children, stats = preview.inspect((str(target), None, None))
    assert (children, dict(stats)) == ([], {"excluded": 1})


def test_offline_placeholder_not_counted(root):
    cache = folder(root / "cache")
    offline = cache / "online-only.bin"
    offline.write_bytes(b"x" * 50)
    assert ctypes.windll.kernel32.SetFileAttributesW(str(offline), 0x1000)
    assert scan(root).stdout.strip() == str(
        {"cache_bytes": 3, "dirs": 2, "excluded": 1, "files": 1}
    )


@pytest.mark.parametrize("attribute", [0x4000, 0x40000, 0x400000])
def test_encrypted_and_recall_entries_not_counted(root, monkeypatch, attribute):
    # Recall bits cannot be set from user mode, and Home editions have no EFS.
    class Meta:
        st_file_attributes = attribute
        st_mode = 0o100000
        st_size = 50

    class Entry:
        name = "placeholder.bin"

        def stat(self, follow_symlinks):
            return Meta()

    class Listing(list):
        def __enter__(self):
            return self

        def __exit__(self, *_):
            return False

    monkeypatch.setattr(preview.os, "scandir", lambda _: Listing([Entry()]))
    _, stats = preview.inspect((str(root), None, "cache"))
    assert dict(stats) == {"dirs": 1, "excluded": 1}


def test_access_failure_prints_no_path(root):
    with unreadable(folder(root / "locked")):
        result = scan(root)
    assert result.returncode == 1
    assert "'errors': 1" in result.stdout
    assert root.name not in result.stdout + result.stderr


def test_missing_start_folder_prints_no_path(root):
    assert_refused(scan(root / "nope"), root)


def test_bad_arguments_are_not_echoed(root):
    result = scan(root, str(root / "extra argument"))
    assert result.returncode == 2
    assert root.name not in result.stdout + result.stderr


def test_unexpected_error_prints_type_only(root):
    env = {k: v for k, v in os.environ.items() if k.upper() != "USERPROFILE"}
    result = scan(root, env=env)
    assert result.returncode == 1
    assert result.stderr.strip() == "scan failed: KeyError"
    assert root.name not in result.stdout + result.stderr


def test_unreadable_entries_do_not_hide_the_rest(root):
    locked = folder(root / "locked")
    cache = folder(root / "cache")
    with unreadable(locked), unreadable(cache / "a.bin"):
        result = scan(root, "--workers", "6")
        assert_refused(scan(locked), root)
    # The unreadable file still counts: only its metadata is needed.
    assert result.stdout.strip() == str({"cache_bytes": 3, "dirs": 2, "errors": 1, "files": 1})


def test_profile_state_inside_fixture(root):
    names = [
        "Users", "AppData", "ProgramData", "Windows", "Profiles", "orchestrator-state",
        "Login Data", "Cookies", "Sessions", "key4.db", "logins.json", ".ssh", ".aws", "$Recycle.Bin",
    ]  # fmt: skip
    for name in names:
        folder(root / name / "cache")
    children, stats = preview.inspect((str(root), None, None))
    assert (children, dict(stats)) == ([], {"dirs": 1, "excluded": len(names)})


@pytest.mark.parametrize(
    ("change", "expected"),
    [("removed", "errors"), ("became a file", "errors"), ("hidden", "excluded")],
)
def test_folder_changed_after_listing(root, change, expected):
    target = root / "cache"
    target.mkdir()
    children, _ = preview.inspect((str(root), None, None))
    if change == "hidden":
        assert ctypes.windll.kernel32.SetFileAttributesW(str(target), 0x2)
    else:
        target.rmdir()
        if change == "became a file":
            target.write_bytes(b"abc")
    found, stats = preview.inspect(children[0])
    assert (found, dict(stats)) == ([], {expected: 1})


def test_hard_link_counted_per_name(root):
    # Known limit: #158 owns deduplication.
    first = folder(root / "first") / "a.bin"
    (root / "second").mkdir()
    os.link(first, root / "second" / "b.bin")
    with first.open("ab") as file:
        file.write(b"x" * 100)
    totals = [preview.inspect((str(root / name), None, "cache"))[1] for name in ("first", "second")]
    assert [t["files"] for t in totals] == [1, 1]
    assert totals[0]["cache_bytes"] == 103
    # Windows refreshes a listing only for the name written through, so the
    # other name may still show the old size.
    assert totals[1]["cache_bytes"] in (3, 103)


@pytest.mark.parametrize("workers", range(1, 7))
def test_same_totals_and_no_writes_for_any_worker_count(root, workers):
    start = root / "start"
    # Names that only look like a cache or build folder stay unclassified.
    folder(start / "src" / "cached")
    folder(start / "src" / "build-tools")
    (start / "src" / "cache").write_bytes(b"a file")
    (start / "cache.py").write_bytes(b"source")
    # Known limits: source kept in a cache folder (#153) and output inside a
    # dependency (#158) are labelled by folder name alone.
    folder(start / "Cache", b"x" * 10)
    folder(start / "node_modules" / "pkg" / "dist", b"x" * 10_000)
    # The outermost recognized folder decides the label.
    folder(start / "app" / "dist" / "cache", b"x" * 100)
    folder(start / ".venv" / "Lib" / "cache", b"x" * 1_000)
    # Excluded: private names, even inside a cache, and links.
    folder(start / "Cache" / "session")
    folder(start / "users" / "me" / "cache")
    folder(start / "browser" / "Profiles" / "x" / "cache")
    junction(start / "link", folder(root / "outside" / "cache"))
    (start / "pair" / "cache").mkdir(parents=True)
    os.link(start / "Cache" / "a.bin", start / "pair" / "cache" / "b.bin")

    before = change_times(root)
    # Stray temporary or relative writes would land inside the fixture too.
    env = {**os.environ, "TEMP": str(start), "TMP": str(start)}
    result = scan(start, "--workers", str(workers), env=env, cwd=start)
    assert change_times(root) == before
    assert result.stdout.strip() == str(
        {"build_bytes": 10_100, "cache_bytes": 20, "dirs": 17, "env_bytes": 1_000, "excluded": 4, "files": 9}
    )
