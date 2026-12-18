# Linux and macOS forensics quick reference: logs, history, persistence, live response and acquisition

Written for this pack from public documentation (man pages, the Linux Audit and systemd documentation in this pack, ForensicsWiki, libyal formats) and common practice.

## Linux: logs and where to read them

| File or command | Shows | Note |
|---|---|---|
| `/var/log/auth.log` (Debian, Ubuntu) / `/var/log/secure` (RHEL family) | SSH logins and failures, `sudo`, `su`, PAM, account changes | `Accepted publickey for USER from IP port N`, `Failed password for invalid user ...`, `session opened for user root by ...` |
| `/var/log/syslog` / `/var/log/messages`, `/var/log/kern.log`, `dmesg` | the general log, kernel messages (USB devices, module loads, OOM, segfaults) | rotated as `.1`, `.2.gz` |
| **journald**: `journalctl` (`-u UNIT`, `--since`, `-o json`, `--file /path/system.journal` for a copied journal, `--verify`) | the structured journal; persistent only if `/var/log/journal` exists | forwarded to rsyslog is not required. See `systemd.journal-fields` in this pack |
| **auditd**: `/var/log/audit/audit.log`; `ausearch -ts today -m EXECVE`, `aureport` | system calls, executions, file watches, logins, with `auid` (the original login uid survives `su`) | only what the rules log: check `auditctl -l`, and `auditctl -s` (if `enabled 2` the rules are immutable until reboot). Record types and fields are in this pack |
| `/var/log/wtmp`, `/var/log/btmp`, `/var/run/utmp`, `lastlog` | logins and logouts (wtmp), failed logins (btmp), who is on (utmp), last login per user | binary: `last -f wtmp`, `lastb -f btmp`, `utmpdump`; a hole or zeroed region = tampering; format in libyal dtformats |
| `/var/log/cron`, `/var/log/apt/history.log`, `/var/log/dpkg.log`, `/var/log/yum.log`, `dnf history` | scheduled jobs and package changes | what software was installed and when |
| Application logs: `/var/log/nginx`, `/var/log/apache2` or `httpd`, `mysql`, `postgresql`, `docker` | web, database, container | see the software pages |
| Shell history: `~/.bash_history`, `~/.zsh_history`, `~/.python_history`, `~/.viminfo`, `~/.lesshst`, `~/.mysql_history` | commands (bash writes at **shell exit**; `HISTTIMEFORMAT` adds times; `HISTFILE=/dev/null` or `history -c` removes) | absence can itself be a finding |

## Linux: persistence and where an intruder leaves things

`/etc/crontab`, `/etc/cron.*/`, `/var/spool/cron/*`, `at` jobs (`/var/spool/at`), **systemd units and timers** (`/etc/systemd/system`, `~/.config/systemd/user`, `systemctl list-unit-files --state=enabled`, `systemctl list-timers --all`), `/etc/rc.local`, `/etc/init.d`,
shell profiles (`/etc/profile.d/*`, `~/.bashrc`, `~/.profile`), **`/etc/ld.so.preload`** and `LD_PRELOAD` in environments, PAM modules (`/etc/pam.d`, `/lib/security`), SSH (`~/.ssh/authorized_keys` of every account, `sshd_config` changes such as `AuthorizedKeysCommand`, `PermitRootLogin`), `sudoers` and `/etc/sudoers.d`, new users in `/etc/passwd` with uid 0 or no password in `/etc/shadow`, kernel modules (`lsmod`, `/lib/modules`), SUID binaries (`find / -perm -4000 -type f`), files in `/tmp`, `/var/tmp`, `/dev/shm` (volatile), hidden directories, binaries whose package hash does not match (`rpm -Va`, `debsums -c`, `dpkg -V`).

## Linux: live response (collect in volatility order, to external storage)

`date -u; uptime; hostname; uname -a; cat /proc/version`, then `ps auxwwf`, `ss -tunap` (or `netstat -antp`), `lsof -nP`, `ip addr; ip route; ip neigh; iptables-save; nft list ruleset`, `who -a; w; last -a | head`, `lsmod`, `mount; df -h`, `ls -la /proc/*/exe 2>/dev/null | grep deleted`.
A process whose binary was deleted still has it in memory: `cp /proc/PID/exe /evidence/PID.exe` (then `sha256sum`), and `/proc/PID/{cmdline,environ,maps,fd,cwd,status}` hold the arguments, environment, memory map, open files, working directory and credentials. `/proc/PID/mem` and `gcore` can dump a process. Then memory acquisition (LiME or AVML, see the acquisition page), then the disk (ext4 `crtime` with `stat` or `debugfs -R 'stat <inode>'`; xfs: `xfs_db`; the journal can show recent metadata operations).
Containers: `docker ps -a`, `docker inspect`, `docker diff`, `docker logs`, `docker export`; Kubernetes `kubectl get events`, `kubectl logs`, the API server audit log. Cloud instances: snapshot the volume first.

## macOS

| Artifact | Where | Notes |
|---|---|---|
| **Unified log** | `/var/db/diagnostics`, `/var/db/uuidtext`; `log show --start ... --predicate ...`, `log show --archive file.logarchive`, `log collect --last 1d --output x.logarchive` | binary `tracev3` files; a collected archive is the evidence; `sysdiagnose` collects a larger bundle |
| FSEvents | `/System/Volumes/Data/.fseventsd/` (gzip files) | file-system change records with flags: created, removed, renamed, modified, even for deleted files |
| LaunchAgents/Daemons | `/Library/LaunchAgents`, `/Library/LaunchDaemons`, `~/Library/LaunchAgents`, `/System/Library/...` ; `launchctl list`; login items and **background items** (`sfltool dumpbtm`) | persistence |
| Quarantine and downloads | `~/Library/Preferences/com.apple.LaunchServices.QuarantineEventsV2` (SQLite), `com.apple.quarantine` extended attribute | where a file was downloaded from, and when |
| Execution and activity | `KnowledgeC.db` and Biome (`~/Library/Application Support/Knowledge`, `/private/var/db/CoreDuet`), Spotlight, `~/.zsh_history`, `~/.zsh_sessions`, `/var/db/ConfigurationProfiles`, **TCC.db** (privacy permissions) | the activity database tools (mac_apt, APOLLO) parse; mac_apt's plugins are described in this pack |
| Property lists | `plutil -p file.plist`, binary plist, `~/Library/Preferences` | many settings and recent items |
| APFS | snapshots (`tmutil listlocalsnapshots /`, `diskutil apfs listSnapshots`), clones, encryption (FileVault `fdesetup status`), `ls -lO` flags | Apple's APFS reference is copyrighted: link only; libyal's libfsapfs documents the format |
| Network and users | `/etc/hosts`, `/var/log/system.log` (older), `dscl . list /Users`, `last`, `/var/db/dslocal/nodes/Default/users/*.plist`, `profiles list`, `systemsetup -gettimezone` | |
| Apple silicon, SIP, SSV | the system volume is sealed; memory acquisition is generally not possible | collect logically |

iOS and Android: use the logical, file-system or full-file-system acquisition your tool supports; analyse with **iLEAPP** and **ALEAPP** (their module descriptions and artifact paths are in this pack) and NIST SP 800-101r1 (in this pack) for the method.

## Time and the user

Linux `last`/`lastlog`, `utmp` and `wtmp` use the system's local-time setting for display but store epoch times; `/etc/timezone`, `timedatectl` show the zone. Always confirm how far the host's clock is from yours at collection time.
