"""
Minimal fake Proxmox VE API for UI testing without a real server.

    python tools/mock_pve.py --cert cert.pem --key key.pem --port 8006

Login: root@pam / any password. Implements the endpoints UProx uses with
plausible sample data (one node "pve", two VMs, one container, two storages).
Not a Proxmox emulator: actions just create fake finished tasks.
"""
import argparse
import base64
import hashlib
import json
import os
import struct
import subprocess
import threading
import math
import random
import re
import ssl
import time
import urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

START = int(time.time())
PVE_VERSION = "9.1.2"
TICKET = "PVE:root@pam:6ADA0000::mockticket"
CSRF = "6ADA0000:mockcsrf"

guests = {
    100: {"type": "qemu", "name": "web01", "status": "running", "maxmem": 4 << 30, "maxdisk": 32 << 30, "cpus": 2, "tags": "prod;web"},
    101: {"type": "qemu", "name": "win11", "status": "stopped", "maxmem": 8 << 30, "maxdisk": 64 << 30, "cpus": 4, "tags": "test;windows"},
    200: {"type": "lxc", "name": "dns", "status": "running", "maxmem": 512 << 20, "maxdisk": 8 << 30, "cpus": 1, "tags": "infra"},
}
snapshots = {100: [{"name": "before_update", "description": "Before the nginx upgrade", "snaptime": START - 86400, "vmstate": 0}]}
tasks = []


def add_task(typ, vid, status="OK"):
    upid = f"UPID:pve:0000{random.randint(1000, 9999)}:00AA0000:{int(time.time()):08X}:{typ}:{vid}:root@pam:"
    tasks.insert(0, {"upid": upid, "node": "pve", "type": typ, "id": str(vid), "user": "root@pam",
                     "starttime": int(time.time()), "endtime": int(time.time()) + 1, "status": status})
    return upid


add_task("qmstart", 100)
add_task("vzdump", 200)
add_task("qmstart", 101, "start failed: QEMU exited with code 1")


configs = {}
pending_cfg = {}  # vid -> {key: new value, or None to delete}; applied on the next start/stop/reboot
created = []


def default_config(vid, g):
    if g["type"] == "qemu":
        return {"name": g["name"], "memory": str(g["maxmem"] >> 20), "cores": g["cpus"], "sockets": 1, "cpu": "x86-64-v2-AES",
                "scsi0": f"local-lvm:vm-{vid}-disk-0,iothread=1,size=32G", "net0": "virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,firewall=1",
                "ide2": "local:iso/debian-13.1.0-amd64-netinst.iso,media=cdrom", "ostype": "l26", "boot": "order=scsi0;ide2;net0",
                "scsihw": "virtio-scsi-single", "onboot": 1, "agent": "1", "bios": "ovmf", "machine": "q35",
                "efidisk0": f"local-lvm:vm-{vid}-disk-1,efitype=4m,size=4M", "description": "nginx reverse proxy\nhttps://web01.lan",
                "unused0": f"local-lvm:vm-{vid}-disk-2", "serial0": "socket", "smbios1": "uuid=6f1c3a52-6b8e-4d4e-9a55-0c4e5b0e7a11",
                "digest": "abc", "tags": g["tags"]}
    return {"hostname": g["name"], "memory": 512, "swap": 512, "cores": 1, "rootfs": f"local-lvm:vm-{vid}-disk-0,size=8G",
            "net0": "name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:01,ip=dhcp,type=veth", "ostype": "debian", "arch": "amd64", "unprivileged": 1,
            "features": "nesting=1", "onboot": 1, "digest": "abc", "tags": g["tags"],
            "mp0": f"local-lvm:vm-{vid}-disk-1,mp=/srv/data,backup=1,size=20G"}


def resources():
    t = time.time()
    out = [{"id": "node/pve", "type": "node", "node": "pve", "status": "online", "cpu": 0.12 + 0.05 * math.sin(t / 10),
            "maxcpu": 8, "mem": 9 << 30, "maxmem": 32 << 30, "disk": 12 << 30, "maxdisk": 100 << 30, "uptime": int(t) - START + 86400 * 3}]
    for vid, g in guests.items():
        run = g["status"] == "running"
        out.append({"id": f"{g['type']}/{vid}", "type": g["type"], "node": "pve", "vmid": vid, "name": g["name"], "status": g["status"],
                    "cpu": 0.03 + 0.02 * math.sin(t / 7 + vid) if run else 0, "maxcpu": g["cpus"], "mem": g["maxmem"] // 3 if run else 0,
                    "maxmem": g["maxmem"], "disk": g["maxdisk"] // 4 if g["type"] == "lxc" else 0, "maxdisk": g["maxdisk"],
                    "uptime": int(t) - START + 3600 if run else 0, "template": 0, "tags": g["tags"]})
    out.append({"id": "storage/pve/local", "type": "storage", "node": "pve", "storage": "local", "status": "available",
                "plugintype": "dir", "content": "iso,vztmpl,backup,import", "disk": 12 << 30, "maxdisk": 100 << 30, "shared": 0})
    out.append({"id": "storage/pve/local-lvm", "type": "storage", "node": "pve", "storage": "local-lvm", "status": "available",
                "plugintype": "lvmthin", "content": "images,rootdir", "disk": 275 << 30, "maxdisk": 350 << 30, "shared": 0})
    return out


def rrd(kind):
    now = int(time.time())
    pts = []
    for i in range(70):
        t = now - (70 - i) * 60
        w = math.sin(i / 6)
        if kind == "node":
            pts.append({"time": t, "cpu": 0.1 + 0.05 * w, "iowait": 0.01 + 0.005 * w, "loadavg": 0.8 + 0.3 * w, "maxcpu": 8,
                        "memused": (9 + w) * (1 << 30), "memtotal": 32 << 30, "netin": 20000 + 8000 * w, "netout": 9000 + 4000 * w})
        elif kind == "storage":
            pts.append({"time": t, "used": (12 + i / 70) * (1 << 30), "total": 100 << 30})
        else:
            pts.append({"time": t, "cpu": 0.05 + 0.03 * w, "maxmem": 4 << 30, "mem": (1.3 + 0.2 * w) * (1 << 30),
                        "netin": 5000 + 2000 * w, "netout": 3000 + 1000 * w, "diskread": 1e5 + 5e4 * w, "diskwrite": 2e5 + 1e5 * w})
    return pts

