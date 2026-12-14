# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
deploy/scripts/backup.sh: removing old backups on request (--prune, what Admin ->
Storage previews, since the app sees the backups read only), and a backups folder
Docker made root's, with fake docker on PATH (nothing runs). And the app's mount of
the folder: the host's `docker compose config`, when it has one, which only reads.
"""
from __future__ import annotations

import json
import os
import re
import shutil
import subprocess
import unittest
from datetime import datetime, timedelta
from pathlib import Path

from support import REPO, Sandbox


class PitrRestoreTests(unittest.TestCase):
    """A restore on a host with pitr.yml: Postgres restored without its WAL archiving, then pgBackRest's archive of the
    cluster before kept beside and a stanza made for the new cluster."""

    def setUp(self):
        self.s = Sandbox()

    def tearDown(self):
        self.s.cleanup()

    def restore(self, private: bool = False, **env: str):
        """A restore of one backup on a pitr.yml host with an archive of the cluster before; private: as Postgres's
        own folder is to the host's user, not to be listed."""
        import gzip
        import hashlib
        s = self.s
        s.write("pitr.yml", "services: {}\n")
        s.write(".env", "DB_PASSWORD=x\nCOMPOSE_FILE=docker-compose.yml:pitr.yml\n")
        s.write("backups/pgbackrest/archive/arena/16-1/x.zst", "the old cluster's WAL\n")
        b = s.deploy / "backups" / "2026-11-13_000000"
        b.mkdir(parents=True)
        (b / "postgres.sql.gz").write_bytes(gzip.compress(b"-- a dump\n--\n-- PostgreSQL database cluster dump complete\n--\n"))
        (b / "RESULT").write_text("ok\n")
        (b / "SHA256SUMS").write_text(f"{hashlib.sha256((b / 'postgres.sql.gz').read_bytes()).hexdigest()}  postgres.sql.gz\n")
        if private:
            os.chmod(s.deploy / "backups" / "pgbackrest", 0)
        return s.run("backup.sh", "--restore", "--from", str(b), "--yes", extra={"FAKE_COMPOSE_LOG": str(s.dir / "compose.jsonl"), **env})

    def asides(self) -> list[Path]:
        return [p for p in (self.s.deploy / "backups").iterdir() if p.name.startswith("pgbackrest-before-")]

    @unittest.skipIf(os.geteuid() == 0, "root lists every folder")
    def test_An_archive_this_user_cannot_list_is_kept_aside_all_the_same(self):
        r = self.restore(private=True)
        for p in [self.s.deploy / "backups" / "pgbackrest", *self.asides()]:
            os.chmod(p, 0o700)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("pgBackRest's archive of the cluster before", r.stdout)
        self.assertEqual(1, len(self.asides()))
        self.assertTrue((self.asides()[0] / "archive" / "arena" / "16-1" / "x.zst").exists())
        self.assertEqual([], os.listdir(self.s.deploy / "backups" / "pgbackrest"))

    def test_A_stanza_that_cannot_be_made_is_said_with_pgBackRests_own_words(self):
        r = self.restore(FAKE_STANZA_FAIL="1")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("no WAL is archived until it is", r.stdout)
        self.assertIn("do not match the database", r.stdout)
        self.assertNotIn("a new stanza for the restored cluster", r.stdout)

    def test_The_restore_runs_without_pitr_and_pgBackRest_starts_again_on_a_new_stanza(self):
        s = self.s
        log = s.dir / "compose.jsonl"
        r = self.restore()
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("restored without its WAL archiving", r.stdout)
        ups = [json.loads(line)["files"] for line in log.read_text().splitlines() if '"up"' in line and '"postgres"' in line]
        self.assertEqual(["docker-compose.yml", "docker-compose.yml:pitr.yml"], ups)
        aside = [p.name for p in (s.deploy / "backups").iterdir() if p.name.startswith("pgbackrest-before-")]
        self.assertEqual(1, len(aside))
        self.assertTrue((s.deploy / "backups" / aside[0] / "archive" / "arena" / "16-1" / "x.zst").exists())
        self.assertTrue(any("stanza-create" in c for c in s.calls()))


