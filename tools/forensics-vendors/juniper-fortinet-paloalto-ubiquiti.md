# Juniper, Fortinet, Palo Alto Networks and Ubiquiti: what logs and artifacts exist and how to collect them

Written for this pack from the vendors' public documentation and common practice; the manuals are not copied (they are copyrighted: links at the end).
Command spellings vary with the release: check them on the installed version.

## Juniper Junos (EX, QFX, MX, SRX)

| Command | What it gives |
|---|---|
| `show system uptime`, `show version`, `show system boot-messages`, `show chassis alarms`, `show system alarms` | uptime, version, last start, hardware and system alarms |
| `show system commit` (and `show system commit revision`) | **the commit history: number, time, user, client (cli, netconf, junoscript, other) and the commit comment** |
| `show configuration | compare rollback N`, `show system rollback N`, `file list /config detail` | what each commit changed; the saved rollback files `juniper.conf.N.gz` |
| `show log messages`, `show log` (file list), `file list /var/log detail` | the main system log and every log file with its date and size |
| `show log interactive-commands` | commands typed in the CLI, **when** `system syslog file interactive-commands interactive-commands any` is set |
| `show log auth`, `show log chassisd`, `show log cli`, `show log security` (SRX) | authentication, chassis, CLI and security logs |
| `show system users`, `show system login`, `show configuration system login` | who is logged in; local accounts and classes |
| `show system storage`, `file list /var/tmp detail`, `file list /var/db detail` | file systems; look for files you do not recognise |
| `request support information` (RSI) | the support bundle; save it (`| save /var/tmp/rsi.txt`) and copy it off |
| `file checksum sha-256 FILE` / `show system software` / `request system software validate` | compare packages and images with Juniper's published hashes and signatures |
| `show security log` (SRX) / `show security flow session` | firewall sessions (volatile) |

Remote logging: `set system syslog host IP any any` and `set system syslog file messages any notice`; time: `set system ntp server ...`. Junos stores config in `/config` and logs in `/var/log`
(a FreeBSD base with a shell: `start shell`); files there can be copied with `file copy` or SCP. Junos Veriexec checks signed binaries; an unsigned binary or an altered `/etc` file is a lead.

## Fortinet FortiGate (FortiOS)

| Command or place | What it gives |
|---|---|
| `get system status` | version, build, serial, uptime, operation mode |
| `execute log display` (after `execute log filter category 1` for event logs, `... device disk|memory`) | the local logs (kept on disk only on models with storage; many keep a small memory log that is **lost at reboot**) |
| GUI: Log & Report > System Events, Forward Traffic, Local Traffic, Security events | admin logins and failures, **configuration changes (who, which object and attribute, from where)**, policy hits |
| `show full-configuration` / `show`, `diagnose sys config-error-log read`, `execute backup config ...` | the configuration (the backup is encrypted if `set private-data-encryption` is on) |
| `diagnose sys top`, `diagnose sys process pidof`, `get system performance status`, `diagnose debug crashlog read` | processes, load, crash logs |
| `get system admin status`, `config system admin` / `show system admin`, `get system session list` | logged-in admins, accounts, sessions (volatile) |
| `execute tac report` | the technical support report (long) for the vendor or for your own review |

Send logs to FortiAnalyzer or a syslog server (`config log syslogd setting`); the central copy is the evidence. Compromises of FortiOS devices (SSL-VPN and management
interface vulnerabilities) have left web-shell-like files, modified configuration, new local admins, a changed SSL-VPN setting, and in some campaigns a persistence in the file system that survives updates:
**Fortinet's PSIRT advisories and CISA alerts give the exact check for each campaign**; use them. Check for unknown local admins and API users (`config system api-user`), changed `config system admin` trusted hosts, VPN user lists, and recently changed `config system global` options such as `admin-https-redirect` or `admin-ssh-port`.

## Palo Alto Networks PAN-OS

| Log or command | What it gives |
|---|---|
| Monitor > Logs: Traffic, Threat, URL, Data, WildFire, Tunnel Inspection, Authentication, GlobalProtect, HIP Match, Decryption, User-ID, **Config**, **System** | each log type; Config shows **every configuration change by administrator with the before and after**; System shows logins, jobs, daemons |
| `show log config` / `show log system` / `show log traffic` (CLI) | the same from the CLI, with filters (`direction equal backward`, `receive_time in last-hour`) |
| Device > Setup > Operations > Config Audit, `show config diff`, `show config audit ...` | compare saved/committed versions; `show jobs all` shows commits with the admin |
| `show admins all`, `show system info`, `show system software status`, `show system resources` | admin sessions; version, uptime and model |
| Device > Support > Generate Tech Support File, or `scp export tech-support to USER@HOST:PATH` | the TSF: the vendor's support file with logs and system state (also what Palo Alto's advisories ask for) |
| `less mp-log authd.log`, `less mp-log sslmgr.log`, `less mp-log devsrvr.log`, `tail follow yes mp-log ...` | management-plane log files |
| Panorama | the central management and log collector; its audit trail of pushes to firewalls |

Collect the firewall's logs by Panorama, a syslog profile (Device > Server Profiles > Syslog) and log forwarding. GlobalProtect and PAN-OS management exposures have been exploited:
follow the vendor's advisory for the CVE (the check usually asks for the TSF and for specific files and log patterns).

## Ubiquiti

- **UniFi Network Application / controller**: logs under `/usr/lib/unifi/logs/` (`server.log`, `mongod.log`) on Linux hosts; admin activity under Settings > System > Activity Logs (and "Admin Activity"); site settings in the MongoDB database. UniFi OS consoles (UDM, UDR, Cloud Gateway) keep system logs in `/var/log/` and send syslog to a collector (SIEM integration / "Remote Logging").
- **UniFi devices**: `info` shows adoption state, `mca-dump` gives device state (as JSON), `/var/log/messages`, SSH is enabled with a device user set in the controller.
- **EdgeRouter / EdgeSwitch (EdgeOS, a Vyatta/VyOS lineage)**: `show log`, `show system commit` and `show configuration commands`, `/config/config.boot`, `/var/log/messages`, `show users`, `show version`, `show system uptime`. **Persistence lives in `/config`**: `/config/scripts/post-config.d/`, `/config/scripts/firstboot.d/`, `/config/user-data/`, so list them. Look for unknown users, SSH `authorized_keys` and a firewall/NAT change.
- Gather files by SCP and keep SHA-256 of each. Ubiquiti's support site is public but copyrighted: link.

## Links (vendors' own documents, not copied)

- Juniper: Junos OS "Operational Mode Commands" and "System Log Explorer" at https://www.juniper.net/documentation/ and the Juniper Security Incident Response Team's advisories.
- Fortinet: FortiOS Log Reference and CLI Reference at https://docs.fortinet.com/ and FortiGuard PSIRT advisories (https://www.fortiguard.com/psirt).
- Palo Alto Networks: PAN-OS Administrator's Guide, "Syslog Field Descriptions" (https://docs.paloaltonetworks.com/) and security advisories (https://security.paloaltonetworks.com/). Its API documentation (pan.dev, MIT) is in this pack under device/pan-dev.
- Ubiquiti: https://help.ui.com/ (UniFi and EdgeOS articles).
