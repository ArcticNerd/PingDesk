"""Opt-in large-store benchmark for a local PingDesk build. Requires Python 3.12+.

    python qa/large_store.py --work-dir /local/scratch -- /path/to/PingDesk
    python qa/large_store.py --work-dir /local/scratch --rows 10000 -- dotnet /path/to/PingDesk.dll

Use a local filesystem with several GiB free. The script creates and removes its
own scratch directory. It never installs a service. Readiness is measured through
the installer gate over HTTP on a temporary loopback port with paused devices.
Linux cache eviction is advisory and affects only files created by this script.
On other platforms the first run's cache is uncontrolled.
"""
import argparse
from contextlib import closing
import http.client
import json
import os
from pathlib import Path
import platform
import shutil
import socket
import sqlite3
import subprocess
import tempfile
import time
import uuid


SCHEMA = 122
GATE_SECONDS = 45.0
INTERVAL = 5
SQLITE_FILES = ("PingDesk.db", "PingDesk.db-wal", "PingDesk.db-shm", "PingDesk.db-journal")


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def file_bytes(root):
    total = 0
    for folder, _, names in os.walk(root):
        for name in names:
            try:
                total += (Path(folder) / name).stat().st_size
            except FileNotFoundError:
                pass  # SQLite can publish or remove a temporary file during sampling.
    return total


def resident_peak(pid):
    if not platform.system() == "Linux":
        return None
    try:
        with open(f"/proc/{pid}/status", encoding="ascii") as status:
            for line in status:
                if line.startswith("VmHWM:"):
                    return int(line.split()[1]) * 1024
    except FileNotFoundError:
        pass
    return None


def cold_hint(data):
    if not hasattr(os, "posix_fadvise"):
        return "uncontrolled"
    try:
        for name in SQLITE_FILES:
            path = data / name
            if path.exists():
                with path.open("rb") as source:
                    os.posix_fadvise(source.fileno(), 0, 0, os.POSIX_FADV_DONTNEED)
    except OSError:
        return "uncontrolled (file cache hint failed)"
    return "advisory POSIX_FADV_DONTNEED on fixture SQLite files"


def prime(data):
    block = bytearray(8 * 1024 * 1024)
    for name in SQLITE_FILES:
        path = data / name
        if path.exists():
            with path.open("rb") as source:
                while source.readinto(block):
                    pass
    return "sequential file read before launch; residency unverified"


class Benchmark:
    def __init__(self, command, data, timeout):
        self.command = command
        self.data = data
        self.timeout = timeout
        self.stages = {}
        self.temp = data / "sqlite-temp"
        self.temp.mkdir(parents=True)
        self.env = dict(os.environ, SQLITE_TMPDIR=str(self.temp), TMPDIR=str(self.temp),
                        TEMP=str(self.temp), TMP=str(self.temp))

    def run(self, name, *args, cache=None, ready=None):
        print(f"  {name}", flush=True)
        size_before = file_bytes(self.data)
        peak_bytes = size_before
        peak_rss = None
        with tempfile.TemporaryFile(dir=self.temp) as log:
            start = time.monotonic()
            with subprocess.Popen(
                [*self.command, "--data", self.data, "--http", *args],
                cwd=self.data, env=self.env, stdin=subprocess.DEVNULL,
                stdout=log, stderr=subprocess.STDOUT,
            ) as proc:
                try:
                    while True:
                        rss = resident_peak(proc.pid)
                        if rss is not None:
                            peak_rss = max(peak_rss or 0, rss)
                        peak_bytes = max(peak_bytes, file_bytes(self.data))
                        code = proc.poll()
                        now = time.monotonic()
                        if code is not None:
                            require(ready is None and code == 0, f"PingDesk exited {code}")
                            elapsed = now - start
                            break
                        if now - start > self.timeout:
                            raise TimeoutError(f"{name} exceeded {self.timeout:g}s")
                        if ready is not None and ready():
                            elapsed = time.monotonic() - start
                            break
                        time.sleep(0.05)
                except Exception:
                    log.seek(0)
                    print(log.read().decode(errors="replace"), end="", flush=True)
                    raise
                finally:
                    if proc.poll() is None:
                        proc.terminate()
                        try:
                            proc.wait(timeout=15)
                        except subprocess.TimeoutExpired:
                            proc.kill()
                            proc.wait()
                            raise RuntimeError(f"{name} did not stop after termination")
                if ready is not None and os.name != "nt":
                    require(proc.returncode == 0, f"Foreground shutdown exited {proc.returncode}")
            log.seek(0)
            output = log.read().decode(errors="replace")
        size_after = file_bytes(self.data)
        result = dict(seconds=round(elapsed, 3), cache=cache, bytes_before=size_before,
                      bytes_after=size_after, sampled_peak_file_bytes=max(peak_bytes, size_after),
                      sampled_peak_rss_bytes=peak_rss)
        if ready is not None:
            result["within_45s"] = elapsed <= GATE_SECONDS
        self.stages[name] = result
        print(f"    {json.dumps(result)}", flush=True)
        return output.strip()

    def start(self, name, update, build, cache):
        with socket.socket() as address:
            address.bind(("127.0.0.1", 0))
            port = address.getsockname()[1]

        def ready():
            try:
                with closing(http.client.HTTPConnection("127.0.0.1", port, timeout=0.25)) as conn:
                    conn.request("GET", "/api/upgrade-ready")
                    response = conn.getresponse()
                    return response.status == 200 and response.read() == f"{update} {build}".encode()
            except (OSError, http.client.HTTPException):
                return False

        self.run(name, "--existing", "--local", "--port", str(port), cache=cache, ready=ready)