class PruneTests(unittest.TestCase):
    def setUp(self):
        self.s = Sandbox()

    def tearDown(self):
        self.s.cleanup()

    def backups(self, where: str, *made: tuple[str, str], latest: str | None = None):
        for name, result in made:
            self.s.write(f"{where}/{name}/RESULT", result + "\n")
            self.s.write(f"{where}/{name}/postgres.sql.gz", "dump")
        if latest:
            os.symlink(latest, self.s.deploy / where / "latest")

    def left(self, where: str = "backups") -> list[str]:
        return sorted(os.listdir(self.s.deploy / where))

    def test_Beyond_the_newest_it_removes_all_but_the_latest_and_the_newest_that_ended_well(self):
        self.s.write(".env", "BACKUP_KEEP=14\n")
        self.backups("backups", ("2026-09-01_030000", "ok"), ("2026-09-02_030000", "ok"), ("2026-09-03_030000", "FAILED (1 problem(s))"),
                     ("2026-09-04_030000", "FAILED (2 problem(s))"), latest="2026-09-04_030000")
        self.s.write("backups/notes.txt", "the admin's own")
        r = self.s.run("backup.sh", "--prune", "--keep", "1")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual(self.left(), [".backup.lock", "2026-09-02_030000", "2026-09-04_030000", "latest", "notes.txt"])
        self.assertIn("removed 2", r.stdout)
        self.assertIn("2026-09-02_030000 (the newest that ended well)", r.stdout)
        self.assertEqual(self.s.calls(), [])

    def test_By_default_it_keeps_BACKUP_KEEP_here_and_in_the_second_copy(self):
        self.s.write(".env", "BACKUP_KEEP=2\nBACKUP_COPY_DIR=./copies\n")
        made = [(f"2026-09-0{d}_030000", "ok") for d in range(1, 5)]
        self.backups("backups", *made, latest="2026-09-04_030000")
        self.backups("copies", *made[:3])
        r = self.s.run("backup.sh", "--prune")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual(self.left(), [".backup.lock", "2026-09-03_030000", "2026-09-04_030000", "latest"])
        self.assertEqual(self.left("copies"), ["2026-09-02_030000", "2026-09-03_030000"])

    def test_A_number_that_is_not_one_removes_nothing(self):
        self.s.write(".env", "")
        self.backups("backups", ("2026-09-01_030000", "ok"), ("2026-09-02_030000", "ok"))
        for args in (["--keep", "0"], ["--keep", "two"], ["--keep"]):
            r = self.s.run("backup.sh", "--prune", *args)
            self.assertEqual(r.returncode, 1, args)
            self.assertIn("--keep", r.stderr, args)
        self.assertEqual(self.left(), ["2026-09-01_030000", "2026-09-02_030000"])

    @unittest.skipIf(os.geteuid() == 0, "root may write anywhere")
    def test_A_backups_folder_another_user_owns_is_named_with_the_fix_before_anything_runs(self):
        # A folder Docker made for the app's mount is root's: a backup run as the operator says what to do.
        self.s.write(".env", "BACKUP_DIR=/usr\n")
        r = self.s.run("backup.sh")
        self.assertEqual(r.returncode, 1)
        self.assertIn("/usr belongs to root", r.stderr)
        self.assertIn("sudo chown", r.stderr)
        self.assertIn("--install-timer", r.stderr)
        self.assertEqual(self.s.calls(), [])

    @unittest.skipIf(os.geteuid() == 0, "root may write anywhere")
    def test_An_empty_backups_folder_Docker_made_root_s_is_taken_back_through_Docker(self):
        # Docker made it for the app's mount before the first backup: nothing to do by hand. (The fake docker
        # changes nothing, so the folder stays root's here and the backup then names the fix.)
        empty = next((d for d in ("/mnt", "/srv", "/media") if os.path.isdir(d) and os.stat(d).st_uid == 0
                      and not os.access(d, os.W_OK) and not os.listdir(d)), None)
        if empty is None:
            self.skipTest("no empty folder of root's here")
        self.s.write(".env", f"BACKUP_DIR={empty}\n")
        r = self.s.run("backup.sh")
        self.assertEqual(r.returncode, 1)
        self.assertEqual(self.s.calls(), [["docker", "run", "--rm", "--network", "none", "--label", "arena.helper=1", "-v", f"{empty}:/d", "python:3.13-slim",
                                           "chown", f"{os.getuid()}:{os.getgid()}", "/d"]])
        self.assertIn("sudo chown", r.stderr)


