"""Test the host platform's packaged release without installing a service. Python 3.12+."""
import hashlib
import http.client
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import sqlite3
import ssl
import subprocess
import sys
import tarfile
import tempfile
import time
import zipfile


def check(archive, root):
    windows = os.name == "nt"
    checksum = Path(str(archive) + ".sha256").read_text().split()[0].lower()
    with archive.open("rb") as file:
        assert hashlib.file_digest(file, "sha256").hexdigest() == checksum
    if windows:
        with zipfile.ZipFile(archive) as package:
            package.extractall(root)
    else:
        with tarfile.open(archive) as package:
            package.extractall(root, filter="data")
    folder = root / "PingDesk"
    binary = folder / "App" / ("PingDesk.exe" if windows else "PingDesk")
    if windows:
        for script in folder.glob("*.cmd"):
            assert "App\\PingDesk.exe" in script.read_text()
        assert (folder / "Install.cmd").is_file()
    else:
        subprocess.run(["sh", "-n", folder / "install.sh"], check=True)
        if shutil.which("systemd-analyze"):
            unit = folder / "pingdesk.service"
            unit.write_text(unit.read_text().replace("/opt/pingdesk/current", str(binary.parent)))
            subprocess.run(["systemd-analyze", "verify", unit], check=True)
    for scheme in ("http", "https"):
        exercise(binary, folder, root / scheme, scheme)


def exercise(binary, folder, data, scheme):
    secure = scheme == "https"
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    cmd = [binary, "--data", data]
    user = dict(name="tester", role="Admin", password=secrets.token_urlsafe(24))
    for first in (True, False):
        args = ["--local"] if first else []
        if not secure:
            args.append("--http")
        elif not first:
            args.append("--https")
        proc = subprocess.Popen([*cmd, "--port", str(port), *args], cwd=folder)
        try:
            cookie = ""
            def request(path, body=None):
                nonlocal cookie
                if secure:
                    pem = ssl.DER_cert_to_PEM_cert((data / "server.cer").read_bytes())
                    context = ssl.create_default_context(cadata=pem)
                    conn = http.client.HTTPSConnection("127.0.0.1", port, context=context, timeout=5)
                else:
                    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=5)
                headers = {"X-PingDesk": "1", "Content-Type": "application/json", "Cookie": cookie}
                conn.request("POST" if body else "GET", path, json.dumps(body) if body else None, headers)
                response = conn.getresponse()
                payload = response.read()
                conn.close()
                assert response.status == 200, (path, response.status, payload[:150])
                if response.getheader("Set-Cookie"):
                    header = response.headers.get_all("Set-Cookie")[-1].lower()
                    assert ("; secure" in header) == secure
                    assert "httponly" in header and "samesite=strict" in header
                    assert header.startswith("__host-pingdesk=" if secure else "pingdesk-http=")
                    cookie = response.headers.get_all("Set-Cookie")[-1].split(";")[0]
                return json.loads(payload) if "json" in response.getheader("Content-Type", "") else payload

            for _ in range(100):
                assert proc.poll() is None, "Server exited"
                try:
                    who = request("/api/who")
                    break
                except (FileNotFoundError, ConnectionRefusedError):
                    time.sleep(0.1)
            else:
                raise RuntimeError("Startup timeout")
            assert who["local"] and who["setup"] == first
            assert b"PingDesk" in request("/")
            request("/api/setup" if first else "/api/login", user)
            health = request("/api/health")
            assert health["scheme"] == scheme and bool(health["expires"]) == secure
            assert (data / "server.pfx").exists() == secure
            cfg = request("/api/state")["config"]
            if first:
                device = cfg["nextId"]
                cfg["devices"] = [dict(id=device, ip="127.0.0.1", name="", groups=[], interval=1)]
                request("/api/config", cfg)
            else:
                assert cfg["devices"][0]["name"] == "127.0.0.1"
            for _ in range(30):
                state = request("/api/state")
                metrics = state["stats"][str(device)]
                if metrics["success"] >= 2:
                    break
                time.sleep(0.5)
            else:
                raise RuntimeError("Loopback failed: " + metrics["why"])
            now = state["serverTime"]
            csv = request(f"/api/export?ids={device}&from={now-90}&to={now}&filter=all&threshold=0")
            assert b"Success" in csv
        finally:
            if proc.poll() is None:
                proc.terminate()
            proc.wait(timeout=15)
    backup = data / "copy.db"
    subprocess.run([*cmd, "--backup", backup], check=True)
    db = sqlite3.connect(backup)
    try:
        assert db.execute("select count(*) from samples where r is not null").fetchone()[0] >= 2
    finally:
        db.close()
    print(f"PASS: checksum, {scheme}, admin setup, loopback ICMP, CSV, restart and SQLite backup")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as tmp:
        check(Path(sys.argv[1]).resolve(), Path(tmp))
