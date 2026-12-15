import ast
import subprocess
import sys
from pathlib import Path

import pytest


@pytest.mark.skipif(sys.platform != "win32", reason="Windows attributes")
def test_metadata_preview(tmp_path):
    for i in range(6):
        folder = tmp_path / str(i) / "cache"
        folder.mkdir(parents=True)
        (folder / "sample.bin").write_bytes(b"abc")
        (folder / "secret.txt").write_bytes(b"fixture")
    for workers in (1, 6):
        result = subprocess.check_output(
            [
                sys.executable,
                "-I",
                "-S",
                "-B",
                str(Path(__file__).with_name("preview.py")),
                str(tmp_path),
                "--workers",
                str(workers),
            ],
            text=True,
        )
        assert ast.literal_eval(result) == {
            "cache_bytes": 18,
            "dirs": 13,
            "files": 6,
            "excluded": 6,
        }
        assert len(list(tmp_path.rglob("*"))) == 24