class StartedTests(unittest.TestCase):
    def setUp(self):
        self.s = Sandbox()

    def tearDown(self):
        self.s.cleanup()

    def test_A_backup_is_named_in_the_host_s_time_and_its_MANIFEST_says_when_in_UTC(self):
        # Admin -> Storage marks the backups taken before a legal hold began: the name alone is in a zone the app
        # does not know. (With fake docker the backup itself fails; its MANIFEST is written all the same.)
        self.s.write(".env", "")
        self.s.run("backup.sh", extra={"TZ": "XYZ-3:30"})
        [name] = [d for d in os.listdir(self.s.deploy / "backups") if re.fullmatch(r"20\d\d-\d\d-\d\d_\d{6}", d)]
        manifest = (self.s.deploy / "backups" / name / "MANIFEST").read_text()
        started = re.search(r"^started: (\S+)$", manifest, re.M)
        self.assertIsNotNone(started, manifest)
        local = datetime.strptime(name, "%Y-%m-%d_%H%M%S")
        utc = datetime.strptime(started.group(1), "%Y-%m-%dT%H:%M:%SZ")
        self.assertEqual(local - utc, timedelta(hours=3, minutes=30))


class PodmanTests(unittest.TestCase):
    """--podman with no COMPOSE_FILE: the files Podman runs the stack with (podman.yml on top), as installer.sh's."""

    def setUp(self):
        self.s = Sandbox()

    def tearDown(self):
        self.s.cleanup()

    def kept(self) -> list[str]:
        [name] = [d for d in os.listdir(self.s.deploy / "backups") if re.fullmatch(r"20\d\d-\d\d-\d\d_\d{6}", d)]
        return sorted(os.listdir(self.s.deploy / "backups" / name / "config" / "compose"))

    def test_The_backup_keeps_podman_yml_and_the_override(self):
        self.s.write(".env", "")
        self.s.write("docker-compose.override.yml", "services: {}\n")
        self.s.run("backup.sh", "--podman")
        self.assertEqual(self.kept(), ["docker-compose.override.yml", "docker-compose.yml", "podman.yml"])

    def test_COMPOSE_FILE_in_env_or_in_the_environment_wins(self):
        self.s.write(".env", "COMPOSE_FILE=docker-compose.yml\n")
        self.s.run("backup.sh", "--podman")
        self.assertEqual(self.kept(), ["docker-compose.yml"])
        shutil.rmtree(self.s.deploy / "backups")
        self.s.write(".env", "")
        self.s.run("backup.sh", "--podman", extra={"COMPOSE_FILE": "docker-compose.yml"})
        self.assertEqual(self.kept(), ["docker-compose.yml"])

    def test_Docker_is_left_as_it_was(self):
        self.s.write(".env", "")
        self.s.run("backup.sh")
        self.assertEqual(self.kept(), ["docker-compose.yml"])


