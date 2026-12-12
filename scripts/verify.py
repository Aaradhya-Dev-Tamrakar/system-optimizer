#!/usr/bin/env python3
"""
scripts/verify.py - Deterministic Verification Gate for system-optimizer (Win-Governor)
Verifies C#/WPF project files, sync wrappers, synthetic SHA invariants, and workflows.
"""

import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

def check_structure():
    print("[1/5] Checking project structure and core files...")
    required = [
        "WinGovernor.csproj",
        "README.md",
        "sync.ps1",
        "sync.bat",
        "App.xaml",
        "App.xaml.cs",
        "MainWindow.xaml",
        "MainWindow.xaml.cs",
    ]
    missing = [f for f in required if not (ROOT / f).exists()]
    if missing:
        print(f"[FAIL] Missing required files: {missing}")
        return False
    print("  [PASS] All core project files and sync wrappers exist.")
    return True

def check_csharp_files():
    print("[2/5] Verifying C# code structure and UTF-8 integrity...")
    cs_files = list(ROOT.rglob("*.cs"))
    valid_count = 0
    for cs in cs_files:
        if any(part in cs.parts for part in ("bin", "obj", "publish")):
            continue
        try:
            content = cs.read_text(encoding="utf-8")
            if not content.strip():
                print(f"[FAIL] Empty C# file: {cs.relative_to(ROOT)}")
                return False
            valid_count += 1
        except (OSError, UnicodeError) as e:
            print(f"[FAIL] Error reading {cs.relative_to(ROOT)}: {e}")
            return False
    print(f"  [PASS] Verified {valid_count} C# source files.")
    return True

def check_synthetic_shas():
    print("[3/5] Enforcing zero synthetic commit SHAs...")
    synthetic_pattern = re.compile(r'\b(rel\d+|upg\d+|xtool\d+|dummy_sha|fake_sha|placeholder_sha)\b', re.IGNORECASE)
    text_extensions = {".md", ".cs", ".xaml", ".csproj", ".json", ".yml", ".yaml", ".ps1", ".bat", ".manifest"}
    
    violations = []
    for file in ROOT.rglob("*"):
        if file.is_file() and file.suffix.lower() in text_extensions:
            if any(part in file.parts for part in (".git", "bin", "obj", "publish", "scripts")):
                continue
            try:
                content = file.read_text(encoding="utf-8", errors="ignore")
                for line_idx, line in enumerate(content.splitlines(), start=1):
                    if synthetic_pattern.search(line):
                        violations.append(f"{file.relative_to(ROOT)}:{line_idx} - {line.strip()}")
            except OSError as e:
                print(f"[FAIL] Error reading {file.relative_to(ROOT)}: {e}")
                return False

    if violations:
        print(f"[FAIL] Found {len(violations)} synthetic SHA violations:")
        for v in violations[:10]:
            print(f"  {v}")
        return False
    print("  [PASS] Zero synthetic commit SHAs detected.")
    return True

def check_workflows():
    print("[4/5] Verifying GitHub workflows...")
    wf_dir = ROOT / ".github" / "workflows"
    if not wf_dir.exists():
        print("[FAIL] Missing .github/workflows directory.")
        return False
    workflows = list(wf_dir.glob("*.yml")) + list(wf_dir.glob("*.yaml"))
    if not workflows:
        print("[FAIL] No workflow files found in .github/workflows.")
        return False
    print(f"  [PASS] Verified {len(workflows)} CI workflow definitions.")
    return True

def check_theme_contrast():
    print("[5/5] Checking theme text contrast (WCAG >= 4.5:1)...")
    src = (ROOT / "Services" / "ThemeService.cs").read_text(encoding="utf-8")
    palettes = {}
    for name in ("Dark", "Light"):
        body = re.search(name + r" = new\(\)\s*\{(.*?)\};", src, re.DOTALL)
        if not body:
            print(f"[FAIL] {name} palette not found in ThemeService.cs")
            return False
        palettes[name] = dict(re.findall(r'\["(\w+)"\] = "(#[0-9A-Fa-f]{6})"', body.group(1)))

    def lum(h):
        c = [int(h[i:i + 2], 16) / 255 for i in (1, 3, 5)]
        c = [x / 12.92 if x <= 0.03928 else ((x + 0.055) / 1.055) ** 2.4 for x in c]
        return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2]

    def ratio(a, b):
        hi, lo = sorted((lum(a), lum(b)), reverse=True)
        return (hi + 0.05) / (lo + 0.05)

    texts = ("TextPrimary", "TextSecondary", "TextMuted", "AccentPrimary", "AccentCyan",
             "AccentGreen", "AccentRed", "AccentOrange", "AccentYellow")
    grounds = ("BgDark", "BgCard", "BgSidebar", "BgCardSubtle", "BgCardHover")
    badges = (("AccentPrimary", "BadgeBgPrimary"), ("AccentGreen", "BadgeBgSuccess"),
              ("AccentRed", "BadgeBgDanger"), ("AccentOrange", "BadgeBgWarning"))
    fails = []
    for name, p in palettes.items():
        for fg in texts:
            for bg in grounds:
                r = ratio(p[fg], p[bg])
                if r < 4.5:
                    fails.append(f"{name}: {fg} on {bg} = {r:.2f}")
        for fg, bg in badges:
            r = ratio(p[fg], p[bg])
            if r < 4.5:
                fails.append(f"{name}: {fg} on {bg} = {r:.2f}")
        r = ratio(p["BgDark"], p["AccentRed"])  # Hung Log count badge
        if r < 4.5:
            fails.append(f"{name}: BgDark on AccentRed = {r:.2f}")
        for fill in ("AccentFill", "AccentFillHover", "DangerFill"):
            r = ratio("#FFFFFF", p[fill])
            if r < 4.5:
                fails.append(f"{name}: white on {fill} = {r:.2f}")
    if fails:
        print(f"[FAIL] {len(fails)} contrast pairs below 4.5:1:")
        for x in fails:
            print(f"  {x}")
        return False
    print(f"  [PASS] {(len(texts) * len(grounds) + len(badges) + 4) * 2} text/background pairs clear 4.5:1 in both themes.")
    return True

def main():
    print(f"Running deterministic verification in {ROOT}\n")
    checks = [
        check_structure,
        check_csharp_files,
        check_synthetic_shas,
        check_workflows,
        check_theme_contrast,
    ]
    
    passed = 0
    errors = 0
    for check in checks:
        if check():
            passed += 1
        else:
            errors += 1
        print()
        
    print("=" * 50)
    print(f"Passed: {passed}   Errors: {errors}")
    if errors == 0:
        print("\nALL CHECKS PASSED DETERMINISTICALLY.")
        return 0
    else:
        print(f"\nVERIFICATION FAILED WITH {errors} ERROR(S).")
        return 1

if __name__ == "__main__":
    sys.exit(main())
