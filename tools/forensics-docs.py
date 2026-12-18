#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""The forensics knowledge pack: digital forensics and incident response, from hardware and network devices to operating
systems, software, logs and the open tools, from openly licensed sources, written as the work directory of core-intel's
`forensics` pack. For investigators and incident responders: how to collect, preserve and interpret evidence.

    python3 tools/forensics-docs.py --fetch RAW               # the sources: git (sparse, shallow), NIST's PDFs, RFCs, MITRE's data, Wikipedia
    python3 tools/forensics-docs.py --from RAW --out OUT      # OUT/index.json and a page per entry
    core-intel pack build --source forensics --work-dir OUT --out packs/forensics-1.0.kpack --version 1.0

A page's path is area/source/..., its title names the source, release and area, and every page ends with its source and
licence. Areas (each a facet `forensics-AREA`, each source one too, `forensics-SOURCE`):

- methods: NIST SP 800-86, 800-101r1, 800-61r3, 800-92, 800-72, 800-147, 800-193, 800-82r3, IR 8387 and IR 8428 (US government
  works), RFCs on evidence volatility, syslog, time, flow export and mail (IETF Trust), NIJ's first-responder guides, CISA's
  alerts on network devices. ISO/IEC 27037, 27041, 27042 and 27043, SWGDE's and ACPO's guides are NOT here: links in
  methods/links.
- device: ntc-templates (the commands and fields of Cisco, Juniper, HP, Fortinet, Palo Alto, MikroTik, Arista and Ubiquiti show
  output, Apache-2.0), DMTF Redfish log schemas (iLO, iDRAC), Palo Alto's pan.dev (MIT), the NSA's hardware and firmware
  guidance (CC0), CHIPSEC, flashrom, OpenOCD, UEFITool and binwalk's documentation (GPL, BSD, MIT), and guides written for the
  pack for each vendor's devices, from their public documentation, with the links (device/vendors).
- os: ForensicsWiki (CC BY-SA 2.5), ForensicArtifacts definitions, libyal's format specifications, the Linux kernel's
  filesystem documentation, the audit and systemd documentation, Sysinternals, OSSEM's event documentation, which audit
  policies to enable, Android, iOS and macOS artifact parsers' descriptions, cloud audit logs (Microsoft 365, Entra, Google), Wikipedia.
- software: web server logs (nginx, Apache httpd), SQL Server audit and logs, YARA, capa, FLOSS, oletools.
- detection: Sigma's specification and rules, MITRE ATT&CK, D3FEND, CAR, Zeek, Suricata, Wireshark, Splunk's data sources.
- tools: Plaso, Timesketch, GRR, Velociraptor's artifacts, osquery, The Sleuth Kit, Autopsy, bulk_extractor, MemProcFS, LiME, AVML,
  WinPmem.

Not repeated, since other packs hold them: CWE, CAPEC, OWASP (security), NIST SP 800-53 and CSF (grc), ISO's catalogue (iso),
Docker, Kubernetes, containerd, libvirt and Hyper-V (virtualization), PowerShell and Windows Server (scripting), NIST SP
800-115 (qa). Not taken for their terms: Velociraptor's documentation (CC BY-NC-SA), Elastic's rules (Elastic License), the
Volatility 3 documentation (Volatility Software License), MVT, SANS posters, vendors' manuals, media.defense.gov (refuses
scripts). Standard library only, git, curl and pdftotext.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import re
import shutil
import subprocess
import sys
import time
import urllib.parse
import urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent
UA = {"User-Agent": "arena-packs"}


def _load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, HERE / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


qa = _load("qa_docs", "qa-docs.py")  # Markdown, reStructuredText and PDF cleaning, git and network helpers
dev = qa.dev
Page, read, say, slug, sym = dev.Page, dev.read, dev.say, dev.slug, qa.sym

# source -> (repository, branch or None for the default, sparse folders, release tag's pattern or None).
GIT: dict[str, tuple[str, str | None, list[str], str | None]] = {
    "forensicswiki": ("forensicswiki/wiki", "main", ["docs"], None),
    "artifacts": ("ForensicArtifacts/artifacts", "main", ["artifacts", "docs"], None),
    "dtformats": ("libyal/dtformats", "main", ["documentation"], None),
    **{n: (f"libyal/{n}", "main", ["documentation"], None) for n in (
        "libfsntfs", "libevtx", "libregf", "libscca", "liblnk", "libfsapfs", "libfsext", "libfsxfs", "libewf", "libesedb",
        "libpff", "libvshadow", "libbde", "libevt", "libfwsi", "libolecf")},
    "sigma": ("SigmaHQ/sigma", "master", ["rules", "rules-threat-hunting", "rules-emerging-threats", "rules-dfir", "rules-compliance", "documentation"], None),
    "sigma-specification": ("SigmaHQ/sigma-specification", "main", [], None),
    "ossem": ("OTRF/OSSEM", "master", ["docs"], None),
    "ossem-dd": ("OTRF/OSSEM-DD", "main", [], None),
    "enablewinlog": ("Yamato-Security/EnableWindowsLogSettings", "main", [], None),
    "car": ("mitre-attack/car", "master", ["analytics", "data_model"], None),
    "zeek-docs": ("zeek/zeek-docs", "master", ["logs", "frameworks", "scripting", "monitoring", "script-reference"], None),
    "zeek": ("zeek/zeek", None, ["scripts/base"], None),
    "suricata": ("OISF/suricata", "main", ["doc/userguide"], None),
    "wireshark": ("wireshark/wireshark", "master", ["doc/wsug_src", "doc/man_pages", "doc/common_src"], None),
    "plaso": ("log2timeline/plaso", "main", ["docs"], None),
    "timesketch": ("google/timesketch", "master", ["docs"], None),
    "grr": ("google/grr-doc", "master", [], None),
    "velociraptor": ("Velocidex/velociraptor", "master", ["artifacts/definitions"], None),
    "osquery": ("osquery/osquery", "master", ["docs", "specs"], None),
    "sleuthkit": ("sleuthkit/sleuthkit", None, ["docs", "man"], None),
    "autopsy": ("sleuthkit/autopsy", "develop", ["docs/doxygen-user"], None),
    "bulk_extractor": ("simsong/bulk_extractor", "main", ["doc", "man"], None),
    "yara": ("VirusTotal/yara", "master", ["docs"], None),
    "capa": ("mandiant/capa", "master", ["doc"], None),
    "floss": ("mandiant/flare-floss", "master", ["doc"], None),
    "oletools": ("decalage2/oletools.wiki", "master", [], None),
    "memprocfs": ("ufrisk/MemProcFS.wiki", "master", [], None),
    "avml": ("microsoft/avml", "main", ["docs"], None),
    "lime": ("504ensicsLabs/LiME", "master", ["doc"], None),
    "winpmem": ("Velocidex/WinPmem", "master", ["docs"], None),
    "aleapp": ("abrignoni/ALEAPP", "main", ["scripts/artifacts"], None),
    "ileapp": ("abrignoni/iLEAPP", "main", ["scripts/artifacts"], None),
    "mac_apt": ("ydkhatri/mac_apt", "master", ["plugins"], None),
    "splunk": ("splunk/security_content", "develop", ["data_sources"], None),
    "ntc-templates": ("networktocode/ntc-templates", "master", ["ntc_templates/templates"], None),
    "pan-dev": ("PaloAltoNetworks/pan.dev", "master", ["products/panos/docs"], None),
    "redfish": ("DMTF/Redfish-Publications", "main", ["json-schema"], None),
    "nsa-hardware": ("nsacyber/Hardware-and-Firmware-Security-Guidance", "master", [], None),
    "chipsec": ("chipsec/chipsec", None, ["docs"], None),
    "flashrom": ("flashrom/flashrom", "main", ["doc"], None),
    "openocd": ("openocd-org/openocd", "master", ["doc"], None),
    "uefitool": ("LongSoft/UEFITool", "main", [], None),
    "binwalk": ("ReFirmLabs/binwalk", "master", [], None),
    "googleapis": ("googleapis/googleapis", "master", ["google/cloud/audit"], None),
    "nginx": ("nginx/nginx.org", "main", ["xml/en/docs/http"], None),
    "httpd": ("apache/httpd", "trunk", ["docs/manual"], None),
    "sysinternals": ("MicrosoftDocs/sysinternals", "main", ["sysinternals/downloads"], None),
    "sql-docs": ("MicrosoftDocs/sql-docs", "main", ["docs/relational-databases/security/auditing", "docs/relational-databases/logs"], None),
    "entra-docs": ("MicrosoftDocs/entra-docs", "main", ["docs/identity/monitoring-health"], None),
    "o365-api": ("MicrosoftDocs/office-365-management-api", "main", ["office-365-management-api"], None),
    "audit-docs": ("linux-audit/audit-documentation", "main", ["specs"], None),
    "audit-userspace": ("linux-audit/audit-userspace", "master", ["docs"], None),
    "systemd": ("systemd/systemd", "main", ["man"], None),
    "linux": ("torvalds/linux", None, ["Documentation/filesystems", "Documentation/admin-guide/kdump"], r"v(\d+\.\d+)"),
}

NIST = {
    "sp800-86.pdf": ("SP 800-86", "https://nvlpubs.nist.gov/nistpubs/Legacy/SP/nistspecialpublication800-86.pdf",
                     "Guide to Integrating Forensic Techniques into Incident Response"),
    "sp800-101r1.pdf": ("SP 800-101 Rev. 1", "https://nvlpubs.nist.gov/nistpubs/specialpublications/nist.sp.800-101r1.pdf",
                        "Guidelines on Mobile Device Forensics"),
    "sp800-61r3.pdf": ("SP 800-61 Rev. 3", "https://nvlpubs.nist.gov/nistpubs/specialpublications/nist.sp.800-61r3.pdf",
                       "Incident Response Recommendations and Considerations for Cybersecurity Risk Management"),
    "sp800-92.pdf": ("SP 800-92", "https://nvlpubs.nist.gov/nistpubs/Legacy/SP/nistspecialpublication800-92.pdf",
                     "Guide to Computer Security Log Management"),
    "sp800-92r1ipd.pdf": ("SP 800-92 Rev. 1 (initial public draft)", "https://nvlpubs.nist.gov/nistpubs/specialpublications/nist.sp.800-92r1.ipd.pdf",
                          "Cybersecurity Log Management Planning Guide (draft)"),
    "sp800-72.pdf": ("SP 800-72", "https://nvlpubs.nist.gov/nistpubs/Legacy/SP/nistspecialpublication800-72.pdf",
                     "Guidelines on PDA Forensics"),
    "ir8387.pdf": ("IR 8387", "https://nvlpubs.nist.gov/nistpubs/ir/2022/NIST.IR.8387.pdf",
                   "Digital Evidence Preservation: Considerations for Evidence Handlers"),
    "ir8428.pdf": ("IR 8428", "https://nvlpubs.nist.gov/nistpubs/ir/2022/NIST.IR.8428.pdf",
                   "Digital Forensics and Incident Response (DFIR) Framework for Operational Technology (OT)"),
    "sp800-147.pdf": ("SP 800-147", "https://nvlpubs.nist.gov/nistpubs/Legacy/SP/nistspecialpublication800-147.pdf", "BIOS Protection Guidelines"),
    "sp800-193.pdf": ("SP 800-193", "https://nvlpubs.nist.gov/nistpubs/SpecialPublications/NIST.SP.800-193.pdf", "Platform Firmware Resiliency Guidelines"),
    "sp800-82r3.pdf": ("SP 800-82 Rev. 3", "https://nvlpubs.nist.gov/nistpubs/specialpublications/nist.sp.800-82r3.pdf", "Guide to Operational Technology (OT) Security"),
}
NIJ = {
    "nij-219941.pdf": ("NIJ Electronic Crime Scene Investigation", "https://www.ojp.gov/pdffiles1/nij/219941.pdf",
                       "Electronic Crime Scene Investigation: A Guide for First Responders, Second Edition"),
    "nij-199408.pdf": ("NIJ Forensic Examination of Digital Evidence", "https://www.ojp.gov/pdffiles1/nij/199408.pdf",
                       "Forensic Examination of Digital Evidence: A Guide for Law Enforcement"),
}

