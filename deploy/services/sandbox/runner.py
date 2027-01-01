# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""The Python sandbox's runner: takes jobs the app leaves in /jobs, runs each in
isolation, and leaves the results beside them.

The container has no network at all (network_mode: none), a read-only root,
and only the capabilities needed to switch users. Each job:

  - runs as its own unprivileged user (one per slot: 20000 + slot), in a fresh
    directory on tmpfs that only that user can read;
  - gets the chat's files there, by name, and its code on stdin (never on the
    command line, which other users could read in /proc);
  - is limited in CPU time, memory, file size, open files and processes, and
    killed at its time limit, or when the app asks (the person pressed stop);
  - leaves nothing behind: every process of its user is killed afterwards and
    its directory wiped. Files it wrote (not the ones it was given) go back.

The protocol, all in /jobs (owned by the app's user, 0700):

  in/<id>/job.json    {"code": str, "timeout": seconds, "files": [names]}
  in/<id>/files/...   the chat's files
  cancel/<id>         stop that job
  out/<id>/result.json, out/<id>/files/...
  calls/<id>/<n>.json, <n>.out.json   a job with "calls": its program's calls of
                      the chat's tools (arena), relayed by the runner from a socket
                      in the job's directory; the app answers each as the person
  heartbeat           {"at": epoch seconds, "slots": n, "busy": n, "started": epoch
                      seconds}; the app treats the sandbox as down when it is
                      stale, and a job it took as lost when "started" changes
                      from the one when the job left in/ (written before a
                      runner takes its first job); "problem", when it cannot run
                      a job at all, says why
                      (an agent's job, SANDBOX_RUN=code-arena, has an "agent" part too:
                      see "The code review agent" below; its calls are the HTTP
                      requests its relay takes)
  reset               an admin's reset (Admin -> Monitoring; gen= and by= lines, read
                      and never run): the running jobs are stopped and the waiting
                      ones answered, each result saying so ("reset": "running" or
                      "waiting"), what is left of them killed, the jobs written
                      meanwhile answered too, and the runner starts again; the file
                      is gone once it is done (the app writes no job while it is there)

A main loop that has not turned for a minute (it hangs) ends the runner, and its
restart policy starts it again.

A job directory is written as in/.tmp-<id> and renamed, so it is whole when
seen; results the same way.
"""

import base64
import glob
import hmac
import http.server
import json
import os
import queue
import shutil
import signal
import socket
import stat
import subprocess
import sys
import tarfile
import threading
import time

# Its folders (the tests' own by SANDBOX_JOBS_DIR, SANDBOX_WORK_DIR and SANDBOX_PRIVATE_DIR).
JOBS = os.environ.get("SANDBOX_JOBS_DIR", "/jobs")
IN, RUN, OUT, CANCEL, CALLS = (os.path.join(JOBS, d) for d in ("in", "run", "out", "cancel", "calls"))
RESET = os.path.join(JOBS, "reset")
# How long a reset waits for the jobs it stopped to give their results, before it kills what is left of them.
RESET_WAIT = 15
# The main loop silent this long: it hangs, and the runner ends so that it is started again.
STALL_LIMIT = int(os.environ.get("SANDBOX_STALL_LIMIT", "60"))
# When this runner started: a restart drops the jobs it was running (prepare), and the app, seeing it change, stops waiting.
STARTED = time.time()
# A program's calls of the chat's tools: at most so many a run, each waited for at most so long.
MOST_CALLS = int(os.environ.get("SANDBOX_MOST_CALLS", "200"))
CALL_WAIT = 120
WORK = os.environ.get("SANDBOX_WORK_DIR", "/work")
PRIVATE = os.environ.get("SANDBOX_PRIVATE_DIR", "/tmp/runner")

SLOTS = max(1, int(os.environ.get("SANDBOX_SLOTS", "2")))
OWNER_UID = int(os.environ.get("SANDBOX_OWNER_UID", "1000"))
OWNER_GID = int(os.environ.get("SANDBOX_OWNER_GID", str(OWNER_UID)))
# What a job's code is: Python (the sandbox), a Blender script (the 3D sandbox, SANDBOX_RUN=blender: run by Blender
# headless, in the background, with no window and no add-ons of the person's), a Lean file (lean) or a code review's
# agent (code-arena).
RUN_KIND = os.environ.get("SANDBOX_RUN", "python")
MAX_TIMEOUT = int(os.environ.get("SANDBOX_MAX_TIMEOUT", "14400" if RUN_KIND == "code-arena" else "300"))
MEMORY_MB = int(os.environ.get("SANDBOX_JOB_MEMORY_MB", "3072"))
MAX_FILE_MB = 64
MAX_OUT_FILES = 20
MAX_OUT_FILE_MB = int(os.environ.get("SANDBOX_MAX_OUT_FILE_MB", "16"))
MAX_OUT_TOTAL_MB = int(os.environ.get("SANDBOX_MAX_OUT_TOTAL_MB", "32"))
MAX_STREAM = 64 * 1024
FIRST_UID = 20000
BLENDER = os.environ.get("SANDBOX_BLENDER", "/opt/blender/blender")
# The science lab's proof checker (SANDBOX_RUN=lean): a job's code is a Lean file, checked by lean against the Lean
# project's packages (Mathlib), found on LEAN_PATH.
LEAN = os.environ.get("SANDBOX_LEAN", "/opt/elan/bin/lean")
LEAN_PROJECT = os.environ.get("SANDBOX_LEAN_PROJECT", "/opt/lab")
LEAN_MEMORY_MB = int(os.environ.get("SANDBOX_LEAN_MEMORY_MB", "12288"))
# The code review agent (SANDBOX_RUN=code-arena): Code Arena's own program, how many requests a run's relay takes in all
# and at once, the largest body of one, and how long the agent has to write its result once it is told to stop.
CODE_ARENA = os.environ.get("SANDBOX_CODE_ARENA", "/opt/code-arena/code-arena")
MOST_REQUESTS = int(os.environ.get("SANDBOX_MOST_REQUESTS", "5000"))
REQUESTS_AT_ONCE = 8
AGENT_PROCESSES = 256
MAX_BODY = 32 * 1024 * 1024
STOP_GRACE = int(os.environ.get("SANDBOX_STOP_GRACE", "15"))

# The 3D sandbox's child: the limits (no address-space limit: Blender reserves far more than it uses, and the
# container's memory limit holds it), then Blender in the background running the code, saved as .main.py (a dot file:
# not given back).
BLENDER_PRELUDE = r"""
import os, resource, sys
cpu, fsize = int(sys.argv[1]), int(sys.argv[2])
for what, value in ((resource.RLIMIT_CPU, cpu), (resource.RLIMIT_FSIZE, fsize), (resource.RLIMIT_NOFILE, 512),
                    (resource.RLIMIT_NPROC, 256), (resource.RLIMIT_CORE, 0)):
    resource.setrlimit(what, (value, value))
