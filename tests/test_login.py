import subprocess, tempfile, threading, os
from urllib.parse import parse_qs
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
B="http://127.0.0.1:8767/index.php"; posts=[]; formhost=["127.0.0.1"]
class H(BaseHTTPRequestHandler):
    def log_message(s,*a): pass
    def out(s,b,code=200,h={}):
        s.send_response(code); s.send_header("Content-Type","text/html; charset=TIS-620")
        for k,v in h.items(): s.send_header(k,v)
        s.end_headers(); s.wfile.write(b.encode("cp874"))
    def form(s,e=""): return f'<form action="{B}?action=search2"><input type="hidden" name="z" value="1"></form><form action="{B.replace("127.0.0.1",formhost[0])}?action=login2" name="frmLogin" id="frmLogin" method="post">{e}<input type="text" name="user"><input type="password" name="passwrd"><input type="hidden" name="hash_passwrd" value=""><input type="hidden" name="ab12" value="tok"></form>'
    def do_POST(s):
        d=parse_qs(s.rfile.read(int(s.headers["Content-Length"])).decode(),encoding="cp874",keep_blank_values=True); posts.append((s.headers.get("Host"),d))
        good=d["user"]==["สมชาย"] and d["passwrd"]==["p&ss +ก"] and d.get("ab12")==["tok"] and "PHPSESSID=s1" in s.headers.get("Cookie","")
        if good: s.out("",302,{"Set-Cookie":"SMFCookie10=good; path=/","Location":B+"?action=login2;sa=check;member=1"})
        else: s.out(s.form('<p class="error">รหัสผ่านไม่ถูกต้อง</p>'))
    def do_GET(s):
        inn="SMFCookie10=good" in (s.headers.get("Cookie") or "")
        if "action=login" in s.path and "login2" not in s.path: s.out(s.form(),200,{"Set-Cookie":"PHPSESSID=s1; path=/"})
        elif not inn: s.out("guest "+s.form())
        elif "board=" in s.path: s.out(f'<div id="messageindex"><a href="{B}?topic=1.0">t</a></div>')
        elif "topic=" in s.path: s.out('<div id="msg_1">ลับ</div>')
        else: s.out(f'<a href="{B}?action=logout;ab12=tok">x</a>')
threading.Thread(target=ThreadingHTTPServer(("0.0.0.0",8767),H).serve_forever,daemon=True).start()

DLL=os.environ["SMF_DLL"]; OUT=tempfile.mkdtemp()
ROOT=Path(os.environ["SMFCLAW_DATA"])
def run(cmd,*a,inp="",env={}):
    posts.clear(); r=subprocess.run(["dotnet",DLL,cmd,B,*a],capture_output=True,text=True,encoding="utf-8",input=inp,env={**os.environ,**env})
    return r
P="p&ss +ก"; U=["--user","สมชาย"]; X=["1","--delay","0","--out",OUT]
files=lambda:list(ROOT.glob("http_127.0.0.1_8767_*.cookie"))
r=run("board",*X); assert r.returncode==1 and "guest" in r.stdout
r=run("login",*U,"--pass","bad"); assert r.returncode==1 and "รหัสผ่านไม่ถูกต้อง" in r.stderr and len(posts)==1 and not files()
assert run("login",*U,"--pass",P).returncode==0 and len(files())==1 and (os.name=="nt" or oct(files()[0].stat().st_mode)[-3:]=="600")
assert run("board",*X).returncode==0 and not posts and "ลับ" in Path(OUT,"topic_1_0.html").read_text(encoding="utf-8")
assert run("login",*U,env={"SMF_PASSWORD":P}).returncode==0
if os.name!="nt": assert run("login",*U,inp=P+"\n").returncode==0  # piped Thai text depends on the Windows console code page
good=files()[0].read_text(); Path(OUT,"ck.txt").write_text("Cookie: "+good)
files()[0].write_text("SMFCookie10=old"); r=run("board",*X); assert r.returncode==3 and "expired" in r.stderr
assert run("board",*X,"--cookie-file",str(Path(OUT,"ck.txt"))).returncode==0
assert run("logout").returncode==0 and not files()
formhost[0]="localhost"; assert run("login",*U,"--pass",P).returncode==1 and not posts
assert run("board","--user","x").returncode==2 and run("login").returncode==2 and run("board").returncode==2
print("login: OK")
