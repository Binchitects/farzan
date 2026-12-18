# MikroTik RouterOS: where it keeps its logs and how to export them safely

Written for this pack from MikroTik's public documentation (help.mikrotik.com) and published incident reports; the manual is not
copied. RouterOS 6 and 7 differ in places: check each command on the installed version (`?` and Tab complete in the terminal).

## What exists on a RouterOS device

| Artifact | Where | Notes |
|---|---|---|
| The log | `/log print` | kept **in memory by default** (`/system logging action` "memory", `memory-lines` is 1000), so it is **lost at reboot** and rolls over fast |
| Log rules | `/system logging print`, `/system logging action print` | each rule sends some **topics** (system, info, account, error, warning, critical, firewall, script, dhcp, wireless, ...) to an action: memory, disk (a file on flash), echo, remote (syslog, UDP) |
| Configuration | `/export` (and `/export compact` or `verbose`), `/system backup save` | an export is text (passwords and keys are hidden in v7 unless `show-sensitive`); a backup is binary and contains secrets |
| Configuration history | `/system history print` | the last changes with the action and the user (the undo/redo list), lost at reboot |
| Users and sessions | `/user print`, `/user active print`, `/user group print` | accounts, who is logged in now and from where (winbox, ssh, api, web), groups with their policies |
| Services | `/ip service print`, `/ip service print detail`, `/ip ssh print`, `/ip proxy print`, `/ip socks print` | which management services listen, on which addresses (`address=` restricts who may connect) |
| Scripts and scheduler | `/system script print`, `/system scheduler print`, `/system script job print`, `/system script environment print` | a scheduled script with `policy=` including `write,policy,test,password,sensitive` and a fetch or an import is a typical persistence |
| Files | `/file print` | backups, exports, `.rif` support files, scripts, certificates, anything an attacker dropped and `.auto.rsc` import files |
| Packages and identity | `/system package print`, `/system resource print`, `/system routerboard print`, `/system identity print`, `/system license print` | versions (compare with MikroTik's changelog: old versions have known vulnerabilities) and hardware |
| Time | `/system clock print`, `/system ntp client print`, `/system ntp client monitor` | RouterOS logs show `month/day/year hh:mm:ss`: check the time zone and NTP before trusting a log |
| Network state | `/ip address print`, `/ip route print`, `/ip arp print`, `/interface print`, `/ip neighbor print`, `/ip dhcp-server lease print`, `/ip firewall connection print`, `/ip dns cache print`, `/ip dns static print` | volatile or semi-volatile state |
| Firewall and NAT | `/ip firewall filter print`, `/ip firewall nat print`, `/ip firewall mangle print`, `/ip firewall raw print`, `/ip firewall address-list print` | rules added by an attacker: a NAT redirect, an `accept` on the management port, a dst-nat to a malicious DNS or an address list used by a script |
| Tunnels and VPN | `/interface ovpn-client`, `l2tp-client`, `sstp-client`, `wireguard`, `eoip`, `gre`; `/ip ipsec`, `/ppp secret print`, `/ppp active print` | an unexpected tunnel to an outside address |
| Remote tools | `/tool fetch` history is not stored, but scripts using it are; `/tool sniffer`, `/tool torch`, `/tool traffic-generator`, `/tool mac-server`, `/tool romon` | tools that move data or capture traffic |
| Flow export | `/ip traffic-flow print`, `/ip traffic-flow target print` | Traffic-Flow (NetFlow v1, v5, v9, IPFIX): where flows are sent |
| Support output | `/system sup-output name=supout` | creates `supout.rif`, MikroTik's diagnostic bundle (configuration, resources, logs, tables) that MikroTik's support site can open |

## Collecting safely (a router in production, possibly compromised)

1. **Do not reboot or reset.** The in-memory log, the connection table, the history and the active sessions would be lost. Do not run `/system reset-configuration`, and do not "clean" scripts before copying them.
2. Use an account in a **read-only group** (or the full group with a record of what you run) from a management address; note the time on your side and `/system clock print` on the router.
3. Capture the terminal: SSH with your client's session logging, then run `/log print` (use `/log print without-paging` where available, or `/log print follow` for a live capture), `/system history print`, `/user active print`, `/system scheduler print`, `/system script print`, `/ip service print`, `/ip firewall nat print`, `/ip firewall filter print`, `/ip dns print`, `/ip socks print`, `/ip proxy print`, `/file print`.
4. Export the configuration: `/export file=case-ID` (v7 hides sensitive values; v6 `/export` shows less than a backup does). Use `/system sup-output name=case-ID` to make the supout. Use `/system backup save name=case-ID` **only** if you need the binary (it holds secrets, so protect it: treat it like a password vault).
5. Copy the files off with SFTP/SCP from your workstation (`scp admin@router:case-ID.rif .`), not by making the router upload to an unknown server. Compute SHA-256 on your side and in your notes, and keep the original files' names and dates from `/file print`.
6. If the log is in memory and the device may fail, add a **remote** logging action to a collector *before* anything else changes, and keep the old buffer printed in your capture.
7. After that, if the device is to be rebuilt: do not just upgrade (an upgrade can overwrite evidence and keep a persistent script). Export, image if you can (netinstall rebuild is the clean path) and rotate every credential that ever touched the device.

## What to look for

- **Logins and the management plane** (topics `account` and `system`): `user NAME logged in from IP via winbox|ssh|api|web|telnet`, `login failure for user NAME from IP via ...`, `user NAME logged out ...`. Brute force shows many failures from one address, then a success. Compare with the allowed management addresses.
- **Configuration changes**: `system,info` lines such as `... added by NAME`, `... changed by NAME`, `... removed by NAME`, `script ... removed`, `system,info,account` lines for user changes; `/system history` for the sequence. A change at 03:00 by an account nobody uses is a lead.
- **Persistence**: scheduler entries running a script on `start-time=startup` or every few minutes; a script that does `/tool fetch url=... ` followed by `/import`; `/system script` names that imitate system ones; a new user with `group=full`; a new `/ip service` rule enabling `api`, `telnet` or `ftp`; an added `/ip ssh` host key setting; certificate imports; `/system ntp`/`/ip dns` changed to attacker values.
- **Traffic abuse** (as in published campaigns): a router turned into a proxy (`/ip socks enable`, `/ip proxy` with `allowed-address`), DNS or NAT redirection of web traffic, a tunnel (L2TP, EoIP, SSTP, WireGuard) to an outside host, a firewall `accept` rule for a high port, scripts that rewrite the web proxy's error page. Large outbound flows from the router itself show in Traffic-Flow data.
- **Known vulnerabilities and campaigns** (use the vendor's and national CERT's pages for dates and fixes): the 2018 Winbox credential disclosure (CVE-2018-14847), widely used to take over routers for crypto-mining injection and proxies and later for botnets; the 2017 vendor-tool exploits against older web and Winbox services; a 2023 privilege escalation (CVE-2023-30799) from an admin to a super-admin; botnets that used compromised MikroTik routers as proxies. Check the RouterOS version first (`/system package print`): an unpatched version that was exposed to the Internet is a reason to assume compromise.

## Logging, flow and time for the next time

- `/system logging action add name=remote target=remote remote=COLLECTOR remote-port=514 bsd-syslog=yes` (or `syslog-time-format=iso8601` in v7), then `/system logging add topics=info,critical,error,warning,system,account action=remote`. Add `firewall` for logged rules.
- Keep a persistent copy: a `disk` action with limited size, and syslog to a server.
- Traffic-Flow: `/ip traffic-flow set enabled=yes interfaces=all` and `/ip traffic-flow target add dst-address=COLLECTOR port=2055 version=9` (or `ipfix`).
- `/system ntp client set enabled=yes servers=...` and a correct `/system clock set time-zone-name=...`.
- Restrict management services (`/ip service set winbox address=ADMIN-NET/24`, disable telnet, ftp, api, www), use `/ip firewall filter` on the input chain, keep RouterOS and RouterBOOT current.

## Links (MikroTik's own documents, not copied)

- RouterOS documentation: https://help.mikrotik.com/docs/ (Log, System > Backup and Export, Traffic Flow, Scripting, User, IP Service); MikroTik's help site asks bots for a delay and does not state a reuse licence, so this pack links to it.
- MikroTik's security advisories and changelogs: https://mikrotik.com/download/changelogs (each version's fixes).
- National CERT and vendor reports on botnets and router compromises that name indicators.
