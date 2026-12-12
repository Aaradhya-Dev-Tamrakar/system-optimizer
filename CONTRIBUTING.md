# Contributing to WinGovernor

Link each change to its tracking issue. Open a focused pull request and describe the impact on installation, startup, updates, optimization, and recovery. Follow the [project build instructions](README.md#build-and-run).

Run the deterministic checks and the suites affected by your change.

```powershell
python scripts/verify.py
dotnet test tests/WinGovernor.Tests -c Release
dotnet test tests/WinGovernor.Diagnostics.Tests -c Release
```

Use the [validation runbook](docs/testing/validation.md) for device coverage and test evidence. Record the checks you ran and any gaps. For UI changes, attach screenshots taken from the tested build.

Report suspected vulnerabilities using the [security policy](SECURITY.md).
