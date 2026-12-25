"""Test the host platform's packaged release without installing a service. Python 3.12+."""
import csv
from contextlib import closing
from datetime import datetime, timezone
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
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

from first_admin import check_first_admin

if not __debug__:
    raise SystemExit("PingDesk smoke checks require Python assertions. Disable optimization.")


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
    build = check_manifest(archive, binary, folder)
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
    check_graphics(binary, root)
    for scheme in ("http", "https"):
        exercise(binary, folder, root / scheme, scheme, build=build)
    check_monitoring_fault(binary, folder, root / "fault")
    check_recovery(binary, folder, root / "recovery")
    check_first_admin(binary, root / "first-admin")


def check_manifest(archive, binary, folder):
    manifest = json.loads((folder / "BuildManifest.json").read_text(encoding="utf-8"))
    provenance = manifest["provenance"]
    assert provenance["format"] == 1
    assert re.fullmatch(r"local|[0-9a-f]{7,64}", provenance["revision"])
    for key in ("sdk", "powershell"):
        assert re.fullmatch(r"\d+\.\d+\.\d+(?:[-+][a-zA-Z0-9.\-]+)?", provenance[key])
    rid, suffix = ("win-x64", "Windows-x64.zip") if os.name == "nt" else ("linux-x64", "Linux-x64.tar.gz")
    assert provenance["rid"] == rid
    assert archive.name == f'PingDesk-v{provenance["version"]}-{suffix}'
    inputs = {item["path"]: item["sha256"] for item in provenance["inputs"]}
    assert len(inputs) == len(provenance["inputs"])
    assert {"Build.ps1", "src/PingDesk.csproj", "src/packages.lock.json",
            "src/Program.cs", "src/index.html"} <= inputs.keys()
    for name, checksum in inputs.items():
        assert name and not any(char in name for char in "\\:")
        assert all(part not in ("", ".", "..") for part in name.split("/"))
        assert re.fullmatch(r"[0-9a-f]{64}", checksum)
    record = json.dumps(provenance, separators=(",", ":")).encode("utf-8")
    fingerprint = hashlib.sha256(record).hexdigest()
    assert manifest["fingerprint"] == fingerprint
    identity = f'{provenance["version"]}+{provenance["revision"]}.{fingerprint}'
    assert manifest["identity"] == identity

    config = json.loads((folder / "App/PingDesk.runtimeconfig.json").read_text(encoding="utf-8"))
    options = config["runtimeOptions"]
    assert provenance["targetFramework"] == options["tfm"]
    assert provenance["runtimes"] == {item["name"]: item["version"] for item in options["includedFrameworks"]}
    deps = json.loads((folder / "App/PingDesk.deps.json").read_text(encoding="utf-8"))
    assert deps["runtimeTarget"]["name"].endswith("/" + rid)
    for package, library in deps["libraries"].items():
        if library["type"] == "package":
            name, version = package.split("/")
            assert provenance["dependencies"].get(name) == version, package
    assert set(manifest["notices"]) == {
        "Notices.txt", "Apache-2.0.txt", "LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT",
        "ASP.NET-LICENSE.txt", "ASP.NET-THIRD-PARTY-NOTICES.txt",
        "SkiaSharp-LICENSE.txt", "SkiaSharp-NOTICES.txt",
    }
    for name, checksum in manifest["notices"].items():
        data = (folder / "App" / name).read_bytes()
        assert data and hashlib.sha256(data).hexdigest() == checksum, name
    version = subprocess.check_output([binary, "--version"], text=True, timeout=30).strip()
    match = re.fullmatch(r"PingDesk (.+) \(schema (\d+)\)", version)
    assert match and match[1] == identity, version
    print("PASS: package manifest, resolved dependencies, notices and version identity")
    return identity, int(match[2])


