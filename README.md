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
- **Resource tree.** Nodes, VMs, containers and storages, with search, a context menu and auto-refresh.
- **Datacenter.** The full web UI menu, laid out horizontally, with sub-items in a second row:
  - Search, Summary, Notes, Cluster, Ceph, Options, Storage, Backup, Replication;
  - Permissions: ACL, users, API tokens, two-factor, groups, pools, roles, realms;
  - HA, SDN, ACME, Firewall, Metric Server, Resource Mappings, Notifications, Support.

  Tables support add, edit, delete and filter.
- **Create VM and CT.** A one-page wizard: OS or template, disk, CPU and memory, network, and for containers also IPv4/IPv6, DNS, password and SSH keys.
- **Guests.** For VMs and containers:
  - start, shutdown, reboot, stop, pause, reset;
  - an embedded console (noVNC or xterm.js) in a tab or a separate window;
  - IP addresses and RRD charts;
  - hardware and options editing, including network devices (bridge, VLAN, MAC, firewall, rate limit, MTU, and for containers static or DHCP IP, gateway and DNS);
  - snapshots and backups (create, restore, delete), clone, migrate, delete.
- **Nodes.** Load, details, charts, network, services, an embedded Shell, reboot and shutdown, bulk start and stop.
- **Storage.** Usage, content, ISO and template upload.
- **Tasks.** The cluster task log with a live task log and a stop button.
- **Interface.** Russian and English, light and dark themes, both switchable in Settings.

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
| `UProx-<version>-win-x64.msi` | **Installer.** Installs for the current user to `%LOCALAPPDATA%\Programs\UProx`; **no administrator rights are needed**. It adds a Start menu shortcut and an entry in *Apps & features*. Installing a newer version upgrades in place. |
| `UProx-<version>-win-x64-portable.zip` | **Portable.** Unzip anywhere, e.g. to a USB stick, and run `UProx\UProx.exe`. Settings, the log and the WebView2 cache stay in the `Data` folder next to the exe. |

**Requirements**

- Windows 10 1809 (build 17763) or later, or Windows 11; x64 or ARM64.
- Microsoft Edge WebView2 Runtime, for the embedded console only. Windows 11 already has it.
- Nothing else: .NET and the Windows App SDK are bundled.

**Silent install** for scripted deployment:

```powershell
msiexec /i UProx-0.1.0-win-x64.msi /qn
msiexec /x UProx-0.1.0-win-x64.msi /qn
```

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
| `-Culture en-US` | English installer UI. The default is `ru-RU`. The app itself is bilingual either way. |
| `-SkipPortable`, `-SkipMsi` | Build only one of the two packages. |
| `-KeepPublish` | Keep the unpacked app in `dist\publish-<rid>\UProx`. |

- The installer is built with [WiX Toolset 5](https://wixtoolset.org/). It is a local dotnet tool (`.config/dotnet-tools.json`): the script runs `dotnet tool restore` and adds the WiX extensions itself, so nothing has to be installed by hand.
- The package is described in `installer/UProx.wxs`, and its texts are in `installer/*.wxl`.
- The version comes from `<Version>` in `src/UProx/UProx.csproj`. Bump it before you release an update.
- A release build needs about 1 GB of free disk space.

## Developing without a Proxmox server

`tools/mock_pve.py` is a fake Proxmox VE API over HTTPS with sample data: a node, VMs, a container, storages, tasks, users and RRD charts. It needs Python 3 and a self-signed certificate:

```powershell
openssl req -x509 -newkey rsa:2048 -nodes -keyout key.pem -out cert.pem -days 365 -subj "/CN=localhost"
python tools\mock_pve.py --port 18006 --cert cert.pem --key key.pem
```

Sign in with server `127.0.0.1`, port `18006`, user `root`, realm `pam` and any password. Accept the certificate fingerprint when asked.

To keep test settings apart from your real ones, set a separate data folder before you start the app:

```powershell
$env:UPROX_DATA_DIR = "$PWD\test-data"
.\src\UProx\bin\x64\Debug\net8.0-windows10.0.19041.0\UProx.exe
```

## Project structure

| Path | Contents |
|---|---|
| `src/UProx.Core` | Proxmox API client (`ProxmoxClient`) with no UI dependencies |
| `src/UProx` | The WinUI 3 app (see below) |
| `installer/` | WiX source of the MSI |
| `tools/build-release.ps1` | Builds the MSI and the portable ZIP |
| `tools/mock_pve.py` | Fake Proxmox API for UI testing |
| `tools/make-icon.ps1` | Icon generator |
| `docs/screenshots/` | Images used in this README |

Folders inside `src/UProx`:

- `Pages/`: application pages.
- `Views/`: dialogs and the console.
- `Datacenter/`: the datacenter sections, built on shared declarative tables and forms.
- `Localization/`: RU/EN strings.
- `Controls/`: the line chart control.
- `Services/`: settings, the log and secrets.

## Limitations

- The embedded console needs a password sign-in. Proxmox does not allow the web console with an API token.
- WebAuthn/FIDO2 as a second factor is not supported yet. Use TOTP or an API token instead.
- A few complex wizards are only in the web UI so far: ACME account registration, LDAP and OpenID realm setup, TOTP enrolment with a QR code, PCI and USB mappings. You can view these sections in UProx and delete entries there.

## License

UProx is free software, distributed under the [GNU General Public License v3.0](LICENSE).

---

UProx is an independent project. It is not affiliated with or endorsed by Proxmox Server Solutions GmbH. Proxmox® is a registered trademark of Proxmox Server Solutions GmbH.
