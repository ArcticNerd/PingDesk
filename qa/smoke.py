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
import io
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
    check_monitoring_fault(binary, folder, root / "fault")
    check_recovery(binary, folder, root / "recovery")


def check_recovery(binary, folder, data):
    """Exercise the data-owner commands only. No service registration or host changes."""
    def tool(*args, ok=True):
        result = subprocess.run([binary, "--data", data, "--http", *args], cwd=folder,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=30)
        assert (result.returncode == 0) == ok, (args, result.returncode, result.stdout)

    path = data / "PingDesk.db"
    tool("--upgrade", "--existing", ok=False)
    assert not data.exists(), "Missing installed data directory silently provisioned"
    tool("--upgrade")
    update = secrets.token_hex(16)
    tool("--prepare-update", update, "--existing")
    work = data / ("Upgrade-" + update)
    pending = data / "update.pending"
    # Block the candidate move twice, simulating a retry after a storage error.
    obstacle = work / path.name
    obstacle.mkdir()
    for _ in range(2):
        tool("--restore-update", update, ok=False)
        assert pending.read_text() == update and path.exists()
        assert len(list(work.glob("restore-*"))) <= 1
    obstacle.rmdir()
    # Interrupt finalization after the snapshot is in place. A matching stamp
    # alone must not authorize a modified database.
    marker = work / "restored"
    marker.mkdir()
    tool("--restore-update", update, ok=False)
    marker.rmdir()
    pristine = path.read_bytes()
    with sqlite3.connect(path) as db:
        db.execute("insert into audit values(1,'fixture','unexpected write')")
    db.close()
    tool("--restore-update", update, ok=False)
    assert pending.read_text() == update and path.read_bytes() != pristine
    path.write_bytes(pristine)
    tool("--restore-update", update)
    moved = path.rename(data / "preserved.db")
    tool("--restore-update", update, ok=False)
    assert not path.exists()
    moved.rename(path)
    tool("--restore-update", update)
    assert (work / "restored").exists() and not pending.exists()
    assert not list(work.glob("restore-*"))
    assert (work / path.name).is_file()
    with sqlite3.connect(path) as db:
        assert db.execute("pragma integrity_check").fetchone() == ("ok",)
        assert db.execute("select kind from pingdesk_backup").fetchone() == ("upgrade",)
    db.close()
    # Acceptance is a one-way boundary. Simulate the same marker move as Accept.
    update = secrets.token_hex(16)
    tool("--prepare-update", update, "--existing")
    pending.rename(data / ("Upgrade-" + update) / "accepted")
    before = path.read_bytes()
    tool("--restore-update", update, ok=False)
    assert path.read_bytes() == before
    print("PASS: existing-only startup, interrupted restore retries and accepted-data guard")


def check_monitoring_fault(binary, folder, data):
    """Inject duplicate IDs into an isolated database before any probe starts."""
    cmd = [binary, "--data", data, "--http", "--local", "--port", "0"]
    subprocess.run([*cmd, "--upgrade"], cwd=folder, check=True, timeout=15)
    device = dict(id=1, ip="127.0.0.1", name="Fixture", groups=[])
    cfg = dict(revision=1, nextId=2, interval=5, keep=90, limit=100,
               devices=[device, device], groups=[])
    db = sqlite3.connect(data / "PingDesk.db")
    try:
        db.execute("insert into config values(1,?)", (json.dumps(cfg),))
        db.commit()
    finally:
        db.close()
    result = subprocess.run(cmd, cwd=folder, timeout=15, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT)
    assert result.returncode != 0 and b"Monitoring scheduler stopped" in result.stdout
    print("PASS: unexpected scheduler failure stops the process with a failure code")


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
            def request(path, body=None, expected=200):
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
                assert response.status == expected, (path, response.status, payload[:150])
                if expected != 200:
                    return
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
                cfg = request("/api/config", cfg)
                note = dict(id=device, note="Example maintenance")
                for role in ("Viewer", "Operator"):
                    account = dict(name="test"+role, role=role, password=secrets.token_urlsafe(24))
                    request("/api/users", account)
                    request("/api/login", account)
                    if role == "Viewer":
                        request("/api/config", cfg, 403)
                        request("/api/activity", note, 403)
                        assert request(f"/api/activity?id={device}")
                    else:
                        request("/api/config", dict(cfg, devices=[]), 400)
                        cfg["devices"].append(dict(id=device+1, ip="192.0.2.1", name="Demo", groups=[], paused=True))
                        cfg["devices"][0]["info"] = dict(type="Router", notes="=example", url="javascript:alert(1)")
                        request("/api/config", cfg, 400)
                        assert len(request("/api/state")["config"]["devices"]) == 1
                        cfg["devices"][0]["info"]["url"] = "http://router.example/"
                        for item in cfg["devices"]:
                            item["info"] = dict(cfg["devices"][0]["info"], location="Unit A")
                        updated = request("/api/config", cfg)
                        assert all(d["info"]["location"] == "Unit A" for d in updated["devices"])
                        request("/api/config", cfg, 409)
                        request("/api/activity", note)
                    request("/api/login", user)
            else:
                entries = request(f"/api/activity?id={device}")
                assert entries[0]["manual"] and entries[0]["note"] == "Example maintenance"
                assert entries[1]["actor"] == "testOperator" and "information" in entries[1]["note"]
                assert cfg["devices"][0]["info"]["type"] == "Router"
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
            if not first:
                check_exports(request, device, now)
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


def check_exports(request, device, now):
    def generate(fmt, layout, information=False):
        payload = dict(ids=[device], format=fmt, csv=layout, information=information,
                       sections=["summary", "comparison", "graphs", "loss", "outages", "raw"],
                       **{"from": now-90, "to": now})
        job = "/api/reports/" + request("/api/reports", payload)["id"]
        for _ in range(200):
            state = request(job)
            assert state["state"] != "failed", state["error"]
            if state["state"] == "ready":
                return request(job + "/file" + ("?preview=true" if fmt == "pdf" else ""))
            time.sleep(0.1)
        raise RuntimeError("Report timed out")

    assert generate("pdf", "summary").startswith(b"%PDF")
    assert generate("png", "combined").startswith(b"\x89PNG")
    with zipfile.ZipFile(io.BytesIO(generate("both", "individual"))) as files:
        assert files.testzip() is None and len(files.namelist()) == 2
        assert any(name.endswith(".pdf") for name in files.namelist())
        assert any(name.endswith(".csv") for name in files.namelist())
    assert b"Timestamp (UTC)" in generate("csv", "comparison")
    with zipfile.ZipFile(io.BytesIO(generate("both", "combined", True))) as files:
        info = files.read("Device information.csv")
        assert b"Unit A" in info and b"'=example" in info and b"Example maintenance" not in info
        assert len(files.namelist()) == 3
    print("PASS: role restrictions, atomic config, URL checks, conflict, notes and opt-in device information")
    print("PASS: PDF preview, PNG, combined PDF and CSV archive, timestamp alignment")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as tmp:
        check(Path(sys.argv[1]).resolve(), Path(tmp))
