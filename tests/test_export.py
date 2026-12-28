import time, os, re, subprocess, tempfile, threading, shutil
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
DLL = os.environ["SMF_DLL"]
hits = []; busy = [0, 0]; gate = threading.Lock()  # busy: requests now, most at once
P = 8765
B = f"http://127.0.0.1:{P}/forum/index.php"
def nav(kind, i, cur, total, step):
    return '<div class="pagelinks">Pages: ' + " ".join(
        f'[<strong>{o//step+1}</strong>]' if o == cur else
        f'<a class="navPages" href="{B}?PHPSESSID=abc123&amp;{kind}={i}.{o}">{o//step+1}</a>'
        for o in range(0, total, step) if abs(o-cur) <= step or o in (0,(total-1)//step*step)) + "</div>"
class H(BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def send(self, body, ct, code=200):
        self.send_response(code); self.send_header("Content-Type", ct); self.end_headers(); self.wfile.write(body)
    def do_GET(self):
        with gate: busy[0] += 1; busy[1] = max(busy)
        time.sleep(0.03)
        with gate: busy[0] -= 1  # before replying, so the client cannot start its next request first
        self.reply()
    def reply(self):
        hits.append(self.path)
        if self.path.endswith("loop.css"): return self.send(b"@import 'index.css';", "text/css")
        if self.path.endswith("index.css"): return self.send(b"@import 'loop.css'; body{background:url(../images/bg.png)}", "text/css")
        if ".png" in self.path or "dlattach" in self.path: return self.send(b"\x89PNG", "image/png")
        m = re.search(r"(topic|board)=(\d+)\.(\d+)", self.path)
        if not m: return self.send(b"x", "text/html", 404)
        k, i, o = m[1], int(m[2]), int(m[3])
        head = '<html><head><meta http-equiv="Content-Type" content="text/html; charset=TIS-620"><title>%s</title><link rel="stylesheet" href="/forum/Themes/default/css/index.css"><script>ping()</script></head><body><a href="' + B + '?action=logout;f00=deadbeef">out</a>'
        if k == "board":
            rows = "".join(f'<tr><td><span id="msg_{t*100}"><a href="{B}?topic={t}.0">t{t}</a></span> <a href="{B}?topic={t}.new#new">new</a></td></tr>' for t in range(o+1, min(o+20, 45)+1))
            b = head % "บอร์ด" + nav(k,i,o,45,20) + f'<div id="messageindex"><table>{rows}</table></div>'
        elif i == 7:
            b = head % "login" + '<form id="frmLogin"></form>'
        else:
            total = 100 if i == 2 else 3
            posts = "".join(f'<div><a id="msg{i*100+n}"></a><h5 id="subject_{i*100+n}">สวัสดี “{n}”</h5><div class="inner" id="msg_{i*100+n}">โพสต์ <a href="{B}?topic=2.msg240#msg240">q</a> <a href="{B}?topic=2.90">trap</a> <a href="{B}?topic=9999.0">no</a><img src="{B}?PHPSESSID=abc123&amp;action=dlattach;topic={i}.0;attach=3;image"></div></div>' for n in range(o, min(o+15,total)))
            b = head % f"กระทู้ {i}" + nav(k,i,o,total,15) + f'<div id="forumposts">{posts}</div><form><input type="hidden" name="f00" value="deadbeef"></form>'
        self.send(b.encode("cp874"), "text/html")
s = ThreadingHTTPServer(("127.0.0.1", P), H); threading.Thread(target=s.serve_forever, daemon=True).start()
out = Path(tempfile.mkdtemp()); shutil.rmtree(out, ignore_errors=True)
cmd = ["dotnet", DLL, "board", B, "1", "--delay", "0", "--out", str(out)]
r = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", timeout=60)
assert 2 <= busy[1] <= 8, busy  # downloads overlap, within the limit
assert len(hits) == len(set(hits)), "something was downloaded twice"
assert len(list(out.glob("board_*"))) == 3
assert len(list(out.glob("topic_2_*"))) == 7
assert len(list(out.glob("topic_*_0.html"))) == 44
t = (out/"topic_2_0.html").read_text(encoding="utf-8")
assert "สวัสดี “1”" in t and "charset=\"utf-8\"" in t and "TIS-620" not in t
assert 'href="topic_2_30.html#msg240"' in t and "topic=9999.0" in t
for f in out.glob("*.html"):
    x = f.read_text(encoding="utf-8"); assert "deadbeef" not in x and "PHPSESSID" not in x and "<script" not in x
css = "".join(f.read_text() for f in (out/"assets").glob("*.css")); assert re.search(r'url\("\w+\.png"\)', css) and len(re.findall(r'@import "\w+\.css"', css)) == 2, css
assert 'topic_2_90.html"' in (out/"board_1_0.html").read_text(encoding="utf-8")

hits.clear(); subprocess.run(cmd, capture_output=True)
assert hits == ["/forum/index.php?topic=7.0"], hits  # resume: only the failed page

# single topics: by number and by link; the index keeps earlier topics
one = Path(tempfile.mkdtemp())
def topic(*a, base=B): return subprocess.run(["dotnet", DLL, "topic", base, "--delay", "0", "--out", str(one), *a], capture_output=True, text=True, encoding="utf-8")
assert topic("2").returncode == 0 and len(list(one.glob("topic_*.html"))) == 7 and not list(one.glob("board_*"))
assert topic(B + "?topic=3.msg301#msg301").returncode == 0
index = (one/"index.html").read_text(encoding="utf-8")
assert index.count("<li>") == 2 and "กระทู้ 2" in index and "กระทู้ 3" in index
assert topic("7").returncode == 1 and (one/"index.html").read_text(encoding="utf-8").count("<li>") == 2
assert topic("http://other.example/index.php?topic=3.0").returncode == 2 and topic("abc").returncode == 2 and topic().returncode == 2
hits.clear(); assert topic("2").returncode == 0 and not hits
(one/"_cache"/"topic_2_0.html").write_text('<title>old</title><div id="msg_200">old</div>', encoding="utf-8")
assert topic("2", "--refresh").returncode == 0 and len([h for h in hits if "topic=2." in h]) == 7, hits
assert "สวัสดี" in (one/"topic_2_0.html").read_text(encoding="utf-8")
(one/"_cache"/"topic_7_0.html").write_text("keep"); assert topic("7", "--refresh").returncode == 1
assert (one/"_cache"/"topic_7_0.html").read_text() == "keep"  # a failed refresh loses nothing
assert subprocess.run([*cmd, "--refresh"], capture_output=True).returncode == 2
busy[1] = 0; assert topic("2", "3", "--refresh", "--parallel", "1").returncode == 0 and busy[1] == 1, busy
start = time.time(); hits.clear(); topic("2", "--refresh", "--delay", "0.3"); assert time.time() - start > 0.3 * (len(hits) - 1), hits
assert topic("2", "--parallel", "0").returncode == 2
pics = Path(tempfile.mkdtemp()); page = lambda: (pics/"topic_2_0.html").read_text(encoding="utf-8")
hits.clear(); topic("2", "--out", str(pics)); assert not any("dlattach" in h for h in hits) and "PHPSESSID" not in page()
assert re.search(r'<img src="http[^"]*dlattach', page()) and any("bg.png" in h for h in hits)  # originals linked, theme kept
hits.clear(); topic("2", "--out", str(pics), "--include-images"); assert len(hits) == 1 and "dlattach" in hits[0], hits  # pages come from the cache
assert re.search(r'<img src="assets/\w+\.png"', page()), page()
hits.clear(); topic("2", "--out", str(pics)); assert not hits and 'src="assets/' in page()  # saved copies stay in use
assert "%" not in topic("2").stdout  # no status line in redirected output
os.environ["SMFCLAW_PROGRESS"] = "1"; r = topic("2", "3", "--refresh"); del os.environ["SMFCLAW_PROGRESS"]
assert all(f"[1/2] topic 2: page {n}/7" in r.stdout for n in range(2, 8)) and "page 8" not in r.stdout.split("Building")[0], r.stdout
assert "(7 pages)" in r.stdout, r.stdout
os.environ["SMFCLAW_PROGRESS"] = "1"; r = topic("2", "--delay", "0.3", "--out", tempfile.mkdtemp()); del os.environ["SMFCLAW_PROGRESS"]
assert re.search(r"page 7/7, \d+ KB/s, 0:0\d left", r.stdout), r.stdout  # speed and time left
files = re.findall(r"100% file (\d+)/(\d+), \d+\.\d MB", r.stdout); assert files and files[-1][0] == files[-1][1], r.stdout
r = topic("2", base=B.replace("/forum/", "/other/")); assert r.returncode == 1 and "already holds" in r.stderr
print("export: OK")