RFCS = {
    3227: "Guidelines for Evidence Collection and Archiving", 3164: "The BSD syslog Protocol", 5424: "The Syslog Protocol",
    5425: "Transport Layer Security (TLS) Transport Mapping for Syslog", 5426: "Transmission of Syslog Messages over UDP",
    5848: "Signed Syslog Messages", 3195: "Reliable Delivery for syslog", 3339: "Date and Time on the Internet: Timestamps",
    5905: "Network Time Protocol Version 4", 7011: "Specification of the IP Flow Information Export (IPFIX) Protocol",
    7012: "Information Model for IP Flow Information Export", 3954: "Cisco Systems NetFlow Services Export Version 9",
    5322: "Internet Message Format", 6376: "DomainKeys Identified Mail (DKIM) Signatures", 7208: "Sender Policy Framework (SPF)",
    7489: "DMARC", 3161: "Time-Stamp Protocol (TSP)", 6587: "Transmission of Syslog Messages over TCP", 3411: "SNMP Management Framework architecture",
    4122: "A Universally Unique IDentifier (UUID) URN Namespace", 9293: "Transmission Control Protocol (TCP)",
}
CISA = {
    "cisco-device-configuration": "https://www.cisa.gov/news-events/alerts/2024/08/08/best-practices-cisco-device-configuration",
    "cisco-password-types": "https://www.cisa.gov/news-events/alerts/2022/02/17/nsa-best-practices-selecting-cisco-password-types",
}
D3FEND = "https://d3fend.mitre.org/ontologies/d3fend.json"
ATTACK = {
    "enterprise": "https://raw.githubusercontent.com/mitre-attack/attack-stix-data/master/enterprise-attack/enterprise-attack.json",
    "mobile": "https://raw.githubusercontent.com/mitre-attack/attack-stix-data/master/mobile-attack/mobile-attack.json",
    "ics": "https://raw.githubusercontent.com/mitre-attack/attack-stix-data/master/ics-attack/ics-attack.json",
}
WIKIPEDIA = [
    "Digital forensics", "Computer forensics", "Mobile device forensics", "Memory forensics", "Network forensics", "Cloud forensics",
    "Anti-forensic techniques", "Write protection", "Disk image", "Host protected area", "Device configuration overlay", "S.M.A.R.T.",
    "Chain of custody", "Order of volatility", "Hash function", "NTFS", "Master File Table", "NTFS reparse point", "Resilient File System", "Ext4", "Ext3",
    "XFS", "Btrfs", "ZFS", "Apple File System", "HFS Plus", "File Allocation Table", "ExFAT", "Windows Registry", "Windows Event Log",
    "Prefetcher", "Volume Shadow Copy Service", "Shellbag", "Windows Shortcut", "Alternate data stream", "Journaling file system",
    "Timestomping", "File carving", "Magic number (programming)", "Syslog", "Systemd", "Linux Audit", "Auditd", "Unified logging",
    "Property list", "SQLite", "JTAG", "Universal asynchronous receiver-transmitter", "Serial Peripheral Interface", "Flash memory",
    "Embedded MultiMediaCard", "Unified Extensible Firmware Interface", "Secure boot", "Trusted Platform Module", "Intelligent Platform Management Interface",
    "Integrated Lights-Out", "Dell DRAC", "Redfish (specification)", "Baseboard management controller", "Bootkit", "Rootkit", "Firmware",
    "NetFlow", "IP Flow Information Export", "Simple Network Management Protocol", "Cisco IOS", "Cisco IOS XE", "Cisco NX-OS", "Cisco ASA",
    "Junos OS", "RouterOS", "FortiOS", "PAN-OS", "ArubaOS-CX", "Network Time Protocol", "Zeek", "Suricata (software)", "Wireshark", "Sysmon",
    "YARA", "MITRE ATT&CK", "Sigma (software)", "Volatility (software)", "The Sleuth Kit", "Autopsy (software)", "Pcap", "PCAP Next Generation Dump File Format",
    "Docker (software)", "Kubernetes", "AWS CloudTrail", "Email header", "Mbox", "Outlook.com", "Malware analysis", "Static program analysis",
    "Dynamic program analysis", "Timeline", "Log analysis", "Security information and event management", "Time synchronization",
    "Android (operating system)", "IOS", "MacOS", "VMware ESXi", "Hyper-V", "Kernel-based Virtual Machine", "RAID", "Write blocker",
]
WIKIPEDIA_API = "https://en.wikipedia.org/w/api.php"
DEVICE_PLATFORMS = ("cisco_ios", "cisco_nxos", "cisco_asa", "cisco_xe", "cisco_xr", "cisco_s300", "cisco_viptela", "juniper_junos", "hp_comware",
                    "hp_procurve", "aruba_os", "aruba_aoscx", "fortinet", "paloalto_panos", "mikrotik_routeros", "arista_eos", "ubiquiti_edge",
                    "ubiquiti_edgeswitch", "ubiquiti_unifiswitch", "extreme_exos", "huawei_vrp", "dell_force10", "linux", "vmware_esxi")

# ---------------------------------------------------------------------------------------------------------- fetching


def newest_tag(repo: str, pattern: str) -> str:
    return qa.newest_tag(repo, pattern)


def fetch(raw: Path, only: set[str] | None = None) -> None:
    raw.mkdir(parents=True, exist_ok=True)
    want = lambda name: only is None or name in only
    refs = json.loads((raw / "refs.json").read_text()) if (raw / "refs.json").is_file() else {}

    def keep() -> None:
        (raw / "refs.json").write_text(json.dumps(refs, indent=1))

    for name, (repo, branch, sparse, pattern) in GIT.items():
        if not want(name):
            continue
        url = f"https://github.com/{repo}"

        def checkout() -> str:
            ref = (newest_tag(repo, pattern) if pattern else branch or
                   dev.git("ls-remote", "--symref", url, "HEAD").split("refs/heads/", 1)[1].split()[0])
            dev.fetch_git(raw, name, url, ref, sparse or ["_none_"] if name in ("uefitool", "binwalk", "memprocfs") else sparse)
            return ref

        ref = qa.again(name, checkout)
        if pattern:
            refs[name] = {"tag": ref, "version": re.fullmatch(pattern, ref).group(1)}
            keep()
    if want("nist"):
        (raw / "nist").mkdir(exist_ok=True)
        for file, (_, url, _) in {**NIST, **NIJ}.items():
            qa.download(url, raw / "nist" / file)
        say(f"  nist: {len(NIST) + len(NIJ)} publications")
    if want("rfc"):
        (raw / "rfc").mkdir(exist_ok=True)
        for n in RFCS:
            qa.download(f"https://www.rfc-editor.org/rfc/rfc{n}.txt", raw / "rfc" / f"rfc{n}.txt")
            time.sleep(1)
        say(f"  rfc: {len(RFCS)} documents")
    if want("cisa"):
        (raw / "cisa").mkdir(exist_ok=True)
        for name, url in CISA.items():
            try:
                qa.download(url, raw / "cisa" / f"{name}.html")
            except subprocess.CalledProcessError:
                say(f"  cisa: {name} not fetched")
            time.sleep(2)
    if want("attack"):
        (raw / "attack").mkdir(exist_ok=True)
        for name, url in ATTACK.items():
            qa.download(url, raw / "attack" / f"{name}.json")
        qa.download(D3FEND, raw / "attack" / "d3fend.json")
        say("  attack: enterprise, mobile, ics, d3fend")
    if want("wikipedia"):
        qa.WIKIPEDIA[:] = WIKIPEDIA
        qa.fetch_wikipedia(raw / "wikipedia")


# ------------------------------------------------------------------------------------------------------------- pages

AREAS = {"methods": "methods and standards", "device": "hardware and network devices", "os": "operating systems and file systems",
         "software": "software and data", "detection": "log analysis and detection", "tools": "forensic tools"}
DRL = "Detection Rule License 1.1, by the rule's author"
GFDL = "GFDL-1.3-or-later, © Joachim Metz"
GOV = "a work of the United States government, not subject to copyright in the United States"