try:
    with open("/proc/self/oom_score_adj", "w") as f:
        f.write("1000")
except OSError:
    pass
with open(".main.py", "w", encoding="utf-8") as f:
    f.write(sys.stdin.read())
blender = sys.argv[3]
os.execv(blender, [blender, "--background", "--factory-startup", "--python-exit-code", "1", "--python", ".main.py"])
"""

# The proof checker's child: the limits (no address-space limit: Lean maps Mathlib's library, about 7 GB of it
# touched by import Mathlib, pages that runs share; lean's own memory limit, 12 GB, and the container's hold it), then
# lean on the code, saved as .Proof.lean (a dot file: not given back), two threads.
LEAN_PRELUDE = r"""
import os, resource, sys
cpu, fsize, lean, memory = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3], sys.argv[4]
for what, value in ((resource.RLIMIT_CPU, cpu), (resource.RLIMIT_FSIZE, fsize), (resource.RLIMIT_NOFILE, 512),
                    (resource.RLIMIT_NPROC, 64), (resource.RLIMIT_CORE, 0)):
    resource.setrlimit(what, (value, value))
try:
    with open("/proc/self/oom_score_adj", "w") as f:
        f.write("1000")
except OSError:
    pass
with open(".Proof.lean", "w", encoding="utf-8") as f:
    f.write(sys.stdin.read())
os.execv(lean, [lean, "-j", "2", "-M", memory, ".Proof.lean"])
"""

# The agent's child: the job's own limits (its processors; memory it may allocate, a process; the largest file), then Code
# Arena. Nothing on its stdin.
AGENT_PRELUDE = r"""
import os, resource, sys
cpu, data, fsize, processes = (int(v) for v in sys.argv[1:5])
os.sched_setaffinity(0, [int(c) for c in sys.argv[5].split(",")])
for what, value in ((resource.RLIMIT_CPU, cpu), (resource.RLIMIT_DATA, data), (resource.RLIMIT_FSIZE, fsize), (resource.RLIMIT_NOFILE, 1024),
                    (resource.RLIMIT_NPROC, processes), (resource.RLIMIT_CORE, 0)):
    resource.setrlimit(what, (value, value))
try:
    with open("/proc/self/oom_score_adj", "w") as f:
        f.write("1000")
except OSError:
    pass
os.execv(sys.argv[6], sys.argv[6:])
"""

# Runs in the child, as the job's user: the limits first (hard ones too, so the
# code cannot raise them), then the code from stdin under the name main.py.
PRELUDE = r"""
import os, resource, sys
cpu, mem, fsize = (int(v) for v in sys.argv[1:4])
for what, value in ((resource.RLIMIT_CPU, cpu), (resource.RLIMIT_AS, mem), (resource.RLIMIT_FSIZE, fsize),
                    (resource.RLIMIT_NOFILE, 256), (resource.RLIMIT_NPROC, 64), (resource.RLIMIT_CORE, 0)):
    resource.setrlimit(what, (value, value))
try:
    with open("/proc/self/oom_score_adj", "w") as f:
        f.write("1000")  # when memory runs out, this dies, not the runner
except OSError:
    pass
del cpu, mem, fsize, what, value
# Safe mode: beside the job's own user, its limits and a container with no network and a read-only root, the code itself
# may write only in its folder (its TMPDIR is in it; the container's /tmp is every job's, so not there) and /dev/null,
# open no internet socket, and change no limit. An audit hook is
# called for every such act and cannot be taken away; a refusal is a PermissionError that says why.
def _safe_mode():
    import socket as _socket
    _home = os.path.realpath(".")
    _roots = (_home, os.path.realpath(os.environ.get("TMPDIR") or _home))
    _write = os.O_WRONLY | os.O_RDWR | os.O_CREAT | os.O_TRUNC | os.O_APPEND
    def _inside(path):
        try:
            real = os.path.realpath(os.fsdecode(path) if not isinstance(path, int) else "")
        except (TypeError, ValueError):
            return True
        return real == "/dev/null" or any(real == r or real.startswith(r + os.sep) for r in _roots)
    def _refuse(what, where):
        raise PermissionError(f"safe mode: {what} {where!r} is not allowed (only this run's own folder is written; there is no network)")
    def _hook(event, args):
        if event == "open" and args and isinstance(args[0], (str, bytes, os.PathLike)):
            mode, flags = args[1], args[2] if len(args) > 2 else 0
            writes = (isinstance(mode, str) and any(c in mode for c in "wax+")) or (isinstance(flags, int) and flags & _write)
            if writes and not _inside(args[0]):
                _refuse("writing", args[0])
        elif event in ("os.remove", "os.rmdir", "os.mkdir", "os.chmod", "os.chown", "os.truncate", "os.utime", "shutil.rmtree") and args:
            if not isinstance(args[0], int) and not _inside(args[0]):
                _refuse(event.split(".")[-1], args[0])
        elif event in ("os.rename", "os.link", "os.symlink") and len(args) > 1:
            if not _inside(args[0]) or not _inside(args[1]):
                _refuse(event.split(".")[-1], args[1])
        elif event in ("socket.connect", "socket.bind", "socket.sendto") and args:
            if getattr(args[0], "family", None) in (_socket.AF_INET, _socket.AF_INET6):
                _refuse("a network socket to", args[1] if len(args) > 1 else "")
        elif event == "resource.setrlimit":
            _refuse("changing the limit", args[0] if args else "")
    sys.addaudithook(_hook)