# ---- Datacenter collections (in-memory CRUD) ----
node_config = {"description": "## pve\n\n- **CPU:** Ryzen 7 5800X\n- **RAM:** 32 GiB\n- [ ] replace the NVMe\n- [x] update BIOS\n\n| Disk | Size |\n|------|-----:|\n| nvme0 | 1 TB |\n| sda | 4 TB |\n\nDocs: https://pve.proxmox.com/wiki/"}
options = {"keyboard": "en-us", "console": "html5", "tag-style": "color-map=prod:D93025:FFFFFF,shape=full", "description": "Homelab cluster.\nBackups: every night at 21:00 to local."}
fw_options = {"enable": 0, "policy_in": "DROP", "policy_out": "ACCEPT"}
COLL = {
    "storage": ("storage", [{"storage": "local", "type": "dir", "path": "/var/lib/vz", "content": "iso,vztmpl,backup,import"},
                            {"storage": "local-lvm", "type": "lvmthin", "vgname": "pve", "thinpool": "data", "content": "images,rootdir"}]),
    "cluster/backup": ("id", [{"id": "backup-1a2b", "type": "vzdump", "schedule": "21:00", "storage": "local", "all": 1, "mode": "snapshot",
                               "compress": "zstd", "enabled": 1, "next-run": 0, "comment": "nightly"}]),
    "cluster/replication": ("id", []),
    "access/users": ("userid", [{"userid": "root@pam", "enable": 1, "expire": 0, "email": "root@localhost", "firstname": "", "lastname": "",
                                 "tokens": [{"tokenid": "uprox", "privsep": 0, "expire": 0, "comment": "test"}]},
                                {"userid": "ivan@pve", "enable": 1, "expire": 0, "groups": "admins", "firstname": "Ivan", "lastname": "Petrov", "tokens": []}]),
    "access/groups": ("groupid", [{"groupid": "admins", "users": "ivan@pve", "comment": "Administrators"}]),
    "pools": ("poolid", [{"poolid": "prod", "comment": "Production"}]),
    "access/roles": ("roleid", [{"roleid": "Administrator", "special": 1, "privs": "Sys.Audit,VM.Allocate,..."},
                                {"roleid": "PVEAuditor", "special": 1, "privs": "Sys.Audit,VM.Audit"},
                                {"roleid": "Operators", "special": 0, "privs": "VM.PowerMgmt,VM.Console"}]),
    "cluster/ha/resources": ("sid", [{"sid": "vm:100", "state": "started", "max_restart": 1, "max_relocate": 1}]),
    "cluster/ha/groups": ("group", []),
    "cluster/sdn/zones": ("zone", [{"zone": "lan", "type": "simple", "ipam": "pve"}]),
    "cluster/sdn/vnets": ("vnet", [{"vnet": "vnet1", "zone": "lan", "alias": "test"}]),
    "cluster/sdn/controllers": ("controller", []),
    "cluster/sdn/ipams": ("ipam", [{"ipam": "pve", "type": "pve"}]),
    "cluster/acme/account": ("name", [{"name": "default"}]),
    "cluster/acme/plugins": ("plugin", [{"plugin": "standalone", "type": "standalone"}]),
    "cluster/firewall/rules": ("pos", [{"pos": 0, "type": "in", "action": "ACCEPT", "macro": "SSH", "enable": 1, "comment": "ssh"},
                                       {"pos": 1, "type": "in", "action": "ACCEPT", "proto": "tcp", "dport": "8006", "enable": 1}]),
    "cluster/firewall/groups": ("group", []),
    "cluster/firewall/aliases": ("name", [{"name": "lan", "cidr": "192.168.1.0/24"}]),
    "cluster/firewall/ipset": ("name", []),
    "cluster/metrics/server": ("id", []),
    "cluster/mapping/pci": ("id", []),
    "cluster/mapping/usb": ("id", []),
    "cluster/mapping/dir": ("id", []),
    "cluster/notifications/targets": ("name", [{"name": "mail-to-root", "type": "sendmail", "origin": "builtin", "comment": "Send mails to root@pam"}]),
    "cluster/notifications/matchers": ("name", [{"name": "default-matcher", "target": "mail-to-root", "origin": "builtin"}]),
}
acl = [{"path": "/", "type": "user", "ugid": "ivan@pve", "roleid": "PVEAuditor", "propagate": 1}]
COLL["nodes/pve/firewall/rules"] = ("pos", [{"pos": 0, "type": "in", "action": "ACCEPT", "macro": "SSH", "enable": 1, "comment": "node ssh"}])

# ---- Node menu (System, Updates, Firewall, Disks, ...) ----
net_ifaces = [{"iface": "vmbr0", "type": "bridge", "active": 1, "autostart": 1, "cidr": "192.168.1.10/24", "gateway": "192.168.1.1",
               "bridge_ports": "enp3s0", "bridge_vlan_aware": 0, "comments": "LAN"},
              {"iface": "enp3s0", "type": "eth", "active": 1, "autostart": 1}]
node_dns = {"search": "home.lan", "dns1": "192.168.1.1", "dns2": "1.1.1.1"}
node_hosts = {"data": "127.0.0.1 localhost.localdomain localhost\n192.168.1.10 pve.home.lan pve\n", "digest": "h1"}
node_time = {"timezone": "Europe/Moscow"}
node_fw_options = {"enable": 1, "log_level_in": "nolog"}
apt_updates = [{"Package": "pve-manager", "OldVersion": "9.1.2", "Version": "9.1.3", "Title": "Proxmox Virtual Environment Management Tools", "Priority": "optional"},
               {"Package": "proxmox-kernel-6.14", "OldVersion": "6.14.8-2", "Version": "6.14.11-1", "Title": "Latest Proxmox Kernel Image", "Priority": "optional"}]
apt_repos = [{"Types": ["deb"], "URIs": ["http://deb.debian.org/debian"], "Suites": ["trixie", "trixie-updates"], "Components": ["main", "contrib"], "Enabled": True, "FileType": "sources"},
             {"Types": ["deb"], "URIs": ["https://enterprise.proxmox.com/debian/pve"], "Suites": ["trixie"], "Components": ["pve-enterprise"], "Enabled": False, "FileType": "sources"}]
node_disks = [{"devpath": "/dev/nvme0n1", "type": "nvme", "used": "LVM", "size": 1000204886016, "gpt": 1, "model": "Samsung SSD 980 PRO 1TB", "serial": "S5GXNX0R123456", "health": "PASSED", "wearout": 97},
              {"devpath": "/dev/sda", "type": "hdd", "used": "", "size": 4000787030016, "gpt": 0, "model": "WDC WD40EFRX-68N32N0", "serial": "WD-WCC7K1234567", "health": "PASSED", "wearout": "N/A"}]


def coll_route(m, p, f):
    """Returns (handled, data, code, reason)."""
    for base, (key, rows) in COLL.items():
        if p == base:
            if m == "GET":
                return True, rows, 200, None
            if m == "POST":
                f = dict(f)
                if key == "pos":
                    f["pos"] = len(rows)
                rows.append(f)
                return True, None, 200, None
        if p.startswith(base + "/"):
            ident = p[len(base) + 1:].split("/")[0]
            row = next((r for r in rows if str(r.get(key)) == ident), None)
            if m == "POST" and base == "cluster/metrics/server":
                rows.append(dict(f, id=ident))
                return True, None, 200, None
            if row is None:
                return True, None, 500, f"no such entry '{ident}'"
            if m == "GET":
                return True, row, 200, None
            if m == "PUT":
                for k in f.get("delete", "").split(","):
                    row.pop(k, None)
                row.update({k: v for k, v in f.items() if k not in ("delete", "digest")})
                return True, None, 200, None
            if m == "DELETE":
                rows.remove(row)
                return True, None, 200, None
    return False, None, 0, None


# ---------------------------------------------------------------- VNC console (vncproxy + vncwebsocket)