def check_graphics(binary, root):
    """Verify the packaged renderer, then simulate an incomplete extraction."""
    result = subprocess.run([binary, "--check-exports"], capture_output=True, timeout=30)
    assert result.returncode == 0, result.stderr
    library = binary.with_name("libSkiaSharp.dll" if os.name == "nt" else "libSkiaSharp.so")
    # A second working copy on the system search path must not mask a broken bundle.
    alternate = root / "alternate"
    alternate.mkdir()
    hidden = library.rename(alternate / library.name)
    environment = os.environ.copy()
    key = "PATH" if os.name == "nt" else "LD_LIBRARY_PATH"
    environment[key] = os.pathsep.join(filter(None, [str(alternate), environment.get(key)]))
    try:
        data = root / "render-fault"
        for args in (["--check-exports"], ["--data", data, "--preflight", "--new-install", "--http"]):
            result = subprocess.run([binary, *args], capture_output=True, timeout=30, env=environment)
            diagnostic = (result.stdout + result.stderr).lower()
            assert result.returncode != 0 and library.name.lower().encode() in diagnostic, diagnostic
            assert not (data / "PingDesk.db").exists()
        # A running monitor must still be usable after a graphics dependency disappears.
        exercise(binary, binary.parent.parent, data, "http", missing_graphics=True)
    finally:
        hidden.rename(library)
    print("PASS: native graphics self-test, incomplete package rejection, health and CSV fallback")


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
    """Exhaust the sequence counter on the second loopback probe."""
    cmd = [binary, "--data", data, "--http", "--local", "--port", "0"]
    subprocess.run([*cmd, "--upgrade"], cwd=folder, check=True, timeout=15)
    device = dict(id=1, ip="127.0.0.1", name="Fixture", groups=[], interval=1)
    cfg = dict(revision=1, nextId=2, interval=5, keep=90, limit=100,
               devices=[device], groups=[])
    db = sqlite3.connect(data / "PingDesk.db")
    try:
        db.execute("insert into config values(1,?)", (json.dumps(cfg),))
        db.execute("update ledger set high=9223372036854775806")
        db.commit()
    finally:
        db.close()
    result = subprocess.run(cmd, cwd=folder, timeout=15, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT)
    assert result.returncode != 0 and b"Monitoring scheduler stopped" in result.stdout
    print("PASS: unexpected scheduler failure stops the process with a failure code")


