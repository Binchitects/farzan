# Cisco devices: IOS, IOS XE, NX-OS, ASA and Firepower (what to collect and how to read it)

Written for this pack from Cisco's public documentation and common practice; Cisco's manuals are not copied. Command
spellings differ between releases: check them against the documentation of the installed version (links at the end).

## Principles

- Collect in order of volatility (RFC 3227): console/terminal session records first, then the live state (`show` output), then
  files on flash. A **reload or power cycle loses** the logging buffer, ARP/MAC/route tables, NetFlow caches, session tables
  and, on some platforms, the running configuration that was never saved.
- Use a read-only or privilege-limited account where the platform allows it, log your own session (terminal logging, or the
  client's session log), and note the device clock first: `show clock detail` (it shows the time source and whether the clock is
  synchronised) and your own UTC time at the same moment.
- Prefer sending output to your workstation (session log, `terminal length 0`) over writing to the device's flash (which changes
  the evidence). If a file must be written, name it, record its hash, and say so in the notes.
- Never "fix" before collecting. Do not run `write memory`, clear counters or logs, or remove a suspicious configuration line
  until its text, the time it was last changed and the user who changed it are recorded.

## Collection set (IOS and IOS XE)

| Command | What it gives |
|---|---|
| `show clock detail`, `show ntp status`, `show ntp associations` | the device's time and whether it can be trusted |
| `show version` | image file and version, uptime, **last reload reason**, config register, serial number, installed licences |
| `show logging` | the logging buffer (RAM), the logging destinations (syslog hosts), the logging level, how many messages were dropped |
| `show running-config` | the active configuration; its first lines say `Last configuration change at ... by USER` and `NVRAM config last updated at ...` |
| `show startup-config` | what loads at the next boot; compare it with the running one (`show archive config differences` when the archive feature is on) |
| `show archive`, `show archive log config all` | configuration archive entries and, if `archive / log config / logging enable` was set, **every configuration command with the user and line** |
| `show users`, `show line`, `show ip ssh`, `show ssh` | who is logged in now, from where, the VTY lines, active SSH sessions |
| `show aaa user all`, `show privilege`, `show tacacs`, `show radius statistics` | AAA state; the accounting records themselves live on the TACACS+/RADIUS server |
| `show ip interface brief`, `show interfaces`, `show ip route`, `show ip arp`, `show mac address-table` | the network state (volatile) |
| `show ip nat translations verbose`, `show ip sockets`, `show tcp brief all`, `show control-plane host open-ports` | connections to and through the device, listening ports |
| `show flow monitor NAME cache` (Flexible NetFlow), `show ip cache flow` (traditional) | cached flows; export them to a collector if configured |
| `show processes cpu history`, `show processes memory sorted`, `show processes` | an unexpected process or load can be a sign |
| `show inventory`, `show platform`, `show license summary` | hardware identity, to match the vendor's records |
| `dir all-filesystems` (`dir flash:`, `dir bootflash:`, `dir nvram:`), `show crashinfo`, `dir crashinfo:` | files, crash files, core dumps: look for names and dates you do not recognise (scripts, `.tcl`, `.py`, `.bin`) |
| `show tech-support` | everything above and more in one text: it is long and CPU-heavy on some devices, so run it last or on a quiet device and capture it to the session log |

Also look at: `show running-config | section ^line`, `| section ^aaa`, `| include username|enable secret|snmp-server community|ip http|ip ssh|tftp|ntp server|logging|crypto`, `show running-config all` (shows defaults), EEM applets
(`show event manager policy registered`, `show running-config | section event manager`), TCL scripts on flash, `scheduler`
entries (`show running-config | include kron|scheduler`), `ip http server` / `ip http secure-server` (the web UI; on IOS XE
a web UI exposed to the Internet has been abused, so check whether it is on and whether its access list restricts it), Guest Shell and
containers on IOS XE (`show app-hosting list`), `show platform integrity` and `show software authenticity running` on platforms that support them, and
`show ip ssh` / `show running-config | include username` for local accounts you did not create (privilege 15).

## Integrity of the software image

- Compare the image's hash with the one Cisco publishes on its download page: `verify /md5 flash:IMAGE.bin` or
  `verify /sha512 flash:IMAGE.bin` (the supported hash varies by release). A mismatch means the file is not what Cisco shipped, or is damaged.
- IOS XE on supported platforms has image signing and a hardware trust anchor: `show software authenticity running`, `show software authenticity file
  flash:IMAGE.bin`, and `show platform integrity sign nonce NUMBER` produce signed output a verifier can check against Cisco's key.
  A hash of the running memory is not available on classic IOS; for a serious suspicion the evidence is the device itself (preserve it) and Cisco TAC's checks.
- Cisco publishes **compromise-check procedures per advisory** (for example for the IOS XE web UI implant and for ASA/Firepower
  attacks). Use the one for the CVE, from Cisco's security advisory page and CISA's alerts, rather than ad hoc commands.

## Logs and messages worth knowing