def _apl(section, package, version, headline, arch="amd64", ext="tar.zst", osname=None):
    name = f"{package}_{version}_{arch}.{ext}" if osname is None else f"{osname}-{package}_{version}_{arch}.{ext}"
    host = "http://download.proxmox.com/images"
    return {"template": name, "type": "lxc", "package": package, "version": version, "architecture": arch, "headline": headline,
            "description": headline, "os": osname or package.split("-")[0], "section": section, "infopage": "https://pve.proxmox.com/wiki/Linux_Container",
            "location": f"{host}/{section}/{name}", "source": host, "sha512sum": "0" * 128}


# Container template catalog (GET aplinfo); unordered, as the real API returns it.
APLINFO = [
    _apl("turnkeylinux", "nextcloud", "18.1-1", "TurnKey Nextcloud", ext="tar.gz", osname="debian-12-turnkey"),
    _apl("system", "debian-13-standard", "13.1-2", "Debian 13 Trixie (standard)"),
    _apl("system", "ubuntu-24.04-standard", "24.04-2", "Ubuntu 24.04 Noble (standard)"),
    _apl("system", "alpine-3.22-default", "20250617", "LXC default image for alpine 3.22 (20250617)", ext="tar.xz"),
    _apl("system", "debian-13-standard", "13.1-2", "Debian 13 Trixie (standard)", arch="arm64"),
    _apl("mail", "proxmox-mail-gateway-9.0-standard", "9.0-1", "Proxmox Mail Gateway 9.0"),
    _apl("system", "debian-12-standard", "12.12-1", "Debian 12 Bookworm (standard)"),
    _apl("system", "fedora-42-default", "20250428", "LXC default image for fedora 42 (20250428)", ext="tar.xz"),
    _apl("system", "archlinux-base", "20240911-1", "ArchLinux base image."),
    _apl("system", "rockylinux-10-default", "20251001", "LXC default image for rockylinux 10 (20251001)", ext="tar.xz"),
    _apl("turnkeylinux", "wordpress", "18.2-1", "TurnKey WordPress", ext="tar.gz", osname="debian-12-turnkey"),
    _apl("turnkeylinux", "gitea", "18.0-1", "TurnKey Gitea", ext="tar.gz", osname="debian-12-turnkey"),
]

downloads = {}  # upid -> (start, length, url, path) of simulated download-url tasks
DOWNLOAD_SECONDS = 15
FILES = None  # directory that stands for the node's root file system (shared with the SFTP mock)
upload_events = []
VNC_PASSWORD = "mockvnc1"
vnc_events = []  # keys and pointer events received, for tests (GET mock/vnc)


def _des_vnc(challenge, password):
    """VNC auth response via the openssl CLI (Python has no DES); None when openssl is missing."""
    key = bytes(int(f"{b:08b}"[::-1], 2) for b in password.encode("latin-1")[:8].ljust(8, b"\0"))
    try:
        out = subprocess.run(["openssl", "enc", "-des-ecb", "-K", key.hex(), "-nopad", "-provider", "legacy", "-provider", "default"],
                             input=challenge, capture_output=True, timeout=10)
        return out.stdout if out.returncode == 0 and len(out.stdout) == 16 else None
    except OSError:
        return None


class WS:
    """Server side of a WebSocket on top of the HTTP handler's raw streams."""

    def __init__(self, rfile, wfile):
        self.r, self.w, self.buf = rfile, wfile, b""
        self.lock = threading.Lock()

    def _frame(self):
        b0, b1 = self.r.read(2)
        op, ln = b0 & 15, b1 & 127
        if ln == 126:
            ln = struct.unpack(">H", self.r.read(2))[0]
        elif ln == 127:
            ln = struct.unpack(">Q", self.r.read(8))[0]
        mask = self.r.read(4) if b1 & 128 else b"\0\0\0\0"
        data = bytes(c ^ mask[i % 4] for i, c in enumerate(self.r.read(ln)))
        if op == 8:
            raise EOFError
        return data if op in (0, 2) else b""

    def read(self, n):
        while len(self.buf) < n:
            self.buf += self._frame()
        d, self.buf = self.buf[:n], self.buf[n:]
        return d

    def send(self, data):
        n = len(data)
        hdr = bytes([0x82]) + (bytes([n]) if n < 126 else bytes([126]) + struct.pack(">H", n) if n < 65536 else bytes([127]) + struct.pack(">Q", n))
        with self.lock:
            self.w.write(hdr + data)
            self.w.flush()


def _raw_rect(x, y, w, h, px):
    return struct.pack(">HHHHi", x, y, w, h, 0) + px


