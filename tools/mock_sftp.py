"""SFTP server standing in for a Proxmox node's SSH, for testing UProx file transfers.

Serves a local directory as the node's root file system. Needs paramiko:
    python -m pip install paramiko
    python tools/mock_sftp.py --root <dir> --port 2222 --password mock
"""
import argparse
import os
import socket
import threading

import paramiko
from paramiko import SFTPAttributes, SFTPHandle, SFTPServer, SFTPServerInterface
from paramiko.sftp import SFTP_FAILURE, SFTP_NO_SUCH_FILE, SFTP_OK, SFTP_PERMISSION_DENIED

ROOT = "."
PASSWORD = "mock"
events = []


def real(path):
    p = os.path.normpath(os.path.join(ROOT, path.lstrip("/")))
    if not os.path.abspath(p).startswith(os.path.abspath(ROOT)):
        raise PermissionError(path)
    return p


def err(e):
    return SFTPServer.convert_errno(e.errno) if isinstance(e, OSError) and e.errno else SFTP_FAILURE


class Handle(SFTPHandle):
    def stat(self):
        try:
            return SFTPAttributes.from_stat(os.fstat(self.readfile.fileno() if hasattr(self, "readfile") else self.writefile.fileno()))
        except OSError as e:
            return err(e)


class Sftp(SFTPServerInterface):
    def list_folder(self, path):
        try:
            out = []
            for n in os.listdir(real(path)):
                a = SFTPAttributes.from_stat(os.stat(os.path.join(real(path), n)))
                a.filename = n
                out.append(a)
            return out
        except OSError as e:
            return err(e)

    def stat(self, path):
        try:
            return SFTPAttributes.from_stat(os.stat(real(path)))
        except OSError as e:
            return err(e)

    lstat = stat

    def open(self, path, flags, attr):
        try:
            fd = os.open(real(path), flags | getattr(os, "O_BINARY", 0), 0o644)
        except OSError as e:
            return err(e)
        mode = "rb" if flags & (os.O_WRONLY | os.O_RDWR) == 0 else ("ab" if flags & os.O_APPEND else ("r+b" if flags & os.O_RDWR else "wb"))
        if flags & os.O_WRONLY and not flags & os.O_APPEND:
            mode = "wb"
        f = os.fdopen(fd, mode)
        h = Handle(flags)
        h.filename = real(path)
        h.readfile = f
        h.writefile = f
        events.append(("open", path, mode))
        print("open", path, mode, flush=True)
        return h

    def remove(self, path):
        try:
            os.remove(real(path))
            events.append(("remove", path))
            print("remove", path, flush=True)
            return SFTP_OK
        except OSError as e:
            return err(e)

    def rename(self, old, new):
        try:
            if os.path.exists(real(new)):
                return SFTP_FAILURE
            os.rename(real(old), real(new))
            print("rename", old, new, flush=True)
            return SFTP_OK
        except OSError as e:
            return err(e)

    posix_rename = rename

    def mkdir(self, path, attr):
        try:
            os.mkdir(real(path))
            return SFTP_OK
        except OSError as e:
            return err(e)

    def chattr(self, path, attr):
        return SFTP_OK

    def canonicalize(self, path):
        return "/" + os.path.normpath(path).replace("\\", "/").lstrip("/.") if path not in (".", "") else "/root"


class Server(paramiko.ServerInterface):
    def check_auth_password(self, username, password):
        ok = username == "root" and password == PASSWORD
        print("auth", username, "ok" if ok else "FAIL", flush=True)
        return paramiko.AUTH_SUCCESSFUL if ok else paramiko.AUTH_FAILED

    def get_allowed_auths(self, username):
        return "password"

    def check_channel_request(self, kind, chanid):
        return paramiko.OPEN_SUCCEEDED if kind == "session" else paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED


def serve(conn, key):
    t = paramiko.Transport(conn)
    t.add_server_key(key)
    t.set_subsystem_handler("sftp", SFTPServer, Sftp)
    try:
        t.start_server(server=Server())
        ch = t.accept(60)
        while t.is_active():
            t.join(1)
    except Exception as e:
        print("session error:", e, flush=True)


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", required=True)
    ap.add_argument("--port", type=int, default=2222)
    ap.add_argument("--password", default="mock")
    ap.add_argument("--key", default="mock_sftp_host.key", help="RSA host key file (created when missing)")
    a = ap.parse_args()
    ROOT, PASSWORD = a.root, a.password
    if not os.path.exists(a.key):
        paramiko.RSAKey.generate(2048).write_private_key_file(a.key)
    key = paramiko.RSAKey(filename=a.key)
    import base64, hashlib
    print("host key SHA256:" + base64.b64encode(hashlib.sha256(key.asbytes()).digest()).decode().rstrip("="), flush=True)
    s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    s.bind(("127.0.0.1", a.port))
    s.listen(5)
    print(f"Mock SFTP on 127.0.0.1:{a.port}, root {ROOT}", flush=True)
    while True:
        c, _ = s.accept()
        threading.Thread(target=serve, args=(c, key), daemon=True).start()
