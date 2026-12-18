# Server BMCs (iLO, iDRAC, IPMI, Redfish), firmware, UEFI, Secure Boot and the TPM: evidence and checks

Written for this pack from public documentation (DMTF, UEFI Forum, TCG, NIST SP 800-147, 800-193, the NSA's firmware guidance, vendors' guides). Defensive:
what to collect, how to read it and how to verify, not how to build an implant.

## The BMC as a source of evidence

A baseboard management controller (HPE iLO, Dell iDRAC, Supermicro and others, Lenovo XCC) is a small computer on the server's own network port with its own firmware, users, logs and clock.
It sees the host (power, console, virtual media) even when the operating system is off. Treat it as a separate device to be investigated in its own right.

| What | Dell iDRAC | HPE iLO | Generic (IPMI / Redfish) |
|---|---|---|---|
| Hardware event log | System Event Log: `racadm getsel` ; Redfish `/redfish/v1/Managers/iDRAC.Embedded.1/LogServices/Sel/Entries` | Integrated Management Log (IML): Redfish `/redfish/v1/Systems/1/LogServices/IML/Entries` | `ipmitool sel elist` (the SEL; entries carry the BMC's clock, which can be wrong) |
| BMC activity (logins, changes) | Lifecycle Controller log: `racadm lclog view`, `racadm lclog export -f FILE -l SHARE`; Redfish `.../LogServices/Lclog/Entries` | iLO Event Log (IEL): Redfish `/redfish/v1/Managers/1/LogServices/IEL/Entries` | Redfish `LogService` and `LogEntry` (device/redfish in this pack) |
| Users and roles | `racadm get iDRAC.Users` ; `racadm getconfig -g cfgUserAdmin -i N` | iLO Administration > User Administration ; Redfish `/redfish/v1/AccountService/Accounts` | `ipmitool user list 1` |
| Support bundle | `racadm supportassist collect` ; `racadm techsupreport collect` | AHS file (Active Health System) | vendor tool |
| Firmware inventory | `racadm getversion`, Redfish `/redfish/v1/UpdateService/FirmwareInventory` | Redfish `/redfish/v1/UpdateService/FirmwareInventory` | `ipmitool mc info` |
| Network and time | `racadm get iDRAC.NIC`, NTP settings | iLO Network, `/redfish/v1/Managers/1/DateTime` | `ipmitool lan print 1` |

What to look for: a BMC reachable from the user network or the Internet; **IPMI-over-LAN** enabled with the old weaknesses (cipher zero, RAKP hash disclosure, default or unchanged accounts: `ipmitool -I lanplus` against it from a
workstation of yours shows the settings); a recently created user; virtual media mounts and remote console sessions at odd hours; serial-over-LAN activity; changed boot order; firmware older than the vendor's fixes; changed
firmware (compare the version with the vendor's list and verify the image by reflashing from the vendor's signed package: **a BMC rootkit survives an operating system reinstallation**; publicly reported cases exist for iLO).
Collect the logs *before* resetting the BMC or rebooting the host, and do not "reset iDRAC/iLO to defaults" until its configuration and logs are exported.
Keep the BMC on a separate management network, with its time source set.

## Firmware, UEFI and Secure Boot: what exists and where to look

- **UEFI variables** hold the boot configuration and the Secure Boot keys: PK, KEK, db (allowed) and dbx (revoked). On Linux: `mokutil --sb-state`, `efibootmgr -v` (boot entries and the files they run), `bootctl status`, `ls /sys/firmware/efi/efivars`,
  `efi-readvar` (from efitools); on Windows: `Confirm-SecureBootUEFI`, `bcdedit /enum all`, `msinfo32`.
- **The EFI System Partition (ESP)**: `\EFI\Microsoft\Boot\bootmgfw.efi`, `\EFI\BOOT\BOOTX64.EFI`, the distribution's shim and GRUB: hash them against a known good copy; an extra `.efi`, a changed bootloader, or an ESP file with a recent date and no update to explain it is a bootkit lead. (BlackLotus-style bootkits modify the ESP and the Secure Boot trust: the NSA and Microsoft published detection and mitigation guidance; use `Get-SecureBootUEFI -Name dbx` and the dbx updates.)
- **The platform firmware itself (SPI flash)**: dump it with the platform's vendor tool or with CHIPSEC (`chipsec_util spi dump rom.bin`, which reads through the chipset and needs a kernel module) or `flashrom -p internal -r rom.bin`
  (read only), or with an external programmer and a test clip on the SPI chip when the host's own access is untrusted. Then list the modules with UEFITool/UEFIExtract and compare with the vendor's image for that BIOS version; look for added DXE drivers or a changed module GUID. Both the vendor's capsule and the extracted image should hash the same on identical machines.
  CHIPSEC's checks (`chipsec_main`) show whether the flash is write-protected (BIOS_CNTL, SPI protected ranges) and whether Secure Boot is set up as intended.
- **Measured boot and the TPM**: the TPM's PCRs and the event log show what was loaded at boot. Linux: `/sys/kernel/security/tpm0/binary_bios_measurements` (parse with `tpm2_eventlog`), `tpm2_pcrread`; Windows: `Get-Tpm`,
  the TCG log under `C:\Windows\Logs\MeasuredBoot`, and "Device health attestation". A PCR that differs from the known good value for the same hardware and configuration says the boot chain changed (also after a legitimate update).
- **Firmware update tools** keep records: `fwupdmgr get-history` and `fwupdmgr security` on Linux (LVFS), vendor update logs on Windows. An unexplained firmware update is a sign.
- **Peripheral and option ROMs, NIC, disk and BMC firmware** can also be altered; inventory them with `fwupdtool get-devices`, `lspci -vv`, and vendor tools.

NIST SP 800-147 (BIOS protection), SP 800-155 (BIOS integrity measurement) and SP 800-193 (platform firmware resiliency) describe what a protected platform should do; the NSA's Hardware and Firmware Security Guidance (in this pack under device/nsa-hardware) lists Secure Boot and verification steps.

## Hardware access at a defensive level (JTAG, UART, chip-off)

These are last-resort acquisition methods for a device whose software interface cannot be trusted or does not work (embedded devices, routers, phones, IoT):

- **UART**: find the TX/RX/GND pads and the baud rate, read the boot log and the bootloader console with a USB-serial adapter; **do not** interrupt the boot into a mode that writes. The boot log shows the firmware version, the partitions and sometimes tamper or error messages.
- **JTAG/SWD**: a debug interface that can read memory and flash; it needs the vendor's pinout, and it can be locked by fuses. NIST SP 800-101r1 describes JTAG and chip-off in mobile forensics.
- **ISP and chip-off**: read the flash chip in circuit (SPI/NAND/eMMC) with a clip or reflow it onto a reader; this destroys or alters the device. Document with photos, work on an image copy, hash the image, and note the controller's ECC and wear-levelling so the dump is decoded correctly (an eMMC/UFS or encrypted dump is often useless without the controller or the key).
- Always photograph the board first, record serial numbers, use an ESD-safe bench, and keep the original chip sealed as evidence. Unsolder work belongs to a lab.
- Tools in this pack's documentation: flashrom, OpenOCD, binwalk (analysing firmware images), FACT/UEFITool for BIOS images.

## Links

- DMTF Redfish: https://www.dmtf.org/standards/redfish ; Intel's IPMI v2.0 specification (copyrighted: link only).
- UEFI Specification (uefi.org), TCG PC Client Platform Firmware Profile (trustedcomputinggroup.org): copyrighted, link only.
- Dell iDRAC and Lifecycle Controller documentation: https://www.dell.com/support/home (copyrighted, link only). HPE iLO documentation as in the HPE page of this pack.
- NIST SP 800-147, SP 800-193 (in this pack under methods) and the NSA's guidance (device/nsa-hardware).