class EncryptedTests(unittest.TestCase):
    """BACKUP_KEY_FILE: every file of a backup encrypted, opened only with its key, the key kept apart from the backups."""

    def setUp(self):
        self.s = Sandbox()
        # Outside deploy/ and the backups, as it must be.
        self.key = self.s.dir / "backup.key"
        self.key.write_text("a key for the tests, as openssl rand -base64 48 makes one\n")
        self.key.chmod(0o600)

    def tearDown(self):
        self.s.cleanup()

    def backup(self) -> "os.PathLike[str]":
        [name] = [d for d in os.listdir(self.s.deploy / "backups") if re.fullmatch(r"20\d\d-\d\d-\d\d_\d{6}", d)]
        return self.s.deploy / "backups" / name

    def test_Every_file_is_encrypted_the_MANIFEST_names_the_key_without_it_and_it_opens_only_with_that_key(self):
        self.s.write(".env", f"BACKUP_KEY_FILE={self.key}\nAPP_KEY=the-stack-secret\n")
        self.s.run("backup.sh")
        d = self.backup()
        files = sorted(str(p.relative_to(d)) for p in d.rglob("*") if p.is_file())
        self.assertIn("config.tar.gz.enc", files)
        self.assertFalse((d / "config").exists(), files)
        self.assertFalse([f for f in files if f.endswith(".gz")], files)
        manifest = (d / "MANIFEST").read_text()
        self.assertRegex(manifest, r"(?m)^encrypted: aes-256-cbc, pbkdf2 sha256 200000 rounds; key BACKUP_KEY_FILE, sha256 [0-9a-f]{16}$")
        self.assertNotIn("a key for the tests", manifest)
        self.assertNotIn(b"the-stack-secret", (d / "config.tar.gz.enc").read_bytes())

        # The fake engine's dump fails (and a backup with a broken dump does not verify): a whole one, encrypted the same way.
        subprocess.run(["bash", "-c", f"""set -o pipefail
            printf -- '-- a dump\\n-- PostgreSQL database cluster dump complete\\n--\\n' | gzip | openssl enc -e -aes-256-cbc -pbkdf2 -iter 200000 -md sha256 -salt \\
              -pass file:{self.key} -out {d}/postgres.sql.gz.enc
            cd {d} && find . -type f ! -name SHA256SUMS ! -name backup.log ! -name RESULT -printf '%P\\n' | sort | xargs -d '\\n' sha256sum > SHA256SUMS"""], check=True)
        verified = self.s.run("backup.sh", "--verify", str(d))
        self.assertEqual(0, verified.returncode, verified.stdout + verified.stderr)
        out = self.s.dir / "opened"
        opened = self.s.run("backup.sh", "--open", str(d), "--to", str(out))
        self.assertEqual(0, opened.returncode, opened.stdout + opened.stderr)
        self.assertIn("APP_KEY=the-stack-secret", (out / "config" / ".env").read_text())
        self.assertNotIn("encrypted:", (out / "MANIFEST").read_text())
        self.assertEqual(0, self.s.run("backup.sh", "--verify", str(out)).returncode)

        # Another key opens nothing.
        other = self.s.dir / "other.key"
        other.write_text("not the key\n")
        self.s.write(".env", f"BACKUP_KEY_FILE={other}\n")
        wrong = self.s.run("backup.sh", "--open", str(d), "--to", str(self.s.dir / "wrong"))
        self.assertNotEqual(0, wrong.returncode)
        self.assertIn("does not open with BACKUP_KEY_FILE", wrong.stdout + wrong.stderr)

        # Without a key here, the checksums still say whether it is whole.
        self.s.write(".env", "")
        unkeyed = self.s.run("backup.sh", "--verify", str(d))
        self.assertEqual(0, unkeyed.returncode)
        self.assertIn("encrypted; the checksums match", unkeyed.stdout)

    def test_A_key_inside_deploy_or_the_backups_is_refused_before_anything_is_taken(self):
        for inside in (self.s.deploy / "config" / "backup.key", self.s.deploy / "backups" / "backup.key"):
            inside.parent.mkdir(parents=True, exist_ok=True)
            inside.write_text("a key\n")
            self.s.write(".env", f"BACKUP_KEY_FILE={inside}\n")
            done = self.s.run("backup.sh")
            self.assertNotEqual(0, done.returncode)
            self.assertIn("would travel with the backups it opens", done.stderr)
            self.assertFalse([d for d in os.listdir(self.s.deploy / "backups") if re.fullmatch(r"20\d\d-.*", d)])

    def test_A_key_that_cannot_be_read_stops_the_backup(self):
        self.s.write(".env", f"BACKUP_KEY_FILE={self.s.dir / 'missing.key'}\n")
        done = self.s.run("backup.sh")
        self.assertNotEqual(0, done.returncode)
        self.assertIn("cannot be read", done.stderr)


def real_compose() -> str | None:
    """The host's docker, when it has Compose: `docker compose config` only reads files."""
    docker = shutil.which("docker")
    if docker is None:
        return None
    try:
        ok = subprocess.run([docker, "compose", "version"], capture_output=True, timeout=30).returncode == 0
    except (OSError, subprocess.TimeoutExpired):
        return None
    return docker if ok else None