def _screen(w, h, title):
    """Dark 'console' with a blue title bar and a few grey text-like lines (BGRX)."""
    row_bg = bytes([0x20, 0x1c, 0x1a, 0]) * w
    rows = []
    for y in range(h):
        if y < 28:
            rows.append(bytes([0x90, 0x50, 0x20, 0]) * w)
        elif 40 <= y < 400 and y % 24 < 12:
            ln = (y // 24 * 7919) % (w - 120) + 60
            rows.append(bytes([0xc0, 0xc0, 0xc0, 0]) * ln + row_bg[ln * 4:])
        else:
            rows.append(row_bg)
    return b"".join(rows)


def serve_vnc(handler, kind, vid):
    key = handler.headers.get("Sec-WebSocket-Key", "")
    accept = base64.b64encode(hashlib.sha1((key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").encode()).digest()).decode()
    handler.send_response(101, "Switching Protocols")
    handler.send_header("Upgrade", "websocket")
    handler.send_header("Connection", "Upgrade")
    handler.send_header("Sec-WebSocket-Accept", accept)
    if "binary" in (handler.headers.get("Sec-WebSocket-Protocol") or ""):
        handler.send_header("Sec-WebSocket-Protocol", "binary")
    handler.end_headers()
    handler.wfile.flush()
    handler.close_connection = True
    ws = WS(handler.rfile, handler.wfile)
    try:
        ws.send(b"RFB 003.008\n")
        ws.read(12)
        if kind == "qemu":  # qemu: classic VNC password auth
            ws.send(bytes([1, 2]))
            ws.read(1)
            ch = os.urandom(16)
            ws.send(ch)
            resp = ws.read(16)
            want = _des_vnc(ch, VNC_PASSWORD)
            ok = want is None or resp == want
        else:  # vncterm: VeNCrypt Plain without TLS
            ws.send(bytes([1, 19]))
            ws.read(1)
            ws.send(bytes([0, 2]))
            ws.read(2)
            ws.send(bytes([0, 1]) + struct.pack(">I", 256))
            ws.read(4)
            ul, pl = struct.unpack(">II", ws.read(8))
            ws.read(ul)
            ok = ws.read(pl).decode() == VNC_PASSWORD
        if not ok:
            msg = b"Authentication failed"
            ws.send(struct.pack(">II", 1, len(msg)) + msg)
            return
        ws.send(struct.pack(">I", 0))
        ws.read(1)
        w, h = (1024, 768) if kind == "qemu" else (720, 400)
        name = (f"VM {vid}" if kind == "qemu" else f"CT {vid}" if kind == "lxc" else "pve shell").encode()
        pf = struct.pack(">BBBBHHHBBB3x", 32, 24, 0, 1, 255, 255, 255, 16, 8, 0)
        ws.send(struct.pack(">HH", w, h) + pf + struct.pack(">I", len(name)) + name)
        screen = _screen(w, h, name)
        cursor = [0]
        pending = []
        while True:
            t = ws.read(1)[0]
            if t == 0:
                ws.read(19)
            elif t == 2:
                ws.read(1)
                n = struct.unpack(">H", ws.read(2))[0]
                encs = struct.unpack(">%di" % n, ws.read(4 * n))
                vnc_events.append({"encodings": list(encs)})
            elif t == 3:
                inc, x, y, rw, rh = struct.unpack(">BHHHH", ws.read(9))
                if not inc:
                    ws.send(bytes([0, 0]) + struct.pack(">H", 1) + _raw_rect(0, 0, w, h, screen))
                elif pending:
                    rects, pending[:] = list(pending), []
                    ws.send(bytes([0, 0]) + struct.pack(">H", len(rects)) + b"".join(rects))
                else:
                    time.sleep(0.05)
                    # Hextile rect with only a background colour: a blinking cursor block
                    on = int(time.time() * 2) % 2
                    color = bytes([0xe0, 0xe0, 0xe0, 0]) if on else bytes([0x20, 0x1c, 0x1a, 0])
                    cx = 60 + (cursor[0] % 60) * 10
                    ws.send(bytes([0, 0]) + struct.pack(">H", 1) + struct.pack(">HHHHi", cx, 420, 8, 14, 5) + bytes([2]) + color)
            elif t == 4:
                down, ks = struct.unpack(">B2xI", ws.read(7))
                vnc_events.append({"key": ks, "down": down})
                if down:
                    cursor[0] += 1
                    cx = 60 + ((cursor[0] - 1) % 60) * 10
                    pending.append(_raw_rect(cx, 420, 8, 14, bytes([0x40, 0xd0, 0x60, 0]) * (8 * 14)))
            elif t == 5:
                mask, x, y = struct.unpack(">BHH", ws.read(5))
                if mask:
                    vnc_events.append({"pointer": [x, y], "buttons": mask})
            elif t == 6:
                ws.read(3)
                ws.read(struct.unpack(">I", ws.read(4))[0])
            else:
                return
    except (EOFError, ConnectionError, OSError, ValueError):
        return


class H(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):
        print("%s %s" % (self.command, self.path))

    def send(self, data, code=200, reason=None):
        body = json.dumps({"data": data}).encode()
        self.send_response(code, reason)
        self.send_header("Content-Type", "application/json;charset=UTF-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def authed(self):
        return "PVEAuthCookie=" in (self.headers.get("Cookie") or "") or (self.headers.get("Authorization") or "").startswith("PVEAPIToken=")

    def upload(self, storage):
        n = int(self.headers.get("Content-Length") or 0)
        body = self.rfile.read(n)
        boundary = self.headers.get("Content-Type", "").split("boundary=")[-1].strip('"').encode()
        fields, filename, data = {}, None, b""
        for part in body.split(b"--" + boundary):
            head, _, val = part.partition(b"\r\n\r\n")
            if not val:
                continue
            val = val[:-2] if val.endswith(b"\r\n") else val
            name = re.search(rb'name="?([^";\r\n]+)', head)
            fn = re.search(rb'filename="?([^";\r\n]+)', head)
            if fn:
                filename, data = fn.group(1).decode(), val
            elif name:
                fields[name.group(1).decode()] = val.decode()
        content = fields.get("content")
        rel = {"iso": "template/iso", "vztmpl": "template/cache", "import": "import"}.get(content)
        if rel is None or not filename:
            return self.send(None, 400, "bad upload")
        if FILES:
            os.makedirs(os.path.join(FILES, "var/lib/vz", rel), exist_ok=True)
            with open(os.path.join(FILES, "var/lib/vz", rel, filename), "wb") as fh:
                fh.write(data)
        upload_events.append({"op": "upload", "content": content, "filename": filename, "size": len(data)})
        return self.send(add_task("imgcopy", storage))

    def form(self):
        n = int(self.headers.get("Content-Length") or 0)
        return dict(urllib.parse.parse_qsl(self.rfile.read(n).decode())) if n else {}

    def route(self):
        u = urllib.parse.urlparse(self.path)
        p = urllib.parse.unquote(u.path)
        q = dict(urllib.parse.parse_qsl(u.query))
        m = self.command
        if not p.startswith("/api2/json/"):
            body = b"<html><body style='font-family:sans-serif;background:#222;color:#eee'><h2>Mock console</h2></body></html>"
            self.send_response(200)
            self.send_header("Content-Type", "text/html")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
            return
        p = p[len("/api2/json/"):].strip("/")
        if m == "POST" and p.startswith("nodes/pve/storage/") and p.endswith("/upload"):
            return self.upload(p.split("/")[3])
        f = self.form() if m in ("POST", "PUT") else {}

        if p == "access/domains":
            return self.send([{"realm": "pam", "type": "pam", "comment": "Linux PAM standard authentication"},
                              {"realm": "pve", "type": "pve", "comment": "Proxmox VE authentication server", "default": 1}])
        if p == "access/ticket" and m == "POST":
            if f.get("username") != "root@pam":
                return self.send(None, 401, "authentication failure")
            return self.send({"ticket": TICKET, "CSRFPreventionToken": CSRF, "username": "root@pam"})
        if not self.authed():
            return self.send(None, 401, "No ticket")
        if m != "GET" and self.headers.get("CSRFPreventionToken") != CSRF and "PVEAPIToken" not in (self.headers.get("Authorization") or ""):
            return self.send(None, 401, "Permission denied - invalid csrf token")

        if p == "version":
            return self.send({"version": PVE_VERSION, "release": PVE_VERSION.rsplit(".", 1)[0], "repoid": "3cd4a1b5e8f0a2c1"})
        if p == "cluster/resources":
            res = resources()
            if q.get("type") == "sdn":
                return self.send([{"id": "sdn/pve/lan", "type": "sdn", "sdn": "lan", "node": "pve", "status": "ok"}])
            return self.send(res)
        if p == "cluster/status":
            return self.send([{"type": "node", "name": "pve", "online": 1, "local": 1, "nodeid": 0, "ip": "127.0.0.1"}])
        if p == "cluster/tasks":
            return self.send(tasks[:50])
        if p == "cluster/nextid":
            return self.send(str(max(guests) + 1))
        if p == "nodes/pve/status" and m == "GET":
            return self.send({"cpu": 0.12, "wait": 0.01, "uptime": 300000, "loadavg": ["0.81", "0.74", "0.69"],
                              "cpuinfo": {"model": "AMD Ryzen 7 5800X 8-Core Processor", "cpus": 16, "sockets": 1, "cores": 8},
                              "memory": {"total": 32 << 30, "used": 9 << 30, "free": 23 << 30},
                              "swap": {"total": 8 << 30, "used": 0, "free": 8 << 30},
                              "rootfs": {"total": 100 << 30, "used": 12 << 30, "avail": 88 << 30, "free": 88 << 30},
                              "kversion": "Linux 6.14.8-2-pve #1 SMP PREEMPT_DYNAMIC", "pveversion": "pve-manager/9.1.2/3cd4a1b5e8f0a2c1",
                              "boot-info": {"mode": "efi", "secureboot": 0},
                              "current-kernel": {"sysname": "Linux", "release": "6.14.8-2-pve", "version": "#1 SMP PREEMPT_DYNAMIC", "machine": "x86_64"}})
        if p == "nodes/pve/rrddata":
            return self.send(rrd("node"))
        if p == "nodes/pve/network" and m == "GET":
            return self.send(net_ifaces)
        if p == "nodes/pve/services":
            return self.send([{"service": "pveproxy", "name": "pveproxy", "desc": "PVE API Proxy Server", "state": "running", "active-state": "active"},
                              {"service": "pvedaemon", "name": "pvedaemon", "desc": "PVE API Daemon", "state": "running", "active-state": "active"},
                              {"service": "postfix", "name": "postfix", "desc": "Postfix Mail Transport Agent", "state": "stopped", "active-state": "inactive"}])
        if p == "nodes/pve/capabilities/qemu/machines":
            return self.send([{"id": f"pc-{t}-{v}", "type": t, "version": v} for t in ("q35", "i440fx") for v in ("10.1", "10.0", "9.2")])
        if p == "nodes/pve/storage":
            sts = [{"storage": "local", "type": "dir", "content": "iso,vztmpl,backup,images", "active": 1, "enabled": 1, "avail": 88 << 30, "total": 100 << 30, "used": 12 << 30},
                   {"storage": "local-lvm", "type": "lvmthin", "content": "images,rootdir", "active": 1, "enabled": 1, "avail": 310 << 30, "total": 350 << 30, "used": 40 << 30}]
            if q.get("content"):
                sts = [x for x in sts if q["content"] in x["content"].split(",")]
            return self.send(sts)
        if p in ("nodes/pve/qemu", "nodes/pve/lxc") and m == "POST":
            vid = int(f["vmid"])
            if vid in guests:
                return self.send(None, 500, f"VM {vid} already exists")
            typ = p.split("/")[-1]
            guests[vid] = {"type": typ, "name": f.get("name") or f.get("hostname") or f"guest{vid}", "status": "running" if f.get("start") == "1" else "stopped",
                           "maxmem": int(f.get("memory", 512)) << 20, "maxdisk": 8 << 30, "cpus": int(f.get("cores", 1)), "tags": ""}
            configs[vid] = {k: v for k, v in f.items() if k not in ("vmid", "password", "start", "ssh-public-keys")}
            created.append({"path": p, **f})
            return self.send(add_task("qmcreate" if typ == "qemu" else "vzcreate", vid))
        if p == "mock/created":
            return self.send(created)
        if p == "mock/vnc":
            return self.send(vnc_events)
        if (p.endswith("/vncproxy") or p == "nodes/pve/vncshell") and m == "POST":
            kind = "shell" if p.endswith("vncshell") else p.split("/")[2]
            vid = "" if kind == "shell" else p.split("/")[3]
            return self.send({"port": "5900", "user": "root@pam", "cert": "", "password": VNC_PASSWORD,
                              "ticket": f"{VNC_PASSWORD}:PVEVNC:6ADA0000::mock", "upid": add_task("vncproxy" if kind != "shell" else "vncshell", vid or "pve")})
        if p.endswith("/vncwebsocket") and m == "GET":
            if q.get("port") != "5900" or not q.get("vncticket", "").startswith(VNC_PASSWORD + ":"):
                return self.send(None, 401, "invalid vnc ticket")
            kind = "shell" if p == "nodes/pve/vncwebsocket" else p.split("/")[2]
            return serve_vnc(self, kind, p.split("/")[3] if kind != "shell" else "")
        if p == "nodes/pve/vzdump/extractconfig":
            vol = q.get("volume", "")
            if "qemu" in vol:
                return self.send("boot: order=scsi0;net0\ncores: 2\nmemory: 4096\nname: web01\nnet0: virtio=BC:24:11:00:00:01,bridge=vmbr0\nostype: l26\nscsi0: local-lvm:vm-100-disk-0,size=32G\n#qmdump#map:scsi0:drive-scsi0:local-lvm:raw:\n")
            return self.send("arch: amd64\ncores: 1\nhostname: dns\nmemory: 512\nnet0: name=eth0,bridge=vmbr0,ip=dhcp\nostype: debian\nrootfs: local-lvm:vm-200-disk-0,size=8G\n")
        if p == "nodes/pve/query-url-metadata":
            fn = urllib.parse.urlparse(q.get("url", "")).path.rsplit("/", 1)[-1]
            return self.send({"filename": fn, "size": 663748608, "mimetype": "application/x-iso9660-image"})
        if p == "mock/uploads":
            return self.send(upload_events)
        if p == "nodes/pve/aplinfo":
            if m == "GET":
                return self.send(APLINFO)
            apl = next((a for a in APLINFO if a["template"] == f.get("template")), None)
            if apl is None:
                return self.send(None, 400, "Parameter verification failed. template: no such template")
            if FILES:
                os.makedirs(os.path.join(FILES, "var/lib/vz/template/cache"), exist_ok=True)
                with open(os.path.join(FILES, "var/lib/vz/template/cache", apl["template"]), "wb") as fh:
                    fh.write(os.urandom(1 << 20))
            upload_events.append({"op": "aplinfo", **f})
            upid = add_task("download", apl["template"])
            downloads[upid] = (time.time(), 130 << 20, apl["location"], f"/var/lib/vz/template/cache/{apl['template']}")
            return self.send(upid)
        if p.startswith("nodes/pve/storage/"):
            parts = p.split("/")
            st = parts[3]
            if len(parts) == 5 and parts[4] == "status":
                return self.send({"type": "dir", "content": "iso,backup", "total": 100 << 30, "used": 12 << 30, "avail": 88 << 30, "active": 1, "enabled": 1})
            if len(parts) == 5 and parts[4] == "rrddata":
                return self.send(rrd("storage"))
            if len(parts) == 5 and parts[4] == "download-url" and m == "POST":
                rel = {"iso": "template/iso", "vztmpl": "template/cache", "import": "import"}[f["content"]]
                if FILES:
                    os.makedirs(os.path.join(FILES, "var/lib/vz", rel), exist_ok=True)
                    with open(os.path.join(FILES, "var/lib/vz", rel, f["filename"]), "wb") as fh:
                        fh.write(os.urandom(1 << 20))
                upload_events.append({"op": "download-url", **f})
                upid = add_task("download", st)
                downloads[upid] = (time.time(), 663748608, f["url"], f"/var/lib/vz/{rel}/{f['filename']}")
                return self.send(upid)
            if len(parts) >= 6 and parts[4] == "content" and m == "PUT":
                upload_events.append({"op": "update-volume", "volume": "/".join(parts[5:]), **f})
                return self.send(None)
            if len(parts) >= 6 and parts[4] == "content" and m == "GET":
                volid = "/".join(parts[5:])
                store, _, name = volid.partition(":")
                kind, _, fname = name.partition("/")
                if store == "local-lvm":
                    return self.send({"path": "/dev/pve/" + name, "format": "raw", "size": 32 << 30})
                rel = {"iso": "template/iso", "vztmpl": "template/cache", "backup": "dump", "import": "import"}.get(kind)
                if rel is None:
                    return self.send(None, 400, "bad volume")
                return self.send({"path": f"/var/lib/vz/{rel}/{fname}", "format": fname.rsplit(".", 1)[-1], "size": 1})
            if len(parts) >= 5 and parts[4] == "content":
                if m == "DELETE":
                    return self.send(add_task("imgdel", st))
                items = []
                if st == "local":
                    items = [{"volid": "local:iso/debian-13.1.0-amd64-netinst.iso", "content": "iso", "format": "iso", "size": 754974720, "ctime": START - 99999},
                             {"volid": "local:iso/virtio-win-0.1.285.iso", "content": "iso", "format": "iso", "size": 771751936, "ctime": START - 99000},
                             {"volid": "local:vztmpl/debian-13-standard_13.1-1_amd64.tar.zst", "content": "vztmpl", "format": "tzst", "size": 130000000, "ctime": START - 88888},
                             {"volid": "local:backup/vzdump-qemu-100-2026_12_13-01_00_00.vma.zst", "content": "backup", "format": "vma.zst", "size": 2147483648, "ctime": START - 70000, "vmid": 100, "notes": "web01"},
                             {"volid": "local:backup/vzdump-lxc-200-2026_12_13-01_10_00.tar.zst", "content": "backup", "format": "tar.zst", "size": 314572800, "ctime": START - 69000, "vmid": 200, "notes": "dns"}]
                    # Files that appeared in the mock node directory (uploads, download-url).
                    for kind, rel in (("iso", "template/iso"), ("vztmpl", "template/cache"), ("backup", "dump"), ("import", "import")):
                        d = os.path.join(FILES or "", "var/lib/vz", rel)
                        for fn in sorted(os.listdir(d)) if FILES and os.path.isdir(d) else []:
                            vid = f"local:{kind}/{fn}"
                            if fn.startswith(".") or any(i["volid"] == vid for i in items):
                                continue
                            it = {"volid": vid, "content": kind, "format": fn.rsplit(".", 1)[-1], "size": os.path.getsize(os.path.join(d, fn)), "ctime": int(os.path.getmtime(os.path.join(d, fn)))}
                            mm = re.match(r"vzdump-(qemu|lxc)-(\d+)-", fn)
                            if mm:
                                it["vmid"] = int(mm.group(2))
                            items.append(it)
                else:
                    items = [{"volid": "local-lvm:vm-100-disk-0", "content": "images", "format": "raw", "size": 32 << 30, "vmid": 100},
                             {"volid": "local-lvm:vm-200-disk-0", "content": "rootdir", "format": "raw", "size": 8 << 30, "vmid": 200}]
                if q.get("content"):
                    items = [i for i in items if i["content"] == q["content"]]
                if q.get("vmid"):
                    items = [i for i in items if str(i.get("vmid")) == q["vmid"]]
                return self.send(items)
        if p.startswith("nodes/pve/tasks/"):
            upid = p.split("/")[3]
            if upid in downloads:
                t0, length, url, path = downloads[upid]
                elapsed = time.time() - t0
                if m == "DELETE":
                    downloads[upid] = (t0 - 10_000, length, url, path + " (stopped)")
                    upload_events.append({"op": "stop-task", "upid": upid})
                    return self.send(None)
                if path.endswith("(stopped)"):
                    if p.endswith("/status"):
                        return self.send({"upid": upid, "status": "stopped", "exitstatus": "interrupted by signal", "node": "pve"})
                    return self.send([{"n": 1, "t": "TASK ERROR: interrupted by signal"}])
                done = min(1.0, elapsed / DOWNLOAD_SECONDS)
                if p.endswith("/status"):
                    return self.send({"upid": upid, "status": "running" if done < 1 else "stopped", "exitstatus": None if done < 1 else "OK", "node": "pve"})
                lines = [f"downloading {url} to {path}", f"--2026-12-15 20:00:00--  {url}", "Resolving mirror... 192.0.2.10",
                         f"Length: {length} ({length >> 20}M) [application/x-iso9660-image]", f"Saving to: '{path}.tmp.4242'", ""]
                chunk = 32 << 20
                for k in range(1, int(done * length) // chunk + 1):
                    pct = k * chunk * 100 // length
                    lines.append(f"{(k - 1) * 32768:>8}K ........ ........ ........ ........ {pct:>3}% 45.0M {int((1 - done) * DOWNLOAD_SECONDS)}s")
                if done >= 1:
                    lines += [f"{(length >> 10) // 32768 * 32768:>8}K ........ ........         100% 44.1M=15s", f"download of '{url}' to '{path}' finished", "TASK OK"]
                start = int(q.get("start", 0))
                return self.send([{"n": i + 1, "t": t} for i, t in enumerate(lines)][start:])
            if p.endswith("/status"):
                return self.send({"upid": p.split("/")[3], "status": "stopped", "exitstatus": "OK", "node": "pve"})
            if p.endswith("/log"):
                return self.send([{"n": 1, "t": "starting task"}, {"n": 2, "t": "doing mock work..."}, {"n": 3, "t": "TASK OK"}])
        if p.startswith("nodes/pve/qemu/") or p.startswith("nodes/pve/lxc/"):
            parts = p.split("/")
            vid = int(parts[3])
            g = guests.get(vid)
            if m == "DELETE" and len(parts) == 4 and g:
                del guests[vid]
                configs.pop(vid, None)
                return self.send(add_task("qmdestroy" if g["type"] == "qemu" else "vzdestroy", vid))
            if not g:
                return self.send(None, 500, f"Configuration file for {vid} does not exist")
            rest = "/".join(parts[4:])
            if rest == "status/current":
                run = g["status"] == "running"
                return self.send({"status": g["status"], "qmpstatus": g["status"], "name": g["name"], "vmid": vid, "cpus": g["cpus"],
                                  "cpu": 0.04 if run else 0, "mem": g["maxmem"] // 3 if run else 0, "maxmem": g["maxmem"],
                                  "maxdisk": g["maxdisk"], "disk": g["maxdisk"] // 4, "uptime": int(time.time()) - START + 3600 if run else 0,
                                  "agent": 1, "running-qemu": "10.1.2", "running-machine": "pc-q35-10.1+pve0", "swap": 0, "maxswap": 512 << 20})
            if rest.startswith("status/") and m == "POST":
                action = rest.split("/")[1]
                g["status"] = "running" if action in ("start", "resume", "reboot") else "stopped" if action in ("stop", "shutdown") else g["status"]
                if action in ("start", "stop", "shutdown", "reboot") and vid in configs:
                    for k, v in pending_cfg.pop(vid, {}).items():
                        if v is None:
                            configs[vid].pop(k, None)
                        else:
                            configs[vid][k] = v
                return self.send(add_task(("qm" if g["type"] == "qemu" else "vz") + action, vid))
            if rest == "rrddata":
                return self.send(rrd("guest"))
            if rest in ("config", "pending", "resize"):
                if vid not in configs:
                    configs[vid] = default_config(vid, g)
                cfg = configs[vid]
                pend = pending_cfg.setdefault(vid, {})
                # A running VM gets these changes only after a restart, as in Proxmox.
                cold = g["type"] == "qemu" and g["status"] == "running"
                cold_keys = {"memory", "balloon", "sockets", "cores", "cpu", "bios", "machine", "vga", "scsihw", "agent", "numa", "vcpus"}

                def merged():
                    out = dict(cfg)
                    for k, v in pend.items():
                        if v is None:
                            out.pop(k, None)
                        else:
                            out[k] = v
                    return out

                if rest == "pending" and m == "GET":
                    out = []
                    for k in sorted(set(cfg) | set(pend)):
                        item = {"key": k}
                        if k in cfg:
                            item["value"] = cfg[k]
                        if k in pend:
                            if pend[k] is None:
                                item["delete"] = 1
                            else:
                                item["pending"] = pend[k]
                        out.append(item)
                    return self.send(out)
                if rest == "resize" and m == "PUT":
                    disk, size = f.get("disk", ""), f.get("size", "")
                    if disk not in cfg or not re.fullmatch(r"\+\d+(\.\d+)?G", size):
                        return self.send(None, 400, f"invalid disk or size: {disk} {size}")
                    cur = re.search(r"size=(\d+)G", str(cfg[disk]))
                    new = (int(cur.group(1)) if cur else 0) + int(float(size[1:-1]))
                    cfg[disk] = re.sub(r"size=\d+G", f"size={new}G", str(cfg[disk])) if cur else f"{cfg[disk]},size={new}G"
                    return self.send(add_task("resize", vid))
                if m == "PUT":
                    for k in [x.strip() for x in f.get("delete", "").split(",") if x.strip()]:
                        old = cfg.get(k)
                        if cold and k in cold_keys:
                            pend[k] = None
                            continue
                        cfg.pop(k, None)
                        pend.pop(k, None)
                        # A detached disk becomes an unused disk.
                        if old and re.fullmatch(r"(scsi|virtio|sata|ide)\d+|mp\d+", k) and "media=cdrom" not in str(old):
                            n = next(i for i in range(256) if f"unused{i}" not in cfg)
                            cfg[f"unused{n}"] = str(old).split(",")[0]
                    for k, v in f.items():
                        if k in ("delete", "digest"):
                            continue
                        if cold and k in cold_keys:
                            pend[k] = v
                            continue
                        cfg[k] = v
                        # Attaching an unused disk removes it from the unused list.
                        vol = str(v).split(",")[0]
                        for u in [u for u in cfg if u.startswith("unused") and cfg[u] == vol and u != k]:
                            cfg.pop(u)
                        if k == "name" or k == "hostname":
                            g["name"] = v
                        if k == "tags":
                            g["tags"] = v
                    return self.send(None)
                return self.send(cfg if q.get("current") == "1" else merged())
            if rest == "snapshot":
                if m == "POST":
                    snapshots.setdefault(vid, []).append({"name": f["snapname"], "description": f.get("description", ""), "snaptime": int(time.time()),
                                                          "vmstate": int(f.get("vmstate", 0)), "parent": (snapshots.get(vid) or [{}])[-1].get("name")})
                    return self.send(add_task("qmsnapshot", vid))
                cur = snapshots.get(vid, [])
                return self.send(cur + [{"name": "current", "description": "You are here!", "running": 1, "parent": cur[-1]["name"] if cur else None}])
            if rest.startswith("snapshot/"):
                name = parts[5]
                if m == "DELETE":
                    snapshots[vid] = [s for s in snapshots.get(vid, []) if s["name"] != name]
                    return self.send(add_task("qmdelsnapshot", vid))
                return self.send(add_task("qmrollback", vid))
            if rest == "agent/network-get-interfaces":
                if g["status"] != "running":
                    return self.send(None, 500, "VM is not running")
                return self.send({"result": [{"name": "lo", "ip-addresses": [{"ip-address": "127.0.0.1", "prefix": 8}]},
                                             {"name": "ens18", "ip-addresses": [{"ip-address": "192.168.1.50", "prefix": 24, "ip-address-type": "ipv4"}]}]})
            if rest == "interfaces":
                return self.send([{"name": "lo", "inet": "127.0.0.1/8"}, {"name": "eth0", "inet": "192.168.1.53/24", "hwaddr": "bc:24:11:00:00:01"}])
        if p == "nodes/pve/vzdump" and m == "POST":
            return self.send(add_task("vzdump", f.get("vmid")))
        if p == "nodes/pve/config":
            if m == "PUT":
                for k in f.get("delete", "").split(","):
                    node_config.pop(k, None)
                node_config.update({k: v for k, v in f.items() if k != "delete"})
                return self.send(None)
            return self.send(dict(node_config, digest="0"))
        if p == "cluster/options":
            if m == "PUT":
                for k in f.get("delete", "").split(","):
                    options.pop(k, None)
                options.update({k: v for k, v in f.items() if k != "delete"})
            return self.send(dict(options))
        if p == "cluster/firewall/options":
            if m == "PUT":
                for k in f.get("delete", "").split(","):
                    fw_options.pop(k, None)
                fw_options.update({k: v for k, v in f.items() if k != "delete"})
            return self.send(dict(fw_options))
        if p == "access/acl":
            if m == "PUT":
                ugid = f.get("users") or f.get("groups") or f.get("tokens")
                typ = "user" if "users" in f else "group" if "groups" in f else "token"
                if f.get("delete") == "1":
                    acl[:] = [a for a in acl if not (a["path"] == f["path"] and a["ugid"] == ugid and a["roleid"] == f["roles"])]
                else:
                    acl.append({"path": f["path"], "type": typ, "ugid": ugid, "roleid": f["roles"], "propagate": int(f.get("propagate", 1))})
                return self.send(None)
            return self.send(acl)
        if p == "access/tfa":
            return self.send([{"userid": "root@pam", "entries": [{"id": "totp-1", "type": "totp", "description": "phone", "created": START - 500000, "enable": 1}]}])
        if p.startswith("access/tfa/") and m == "DELETE":
            return self.send(None)
        if p == "access/password" and m == "PUT":
            return self.send(None)
        if p.startswith("access/users/") and "/token/" in p:
            user, tok = p.split("/")[2], p.split("/")[4]
            u = next(r for r in COLL["access/users"][1] if r["userid"] == user)
            if m == "POST":
                u.setdefault("tokens", []).append({"tokenid": tok, "privsep": int(f.get("privsep", 1)), "comment": f.get("comment", "")})
                return self.send({"full-tokenid": f"{user}!{tok}", "value": "11111111-2222-3333-4444-555555555555", "info": {}})
            if m == "DELETE":
                u["tokens"] = [t for t in u.get("tokens", []) if t["tokenid"] != tok]
                return self.send(None)
            return self.send(None)
        if p == "cluster/ceph/status":
            return self.send(None, 500, "binary not installed: /usr/bin/ceph-mon")
        if p == "cluster/ha/status/current":
            return self.send([{"id": "quorum", "type": "quorum", "status": "OK"}, {"id": "master", "type": "master", "status": "pve (active)"},
                              {"id": "service:vm:100", "type": "service", "status": "started (pve)"}])
        if p == "cluster/sdn" and m == "PUT":
            return self.send(add_task("reloadnetworkall", ""))
        if p.startswith("cluster/notifications/targets/") and p.endswith("/test"):
            return self.send(None)
        if p == "nodes/pve/network":
            if m == "POST":
                net_ifaces.append({k: v for k, v in f.items()})
                return self.send(None)
            if m == "PUT":
                return self.send(add_task("srvreload", "networking"))
            if m == "DELETE":
                return self.send(None)
        if p.startswith("nodes/pve/network/"):
            name = p.split("/")[3]
            if m == "PUT":
                i = next(x for x in net_ifaces if x["iface"] == name)
                for k in f.get("delete", "").split(","):
                    i.pop(k, None)
                i.update({k: v for k, v in f.items() if k != "delete"})
            if m == "DELETE":
                net_ifaces[:] = [x for x in net_ifaces if x["iface"] != name]
            return self.send(None)
        if p.startswith("nodes/pve/services/") and m == "POST":
            return self.send(add_task("srv" + p.split("/")[4], p.split("/")[3]))
        if p == "nodes/pve/certificates/info":
            return self.send([{"filename": "pve-ssl.pem", "issuer": "/CN=Proxmox Virtual Environment/OU=abc/O=PVE Cluster Manager CA", "subject": "/OU=PVE Cluster Node/O=Proxmox Virtual Environment/CN=pve.home.lan",
                               "notbefore": START - 86400 * 300, "notafter": START + 86400 * 400, "san": ["127.0.0.1", "pve.home.lan"], "fingerprint": "AB:CD:EF:01:23:45"},
                              {"filename": "pve-root-ca.pem", "issuer": "/CN=Proxmox Virtual Environment", "subject": "/CN=Proxmox Virtual Environment",
                               "notbefore": START - 86400 * 300, "notafter": START + 86400 * 3000, "san": [], "fingerprint": "12:34:56:78"}])
        if p == "nodes/pve/dns":
            if m == "PUT":
                node_dns.clear()
                node_dns.update(f)
            return self.send(dict(node_dns))
        if p == "nodes/pve/hosts":
            if m == "POST":
                node_hosts["data"] = f.get("data", "")
                node_hosts["digest"] = "h" + str(random.randint(2, 999))
                return self.send(None)
            return self.send(dict(node_hosts))
        if p == "nodes/pve/time":
            if m == "PUT":
                node_time["timezone"] = f["timezone"]
            t = int(time.time())
            return self.send({"timezone": node_time["timezone"], "time": t, "localtime": t + 3 * 3600})
        if p == "nodes/pve/journal":
            return self.send([f"Dec 17 10:{i // 60:02d}:{i % 60:02d} pve pvedaemon[1234]: <root@pam> mock log line {i}" for i in range(200)])
        if p == "nodes/pve/apt/update":
            if m == "POST":
                return self.send(add_task("aptupdate", ""))
            return self.send(apt_updates)
        if p == "nodes/pve/apt/changelog":
            return self.send(f"{q.get('name')} ({q.get('version')}) trixie; urgency=medium\n\n  * mock changelog entry\n")
        if p == "nodes/pve/apt/repositories":
            if m == "POST":
                apt_repos[int(f["index"])]["Enabled"] = f["enabled"] == "1"
                return self.send(None)
            if m == "PUT":
                apt_repos.append({"Types": ["deb"], "URIs": ["http://download.proxmox.com/debian/pve"], "Suites": ["trixie"], "Components": [f["handle"]], "Enabled": True})
                return self.send(None)
            return self.send({"digest": "r1", "errors": [], "files": [{"path": "/etc/apt/sources.list.d/debian.sources", "file-type": "sources", "repositories": apt_repos}],
                              "infos": [{"path": "/etc/apt/sources.list.d/debian.sources", "index": "1", "kind": "warning", "message": "No Proxmox VE repository enabled, you do not get any updates!"}],
                              "standard-repos": [{"handle": "enterprise", "name": "Enterprise", "status": 0}, {"handle": "no-subscription", "name": "No-Subscription"}, {"handle": "test", "name": "Test"}]})
        if p == "nodes/pve/firewall/options":
            if m == "PUT":
                for k in f.get("delete", "").split(","):
                    node_fw_options.pop(k, None)
                node_fw_options.update({k: v for k, v in f.items() if k != "delete"})
            return self.send(dict(node_fw_options))
        if p == "nodes/pve/firewall/log":
            return self.send([{"n": i, "t": f"0 5 - 17/Dec/2026:10:00:{i:02d} +0300 policy DROP: IN=vmbr0 SRC=10.0.0.{i} DST=192.168.1.10 PROTO=TCP DPT=22"} for i in range(30)])
        if p == "nodes/pve/disks/list":
            return self.send([d for d in node_disks if q.get("type") != "unused" or not d["used"]])
        if p == "nodes/pve/disks/smart":
            return self.send({"health": "PASSED", "type": "ata", "attributes": [{"id": "5", "name": "Reallocated_Sector_Ct", "value": "200", "worst": "200", "threshold": "140", "raw": "0"},
                                                                               {"id": "9", "name": "Power_On_Hours", "value": "71", "worst": "71", "threshold": "0", "raw": "21342"}]})
        if p in ("nodes/pve/disks/initgpt", "nodes/pve/disks/wipedisk"):
            return self.send(add_task(p.split("/")[-1], ""))
        if p == "nodes/pve/disks/lvm":
            return self.send({"leaf": 0, "children": [{"leaf": 0, "name": "pve", "size": 999653638144, "free": 16106127360, "children": [{"leaf": 1, "name": "/dev/nvme0n1p3", "size": 999653638144, "free": 16106127360}]}]})
        if p == "nodes/pve/disks/lvmthin":
            return self.send([{"lv": "data", "vg": "pve", "lv_size": 816043786240, "used": 42949672960, "metadata_size": 8350859264, "metadata_used": 104857600}])
        if p == "nodes/pve/disks/directory":
            return self.send([])
        if p == "nodes/pve/disks/zfs":
            return self.send([])
        if p.startswith("nodes/pve/ceph/"):
            return self.send(None, 500, "binary not installed: /usr/bin/ceph-mon")
        if p == "nodes/pve/replication":
            return self.send([])
        if p == "nodes/pve/tasks":
            return self.send(tasks[:int(q.get("limit", 50))])
        if p == "nodes/pve/subscription":
            return self.send({"status": "notfound", "message": "There is no subscription key"})
        handled, data, code, reason = coll_route(m, p, f)
        if handled:
            return self.send(data, code, reason)
        return self.send(None, 501, f"Mock: {m} {p} not implemented")

    def do_GET(self):
        self.route()

    def do_POST(self):
        self.route()

    def do_PUT(self):
        self.route()

    def do_DELETE(self):
        self.route()


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, default=8006)
    ap.add_argument("--cert", required=True)
    ap.add_argument("--key", required=True)
    ap.add_argument("--pve-version", default="9.1.2", help="reported version, e.g. 7.2-3 to test an old server")
    ap.add_argument("--files", help="directory standing for the node's file system (as served by tools/mock_sftp.py)")
    a = ap.parse_args()
    PVE_VERSION = a.pve_version
    FILES = a.files
    srv = ThreadingHTTPServer(("127.0.0.1", a.port), H)
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.load_cert_chain(a.cert, a.key)
    srv.socket = ctx.wrap_socket(srv.socket, server_side=True)
    print(f"Mock PVE on https://127.0.0.1:{a.port}")
    srv.serve_forever()