def seed_history(path, device):
    """Populate a fixed earlier window while the service is stopped."""
    start = int(time.time()) - 600
    with closing(sqlite3.connect(path)) as db:
        high = db.execute("select high from ledger").fetchone()[0]
        # Sparse comparison traces on the six additional paused fixtures.
        others = [(device + i, start + i % 3, 10.25 + i, "", 1, high + i - 1, 250)
                  for i in range(2, 8)]
        db.executemany("insert into samples values(?,?,?,?,?,?,?)", others)
        high += len(others)
        rows = [(device + 1, start + i // 2, i + 0.5, "", 1, high + i + 1, 100 + 500 * (i % 2))
                for i in range(53)]
        rows += [(device, start, 7.25, "", 1, high + 54, 100),
                 (device, start + 2, 9.25, "", 1, high + 55, 100)]
        db.executemany("insert into samples values(?,?,?,?,?,?,?)", rows)
        db.execute("update ledger set high=?", (high + len(rows),))
        db.commit()
    return start, high + len(rows)


def check_history(request, device, start, high):
    through = request(f"/api/history-limit?id={device}&from={start}")["through"]
    url = (f"/api/history?id={device}&from={start}&to={start+26}&through={through}"
           "&filter=all&threshold=0")
    first = request(url + "&page=0")
    assert len(first) == 51
    cursor = first[49]
    second = request(url + f"&page=1&beforeTime={cursor[0]}&beforeId={cursor[3]}")
    assert second[0] == first[50] and len(second) == 3
    for i, row in enumerate(reversed(first[:50] + second)):
        assert row[:5] == [start + i // 2, i + 0.5, "", str(high - 54 + i),
                          ".600" if i % 2 else ".100"]


def exercise(binary, folder, data, scheme, missing_graphics=False, build=None):
    secure = scheme == "https"
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    cmd = [binary, "--data", data]
    user = dict(name="tester", role="Admin", password=secrets.token_urlsafe(24))
    for first in (True, False):
        path = data / "PingDesk.db"
        if not first:
            start, high = seed_history(path, device)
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
                    conn = http.client.HTTPSConnection("127.0.0.1", port, context=context, timeout=20 if path == "/api/health" else 5)
                else:
                    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=20 if path == "/api/health" else 5)
                headers = {"X-PingDesk": "1", "Content-Type": "application/json", "Cookie": cookie}
                conn.request("POST" if body else "GET", path, json.dumps(body) if body else None, headers)
                response = conn.getresponse()
                payload = response.read()
                conn.close()
                assert response.status == expected, (path, response.status, payload[:150])
                if expected != 200:
                    return payload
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
            page = request("/")
            assert b"PingDesk" in page
            if build is not None:
                # Reverse only the host's version substitution to compare the
                # actual HTTP response with the packaged source fingerprint.
                version = build[0].split("+", 1)[0].encode("ascii")
                marker = b'name="application-name" content="PingDesk v' + version + b'"'
                assert marker in page and b"__PINGDESK_VERSION__" not in page
                assert b'<div id="root"></div>' in page and b'id="third-party-notices"' in page
                original = page.replace(marker, marker.replace(version, b"__PINGDESK_VERSION__"), 1)
                manifest = json.loads((folder / "BuildManifest.json").read_bytes())
                inputs = {item["path"]: item["sha256"] for item in manifest["provenance"]["inputs"]}
                assert hashlib.sha256(original).hexdigest() == inputs["src/index.html"]
                print("PASS: served React dashboard matches the packaged build manifest")
            request("/api/setup" if first else "/api/login", user)
            health = request("/api/health")
            if build is not None:
                assert (health["build"], health["schema"]) == build
                assert health["version"] == build[0].split("+", 1)[0]
            exports = health["exports"]
            assert exports["storageReady"] and exports["graphicsReady"] == (not missing_graphics), exports
            if missing_graphics:
                assert "skia" in exports["graphicsMessage"].lower()
            assert health["scheme"] == scheme and bool(health["expires"]) == secure
            assert (data / "server.pfx").exists() == secure
            cfg = request("/api/state")["config"]
            if first:
                device = cfg["nextId"]
                cfg["devices"] = [dict(id=device, ip="127.0.0.1", name="", groups=[], interval=1)]
                cfg = request("/api/config", cfg)
                note = dict(id=device, note="Example maintenance")
                staff = []
                for role in ("Viewer", "Operator"):
                    account = dict(name="test"+role, role=role, password=secrets.token_urlsafe(24))
                    staff.append(account)
                    request("/api/users", dict(account, action="create"))
                    for duplicate in (account["name"], account["name"].upper()):
                        request("/api/users", dict(action="create", name=duplicate, role="Admin",
                                                   password=secrets.token_urlsafe(24)), 409)
                    request("/api/login", account)
                    request("/api/health", expected=403)
                    if role == "Viewer":
                        request("/api/config", cfg, 403)
                        request("/api/activity", note, 403)
                        assert request(f"/api/activity?id={device}")
                    else:
                        request("/api/config", dict(cfg, devices=[]), 400)
                        cfg["devices"].append(dict(id=device+1, ip="192.0.2.1", name='Demo, "quoted"', groups=[], paused=True))
                        cfg["devices"].extend(dict(id=device+i, ip=f"192.0.2.{i}", name=f"Trace {i}",
                                                   groups=[], paused=True) for i in range(2, 8))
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
                if first and metrics["success"] >= 2:
                    break
                if not first:
                    with closing(sqlite3.connect(path)) as db:
                        fresh = db.execute("select * from samples where id=? and seq>? and r is not null "
                                           "order by seq limit 1", (device, high)).fetchone()
                    if fresh:
                        break
                time.sleep(0.5)
            else:
                raise RuntimeError("Loopback failed: " + metrics["why"])
            if first:
                up_since = metrics["since"]
                assert 0 < up_since <= metrics["last"], metrics
            else:
                # The fresh row can commit just after the poll above. Read the API
                # again so a pending startup snapshot cannot satisfy this check.
                live = request("/api/state")["stats"][str(device)]
                assert live["last"] >= fresh[1] > up_since, live
                assert live["since"] == up_since, live
                print("PASS: device uptime retained across packaged service restart")
            now = state["serverTime"]
            if missing_graphics:
                directory = data / "Exports"
                saved = directory.rename(data / "saved-exports")
                try:
                    directory.touch()
                    error = request("/api/health")["exports"]
                    assert not error["storageReady"] and "Exports" in error["storageMessage"]
                    response = request(f"/api/export?ids={device}&from={now-90}&to={now}&filter=all&threshold=0",
                                       expected=400)
                    assert json.loads(response)["error"] == error["storageMessage"]
                finally:
                    directory.unlink(missing_ok=True)
                    saved.rename(directory)
                assert request("/api/health")["exports"]["storageReady"]
            csv = request(f"/api/export?ids={device}&from={now-90}&to={now}&filter=all&threshold=0")
            assert b"Success" in csv
            if missing_graphics:
                for fmt in ("pdf", "png", "both"):
                    error = request("/api/reports", dict(ids=[device], format=fmt, csv="combined",
                                    sections=["graphs"], **{"from": now-90, "to": now}), expected=400)
                    assert "skia" in json.loads(error)["error"].lower()
                return
            if first:
                # Keep the owner signed in while other sessions try its job.
                owner = cookie
                payload = dict(ids=[device], format="csv", csv="combined",
                               sections=["raw"], **{"from": now-90, "to": now})
                job = "/api/reports/" + request("/api/reports", payload)["id"]
                for _ in range(100):
                    if request(job)["state"] == "ready":
                        break
                    time.sleep(0.1)
                assert b"Success" in request(job + "/file")
                for other in (*staff, user):
                    cookie = ""
                    request(job, expected=401)
                    request("/api/login", other)
                    request(job, expected=400)
                    request(job + "/file", expected=400)
                    request(job + "/cancel", {"cancel": True}, 400)
                cookie = owner
                assert request(job)["state"] == "ready"
                request(job + "/cancel", {"cancel": True})
                assert request(job)["state"] == "cancelled"
                request("/api/login", user)
                cookie = owner
                request(job, expected=401)
                request(job + "/file", expected=401)
                request(job + "/cancel", {"cancel": True}, 401)
                print("PASS: report ownership across accounts, same-account sessions and revoked tickets")
            if not first:
                check_history(request, device + 1, start, high)
                check_exports(request, device, now, start, high, cfg["keep"])
        finally:
            if proc.poll() is None:
                proc.terminate()
            proc.wait(timeout=15)
    backup = data / "copy.db"
    subprocess.run([*cmd, "--backup", backup], check=True)
    db = sqlite3.connect(backup)
    try:
        assert db.execute("select * from samples where id=? and seq=?", (device, fresh[5])).fetchall() == [fresh]
    finally:
        db.close()
    if build is not None:
        info = json.loads(subprocess.check_output([binary, "--backup-info", backup], text=True, timeout=30))
        assert (info["sourceBuild"], info["schema"]) == build, info
        assert info["createdBy"] == build[0] and info["kind"] == "manual", info
        print("PASS: matching version, health and backup build identity")
    if not secure:
        check_reset(cmd, path)
    print(f"PASS: checksum, {scheme}, admin setup, loopback ICMP, CSV, restart and SQLite backup")


