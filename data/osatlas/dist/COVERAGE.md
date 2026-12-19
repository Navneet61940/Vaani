# OS Atlas coverage

Actions: 64, playbooks: 6, domains: 11, base hash `5e14ba59c3290e3a`.

## Per OS
| OS | available | not_available | commands | VERIFIED_LOCAL | HELP_CHECKED | REFERENCE_ONLY |
|---|---|---|---|---|---|---|
| windows11 | 64 | 0 | 59 | 39 | 20 | 5 |
| windows10 | 64 | 0 | 59 | 0 | 0 | 64 |
| linux_generic | 55 | 9 | 53 | 0 | 0 | 55 |
| ubuntu | 59 | 5 | 57 | 0 | 0 | 59 |
| centos | 59 | 5 | 57 | 0 | 0 | 59 |
| macos | 60 | 4 | 56 | 0 | 0 | 60 |
| android | 49 | 15 | 37 | 0 | 0 | 49 |
| ios | 36 | 28 | 0 | 0 | 0 | 36 |

## Action x OS (method / risk / verification: V = VERIFIED_LOCAL, H = HELP_CHECKED, R = REFERENCE_ONLY, - = not_available)
| id | windows11 | windows10 | linux_generic | ubuntu | centos | macos | android | ios |
|---|---|---|---|---|---|---|---|---|
| apps.installed.list | cli L1 V | cli L1 R | - | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| audio.devices.list | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| audio.mute | api L2 R | api L2 R | cli L2 R | cli L2 R | cli L2 R | cli L2 R | cli L2 R | gui_steps L2 R |
| audio.service.restart | cli L2 H | cli L2 R | cli L2 R | cli L2 R | cli L2 R | cli L2 R | gui_steps L2 R | gui_steps L2 R |
| audio.service.status | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - | - |
| audio.unmute | api L2 R | api L2 R | cli L2 R | cli L2 R | cli L2 R | cli L2 R | cli L2 R | gui_steps L2 R |
| audio.volume.get | api L1 R | api L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| audio.volume.set | api L2 R | api L2 R | cli L2 R | cli L2 R | cli L2 R | cli L2 R | gui_steps L2 R | shortcut L2 R |
| disk.check.scan | cli L1 H | cli L1 R | - | - | - | cli L1 R | - | - |
| disk.folder_size | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| disk.free | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| disk.health | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - | - |
| disk.large_files | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| disk.list | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - | - |
| disk.recycle.empty | cli L3 H | cli L3 R | cli L3 R | cli L3 R | cli L3 R | gui_steps L3 R | gui_steps L3 R | gui_steps L3 R |
| disk.temp.clean | cli L3 H | cli L3 R | cli L3 R | cli L3 R | cli L3 R | gui_steps L3 R | gui_steps L3 R | gui_steps L3 R |
| hw.cpu.info | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| hw.devices.problem | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - | - | - |
| hw.drivers.list | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - | - |
| hw.gpu.info | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| hw.memory.info | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| logs.app.crashes | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| logs.app.errors | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| logs.reliability.open | cli L1 H | cli L1 R | - | - | - | gui_steps L1 R | - | - |
| logs.system.errors | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| net.adapter.list | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| net.dns.flush | cli L2 H | cli L2 R | cli L2 R | cli L2 R | cli L2 R | cli L2 R | gui_steps L2 R | gui_steps L2 R |
| net.dns.lookup | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - | - |
| net.ip.renew | cli L2 H | cli L2 R | gui_steps L2 R | gui_steps L2 R | gui_steps L2 R | cli L2 R | gui_steps L2 R | gui_steps L2 R |
| net.ip.show | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| net.ping | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| net.ports.listening | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| net.proxy.show | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| net.route.show | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| net.traceroute | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - | - |
| net.wifi.list | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| net.wifi.status | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| net.winsock.reset | cli L3 H | cli L3 R | - | - | - | - | gui_steps L3 R | gui_steps L3 R |
| power.battery.status | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | shortcut L1 R |
| power.lock | cli L2 H | cli L2 R | cli L2 R | cli L2 R | cli L2 R | cli L2 R | cli L2 R | shortcut L2 R |
| power.plan.set | cli L2 H | cli L2 R | gui_steps L2 R | gui_steps L2 R | gui_steps L2 R | gui_steps L2 R | gui_steps L2 R | gui_steps L2 R |
| power.plan.show | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| power.restart | cli L3 H | cli L3 R | cli L3 R | cli L3 R | cli L3 R | cli L3 R | cli L3 R | gui_steps L3 R |
| power.shutdown | cli L3 H | cli L3 R | cli L3 R | cli L3 R | cli L3 R | cli L3 R | cli L3 R | gui_steps L3 R |
| power.sleep | cli L2 H | cli L2 R | cli L2 R | cli L2 R | cli L2 R | cli L2 R | gui_steps L2 R | gui_steps L2 R |
| proc.find | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| proc.kill | cli L3 H | cli L3 R | cli L3 R | cli L3 R | cli L3 R | cli L3 R | gui_steps L3 R | gui_steps L3 R |
| proc.list | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| proc.startup.list | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - | - |
| proc.top_cpu | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| proc.top_memory | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| svc.list | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| svc.restart | cli L2 H | cli L2 R | cli L2 R | cli L2 R | cli L2 R | - | - | - |
| svc.start | cli L2 H | cli L2 R | cli L2 R | cli L2 R | cli L2 R | cli L2 R | - | - |
| svc.status | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |
| svc.stop | cli L3 H | cli L3 R | cli L3 R | cli L3 R | cli L3 R | cli L3 R | - | - |
| sys.files.verify | cli L1 H | cli L1 R | - | cli L1 R | cli L1 R | cli L1 R | - | - |
| sys.hostname | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| sys.image.repair | cli L2 H | cli L2 R | - | - | - | - | - | - |
| sys.os.version | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| sys.restore_points.list | cli L1 H | cli L1 R | - | - | - | cli L1 R | gui_steps L1 R | gui_steps L1 R |
| sys.updates.check | uri L1 R | uri L1 R | - | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R | gui_steps L1 R |
| sys.updates.installed | cli L1 V | cli L1 R | - | cli L1 R | cli L1 R | cli L1 R | cli L1 R | gui_steps L1 R |
| sys.uptime | cli L1 V | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | cli L1 R | - |