def seed(bench, rows, devices, base):
    bench.run("provision", "--upgrade")
    cfg = dict(
        revision=1, nextId=devices + 1, interval=INTERVAL, keep=90, limit=100, groups=[],
        devices=[dict(id=i, ip="127.0.0.1", name=f"Fixture {i}", groups=[], paused=True)
                 for i in range(1, devices + 1)],
    )
    fixture = bench.data / "PingDesk.db"
    per_device, remainder = divmod(rows, devices)
    with closing(sqlite3.connect(fixture)) as db:
        # Use SQLite to stream rows into the legacy key in order, one device per
        # transaction. Start with a database provisioned by the measured build.
        db.executescript("""
            pragma journal_mode=delete;
            drop table samples;
            drop table incidents;
            drop table ledger;
            drop table clock_events;
            drop table policies;
            drop table pingdesk_build;
            create table samples(
                id integer, t integer, r real, reason text, step integer,
                primary key(id,t)
            ) without rowid;
            create table incidents(
                id integer, a integer, z integer, last integer, reason text,
                lost integer, ended integer, primary key(id,a)
            ) without rowid;
            create index ongoing on incidents(id) where z is null and ended is null;
            pragma user_version=0;
        """)
        with db:
            db.execute("insert into config values(1,?)", (json.dumps(cfg),))
            db.executemany(
                "insert into incidents values(?,?,?,?,?,?,null)",
                ((i, base, base + INTERVAL, base, "Request timed out", 1)
                 for i in range(1, devices + 1)),
            )
        for device in range(1, devices + 1):
            with db:
                db.execute("""
                    with recursive tick(n) as (
                        values(0) union all select n+1 from tick where n+1 < ?
                    )
                    insert into samples
                    select ?, ?+n*?, case when n%20<>0 then 8.25 end,
                           case when n%20=0 then 'Request timed out' else '' end, ? from tick
                """, (per_device + (device <= remainder), device, base, INTERVAL, INTERVAL))
    return cfg


def verify(path, schema, cfg, rows, base, backup_kind=None):
    print(f"  verify {path.name} (schema {schema})", flush=True)
    with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True)) as db:
        require(db.execute("pragma user_version").fetchone() == (schema,), "schema mismatch")
        require(db.execute("pragma integrity_check").fetchall() == [("ok",)], "integrity check failed")
        config_row = db.execute("select json from config where id=1").fetchone()
        require(config_row is not None and json.loads(config_row[0]) == cfg, "configuration changed")
        devices = len(cfg["devices"])
        per_device, remainder = divmod(rows, devices)
        seq_check = """
            or seq is not ((id-1)*:per_device + min(id-1,:remainder) + (t-:base)/:step + 1)
            or ms is not null
        """ if schema == SCHEMA else ""
        values = db.execute(f"""
            select id,count(*),sum(case when (t-:base)%:step<>0 or step is not :step
                or r is not (case when ((t-:base)/:step)%20<>0 then 8.25 end)
                or reason is not (case when ((t-:base)/:step)%20=0
                    then 'Request timed out' else '' end)
                {seq_check} then 1 else 0 end),min(t),max(t)
            from samples group by id order by id
        """, dict(base=base, step=INTERVAL, per_device=per_device, remainder=remainder)).fetchall()
        expected = []
        for device in range(1, devices + 1):
            count = per_device + (device <= remainder)
            expected.append((device, count, 0, base, base + (count - 1) * INTERVAL))
        require(values == expected, "device, reading, or sequence mismatch")
        incident_extra = ",elapsed,uncertain" if schema == SCHEMA else ""
        incidents = db.execute(
            f"select id,a,z,last,reason,lost,ended{incident_extra} from incidents order by id"
        ).fetchall()
        expected_incidents = []
        for device in range(1, devices + 1):
            incident = (device, base, base + INTERVAL, base, "Request timed out", 1, None)
            expected_incidents.append(incident + ((INTERVAL * 1000, 1) if schema == SCHEMA else ()))
        require(incidents == expected_incidents, "incidents changed during migration or backup")
        if schema == SCHEMA:
            require(db.execute("select high from ledger where key=1").fetchone() == (rows,),
                    "reading ledger mismatch")
            policies = db.execute("select id,first_seq from policies order by id").fetchall()
            require(policies == [(i, rows + 1) for i in range(1, devices + 1)],
                    "baseline policy sequence mismatch")
        if backup_kind:
            require(db.execute("select schema_id,kind from pingdesk_backup where id=1").fetchone()
                    == (schema, backup_kind), "backup metadata mismatch")
            require(db.execute("pragma journal_mode").fetchone() == ("delete",), "backup needs WAL")