def check_reset(cmd, path):
    def account():
        with closing(sqlite3.connect(path)) as db:
            return db.execute("select role,salt,hash from users where name='testViewer'").fetchone()

    original = account()
    assert original[0] == "Viewer"
    reset = [*cmd, "--reset-admin"]
    for args in ([], ["--http"], ["testViewer"]):
        result = subprocess.run([*reset, *args], stdin=subprocess.DEVNULL, capture_output=True, timeout=10)
        assert result.returncode == 2 and account() == original
    if os.name == "nt":
        return  # A Windows console requires its own interactive fixture.

    import pty
    import select
    for password in ("", " " * 12, secrets.token_urlsafe(24)):
        master, slave = pty.openpty()
        try:
            with subprocess.Popen([*reset, "testViewer"], stdin=slave, stdout=slave, stderr=slave) as proc:
                try:
                    output = b""
                    while b"New password: " not in output:
                        assert select.select([master], [], [], 10)[0], "No reset prompt"
                        output += os.read(master, 4096)
                    os.write(master, (password + "\n").encode())
                    status = proc.wait(timeout=15)
                finally:
                    if proc.poll() is None:
                        proc.kill()
        finally:
            os.close(master)
            os.close(slave)
        if password.strip():
            updated = account()
            assert status == 0 and updated[0] == "Admin" and updated[1:] != original[1:]
        else:
            assert status == 2 and account() == original
    print("PASS: offline administrator reset requires a valid interactive credential")