## Gaps (not_available, with reason)
- **linux_generic** (9): disk.check.scan: fsck must not run on a mounted file system; check from a rescue system; net.winsock.reset: Linux has no Winsock catalogue; restarting NetworkManager is the nearest step (services); sys.updates.installed: depends on the distribution's package manager (see ubuntu / centos); sys.updates.check: depends on the distribution's package manager (see ubuntu / centos); sys.restore_points.list: no built-in restore points; tools such as Timeshift are optional; sys.files.verify: depends on the package manager (see ubuntu / centos); sys.image.repair: reinstall the damaged packages with the package manager instead; apps.installed.list: depends on the distribution's package manager (see ubuntu / centos); logs.reliability.open: no reliability timeline; logs.system.errors and logs.app.crashes show the same facts
- **ubuntu** (5): disk.check.scan: fsck must not run on a mounted file system; check from a rescue system; net.winsock.reset: Linux has no Winsock catalogue; restarting NetworkManager is the nearest step (services); sys.restore_points.list: no built-in restore points; tools such as Timeshift are optional; sys.image.repair: reinstall the damaged packages with the package manager instead; logs.reliability.open: no reliability timeline; logs.system.errors and logs.app.crashes show the same facts
- **centos** (5): disk.check.scan: fsck must not run on a mounted file system; check from a rescue system; net.winsock.reset: Linux has no Winsock catalogue; restarting NetworkManager is the nearest step (services); sys.restore_points.list: no built-in restore points; tools such as Timeshift are optional; sys.image.repair: reinstall the damaged packages with the package manager instead; logs.reliability.open: no reliability timeline; logs.system.errors and logs.app.crashes show the same facts
- **macos** (4): net.winsock.reset: macOS has no network stack reset command; remove and re-add the service in System Settings > Network; svc.restart: launchctl kickstart -k needs a domain/label target (system/<label>); not offered as one command with a free name yet; hw.devices.problem: macOS has no device problem list; System Information shows the devices; sys.image.repair: macOS repairs by reinstalling from macOS Recovery
- **android** (15): audio.service.status: the Android sound service is part of the system; disk.list: Android shows no disk list without root; disk.free shows the storage; disk.health: Android shows no disk health to the owner; disk.check.scan: Android checks its storage itself at start; net.dns.lookup: the Android shell has no DNS lookup tool; net.ping shows the resolved address; net.traceroute: the Android shell has no traceroute on most phones; proc.startup.list: Android has no startup list; apps declare their own boot start; svc.start: Android services are managed by the system and the apps themselves; svc.stop: Android services are managed by the system; svc.restart: Android services are managed by the system; hw.drivers.list: Android drivers are part of the system image; hw.devices.problem: Android has no device problem list; sys.files.verify: Android verifies its system image itself (verified boot); sys.image.repair: Android repairs by a system update or factory reset; logs.reliability.open: Android has no reliability timeline
- **ios** (28): audio.service.status: the iOS sound service is part of the system; disk.list: iOS has one built-in storage; Settings > General > iPhone Storage shows it; disk.health: iOS shows no storage health to the owner; disk.folder_size: iOS shows sizes per app, not per folder (Files app: Get Info on a folder); disk.check.scan: iOS checks its storage itself; net.ping: iOS has no ping tool for the owner; a network utility app from the App Store can ping; net.dns.lookup: iOS has no DNS tool for the owner; net.ports.listening: iOS shows no port list to the owner; net.traceroute: iOS has no traceroute for the owner; proc.list: iOS does not let anyone list running apps; the app switcher shows recent apps; proc.top_memory: iOS shows no per-app memory to the owner; proc.find: iOS does not show running apps; proc.startup.list: iOS apps do not start with the phone; svc.list: iOS shows no services to the owner; svc.status: iOS shows no services to the owner; svc.start: iOS services are managed by the system; svc.stop: iOS services are managed by the system; svc.restart: iOS services are managed by the system; sys.uptime: iOS does not show the uptime to the owner; hw.cpu.info: iOS shows no processor details; the model is in Settings > General > About; hw.memory.info: iOS shows no memory figures to the owner; hw.gpu.info: iOS shows no GPU details; hw.drivers.list: iOS drivers are part of the system; hw.devices.problem: iOS has no device problem list; sys.files.verify: iOS verifies its system itself; sys.image.repair: iOS repairs by an update or a restore from a computer; logs.system.errors: iOS logs need a Mac (Console app) or idevicesyslog from a computer; logs.reliability.open: iOS has no reliability timeline