# source -> (area, name, licence)
SOURCES = {
    "nist": ("methods", "NIST", GOV), "nij": ("methods", "NIJ", GOV), "rfc": ("methods", "RFC", "IETF Trust: RFCs may be reproduced in whole"),
    "cisa": ("methods", "CISA", GOV), "links": ("methods", "Links", "written for the pack"),
    "ntc-templates": ("device", "ntc-templates", "Apache-2.0, © Network to Code"), "redfish": ("device", "DMTF Redfish", "BSD-3-Clause, © DMTF"),
    "pan-dev": ("device", "pan.dev", "MIT, © Palo Alto Networks"), "nsa-hardware": ("device", "NSA hardware and firmware guidance", "CC0-1.0, a work of the United States government"),
    "chipsec": ("device", "CHIPSEC", "GPL-2.0-only, © Intel and the CHIPSEC contributors"), "flashrom": ("device", "flashrom", "GPL-2.0-or-later, © the flashrom project"),
    "openocd": ("device", "OpenOCD", "GPL-2.0-or-later, © the OpenOCD authors"), "uefitool": ("device", "UEFITool", "BSD-2-Clause, © Nikolaj Schlej"),
    "binwalk": ("device", "binwalk", "MIT, © ReFirmLabs"), "vendors": ("device", "Vendor guides", "written for the pack; each links the vendor's own documents"), "guides": ("os", "Pack guides", "written for the pack"),
    "forensicswiki": ("os", "ForensicsWiki", "CC-BY-SA-2.5, by ForensicsWiki's contributors"),
    "artifacts": ("os", "ForensicArtifacts", "Apache-2.0, © the ForensicArtifacts authors"),
    "dtformats": ("os", "libyal dtformats", GFDL), "libyal": ("os", "libyal", GFDL),
    "linux": ("os", "Linux kernel documentation", "GPL-2.0-only, © the kernel's authors"),
    "audit": ("os", "Linux Audit", "CC-BY-4.0 (specifications), GPL-2.0-or-later (manual pages), © Red Hat and the Linux Audit authors"),
    "systemd": ("os", "systemd", "LGPL-2.1-or-later, © the systemd authors"),
    "sysinternals": ("os", "Microsoft Sysinternals", "CC-BY-4.0, © Microsoft"), "ossem": ("os", "OSSEM", "MIT, © Roberto Rodriguez and the OSSEM authors"),
    "ossem-dd": ("os", "OSSEM data dictionaries", "MIT, © Roberto Rodriguez and the OSSEM authors"),
    "enablewinlog": ("os", "Yamato Security", "GPL-3.0-only, © Yamato Security"),
    "aleapp": ("os", "ALEAPP", "MIT, © Alexis Brignoni and the ALEAPP contributors"), "ileapp": ("os", "iLEAPP", "MIT, © Alexis Brignoni and the iLEAPP contributors"),
    "mac_apt": ("os", "mac_apt", "MIT, © Yogesh Khatri"), "o365-api": ("os", "Microsoft 365 Management Activity API", "CC-BY-4.0, © Microsoft"),
    "entra-docs": ("os", "Microsoft Entra", "MIT, © Microsoft"), "googleapis": ("os", "Google Cloud audit logs", "Apache-2.0, © Google"),
    "wikipedia": ("os", "Wikipedia", "CC-BY-SA-4.0, by Wikipedia's contributors, listed in the article's history"),
    "nginx": ("software", "nginx", "BSD-2-Clause, © Nginx, Inc."), "httpd": ("software", "Apache HTTP Server", "Apache-2.0, © the ASF"),
    "sql-docs": ("software", "SQL Server", "CC-BY-4.0, © Microsoft"), "yara": ("software", "YARA", "BSD-3-Clause, © VirusTotal"),
    "capa": ("software", "capa", "Apache-2.0, © Mandiant"), "floss": ("software", "FLOSS", "Apache-2.0, © Mandiant"),
    "oletools": ("software", "oletools", "BSD-2-Clause, © Philippe Lagadec"),
    "sigma": ("detection", "Sigma rules", DRL), "sigma-specification": ("detection", "Sigma specification", "public domain"),
    "attack": ("detection", "MITRE ATT&CK", "MITRE's licence: royalty-free, with MITRE's copyright notice (© The MITRE Corporation)"),
    "d3fend": ("detection", "MITRE D3FEND", "MIT, © The MITRE Corporation"), "car": ("detection", "MITRE CAR", "Apache-2.0, © The MITRE Corporation"),
    "zeek": ("detection", "Zeek", "BSD-3-Clause, © the Regents of the University of California, LBNL and ICSI"),
    "zeek-docs": ("detection", "Zeek documentation", "CC-BY-4.0, © the Zeek Project"),
    "suricata": ("detection", "Suricata", "GPL-2.0-only, © the Open Information Security Foundation"),
    "wireshark": ("detection", "Wireshark", "GPL-2.0-or-later, © Gerald Combs and the Wireshark developers"),
    "splunk": ("detection", "Splunk Security Content", "Apache-2.0, © Splunk"),
    "plaso": ("tools", "Plaso", "Apache-2.0, © the Plaso authors"), "timesketch": ("tools", "Timesketch", "Apache-2.0, © Google"),
    "grr": ("tools", "GRR", "Apache-2.0, © Google"), "velociraptor": ("tools", "Velociraptor", "AGPL-3.0-only, © Rapid7 and the Velociraptor authors"),
    "osquery": ("tools", "osquery", "Apache-2.0 (dual-licensed with GPL-2.0), © osquery contributors"),
    "sleuthkit": ("tools", "The Sleuth Kit", "IBM Public License 1.0, CPL 1.0, GPL and others, © Brian Carrier and the TSK contributors"),
    "autopsy": ("tools", "Autopsy", "Apache-2.0, © Basis Technology and the Autopsy contributors"),
    "bulk_extractor": ("tools", "bulk_extractor", "MIT, © Simson Garfinkel"), "memprocfs": ("tools", "MemProcFS", "AGPL-3.0-only, © Ulf Frisk"),
    "lime": ("tools", "LiME", "GPL-2.0-only, © 504ENSICS Labs"), "avml": ("tools", "AVML", "MIT, © Microsoft"),
    "winpmem": ("tools", "WinPmem", "Apache-2.0, © Velocidex"),
}
# Source groups that are one facet beside their members.
LIBYAL = [n for n in GIT if n.startswith("lib") and n != "linux"]


class Writer:
    """The pages of the pack: each headed by its subject, source, release and area, so every passage of it says them."""

    def __init__(self, refs: dict):
        self.refs = refs
        self.pages: dict[str, Page] = {}

    def add(self, tool: str, rel: str, title: str, url: str, body: str, symbols=(), *, label: str = "", licence: str = "", group: str = "", area: str = "") -> None:
        area0, name, lic = SOURCES.get(group or tool, SOURCES.get(tool, ("os", tool, "")))
        area = area or area0
        label, licence = label or name, licence or lic
        title = " ".join(dev.clean_inline(title).split()) or Path(rel).stem
        body = body.strip()
        body = re.sub(r"\A#(?!#)[ \t]+[^\n]*\n*", "", body)
        if len(body) < 80 and not symbols:
            return
        if qa.has_level_one(body):
            body = qa.shift_headings(body, 1)
        version = self.refs.get(tool, {}).get("version", "")
        release = f"{label} {version}".strip()
        names = f"{title} ({release}, {AREAS[area]})"
        full = f"# {names}\n\n{body}\n\n---\n\nSource: {release}, {url} ({licence}).\n"
        stem = slug(re.sub(r"[.](mdx?|rst|html|adoc|asciidoc|xml|ya?ml)$", "", rel)).lower() or "index"
        path, n = f"{area}/{tool}/{stem}.md", 2
        while path in self.pages:
            path, n = f"{area}/{tool}/{stem}-{n}.md", n + 1
        self.pages[path] = Page(path, names, url, full, [sym(*s) for s in symbols])


def gh(repo: str, branch: str, sub: str = "") -> "callable":
    return lambda rel: f"https://github.com/{repo}/blob/{branch}/{sub}{rel}"


def yaml_load(text: str):
    import yaml
    return yaml.safe_load(text)


def yaml_all(text: str):
    import yaml
    return [d for d in yaml.safe_load_all(text) if isinstance(d, dict)]


def code(text: str, lang: str = "") -> str:
    text = text.rstrip("\n")
    fence = "````" if "```" in text else "```"
    return f"{fence}{lang}\n{text}\n{fence}"


def mapping_lines(d: dict, keys: list[str]) -> list[str]:
    out = []
    for k in keys:
        v = d.get(k)
        if v in (None, "", [], {}):
            continue
        out.append(f"- {k.replace('_', ' ').capitalize()}: " + (", ".join(str(x) for x in v) if isinstance(v, list) else str(v).strip()))
    return out


# -------------------------------------------------------------------------------------------------------- the sources

def md_dir(w: Writer, tool: str, root: Path, url, **kw) -> None:
    qa.md_source(w, tool, root, url, **kw)


def forensicswiki_source(w: Writer, raw: Path) -> None:
    root = raw / "forensicswiki" / "docs"
    for rel, f in qa.md_files(root):
        text = read(f)
        m = re.match(r"---\n(.*?)\n---\n", text, re.S)
        tags = re.findall(r"^\s+- (.+)$", m.group(1), re.M) if m else []
        body = qa.mdx_clean(text[m.end():] if m else text).strip()
        if re.search(r"(?i)^#?\s*(redirect|this page (has )?moved)", body[:80]):
            continue
        title = Path(rel).stem.replace("_", " ")
        if tags:
            body = "Tags: " + ", ".join(tags) + "\n\n" + body
        url = "https://forensics.wiki/" + re.sub(r"\.md$", "", rel).lower() + "/"
        w.add("forensicswiki", rel, title, url, body, [(title, "article", "forensicswiki")])


def artifact_source(w: Writer, raw: Path) -> None:
    root = raw / "artifacts" / "artifacts" / "data"
    for f in sorted(root.glob("*.y*ml")):
        for d in yaml_all(read(f)):
            name = d.get("name")
            if not name:
                continue
            lines = [str(d.get("doc", "")).strip(), "", *mapping_lines(d, ["supported_os", "aliases", "labels", "provides"]), ""]
            for s in d.get("sources") or []:
                att = s.get("attributes") or {}
                lines.append(f"## Source: {s.get('type')}" + (f" ({', '.join(map(str, s.get('supported_os')))})" if s.get("supported_os") else ""))
                for k, v in att.items():
                    if k == "key_value_pairs":
                        v = [f"{p.get('key')} → value {p.get('value')}" for p in v]
                    elif k == "args" or k == "cmd":
                        v = [v] if isinstance(v, str) else v
                    lines.append(f"- {k}:" + ("" if isinstance(v, (list, dict)) else f" `{v}`"))
                    if isinstance(v, list):
                        lines += [f"  - `{x}`" for x in v]
                    elif isinstance(v, dict):
                        lines += [f"  - {a}: `{b}`" for a, b in v.items()]
                lines.append("")
            if d.get("urls"):
                lines += ["## References", "", *[f"- {u}" for u in d["urls"]]]
            syms = [(name, "artifact", "forensicartifacts")] + [(a, "artifact", "forensicartifacts") for a in d.get("aliases") or []]
            w.add("artifacts", name, f"Artifact {name} ({f.stem})", f"https://github.com/ForensicArtifacts/artifacts/blob/main/artifacts/data/{f.name}", "\n".join(lines), syms)
    md_dir(w, "artifacts", raw / "artifacts" / "docs" / "sources", lambda r: "https://artifacts-kb.readthedocs.io/en/latest/sources/" + r.replace(".md", ".html"))
    adoc_dir(w, "artifacts", raw / "artifacts" / "docs", "https://github.com/ForensicArtifacts/artifacts/blob/main/docs/")


def adoc_dir(w: Writer, tool: str, root: Path, base: str, *, group: str = "", label: str = "") -> None:
    """AsciiDoc specifications (libyal's): each document as Markdown."""
    for f in sorted(root.glob("*.asciidoc")) + sorted(root.glob("*.adoc")):
        text = qa.adoc_text(read(f), f.parent, root)
        title = dev.first_heading(text, f.stem)
        text = re.sub(r"\[preface\]\n== License\n\n\.\.\.\.\n.*?\n\.\.\.\.\n", "", text, flags=re.S)
        w.add(tool, f.name, title, base + urllib.parse.quote(f.name), text, [(title, "format", tool)], group=group, label=label)


