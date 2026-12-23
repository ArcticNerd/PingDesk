"""Run first-administrator acceptance checks against an isolated package."""
from contextlib import closing
import http.client
import json
import os
import secrets
import signal
import socket
import sqlite3
import subprocess
import time


def account(data):
    with closing(sqlite3.connect(data / "PingDesk.db")) as db:
        return db.execute("select name,role,salt,hash from users order by name").fetchall()


def terminal_setup(cmd, status, answers, stop=None):
    import pty
    import select
    import termios

    master, slave = pty.openpty()
    try:
        original = termios.tcgetattr(slave)
        with subprocess.Popen(cmd, stdin=slave, stdout=slave, stderr=slave) as proc:
            try:
                output = b""
                for prompt, answer, hidden in answers:
                    while prompt not in output:
                        assert select.select([master], [], [], 10)[0], f"Missing {prompt!r}"
                        output += os.read(master, 4096)
                    if hidden:
                        assert not termios.tcgetattr(slave)[3] & termios.ECHO, "Password prompt enables echo"
                    suffix = b"" if stop is not None and hidden else b"\n"
                    os.write(master, answer + suffix)
                if stop is not None:
                    proc.send_signal(stop)
                exit_code = proc.wait(timeout=15)
                assert exit_code == status, (stop, exit_code)
                while select.select([master], [], [], 0)[0]:
                    output += os.read(master, 4096)
                assert all(answer not in output for _, answer, hidden in answers if hidden), "Password echoed"
                assert termios.tcgetattr(slave) == original, "Terminal settings were not restored"
                # Complete any queued partial line so a failed discard cannot hide
                # behind the terminal's canonical line buffering.
                os.write(master, b"\n")
                assert select.select([slave], [], [], 1)[0], "Terminal input did not resume"
                assert os.read(slave, 4096) == b"\n", "Password input remained queued"
            finally:
                if proc.poll() is None:
                    proc.kill()
    finally:
        os.close(master)
        os.close(slave)


def check_first_admin(binary, root):
    def tool(data, *args, status=0, message=None):
        result = subprocess.run([binary, "--data", data, *args], stdin=subprocess.DEVNULL,
                                capture_output=True, timeout=30)
        assert result.returncode == status, (args, result.returncode, result.stdout, result.stderr)
        if message:
            assert message in result.stderr, result.stderr

    data = root / "standalone"
    tool(data, "--setup-admin", status=2, message=b"No PingDesk database")
    assert not data.exists()
    tool(data, "--upgrade")
    tool(data, "--setup-admin", status=2, message=b"interactive terminal")
    tool(data, "--setup-admin", "--lan", status=2, message=b"Usage:")
    assert account(data) == []
    if os.name == "nt":
        return  # A Windows console requires its own interactive fixture.

    name = b"headless-admin"
    password = "\ufeff".encode() + secrets.token_urlsafe(24).encode()
    other_password = secrets.token_urlsafe(24).encode()
    username = (b"Administrator username: ", name, False)
    credential = (b"Administrator password: ", password, True)
    confirm = (b"Confirm password: ", password, True)
    standalone = [binary, "--data", data, "--setup-admin"]
    for stop in (signal.SIGINT, signal.SIGQUIT, signal.SIGHUP, signal.SIGTERM):
        terminal_setup(standalone, -stop, [username, credential], stop=stop)
        assert account(data) == []
    terminal_setup(standalone, 2, [username, (credential[0], password * 16 + b"\n" + other_password, True)])
    assert account(data) == []
    terminal_setup(standalone, 2, [username, credential, (confirm[0], other_password, True)])
    assert account(data) == []
    terminal_setup(standalone, 0, [username, credential, confirm])
    original = account(data)
    assert len(original) == 1 and original[0][:2] == (name.decode(), "Admin")
    tool(data, "--setup-admin", status=2, message=b"before any accounts exist")
    assert account(data) == original

    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
    with subprocess.Popen([binary, "--data", data, "--existing", "--local", "--http",
                           "--port", str(port)]) as proc:
        try:
            for _ in range(100):
                assert proc.poll() is None, "PingDesk exited during setup verification"
                with closing(http.client.HTTPConnection("127.0.0.1", port, timeout=2)) as client:
                    try:
                        client.request("GET", "/api/who")
                        reply = client.getresponse()
                        assert reply.status == 200 and json.load(reply)["setup"] is False
                        break
                    except ConnectionRefusedError:
                        time.sleep(0.1)
            else:
                raise RuntimeError("PingDesk startup timed out")
            tool(data, "--setup-admin", status=2, message=b"Stop the PingDesk service")
            with closing(http.client.HTTPConnection("127.0.0.1", port, timeout=2)) as client:
                client.request("POST", "/api/login",
                               json.dumps(dict(name=name.decode(), password=password.decode())),
                               {"Content-Type": "application/json", "X-PingDesk": "1"})
                assert client.getresponse().status == 200
        finally:
            if proc.poll() is None:
                proc.terminate()
                proc.wait(timeout=15)
    assert account(data) == original

    data = root / "installer"
    update = secrets.token_hex(16)
    tool(data, "--prepare-update", update, "--http")
    tool(data, "--setup-admin", status=2, message=b"Update in progress")
    tool(data, "--setup-admin-for-install", secrets.token_hex(16), status=2, message=b"matching pending")
    tool(data, "--setup-admin-for-install", update, status=2, message=b"interactive terminal")
    assert account(data) == []
    terminal_setup([binary, "--data", data, "--setup-admin-for-install", update],
                   0, [username, credential, confirm])
    installed = account(data)
    assert len(installed) == 1 and installed[0][:2] == original[0][:2]
    tool(data, "--setup-admin-for-install", update)
    pending = data / "update.pending"
    assert pending.read_text() == update
    pending.rename(data / ("Upgrade-" + update) / "accepted")
    tool(data, "--setup-admin-for-install", update, status=2, message=b"matching pending")
    assert account(data) == installed
    print("PASS: headless setup, hidden confirmed password, server lock, sign-in and pending install gate")
