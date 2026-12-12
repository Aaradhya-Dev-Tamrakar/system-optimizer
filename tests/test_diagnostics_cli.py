import json
import os
import platform
import re
import subprocess
import unittest
from datetime import datetime
from pathlib import Path


@unittest.skipUnless(os.environ.get("DIAGNOSTICS_EXE"), "Set DIAGNOSTICS_EXE to the CLI path")
class DiagnosticsCliTests(unittest.TestCase):
    def run_cli(self, *args):
        return subprocess.run(
            [os.environ["DIAGNOSTICS_EXE"], *args],
            capture_output=True,
            text=True,
            timeout=15,
            check=False,
        )

    def test_reports_memory_as_json(self):
        result = self.run_cli("memory", "--json")
        self.assertEqual(result.returncode, 0, result.stderr)
        memory = json.loads(result.stdout)
        self.assertIn(memory["status"], ("ok", "partial"))
        self.assertIsNotNone(datetime.fromisoformat(memory["sampledAtUtc"]).utcoffset())
        self.assertGreater(memory["totalPhysicalBytes"], 0)

        if platform.system() == "Linux":
            self.assertNotEqual(os.geteuid(), 0)
            mem_total = next(
                line.split()[1]
                for line in Path("/proc/meminfo").read_text().splitlines()
                if line.startswith("MemTotal:")
            )
            self.assertEqual(memory["totalPhysicalBytes"], int(mem_total) * 1024)
            self.assertGreaterEqual(memory["availableBytes"], 0)
            self.assertEqual(memory["inUseBytes"] + memory["availableBytes"], memory["totalPhysicalBytes"])
            self.assertLessEqual(memory["swapUsedBytes"], memory["swapTotalBytes"])
            for key in ("pressureSomeAvg10Percent", "pressureFullAvg10Percent"):
                if memory[key] is not None:
                    self.assertLessEqual(memory[key], 100)
                    self.assertGreaterEqual(memory[key], 0)

    @unittest.skipUnless(platform.system() == "Darwin", "Requires macOS counters")
    def test_macos_matches_system_memory_tools(self):
        self.assertEqual(platform.machine(), "arm64")
        self.assertNotEqual(os.geteuid(), 0)
        result = self.run_cli("memory", "--json")
        self.assertEqual(result.returncode, 0, result.stderr)
        memory = json.loads(result.stdout)
        self.assertEqual(memory["status"], "ok")

        physical = subprocess.check_output(["/usr/sbin/sysctl", "-n", "hw.memsize"], text=True, timeout=10)
        self.assertEqual(memory["totalPhysicalBytes"], int(physical))

        stats = subprocess.check_output(["/usr/bin/vm_stat"], text=True, timeout=10)
        page_size = re.search(r"page size of (\d+) bytes", stats)
        compressed = re.search(r"^Pages occupied by compressor:\s+(\d+)\.", stats, re.MULTILINE)
        self.assertIsNotNone(page_size, stats)
        self.assertIsNotNone(compressed, stats)
        reference = int(page_size.group(1)) * int(compressed.group(1))
        self.assertGreaterEqual(memory["compressedBytes"], 0)
        # The kernel can change live counters between the two samples.
        self.assertAlmostEqual(memory["compressedBytes"], reference, delta=32 * 1024 * 1024)

        swap = subprocess.check_output(["/usr/sbin/sysctl", "-n", "vm.swapusage"], text=True, timeout=10)
        used = re.search(r"\bused\s*=\s*(\d+(?:\.\d+)?)([KMGT])\b", swap)
        self.assertIsNotNone(used, swap)
        reference = float(used.group(1)) * 1024 ** ("KMGT".index(used.group(2)) + 1)
        self.assertGreaterEqual(memory["swapUsedBytes"], 0)
        self.assertAlmostEqual(memory["swapUsedBytes"], reference, delta=32 * 1024 * 1024)

    def test_invalid_command_exits_with_usage_on_stderr(self):
        result = self.run_cli("unknown")
        self.assertEqual(result.returncode, 2)
        self.assertEqual(result.stdout, "")
        self.assertIn("memory --json", result.stderr)

    @unittest.skipIf(platform.system() == "Windows", "Windows includes watchdog and MCP commands")
    def test_windows_subcommands_are_unavailable(self):
        for args in (("hangs", "--json"), ("mcp",)):
            with self.subTest(args=args):
                result = self.run_cli(*args)
                self.assertEqual(result.returncode, 2)
                self.assertEqual(result.stdout, "")