def libyal_source(w: Writer, raw: Path) -> None:
    adoc_dir(w, "dtformats", raw / "dtformats" / "documentation", "https://github.com/libyal/dtformats/blob/main/documentation/")
    for n in LIBYAL:
        adoc_dir(w, "libyal", raw / n / "documentation", f"https://github.com/libyal/{n}/blob/main/documentation/", group="libyal", label=n)


def strip_rfc(text: str) -> str:
    out, last = [], ""
    for ln in text.replace("\r", "").split("\n"):
        if re.match(r"^\S.*\[Page \d+\]\s*$", ln) or re.match(r"^RFC \d+\s{2,}.*\d{4}\s*$", ln) or ln == "\f":
            continue
        m = re.match(r"^(\d+(?:\.\d+)*)\.?\s{1,3}([A-Z][^\n]{2,80})$", ln)
        out.append(f"## {m.group(1)}. {m.group(2)}" if m and not ln.rstrip().endswith((".", ",")) else ln)
    return re.sub(r"\n{3,}", "\n\n", "\n".join(out))


def rfc_source(w: Writer, raw: Path) -> None:
    for n, title in RFCS.items():
        f = raw / "rfc" / f"rfc{n}.txt"
        if f.is_file():
            body = strip_rfc(read(f))
            # the RFC's own text is preformatted: a fence keeps its columns and tables
            w.add("rfc", f"rfc{n}", f"RFC {n}: {title}", f"https://www.rfc-editor.org/rfc/rfc{n}", body, [(f"RFC {n}", "rfc", "rfc"), (f"RFC{n}", "rfc", "rfc")])


def nist_source(w: Writer, raw: Path) -> None:
    for file, (number, url, title) in {**NIST, **NIJ}.items():
        f = raw / "nist" / file
        if f.is_file():
            nij = file.startswith("nij")
            w.add("nij" if nij else "nist", number, f"{number}: {title}" if nij else f"NIST {number}: {title}", url, qa.nist_markdown(qa.pdf_text(f)),
                  [(number, "publication", "methods")] + ([(number.replace("SP ", "SP"), "publication", "methods")] if not nij else []),
                  label=number)


def cisa_source(w: Writer, raw: Path) -> None:
    for name, url in CISA.items():
        f = raw / "cisa" / f"{name}.html"
        if f.is_file():
            text = dev.html_md(dev.main_html(read(f)))
            w.add("cisa", name, re.sub(r"-", " ", name).capitalize(), url, text)


def wikipedia_source(w: Writer, raw: Path) -> None:
    for f in sorted((raw / "wikipedia").glob("*.json")):
        a = json.loads(read(f))
        text = re.sub(r"^(={2,6})[ \t]*(.*?)[ \t]*\1[ \t]*$", lambda m: "#" * len(m.group(1)) + " " + m.group(2), a["text"], flags=re.M)
        text = re.split(r"^## (?:See also|References|External links|Further reading|Notes|Bibliography|Sources|Citations)\s*$", text, flags=re.M)[0]
        url = "https://en.wikipedia.org/w/index.php?" + urllib.parse.urlencode({"title": a["title"].replace(" ", "_"), "oldid": a["revision"]})
        w.add("wikipedia", f.stem, a["title"], url, text, [(a["title"], "article", "wikipedia")], label=f"Wikipedia, {a['date']}")


def sigma_source(w: Writer, raw: Path) -> None:
    root = raw / "sigma"
    for folder in ("rules", "rules-threat-hunting", "rules-emerging-threats", "rules-dfir", "rules-compliance"):
        for f in sorted((root / folder).rglob("*.yml")):
            text = read(f)
            try:
                d = yaml_load(text)
            except Exception:  # noqa: BLE001 (a rule that does not parse)
                continue
            if not isinstance(d, dict) or not d.get("title") or d.get("status") == "unsupported":
                continue
            rel = f.relative_to(root).as_posix()
            ls = d.get("logsource") or {}
            tags = [str(t) for t in d.get("tags") or []]
            lines = [str(d.get("description", "")).strip(), "",
                     *mapping_lines(d, ["status", "level", "author", "date", "modified"]),
                     "- Log source: " + ", ".join(f"{k}={v}" for k, v in ls.items()),
                     *mapping_lines({"tags": tags, "falsepositives": d.get("falsepositives"), "references": d.get("references")}, ["tags", "falsepositives", "references"]),
                     "", "## The rule", "", code(text, "yaml")]
            syms = [(d["title"], "rule", "sigma")] + ([(str(d["id"]), "rule", "sigma")] if d.get("id") else []) + \
                   [(t, "tag", "sigma") for t in tags if re.match(r"attack\.t\d", t)]
            w.add("sigma", rel, d["title"], f"https://github.com/SigmaHQ/sigma/blob/master/{rel}", "\n".join(lines), syms,
                  licence=f"Detection Rule License 1.1, rule by {d.get('author', 'the Sigma project')}")
    md_dir(w, "sigma", root / "documentation", gh("SigmaHQ/sigma", "master", "documentation/"))
    for f in (raw / "sigma-specification").rglob("*.md"):
        if ".github" in f.parts or f.name in ("README.md", "LICENSE.md", "CONTRIBUTING.md"):
            continue
        rel = f.relative_to(raw / "sigma-specification").as_posix()
        text = qa.mdx_clean(read(f))
        w.add("sigma-specification", rel, dev.first_heading(text, f.stem), f"https://github.com/SigmaHQ/sigma-specification/blob/main/{rel}", text)


def velociraptor_source(w: Writer, raw: Path) -> None:
    root = raw / "velociraptor" / "artifacts" / "definitions"
    for f in sorted(root.rglob("*.yaml")):
        try:
            d = yaml_load(read(f))
        except Exception:  # noqa: BLE001
            continue
        if not isinstance(d, dict) or not d.get("name"):
            continue
        lines = [str(d.get("description", "")).strip(), "", *mapping_lines(d, ["type", "author"])]
        if d.get("reference"):
            lines += ["", "## References", "", *[f"- {u}" for u in d["reference"]]]
        if d.get("parameters"):
            lines += ["", "## Parameters", ""] + [f"- `{p.get('name')}` (default `{str(p.get('default', ''))[:120]}`): {str(p.get('description', '')).strip()}" for p in d["parameters"]]
        for i, src in enumerate(d.get("sources") or []):
            q = src.get("query")
            if q:
                lines += ["", f"## Source {src.get('name', i + 1)}", "", code(q[:3500], "sql")]
        rel = f.relative_to(root).as_posix()
        w.add("velociraptor", rel, f"Velociraptor artifact {d['name']}", f"https://github.com/Velocidex/velociraptor/blob/master/artifacts/definitions/{rel}",
              "\n".join(lines), [(d["name"], "artifact", "velociraptor")])


def car_source(w: Writer, raw: Path) -> None:
    root = raw / "car" / "analytics"
    for f in sorted(root.glob("*.yaml")):
        d = yaml_load(read(f))
        if not isinstance(d, dict) or not d.get("id"):
            continue
        lines = [str(d.get("description", "")).strip(), "",
                 *mapping_lines(d, ["information_domain", "platforms", "subtypes", "analytic_types", "data_model_references"])]
        for c in d.get("coverage") or []:
            lines.append(f"- Covers ATT&CK {c.get('technique')} {', '.join(c.get('subtechniques') or [])} ({c.get('coverage')})")
        for imp in d.get("implementations") or []:
            lines += ["", f"## Implementation: {imp.get('type')}" + (f" ({imp.get('data_model')})" if imp.get("data_model") else ""), "",
                      str(imp.get("description", "")).strip(), code(str(imp.get("code", "")), "")]
        w.add("car", f.name, f"{d['id']}: {d.get('title')}", f"https://car.mitre.org/analytics/{d['id']}/", "\n".join(lines),
              [(d["id"], "analytic", "car")])
    md_dir(w, "car", raw / "car" / "data_model", gh("mitre-attack/car", "master", "data_model/"))


def osquery_source(w: Writer, raw: Path) -> None:
    for f in sorted((raw / "osquery" / "specs").rglob("*.table")):
        text = read(f)
        name = re.search(r'table_name\("([^"]+)"\)', text)
        if not name:
            continue
        desc = re.search(r'description\(\s*((?:"(?:[^"\\]|\\.)*"\s*)+)\)', text)
        description = "".join(re.findall(r'"((?:[^"\\]|\\.)*)"', desc.group(1))) if desc else ""
        cols = re.findall(r'Column\("([^"]+)",\s*([A-Z_]+),\s*"((?:[^"\\]|\\.)*)"', text)
        platform = f.parent.name if f.parent.name != "specs" else "all"
        lines = [description, "", f"Platform: {platform}", "", "| Column | Type | Description |", "|---|---|---|",
                 *[f"| {c} | {t} | {d} |" for c, t, d in cols]]
        w.add("osquery", f"{platform}/{name.group(1)}", f"osquery table {name.group(1)}", f"https://osquery.io/schema/#{name.group(1)}", "\n".join(lines),
              [(name.group(1), "table", "osquery")])
    md_dir(w, "osquery", raw / "osquery" / "docs" / "wiki", lambda r: "https://osquery.readthedocs.io/en/latest/" + r.replace(".md", "/"))


def ossem_source(w: Writer, raw: Path) -> None:
    md_dir(w, "ossem", raw / "ossem" / "docs" / "cdm", gh("OTRF/OSSEM", "master", "docs/cdm/"))
    root = raw / "ossem-dd"
    keep = ("windows/etw-providers/Microsoft-Windows-Security-Auditing/", "windows/etw-providers/Microsoft-Windows-TaskScheduler/", "windows/etw-providers/Microsoft-Windows-WMI-Activity/",
            "windows/etw-providers/Microsoft-Windows-TerminalServices", "windows/etw-providers/Microsoft-Windows-PowerShell/", "windows/etw-providers/Microsoft-Windows-Bits-Client/",
            "windows/etw-providers/Microsoft-Windows-Windows Defender/", "windows/etw-providers/Microsoft-Windows-WinRM/", "windows/sysmon/", "windows/powershell/",
            "linux/", "macos/", "aws/", "azure/", "freebsd/")
    for f in sorted(root.rglob("*.yml")):
        if not f.relative_to(root).as_posix().startswith(keep):
            continue
        try:
            d = yaml_load(read(f))
        except Exception:  # noqa: BLE001
            continue
        if not isinstance(d, dict) or not (d.get("title") or d.get("name")):
            continue
        rel = f.relative_to(root).as_posix()
        text = read(f)
        title = d.get("title") or d.get("name")
        ident = d.get("event_id") or d.get("id") or ""
        lines = [str(d.get("description", "")).strip(), "", *mapping_lines(d, ["event_id", "event_version", "channel", "provider", "level", "log_source", "event_type"]), "",
                 "## Definition", "", code(text[:6000], "yaml")]
        syms = [(str(title), "event", "ossem")] + ([(f"Event {ident}", "event", "ossem"), (str(ident), "event", "ossem")] if ident else [])
        w.add("ossem-dd", rel, (f"{rel.split('/')[0].capitalize()} {title}" if str(title).startswith("Event ID") else f"{rel.split('/')[0].capitalize()} event {ident} {title}").replace("  ", " "), f"https://github.com/OTRF/OSSEM-DD/blob/main/{rel}", "\n".join(lines), syms)