## Inventory coverage (share of a NAMED inventory the atlas variants use; 'all actions' cannot be proven)
| inventory | os | items | covered | % |
|---|---|---|---|---|
| android_adb | android | 54 | 22 | 40.7 |
| ios_surfaces | ios | 27 | 3 | 11.1 |
| linux_commands | linux_generic,ubuntu,centos | 143 | 32 | 22.4 |
| macos_tools | macos | 60 | 27 | 45 |
| windows_exe | windows11,windows10 | 64 | 12 | 18.8 |
| windows_pwsh | windows11,windows10 | 886 | 24 | 2.7 |

### android_adb: missing (32)
pm clear, pm uninstall, pm grant, pm revoke, am, am start, am force-stop, settings put, dumpsys cpuinfo, dumpsys wifi, dumpsys connectivity, dumpsys diskstats, dumpsys package, input text, svc, svc wifi, svc data, svc power, cmd package, cmd connectivity, setprop, wm, wm size, wm density, screencap, screenrecord, devices, install, uninstall, pull, push, bugreport

### ios_surfaces: missing (24)
App-prefs:WIFI, App-prefs:Bluetooth, App-prefs:BATTERY_USAGE, App-prefs:General, App-prefs:Sounds, App-prefs:DISPLAY, App-prefs:Privacy, shortcuts://, Get Network Details, Set Wi-Fi, Set Bluetooth, Set Low Power Mode, Set Brightness, Get Device Details, Take Screenshot, idevice_id, ideviceinfo, idevicediagnostics, idevicesyslog, idevicescreenshot, ideviceinstaller, idevicebackup2, idevicecrashreport, idevicepair

