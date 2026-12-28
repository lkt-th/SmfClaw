"""Build SmfClaw and run it against simulated forums on localhost."""
import os, subprocess, sys, tempfile
from pathlib import Path
here = Path(__file__).resolve().parent
out = tempfile.mkdtemp()
subprocess.run(["dotnet", "build", str(here.parent / "SmfClaw.csproj"), "-c", "Release", "-o", out, "-v", "q"], check=True)
env = {**os.environ, "SMF_DLL": str(Path(out, "SmfClaw.dll")), "PYTHONUTF8": "1",
       "NO_PROXY": "127.0.0.1,localhost", "no_proxy": "127.0.0.1,localhost"}
# Each test has its own port and data folder, so they can run side by side.
running = [subprocess.Popen([sys.executable, str(here / t)], env={**env, "SMFCLAW_DATA": tempfile.mkdtemp()})
           for t in ("test_export.py", "test_login.py", "test_shell.py")]
sys.exit(max([abs(p.wait()) for p in running]))
