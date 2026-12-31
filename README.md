<p align="center">
  <img src="src/UProx/Assets/UProx.png" width="96" alt="UProx logo">
</p>

<h1 align="center">UProx</h1>

<p align="center">
  A native Windows desktop client for <b>Proxmox VE</b>, a replacement for the web UI on port 8006.<br>
  WinUI 3 · Windows App SDK · .NET 8
</p>

<p align="center">
  <b>English</b> · <a href="README.ru.md">Русский</a>
</p>

![Datacenter overview](docs/screenshots/01-datacenter.png)

## Contents

- [Features](#features)
- [Screenshots](#screenshots)
- [Installation](#installation)
- [Building from source](#building-from-source)
- [Developing without a Proxmox server](#developing-without-a-proxmox-server)
- [Project structure](#project-structure)
- [Limitations](#limitations)
- [License](#license)

## Features

- **Sign-in.** Password (PAM, PVE, LDAP, AD) with a second factor (TOTP, Yubico OTP or a recovery key), or an API token.
- **Certificates.** For a self-signed certificate the app shows the SHA-256 fingerprint and pins it after you confirm. If the certificate changes later, you get a warning.
- **Several servers.** A hamburger menu, like the one in Windows Calculator, lists saved connections. With a remembered password, switching to another server takes one click. Passwords and token secrets are kept in Windows Credential Manager.
- **Resource tree.** Nodes, VMs, containers and storages, with search, sorting (by VMID, name or type), a context menu and auto-refresh.
- **Tag colours.** Tags are shown in colour, as in the Proxmox VE 7.3+ web UI: circles, dense, full or hidden. Colour overrides, order and case sensitivity are set in Datacenter → Options → Tag colors. On older servers tags stay plain.
- **Tags in the tree.** In Settings → Tags in the tree you choose how this UProx draws tags next to guests: as in the datacenter settings (the default), circles or bars (colour only), labels with the tag text, or hidden; small, medium or large; right or left of the VMID and name.
- **Datacenter.** The full web UI menu, laid out horizontally, with sub-items in a second row:
  - Search, Summary, Notes, Cluster, Ceph, Options, Storage, Backup, Replication;
  - Permissions: ACL, users, API tokens, two-factor, groups, pools, roles, realms;
  - HA, SDN, ACME, Firewall, Metric Server, Resource Mappings, Notifications, Support.

  Tables support add, edit, delete and filter.
- **Create VM and CT.** Step-by-step wizards with the same steps as in the PVE web UI. VM: OS, system (graphic card, machine, BIOS, EFI disk, TPM), disks, CPU (every QEMU CPU model; the list comes from the node on PVE 8+), memory, network. Container: template, root disk and mount points, CPU, memory, network with IPv4/IPv6, DNS, password and SSH keys.
- **Guests.** For VMs and containers:
  - start, shutdown, reboot, stop, pause, reset;
  - an embedded console in a tab or a separate window: noVNC or xterm.js through WebView2, or a built-in VNC client that needs no browser at all;
  - IP addresses and RRD charts;
  - hardware and options in the order of the PVE web UI (VM: Hardware, Options; container: Resources, Network, DNS, Options), with defaults for options that are not set and changes that wait for a restart marked; a double-click edits any row: memory and ballooning, processors, BIOS, display, machine, SCSI controller, disks (cache, discard, SSD, IO thread, grow), CD/DVD (ISO, host drive, none), network devices (bridge, VLAN, MAC, firewall, rate limit, MTU, and for containers static or DHCP IP, gateway and DNS), boot order, hotplug, guest agent, SMBIOS, mount points, container features and the rest; disks can be detached, unused disks attached or removed;
  - snapshots and backups (create, restore, delete), clone, migrate, delete.
- **Folders and Favorites.** VMs and containers in the tree can be sorted into folders: from the context menu, by drag and drop, or with a checklist on the folder page, which also shows the state and load of its guests. A guest in a folder is not listed under its node. Favorites is always there; a favorite also stays in its own place. Folders can be nested. They work across the nodes of a cluster and are kept on this computer for each server; Proxmox VE itself is not changed.
- **Notes.** Datacenter, node, VM and container notes appear on their Summary pages and support Markdown (headings, emphasis, lists, task lists, tables, code, links), as in the PVE web UI. Code blocks are highlighted for bash, Python, JavaScript/TypeScript, JSON, YAML, PowerShell and diff (```bash and so on). A click on the notes opens the editor with a preview and a Markdown cheat sheet, each of which can be shown or hidden.
- **Nodes.** A horizontal menu like the node menu in the PVE web UI: Search, Summary (load, details, charts), Notes, Shell; System (services, network with apply and revert, certificates, DNS, hosts, options, time, system log); Updates (package list, upgrade in a console, changelog) and repositories; Firewall (rules, options, log); Disks (S.M.A.R.T., GPT initialization, wipe, LVM, LVM-Thin, directory, ZFS); Ceph; Replication; Task history; Subscription. Reboot and shutdown, bulk start and stop.
- **Storage.** Usage and content; the tree shows how full a storage is right at its icon, as the PVE web UI does. Upload of ISO images, container templates, VM import images (.qcow2, .raw, .vmdk, .ova) and backups; download from a URL straight to the node; container templates from the Proxmox catalog, with search; saving any file-based volume (backups, ISO images, templates, disk images) to this computer. The Proxmox API cannot send files or accept backups, so those two go directly to the node over SFTP (SSH), with the node key confirmed on first use.
- **Tasks.** The cluster task log with a live task log and a stop button.
- **Interface.** Russian and English, light and dark themes, both switchable in Settings. The app theme may differ from the Windows one.
- **Automatic disconnect.** In Settings → Connection UProx can disconnect after N minutes without keyboard or mouse input in its windows, and after N minutes in which the server does not answer. Both are off by default (0). On disconnect the console windows close and the login screen opens.
- **Updates.** UProx checks the latest release on GitHub (once a day by default; the interval goes from one hour to one week in Settings → Updates) and shows a bar with the new version, its release notes and an **Update** button. That one button downloads the file, checks its SHA-256 against the checksum GitHub gives, closes UProx, installs the new version in the same folder and scope (just me: no administrator rights; all users: the UAC prompt) and starts it again. The portable build replaces its files and keeps the Data folder. By default UProx only notifies; it can also install updates by itself when it closes, or not check at all.

## Screenshots

| | |
|---|---|
| ![Virtual machine](docs/screenshots/02-vm.png) <br> Virtual machine summary and charts | ![Node](docs/screenshots/08-node.png) <br> Node summary, light theme |
| ![Create container](docs/screenshots/03-create-ct.png) <br> Create LXC container wizard | ![Network device](docs/screenshots/04-network.png) <br> Container network device editor |
| ![Permissions](docs/screenshots/05-permissions.png) <br> Datacenter → Permissions → Users | ![Connections menu](docs/screenshots/07-menu.png) <br> Connections menu |
| ![Settings](docs/screenshots/06-settings.png) <br> Settings: language, theme, refresh interval | |

## Installation

Download a build from the [Releases](../../releases) page. Two variants are published:

| File | Description |
|---|---|
| `UProx-<version>-win-x64.msi` | **Installer.** Installs for all users or just for you, see below. Settings and saved connections stay in each user's `%LOCALAPPDATA%\UProx`. The installer speaks Russian on a Russian Windows and English otherwise. It adds a Start menu shortcut and an entry in *Apps & features*. Installing a newer version upgrades in place. |
| `UProx-<version>-win-x64-portable.zip` | **Portable.** Unzip anywhere, e.g. to a USB stick, and run `UProx\UProx.exe`. Settings, the log and the WebView2 cache stay in the `Data` folder next to the exe. |

**Languages.** The first page of the installer asks two things:

- the language of the installer itself: as in Windows (the default), Russian or English. Choosing a language other than the current one restarts the installer in it;
- the language of UProx: as in Windows (the default), Russian or English. The app takes this choice on its first start after the install; later it can be changed in Settings.

**Who to install for.** The installer asks this on the *Installation Scope* page:

- **Just for you** (the default): installs to `%LOCALAPPDATA%\Programs\UProx` and needs no administrator rights. Only your account gets UProx and its Start menu shortcut. A user without administrator rights gets this option only.
- **For all users**: installs to `C:\Program Files\UProx` (the 64-bit folder, not `Program Files (x86)`) and asks for administrator rights. The *Next* and *Install* buttons show the UAC shield.

If UProx is already installed for all users (version 0.2.0 from before this change), the installer suggests the same option, and the new version replaces the old one. A newer version replaces an installation of the same kind only: to switch between "all users" and "just for you", uninstall the old one first. Saved connections and settings are kept.

**Requirements**

- Windows 10 1809 (build 17763) or later, or Windows 11; x64 or ARM64.
- Optional: Microsoft Edge WebView2 Runtime for the noVNC/xterm.js console. Without it the built-in VNC client is used; it can also be chosen in Settings.
- Nothing else: .NET and the Windows App SDK are bundled.

**Silent install** for scripted deployment:

```powershell
# For all users (from an administrator prompt)
msiexec /i UProx-0.2.3-win-x64.msi /qn
# Just for the current user, no administrator rights
msiexec /i UProx-0.2.3-win-x64.msi ALLUSERS=2 MSIINSTALLPERUSER=1 /qn
# Uninstall
msiexec /x UProx-0.2.3-win-x64.msi /qn
```

Optional properties: `UPROXLANGUAGE=ru` (or `en`, `system`) sets the UProx language; without it the app keeps its own setting. `ProductLanguage=1049` (or `1033`) picks the installer language, e.g. for `/qb`.

**Where the data is kept**

- Installed version: `%LOCALAPPDATA%\UProx`. It is kept when you uninstall.
- Portable version: the `Data` folder next to the exe. The portable mode is switched on by the `UProx.portable` file next to the exe; delete that file to use `%LOCALAPPDATA%\UProx` instead.
- Remembered passwords are always stored in Windows Credential Manager on the current PC.

## Building from source

### Prerequisites

- Windows 10 1809+ or Windows 11.
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). Check it with `dotnet --list-sdks`: it should list an 8.x version.
- You do **not** need Visual Studio, a separately installed Windows SDK or MSIX tooling: NuGet downloads everything. The package source is pinned in `nuget.config`.

### Debug build

Run these from the repository root (the folder with `UProx.sln`):

```powershell
dotnet build src/UProx/UProx.csproj -p:Platform=x64
.\src\UProx\bin\x64\Debug\net8.0-windows10.0.19041.0\UProx.exe
```

The first build takes 5–10 minutes while the Windows App SDK packages download. Later builds take about half a minute. Close a running `UProx.exe` before rebuilding, because it locks files in `bin`.

### Release: MSI installer and portable ZIP

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1
```

The script publishes a self-contained Release build and writes two files to `dist\`:

- `UProx-<version>-win-x64.msi`, about 70 MB;
- `UProx-<version>-win-x64-portable.zip`, about 90 MB.

| Parameter | Meaning |
|---|---|
| `-Platform ARM64` | Build for ARM64 (`win-arm64`). The default is `x64`. |
| `-SkipPortable`, `-SkipMsi` | Build only one of the two packages. |
| `-KeepPublish` | Keep the unpacked app in `dist\publish-<rid>\UProx`. |

- The installer is built with [WiX Toolset 5](https://wixtoolset.org/). It is a local dotnet tool (`.config/dotnet-tools.json`): the script runs `dotnet tool restore` and adds the WiX extensions itself, so nothing has to be installed by hand.
- The package is described in `installer/UProx.wxs`, and its texts are in `installer/*.wxl`. The script builds it once per language and `tools/msi-languages.ps1` merges them: the English MSI is the base, and the Russian one is embedded as a language transform that Windows Installer applies on a Russian Windows.
- The script checks the MSI with the Windows Installer consistency rules (`wix msi validate`) and stops on an error.
- The version comes from `<Version>` in `src/UProx/UProx.csproj`. Bump it before you release an update.
- A release build needs about 1 GB of free disk space.

## Developing without a Proxmox server

`tools/mock_pve.py` is a fake Proxmox VE API over HTTPS with sample data: a node, VMs, a container, storages, tasks, users and RRD charts. It needs Python 3 and a self-signed certificate:

```powershell
openssl req -x509 -newkey rsa:2048 -nodes -keyout key.pem -out cert.pem -days 365 -subj "/CN=localhost"
python tools\mock_pve.py --port 18006 --cert cert.pem --key key.pem
```

Sign in with server `127.0.0.1`, port `18006`, user `root`, realm `pam` and any password. Accept the certificate fingerprint when asked. Add `--pve-version 7.2-3` to play an old server.

File transfers over SFTP need a second mock that serves a folder as the node file system (needs `pip install paramiko`):

```powershell
python tools\mock_pve.py --port 18006 --cert cert.pem --key key.pem --files node
python tools\mock_sftp.py --root node --port 2222 --password mock
```

Then sign in with the password `mock` and set the SSH port to 2222 when the app asks.

To keep test settings apart from your real ones, set a separate data folder before you start the app:

```powershell
$env:UPROX_DATA_DIR = "$PWD\test-data"
.\src\UProx\bin\x64\Debug\net8.0-windows10.0.19041.0\UProx.exe
```

The update check can be tried against a stand-in for the GitHub API. It offers every file of a folder as a release asset, with its SHA-256; for the one-button update the folder needs `UProx-<version>-win-x64-portable.zip` (run a portable copy) or the MSI (run an installed copy). `--bad-digest` tests a wrong checksum:

```powershell
python tools\mock_update.py --dir release-files --version 9.9.9 --port 18080
$env:UPROX_UPDATE_URL = "http://127.0.0.1:18080/latest"
$env:UPROX_UPDATE_NORELAUNCH = "1"   # optional: do not start UProx again after the update
```

## Project structure

| Path | Contents |
|---|---|
| `src/UProx.Core` | Proxmox API client (`ProxmoxClient`), VNC (RFB) client, SFTP file access to nodes, tag styles; no UI dependencies |
| `src/UProx` | The WinUI 3 app (see below) |
| `installer/` | WiX source of the MSI |
| `tools/build-release.ps1` | Builds the MSI and the portable ZIP |
| `tools/msi-languages.ps1` | Merges the English and Russian MSIs into one |
| `tools/mock_pve.py` | Fake Proxmox API for UI testing |
| `tools/mock_sftp.py` | Fake SFTP server for file transfer testing |
| `tools/make-icon.ps1` | Icon generator |
| `docs/screenshots/` | Images used in this README |

Folders inside `src/UProx`:

- `Pages/`: application pages.
- `Views/`: dialogs, the consoles (WebView2 and built-in VNC) and file transfers.
- `Datacenter/`: the datacenter sections, built on shared declarative tables and forms.
- `Localization/`: RU/EN strings.
- `Controls/`: charts, the Markdown renderer with code highlighting, the notes card, the transfer progress bar.
- `ViewModels/`, `Helpers/`: tree items, tag chips, formatting and theme helpers.
- `Services/`: settings, the log and secrets.

### Icons

All icons come from one set: **Segoe Fluent Icons**, the Windows 11 icon font.

- Use `FontIcon` with the default font (`SymbolThemeFontFamily`); do not set `FontFamily` on icons. On Windows 10, which has no Fluent font, WinUI falls back to Segoe MDL2 Assets by itself.
- Do not mix in glyphs from Segoe MDL2 Assets, emoji or hand-drawn paths: they differ in stroke weight and corner shape and stand out next to the others.
- Shared glyphs live in `src/UProx/Helpers/Glyphs.cs`. For example, containers (LXC) are the Fluent cube `F158`, everywhere: the tree, the page header, the Create CT button and menus.
- To pick a glyph, see the [Segoe Fluent Icons list](https://learn.microsoft.com/windows/apps/design/style/segoe-fluent-icons-font).

## Limitations

- The noVNC/xterm.js console needs a password sign-in; with an API token the built-in VNC client is used.
- Snapshots are stored inside the VM disks, not as files, so they cannot be downloaded. Back the guest up and download the backup instead.
- Disks on LVM, ZFS, Ceph RBD or Proxmox Backup Server are block devices or remote data, so they cannot be saved as files either.
- WebAuthn/FIDO2 as a second factor is not supported yet. Use TOTP or an API token instead.
- A few complex wizards are only in the web UI so far: ACME account registration, LDAP and OpenID realm setup, TOTP enrolment with a QR code, PCI and USB mappings. You can view these sections in UProx and delete entries there.

## License

UProx is free software, distributed under the [GNU General Public License v3.0](LICENSE).

---

UProx is an independent project. It is not affiliated with or endorsed by Proxmox Server Solutions GmbH. Proxmox® is a registered trademark of Proxmox Server Solutions GmbH.
