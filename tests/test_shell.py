"""Interactive prompt: log in, download one topic, log out, all in one run."""
import os, subprocess, tempfile, threading
from urllib.parse import parse_qs
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
B = "http://127.0.0.1:8769/index.php"
class H(BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def out(self, body, code=200, headers={}):
        self.send_response(code); self.send_header("Content-Type", "text/html; charset=utf-8")
        for k, v in headers.items(): self.send_header(k, v)
        self.end_headers(); self.wfile.write(body.encode())
    def do_POST(self):
        d = parse_qs(self.rfile.read(int(self.headers["Content-Length"])).decode())
        ok = d["user"] == ["some one"] and d["passwrd"] == ["secret"]
        self.out("", 302, {"Location": B, **({"Set-Cookie": "SMFCookie10=good"} if ok else {})})
    def do_GET(self):
        if "action=login" in self.path: self.out(f'<form action="{B}?action=login2" id="frmLogin"></form>')
        elif "SMFCookie10=good" not in (self.headers.get("Cookie") or ""): self.out("guest")
        elif "topic=" in self.path: self.out('<title>T</title><div id="msg_1">hello</div>')
        else: self.out(f'<a href="{B}?action=logout">x</a>')
threading.Thread(target=ThreadingHTTPServer(("127.0.0.1", 8769), H).serve_forever, daemon=True).start()

out = tempfile.mkdtemp(prefix="with space ")
data = Path(os.environ["SMFCLAW_DATA"])
def shell(*lines):
    return subprocess.run(["dotnet", os.environ["SMF_DLL"]], input="\n".join(lines) + "\n", capture_output=True, text=True, encoding="utf-8", timeout=60)
# Errors must not end the session; the address, user name and password are asked for.
r = shell("/nope", "/topic", "/login", B, "some one", "wrong", "/login", "some one", "secret",
          f'/topic 12 --delay 0 --out "{out}"', "/exit", "/nope2")
assert r.returncode == 0 and "Unknown command: nope." in r.stderr and "login failed" in r.stderr and "nope2" not in r.stderr, r
assert "Logged in as some one" in r.stdout and "hello" in Path(out, "topic_12_0.html").read_text(encoding="utf-8"), r
assert "secret" not in r.stdout + r.stderr
# The next run remembers the forum and session; end of input closes the app.
r = shell(f'topic {B}?topic=13.0 --delay 0 --out "{out}"')
assert r.returncode == 0 and "Saved session found" in r.stdout and Path(out, "topic_13_0.html").exists(), r
assert "User:  some one" in r.stdout, r
# After logging out, Enter accepts the remembered name.
r = shell("/logout", "/login", "", "secret"); assert "Username [some one]" in r.stdout and "Logged in as some one" in r.stdout, r
assert "secret" not in (data/"last-forum.txt").read_text(encoding="utf-8")
# An address typed for a download is remembered too.
(data/"last-forum.txt").unlink(); shell("/topic 12 --delay 0 --out \"" + out + "\"", B)
assert (data/"last-forum.txt").read_text(encoding="utf-8").strip() == B
assert "Saved session deleted" in shell("/logout").stdout and not list(data.glob("*.cookie"))
print("shell: OK")
