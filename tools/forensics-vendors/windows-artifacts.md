# Windows forensics quick reference: event IDs, command-line logging (event 4688), artifacts and timestomping in the NTFS $MFT

Written for this pack from Microsoft's public documentation, the open formats' specifications (libyal, ForensicsWiki) and common practice. The full, detailed
sources are in the other pages of this pack (OSSEM event dictionaries, ForensicArtifacts, libyal formats, Sysinternals, Sigma rules).

## Event 4688: a new process was created, and how to get the command line

- The **Security** log records process creation as **event 4688** (and the end of the process as 4689) when the subcategory **Audit Process Creation** (Detailed Tracking) is enabled for Success.
- A 4688 event shows: the creator's account (`SubjectUserSid`, `SubjectUserName`, `SubjectDomainName`, `SubjectLogonId`), the new process's id (`NewProcessId`, hexadecimal) and image path (`NewProcessName`), the creator's process id (`ProcessId`) and, on newer Windows 10/11 and Server 2016+ builds, the creator's image (`ParentProcessName`),
  the token elevation type (`TokenElevationType`: %%1936 full token, %%1937 elevated, %%1938 limited), the mandatory label and, **only if the policy below is on, `CommandLine`**.
- **Enable it** (this is also what makes the evidence exist for next time):
  - Subcategory: `auditpol /set /subcategory:"Process Creation" /success:enable /failure:enable`, or Group Policy: Computer Configuration > Windows Settings > Security Settings > Advanced Audit Policy Configuration > Detailed Tracking > Audit Process Creation.
  - Command line: Group Policy Computer Configuration > Administrative Templates > System > Audit Process Creation > **Include command line in process creation events**; or the registry value
    `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\Audit\ProcessCreationIncludeCmdLine_Enabled` (DWORD) = 1.
  - Raise the Security log size (the default is small: `wevtutil sl Security /ms:1073741824`), and forward events to a collector (Windows Event Forwarding or an agent).
  - The command line can contain **secrets** (passwords typed in an argument): protect the log, and know that it is sensitive.
- Without command-line auditing you see *that* `powershell.exe` ran, not *what* it ran. For script content add PowerShell Script Block Logging (event 4104 in `Microsoft-Windows-PowerShell/Operational`) and Module Logging (4103), and Sysmon event 1 (process create with hashes, parent command line) if installed.
- Reading it: sort by time, group by `NewProcessId` and `ProcessId` to build the tree, look for an Office, browser or service process spawning `cmd.exe`/`powershell.exe`/`wscript.exe`, an unusual path (`\Users\Public`, `\Temp`, `\ProgramData`), living-off-the-land binaries (`certutil`, `bitsadmin`, `mshta`, `rundll32`, `regsvr32`, `wmic`), and encoded commands (`-enc`).
  Process ids are reused: tie an id to a time window. See the Sigma `process_creation` rules in this pack.

## Event IDs to know (Security unless noted)