_safe_mode()
del _safe_mode
import warnings
warnings.filterwarnings("ignore", message=".*non-interactive.*")
_before = set(os.listdir("."))
_code = sys.stdin.read()
sys.argv = ["main.py"]
_status = 0
try:
    exec(compile(_code, "main.py", "exec"), {"__name__": "__main__", "__file__": "main.py", "__builtins__": __builtins__})
except SystemExit as e:
    _status = e.code if isinstance(e.code, int) else (0 if e.code is None else 1)
    if not isinstance(e.code, (int, type(None))):
        print(e.code, file=sys.stderr)
except BaseException:
    import traceback
    _t, _v, _tb = sys.exc_info()
    traceback.print_exception(_t, _v, _tb.tb_next)
    _status = 1
# Charts drawn and not saved are saved, so plt.show() works as people expect.
_plt = sys.modules.get("matplotlib.pyplot")
if _plt is not None and _plt.get_fignums():
    _made = [f for f in set(os.listdir(".")) - _before if f.lower().endswith((".png", ".jpg", ".jpeg", ".svg", ".pdf"))]
    if not _made:
        for _i, _n in enumerate(_plt.get_fignums(), 1):
            _plt.figure(_n).savefig(f"figure-{_i}.png", dpi=120, bbox_inches="tight")
sys.stdout.flush()
sys.stderr.flush()
os._exit(_status)
"""


def log(*parts):
    print(time.strftime("%H:%M:%S"), *parts, flush=True)


def owned(path, mode):
    os.chmod(path, mode)
    os.chown(path, OWNER_UID, OWNER_GID)


def prepare():
    os.makedirs(PRIVATE, mode=0o700, exist_ok=True)
    os.makedirs(WORK, exist_ok=True)
    os.chmod(WORK, 0o711)
    owned(JOBS, 0o700)
    for d in (IN, OUT, CANCEL, CALLS):
        os.makedirs(d, exist_ok=True)
        owned(d, 0o700)
    for stale in os.listdir(CALLS):
        shutil.rmtree(os.path.join(CALLS, stale), ignore_errors=True)
    os.makedirs(RUN, exist_ok=True)
    os.chmod(RUN, 0o700)
    # A job that was running when the sandbox stopped is not run again.
    for stale in os.listdir(RUN):
        shutil.rmtree(os.path.join(RUN, stale), ignore_errors=True)


def safe_name(name):
    name = os.path.basename(name.replace("\\", "/")).strip()
    return name if name and not name.startswith(".") else None


def kill_user(uid):
    """Every process of this user, whatever it did to escape its session."""
    subprocess.run([sys.executable, "-I", "-c", "import os, signal\ntry: os.kill(-1, signal.SIGKILL)\nexcept ProcessLookupError: pass"],
                   user=uid, group=uid, extra_groups=[], env={}, cwd="/", check=False, timeout=10)


def read_stream(path):
    size = os.path.getsize(path)
    with open(path, "rb") as f:
        head = f.read(MAX_STREAM)
    text = head.decode("utf-8", "replace")
    return text, size > MAX_STREAM


class Calls:
    """A job's calls of the app: each left in calls/<id>/<n>.json, its answer read from <n>.out.json, both gone once read."""

    def __init__(self, job_id, most, wait):
        self.dir = os.path.join(CALLS, job_id)
        os.makedirs(self.dir, exist_ok=True)
        owned(self.dir, 0o700)
        self.most, self.wait, self.count = most, wait, 0
        self.lock = threading.Lock()
        self.done = threading.Event()

    def ask(self, name, args):
        """The app's answer; None when it gave none in time. A call too many is not asked: TooMany."""
        with self.lock:
            if self.count >= self.most:
                raise TooMany
            self.count += 1
            n = self.count
        tmp, path, answer = (os.path.join(self.dir, x) for x in (f".tmp-{n}.json", f"{n}.json", f"{n}.out.json"))
        with open(tmp, "w", encoding="utf-8") as out:
            json.dump({"name": name, "args": args}, out)
        os.chown(tmp, OWNER_UID, OWNER_GID)
        os.rename(tmp, path)
        until = None if self.wait is None else time.monotonic() + self.wait
        while not os.path.exists(answer):
            if self.done.is_set() or (until is not None and time.monotonic() > until):
                return None
            time.sleep(0.02)
        with open(answer, encoding="utf-8") as f:
            said = json.load(f)
        for spent in (path, answer):
            try:
                os.remove(spent)
            except OSError:
                pass
        return said

    def close(self):
        self.done.set()
        shutil.rmtree(self.dir, ignore_errors=True)