class ChainPruneTests(unittest.TestCase):
    """Incremental backups name the one before ("base:"): nothing a kept one is built on is removed."""

    def setUp(self):
        self.s = Sandbox()
        self.s.write(".env", "DB_PASSWORD=x\n")

    def tearDown(self):
        self.s.cleanup()

    def make(self, name: str, base: str = ""):
        self.s.write(f"backups/{name}/MANIFEST", f"backup: {name}\n" + (f"base: {base}\n" if base else ""))
        self.s.write(f"backups/{name}/SHA256SUMS", "")
        self.s.write(f"backups/{name}/RESULT", "ok\n")

    def names(self) -> list[str]:
        return sorted(p.name for p in (self.s.deploy / "backups").iterdir() if p.is_dir())

    def test_The_maintenance_page_of_the_moment_is_not_in_a_backup(self):
        self.s.write("config/traefik/maintenance.yml", "http: {}\n")
        self.s.write("config/traefik/routes.yml", "http: {}\n")
        self.s.write("config/maintenance/index.html", "back soon\n")
        self.s.run("backup.sh")
        [made] = [p for p in (self.s.deploy / "backups").iterdir() if p.is_dir() and p.name.startswith("20")]
        kept = made / "config" / "stack-config"
        self.assertTrue((kept / "traefik" / "routes.yml").exists())
        self.assertFalse((kept / "traefik" / "maintenance.yml").exists())
        self.assertFalse((kept / "maintenance").exists())

    def test_The_full_backup_a_kept_incremental_needs_stays_and_older_chains_go(self):
        self.make("2026-11-01_010000")
        self.make("2026-11-02_010000", "2026-11-01_010000")
        self.make("2026-11-08_010000")
        self.make("2026-11-09_010000", "2026-11-08_010000")
        self.make("2026-11-10_010000", "2026-11-09_010000")
        r = self.s.run("backup.sh", "--prune", "--keep", "1")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertEqual(["2026-11-08_010000", "2026-11-09_010000", "2026-11-10_010000"], self.names())


class ScheduledKindTests(unittest.TestCase):
    """What the timer takes: a full one on BACKUP_FULL_DAY, incrementals the other times, the day's own included."""

    def decide(self, today: str, full_today: bool, kind: str = "full", incremental: str = "1") -> str:
        script = (Path(__file__).resolve().parents[2] / "deploy" / "scripts" / "backup.sh").read_text()
        code = script[script.index("if [[ $KIND == full && ${BACKUP_SCHEDULED:-0}"):script.index('BASE=""; FULL_STAMP=""; WHY=""')]
        preamble = (f"KIND={kind}; INCREMENTAL={incremental}; FULL_DAY=Sun; good_full_today() {{ return {0 if full_today else 1}; }}; "
                    f"date() {{ echo {today}; }}; BACKUP_SCHEDULED=1\n")
        return subprocess.run(["bash", "-c", preamble + code + "echo $KIND"], capture_output=True, text=True, check=True).stdout.strip()

    def test_A_week_of_the_two_timers_is_one_full_and_seven_incrementals(self):
        week = [self.decide("Sun", False)] + [self.decide("Sun", True)] + [self.decide(d, False) for d in "Mon Tue Wed Thu Fri Sat".split()]
        self.assertEqual(["full"] + ["incremental"] * 7, week)

    def test_Without_incrementals_every_scheduled_one_is_full(self):
        self.assertEqual("full", self.decide("Tue", True, incremental="0"))


