"""Developer test harness: runs Peek on an invisible desktop (no focus, no real input)
as its own instance (PEEK_INSTANCE=-test, never reaches a Peek the user has open)
and drives it with `peek.exe --cmd <name>`. Test runs play no sound (ao=null).

Usage: python hd.py <peek.exe> <file> <step>...
  step = cmd:<name> | wait:<seconds> | snap:<out.png>
Prints the window title, then the lines this run added to %LOCALAPPDATA%\\Peek\\logs\\peek.log.
"""
import ctypes, ctypes.wintypes as W, os, sys, time, subprocess, shutil

k = ctypes.windll.kernel32; u = ctypes.windll.user32
exe, target, steps = sys.argv[1], sys.argv[2], sys.argv[3:]
logf = os.path.join(os.environ["LOCALAPPDATA"], "Peek", "logs", "peek.log")
start_size = os.path.getsize(logf) if os.path.exists(logf) else 0
ENV = dict(os.environ); ENV["PEEK_INSTANCE"] = "-test"
blk = "".join(f"{a}={b}" + chr(0) for a, b in ENV.items()) + chr(0)
ENVBLOCK = ctypes.create_unicode_buffer(blk, len(blk))
u.CreateDesktopW.restype = W.HANDLE
desk = u.CreateDesktopW("PeekHarness", None, None, 0, 0x10000000, None)

class SI(ctypes.Structure):
    _fields_ = [("cb", W.DWORD), ("r", W.LPWSTR), ("desk", W.LPWSTR), ("title", W.LPWSTR)] + \
        [(n, W.DWORD) for n in ("x", "y", "xs", "ys", "xc", "yc", "fill", "flags")] + \
        [("show", W.WORD), ("cb2", W.WORD), ("r2", ctypes.c_void_p), ("i", W.HANDLE), ("o", W.HANDLE), ("e", W.HANDLE)]
class PI(ctypes.Structure):
    _fields_ = [("hp", W.HANDLE), ("ht", W.HANDLE), ("pid", W.DWORD), ("tid", W.DWORD)]

si = SI(); si.cb = ctypes.sizeof(SI); si.desk = "PeekHarness"; pi = PI()
k.CreateProcessW(None, ctypes.create_unicode_buffer(f'"{exe}" "{target}"'), None, None, False, 0x400,
                 ENVBLOCK, None, ctypes.byref(si), ctypes.byref(pi))
ENUM = ctypes.WINFUNCTYPE(W.BOOL, W.HWND, W.LPARAM)

def windows():
    out = []
    def cb(h, _):
        pid = W.DWORD(); u.GetWindowThreadProcessId(h, ctypes.byref(pid))
        if pid.value == pi.pid and u.IsWindowVisible(h):
            t = ctypes.create_unicode_buffer(300); u.GetWindowTextW(h, t, 300); out.append((h, t.value))
        return True
    u.EnumDesktopWindows(desk, ENUM(cb), 0); return out

t0 = time.time(); main = None
while not main and time.time() - t0 < 15:
    time.sleep(0.1); main = next((w for w in windows() if w[1].endswith("Peek")), None)
print("window %.2fs %s" % (time.time() - t0, main[1].encode("ascii", "replace").decode() if main else None))
for step in steps:
    kind, _, arg = step.partition(":")
    if kind == "cmd":
        subprocess.run([exe, "--cmd", arg], timeout=15, env=ENV); time.sleep(0.3)
    elif kind == "wait":
        time.sleep(float(arg))
    elif kind == "snap":
        subprocess.run([exe, "--cmd", "snap"], timeout=15, env=ENV); time.sleep(1)
        shutil.copyfile(os.path.join(os.environ["TEMP"], "peek-snap.png"), arg); print("snap ->", arg)
print("alive", k.WaitForSingleObject(pi.hp, 0) != 0)
k.TerminateProcess(pi.hp, 0); k.WaitForSingleObject(pi.hp, 5000); u.CloseDesktop(desk)
with open(logf, "rb") as f:
    f.seek(start_size)
    for line in f.read().decode("utf-8", "replace").splitlines():
        print("  log", line[24:].encode("ascii", "replace").decode()[:220])