class TooMany(Exception):
    """A job's calls are used up."""


class Relay:
    """The job's way to the chat's tools: a socket in its directory, one JSON line a call each way. Each call is left in
    calls/<id>/<n>.json for the app, which answers it as the person in <n>.out.json; the program gets that answer. The
    socket is the job user's only; the job has no network."""

    def __init__(self, job_id, work, uid):
        self.calls = Calls(job_id, MOST_CALLS, CALL_WAIT)
        self.path = os.path.join(work, ".arena.sock")
        self.sock = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        self.sock.bind(self.path)
        os.chown(self.path, uid, uid)
        os.chmod(self.path, 0o600)
        self.sock.listen(4)
        self.sock.settimeout(0.2)
        self.done = self.calls.done
        self.thread = threading.Thread(target=self.serve, daemon=True)
        self.thread.start()

    def serve(self):
        while not self.done.is_set():
            try:
                conn, _ = self.sock.accept()
            except socket.timeout:
                continue
            except OSError:
                return
            threading.Thread(target=self.talk, args=(conn,), daemon=True).start()

    def talk(self, conn):
        with conn, conn.makefile("rwb") as f:
            for line in f:
                f.write((json.dumps(self.call(line)) + "\n").encode("utf-8"))
                f.flush()

    def call(self, line):
        try:
            asked = json.loads(line)
            if not isinstance(asked, dict) or not isinstance(asked.get("name"), str):
                return {"ok": False, "error": "A call is {\"name\": ..., \"args\": {...}}."}
        except ValueError:
            return {"ok": False, "error": "A call is one line of JSON."}
        try:
            return self.calls.ask(asked["name"], asked.get("args") or {}) or {"ok": False, "error": "The chat did not answer this call in time."}
        except TooMany:
            return {"ok": False, "error": f"A program makes at most {MOST_CALLS} calls of the chat's tools."}

    def close(self):
        self.done.set()
        try:
            self.sock.close()
        except OSError:
            pass
        self.calls.close()


def run_job(slot, job_id):
    src = os.path.join(RUN, job_id)
    uid = FIRST_UID + slot
    work = os.path.join(WORK, str(slot))
    tmp_out = os.path.join(OUT, f".tmp-{job_id}")
    result = {"exit_code": None, "timed_out": False, "cancelled": False, "stdout": "", "stderr": "", "files": [], "skipped_files": []}
    started = time.monotonic()
    relay = None
    try:
        with open(os.path.join(src, "job.json"), encoding="utf-8") as f:
            job = json.load(f)
        timeout = max(1, min(int(job.get("timeout", 60)), MAX_TIMEOUT))
        shutil.rmtree(work, ignore_errors=True)
        os.mkdir(work, 0o700)
        os.makedirs(os.path.join(work, ".tmp"), 0o700)
        given = {}
        for name in job.get("files", []):
            # The chat's tools for a program that calls them (arena reads them): the one dot file a job is given.
            safe = ".arena-tools.json" if name == ".arena-tools.json" and job.get("calls") else safe_name(name)
            if safe is None or not os.path.isfile(os.path.join(src, "files", name)):
                continue
            target = os.path.join(work, safe)
            shutil.copyfile(os.path.join(src, "files", name), target)
            given[safe] = os.path.getsize(target), os.path.getmtime(target)
        for root, dirs, files in os.walk(work):
            for p in [root] + [os.path.join(root, x) for x in dirs + files]:
                os.chown(p, uid, uid)
        if job.get("calls"):
            # Its program calls the chat's tools (arena): through a socket here, relayed to the app.
            relay = Relay(job_id, work, uid)

        env = {
            "PATH": "/usr/local/bin:/usr/bin:/bin", "HOME": work, "TMPDIR": os.path.join(work, ".tmp"), "LANG": "C.UTF-8",
            "MPLBACKEND": "Agg", "MPLCONFIGDIR": "/opt/mplconfig",
            # One thread each: a run gets one CPU, and every pool a library starts per host core (and every
            # malloc arena per thread) reserves address space, which is what the run's memory limit counts.
            "OPENBLAS_NUM_THREADS": "1", "OMP_NUM_THREADS": "1", "MKL_NUM_THREADS": "1", "NUMEXPR_NUM_THREADS": "1",
            "POLARS_MAX_THREADS": "1", "RAYON_NUM_THREADS": "1", "NUMBA_NUM_THREADS": "1", "OPENCV_FOR_THREADS_NUM": "1",
            "MALLOC_ARENA_MAX": "2",
        }
        if relay is not None:
            env["ARENA_SOCKET"] = relay.path
        if RUN_KIND == "lean":
            env["LEAN_PATH"] = ":".join(sorted(glob.glob(os.path.join(LEAN_PROJECT, ".lake", "packages", "*", ".lake", "build", "lib", "lean"))))
        out_path, err_path = os.path.join(PRIVATE, f"{slot}.out"), os.path.join(PRIVATE, f"{slot}.err")
        # The streams are files in the runner's own directory, handed to the child open.
        with open(out_path, "wb") as out, open(err_path, "wb") as err:
            command = ([sys.executable, "-I", "-c", BLENDER_PRELUDE, str(timeout + 1), str(MAX_FILE_MB * 1024 * 1024), BLENDER]
                       if RUN_KIND == "blender" else
                       [sys.executable, "-I", "-c", LEAN_PRELUDE, str(timeout + 1), str(MAX_FILE_MB * 1024 * 1024), LEAN, str(LEAN_MEMORY_MB)]
                       if RUN_KIND == "lean" else
                       [sys.executable, "-I", "-c", PRELUDE, str(timeout + 1), str(MEMORY_MB * 1024 * 1024), str(MAX_FILE_MB * 1024 * 1024)])
            proc = subprocess.Popen(
                command,
                cwd=work, env=env, stdin=subprocess.PIPE, stdout=out, stderr=err,
                user=uid, group=uid, extra_groups=[], start_new_session=True, close_fds=True)
            try:
                proc.stdin.write(job.get("code", "").encode("utf-8"))
                proc.stdin.close()
            except BrokenPipeError:
                pass
            deadline = started + timeout
            while proc.poll() is None:
                if os.path.exists(os.path.join(CANCEL, job_id)):
                    result["cancelled"] = True
                    break
                if time.monotonic() > deadline:
                    result["timed_out"] = True
                    break
                time.sleep(0.05)
            if proc.poll() is None:
                os.killpg(proc.pid, signal.SIGKILL)
            code = proc.wait()
        kill_user(uid)
        result["exit_code"] = code
        if code == -signal.SIGKILL and not result["timed_out"] and not result["cancelled"]:
            result["killed"] = "The code was killed: most likely it ran out of memory."
        elif code == -signal.SIGXCPU:
            result["timed_out"] = True
        elif code == -signal.SIGXFSZ:
            result["killed"] = f"The code wrote a file larger than {MAX_FILE_MB} MB."
        result["stdout"], result["stdout_cut"] = read_stream(out_path)
        result["stderr"], result["stderr_cut"] = read_stream(err_path)

        # What it wrote: new or changed files, not hidden ones, within limits.
        os.makedirs(os.path.join(tmp_out, "files"))
        total = 0
        for root, dirs, files in os.walk(work):
            dirs[:] = sorted(d for d in dirs if not d.startswith("."))
            for name in sorted(files):
                if name.startswith("."):
                    continue
                path = os.path.join(root, name)
                if os.path.islink(path) or not os.path.isfile(path):
                    continue
                rel = os.path.relpath(path, work)
                size = os.path.getsize(path)
                if rel in given and given[rel] == (size, os.path.getmtime(path)):
                    continue
                shown = rel.replace(os.sep, "_")
                if len(result["files"]) >= MAX_OUT_FILES or size > MAX_OUT_FILE_MB * 1024 * 1024 or total + size > MAX_OUT_TOTAL_MB * 1024 * 1024:
                    result["skipped_files"].append(shown)
                    continue
                shutil.copyfile(path, os.path.join(tmp_out, "files", shown))
                result["files"].append(shown)
                total += size
    except Exception as ex:  # the job failed to run, not the code in it
        result["error"] = f"The sandbox could not run this: {type(ex).__name__}: {ex}"
        log("job", job_id, "failed:", repr(ex))
    finally:
        if relay is not None:
            relay.close()
            result["calls"] = relay.calls.count
        try:
            kill_user(uid)
        except Exception as ex:
            log("could not clear user", uid, repr(ex))
        shutil.rmtree(work, ignore_errors=True)
        shutil.rmtree(src, ignore_errors=True)
        cancel = os.path.join(CANCEL, job_id)
        if os.path.exists(cancel):
            os.remove(cancel)
    if result["cancelled"] and resetting.is_set():
        result["reset"] = "running"
    result["duration_ms"] = int((time.monotonic() - started) * 1000)
    deliver(job_id, result, tmp_out)
    log("job", job_id, "slot", slot, "exit", result["exit_code"], "timed out" if result["timed_out"] else "", f"{result['duration_ms']} ms")