| ID | Meaning |
|---|---|
| 4624 / 4625 | logon succeeded / failed (the **Logon Type**: 2 interactive, 3 network, 4 batch, 5 service, 7 unlock, 8 network-cleartext, 9 new credentials, 10 RemoteInteractive (RDP), 11 cached) |
| 4634 / 4647 | logoff / user-initiated logoff |
| 4648 | logon with explicit credentials (runas, pass the credentials) |
| 4672 | special privileges assigned to a new logon (an administrator logon) |
| 4768 / 4769 / 4771 / 4776 | Kerberos TGT request, service ticket request, Kerberos pre-authentication failure, NTLM credential validation (on a domain controller) |
| 4688 / 4689 | process created / exited |
| 4697, System **7045** | a service was installed (7045 in System: service name, image path, account) |
| 4698 / 4699 / 4700 / 4701 / 4702 | scheduled task created / deleted / enabled / disabled / updated |
| 4720 / 4722 / 4724 / 4725 / 4726 | user account created / enabled / password reset / disabled / deleted |
| 4728 / 4732 / 4756 | member added to a global / local / universal security group (4732 for Administrators) |
| 4738 / 4740 / 4767 | user account changed / locked out / unlocked |
| 4719 | system audit policy was changed |
| **1102** / System **104** | the Security audit log / another event log was **cleared** |
| 4657 / 4663 / 4656 | registry value modified / an attempt to access an object / a handle requested (need SACLs) |
| 5140 / 5145 | network share accessed / detailed share access check |
| 5156 / 5157 | Windows Filtering Platform allowed / blocked a connection |
| 6005 / 6006 / 6008 / 41 (System) | Event Log service started / stopped (a boot or shutdown), unexpected shutdown, Kernel-Power: rebooted without a clean shutdown |
| 7036 / 7040 / 7045 (System) | service state changed / start type changed / new service installed |
| Microsoft-Windows-TaskScheduler/Operational 106, 140, 141, 200, 201 | task registered, updated, deleted, started, completed |
| Microsoft-Windows-TerminalServices-RemoteConnectionManager/Operational **1149**; LocalSessionManager **21, 22, 23, 24, 25**; Security 4778/4779 | RDP authentication succeeded, session logon / shell start / logoff / disconnect / reconnect |
| Microsoft-Windows-PowerShell/Operational 4103, 4104, 4105, 4106; "Windows PowerShell" 400, 403, 600 | pipeline, script block, script start/stop, engine state |
| Microsoft-Windows-WinRM/Operational 91, 168 | remote shell sessions |
| Microsoft-Windows-Windows Defender/Operational 1116, 1117, 5001, 5007 | malware detected, action taken, real-time protection disabled, setting changed |
| Microsoft-Windows-Sysmon/Operational (Sysmon) 1, 3, 7, 8, 10, 11, 12/13/14, 15, 17/18, 19/20/21, 22, 23, 25 | process, network, image load, remote thread, process access, file create, registry, stream hash, pipes, WMI, DNS, file delete, process tampering |
| Microsoft-Windows-Bits-Client/Operational 3, 59, 60, 61 | BITS jobs (used to download files) |
| Microsoft-Windows-WMI-Activity/Operational 5857, 5860, 5861 | WMI provider use and permanent event subscriptions |

Logs are in `C:\Windows\System32\winevt\Logs\*.evtx`. Copy them while the system is quiet (or from the image), then parse with EvtxECmd, `python-evtx`, Chainsaw, Hayabusa or Plaso. The record id (`EventRecordID`) is sequential per log:
a **gap** in it means records were removed. Event times are stored in UTC and displayed in local time.

## Artifacts of execution, files and user activity