### linux_commands: missing (111)
cp, mv, rm, mkdir, rmdir, ls, ln, touch, chmod, chown, chgrp, tail, sort, uniq, wc, cut, tr, tee, date, uname, id, whoami, stat, sync, nproc, sha256sum, md5sum, basename, dirname, readlink, realpath, xargs, sed, awk, tar, gzip, zip, unzip, blkid, mount, umount, findmnt, fdisk, sfdisk, wipefs, mkfs, fsck, swapon, swapoff, lsmem, dmesg, renice, top, pkill, vmstat, watch, pidof, tc, bridge, traceroute, ... (+51 more)

### macos_tools: missing (33)
systemsetup, defaults, mdutil, mdfind, caffeinate, screencapture, say, open, ioreg, killall, fs_usage, hdiutil, spctl, codesign, security, dscl, sysadminctl, route, dig, nslookup, airport, pbcopy, pbpaste, reboot, fdesetup, profiles, brew, installer, pkgutil, afplay, nettop, powermetrics, memory_pressure

### windows_exe: missing (52)
arp, attrib, bcdedit, certutil, cipher, cleanmgr, cmd, compact, control, diskpart, eventvwr, expand, fc, find, findstr, fsutil, getmac, gpresult, icacls, manage-bde, mdsched, msinfo32, mstsc, nbtstat, net, netstat, nslookup, pathping, ping, pnputil, query, reg, resmon, robocopy, route, sc, schtasks, sort, systeminfo, takeown, taskkill, tasklist, timeout, tzutil, vssadmin, w32tm, wevtutil, where, whoami, winsat, wsl, xcopy

### windows_pwsh: missing (862)
2026-12-14, , build, 26300, Add-Computer, Add-Content, Checkpoint-Computer, Clear-Content, Clear-EventLog, Clear-Item, Clear-ItemProperty, Complete-Transaction, Convert-Path, Copy-Item, Copy-ItemProperty, Debug-Process, Disable-ComputerRestore, Enable-ComputerRestore, Get-Clipboard, Get-ComputerInfo, Get-Content, Get-ControlPanelItem, Get-EventLog, Get-Item, Get-ItemProperty, Get-ItemPropertyValue, Get-Location, Get-PSDrive, Get-PSProvider, Get-TimeZone, Get-Transaction, Get-WmiObject, Invoke-Item, Invoke-WmiMethod, Join-Path, Limit-EventLog, Move-Item, Move-ItemProperty, New-EventLog, New-Item, New-ItemProperty, New-PSDrive, New-Service, New-WebServiceProxy, Pop-Location, Push-Location, Register-WmiEvent, Remove-Computer, Remove-EventLog, Remove-ItemProperty, Remove-PSDrive, Remove-WmiObject, Rename-Computer, Rename-Item, Rename-ItemProperty, Reset-ComputerMachinePassword, Resolve-Path, Restart-Computer, Restore-Computer, Resume-Service, Set-Clipboard, ... (+802 more)