# --- The code review agent ------------------------------------------------------------------------------------------------
#
# SANDBOX_RUN=code-arena. Its job.json has, beside "timeout" (the run's wall clock) and "calls": true:
#
#   "agent": {"key": str, "cpus": n, "memory_mb": n, "disk_mb": n}
#   files/workspace.tar   the code to review (folders and plain files; anything else in it is left out)
#   files/job.json        Code Arena's own job file
#
# It runs `code-arena -p "" --job-file … --result-file … --output json -C workspace --benchmark` as the slot's user, the code
# and the job file root's and read only, with a home of its own that goes with it. The container has no network: the one
# address it can ask is a relay on this loopback, which takes only requests that carry the run's key and leaves each for the
# app as a call ("http"): the app decides what may be asked, and asks it. out/<id>/files/result.json is what it wrote.


def agent_problem():
    """Why no agent can run here, or None."""
    if not os.path.isfile(CODE_ARENA):
        return f"Code Arena's program is not in it ({CODE_ARENA})."
    return None if os.access(CODE_ARENA, os.X_OK) else f"Code Arena's program in it cannot be run ({CODE_ARENA} is not executable)."


class HttpRelay:
    """The agent's way to the app: an HTTP server on the loopback, each request a call of its own."""

    def __init__(self, job_id, key):
        self.calls = calls = Calls(job_id, MOST_REQUESTS, None)
        room = threading.BoundedSemaphore(REQUESTS_AT_ONCE)
        expected = f"Bearer {key}".encode("utf-8")

        class Handler(http.server.BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def log_message(self, *args):
                pass

            def say(self, status, headers, body):
                try:
                    self.send_response(status)
                    for name, value in headers.items():
                        self.send_header(name, value)
                    self.send_header("Content-Length", str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                except OSError:
                    self.close_connection = True  # the agent hung up

            def refuse(self, status, why):
                self.close_connection = True
                self.say(status, {"Content-Type": "application/json", "Connection": "close"}, json.dumps({"error": {"message": why, "type": "sandbox"}}).encode("utf-8"))

            def relay(self):
                # Another job's program is on this loopback too: a request without this run's key is nobody's here.
                given = self.headers.get("Authorization") or (f"Bearer {self.headers['x-api-key']}" if self.headers.get("x-api-key") else "")
                if not hmac.compare_digest(given.encode("utf-8"), expected):
                    return self.refuse(401, "This relay takes only its own run's key.")
                if self.headers.get("Transfer-Encoding"):
                    return self.refuse(411, "Send the body with its length.")
                try:
                    length = int(self.headers.get("Content-Length") or 0)
                except ValueError:
                    length = -1
                if not 0 <= length <= MAX_BODY:
                    return self.refuse(413, f"A request's body is at most {MAX_BODY // 1024 // 1024} MB.")
                with room:
                    body = self.rfile.read(length).decode("utf-8", "replace")
                    sent = {k.lower(): v for k, v in self.headers.items() if k.lower() not in ("authorization", "x-api-key")}
                    try:
                        said = calls.ask("http", {"method": self.command, "path": self.path, "headers": sent, "body": body})
                    except TooMany:
                        return self.refuse(429, f"A run makes at most {MOST_REQUESTS} requests.")
                if said is None or not isinstance(said.get("status"), int):
                    return self.refuse(502, "The app did not answer this request.")
                return self.say(said["status"], {str(k): str(v) for k, v in (said.get("headers") or {}).items()}, base64.b64decode(said["body64"]) if said.get("body64") else str(said.get("body") or "").encode("utf-8"))

            do_GET = do_POST = do_PUT = do_PATCH = do_DELETE = do_HEAD = do_CONNECT = do_OPTIONS = relay

        self.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.server.daemon_threads = True
        self.url = f"http://127.0.0.1:{self.server.server_address[1]}"
        threading.Thread(target=self.server.serve_forever, kwargs={"poll_interval": 0.1}, daemon=True).start()

    def close(self):
        self.calls.close()
        self.server.shutdown()
        self.server.server_close()


def unpack(archive, folder):
    """The code to review, in place: folders and plain files only, read by everyone and written by nobody."""
    with tarfile.open(archive) as tar:
        tar.extractall(folder, members=[m for m in tar.getmembers() if m.isreg() or m.isdir()], filter="data")
    for root, dirs, files in os.walk(folder):
        for name in files:
            os.chmod(os.path.join(root, name), 0o444)
        for name in dirs:
            os.chmod(os.path.join(root, name), 0o755)
    for root, _, _ in os.walk(folder, topdown=False):
        os.chmod(root, 0o555)


def wipe(folder):
    """A folder gone, the read-only ones in it too."""
    for root, _, _ in os.walk(folder):
        try:
            os.chmod(root, 0o700)
        except OSError:
            pass
    shutil.rmtree(folder, ignore_errors=True)


def size_of(folders):
    """The bytes in these folders' files; one that goes while it is counted counts nothing."""
    total = 0
    for folder in folders:
        for root, _, files in os.walk(folder):
            for name in files:
                try:
                    total += os.lstat(os.path.join(root, name)).st_blocks * 512
                except OSError:
                    pass
    return total


def read_result(path, most):
    """What the agent wrote as its result, or None: a plain file of its own only, never one a link leads to."""
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    except OSError:
        return None
    with os.fdopen(fd, "rb") as f:
        found = os.fstat(f.fileno())
        return f.read() if stat.S_ISREG(found.st_mode) and found.st_size <= most else None


def tail(path, most):
    size = os.path.getsize(path)
    with open(path, "rb") as f:
        f.seek(max(0, size - most))
        return f.read().decode("utf-8", "replace"), size > most


def run_agent(slot, job_id):
    src = os.path.join(RUN, job_id)
    uid = FIRST_UID + slot
    work = os.path.join(WORK, str(slot))
    tmp_out = os.path.join(OUT, f".tmp-{job_id}")
    result = {"exit_code": None, "timed_out": False, "cancelled": False, "stdout": "", "stdout_cut": False, "stderr": "", "stderr_cut": False, "files": [], "skipped_files": []}
    started = time.monotonic()
    relay = None
    try:
        if (problem := agent_problem()) is not None:
            raise RuntimeError(problem)
        with open(os.path.join(src, "job.json"), encoding="utf-8") as f:
            job = json.load(f)
        agent = job["agent"]
        timeout = max(1, min(int(job.get("timeout", 60)), MAX_TIMEOUT))
        memory, disk = (max(1, int(agent[k])) * 1024 * 1024 for k in ("memory_mb", "disk_mb"))
        wipe(work)
        os.mkdir(work)
        os.chmod(work, 0o711)
        workspace, given = os.path.join(work, "workspace"), os.path.join(work, "job.json")
        os.mkdir(workspace)
        unpack(os.path.join(src, "files", "workspace.tar"), workspace)
        shutil.copyfile(os.path.join(src, "files", "job.json"), given)
        os.chmod(given, 0o444)
        own = {name: os.path.join(work, name) for name in ("home", "code-arena", "tmp", "out")}
        for folder in own.values():
            os.mkdir(folder, 0o700)
            os.chown(folder, uid, uid)
        # The skills the app chose for the run, where Code Arena looks for a person's own: read, and not its to change.
        if os.path.exists(given_skills := os.path.join(src, "files", "skills.tar")):
            config = os.path.join(own["code-arena"], "config")
            os.makedirs(os.path.join(config, "skills"))
            unpack(given_skills, os.path.join(config, "skills"))
            os.chown(config, uid, uid)
        relay = HttpRelay(job_id, agent["key"])
        # Its processors: its slot's share of those the container has, so two runs do not sit on the same ones.
        there = sorted(os.sched_getaffinity(0))
        count = max(1, min(int(agent["cpus"]), len(there)))
        mine = sorted({there[(slot * count + i) % len(there)] for i in range(count)})
        env = {
            "PATH": "/usr/local/bin:/usr/bin:/bin", "HOME": own["home"], "TMPDIR": own["tmp"], "LANG": "C.UTF-8",
            "CODE_ARENA_HOME": own["code-arena"], "CODE_ARENA_BENCHMARK": "1", "ARENA_URL": relay.url, "ARENA_GATEWAY_URL": relay.url,
            "ARENA_API_KEY": agent["key"], "NO_PROXY": "127.0.0.1,localhost", "TOKIO_WORKER_THREADS": str(count),
        }
        if agent.get("fetch"):
            env["ARENA_FETCH_URL"] = f"{relay.url}/fetch"
        out_path, err_path = os.path.join(PRIVATE, f"{slot}.out"), os.path.join(PRIVATE, f"{slot}.err")
        answer = os.path.join(own["out"], "result.json")
        with open(out_path, "wb") as out, open(err_path, "wb") as err:
            proc = subprocess.Popen(
                [sys.executable, "-I", "-c", AGENT_PRELUDE, str((timeout + STOP_GRACE) * count), str(memory), str(disk), str(AGENT_PROCESSES), ",".join(map(str, mine)),
                 CODE_ARENA, "-p", "", "--job-file", given, "--result-file", answer, "--output", "json", "-C", workspace, "--benchmark"],
                cwd=own["home"], env=env, stdin=subprocess.DEVNULL, stdout=out, stderr=err,
                user=uid, group=uid, extra_groups=[], start_new_session=True, close_fds=True)
            deadline, look = started + timeout, 0.0
            while proc.poll() is None:
                now = time.monotonic()
                if os.path.exists(os.path.join(CANCEL, job_id)):
                    result["cancelled"] = True
                    break
                if now > deadline:
                    result["timed_out"] = True
                    break
                if now >= look:
                    look = now + 1
                    if size_of(own.values()) + os.path.getsize(out_path) + os.path.getsize(err_path) > disk:
                        result["killed"] = f"It wrote more than its {agent['disk_mb']} MB of disk."
                        break
                time.sleep(0.05)
            if proc.poll() is None:
                # Told to stop, so it writes what it has; killed when it does not.
                os.killpg(proc.pid, signal.SIGTERM)
                try:
                    proc.wait(STOP_GRACE)
                except subprocess.TimeoutExpired:
                    os.killpg(proc.pid, signal.SIGKILL)
            code = proc.wait()
        kill_user(uid)
        result["exit_code"] = code
        if "killed" not in result and not result["timed_out"] and not result["cancelled"]:
            if code == -signal.SIGKILL:
                result["killed"] = "It was killed: most likely the sandbox ran out of memory."
            elif code == -signal.SIGXCPU:
                result["timed_out"] = True
            elif code == -signal.SIGXFSZ:
                result["killed"] = f"It wrote a file larger than its {agent['disk_mb']} MB of disk."
        result["stdout"], result["stdout_cut"] = tail(out_path, 4 * 1024)
        result["stderr"], result["stderr_cut"] = tail(err_path, 16 * 1024)
        os.makedirs(os.path.join(tmp_out, "files"))
        if (wrote := read_result(answer, MAX_OUT_FILE_MB * 1024 * 1024)) is not None:
            with open(os.path.join(tmp_out, "files", "result.json"), "wb") as f:
                f.write(wrote)
            result["files"].append("result.json")
        elif os.path.lexists(answer):
            result["skipped_files"].append("result.json")
    except Exception as ex:  # the run could not be made, not the agent in it
        result["error"] = str(ex) if isinstance(ex, RuntimeError) else f"The sandbox could not run this: {type(ex).__name__}: {ex}"
        log("job", job_id, "failed:", repr(ex))
    finally:
        if relay is not None:
            relay.close()
            result["calls"] = relay.calls.count
        try:
            kill_user(uid)
        except Exception as ex:
            log("could not clear user", uid, repr(ex))
        wipe(work)
        shutil.rmtree(src, ignore_errors=True)
        cancel = os.path.join(CANCEL, job_id)
        if os.path.exists(cancel):
            os.remove(cancel)
    if result["cancelled"] and resetting.is_set():
        result["reset"] = "running"
    result["duration_ms"] = int((time.monotonic() - started) * 1000)
    deliver(job_id, result, tmp_out)
    log("agent", job_id, "slot", slot, "exit", result["exit_code"], "timed out" if result["timed_out"] else "", f"{result['duration_ms']} ms")


def deliver(job_id, result, tmp_out):
    """A job's result (and the files beside it in tmp_out) put where the app reads it, whole."""
    os.makedirs(os.path.join(tmp_out, "files"), exist_ok=True)
    with open(os.path.join(tmp_out, "result.json"), "w", encoding="utf-8") as f:
        json.dump(result, f)
    for root, dirs, files in os.walk(tmp_out):
        for p in [root] + [os.path.join(root, x) for x in dirs + files]:
            os.chown(p, OWNER_UID, OWNER_GID)
    os.rename(tmp_out, os.path.join(OUT, job_id))


def reset_result(why):
    """The result of a job an admin's reset stopped ("running") or never ran ("waiting")."""
    return {"exit_code": None, "timed_out": False, "cancelled": True, "stdout": "", "stdout_cut": False, "stderr": "", "stderr_cut": False,
            "files": [], "skipped_files": [], "reset": why, "duration_ms": 0}


def asked_by():
    """Who asked for the reset, as the app wrote it (for the log)."""
    try:
        with open(RESET, encoding="utf-8") as f:
            return next((line[3:].strip() for line in f if line.startswith("by=")), "")
    except OSError:
        return ""


def answer_waiting():
    """The jobs waiting in in/ answered as never run (a reset's) and taken away: how many."""
    waiting = sorted(n for n in os.listdir(IN) if not n.startswith("."))
    for job_id in waiting:
        try:
            deliver(job_id, reset_result("waiting"), os.path.join(OUT, f".tmp-reset-{job_id}"))
        except OSError as ex:
            log("reset: could not answer", job_id, repr(ex))
        shutil.rmtree(os.path.join(IN, job_id), ignore_errors=True)
    return len(waiting)


def reset():
    """An admin's reset: the running jobs stopped and the waiting ones answered, each told so, what is left killed, and
    the runner started again in place (a new "started"). The main loop calls it, so nothing new runs meanwhile."""
    global last_tick
    by = asked_by()
    running = sorted(os.listdir(RUN))
    resetting.set()
    for job_id in running:
        cancel = os.path.join(CANCEL, job_id)
        open(cancel, "w").close()
        owned(cancel, 0o600)
    waiting = answer_waiting()
    log(f"reset asked{' by ' + by if by else ''}: stopping {len(running)} running, {waiting} waiting answered")
    until = time.monotonic() + RESET_WAIT
    while busy > 0 and time.monotonic() < until:
        last_tick = time.monotonic()
        time.sleep(0.05)
    # A job that did not give its result in time is told here instead.
    for job_id in list(taken.values()):
        try:
            deliver(job_id, reset_result("running"), os.path.join(OUT, f".tmp-reset-{job_id}"))
        except OSError as ex:
            log("reset: could not answer", job_id, repr(ex))
    for slot in range(SLOTS):
        last_tick = time.monotonic()
        try:
            kill_user(FIRST_UID + slot)
        except Exception as ex:
            log("reset: could not clear user", FIRST_UID + slot, repr(ex))
    for name in os.listdir(WORK):
        path = os.path.join(WORK, name)
        shutil.rmtree(path, ignore_errors=True) if os.path.isdir(path) else os.remove(path)
    # Jobs written while it ran are answered too, while the ask is still there: none is left for the runner after.
    late = answer_waiting()
    if late:
        log(f"reset: {late} more waiting answered")
    try:
        os.remove(RESET)
    except FileNotFoundError:
        pass
    log("reset done: starting again")
    sys.stdout.flush()
    os.execv(sys.executable, sys.orig_argv)


busy = 0
busy_lock = threading.Lock()
# The job each slot runs now, by slot.
taken = {}
# Set while an admin's reset stops the running jobs: their results say so.
resetting = threading.Event()
# When the main loop last turned (time.monotonic()): the heartbeat ends a runner whose loop hangs.
last_tick = time.monotonic()


def worker(slot, jobs, free):
    global busy
    while True:
        job_id = jobs.get()
        taken[slot] = job_id
        try:
            (run_agent if RUN_KIND == "code-arena" else run_job)(slot, job_id)
        finally:
            taken.pop(slot, None)
            with busy_lock:
                busy -= 1
            free.put((slot, jobs))


def beat():
    """The heartbeat written and leftovers cleared; a main loop that hangs ends the runner, to be started again."""
    if time.monotonic() - last_tick > STALL_LIMIT:
        log(f"the main loop has not turned for {STALL_LIMIT} s: ending, to be started again")
        sys.stdout.flush()
        os._exit(70)
    try:
        tmp = os.path.join(JOBS, ".heartbeat")
        said = {"at": time.time(), "slots": SLOTS, "busy": busy, "started": STARTED}
        if RUN_KIND == "code-arena" and (problem := agent_problem()) is not None:
            said["problem"] = problem
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(said, f)
        os.chown(tmp, OWNER_UID, OWNER_GID)
        os.replace(tmp, os.path.join(JOBS, "heartbeat"))
        # Leftovers of an app that went away: results never collected, jobs half written.
        now = time.time()
        for d in (IN, OUT, CANCEL):
            for name in os.listdir(d):
                path = os.path.join(d, name)
                if now - os.path.getmtime(path) > 900:
                    shutil.rmtree(path, ignore_errors=True) if os.path.isdir(path) else os.remove(path)
    except Exception as ex:
        log("heartbeat:", repr(ex))


def heartbeat():
    while True:
        beat()
        time.sleep(2)


def main():
    global busy, last_tick
    prepare()
    slots = queue.Queue()
    for slot in range(SLOTS):
        jobs = queue.Queue()
        threading.Thread(target=worker, args=(slot, jobs, slots), daemon=True).start()
        slots.put((slot, jobs))
    # This runner's "started" is in the heartbeat before it takes a job: the app reads it when the job leaves in/, and
    # so tells a job this runner took from one the runner before it lost.
    beat()
    threading.Thread(target=heartbeat, daemon=True).start()
    log(f"sandbox: {SLOTS} slots, {MEMORY_MB} MB and at most {MAX_TIMEOUT} s a job, no network")
    free = {}
    while True:
        last_tick = time.monotonic()
        if os.path.exists(RESET):
            reset()
        # A slot whose job ended is free again.
        while not slots.empty():
            slot, jobs = slots.get()
            free[slot] = jobs
        waiting = sorted(n for n in os.listdir(IN) if not n.startswith("."))
        for job_id in waiting:
            if not free:
                break
            try:
                os.rename(os.path.join(IN, job_id), os.path.join(RUN, job_id))
            except OSError:
                continue
            slot = min(free)
            jobs = free.pop(slot)
            with busy_lock:
                busy += 1
            jobs.put(job_id)
        time.sleep(0.1)


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(0))
    main()
