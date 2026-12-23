"""Python 3.12+, Pillow, pypdfium2 and IANA data (tzdata on Windows).

Run python qa/export_timezones.py <published PingDesk executable>.
An isolated loopback server only uses paused targets and disposable data.
"""
import csv
import http.client
import io
import json
import secrets
import socket
import sqlite3
import subprocess
import sys
import tempfile
import time
import zipfile
from contextlib import closing, contextmanager
from datetime import UTC, datetime, timedelta
from pathlib import Path
from urllib.parse import unquote, urlencode
from zoneinfo import ZoneInfo

import pypdfium2
from PIL import Image

if not __debug__:
    raise SystemExit("Enable Python assertions for export checks.")


# Two different instants both read 01:30 in New York on the first Sunday in November.
november = datetime(datetime.now(UTC).year - 1, 11, 1, 5, 30, tzinfo=UTC)
START = int((november + timedelta(days=(6 - november.weekday()) % 7)).timestamp())
END = START + 3600
SELECTION = {"ids": [1, 2], "from": START, "to": END}
OPTIONS = dict(SELECTION, format="csv", csv="combined",
               sections=["summary", "graphs", "comparison", "loss", "outages", "raw"])


@contextmanager
def server(binary, data, account, setup=False):
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    cookie = ""

    def request(path, body=None, expected=200):
        nonlocal cookie
        headers = {"X-PingDesk": "1", "Content-Type": "application/json", "Cookie": cookie}
        with closing(http.client.HTTPConnection("127.0.0.1", port, timeout=30)) as conn:
            conn.request("GET" if body is None else "POST", path,
                         None if body is None else json.dumps(body), headers)
            response = conn.getresponse()
            payload = response.read()
        assert response.status == expected, (path, response.status, payload[:200])
        if response.getheader("Set-Cookie"):
            cookie = response.headers.get_all("Set-Cookie")[-1].split(";")[0]
        if "json" in response.getheader("Content-Type", ""):
            return json.loads(payload)
        return response.getheader("Content-Disposition", ""), payload

    with subprocess.Popen([binary, "--data", data, "--local", "--http", "--port", str(port)],
                          cwd=data, stdout=subprocess.DEVNULL) as proc:
        try:
            for _ in range(150):
                assert proc.poll() is None, "Server exited"
                try:
                    who = request("/api/who")
                    assert who["local"] and who["setup"] == setup
                    break
                except ConnectionRefusedError:
                    time.sleep(0.1)
            else:
                raise RuntimeError("Server startup timed out")
            request("/api/setup" if setup else "/api/login", account)
            yield request
        finally:
            if proc.poll() is None:
                proc.terminate()


def seed(binary, data, account):
    with server(binary, data, account, setup=True) as request:
        cfg = request("/api/state")["config"]
        devices = [dict(id=i, name=f"Test {i}", ip=f"192.0.2.{i}", paused=True, groups=[])
                   for i in range(1, 10)]
        request("/api/config", dict(cfg, devices=devices, keep=900, automaticBackups=False))
    with closing(sqlite3.connect(data / "PingDesk.db")) as db:
        db.executemany("insert into samples values(?,?,?,?,?,?,?)", [
            (1, START, 10, "", 1, 1, 123), (2, START, 20, "", 1, 2, 234),
            (1, START, 15, "", 1, 3, 456), (1, END, 30, "", 1, 4, 789),
            (2, END, 40, "", 1, 5, None)])
        db.execute("update ledger set high=5")
        db.executemany("""insert into incidents(id,a,z,last,reason,lost,ended,start_ms,end_ms,tick,elapsed)
                          values(?,?,?,?,'Request timed out',1,?,111,222,1,3600111)""",
                       [(1, START, END, START, None), (2, START, None, START, END)])
        db.commit()


def generate(request, **options):
    payload = dict(OPTIONS, **options)
    job = "/api/reports/" + request("/api/reports", payload)["id"]
    for _ in range(300):
        status = request(job)
        assert status["state"] in ("queued", "running", "ready"), status
        if status["state"] == "ready":
            break
        time.sleep(0.1)
    else:
        raise RuntimeError("Report timed out")
    for field in SELECTION:
        assert status["selection"][field] == payload[field]
    disposition, content = request(job + "/file")
    zone = payload.get("timeZone") or "UTC"
    if zone == "Etc/UTC":
        zone = "UTC"
    assert status["selection"]["timeZone"] == zone
    assert status["name"] in unquote(disposition)
    check_name(status["name"], zone)
    if payload["format"] == "pdf":
        assert request(job + "/file?preview=true") == ("inline", content)
    return content


def check_name(name, zone):
    pattern = "%Y%m%d-%H%M%S" + ("" if zone == "UTC" else "%z")
    assert zone.replace("/", "_") in name, name
    for t in (START, END):
        assert datetime.fromtimestamp(t, ZoneInfo(zone)).strftime(pattern) in name, name


def stamp(zone, epoch, ms=None):
    local = datetime.fromtimestamp(epoch, ZoneInfo(zone))
    fraction = "" if ms is None else f".{ms:03d}"
    offset = "" if zone == "UTC" else " " + local.isoformat()[-6:]
    return f"{local:%Y-%m-%d %H:%M:%S}{fraction}{offset}"


def csv_rows(content):
    return list(csv.reader(io.StringIO(content.decode("utf-8-sig"))))


