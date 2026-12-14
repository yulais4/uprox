"""
Minimal fake Proxmox VE API for UI testing without a real server.

    python tools/mock_pve.py --cert cert.pem --key key.pem --port 8006

Login: root@pam / any password. Implements the endpoints UProx uses with
plausible sample data (one node "pve", two VMs, one container, two storages).
Not a Proxmox emulator: actions just create fake finished tasks.
"""
import argparse
import json
import math
import random
import ssl
import time
import urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

START = int(time.time())
TICKET = "PVE:root@pam:6ADA0000::mockticket"
CSRF = "6ADA0000:mockcsrf"

guests = {
    100: {"type": "qemu", "name": "web01", "status": "running", "maxmem": 4 << 30, "maxdisk": 32 << 30, "cpus": 2, "tags": "prod;web"},
    101: {"type": "qemu", "name": "win11", "status": "stopped", "maxmem": 8 << 30, "maxdisk": 64 << 30, "cpus": 4, "tags": ""},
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
created = []


def default_config(vid, g):
    if g["type"] == "qemu":
        return {"name": g["name"], "memory": str(g["maxmem"] >> 20), "cores": g["cpus"], "sockets": 1, "cpu": "x86-64-v2-AES",
                "scsi0": f"local-lvm:vm-{vid}-disk-0,iothread=1,size=32G", "net0": "virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,firewall=1",
                "ide2": "local:iso/debian-13.1.0-amd64-netinst.iso,media=cdrom", "ostype": "l26", "boot": "order=scsi0;ide2;net0",
                "scsihw": "virtio-scsi-single", "onboot": 1, "agent": "1", "bios": "ovmf", "machine": "q35",
                "efidisk0": f"local-lvm:vm-{vid}-disk-1,efitype=4m,size=4M", "description": "nginx reverse proxy\nhttps://web01.lan",
                "digest": "abc", "tags": g["tags"]}
    return {"hostname": g["name"], "memory": 512, "swap": 512, "cores": 1, "rootfs": f"local-lvm:vm-{vid}-disk-0,size=8G",
            "net0": "name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:01,ip=dhcp,type=veth", "ostype": "debian", "arch": "amd64", "unprivileged": 1,
            "features": "nesting=1", "onboot": 1, "digest": "abc", "tags": g["tags"]}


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
                "plugintype": "dir", "content": "iso,vztmpl,backup", "disk": 12 << 30, "maxdisk": 100 << 30, "shared": 0})
    out.append({"id": "storage/pve/local-lvm", "type": "storage", "node": "pve", "storage": "local-lvm", "status": "available",
                "plugintype": "lvmthin", "content": "images,rootdir", "disk": 40 << 30, "maxdisk": 350 << 30, "shared": 0})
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
options = {"keyboard": "en-us", "console": "html5", "description": "Homelab cluster.\nBackups: every night at 21:00 to local."}
fw_options = {"enable": 0, "policy_in": "DROP", "policy_out": "ACCEPT"}
COLL = {
    "storage": ("storage", [{"storage": "local", "type": "dir", "path": "/var/lib/vz", "content": "iso,vztmpl,backup"},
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
            return self.send({"version": "9.1.2", "release": "9.1", "repoid": "3cd4a1b5e8f0a2c1"})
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
                              "boot-info": {"mode": "efi", "secureboot": 0}})
        if p == "nodes/pve/rrddata":
            return self.send(rrd("node"))
        if p == "nodes/pve/network":
            return self.send([{"iface": "vmbr0", "type": "bridge", "active": 1, "autostart": 1, "cidr": "192.168.1.10/24",
                               "gateway": "192.168.1.1", "bridge_ports": "enp3s0", "comments": "LAN"},
                              {"iface": "enp3s0", "type": "eth", "active": 1, "autostart": 1}])
        if p == "nodes/pve/services":
            return self.send([{"service": "pveproxy", "name": "pveproxy", "desc": "PVE API Proxy Server", "state": "running", "active-state": "active"},
                              {"service": "pvedaemon", "name": "pvedaemon", "desc": "PVE API Daemon", "state": "running", "active-state": "active"},
                              {"service": "postfix", "name": "postfix", "desc": "Postfix Mail Transport Agent", "state": "stopped", "active-state": "inactive"}])
        if p == "nodes/pve/storage":
            sts = [{"storage": "local", "type": "dir", "content": "iso,vztmpl,backup", "active": 1, "enabled": 1, "avail": 88 << 30, "total": 100 << 30, "used": 12 << 30},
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
        if p.startswith("nodes/pve/storage/"):
            parts = p.split("/")
            st = parts[3]
            if len(parts) == 5 and parts[4] == "status":
                return self.send({"type": "dir", "content": "iso,backup", "total": 100 << 30, "used": 12 << 30, "avail": 88 << 30, "active": 1, "enabled": 1})
            if len(parts) == 5 and parts[4] == "rrddata":
                return self.send(rrd("storage"))
            if len(parts) >= 5 and parts[4] == "content":
                if m == "DELETE":
                    return self.send(add_task("imgdel", st))
                items = []
                if st == "local":
                    items = [{"volid": "local:iso/debian-13.1.0-amd64-netinst.iso", "content": "iso", "format": "iso", "size": 754974720, "ctime": START - 99999},
                             {"volid": "local:vztmpl/debian-13-standard_13.1-1_amd64.tar.zst", "content": "vztmpl", "format": "tzst", "size": 130000000, "ctime": START - 88888},
                             {"volid": "local:backup/vzdump-qemu-100-2026_12_13-01_00_00.vma.zst", "content": "backup", "format": "vma.zst", "size": 2147483648, "ctime": START - 70000, "vmid": 100, "notes": "web01"},
                             {"volid": "local:backup/vzdump-lxc-200-2026_12_13-01_10_00.tar.zst", "content": "backup", "format": "tar.zst", "size": 314572800, "ctime": START - 69000, "vmid": 200, "notes": "dns"}]
                else:
                    items = [{"volid": "local-lvm:vm-100-disk-0", "content": "images", "format": "raw", "size": 32 << 30, "vmid": 100},
                             {"volid": "local-lvm:vm-200-disk-0", "content": "rootdir", "format": "raw", "size": 8 << 30, "vmid": 200}]
                if q.get("content"):
                    items = [i for i in items if i["content"] == q["content"]]
                if q.get("vmid"):
                    items = [i for i in items if str(i.get("vmid")) == q["vmid"]]
                return self.send(items)
        if p.startswith("nodes/pve/tasks/"):
            if p.endswith("/status"):
                return self.send({"upid": p.split("/")[3], "status": "stopped", "exitstatus": "OK", "node": "pve"})
            if p.endswith("/log"):
                return self.send([{"n": 1, "t": "starting task"}, {"n": 2, "t": "doing mock work..."}, {"n": 3, "t": "TASK OK"}])
        if p.startswith("nodes/pve/qemu/") or p.startswith("nodes/pve/lxc/"):
            parts = p.split("/")
            vid = int(parts[3])
            g = guests.get(vid)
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
                return self.send(add_task(("qm" if g["type"] == "qemu" else "vz") + action, vid))
            if rest == "rrddata":
                return self.send(rrd("guest"))
            if rest == "config":
                if vid not in configs:
                    configs[vid] = default_config(vid, g)
                if m == "PUT":
                    cfg = configs[vid]
                    for k in f.get("delete", "").split(","):
                        cfg.pop(k.strip(), None)
                    for k, v in f.items():
                        if k in ("delete", "digest"):
                            continue
                        cfg[k] = v
                        if k == "name" or k == "hostname":
                            g["name"] = v
                    return self.send(None)
                return self.send(configs[vid])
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
    a = ap.parse_args()
    srv = ThreadingHTTPServer(("127.0.0.1", a.port), H)
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.load_cert_chain(a.cert, a.key)
    srv.socket = ctx.wrap_socket(srv.socket, server_side=True)
    print(f"Mock PVE on https://127.0.0.1:{a.port}")
    srv.serve_forever()
