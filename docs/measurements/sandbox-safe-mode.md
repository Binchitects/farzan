# The Python sandbox in safe mode

Measured 2026-12-02 on the image the live stack runs (`arena-sandbox`), in a throwaway container as the sandbox runs its
jobs: no network, a read-only root, the job's own user (20000), its folder on tmpfs, `HOME` and `TMPDIR` in it, and the
job's prelude from `deploy/services/sandbox/runner.py` with the job's limits (CPU 1,800 s, address space 4 GB, files
256 MB). The job is `tools/sandbox/safe-mode-measure.py`: what the science lab, the media studio, Ask your data's charts,
documents and tools as code (`run_code`) lean on.

| Step | Safe mode | Before (no audit hook) |
|---|---|---|
| numpy and pandas: a frame written to CSV | ok, 0.5 s | ok, 0.3 s |
| matplotlib: a chart saved | ok, 0.7 s | ok, 0.5 s |
| sympy: an integral | ok, 0.3 s | ok, 0.2 s |
| RDKit: a molecule's weight | ok, 0.1 s | ok, 0.0 s |
| Qiskit and Aer: a Bell circuit, 100 shots | ok, 0.4 s | ok, 0.2 s |
| openpyxl: a workbook saved | ok, 0.1 s | ok, 0.1 s |
| python-docx, then LibreOffice to PDF (a program run) | ok, 1.1 s | ok, 0.8 s |
| Pillow, then ffmpeg (a program run) | ok, 0.2 s | ok, 0.1 s |
| DuckDB, after all of the above in one job | failed: address space | failed: address space |
| DuckDB alone, at the job's default (3 GB) | ok | ok |

Everything the jobs use runs the same in safe mode. DuckDB fails only when one job has already loaded every other stack
above and its address space (the job's limit) is spent, with or without safe mode; alone it runs.

What safe mode refuses, tested in `tests/deploy/test_sandbox_runner.py` (`SafeModeTests`): writing, creating, removing,
renaming, linking, `chmod`-ing or emptying anything outside the job's own folder (the container's shared `/tmp`
included, and a link inside that leads outside), a network socket (TCP or UDP, IPv4 or IPv6), and changing a limit.
Memory past the job's limit is the job's `MemoryError`. A Unix socket (the tools' socket of `run_code`) works.