def enablewinlog_source(w: Writer, raw: Path) -> None:
    root = raw / "enablewinlog"
    for name in ("README.md", "ConfiguringSecurityLogAuditPolicies.md"):
        if (root / name).is_file():
            text = qa.mdx_clean(read(root / name))
            w.add("enablewinlog", name, f"Enabling Windows event logs: {name.removesuffix('.md')}", f"https://github.com/Yamato-Security/EnableWindowsLogSettings/blob/main/{name}", text)
    bat = root / "YamatoSecurityConfigureWinEventLogs.bat"
    if bat.is_file():
        w.add("enablewinlog", "configure-bat", "Script: configure Windows event logs (auditpol, wevtutil, command-line auditing)",
              "https://github.com/Yamato-Security/EnableWindowsLogSettings/blob/main/YamatoSecurityConfigureWinEventLogs.bat",
              "This batch file sets the audit policies and log sizes Yamato Security recommends for detection; read it as a list of what to enable.\n\n" + code(read(bat)[:16000], "bat"))


def ntc_source(w: Writer, raw: Path) -> None:
    root = raw / "ntc-templates" / "ntc_templates" / "templates"
    index = root / "index"
    if not index.is_file():
        return
    by: dict[str, list[tuple[str, str]]] = {}
    for ln in read(index).split("\n"):
        if ln.startswith("#") or not ln.strip() or ln.startswith("Template,"):
            continue
        parts = [p.strip() for p in ln.split(",", 3)]
        if len(parts) == 4:
            by.setdefault(parts[2], []).append((parts[0], parts[3]))
    for platform, items in sorted(by.items()):
        lines = [f"The `{platform}` TextFSM templates of ntc-templates parse the output of these commands (an abbreviation in `[[ ]]` may be cut short). Each lists the fields the "
                 "parsed output has, so it also tells which information the command shows.", ""]
        for template, command in items:
            f = root / template
            fields = re.findall(r"^Value\s+(?:[A-Za-z,]+\s+)?(\w+)\s", read(f), re.M) if f.is_file() else []
            cmd = re.sub(r"\[\[(\w+)\]\]", r"\1", command)
            cmd = re.sub(r"\(\\s\+([\w|]+)\)\??", r" \1", cmd)
            cmd = re.sub(r"\\s\*\$|\$$", "", cmd).replace("\\s+", " ").replace("\\S+", "X").replace("(\\S+)", "X").replace("\\d+", "N")
            cmd = re.sub(r"\((?:[^()]*)\)\?", "", cmd).replace("  ", " ").strip()
            lines.append(f"## {cmd}\n\nFields: {', '.join(fields)}\n")
        w.add("ntc-templates", platform, f"Show commands of {platform.replace('_', ' ')}: what they show", "https://github.com/networktocode/ntc-templates/tree/master/ntc_templates/templates",
              "\n".join(lines), [(platform, "platform", "ntc-templates")])


def redfish_source(w: Writer, raw: Path) -> None:
    root = raw / "redfish" / "json-schema"
    for base in ("LogEntry", "LogService", "EventService", "Event"):
        files = sorted(root.glob(f"{base}.v*.json"), key=lambda f: tuple(int(x) for x in re.findall(r"\d+", f.name)))
        if not files:
            continue
        d = json.loads(read(files[-1]))
        defs = d.get("definitions", {})
        top = defs.get(base, {})
        lines = [str(top.get("description", "")).strip(), "", f"Schema version: {files[-1].stem.split('.', 1)[1]}", ""]
        for name, spec in defs.items():
            if not isinstance(spec, dict):
                continue
            props = spec.get("properties") or {}
            if props:
                lines += [f"## {name}", "", str(spec.get("description", "")).strip(), ""]
                lines += [f"- `{k}`: {str(v.get('longDescription') or v.get('description', '')).strip()}" for k, v in props.items()
                          if isinstance(v, dict) and not k.startswith("@") and k not in ("Oem", "Actions", "Links")]
                lines.append("")
            elif spec.get("enum"):
                descs = spec.get("enumDescriptions", {})
                lines += [f"## {name} values", ""] + [f"- `{e}`: {descs.get(e, '')}" for e in spec["enum"]] + [""]
        w.add("redfish", base, f"Redfish {base} schema (iLO, iDRAC and other BMCs' logs)", f"https://redfish.dmtf.org/schemas/v1/{files[-1].name}", "\n".join(lines),
              [(f"Redfish {base}", "schema", "redfish")])


def python_dict(src: str, var: str) -> dict:
    """The module-level dict assigned to var, only the entries whose values are literals."""
    import ast
    for node in ast.parse(src).body:
        if isinstance(node, ast.Assign) and any(isinstance(t, ast.Name) and t.id == var for t in node.targets) and isinstance(node.value, ast.Dict):
            out = {}
            for k, v in zip(node.value.keys, node.value.values):
                try:
                    key = ast.literal_eval(k)
                except Exception:  # noqa: BLE001
                    continue
                if isinstance(v, ast.Dict):
                    entry = {}
                    for kk, vv in zip(v.keys, v.values):
                        try:
                            entry[ast.literal_eval(kk)] = ast.literal_eval(vv)
                        except Exception:  # noqa: BLE001
                            continue
                    out[key] = entry
            return out
    return {}


def leapp_source(w: Writer, raw: Path, tool: str, repo: str, device: str) -> None:
    root = raw / tool / "scripts" / "artifacts"
    for f in sorted(root.glob("*.py")):
        text = read(f)
        try:
            entries = python_dict(text, "__artifacts_v2__") or python_dict(text, "__artifacts__")
        except SyntaxError:
            continue
        if not entries:
            continue
        sql = [s.strip() for s in re.findall(r'"""\s*(select\b.*?)"""', text, re.S | re.I)][:3]
        lines = []
        for key, e in entries.items():
            paths = e.get("paths") or ()
            paths = [paths] if isinstance(paths, str) else list(paths)
            lines += [f"## {e.get('name', key)}", "", str(e.get("description", "")).strip(), "", f"- Category: {e.get('category', '')}",
                      "- Looks at: " + ", ".join(f"`{p}`" for p in paths), ""]
            if e.get("notes"):
                lines += [str(e["notes"])[:1500], ""]
        for q in sql:
            lines += ["## A query this module runs", "", code(q[:1800], "sql"), ""]
        names = [str(e.get("name", k)) for k, e in entries.items()]
        w.add(tool, f.stem, f"{device} artifact: {', '.join(names)[:100]}", f"https://github.com/{repo}/blob/main/scripts/artifacts/{f.name}", "\n".join(lines),
              [(n, "artifact", tool) for n in names])


def mac_apt_source(w: Writer, raw: Path) -> None:
    root = raw / "mac_apt" / "plugins"
    for f in sorted(root.glob("*.py")):
        text = read(f)
        name = re.search(r'^__Plugin_Friendly_Name\s*=\s*"([^"]+)"', text, re.M)
        desc = re.search(r'^__Plugin_Description\s*=\s*"([^"]+)"', text, re.M)
        short = re.search(r'^__Plugin_Name\s*=\s*"([^"]+)"', text, re.M)
        doc = re.match(r"\s*(?:'''|\"\"\")(.*?)(?:'''|\"\"\")", text, re.S)
        if not name or not desc:
            continue
        header = re.sub(r"(?s)^.*?MIT License\.\s*", "", doc.group(1)) if doc else ""
        lines = [desc.group(1), "", header.strip(), "", f"Plugin name (for -p): {short.group(1) if short else f.stem}"]
        w.add("mac_apt", f.stem, f"macOS artifact: {name.group(1)}", f"https://github.com/ydkhatri/mac_apt/blob/master/plugins/{f.name}", "\n".join(lines), [(name.group(1), "artifact", "mac_apt")])


def splunk_source(w: Writer, raw: Path) -> None:
    root = raw / "splunk" / "data_sources"
    for f in sorted(root.glob("*.yml")):
        d = yaml_load(read(f))
        if not isinstance(d, dict) or not d.get("name"):
            continue
        lines = [str(d.get("description", "")).strip(), "", *mapping_lines(d, ["source", "sourcetype", "mitre_components", "fields"])]
        if d.get("example_log"):
            lines += ["", "## Example log", "", code(str(d["example_log"])[:2500])]
        w.add("splunk", f.name, f"Log source: {d['name']}", f"https://github.com/splunk/security_content/blob/develop/data_sources/{f.name}", "\n".join(lines), [(d["name"], "log-source", "splunk")])


def proto_source(w: Writer, raw: Path) -> None:
    root = raw / "googleapis" / "google" / "cloud" / "audit"
    for f in sorted(root.glob("*.proto")):
        w.add("googleapis", f.stem, f"Google Cloud audit log messages: {f.name}", f"https://github.com/googleapis/googleapis/blob/master/google/cloud/audit/{f.name}",
              "Cloud Audit Logs (Admin Activity, Data Access, System Event, Policy Denied) write these messages; the comments describe each field.\n\n" + code(read(f)[:60000], "protobuf"),
              [("AuditLog", "message", "googleapis")] if f.stem == "audit_log" else [])


# ----------------------------------------------------------------------------------- markup of other formats as Markdown

