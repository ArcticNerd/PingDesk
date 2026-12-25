"""Run python qa/report_layout.py <executable> [new-output-folder].

Synthetic, loopback-only Skia layout regression using the export_timezones.py dependencies.
"""
import secrets
import sqlite3
import sys
import tempfile
from contextlib import closing
from pathlib import Path

import pypdfium2
from PIL import Image

from export_timezones import END, START, generate, server, stamp


def fixture(binary, data, account):
    with server(binary, data, account, setup=True) as request:
        cfg = request("/api/state")["config"]
        group = {"id": 1, "name": "Distribution " + "W" * 80}
        devices = [dict(id=i, name="West " + "W" * 85 + f" / {i:02}", paused=True,
                        ip=f"192.0.2.{i}", groups=[1]) for i in range(1, 19)]
        devices[0]["info"] = dict(description="Wide " + "W" * 290,
                                  notes="First line\n" + "Sample row\n" * 42 + "W" * 450 + " ENDNOTES")
        request("/api/config", dict(cfg, devices=devices, groups=[group], keep=900, automaticBackups=False))
    with closing(sqlite3.connect(data / "PingDesk.db")) as db:
        rows = [(1, START + i * 5, 10.25 + i, "", 5, i + 1, 123) for i in range(36)]
        rows += [(1, START + 185, None, "Request timed out", 5, 37, 345),
                 (1, START + 190, None, "Local ping error", 5, 38, 456),
                 (1, END, 900, "", 5, 39, 789)]
        db.executemany("insert into samples values(?,?,?,?,?,?,?)", rows)
        db.execute("update ledger set high=39")
        db.execute("insert into clock_events values(20,?,-3600000)", ((START + 1000) * 1000,))
        db.executemany("insert into monitoring_gaps values(1,?,?,?,?)",
                       [(START + i, START + i + 10, step, why) for i, step, why in
                        [(210, 5, "Skipped"), (245, 0, "Paused"), (275, 0, "Service gap")]])
        db.executemany("""insert into incidents(id,a,z,last,reason,lost,start_ms,end_ms,tick,elapsed)
                          values(1,?,?,?,'Request timed out',1,111,222,1,5111)""",
                       [(START + i, START + i + 5, START + i) for i in range(0, 180, 10)])
        db.execute("update incidents set lost=1234567890 where incident=1")
        db.commit()


def samples(binary, out):
    account = dict(name="fixture", role="Admin", password=secrets.token_urlsafe(24))
    with tempfile.TemporaryDirectory() as folder:
        data = Path(folder)
        fixture(binary, data, account)
        with server(binary, data, account) as request:
            def save(name, ids, zone, sections=None, **options):
                if sections:
                    options["sections"] = sections
                content = generate(request, ids=ids, format=name.split(".")[-1], timeZone=zone, **options)
                (out / name).write_bytes(content)
            zone = "America/New_York"
            save("details.pdf", [1, 2], zone, information=True)
            save("tables.pdf", list(range(1, 19)), "Asia/Kathmandu", ["summary", "outages"])
            save("loss.pdf", [1], "UTC", ["loss"])
            save("latency.pdf", [1], "UTC", ["graphs"])
            save("individual.png", [1], "UTC")
            save("comparison.png", list(range(1, 9)), zone)
            save("measurements.csv", [1, 2], "UTC")


def check_pages(path, zone):
    pages = []
    with pypdfium2.PdfDocument(path) as doc:
        for number, page in enumerate(doc, 1):
            with closing(page), closing(page.get_textpage()) as text:
                s = text.get_text_range()
                compact = "".join(s.split())
                pages.append(compact)
                assert "Page" + str(number) in compact and zone in compact
                for when in (START, END):
                    assert "".join(stamp(zone, when).split()) in compact
                if "Latencywarnings" not in compact:
                    continue
                assert "Lost=network" in compact and "Sent" in compact
                # Use glyph bounds in PDF points, not text extraction order. The
                # original bug left just four points between the two baselines.
                def bounds(label):
                    index, length = text.search(label).get_next()
                    boxes = [text.get_charbox(i) for i in range(index, index + length)]
                    return min(b[1] for b in boxes), max(b[3] for b in boxes)
                note_bottom = bounds("Lost =")[0]
                labels = ["Peak latency", "Dashed warning"] if "Peak latency" in s else ["Packet loss"]
                for label in labels:
                    clearance = note_bottom - bounds(label)[1]
                    assert clearance >= 4, (path.name, number, label, clearance)
    return pages


def check(out):
    details = check_pages(out / "details.pdf", "America/New_York")
    tables = check_pages(out / "tables.pdf", "Asia/Kathmandu")
    for name in ("loss", "latency"):
        pages = check_pages(out / (name + ".pdf"), "UTC")
        assert len(pages) == 1 and "Latencywarnings" in pages[0]
    assert len(tables) == 4
    assert sum("Latencywarnings" in page for page in details) == 2
    summary = "".join(tables[:2])
    assert all(f"192.0.2.{i}" in summary for i in range(1, 19))
    assert all("Firstfailedcheck" in p for p in tables[2:])
    assert "1234567890" in "".join(tables[2:])
    assert "".join(tables[2:]).count("Requesttimedout") == 18
    assert sum("Pinghistory" in p for p in details) == 4
    notes = [p for p in details if "Deviceinformation" in p]
    assert len(notes) >= 2 and "ENDNOTES" in notes[-1]
    assert "".join(notes).count("Samplerow") == 42
    assert any("Noreadings" in p for p in details)
    for filename, count in (("individual.png", 1), ("comparison.png", 8)):
        with Image.open(out / filename) as image:
            assert image.size == (1684, 1190)
            gray = image.convert("L")
            for i in range(count):
                x, y = 47 + i % 4 * 195, 87 + i // 4 * 28
                # Both name and address rows must carry ink in every legend cell.
                for baseline in (y, y + 11):
                    box = (x * 2, (baseline - 6) * 2, (x + 173) * 2, baseline * 2)
                    assert gray.crop(box).getextrema()[0] < 160, (filename, i, baseline)
    print("PASS: PDF chart clearance, timestamps, full counts, pagination, notes and PNG legend rows")


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Enable Python assertions for export checks.")
    binary = Path(sys.argv[1]).resolve(strict=True)
    with tempfile.TemporaryDirectory() as tmp:
        out = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(tmp)
        if len(sys.argv) > 2:
            out.mkdir(parents=True)
        samples(binary, out)
        check(out)