def check_exports(request, device, now, start, high, keep):
    def generate(fmt, layout, information=False, **options):
        payload = dict(ids=[device], format=fmt, csv=layout, information=information,
                       sections=["summary", "comparison", "graphs", "loss", "outages", "raw"],
                       **{"from": now-90, "to": now})
        if layout == "comparison":
            payload.update({"ids": [device, device + 1], "from": start, "to": start + 2})
        payload.update(options)
        job = "/api/reports/" + request("/api/reports", payload)["id"]
        for _ in range(200):
            state = request(job)
            assert state["state"] != "failed", state["error"]
            if state["state"] == "ready":
                selection = state["selection"]
                assert selection["ids"] == payload["ids"]
                if payload.get("fullHistory"):
                    assert selection["to"] - selection["from"] + 1 == keep*86400
                else:
                    assert (selection["from"], selection["to"]) == (payload["from"], payload["to"])
                return request(job + "/file" + ("?preview=true" if fmt == "pdf" else ""))
            time.sleep(0.1)
        raise RuntimeError("Report timed out")

    assert generate("pdf", "summary").startswith(b"%PDF")
    assert generate("png", "combined").startswith(b"\x89PNG")
    with zipfile.ZipFile(io.BytesIO(generate("both", "individual"))) as files:
        assert files.testzip() is None and len(files.namelist()) == 2
        assert any(name.endswith(".pdf") for name in files.namelist())
        assert any(name.endswith(".csv") for name in files.namelist())
    rows = list(csv.reader(io.StringIO(generate("csv", "comparison").decode("utf-8-sig"))))
    assert rows[0][0].startswith("Timestamp (UTC)") and len(rows[0]) == 3
    expected = []
    for i, value in enumerate(["7.25", "", "", "", "9.25", ""]):
        stamp = datetime.fromtimestamp(start + i // 2, timezone.utc).strftime("%Y-%m-%d %H:%M:%S")
        expected.append([stamp, value, str(i + 0.5)])
    assert rows[1:] == expected, rows
    fields = {"ids": [device, device + 1], "from": start, "to": start + 2, "current": True}
    def parse(data):
        return list(csv.reader(io.StringIO(data.decode("utf-8-sig"))))

    panel = dict(fields, ids=list(range(device, device + 8)), sections=["comparison"])
    traces = parse(generate("csv", "comparison", **panel))
    assert traces[0][1:3] == rows[0][1:3]
    assert traces[0][3:] == [f"Trace {i} (192.0.2.{i}) ms" for i in range(2, 8)]
    assert traces[1:] == [
        row + [str(10.25 + i) if occurrence == 2 * (i % 3) else "" for i in range(2, 8)]
        for occurrence, row in enumerate(expected)
    ]
    assert generate("png", "combined", **panel).startswith(b"\x89PNG")
    assert generate("pdf", "combined", **panel).startswith(b"%PDF")
    print("PASS: eight-device comparison CSV, sparse occurrence alignment, single PNG and PDF")

    direct = (f"/api/export?ids={device},{device+1}&from={start}&to={start+2}&current=true")
    baseline = parse(request(direct + "&filter=all&threshold=0"))
    assert parse(generate("csv", "combined", **fields)) == baseline
    with zipfile.ZipFile(io.BytesIO(generate("csv", "individual", **fields))) as files:
        individual = [row for name in files.namelist() for row in parse(files.read(name))[1:]]
        assert sorted(individual) == sorted(baseline[1:])
    assert len(baseline) == 9 and {row[6] for row in baseline[1:]} == {"Current"}
    quoted = [row for row in baseline[1:] if row[0] == 'Demo, "quoted"']
    assert [row[2][-4:] for row in quoted] == [".100", ".600"] * 3
    assert [row[3] for row in quoted] == [str(i+0.5) for i in range(6)]
    assert [row[5] for row in quoted] == [str(high-54+i) for i in range(6)]
    filtered = dict(fields, filter="Above threshold", threshold=20)
    assert parse(request(direct + "&filter=Above%20threshold&threshold=20")) == baseline[:1]
    assert parse(generate("csv", "combined", **filtered)) == baseline[:1]
    invalid = [("csv", "comparison", filtered), ("csv", "summary", filtered), ("csv", "outages", filtered),
               ("png", "combined", filtered), ("pdf", "combined", dict(filtered, sections=["summary"])),
               ("both", "comparison", dict(filtered, sections=["raw"])),
               ("csv", "combined", dict(fields, ids=[device, device+500])),
               ("csv", "combined", dict(fields, ids=[device, device])),
               ("csv", "combined", dict(fields, filter="typo")),
               ("csv", "combined", {**fields, "from": now-keep*86400-120}),
               ("csv", "combined", {**fields, "to": now+86400})]
    for fmt, mode, options in invalid:
        payload = dict(options, format=fmt, csv=mode)
        payload.setdefault("sections", ["raw"])
        request("/api/reports", payload, 400)
    for url in (direct.replace(f"ids={device},{device+1}", f"ids={device},bogus"),
                direct.replace(f"ids={device},{device+1}", f"ids={device},{device+500}"),
                direct.replace(f"ids={device},{device+1}", f"ids={device},{device}"),
                direct.replace(f"from={start}", f"from={now-keep*86400-120}"),
                direct.replace(f"to={start+2}", f"to={now+86400}")):
        request(url + "&filter=all&threshold=0", expected=400)
    assert generate("pdf", "combined", **dict(filtered, sections=["raw"])).startswith(b"%PDF")
    assert parse(generate("csv", "combined", fullHistory=True))[0] == baseline[0]
    with zipfile.ZipFile(io.BytesIO(generate("both", "combined", True))) as files:
        info = files.read("Device information.csv")
        assert b"Unit A" in info and b"'=example" in info and b"Example maintenance" not in info
        assert len(files.namelist()) == 3
    print("PASS: role restrictions, atomic config, URL checks, conflict, notes and opt-in device information")
    print("PASS: PDF preview, PNG, combined PDF and CSV archive, timestamp alignment")
    print("PASS: exact export selection, filters, raw observation identity and full retained history")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as tmp:
        check(Path(sys.argv[1]).resolve(), Path(tmp))