| Artifact | Where | Shows |
|---|---|---|
| Prefetch | `C:\Windows\Prefetch\*.pf` | an executable ran: its name, the run count, the last eight run times, files and directories it loaded (workstations; often off on servers and on SSDs of some builds) |
| Shimcache (AppCompatCache) | `SYSTEM` hive, `...\Session Manager\AppCompatCache` | executables the system has *seen* (existence and last-modified time, not always execution) |
| Amcache | `C:\Windows\appcompat\Programs\Amcache.hve` | installed programs and executables with SHA-1 and first-seen times |
| BAM/DAM | `SYSTEM` hive, `...\Services\bam\State\UserSettings\<SID>` | last execution time of a program per user |
| UserAssist | `NTUSER.DAT`, `...\Explorer\UserAssist` | GUI programs run by the user (ROT13-named), count and last time |
| ShimCache/RecentFileCache, SRUM | `C:\Windows\System32\sru\SRUDB.dat` | per-application network usage and CPU for about 30 days |
| Registry run keys | `...\Windows\CurrentVersion\Run`, `RunOnce`, `Winlogon`, services, scheduled tasks `C:\Windows\System32\Tasks`, WMI subscriptions | persistence |
| ShellBags | `NTUSER.DAT`/`UsrClass.dat`, `...\Shell\BagMRU` | folders the user opened (also on removable and network paths) |
| LNK and Jump Lists | `%AppData%\Microsoft\Windows\Recent`, `...\AutomaticDestinations`, `CustomDestinations` | files opened: path, size, timestamps, volume serial, the machine's name |
| MFT, USN journal, $LogFile | `$MFT`, `$Extend\$UsnJrnl:$J`, `$LogFile` | every file's records and times; the journal lists create/rename/delete/overwrite events with reasons |
| Volume Shadow Copies | `vssadmin list shadows`, `\System Volume Information` | earlier versions of files and the registry; deleting them (`vssadmin delete shadows`) is a ransomware sign |
| Recycle Bin | `$Recycle.Bin\<SID>\$I*`, `$R*` | the deleted file's original path, size and deletion time |
| Browsers and Outlook | per-browser SQLite and PST/OST | see the other pages (ForensicsWiki, libyal) |
| RDP bitmap cache, Terminal Server client | `%LocalAppData%\Microsoft\Terminal Server Client\Cache`, `HKCU\Software\Microsoft\Terminal Server Client\Servers` | what the user saw and which servers they connected to |
| USB history | `SYSTEM\...\Enum\USBSTOR`, `Setupapi.dev.log`, `Microsoft-Windows-DriverFrameworks-UserMode/Operational` 2003/2100 | devices connected, first and last times |

The ForensicArtifacts definitions in this pack name each of these with its paths, so `docs_search` them by name (for example `WindowsPrefetchFiles`).

## Spotting timestomping in an NTFS $MFT

NTFS stores timestamps in **two attributes** of each file's MFT record: `$STANDARD_INFORMATION` ($SI: created, modified, MFT-changed, accessed) and `$FILE_NAME` ($FN: the same four, per name). Ordinary Windows APIs (`SetFileTime`) and most timestomping tools change **only $SI**.
The kernel updates $FN only when a file is created, renamed or moved. So:

1. **$SI earlier than $FN** (created or modified): the file claims to be older than the name it carries. This is the most common indicator. (Not infallible: some legitimate operations produce it: restore from backup, copying with preserved times.)
2. **Zero sub-second values** in $SI (times that end in `.0000000`): tools that set a time from a date string do not preserve the 100-ns part, while genuine times almost always have it.
3. **Times before the volume or OS existed** (the volume's creation, `$MFT` record 0's time, the system install date) or after "now" (future times).
4. **MFT record order**: records are allocated mostly in time order, so a file whose created time is far out of line with its neighbours' record numbers and sequence numbers is suspect.
5. **The USN journal** (`$UsnJrnl:$J`) records `BASIC_INFO_CHANGE` (timestamp change) with the real time of the change: a change to a file's times shows up there even when $SI looks normal. Also check `$LogFile`.
6. **Corroborate**: Prefetch run times, Amcache/Shimcache first seen, event logs, SRUM and the file's content (a PE file's compile time and linker timestamp are separate), VSS copies from before the change, and cloud sync records.
Tools: MFTECmd (Eric Zimmerman), `analyzeMFT`, The Sleuth Kit `istat` and `fls -m`/`mactime`, Plaso's `mft` and `usnjrnl` parsers, Autopsy's timeline. $FN times can be modified too (by a move/rename trick or a direct disk write by a driver), so the absence of a mismatch does not prove honesty.
This pack's pages on NTFS (libyal's NTFS specification, ForensicsWiki's $MFT and timestomping notes, and Sigma/ATT&CK T1070.006) describe the attributes in detail.

## Other mistakes to avoid

Do not run tools from the suspect disk; do not browse the evidence volume on a live system (it changes last-accessed times); remember that the time zone of the machine (`HKLM\SYSTEM\CurrentControlSet\Control\TimeZoneInformation`) and its clock skew may differ from your reference; and write your own time zone and tool versions into the notes.