def check_size(command, root, rows, devices, timeout):
    print(f"{rows:,} readings across {devices} paused devices", flush=True)
    base = int(time.time()) - ((rows + devices - 1) // devices) * INTERVAL - 60
    report = {}
    for label, cache_mode in (("first", cold_hint), ("primed", prime)):
        data = root / label
        bench = Benchmark(command, data, timeout)
        version = bench.run("version", "--version")
        prefix, separator, suffix = version.rpartition(" (schema ")
        require(separator and prefix.startswith("PingDesk ") and suffix == f"{SCHEMA})",
                f"unexpected candidate version: {version}")
        build = prefix.removeprefix("PingDesk ")
        seed_start = time.monotonic()
        cfg = seed(bench, rows, devices, base)
        print(f"  fixture ready after {time.monotonic() - seed_start:.3f}s", flush=True)
        fixture = data / "PingDesk.db"
        legacy_bytes = fixture.stat().st_size
        if label == "first":
            bench.run("legacy_preflight", "--existing", "--preflight", cache=cache_mode(data))
        update = uuid.uuid4().hex
        bench.run("prepare_migration", "--existing", "--prepare-update", update, cache=cache_mode(data))
        backup = data / "Backups" / f"Before-{SCHEMA}-{update}.db"
        require((data / "update.pending").read_text() == update, "invalid update marker")
        if label == "first":
            bench.start("first_startup", update, build, cold_hint(data))
            bench.start("primed_startup", update, build, prime(data))
            # Finish benchmarking the stopped current store outside the gate.
            # This fixture owns both markers. No further candidate startup runs.
            (data / "update.pending").unlink()
            bench.run("current_preflight", "--existing", "--preflight", cache=cold_hint(data))
            manual = data / "manual.db"
            bench.run("current_backup", "--existing", "--backup", str(manual), cache=cold_hint(data))
            verify(manual, SCHEMA, cfg, rows, base, "manual")
        verify(backup, 0, cfg, rows, base, "upgrade")
        verify(fixture, SCHEMA, cfg, rows, base)
        report[label] = dict(build=build, legacy_bytes=legacy_bytes, migrated_bytes=fixture.stat().st_size,
                             verified_readings=rows, stages=bench.stages)
        shutil.rmtree(data)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--work-dir", type=Path, required=True, help="existing local scratch parent")
    parser.add_argument("--rows", type=int, nargs="+", default=[5_000_000, 20_000_000])
    parser.add_argument("--devices", type=int, default=128)
    parser.add_argument("--timeout", type=float, default=300, help="per-process seconds")
    parser.add_argument("--json", type=Path, help="write the results to a new JSON file")
    parser.add_argument("command", nargs=argparse.REMAINDER, help="PingDesk executable or dotnet and DLL")
    args = parser.parse_args()
    command = args.command[1:] if args.command[:1] == ["--"] else args.command
    if (not command or len(command) not in (1, 2) or not args.work_dir.is_dir()
            or not 1 <= args.devices <= 500 or any(n < args.devices for n in args.rows)
            or args.timeout <= 0):
        parser.error("supply an existing scratch parent, PingDesk command, valid device/row counts and timeout")
    executable = shutil.which(command[0])
    if executable is None:
        parser.error(f"cannot find {command[0]}")
    command[0] = str(Path(executable).resolve())
    if len(command) == 2:
        command[1] = str(Path(command[1]).resolve(strict=True))
    if args.json and args.json.exists():
        parser.error("choose a new JSON output path")

    results = dict(platform=platform.platform(), python=platform.python_version(),
                   fixture_sqlite=sqlite3.sqlite_version, devices=args.devices,
                   gate_seconds=GATE_SECONDS, runs={})
    with tempfile.TemporaryDirectory(prefix="pingdesk-large-store-", dir=args.work_dir.resolve()) as scratch:
        for rows in args.rows:
            results["runs"][rows] = check_size(command, Path(scratch), rows, args.devices, args.timeout)
    if args.json:
        with args.json.open("x", encoding="utf-8") as result_file:
            json.dump(results, result_file, indent=2)
            result_file.write("\n")
    print(json.dumps(results, indent=2), flush=True)
    missed_gate = any(not stage.get("within_45s", True) for run in results["runs"].values()
                      for sample in run.values() for stage in sample["stages"].values())
    if missed_gate:
        print("FAIL: readiness exceeded the 45-second installer gate", flush=True)
    return int(missed_gate)


if __name__ == "__main__":
    raise SystemExit(main())