def xml_md(text: str) -> str:
    """nginx's, Apache httpd's and DocBook's XML as Markdown: the structure that matters (sections, directives, lists,
    examples, inline code) kept, every other tag gone."""
    import html as _html
    text = re.sub(r"<\?xml[^>]*\?>|<!DOCTYPE[^>]*(?:\[.*?\])?>|<!--.*?-->|<xi:include[^>]*/>", "", text, flags=re.S)
    text = re.sub(r"<!ENTITY[^>]*>", "", text)
    # blocks first
    text = re.sub(r"<(?:example|programlisting|screen|highlight)\b[^>]*>(.*?)</(?:example|programlisting|screen|highlight)>",
                  lambda m: "\n\n```\n" + re.sub(r"</?[a-z][^>]*>", "", m.group(1)).strip("\n") + "\n```\n\n", text, flags=re.S)
    text = re.sub(r'<directive\s+name="([^"]+)"[^>]*>', r"\n\n### \1\n\n", text)
    text = re.sub(r"<(?:syntax)[^>]*>(.*?)</syntax>", lambda m: "\nSyntax: `" + " ".join(re.sub(r"<[^>]+>", "", m.group(1)).split()) + "`\n", text, flags=re.S)
    text = re.sub(r"<default>(.*?)</default>", lambda m: "\nDefault: `" + " ".join(re.sub(r"<[^>]+>", "", m.group(1)).split()) + "`\n", text, flags=re.S)
    text = re.sub(r"<context>(.*?)</context>", lambda m: "\nContext: `" + " ".join(re.sub(r"<[^>]+>", "", m.group(1)).split()) + "`\n", text, flags=re.S)
    text = re.sub(r"<directivesynopsis[^>]*>\s*<name>(.*?)</name>", r"\n\n### \1\n\n", text)
    text = re.sub(r"<section\b[^>]*\bname=\"([^\"]+)\"[^>]*>", r"\n\n## \1\n\n", text)
    text = re.sub(r"<(?:refsect1|section)\b[^>]*>\s*<title>(.*?)</title>", r"\n\n## \1\n\n", text, flags=re.S)
    text = re.sub(r"<(?:refsect2|section)\b[^>]*>\s*<title>(.*?)</title>", r"\n\n### \1\n\n", text, flags=re.S)
    text = re.sub(r"<refpurpose>(.*?)</refpurpose>", r"\n\n\1\n\n", text, flags=re.S)
    text = re.sub(r"<term>(.*?)</term>", lambda m: "\n- **" + " ".join(re.sub(r"<[^>]+>", "", m.group(1)).split()) + "**: ", text, flags=re.S)
    text = re.sub(r"<listitem[^>]*>|<li>", "\n- ", text)
    text = re.sub(r"<citerefentry><refentrytitle>(.*?)</refentrytitle><manvolnum>(.*?)</manvolnum></citerefentry>", r"\1(\2)", text)
    text = re.sub(r"</?(?:option|command|filename|varname|literal|value|var|code|constant|envar|replaceable|parameter|userinput|function|emphasis|em|strong|glossterm|systemitem|directive-ref|modulelink|directive_ref)\b[^>]*>", "`", text)
    text = re.sub(r"</?(?:para|p|title|description|usage|summary|note|warning|tip|seealso|refsect\d?|section|variablelist|varlistentry|itemizedlist|orderedlist|list|table|row|entry|tbody|thead|tgroup|refentry|refnamediv|refmeta)\b[^>]*>", "\n", text)
    text = re.sub(r"<[^>]+>", "", text)
    text = _html.unescape(re.sub(r"&(?!amp;|lt;|gt;|quot;|#)\w+;", "", text))
    text = re.sub(r"`\s*`", "", text)
    text = re.sub(r"[ \t]+\n", "\n", text)
    return re.sub(r"\n{3,}", "\n\n", text).strip()


def xml_files(w: Writer, tool: str, files: list[Path], url, title_of=None) -> None:
    for f in files:
        if not f.is_file():
            continue
        body = xml_md(read(f))
        title = (title_of(f, read(f)) if title_of else None) or f.stem
        w.add(tool, f.name, title, url(f), body, [(title, "documentation", tool)])


def man_text(text: str) -> str:
    """A troff man page (man macros) as Markdown: headings, paragraphs, option lists and literal blocks; escapes and fonts gone."""
    out, literal = [], False
    for ln in text.split("\n"):
        if ln.startswith((".\\\"", "'\\\"", ".TH", ".ie", ".el", ".if", ".de", "..", ".nr", ".ds", ".so", ".UC", ".AT", ".PD", ".ad", ".hy", ".na", ".ft", ".ll", ".in", ".ne", ".sp", ".bp", ".IX")):
            if ln.startswith(".sp"):
                out.append("")
            continue
        m = re.match(r"^\.(SH|SS)\s+(.*)$", ln)
        if m:
            out += ["", ("## " if m.group(1) == "SH" else "### ") + m.group(2).strip().strip('"'), ""]
            continue
        if re.match(r"^\.(nf|EX)\b", ln):
            literal = True
            out.append("```")
            continue
        if re.match(r"^\.(fi|EE)\b", ln):
            literal = False
            out.append("```")
            continue
        if re.match(r"^\.(PP|P|LP|TP|IP|HP|RS|RE|br)\b", ln):
            out.append("")
            continue
        m = re.match(r"^\.(B|I|BR|RB|BI|IB|IR|RI|SM|SB)\s+(.*)$", ln)
        if m:
            ln = m.group(2).replace('"', "")
            ln = f"`{ln.strip()}`" if m.group(1) in ("B", "BR", "BI", "SB") else ln
        elif ln.startswith("."):
            continue
        ln = re.sub(r"\\f[BIRP]|\\f\(\w\w|\\fB|\\fI|\\fR|\\fP", "", ln)
        ln = re.sub(r"\\\((?:em|en)", "-", ln).replace("\\-", "-").replace("\\e", "\\").replace("\\ ", " ").replace("\\&", "").replace("\\(aq", "'").replace("\\(dq", '"').replace("\\|", "")
        out.append(ln)
    if literal:
        out.append("```")
    return re.sub(r"\n{3,}", "\n\n", "\n".join(out)).strip()


def man_dir(w: Writer, tool: str, root: Path, url, pattern: str = "*.[0-9]*") -> None:
    for f in sorted(root.glob(pattern)):
        if f.is_file() and re.search(r"\.\d\w*$", f.name):
            body = man_text(read(f))
            title = f"{f.stem}({f.suffix[1:]})"
            w.add(tool, f.name, f"Manual page {title}", url(f.name), body, [(title, "man-page", tool), (f.stem, "command", tool)])


def doxygen_text(text: str) -> str:
    """Doxygen's .dox pages (Autopsy's help) as Markdown."""
    text = re.sub(r"^\s*/\*!?|\*/\s*$", "", text, flags=re.M)
    text = re.sub(r"^[ \t]*\\(page|mainpage)\s+\S+\s*(.*)$", r"# \2", text, flags=re.M)
    text = re.sub(r"^[ \t]*\\(section|subsection|subsubsection)\s+\S+\s*(.*)$", lambda m: ("##" if m.group(1) == "section" else "###") + " " + m.group(2), text, flags=re.M)
    text = re.sub(r"\\(?:ref|subpage)\s+(\S+)(?:\s+\"([^\"]+)\")?", lambda m: m.group(2) or m.group(1), text)
    text = re.sub(r"^[ \t]*\\(?:image|anchor|tableofcontents)\b.*$", "", text, flags=re.M)
    text = re.sub(r"\\(?:code|verbatim)\b.*", "```", text)
    text = re.sub(r"\\(?:endcode|endverbatim)\b", "```", text)
    text = re.sub(r"</?(?:b|i|tt|em|br|p|ul|ol|li|table|tr|td|th|a|div|span)\b[^>]*>", lambda m: "- " if m.group(0).startswith("<li") else "", text)
    return re.sub(r"\n{3,}", "\n\n", text).strip()


def texinfo_text(text: str) -> str:
    """OpenOCD's Texinfo manual as Markdown: chapters, deffn entries, examples and inline code."""
    text = re.sub(r"@c(?:omment)?\b.*", "", text)
    text = re.sub(r"^@(?:chapter|unnumbered|appendix)\s+(.*)$", r"\n## \1\n", text, flags=re.M)
    text = re.sub(r"^@(?:section|unnumberedsec|appendixsec)\s+(.*)$", r"\n### \1\n", text, flags=re.M)
    text = re.sub(r"^@(?:subsection|subsubsection)\s+(.*)$", r"\n#### \1\n", text, flags=re.M)
    text = re.sub(r"^@deffnx?\s+(?:\{[^}]*\}|\S+)\s+(.*)$", lambda m: "\n**" + re.sub(r"@\w+\{([^}]*)\}", r"\1", m.group(1)) + "**\n", text, flags=re.M)
    text = re.sub(r"^@(?:example|smallexample|verbatim|display)\b.*$", "```", text, flags=re.M)
    text = re.sub(r"^@end (?:example|smallexample|verbatim|display)\b.*$", "```", text, flags=re.M)
    text = re.sub(r"@(?:command|option|code|file|var|samp|dfn|env|emph|b|i|t|cite|uref|url)\{([^{}]*)\}", r"`\1`", text)
    text = re.sub(r"@(?:xref|pxref|ref)\{([^{}]*)\}", r"\1", text)
    text = re.sub(r"^@item\s+(.*)$", r"- \1", text, flags=re.M)
    text = re.sub(r"^@(?:node|menu|end|setfilename|settitle|include|ifset|ifclear|ifinfo|iftex|ifhtml|cindex|findex|vindex|anchor|page|need|noindent|itemize|enumerate|table|multitable|tab|bye|dircategory|direntry|set|clear|c)\b.*$", "", text, flags=re.M)
    text = re.sub(r"@@", "@", text).replace("@{", "{").replace("@}", "}")
    text = re.sub(r"@[a-z]+\{([^{}]*)\}", r"\1", text)
    return re.sub(r"\n{3,}", "\n\n", text).strip()


def csv_page(w: Writer, tool: str, f: Path, title: str, url: str, intro: str) -> None:
    import csv
    if not f.is_file():
        return
    rows = list(csv.reader(read(f).split("\n")))
    rows = [r for r in rows if r]
    if len(rows) < 2:
        return
    lines = [intro, "", "| " + " | ".join(rows[0]) + " |", "|" + "---|" * len(rows[0])]
    lines += ["| " + " | ".join(c.replace("|", "/") for c in r) + " |" for r in rows[1:]]
    w.add(tool, f.stem, title, url, "\n".join(lines), [])


def audit_source(w: Writer, raw: Path) -> None:
    root = raw / "audit-docs" / "specs"
    csv_page(w, "audit", root / "messages" / "message-dictionary.csv", "Linux Audit record types (the type= of each audit.log line)",
             "https://github.com/linux-audit/audit-documentation/blob/main/specs/messages/message-dictionary.csv",
             "Each line of /var/log/audit/audit.log starts with type=NAME. This dictionary lists every record type, what it records and its number.")
    csv_page(w, "audit", root / "fields" / "field-dictionary.csv", "Linux Audit record fields (what each key=value of an audit.log line is)",
             "https://github.com/linux-audit/audit-documentation/blob/main/specs/fields/field-dictionary.csv",
             "The key=value pairs of audit records: this dictionary gives each field's meaning and the record types it appears in.")
    man_dir(w, "audit", raw / "audit-userspace" / "docs", lambda n: f"https://github.com/linux-audit/audit-userspace/blob/master/docs/{n}")