| Message (facility-severity-MNEMONIC) | Meaning |
|---|---|
| `%SYS-5-CONFIG_I: Configured from console/vty by USER (IP)` | the running configuration was changed by `USER` (for `vty`, the client's address) |
| `%SYS-5-CONFIG_NV_I`, `%SYS-5-RELOAD`, `%SYS-5-RESTART` | startup configuration written; reload requested; system restarted (the exact mnemonics vary by release) |
| `%PARSER-5-CFGLOG_LOGGEDCMD: User:NAME logged command:CMD` | each configuration command, when `archive` / `log config` / `logging enable` is set (add `hidekeys`, `notify syslog`) |
| `%SEC_LOGIN-5-LOGIN_SUCCESS` / `%SEC_LOGIN-4-LOGIN_FAILED` / `%SEC_LOGIN-1-QUIET_MODE_ON` | logins, enabled with `login on-success log` and `login on-failure log` |
| `%SSH-5-SSH2_SESSION`, `%SSH-5-SSH2_USERAUTH`, `%SYS-6-LOGOUT` | SSH sessions and authentication |
| `%LINK-3-UPDOWN`, `%LINEPROTO-5-UPDOWN`, `%SPANTREE-*`, `%DUAL-5-NBRCHANGE`, `%OSPF-5-ADJCHG`, `%BGP-5-ADJCHANGE` | link and routing changes (a rogue neighbour or a flap) |
| `%SYS-6-LOGGINGHOST_STARTSTOP`, `%SYS-5-CONFIG_I` followed by a `no logging` | someone changed where logs go: a classic early step in hiding activity |
| `%PLATFORM-*`, `%CRYPTO-4-*`, `%SMART_LIC-*`, `%IOSXE_*` | platform, crypto and licensing events |

Make the device useful for the next time: `service timestamps log datetime msec show-timezone year`, `service sequence-numbers`,
`logging host ... transport tcp` (or UDP), `logging trap informational`, `logging buffered 1000000`, `ntp server`, `archive` with `log config` and `logging enable`,
`aaa accounting commands 15 default start-stop group tacacs+` and `aaa accounting exec ...`. A sequence number makes a deleted
message visible as a gap.

## Who changed the configuration, and when

1. The header of `show running-config` gives the time and the user of the **last** change; the `NVRAM config last updated` line gives the last save.
2. `show archive log config all` (if logging was on) lists every command and its user. `show archive config differences` and `show archive config incremental-diffs` compare archive snapshots.
3. The remote syslog server and TACACS+ accounting server are the independent copy: search `CONFIG_I`, `CFGLOG_LOGGEDCMD`, and the accounting records `cmd=` for the user and the time.
4. SNMP: `snmp-server enable traps config` sends a trap when the configuration changes; CISCO-CONFIG-MAN-MIB keeps
   `ccmHistoryRunningLastChanged`, `ccmHistoryStartupLastChanged` and a small history table of events with the source (CLI, SNMP...) and the user's
   session. Read it with `snmpwalk` against the device (read-only community or SNMPv3), if SNMP was configured.
5. Compare the running configuration with the last known good one in a configuration management system (Oxidized, RANCID, Git, NMS) with a plain `diff`.
6. A change in `show clock` after an NTP change, or timestamps older than the last reload on a device without a clock battery, mean the dates are unreliable: say so in the report.

## NX-OS

`show logging logfile`, `show logging nvram` (the last messages of high severity kept in NVRAM, they survive a reload), `show accounting log`
(the local accounting log: who ran which configuration command, when), `show system reset-reason`, `show cores`, `show version`, `show clock`,
`show running-config`, `show startup-config`, `show users`, `show event manager`, `show tech-support` (and `show tech-support all`), `show file`/`dir bootflash:`.
On NX-OS the accounting log is local and rolling, so copy it early.

## ASA and Firepower (FTD)

- ASA: `show logging`, `show version`, `show running-config`, `show conn`, `show xlate`, `show local-host`, `show vpn-sessiondb detail`, `show asp drop`,
  `show users`, `show clock`, `show tech-support`, `dir`, `show crashinfo`. Verify the image: `verify /sha-512 disk0:/IMAGE.bin` and compare with Cisco.
  Attacks on ASA and FTD have lived in memory and ROM monitor, so the vendor's advisory for the CVE (and CISA directives) gives the exact checks and says when to collect a core dump
  for Cisco TAC before reloading. **Do not reload** a suspected ASA until the vendor's collection steps are done.
- Firepower Threat Defense: configuration and events are managed by the Firepower Management Center (FMC) or the device manager. The FMC holds the connection, intrusion and file events
  (Analysis menu) and the audit log of administrators (System > Monitoring > Audit); generate troubleshooting files from the FMC (Health > Monitor > Advanced troubleshooting) or `sudo sf_troubleshoot.pl`
  on the device; on FTD the Linux layer's `/ngfw/var/log/` holds the logs. Send FTD syslog to a collector in Platform Settings.

## NetFlow, SNMP and syslog as evidence

- NetFlow v5/v9 and IPFIX (RFC 3954, RFC 7011): flow records of who talked to whom, when, how much, without payload. Cache on the device is short-lived: the collector (nfdump, SiLK, Elastic) is the evidence.
- SNMP is both an evidence source (interface counters, config-change traps, ARP/route tables via MIBs) and a risk (v1/v2c community strings in clear; `snmp-server community ... RW`). Check `show running-config | include snmp-server`.
- Syslog (RFC 3164 / RFC 5424): UDP is unreliable and unauthenticated; check for missing sequence numbers and that the collector's receive time and the device's time agree.

## Links (Cisco's own documents, not copied)

- Cisco Security Advisories and the Cisco PSIRT pages (per CVE compromise checks): https://sec.cloudapps.cisco.com/security/center/publicationListing.x
- Cisco IOS XE and IOS configuration guides, "System Message Guide" (every `%FAC-SEV-MNEMONIC`), "Cisco IOS Software Integrity Assurance" (Cisco Security Center), Cisco Trust Anchor Module documentation.
- NSA, "Cisco Password Types: Best Practices" (Cybersecurity Information Sheet) and CISA's "Best Practices for Cisco Device Configuration" (fetched into this pack when CISA allows it).
- Network device hardening: CISA/NSA guidance on securing network infrastructure devices.