class ComposeMountTests(unittest.TestCase):
    """The app mounts BACKUP_DIR (Admin -> Storage): every value backup.sh takes is the same folder there."""

    def setUp(self):
        self.s = Sandbox()
        self.compose = (REPO / "deploy" / "docker-compose.yml").read_text()

    def tearDown(self):
        self.s.cleanup()

    def test_The_mount_is_written_out_as_a_bind(self):
        # In the short form Compose takes a value with no ./ or / in front (BACKUP_DIR=backups) for a named
        # volume the file does not declare, and refuses to start the stack.
        short = re.search(r"\$\{BACKUP_DIR[^}]*\}:/backups.*", self.compose)
        self.assertIsNone(short, short and short.group(0))
        self.assertIsNotNone(re.search(r"- type: bind\n\s+source: \$\{BACKUP_DIR:-\./backups\}\n\s+target: /backups\n\s+read_only: true\n", self.compose))

    def test_Compose_mounts_the_folder_backup_sh_writes_for_each_form_of_BACKUP_DIR(self):
        docker = real_compose()
        if docker is None:
            self.skipTest("no docker compose here")
        self.s.write("docker-compose.yml", self.compose)
        keys = "".join(f"{k}=x\n" for k in ("APP_KEY", "CORE_INTEL_KEY", "DB_PASSWORD", "ENGINE_KEY"))
        keys += "DATA_DIR=/srv/arena/data\n"
        elsewhere = self.s.dir / "elsewhere"
        for value in ("", "backups", "./backups", "arena-backups", "../kept", str(elsewhere)):
            with self.subTest(BACKUP_DIR=value):
                self.s.write(".env", keys + f"BACKUP_DIR={value}\n")
                env = {k: v for k, v in os.environ.items() if not k.startswith(("COMPOSE_", "BACKUP_", "DOCKER_HOST"))}
                r = subprocess.run([docker, "compose", "-f", str(self.s.deploy / "docker-compose.yml"), "config", "--format", "json"],
                                   cwd=self.s.deploy, env=env, capture_output=True, text=True, timeout=60)
                self.assertEqual(r.returncode, 0, r.stderr)
                mount = next(v for v in json.loads(r.stdout)["services"]["app"]["volumes"] if v["target"] == "/backups")
                self.assertEqual((mount["type"], mount.get("read_only")), ("bind", True))
                listed = self.s.run("backup.sh", "--list")
                self.assertEqual(listed.returncode, 0, listed.stderr)
                where = re.search(r"^Backups in (.+) \(keeping", listed.stdout, re.M).group(1)
                self.assertEqual(os.path.normpath(mount["source"]), os.path.normpath(where))


if __name__ == "__main__":
    unittest.main()


class SnapshotTests(unittest.TestCase):
    """The volume snapshot backup.sh runs in a helper container: SQLite databases copied consistently, anything else as it is."""

    def test_A_pipe_in_a_volume_is_kept_as_a_pipe_and_never_opened(self):
        import re
        import sqlite3
        import subprocess
        import sys
        import tarfile
        import tempfile
        from pathlib import Path

        script = (Path(__file__).resolve().parents[2] / "deploy" / "scripts" / "backup.sh").read_text()
        code = re.search(r"SNAPSHOT_PY='\n(.*?)\n'", script, re.S).group(1)
        with tempfile.TemporaryDirectory() as d:
            src = Path(d) / "src"
            src.mkdir()
            db = sqlite3.connect(src / "index.db")
            db.execute("create table t (x)")
            db.execute("insert into t values (1)")
            db.commit()
            db.close()
            os.mkfifo(src / "imagegen.fifo")
            (src / "imagegen.json").write_text("{}")
            out = Path(d) / "out.tar.gz"
            # A pipe opened for reading waits for a writer: before the fix, this never ended.
            r = subprocess.run([sys.executable, "-c", code.replace('"/src"', repr(str(src))), str(out), str(Path(d) / "files.gz")], capture_output=True, text=True, timeout=30)
            self.assertEqual(r.returncode, 0, r.stderr)
            self.assertEqual(r.stdout.strip(), "1")
            with tarfile.open(out) as tar:
                names = {m.name: m for m in tar.getmembers()}
            self.assertTrue(names["imagegen.fifo"].isfifo())
            self.assertIn("index.db", names)
            self.assertIn("imagegen.json", names)


