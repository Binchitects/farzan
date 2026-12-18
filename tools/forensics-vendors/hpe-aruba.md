# HPE and Aruba: Comware, ProVision (ArubaOS-Switch), ArubaOS-CX switches and HPE ProLiant iLO

Written for this pack from HPE's and Aruba's public documentation; the manuals are not copied. HPE's and Aruba's documents are
copyrighted, so the links at the end point to them. Check each command on the installed release.

## Comware (HPE FlexNetwork, H3C-based)

| Command | What it gives |
|---|---|
| `display clock`, `display ntp-service status`, `display version` | time and its source; version, uptime, last reboot reason |
| `display logbuffer` (`display logbuffer reverse`), `display logbuffer summary` | the log buffer in RAM |
| `display logfile` / `dir flash:/logfile/` | log files kept on flash (`logfile` rotates by size); copy them off |
| `display current-configuration`, `display saved-configuration`, `display this` | active and saved configuration (compare the two) |
| `display users`, `display users all`, `display local-user`, `display ssh server session` | who is logged in, local accounts, SSH sessions |
| `display history-command all` | the command history of the sessions |
| `display diagnostic-information` | the support bundle (a large dump of state and logs; save it to a file with the prompt's options and copy it off) |
| `display arp`, `display mac-address`, `display ip routing-table`, `display tcp`, `display ip socket` | volatile network state |
| `display cpu-usage`, `display memory`, `display device`, `display transceiver` | health and hardware |

Logging: `info-center enable`, `info-center loghost IP`, `info-center source default channel loghost level informational`, `info-center timestamp loghost iso`. Command accounting goes to HWTACACS (`hwtacacs scheme ... accounting`).

## ProVision / ArubaOS-Switch (the former ProCurve)

`show logging` (and `-a` for all, `-r` for the reverse order, `-e` for a string match; the event log is kept in a limited buffer that may be stored in flash: read the release notes), `show system`, `show version`, `show flash`,
`show running-config`, `show config status` (running vs startup: is there an unsaved change), `show config` (startup), `show history` (commands of the current session), `show telnet`, `show ip ssh`, `show users`
(or `show session`), `show accounting`, `show time`, `show crash-data`, `show tech all` (or `show tech` with a topic) which is the support output, `show mac-address`, `show arp`, `show lldp info remote-device`, `show mac-address`.
Syslog: `logging IP`, `logging facility`, `logging severity`; time: `timesync ntp`, `sntp server`. Copy the configuration: `copy running-config tftp|sftp ...` (from the switch to your server) and logs: `copy event-log tftp ...`.

## ArubaOS-CX

`show events` (the event log: `show events -r` newest first, `-n N`, `-s severity`, `-d daemon`), `show logging` (remote syslog setup), `show running-config`, `show startup-config`,
`show checkpoint list` and `show checkpoint NAME` (**configuration checkpoints** with their times: compare with `show running-config checkpoint NAME diff` forms, and system-created ones record changes),
`show version`, `show system`, `show tech` (and `show tech ALL`), `show users`, `show ssh server`, `show user-list`, `show crypto pki`, `show ntp status`, `show clock`.
REST API: `https://SWITCH/rest/v10.xx/...` returns the same state as JSON for scripted collection. Logging to a collector: `logging IP vrf mgmt`, `logging severity`.

## Aruba wireless (Instant APs and Mobility Controllers) in short

`show log all`, `show log system`, `show log security`, `show running-config`, `show ap debug ...`, `show user-table`, `tar logs` / `tar crash` (the support archive that you copy off with `copy tar flash: ... scp`), audit trail (`show audit-trail`). Client and rogue-AP events are in the security log and in Aruba Central or AirWave.

## HPE iLO (the ProLiant BMC): where its logs are and how to take them

| Log | Where | Notes |
|---|---|---|
| Integrated Management Log (IML) | iLO web UI: Information > Integrated Management Log; Redfish `/redfish/v1/Systems/1/LogServices/IML/Entries` | hardware and operating-system-reported events (disks, fans, memory, ASR, boot) |
| iLO Event Log (IEL) | iLO web UI: Information > iLO Event Log; Redfish `/redfish/v1/Managers/1/LogServices/IEL/Entries` | **who logged into iLO**, from where, configuration changes, firmware updates, virtual media and remote console use, user changes |
| Security Log / Audit | on iLO 5 and 6, the Security log (Information or Security menu) and the Security Dashboard | iLO's security state, mode (Production, High Security, FIPS) and authentication events |
| Active Health System (AHS) | AHS download from the iLO (a `.ahs` file; **HPE can decode it**, not an open format) | a long history of hardware and configuration changes, the best single bundle for a hardware question |

Collect with the web UI export, the HPE **iLOrest** tool (`ilorest login IP -u USER` then `ilorest serverlogs --selector=IML` and `--selector=IEL`) or plain Redfish GET requests with a read-only account.
Check: accounts and their privileges (`/redfish/v1/AccountService/Accounts`), who and where from last logged in, virtual media mounts, firmware versions of iLO and the system ROM, whether the iLO is on the
dedicated management network, and the **iLO Security Mode**. iLO firmware has been attacked (a published case was an implant that survived reinstallation of the operating system);
verify the firmware by reinstalling from HPE's signed package, and in the iLO use the "Firmware Verification" or "Silicon Root of Trust" status of iLO 5 and 6.
The time in the logs is the iLO's clock: check `/redfish/v1/Managers/1/DateTime` and NTP.

## Links (HPE and Aruba documents, not copied)

- HPE iLO user guides and the iLO RESTful API documentation: https://servermanagementportal.ext.hpe.com/docs/redfishservices/ (and the HPE Support Center).
- HPE iLOrest documentation: https://hewlettpackard.github.io/python-redfish-utility/ .
- Aruba Support Portal for AOS-CX and ArubaOS-Switch (Management and Configuration guides, "Event Log Message Reference"), HPE Networking Comware command references.
- DMTF Redfish LogService and LogEntry schemas (in this pack under device/redfish).