def unpack(content, zone):
    with zipfile.ZipFile(io.BytesIO(content)) as archive:
        assert len(archive.namelist()) == 2
        for name in archive.namelist():
            assert "/" not in name and "\\" not in name and ":" not in name
            if zone != "UTC":
                assert zone.replace("/", "_") in name, name
        return [archive.read(name) for name in archive.namelist()]


def pdf_check(content, zone):
    def compact(text):
        return "".join(text.split())

    pages = []
    with pypdfium2.PdfDocument(content) as document:
        for page in document:
            with closing(page), closing(page.get_textpage()) as text:
                pages.append(compact(text.get_text_bounded()))
    for page in pages:
        assert zone in page, page
        for t in (START, END):
            assert compact(stamp(zone, t)) in page, page
    raw = next(page for page in pages if "Pinghistory" in page and "Test1" in page)
    incidents = next(page for page in pages if "Outagehistory" in page)
    graph = next(page for page in pages if "Latencycomparison" in page)
    for t, ms in ((START, 123), (START, 456), (END, 789)):
        assert compact(stamp(zone, t, ms)) in raw, raw
    for t, ms in ((START, 111), (END, 222)):
        assert compact(stamp(zone, t, ms)) in incidents, incidents
    for t in range(START + 720, END, 720):
        assert compact(stamp(zone, t)[11:]) in graph, graph


def png_parts(content):
    with Image.open(io.BytesIO(content)) as image:
        assert image.format == "PNG" and image.size == (1684, 1190)
        # Compare x-axis labels independently of the graph and page heading.
        labels = image.crop((64, 1046, 1640, 1090))
        plot = image.crop((164, 332, 1586, 1041))
        assert len(labels.getcolors(65536)) > 1
        return labels.tobytes(), plot.tobytes()


def verify(request, zone):
    def report(**options):
        return generate(request, timeZone=zone, **options)

    query = dict(SELECTION, ids="1,2", filter="all", threshold=0)
    headers, direct = request("/api/export?" + urlencode(dict(query, timeZone=zone)))
    check_name(unquote(headers), zone)
    combined = csv_rows(report())
    assert csv_rows(direct) == combined
    if zone == "UTC":
        assert csv_rows(generate(request)) == combined
        assert csv_rows(generate(request, timeZone=None)) == combined
        assert csv_rows(generate(request, timeZone="Etc/UTC")) == combined
        assert csv_rows(request("/api/export?" + urlencode(query))[1]) == combined
        assert combined[0][2] == "Timestamp (UTC)"
    assert zone in combined[0][2]
    rows = sorted(combined[1:], key=lambda row: int(row[5]))
    expected = [(START, 123), (START, 234), (START, 456), (END, 789), (END, None)]
    assert [row[2] for row in rows] == [stamp(zone, *point) for point in expected], rows
    individual = [csv_rows(file) for file in unpack(report(csv="individual"), zone)]
    assert all(file[0] == combined[0] and len({row[0] for row in file[1:]}) == 1 for file in individual)
    assert sorted(individual[0][1:] + individual[1][1:]) == sorted(rows)
    compare = csv_rows(report(csv="comparison"))
    assert zone in compare[0][0]
    assert compare[1:] == [[stamp(zone, START), "10", "20"], [stamp(zone, START), "15", ""],
                           [stamp(zone, END), "30", "40"]], compare
    outages = csv_rows(report(csv="outages"))
    assert all(zone in label for label in outages[0][2:5])
    assert sorted(row[2:5] for row in outages[1:]) == [
        [stamp(zone, START, 111), "", stamp(zone, END, 222)],
        [stamp(zone, START, 111), stamp(zone, END, 222), ""]], outages
    summary = csv_rows(report(csv="summary"))
    assert len(summary) == 3

    pdf_check(report(format="pdf"), zone)
    pdf, raw = unpack(report(format="both"), zone)
    pdf_check(pdf, zone)
    assert csv_rows(raw) == combined
    labels, plot = png_parts(report(format="png"))
    for file in unpack(report(format="png", ids=list(range(1, 10))), zone):
        assert png_parts(file)[0] == labels
    print(f"{zone}: direct, combined, individual, comparison, outages, summary, PDF, preview, PDF+CSV, PNG and split PNG checked")
    return summary, labels, plot


def check(binary, data):
    account = dict(name="tester", role="Admin", password=secrets.token_urlsafe(24))
    seed(binary, data, account)
    with server(binary, data, account) as request:
        summary, labels, plot = verify(request, "UTC")
        for zone in ("America/New_York", "Asia/Kathmandu"):
            zoned_summary, zoned_labels, zoned_plot = verify(request, zone)
            assert zoned_summary == summary and zoned_labels != labels and zoned_plot == plot
        # A negative offset crossing midnight must adjust the calendar date too.
        zone = "America/Vancouver"
        assert csv_rows(generate(request, timeZone=zone))[1][2] == stamp(zone, START, 123)
        for zone in ("", "Invalid/Zone", "../UTC"):
            request("/api/reports", dict(OPTIONS, timeZone=zone), 400)
            query = dict(SELECTION, ids="1,2", filter="all", threshold=0, timeZone=zone)
            request("/api/export?" + urlencode(query), expected=400)
    print("Timezone isolation, invalid input and compatibility checks passed")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as folder:
        check(Path(sys.argv[1]).resolve(strict=True), Path(folder))