SYSTEMD_PAGES = ("journalctl", "journald.conf", "systemd-journald.service", "systemd.journal-fields", "systemd-coredump", "coredump.conf", "coredumpctl",
                 "loginctl", "timedatectl", "systemd-timesyncd.service", "systemd.time", "systemd-cat", "systemd-journal-remote", "systemd-journal-upload",
                 "systemd-pstore.service", "sd_journal_open", "journal-remote.conf", "systemd-run", "systemctl", "systemd.unit", "systemd.timer", "systemd.service", "last", "systemd-analyze")


def systemd_source(w: Writer, raw: Path) -> None:
    root = raw / "systemd" / "man"
    xml_files(w, "systemd", [root / f"{n}.xml" for n in SYSTEMD_PAGES], lambda f: f"https://www.freedesktop.org/software/systemd/man/latest/{f.stem}.html",
              lambda f, t: (re.search(r"<refentrytitle>(.*?)</refentrytitle>\s*<manvolnum>(.*?)</manvolnum>", t) or [None, f.stem, ""])[1] + " (systemd manual)")


def webserver_source(w: Writer, raw: Path) -> None:
    root = raw / "nginx" / "xml" / "en" / "docs" / "http"
    xml_files(w, "nginx", [root / "ngx_http_log_module.xml", root / "ngx_http_core_module.xml", root / "ngx_http_realip_module.xml"],
              lambda f: f"https://nginx.org/en/docs/http/{f.stem}.html", lambda f, t: (re.search(r'<module name="([^"]+)"', t) or [None, f.stem])[1])
    man = raw / "httpd" / "docs" / "manual"
    xml_files(w, "httpd", [man / "logs.xml", man / "mod" / "mod_log_config.xml", man / "mod" / "mod_log_forensic.xml", man / "mod" / "mod_log_debug.xml"],
              lambda f: f"https://httpd.apache.org/docs/current/{'mod/' if f.parent.name == 'mod' else ''}{f.stem}.html",
              lambda f, t: (re.search(r"<title>(.*?)</title>", t, re.S) or [None, f.stem])[1].strip())


def zeek_log_source(w: Writer, raw: Path) -> None:
    root = raw / "zeek" / "scripts" / "base"
    for f in sorted(root.rglob("*.zeek")):
        text = read(f)
        m = re.search(r'\$path="([^"]+)"', text)
        info = re.search(r"type Info:\s*record\s*\{(.*?)\n\t\};", text, re.S)
        if not m or not info:
            continue
        fields, comment = [], []
        for ln in info.group(1).split("\n"):
            s = ln.strip()
            if s.startswith("##"):
                comment.append(s.lstrip("#").strip("< ").rstrip())
            elif re.match(r"^\w+:\s+\S+", s):
                name, rest = s.split(":", 1)
                trailing = rest.split("##<", 1)[1].strip() if "##<" in rest else ""
                fields.append((name, rest.split("&")[0].split("##<")[0].strip().rstrip(";"), "&optional" in rest, "\n".join(comment).strip() or trailing))
                comment = []
            elif not s:
                comment = comment if comment and comment[-1] == "" else comment + [""]
        rel = f.relative_to(root).as_posix()
        lines = [f"Zeek writes `{m.group(1)}.log` (one line per record). Fields marked optional are `-` when unset. A field of type `conn_id` is written as four columns: "
                 "`id.orig_h`, `id.orig_p`, `id.resp_h`, `id.resp_p` (originator and responder address and port).", ""]
        for name, typ, opt, doc in fields:
            lines += [f"### {name}", "", f"Type: {typ}" + (" (optional)" if opt else ""), "", doc, ""]
        w.add("zeek", rel, f"Zeek {m.group(1)}.log fields", f"https://github.com/zeek/zeek/blob/master/scripts/base/{rel}", "\n".join(lines),
              [(f"{m.group(1)}.log", "log", "zeek")])


def attack_source(w: Writer, raw: Path) -> None:
    for domain in ("enterprise", "mobile", "ics"):
        f = raw / "attack" / f"{domain}.json"
        if not f.is_file():
            continue
        objs = json.loads(read(f)).get("objects", [])
        by_id = {o["id"]: o for o in objs if "id" in o}
        version = next((o.get("x_mitre_version") for o in objs if o.get("type") == "x-mitre-collection"), "")
        w.refs.setdefault("attack", {"version": version})
        related: dict[str, list[str]] = {}
        for o in objs:
            if o.get("type") == "relationship" and not o.get("revoked") and not o.get("x_mitre_deprecated"):
                related.setdefault(o["source_ref"], []).append(o["target_ref"])
                related.setdefault(o["target_ref"], []).append(o["source_ref"])

        def ident(o: dict) -> str:
            return next((r.get("external_id", "") for r in o.get("external_references", []) if r.get("source_name", "").startswith("mitre-")), "")

        def url(o: dict) -> str:
            return next((r.get("url", "") for r in o.get("external_references", []) if r.get("source_name", "").startswith("mitre-")), "https://attack.mitre.org/")

        def clean(t: str) -> str:
            t = re.sub(r"\(Citation:[^)]*\)", "", t or "")
            return re.sub(r"<code>(.*?)</code>", r"`\1`", t)

        for o in objs:
            t = o.get("type")
            if o.get("revoked") or o.get("x_mitre_deprecated") or t not in ("attack-pattern", "x-mitre-tactic", "x-mitre-data-source", "intrusion-set", "malware", "tool", "course-of-action", "x-mitre-data-component"):
                continue
            i = ident(o)
            name = o.get("name", "")
            kind = {"attack-pattern": "technique", "x-mitre-tactic": "tactic", "x-mitre-data-source": "data source", "intrusion-set": "group", "malware": "software",
                    "tool": "software", "course-of-action": "mitigation", "x-mitre-data-component": "data component"}[t]
            lines = [clean(o.get("description", "")), ""]
            if t == "attack-pattern":
                lines += mapping_lines({"tactics": [p["phase_name"] for p in o.get("kill_chain_phases", [])], "platforms": o.get("x_mitre_platforms"),
                                        "data sources": o.get("x_mitre_data_sources"), "permissions required": o.get("x_mitre_permissions_required")},
                                       ["tactics", "platforms", "data sources", "permissions required"])
                if o.get("x_mitre_detection"):
                    lines += ["", "## Detection", "", clean(o["x_mitre_detection"])]
            if t in ("x-mitre-data-source",):
                lines += mapping_lines(o, ["x_mitre_platforms", "x_mitre_collection_layers"])
            rel = []
            for rid in dict.fromkeys(related.get(o["id"], [])):
                r = by_id.get(rid)
                if r and r.get("type") in ("attack-pattern", "course-of-action", "intrusion-set", "malware", "tool", "x-mitre-data-component") and not r.get("revoked"):
                    rel.append(f"{ident(r)} {r.get('name')}")
            if rel:
                lines += ["", "## Related", "", *[f"- {x}" for x in sorted(rel)[:60]]]
            symbols = [(i, kind, "attack")] if i else []
            symbols.append((name, kind, "attack"))
            w.add("attack", f"{domain}/{kind.replace(' ', '-')}/{i or name}", f"ATT&CK {i} {name} ({kind}, {domain})".replace("  ", " "), url(o), "\n".join(lines), symbols,
                  label=f"MITRE ATT&CK {domain} {version}")


def d3fend_source(w: Writer, raw: Path) -> None:
    f = raw / "attack" / "d3fend.json"
    if not f.is_file():
        return
    data = json.loads(read(f))
    graph = data.get("@graph", [])
    by_id = {n.get("@id"): n for n in graph}

    def label(x) -> str:
        n = by_id.get(x if isinstance(x, str) else x.get("@id"))
        got = (n or {}).get("rdfs:label") or str(x)
        return str(got[0] if isinstance(got, list) and got else got.get("@value", "") if isinstance(got, dict) else got)

    for n in graph:
        name, definition = n.get("rdfs:label"), n.get("d3f:definition")
        ident = n.get("d3f:d3fend-id")
        if not name or not definition or not isinstance(name, str) or not ident:
            continue  # the defensive techniques only; the ontology's other classes (artifacts, SPARTA, weaknesses) are not pages
        sub = n.get("rdfs:subClassOf")
        parents = [label(s) for s in (sub if isinstance(sub, list) else [sub]) if s and (isinstance(s, str) or "@id" in s)]
        lines = [str(definition).strip(), ""]
        if parents:
            lines.append("- Kind of: " + ", ".join(sorted(set(parents))))
        if n.get("d3f:kb-article"):
            lines += ["", str(n["d3f:kb-article"]).strip()[:6000]]
        w.add("d3fend", ident or name, f"D3FEND {ident + ' ' if ident else ''}{name}", f"https://d3fend.mitre.org/technique/d3f:{n.get('@id', '').split(':')[-1]}/" if ident else "https://d3fend.mitre.org/",
              "\n".join(lines), [(name, "defense" if ident else "artifact", "d3fend")] + ([(ident, "defense", "d3fend")] if ident else []))


def rst_dir(w: Writer, tool: str, root: Path, checkout: Path, base: str, *, skip=(), symbols=None) -> None:
    if root.is_dir():
        qa.rst_source(w, tool, root, checkout, qa.stem_url(base, ".html"), skip=skip, symbols=symbols)


def readme(w: Writer, tool: str, root: Path, repo: str, branch: str = "main", names=("README.md", "README.rst", "README")) -> None:
    for name in names:
        f = root / name
        if f.is_file():
            text = qa.mdx_clean(read(f)) if name.endswith(".md") else qa.rst_text(read(f)) if name.endswith(".rst") else read(f)
            w.add(tool, "readme", f"{SOURCES[tool][1]}: README", f"https://github.com/{repo}/blob/{branch}/{name}", text)
            return


def guide_dir(raw: Path) -> Path:
    """The guides written for the pack: tools/forensics-vendors, or a fixture's own."""
    return raw / "guides" if (raw / "guides").is_dir() else HERE / "forensics-vendors"


def guides_source(w: Writer, raw: Path) -> None:
    """The pages written for the pack (tools/forensics-vendors/*.md): the vendors' devices, acquisition, Windows, Linux and macOS, log analysis, and the links to what is not redistributable."""
    where = {"cisco": "device", "mikrotik": "device", "hpe-aruba": "device", "juniper-fortinet-paloalto-ubiquiti": "device", "bmc-firmware-boot": "device",
             "storage-memory-acquisition": "os", "windows-artifacts": "os", "linux-macos-artifacts": "os", "log-analysis-methods": "detection", "links": "methods"}
    for f in sorted(guide_dir(raw).glob("*.md")):
        text = read(f)
        title = dev.first_heading(text, f.stem)
        area = where.get(f.stem, "os")
        source = "links" if f.stem == "links" else "vendors" if area == "device" else "guides"
        w.add(source, f.stem, title, f"https://github.com/Binchitects/farzan/blob/main/tools/forensics-vendors/{f.name}", text, [(title.split(":")[0], "guide", "forensics")],
              area=area, licence="written for the pack (AGPL-3.0-only OR LicenseRef-Farzan-Commercial); each links the vendor's own documents")


