# Acquiring disks and memory: write blocking, imaging, HPA/DCO, SMART, RAID, and memory from Linux, Windows, macOS and virtual machines

Written for this pack from public documentation (the tools' own manuals, NIST SP 800-86, RFC 3227, ForensicsWiki). Commands are examples:
adapt device names, and **check twice which device is the evidence and which is your target**.

## Order of volatility (RFC 3227) and the decision to power off

Collect from the most volatile to the least: CPU registers and caches, then the routing and ARP tables and the process table, then **memory**, then temporary files and swap, then the disk, remote logging and monitoring data, the physical
configuration and the network topology, and the archives. If the machine is running and the question involves running code, encrypted volumes (BitLocker, LUKS, FileVault open and keys in RAM), network connections or fileless malware,
take memory before powering off. Pulling the plug stops anti-forensic cleanup but loses all of that; shutting down cleanly runs shutdown scripts. Record the decision and why.

## Disk imaging

1. **Write protection.** Prefer a hardware write blocker (SATA/NVMe/USB) and note its model and firmware; NIST's CFTT programme tests them. A software block is weaker: Linux `blockdev --setro /dev/sdX` (also set the udev rule so nothing auto-mounts), Windows `WriteProtect` registry value for USB storage; verify with a test that a write fails.
2. **Identify the device**: `lsblk -o NAME,SIZE,MODEL,SERIAL,FSTYPE`, `smartctl -i /dev/sdX`, `hdparm -I /dev/sdX`, `nvme id-ctrl /dev/nvme0`. Photograph the label, record model, serial and capacity.
3. **Health first (SMART)**: `smartctl -a` (or `-x`) shows reallocated and pending sectors, the power-on hours and the error log; an unstable disk needs `ddrescue` with a map file, not `dd`.
4. **HPA and DCO**: a Host Protected Area or Device Configuration Overlay hides part of a disk from the operating system. Read-only checks: `hdparm -N /dev/sdX` (current and native max sectors) and `hdparm --dco-identify /dev/sdX`. If the native max is larger than the visible capacity, there is a hidden area to image (use a tool that handles it, and do not change the setting on the original unless your procedure allows it; many procedures image it through a write blocker that exposes the full size).
5. **Image**: `ewfacquire` (E01, with hashes, case metadata and compression; libewf), `dc3dd if=/dev/sdX of=img.dd hash=sha256 log=img.log`, `ddrescue -d -r3 /dev/sdX img.dd map`, or FTK Imager. Hash the source and the image (`sha256sum`), and verify (`ewfverify`). Store the image on a destination larger than the source, never on the evidence.
6. **Encrypted disks**: check before shutting down: Windows `manage-bde -status`, Linux `cryptsetup status` / `lsblk -f` for `crypto_LUKS`, macOS `fdesetup status`. Get recovery keys from Active Directory, Entra ID/Microsoft account, or the user (lawfully), and back up a LUKS header (`cryptsetup luksHeaderBackup`).
7. **SSDs and flash**: TRIM and garbage collection change data after deletion and over time: deleted files are often gone, and a powered SSD may erase blocks without commands. Image once, early. NVMe/eMMC/UFS in phones may need chip-off or the device's own acquisition (see NIST SP 800-101r1).
8. **Logical vs physical vs targeted**: for servers where taking the disk is not possible, a targeted collection with a tool such as Velociraptor, KAPE-style collectors, or `tar` of artifacts with hashes, plus a record of what was not taken.

## RAID, LVM and volume managers

Image **each member disk**, never the assembled array of a live controller if you can avoid it; record the controller type and the RAID level, stripe size, member order and offsets. Linux software RAID: `mdadm --examine /dev/sdX` shows the metadata; assemble the images **read-only** (`mdadm --assemble --readonly`, or loop devices). Hardware controllers (Dell PERC, HPE Smart Array, LSI/Broadcom) keep metadata at the end or start of each disk; their command-line tools (`perccli`, `ssacli`, `storcli`) dump the configuration and the controller's own logs. Windows dynamic disks, Storage Spaces, LVM (`pvdisplay`, `lvdisplay`, `vgcfgbackup`), ZFS (`zpool status`, `zdb`), and Btrfs have their own metadata: save it.

## Memory acquisition

| Platform | Tool and method | Cautions |
|---|---|---|
| **Linux (bare metal or VM)** | **LiME**: build the loadable module for the *exact* target kernel (`make` against its headers, on a build machine with the same kernel), then `insmod lime-$(uname -r).ko "path=/mnt/usb/mem.lime format=lime"` or `path=tcp:4444` for a network copy. **AVML** (Microsoft, a static binary): `./avml mem.lime` (reads `/proc/kcore`/`/dev/crash`/`/dev/mem` as available; `--compress` for the compressed form). | Write to external media or the network, **not** the local disk. Secure Boot, kernel lockdown and `CONFIG_STRICT_DEVMEM` block unsigned modules and `/dev/mem`. Record `uname -a`, `cat /proc/version`, the kernel build and the time. Keep the build of the module; in the analysis tool you need the matching **symbol table** (Volatility 3's ISF for that kernel: from the distribution's debug symbols or built with dwarf2json). |
| **Windows** | **WinPmem** (`winpmem_mini_x64.exe output.raw` or the Velociraptor artifact `Windows.Memory.Acquisition`), DumpIt, Magnet RAM Capture, or a kernel dump via the Crash Control settings; also `hiberfil.sys` and `pagefile.sys`, which can be analysed too. | Run from external media with a trusted binary; the tool runs on the system and changes some memory. Record the tool's hash and version. Credential Guard and virtualization-based security change what is in memory. |
| **macOS** | Intel Macs: osxpmem-class tools (old). Apple silicon and SIP/KTRR: full RAM acquisition is generally not available; use logical collection (`log collect`, `sysdiagnose`, mac_apt on a disk image, `tmutil`, running-process listings). | Document that a memory image was not obtainable and why. |
| **Virtual machines** | KVM/libvirt: `virsh dump DOMAIN file --memory-only --format=elf` or QEMU's `dump-guest-memory`, or `virsh save`; VMware: **suspend or snapshot with memory** and take the `.vmem` and `.vmss`/`.vmsn`; Hyper-V: a checkpoint with the `.vmrs`/`.bin`; cloud VMs: provider snapshot of the disk, and an in-guest memory capture. | The hypervisor's copy is the cleanest; it does not run code in the guest. |
| **Containers** | Capture the **host's** memory, plus `docker export`/`docker commit`/`podman` and the container's filesystem layers, `docker logs`, `docker inspect`, `kubectl logs`, and the Kubernetes API objects; Kubernetes also offers forensic container checkpointing in recent versions (see the virtualization pack). | Containers share the host kernel: a container's processes are host processes. |

After acquisition: hash the memory file, keep the tool's log, note the system time and its offset from UTC, and analyse a **copy** with Volatility 3 (`vol -f mem.raw windows.pslist`, `windows.pstree`, `windows.netscan`, `windows.malfind`; `linux.pslist`, `linux.bash`, `linux.lsof`) or MemProcFS. Volatility 3's own documentation is under its own Volatility Software License, so this pack summarises and links to it instead of copying it: https://volatility3.readthedocs.io/ .

## Chain of custody (short form)

For every item: who collected it, when (UTC), where, how, what tool and version, the hash before and after, the storage place, and each transfer with signatures. NIST IR 8387 (Digital Evidence Preservation) and NIST SP 800-86 are in this pack (methods); SWGDE, ACPO and ISO/IEC 27037 are linked, not copied (see the links page).
