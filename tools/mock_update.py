"""Stand-in for the GitHub "latest release" API, for testing the UProx update check.

Serves every file of --dir as an asset of release v<--version>, with its SHA-256 digest as GitHub gives it:
    python tools/mock_update.py --dir <folder> --version 0.9.0 --port 18080
    set UPROX_UPDATE_URL=http://127.0.0.1:18080/latest
    set UPROX_UPDATE_NORELAUNCH=1   (optional: do not start UProx again after the update)
--bad-digest announces a wrong checksum, to test that UProx refuses the file.
"""
import argparse
import hashlib
import json
import os
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import quote, unquote

NOTES = """## What's new

- **Node menu** like in the PVE web UI.
- Update check with a one-button update.

```bash
apt update && apt full-upgrade
```
"""


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    ap.add_argument("--version", default="9.9.9")
    ap.add_argument("--port", type=int, default=18080)
    ap.add_argument("--bad-digest", action="store_true")
    args = ap.parse_args()
    root = os.path.abspath(args.dir)

    def release():
        assets = []
        for name in sorted(os.listdir(root)):
            path = os.path.join(root, name)
            if not os.path.isfile(path):
                continue
            with open(path, "rb") as f:
                digest = hashlib.sha256(f.read()).hexdigest()
            if args.bad_digest:
                digest = "0" * 64
            assets.append({
                "name": name,
                "size": os.path.getsize(path),
                "digest": "sha256:" + digest,
                "browser_download_url": f"http://127.0.0.1:{args.port}/files/{quote(name)}",
            })
        return {
            "tag_name": "v" + args.version,
            "draft": False,
            "prerelease": False,
            "html_url": f"http://127.0.0.1:{args.port}/release",
            "body": NOTES,
            "assets": assets,
        }

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            if self.path.startswith("/files/"):
                path = os.path.join(root, os.path.basename(unquote(self.path[7:])))
                if not os.path.isfile(path):
                    return self.send_error(404)
                self.send_response(200)
                self.send_header("Content-Type", "application/octet-stream")
                self.send_header("Content-Length", str(os.path.getsize(path)))
                self.end_headers()
                with open(path, "rb") as f:
                    while chunk := f.read(65536):
                        self.wfile.write(chunk)
                return
            body = json.dumps(release()).encode()
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

    print(f"Release v{args.version} from {root} on http://127.0.0.1:{args.port}/latest", flush=True)
    ThreadingHTTPServer(("127.0.0.1", args.port), Handler).serve_forever()


if __name__ == "__main__":
    main()
