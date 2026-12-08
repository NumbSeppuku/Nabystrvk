"""Render the worktree notch on a private Windows desktop without installing it."""

import argparse
import ctypes as c
from ctypes import wintypes as w
from pathlib import Path
import struct
import subprocess
import uuid


class Startup(c.Structure):
    _fields_ = [
        ("size", w.DWORD), ("reserved", w.LPWSTR), ("desktop", w.LPWSTR), ("title", w.LPWSTR),
        ("x", w.DWORD), ("y", w.DWORD), ("width", w.DWORD), ("height", w.DWORD),
        ("columns", w.DWORD), ("rows", w.DWORD), ("fill", w.DWORD), ("flags", w.DWORD),
        ("show", w.WORD), ("reserved_size", w.WORD), ("reserved_bytes", c.c_void_p),
        ("stdin", w.HANDLE), ("stdout", w.HANDLE), ("stderr", w.HANDLE),
    ]


class Process(c.Structure):
    _fields_ = [("handle", w.HANDLE), ("thread", w.HANDLE), ("pid", w.DWORD), ("tid", w.DWORD)]


def launch(exe, args):
    user = c.WinDLL("user32", use_last_error=True)
    kernel = c.WinDLL("kernel32", use_last_error=True)
    user.CreateDesktopW.argtypes = (w.LPCWSTR, w.LPCWSTR, c.c_void_p, w.DWORD, w.DWORD, c.c_void_p)
    user.CreateDesktopW.restype = w.HANDLE
    user.CloseDesktop.argtypes = (w.HANDLE,)
    kernel.CreateProcessW.argtypes = (
        w.LPCWSTR, w.LPWSTR, c.c_void_p, c.c_void_p, w.BOOL, w.DWORD, c.c_void_p, w.LPCWSTR,
        c.POINTER(Startup), c.POINTER(Process),
    )
    kernel.WaitForSingleObject.argtypes = (w.HANDLE, w.DWORD)
    kernel.GetExitCodeProcess.argtypes = (w.HANDLE, c.POINTER(w.DWORD))
    kernel.TerminateProcess.argtypes = (w.HANDLE, w.DWORD)
    kernel.CloseHandle.argtypes = (w.HANDLE,)

    name = "NabyScapeFixture" + uuid.uuid4().hex
    desktop = user.CreateDesktopW(name, None, None, 0, 0x1FF, None)
    if not desktop:
        raise c.WinError(c.get_last_error())
    try:
        startup = Startup(size=c.sizeof(Startup), desktop=name)
        process = Process()
        command = c.create_unicode_buffer(subprocess.list2cmdline([str(exe), *args]))
        if not kernel.CreateProcessW(str(exe), command, None, None, False, 0, None, str(exe.parent),
                                     c.byref(startup), c.byref(process)):
            raise c.WinError(c.get_last_error())
        try:
            if kernel.WaitForSingleObject(process.handle, 35000) != 0:
                kernel.TerminateProcess(process.handle, 1)
                kernel.WaitForSingleObject(process.handle, 5000)
                raise TimeoutError("Private desktop diagnostic did not finish")
            result = w.DWORD()
            if not kernel.GetExitCodeProcess(process.handle, c.byref(result)):
                raise c.WinError(c.get_last_error())
            return result.value
        finally:
            kernel.CloseHandle(process.thread)
            kernel.CloseHandle(process.handle)
    finally:
        user.CloseDesktop(desktop)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    exe = args.exe.resolve(strict=True)
    output = args.out.resolve()
    output.mkdir()
    invalid_request = b"{}"
    rejected = b'{"accepted":false}'
    host = subprocess.run(
        [str(exe), str(output / "app.nabyscape.zen_selection.json"), "zen-selection@nabyscape.app"],
        input=struct.pack("<I", len(invalid_request)) + invalid_request, capture_output=True, timeout=8, check=True,
    )
    if host.stdout != struct.pack("<I", len(rejected)) + rejected or host.stderr:
        raise RuntimeError("Worktree native entry point did not reject the malformed stdio request")
    print("PASS  Native executable rejects malformed input over redirected stdio")
    code = launch(exe, ["--background", "--isolated-diagnostics", "--diagnostics", str(output), "--zen-selection-only"])
    checks = output / "checks-progress.txt"
    results = checks.read_text(encoding="utf-8") if checks.exists() else ""
    print(results, end="")
    if code or not results or any(line.startswith("FAIL") for line in results.splitlines()):
        raise SystemExit("Private desktop diagnostic failed")


if __name__ == "__main__":
    main()
