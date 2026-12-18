# Log analysis methods: normalisation, time, integrity, timelines, correlation and anti-forensics

Written for this pack from RFC 3227, RFC 5424, RFC 3164, NIST SP 800-92, SP 800-86, the Plaso, Timesketch, Zeek and Sigma documentation (all in this pack) and common practice.

## Before reading a single line: establish what the log is

1. **Source and path**: which device or service wrote it, which software and version, which configuration (a firewall's "deny" log may be off; a verbose level may be on).
2. **Completeness**: first and last timestamps, rotation (`.1`, `.gz`), size caps, remote vs local copy, dropped messages (counters on the device, syslog UDP loss), and **gaps** (sequence numbers, Windows `EventRecordID`, journald's cursor, a quiet period that should not be quiet).
3. **Time**: the zone and the format (see below), whether the clock was synchronised (NTP) and the offset between the source's clock and a trusted clock *at collection time*.
4. **Integrity**: a hash of what you received, where it came from, whether the log was on the compromised host (an attacker can edit it) or on a separate collector (better), and whether the transport signs or authenticates (RFC 5848 signed syslog, TLS RFC 5425, Windows Event Forwarding).

## Time: the most common source of wrong conclusions

- Use **UTC** in the analysis, and convert each source explicitly. Record the source's zone and whether daylight saving time applies.
- **Syslog formats**: RFC 3164 (BSD) timestamps are `Mmm dd hh:mm:ss`, with **no year and no zone**; RFC 5424 uses an RFC 3339 timestamp (`2026-12-18T10:20:30.123Z` or with an offset) and optionally microseconds. Devices without a `service timestamps ... year` setting lose the year.
- **Device clocks drift** and are often wrong after a reboot (no battery) until NTP syncs: look for a jump back to a default date (for example 1970 or the firmware's build date) in the first lines after a reboot.
- **Receive time vs event time**: a collector stamps messages when they arrive; the device's own stamp is the event time. Keep both.
- Windows event times are UTC in the file; Linux `wtmp`/`utmp` are epoch; Zeek uses epoch seconds with fractions (`ts`); NetFlow uses the exporter's uptime and boot time, so know the exporter's clock; browsers use WebKit (microseconds since 1601 for Chrome, seconds since 2001 for Safari/Cocoa), FILETIME (100 ns since 1601), Unix (1970), and Mac absolute time (2001). A date of 1601 or 1970 is a zero value, not an event.
- Write the offset down in the report: "The firewall's clock was 4 min 12 s ahead of NTP when collected; all its times are corrected by subtracting this."

## Normalisation and parsing

- Parse into **fields** (time, host, user, process, source and destination address and port, action, object, outcome) rather than grepping text; keep the original line next to the parsed fields so a parse can be checked.
- Mappings help: ECS (Elastic Common Schema), OSSEM's common data model (in this pack), CIM, and Sigma's field names; Sigma rules need the source's field names mapped to the backend (pySigma pipelines).
- Tools: Plaso (`log2timeline.py`, `psort.py`) for artifacts and logs into one timeline; Timesketch to explore and annotate it; Zeek and Suricata for network captures; EvtxECmd/Chainsaw/Hayabusa for EVTX; `jq` for JSON; `awk`, `sort`, `uniq -c`, `cut`, `grep -E`/`ugrep` for text; DuckDB/SQLite for large tables.
- Beware multi-line messages (stack traces), quoted fields with spaces, escaped bytes, and truncated fields (a 1024-byte syslog limit).

## Timelines, pivots and correlation

1. Build a **super-timeline** of everything with a timestamp (file system times, event logs, registry last-write times, browser history, application logs, network flows), then filter by the window around the first indicator.
2. **Pivot**: from an indicator (an IP, a hash, a username, a process name, a file path) to every source mentioning it; then widen to the account's and the host's other activity.
3. **Baseline**: compare with a known-good host or period (logon patterns, scheduled tasks, services); anomalies are differences, not just "bad-looking" things.
4. **Stack count** rare things: a process seen on one host out of a thousand, a user agent used once, a service installed once.
5. **Check negatives**: *absence* of an event is meaningful only if the log would have recorded it. Note what would have been logged.
6. Follow the attack chain with ATT&CK techniques (see ATT&CK pages in this pack), Sigma rules (their `logsource` tells which log to enable and read) and D3FEND for the defensive counterpart.

## Reading network logs quickly

- **Zeek `conn.log`**: one line per connection: `ts`, `uid`, `id.orig_h`, `id.orig_p`, `id.resp_h`, `id.resp_p`, `proto`, `service`, `duration`, `orig_bytes`, `resp_bytes`, `conn_state`, `history`, `orig_pkts`, `resp_pkts`...; read `conn_state` (SF normal, S0 no reply, REJ rejected, RSTO/RSTR resets) and `history` letters (an upper-case letter is the originator's, lower-case the responder's: `S` SYN, `h` the responder's SYN-ACK, `A`/`a` ACK, `D`/`d` data, `F`/`f` FIN, `R`/`r` RST). The Zeek pages in this pack give each field. Beacons: regular intervals and similar sizes (`zeek-cut ts id.orig_h id.resp_h duration orig_bytes resp_bytes`), long connections, many small ones to one host, unusual ports for a service (`service` vs port), DNS with high entropy names, rare user agents. Use `uid` to join `conn.log` with `dns.log`, `http.log`, `ssl.log`, `files.log`.
- **Suricata `eve.json`**: alerts with `signature`, `signature_id`, `flow_id` and protocol records (`dns`, `http`, `tls`, `flow`, `fileinfo`).
- **NetFlow/IPFIX**: who talked to whom and how much, without payload.
- **Wireshark/tshark**: `tshark -r f.pcap -Y 'http.request' -T fields -e frame.time -e ip.src -e http.host -e http.request.uri`, `-z conv,tcp`, `-z io,stat,60`, `follow,tcp,ascii,N`, display filters such as `tcp.flags.syn==1 && tcp.flags.ack==0`, `dns.qry.name contains "x"`, `tls.handshake.extensions_server_name`.
- Web logs: parse the `combined` format (`remote_addr - user [time] "request" status bytes "referer" "user-agent"`), and look at 404 sweeps, unusual methods, very long query strings, `../`, shell-like words, POSTs to uploads, status 200 to a file that should not exist, and time bursts per source.

## Elastic and Splunk query basics (for searching what you collected)

- Elastic/Kibana KQL: `event.code:4688 and process.command_line:*powershell* and not user.name:SYSTEM`, a range `@timestamp >= "2026-12-01" and @timestamp < "2026-12-02"`; ES|QL: `FROM logs-* | WHERE event.code == "4688" | STATS c = COUNT(*) BY process.name | SORT c DESC`.
- Splunk SPL: `index=win EventCode=4688 | stats count by NewProcessName, ParentProcessName | sort - count`; time with `earliest=-24h`; `| rex field=_raw "..."` to extract; `| transaction` to group; `| tstats` for indexed fields. Splunk's data-source documentation in this pack lists the fields of common log sources.
- Keep the *saved* query text with each finding, and write the time range and the index in the report.

## Anti-forensics: what to look for

| Technique | Trace |
|---|---|
| Clearing logs | Windows Security 1102 and System 104 (the clearing itself is logged, by whom); `wevtutil cl`; Linux `> /var/log/auth.log` leaves a file with a changed inode/mtime and a hole in time; `shred`/`truncate`; journald `--vacuum-*`; missing rotated files; a log whose first entry is much later than the system's boot |
| Disabling logging | Windows 4719 (audit policy changed), service Windows Event Log stopped (7036), ETW/Sysmon unloaded (Sysmon event 4, 255), registry changes to `HKLM\SYSTEM\CurrentControlSet\Control\WMI\Autologger`; Linux `auditctl -e 0` (records an event if not immutable), `systemctl stop auditd rsyslog`; network devices: `no logging host`, a changed `/system logging` |
| Timestomping | see the NTFS timestamp page: $SI vs $FN, zero sub-seconds, USN journal; on Linux `touch -d`/`-r` keeps ctime updated: **ctime (inode change time) cannot be set by `touch`**, so mtime older than ctime by a lot is a lead; ext4 `crtime` via `debugfs` |
| History removal | `unset HISTFILE`, `history -c`, `HISTSIZE=0`, symlink to /dev/null; PowerShell `PSReadLine` history `ConsoleHost_history.txt` (deleted), `Remove-Item` |
| Secure deletion and wiping | `sdelete`, `cipher /w`, `shred`, `wipe`, many 0x00/0xFF blocks, a freshly formatted area; the USN journal and `$LogFile` may still show the earlier file names |
| Hiding data | alternate data streams (`dir /r`), hidden partitions and HPA/DCO, steganography, encrypted containers (VeraCrypt: no magic number, high entropy), slack, `$Recycle.Bin` abuse, file extension changes (check magic numbers) |
| Living off the land | built-in tools: PowerShell, WMI, `certutil`, `bitsadmin`, `reg`, `schtasks`, `sc`; use command-line logging and script-block logging to see them |
| Tampering with evidence on devices | a rule moved or deleted on a firewall; syslog redirected; a scheduler that rewrites a config; a router's log cleared on reload (the memory log is gone anyway: use the remote collector) |
| Trusting a compromised host's tools | a rootkit can hide processes and files; compare `ps` with `/proc`, `ls /proc | grep -E '^[0-9]+$'`, use trusted static binaries, or analyse the memory image and the disk image offline |

## Reporting

State: scope and time window, sources used and their clock offsets, what was **not** available (and why), each finding with the evidence (the line, the file path, the hash), the confidence, and alternative explanations. Keep raw evidence and notes separate from interpretation.