class ScheduleTests(unittest.TestCase):
    """backup.sh schedule: when backups run (systemd's timer, its calendar checked), saved in .env; show and off. The unit
    files go to a folder of the test's (BACKUP_UNIT_DIR), and systemctl is a fake that records what it was asked."""

    def setUp(self):
        self.s = Sandbox()
        self.units = self.s.dir / "units"
        self.units.mkdir()
        fake = self.s.bin / "systemctl"
        fake.write_text('#!/bin/sh\necho "systemctl $*" >> "$FAKE_LOG.systemctl"\n')
        fake.chmod(0o755)
        self.extra = {"BACKUP_UNIT_DIR": str(self.units)}

    def tearDown(self):
        self.s.cleanup()

    def env(self) -> str:
        return (self.s.deploy / ".env").read_text()

    def asked(self) -> str:
        p = Path(f"{self.s.log}.systemctl")
        return p.read_text() if p.exists() else ""

    def test_A_schedule_is_saved_in_env_and_the_timer_runs_at_its_calendar(self):
        self.s.write(".env", "BACKUP_TIME=03:30\nBACKUP_KEEP=14\nOTHER=kept\n")
        copies = self.s.dir / "copies"
        for when, calendar in (("01:15", "*-*-* 01:15:00"), ("hourly", "hourly"), ("every 6h", "*-*-* 00/6:00:00"),
                               ("Mon,Thu 02:00", "Mon,Thu *-*-* 02:00:00"), ("weekly", "Sun *-*-* 03:30:00"),
                               ("*-*-01 04:00", "*-*-01 04:00")):
            r = self.s.run("backup.sh", "schedule", when, "--keep", "9", "--copy-dir", str(copies), extra=self.extra)
            self.assertEqual(r.returncode, 0, (when, r.stderr))
            self.assertIn(f"OnCalendar={calendar}\n", (self.units / "arena-backup.timer").read_text(), when)
            self.assertIn(f"BACKUP_TIME={when}\n", self.env())
        self.assertIn("BACKUP_KEEP=9\n", self.env())
        self.assertIn(f"BACKUP_COPY_DIR={copies}\n", self.env())
        self.assertIn("OTHER=kept\n", self.env())
        self.assertEqual(self.env().count("BACKUP_TIME="), 1)
        self.assertIn("ExecStart=", (self.units / "arena-backup.service").read_text())
        self.assertIn("systemctl enable --now arena-backup.timer", self.asked())

    def test_A_time_systemd_does_not_know_changes_nothing(self):
        self.s.write(".env", "BACKUP_TIME=03:30\n")
        for when in ("25:00", "every 30h", "someday"):
            r = self.s.run("backup.sh", "schedule", when, extra=self.extra)
            self.assertEqual(r.returncode, 1, when)
            self.assertIn("no time systemd knows", r.stderr, when)
        self.assertEqual(self.env(), "BACKUP_TIME=03:30\n")
        self.assertEqual(list(self.units.iterdir()), [])

    def test_Off_removes_the_timer_and_keeps_the_backups_and_show_says_what_is_set(self):
        self.s.write(".env", "BACKUP_TIME=03:30\n")
        self.s.write("backups/2026-09-01_030000/RESULT", "ok\n")
        self.assertEqual(self.s.run("backup.sh", "schedule", "02:00", extra=self.extra).returncode, 0)
        shown = self.s.run("backup.sh", "schedule", "show", extra=self.extra)
        self.assertEqual(shown.returncode, 0, shown.stderr)
        self.assertIn("BACKUP_TIME: 02:00 (*-*-* 02:00:00)", shown.stdout)
        self.assertIn("latest backup: 2026-09-01_030000 ok", shown.stdout)
        off = self.s.run("backup.sh", "schedule", "off", extra=self.extra)
        self.assertEqual(off.returncode, 0, off.stderr)
        self.assertEqual(list(self.units.iterdir()), [])
        self.assertIn("systemctl disable --now arena-backup.timer", self.asked())
        self.assertTrue((self.s.deploy / "backups/2026-09-01_030000/RESULT").exists())

    @unittest.skipIf(os.geteuid() == 0, "root may")
    def test_Without_root_a_schedule_says_to_use_sudo(self):
        self.s.write(".env", "BACKUP_TIME=03:30\n")
        r = self.s.run("backup.sh", "schedule", "02:00")
        self.assertEqual(r.returncode, 1)
        self.assertIn('sudo', r.stderr)
        self.assertEqual(self.env(), "BACKUP_TIME=03:30\n")