def license_source(w: Writer, raw: Path) -> None:
    """Each repository's licence and notice files, as pages: what its pages are shared under travels with them."""
    for tool in GIT:
        if tool in LIBYAL and tool != "libfsntfs":
            continue
        files = sorted(f for f in (raw / tool).glob("*") if f.is_file() and not f.is_symlink()
                       and re.match(r"(?i)(licen[cs]|copying|notice)", f.name) and f.stat().st_size < 120_000)
        if not files:
            continue
        label = SOURCES.get(tool, ("", tool, ""))[1]
        text = "\n\n".join(f"## {f.name}\n\n```\n{read(f).strip()}\n```" for f in files)
        w.pages[f"licenses/{tool}.md"] = Page(f"licenses/{tool}.md", f"Licence of {label} ({tool})", f"https://github.com/{GIT[tool][0]}", f"# Licence of {label}\n\n{text}")


def pages(raw: Path) -> list[Page]:
    refs = json.loads(read(raw / "refs.json")) if (raw / "refs.json").is_file() else {}
    w = Writer(refs)
    S = lambda name: raw / name
    # methods
    nist_source(w, raw)
    rfc_source(w, raw)
    cisa_source(w, raw)
    guides_source(w, raw)
    # devices
    ntc_source(w, raw)
    redfish_source(w, raw)
    md_dir(w, "pan-dev", S("pan-dev") / "products" / "panos" / "docs", qa.stem_url("https://pan.dev/panos/docs/"), cleaner=qa.mdx_clean)
    md_dir(w, "nsa-hardware", S("nsa-hardware"), gh("nsacyber/Hardware-and-Firmware-Security-Guidance", "master"), skip=(".github",))
    rst_dir(w, "chipsec", S("chipsec") / "docs", S("chipsec"), "https://chipsec.github.io/", skip=("_remove",))
    md_dir(w, "flashrom", S("flashrom") / "doc", gh("flashrom/flashrom", "main", "doc/"))
    rst_dir(w, "flashrom", S("flashrom") / "doc", S("flashrom"), "https://flashrom.org/", skip=("conf.py",))
    texi = S("openocd") / "doc" / "openocd.texi"
    if texi.is_file():
        w.add("openocd", "manual", "OpenOCD User's Guide (JTAG, SWD, flash and debug adapters)", "https://openocd.org/doc/html/index.html", texinfo_text(read(texi)),
              [("OpenOCD", "tool", "openocd")])
    readme(w, "uefitool", S("uefitool"), "LongSoft/UEFITool")
    readme(w, "binwalk", S("binwalk"), "ReFirmLabs/binwalk", "master")
    # operating systems and file systems
    forensicswiki_source(w, raw)
    artifact_source(w, raw)
    libyal_source(w, raw)
    for sub in ("filesystems", "admin-guide/kdump"):
        rst_dir(w, "linux", S("linux") / "Documentation" / sub, S("linux") / "Documentation", f"https://docs.kernel.org/{sub}/")
    audit_source(w, raw)
    systemd_source(w, raw)
    md_dir(w, "sysinternals", S("sysinternals") / "sysinternals" / "downloads", qa.stem_url("https://learn.microsoft.com/sysinternals/downloads/"), skip=("media",), cleaner=qa.mdx_clean)
    ossem_source(w, raw)
    enablewinlog_source(w, raw)
    leapp_source(w, raw, "aleapp", "abrignoni/ALEAPP", "Android")
    leapp_source(w, raw, "ileapp", "abrignoni/iLEAPP", "iOS")
    mac_apt_source(w, raw)
    md_dir(w, "o365-api", S("o365-api") / "office-365-management-api", qa.stem_url("https://learn.microsoft.com/office/office-365-management-api/"), skip=("images", "breadcrumb"), cleaner=qa.mdx_clean)
    md_dir(w, "entra-docs", S("entra-docs") / "docs" / "identity" / "monitoring-health", qa.stem_url("https://learn.microsoft.com/entra/identity/monitoring-health/"), skip=("breadcrumb", "media"), cleaner=qa.mdx_clean)
    proto_source(w, raw)
    wikipedia_source(w, raw)
    # software and data
    webserver_source(w, raw)
    for sub in ("security/auditing", "logs"):
        md_dir(w, "sql-docs", S("sql-docs") / "docs" / "relational-databases" / sub, qa.stem_url(f"https://learn.microsoft.com/sql/relational-databases/{sub}/"), skip=("media",), cleaner=qa.mdx_clean)
    rst_dir(w, "yara", S("yara") / "docs", S("yara"), "https://yara.readthedocs.io/en/stable/", skip=("conf.py",))
    md_dir(w, "capa", S("capa") / "doc", gh("mandiant/capa", "master", "doc/"), skip=("img",))
    md_dir(w, "floss", S("floss") / "doc", gh("mandiant/flare-floss", "master", "doc/"))
    md_dir(w, "oletools", S("oletools"), lambda r: "https://github.com/decalage2/oletools/wiki/" + re.sub(r"\.md$", "", r))
    # detection
    sigma_source(w, raw)
    attack_source(w, raw)
    d3fend_source(w, raw)
    car_source(w, raw)
    zeek_log_source(w, raw)
    rst_dir(w, "zeek-docs", S("zeek-docs"), S("zeek-docs"), "https://docs.zeek.org/en/master/", skip=("conf.py", "building-from-source.rst", "devel", "script-reference/packages.rst"))
    rst_dir(w, "suricata", S("suricata") / "doc" / "userguide", S("suricata") / "doc" / "userguide", "https://docs.suricata.io/en/latest/", skip=("conf.py", "devguide", "licenses"))
    adoc_dir(w, "wireshark", S("wireshark") / "doc" / "wsug_src", "https://github.com/wireshark/wireshark/blob/master/doc/wsug_src/")
    adoc_dir(w, "wireshark", S("wireshark") / "doc" / "man_pages", "https://github.com/wireshark/wireshark/blob/master/doc/man_pages/")
    splunk_source(w, raw)
    # tools
    for t in ("plaso", "timesketch"):
        md_dir(w, t, S(t) / "docs", qa.stem_url(f"https://{'plaso.readthedocs.io/en/latest/' if t == 'plaso' else 'timesketch.org/'}"), skip=("_build", "_ext"), cleaner=qa.mdx_clean)
    md_dir(w, "grr", S("grr"), gh("google/grr-doc", "master"), skip=("images", ".github"), cleaner=qa.mdx_clean)
    velociraptor_source(w, raw)
    osquery_source(w, raw)
    readme(w, "sleuthkit", S("sleuthkit"), "sleuthkit/sleuthkit", "develop", ("README.md", "README.txt"))
    man_dir(w, "sleuthkit", S("sleuthkit") / "man", gh("sleuthkit/sleuthkit", "develop", "man/"))
    for f in sorted((S("autopsy") / "docs" / "doxygen-user").glob("*.dox")):
        text = doxygen_text(read(f))
        w.add("autopsy", f.name, dev.first_heading(text, f.stem.replace("_", " ")), f"https://sleuthkit.org/autopsy/docs/user-docs/latest/{f.stem}_page.html", text)
    man_dir(w, "bulk_extractor", S("bulk_extractor") / "man", gh("simsong/bulk_extractor", "main", "man/"))
    md_dir(w, "bulk_extractor", S("bulk_extractor") / "doc", gh("simsong/bulk_extractor", "main", "doc/"), skip=("Diagnostic_Notes",))
    readme(w, "bulk_extractor", S("bulk_extractor"), "simsong/bulk_extractor")
    md_dir(w, "memprocfs", S("memprocfs"), lambda r: "https://github.com/ufrisk/MemProcFS/wiki/" + re.sub(r"\.md$", "", r))
    readme(w, "lime", S("lime"), "504ensicsLabs/LiME", "master")
    readme(w, "avml", S("avml"), "microsoft/avml")
    readme(w, "winpmem", S("winpmem"), "Velocidex/WinPmem", "master")
    license_source(w, raw)
    return sorted(w.pages.values(), key=lambda p: p.path)


# ------------------------------------------------------------------------------------------------------------- writing

def provenance(raw: Path, all_pages: list[Page]) -> str:
    """Each checkout's commit or release tag, a digest of the downloaded documents, and of the pages written for the pack."""
    refs = json.loads(read(raw / "refs.json")) if (raw / "refs.json").is_file() else {}
    parts = []
    for name in GIT:
        if name in refs:
            parts.append(f"{name}={refs[name]['tag']}")
        elif (raw / name / ".git").is_dir():
            parts.append(f"{name}={dev.git('rev-parse', '--short=12', 'HEAD', cwd=raw / name)}")

    def digest(items) -> str:
        return hashlib.sha256("\n".join(items).encode()).hexdigest()[:12]

    for folder, pattern, key in (("nist", "*.pdf", "nist"), ("rfc", "*.txt", "rfc"), ("cisa", "*.html", "cisa"), ("attack", "*.json", "attack")):
        files = sorted((raw / folder).glob(pattern))
        if files:
            parts.append(f"{key}=" + digest(dev.sha256(f) for f in files))
    articles = sorted((raw / "wikipedia").glob("*.json"))
    if articles:
        parts.append("wikipedia=" + digest(str(json.loads(read(f))["revision"]) for f in articles))
    guides = sorted(guide_dir(raw).glob("*.md"))
    parts.append("guides=" + digest(dev.sha256(f) for f in guides))
    if (raw / "PROVENANCE").is_file():  # a fixture's
        parts.append(read(raw / "PROVENANCE").strip())
    return ",".join(parts)


def write(raw: Path, out: Path) -> dict:
    all_pages = pages(raw)
    shutil.rmtree(out, ignore_errors=True)
    out.mkdir(parents=True, exist_ok=True)
    docs = []
    for p in all_pages:
        f = out / p.path
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text(p.body, encoding="utf-8")
        docs.append({"path": p.path, "title": p.title, "url": p.url, "symbols": p.symbols})
    index = {"provenance": provenance(raw, all_pages), "docs": docs}
    (out / "index.json").write_text(json.dumps(index, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    return index


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--fetch", metavar="RAW", help="fetch the sources into RAW")
    ap.add_argument("--only", help="with --fetch: these sources only, comma separated")
    ap.add_argument("--from", dest="src", metavar="RAW", help="the fetched sources")
    ap.add_argument("--out", help="the work directory to write")
    a = ap.parse_args()
    if a.fetch:
        fetch(Path(a.fetch), set(a.only.split(",")) if a.only else None)
    if a.src:
        if not a.out:
            ap.error("--from needs --out")
        index = write(Path(a.src), Path(a.out))
        say(f"forensics: {len(index['docs'])} pages, {sum(len(d['symbols']) for d in index['docs'])} symbols")
    return 0


if __name__ == "__main__":
    sys.exit(main())
