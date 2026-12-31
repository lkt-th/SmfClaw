import time, os, re, sqlite3, subprocess, tempfile, threading, shutil
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
DLL = os.environ["SMF_DLL"]
edits = {}  # (topic, post): text
gone = set(); broken = set()  # deleted (topic, post) pairs; paths that answer with a login page
posts_in = {2: 100}  # posts per topic; the others have 3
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
        head = '<html><head><meta http-equiv="Content-Type" content="text/html; charset=TIS-620"><title>%s</title><link rel="stylesheet" href="/forum/Themes/default/css/index.css"><link rel="index" href="' + B + '?board=1.0"><script>ping()</script></head><body><a href="' + B + '?action=logout;f00=deadbeef">out</a>'
        if k == "board":
            rows = "".join(f'<tr><td><span id="msg_{t*100}"><a href="{B}?topic={t}.0">t{t}</a></span> <a href="{B}?topic={t}.new#new">new</a></td></tr>' for t in range(o+1, min(o+20, 45)+1))
            b = head % "บอร์ด" + nav(k,i,o,45,20) + f'<div id="messageindex"><table>{rows}</table></div>'
        elif i == 7 or (i, o) in broken:
            b = head % "login" + '<form id="frmLogin"></form>'
        else:
            left = [n for n in range(posts_in.get(i, 3)) if (i, n) not in gone]; total = len(left); o = min(o, (total-1)//15*15)  # SMF shows the last page when asked for a later one
            posts = "".join(f'<div><a id="msg{i*100+n}"></a><h5 id="subject_{i*100+n}">สวัสดี “{n}”</h5><div class="inner" id="msg_{i*100+n}">โพสต์ {edits.get((i, n), "")}<div class="quoteheader"><div>วันนี้ {len(hits)}</div></div> <a href="{B}?topic=2.msg240#msg240">q</a> <a href="{B}?topic=2.90">trap</a> <a href="{B}?topic=9999.0">no</a><img src="{B}?PHPSESSID=abc123&amp;action=dlattach;topic={i}.0;attach=3;image"></div></div>' + (f'<div id="msg_{i*100+n}">ad {len(hits)}</div>' if n == left[o] else "") for n in left[o:o+15])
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
    x = f.read_text(encoding="utf-8"); assert "deadbeef" not in x and "PHPSESSID" not in x and ("<script" not in x or f.name == "index.html")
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
assert index.index("กระทู้ 3") < index.index("กระทู้ 2") and "<span>7 หน้า</span>" in index and "<h1>127.0.0.1</h1>" in index
(one/"smfclaw.db").unlink(); (one/"index.html").write_text('<ul><li><a href="topic_2_0.html">กระทู้ 2</a></li>\n<li><a href="topic_3_0.html">a &amp; b</a></li></ul>', encoding="utf-8")  # as 1.2.0 wrote it
assert topic("2").returncode == 0; index = (one/"index.html").read_text(encoding="utf-8")
assert index.count("<li>") == 2 and ">a &amp; b</a>" in index and "<h2>กระทู้" in index, index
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
# new posts: compared with the saved copy, which stays as it was
def check(*a, base=B, to=one): return subprocess.run(["dotnet", DLL, "check", base, "--delay", "0", "--out", str(to), *a], capture_output=True, text=True, encoding="utf-8")
state = lambda: {f: f.stat().st_mtime_ns for f in one.rglob("*") if f.is_file()}
before = state(); hits.clear(); r = check()
assert r.returncode == 0 and "topic 2: no new posts" in r.stdout and "topic 3: no new posts" in r.stdout, r
assert sorted(h for h in hits if "topic=" in h) == ["/forum/index.php?topic=2.90", "/forum/index.php?topic=3.0"], hits
posts_in.update({2: 140, 3: 5}); r = check()  # topic 2 grows by whole pages, topic 3 within its page
assert "topic 2: 40 new posts" in r.stdout and "topic 3: 2 new posts" in r.stdout and "Done: 2 topics" in r.stdout, r
r = check("3"); assert "topic 3: 2 new" in r.stdout and "topic 2" not in r.stdout, r
posts_in[2] = 40; assert "topic 2: no new posts" in check("2").stdout  # posts were deleted
r = check("3", "9999"); assert r.returncode == 0 and "topic 9999: not saved" in r.stderr and "1 failures" in r.stdout, r
assert check("9999").returncode == 1 and check(to=tempfile.mkdtemp()).returncode == 1 and check("--refresh").returncode == 2
assert check(base=B.replace("/forum/", "/other/")).returncode == 1 and state() == before
assert topic("3", "--refresh").returncode == 0 and "topic 3: no new posts" in check("3").stdout
# deleted posts stay in the saved copy
keep = Path(tempfile.mkdtemp()); refresh = lambda: topic("2", "--refresh", "--out", str(keep))
olds = lambda d=keep: sorted(f.name for f in d.glob("old_*")); text = lambda name: (keep/name).read_text(encoding="utf-8")
posts_in[2] = 31; refresh(); assert not olds() and (keep/"topic_2_30.html").exists() and "ถูกลบ" not in text("topic_2_0.html")
gone.add((2, 5)); broken.add((2, 15)); r = refresh()  # a page fails: what was replaced is safe already
assert "kept 1 earlier" in r.stdout and len(olds()) == 1 and 'id="msg_205"' in text(olds()[0]), r
broken.clear(); r = refresh()  # every later post moves up and the last page disappears
assert "kept 1 earlier" in r.stdout and len(olds()) == 1 and olds(keep/"_cache") == olds() and not (keep/"topic_2_30.html").exists(), (r, olds())
assert f'href="{olds()[0]}#msg205"' in text("topic_2_0.html") and f'href="{olds()[0]}#msg205"' in text("topic_2_15.html")
assert 'id="msg_205"' not in text("topic_2_0.html") and "PHPSESSID" not in text(olds()[0]) and "deadbeef" not in text(olds()[0])
assert "no new posts" in check("2", to=keep).stdout
gone.update({(2, 20), (2, 30)}); r = refresh(); assert "kept 3 earlier" in r.stdout and all(f"#msg{n}" in text("topic_2_0.html") for n in (205, 220, 230)), r
hits.clear(); r = topic("2", "--out", str(keep)); assert not hits and "kept 3 earlier" in r.stdout and "#msg205" in text("topic_2_0.html"), r
gone.clear(); refresh(); assert not olds() and not olds(keep/"_cache") and "ถูกลบ" not in text("topic_2_0.html")  # restored on the forum
# every version of an edited post stays; quote dates and inserted blocks that change by themselves do not count
edits[2, 3] = "สอง"; r = refresh(); assert "kept 1 earlier post versions; 0 posts" in r.stdout and len(olds()) == 1, r
edits[2, 3] = "สาม"; r = refresh(); assert "kept 2 earlier" in r.stdout and len(olds()) == 2, r
new, old = olds()[1], olds()[0]; page = text("topic_2_0.html")
assert "สาม" in page and "สอง" not in page and "สอง" in text(new) and "สอง" not in text(old) and "สาม" not in text(old)
assert page.index(f'href="{new}#msg203"') < page.index(f'href="{old}#msg203"') and page.count("เวอร์ชันของโพสต์นี้") == 1, page
assert 'href="topic_2_0.html#msg203">[ปัจจุบัน]' in text(old) and f'href="{new}#msg203"' in text(old)
gone.add((2, 3)); r = refresh(); assert "kept 3 earlier post versions; 1 posts" in r.stdout and all("ถูกลบจากเว็บแล้ว" in text(f) for f in olds()), r
hits.clear(); r = topic("2", "--out", str(keep)); assert not hits and "kept 3 earlier" in r.stdout and len(olds()) == 3, r
gone.clear(); edits.clear()
r = topic("2", base=B.replace("/forum/", "/other/")); assert r.returncode == 1 and "already holds" in r.stderr
# the database lists the folder; files from before it are added, and it is made again when lost or damaged
def rows(d):
    db = sqlite3.connect(d/"smfclaw.db"); r = db.execute("SELECT kind, id, title, pages FROM items ORDER BY kind, id").fetchall(); db.close(); return r
assert len(rows(out)) == 45 and rows(out)[:2] == [("board", 1, "บอร์ด", 3), ("topic", 1, "กระทู้ 1", 1)] and ("topic", 2, "กระทู้ 2", 7) in rows(out), rows(out)
# topics that came with a board are listed on its page only, unless they were downloaded by themselves first
listed = lambda d: re.findall(r'<li><a href="(\w+)_0\.html"', (d/"index.html").read_text(encoding="utf-8"))
hidden = lambda d: (d/"index.html").read_text(encoding="utf-8").count("<li hidden>")  # shown by a search only
assert listed(out) == ["board_1"] and hidden(out) == 44; topic("2", "--refresh", "--out", str(out)); assert listed(out) == ["board_1"], listed(out)
(out/"smfclaw.db").unlink(); check("--delay", "0", to=out); assert listed(out) == ["board_1"] and len(rows(out)) == 45, listed(out)  # from before the database
mix = Path(tempfile.mkdtemp()); topic("30", "3", "--out", str(mix)); subprocess.run([*cmd[:-1], str(mix), "--max-topics", "4"], capture_output=True)
assert sorted(listed(mix)) == ["board_1", "topic_3", "topic_30"] and len(rows(mix)) == 6, (listed(mix), rows(mix))
subprocess.run([*cmd[:-1], str(mix), "--max-topics", "2"], capture_output=True)  # a smaller run still leads to the topics of the earlier one
assert len(listed(mix)) == 3 and 'href="topic_4_0.html"' in (mix/"board_1_0.html").read_text(encoding="utf-8"), listed(mix)
(mix/"smfclaw.db").unlink(); check(to=mix); assert sorted(listed(mix)) == ["board_1", "topic_3", "topic_30"], listed(mix)  # the index still tells
(mix/"board_1_0.html").unlink(); check(to=mix); assert len(listed(mix)) == 5 and hidden(mix) == 0, listed(mix)  # nothing else leads to them now
# a folder from 1.3.0, which has no database and whose index does not tell where topics came from
def old_folder():
    d = Path(tempfile.mkdtemp()); subprocess.run([*cmd[:-1], str(d), "--max-topics", "3"], capture_output=True); (d/"smfclaw.db").unlink()
    page = (d/"board_1_0.html").read_text(encoding="utf-8"); topic("15", "--out", str(d)); (d/"smfclaw.db").unlink()
    assert "topic_15_0" not in page; (d/"index.html").write_text("".join(f'<li><a href="{n}_0.html">x</a>' for n in ("board_1", "topic_1", "topic_2", "topic_3", "topic_15")), encoding="utf-8"); return d
d = old_folder(); check(to=d); assert sorted(listed(d)) == ["board_1", "topic_15"], listed(d)  # the board's page links to 15 on the forum
d = old_folder(); topic("2", "--refresh", "--out", str(d)); assert sorted(listed(d)) == ["board_1", "topic_15"], listed(d)  # imported before the download
# a run that stops while building has recorded how its topics were asked for
def stopped(d, *a):
    (d/"index.html").unlink(missing_ok=True); (d/"index.html").mkdir()  # the last step fails
    r = subprocess.run(["dotnet", DLL, *a, "--delay", "0", "--out", str(d)], capture_output=True, text=True, encoding="utf-8"); (d/"index.html").rmdir(); assert r.returncode == 1, r
d = Path(tempfile.mkdtemp()); stopped(d, "topic", B, "15"); subprocess.run([*cmd[:-1], str(d)], capture_output=True); assert sorted(listed(d)) == ["board_1", "topic_15"], listed(d)
d = Path(tempfile.mkdtemp()); stopped(d, "board", B, "1", "--max-topics", "3"); check(to=d); assert listed(d) == ["board_1"], listed(d)
# another program holding the database: what it saved meanwhile is not lost from the index
d = Path(tempfile.mkdtemp()); topic("3", "4", "--out", str(d)); (d/"topic_4_0.html").unlink()
db = sqlite3.connect(d/"smfclaw.db", isolation_level=None); db.execute("BEGIN IMMEDIATE")
p = subprocess.Popen(["dotnet", DLL, "check", B, "--delay", "0", "--out", str(d)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL); time.sleep(2); assert p.poll() is None
shutil.copy(d/"topic_3_0.html", d/"topic_99_0.html"); db.execute("COMMIT"); db.close(); p.wait(30); assert sorted(listed(d)) == ["topic_3", "topic_99"], listed(d)
# a database that cannot be used: saved topics are still listed, and a download says so before it starts
(d/"smfclaw.db").unlink(); (d/"smfclaw.db").mkdir(); r = check(to=d); assert "Checking 2 topics" in r.stdout, r
hits.clear(); r = topic("5", "--out", str(d)); assert r.returncode == 1 and "smfclaw.db" in r.stderr and not hits, (r, hits)
lib = Path(tempfile.mkdtemp()); topic("2", "3", "4", "--out", str(lib)); full = rows(lib); assert len(full) == 3, full
(lib/"smfclaw.db").unlink(); (lib/"index.html").write_text('<ul><li><a href="topic_2_0.html">a &amp; b</a></li></ul>', encoding="utf-8")  # 3 and 4 are not listed
assert check("2", to=lib).returncode == 0 and not (lib/"smfclaw.db").exists()
check(to=lib); assert rows(lib) == [("topic", 2, "a & b", full[0][3]), *full[1:]], rows(lib)
index = (lib/"index.html").read_text(encoding="utf-8"); assert index.count("<li>") == 3 and ">a &amp; b</a>" in index and 'type="search"' in index
(lib/"topic_4_0.html").unlink(); check(to=lib); assert len(rows(lib)) == 2 and "topic_4_0" not in (lib/"index.html").read_text(encoding="utf-8")
(lib/"smfclaw.db").write_text("damaged " * 200); r = check(to=lib); assert r.returncode == 0 and rows(lib) == [("topic", 2, "a & b", full[0][3]), full[1]], r
empty = Path(tempfile.mkdtemp()); (empty/"index.html").write_text("mine"); check(to=empty); assert [f.name for f in empty.iterdir()] == ["index.html"] and (empty/"index.html").read_text() == "mine"
print("export: OK")
