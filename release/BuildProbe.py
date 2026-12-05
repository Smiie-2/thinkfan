"""Build portable, self-contained hardware probe packages for Windows and Linux contributors.

Windows (`--rid win-x64`):
  Bundles ThinkFan.Probe.exe, signed LpcACPIEC.bin & LpcThinkpadEC.bin, PawnIO_setup.exe,
  Run-Probe.cmd, Run-Probe.ps1, and README.txt into ThinkFan-Probe-<ver>-win-x64.zip.

Linux (`--rid linux-x64`):
  Bundles self-contained ThinkFan.Probe, run-probe.sh, and README.txt into
  ThinkFan-Probe-<ver>-linux-x64.tar.gz.

Never installs drivers or touches hardware on the build host.
"""
import argparse
import ctypes
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import shutil
import struct
import subprocess
import tarfile
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parents[1]
MODULES_RELEASE_API = "https://api.github.com/repos/namazso/PawnIO.Modules/releases/tags/0.2.12"
MODULES = {
    "LpcACPIEC.bin": "c38fd116e7aff4d1fdb0a494e296be0a6708e5a22fc72f14587442fb7f8f7906",
    "LpcThinkpadEC.bin": "54bbf7f10d3511abfff167597485926ddf1587045f6ae849671cfaa85f97a1db",
}
PAWNIO_SETUP_URL = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe"
PAWNIO_SETUP_SHA256 = "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032"


def http_get_bytes(url: str) -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": "ThinkFan-BuildProbe/1.0"})
    with urllib.request.urlopen(req, timeout=60) as resp:
        return resp.read()


def verify_authenticode(path: Path) -> None:
    if os.name != "nt":
        return

    from ctypes import wintypes

    class GUID(ctypes.Structure):
        _fields_ = [
            ("Data1", wintypes.DWORD),
            ("Data2", wintypes.WORD),
            ("Data3", wintypes.WORD),
            ("Data4", ctypes.c_ubyte * 8),
        ]

    class WINTRUST_FILE_INFO(ctypes.Structure):
        _fields_ = [
            ("cbStruct", wintypes.DWORD),
            ("pcwszFilePath", wintypes.LPCWSTR),
            ("hFile", wintypes.HANDLE),
            ("pgKnownSubject", ctypes.POINTER(GUID)),
        ]

    class WINTRUST_DATA(ctypes.Structure):
        _fields_ = [
            ("cbStruct", wintypes.DWORD),
            ("pPolicyCallbackData", ctypes.c_void_p),
            ("pSIPClientData", ctypes.c_void_p),
            ("dwUIChoice", wintypes.DWORD),
            ("fdwRevocationChecks", wintypes.DWORD),
            ("dwUnionChoice", wintypes.DWORD),
            ("pFile", ctypes.POINTER(WINTRUST_FILE_INFO)),
            ("dwStateAction", wintypes.DWORD),
            ("hWVTStateData", wintypes.HANDLE),
            ("pwszURLReference", wintypes.LPCWSTR),
            ("dwProvFlags", wintypes.DWORD),
            ("dwUIContext", wintypes.DWORD),
            ("pSignatureSettings", ctypes.c_void_p),
        ]

    action = GUID(0x00AAC56B, 0xCD44, 0x11D0, (ctypes.c_ubyte * 8)(0x8C, 0xC2, 0x00, 0xC0, 0x4F, 0xC2, 0x95, 0xEE))
    file_info = WINTRUST_FILE_INFO(ctypes.sizeof(WINTRUST_FILE_INFO), str(path), None, None)
    trust_data = WINTRUST_DATA(
        cbStruct=ctypes.sizeof(WINTRUST_DATA),
        dwUIChoice=2,
        fdwRevocationChecks=0,
        dwUnionChoice=1,
        pFile=ctypes.pointer(file_info),
        dwStateAction=0,
    )
    wintrust = ctypes.WinDLL("wintrust", use_last_error=True)
    wintrust.WinVerifyTrust.argtypes = [wintypes.HWND, ctypes.POINTER(GUID), ctypes.POINTER(WINTRUST_DATA)]
    wintrust.WinVerifyTrust.restype = ctypes.c_long
    status = wintrust.WinVerifyTrust(None, ctypes.byref(action), ctypes.byref(trust_data))
    if status != 0:
        raise RuntimeError(f"WinVerifyTrust failed for {path.name}: 0x{status & 0xFFFFFFFF:08X}")


def download_pinned_modules(deps_dir: Path) -> dict[str, Path]:
    paths: dict[str, Path] = {}
    missing = [name for name, sha in MODULES.items()
               if not (deps_dir / name).is_file() or hashlib.sha256((deps_dir / name).read_bytes()).hexdigest().lower() != sha]
    if missing:
        release = json.loads(http_get_bytes(MODULES_RELEASE_API).decode("utf-8"))
        assets = release.get("assets", [])
        for asset in assets:
            for name in list(missing):
                if asset["name"].lower() == name.lower():
                    blob = http_get_bytes(asset["browser_download_url"])
                    if hashlib.sha256(blob).hexdigest().lower() == MODULES[name]:
                        (deps_dir / name).write_bytes(blob)
                        missing.remove(name)
        if missing:
            for asset in assets:
                if asset["name"].lower().endswith(".zip") and missing:
                    zbytes = http_get_bytes(asset["browser_download_url"])
                    with zipfile.ZipFile(io.BytesIO(zbytes)) as zf:
                        for member in zf.namelist():
                            mname = Path(member).name
                            for name in list(missing):
                                if mname.lower() == name.lower():
                                    blob = zf.read(member)
                                    if hashlib.sha256(blob).hexdigest().lower() == MODULES[name]:
                                        (deps_dir / name).write_bytes(blob)
                                        missing.remove(name)
        if missing:
            raise RuntimeError(f"Could not obtain verified PawnIO modules: {missing}")

    for name in MODULES:
        paths[name] = deps_dir / name
    return paths


def download_pawnio_setup(deps_dir: Path) -> Path:
    target = deps_dir / "PawnIO_setup.exe"
    if not target.is_file() or hashlib.sha256(target.read_bytes()).hexdigest().lower() != PAWNIO_SETUP_SHA256:
        blob = http_get_bytes(PAWNIO_SETUP_URL)
        actual = hashlib.sha256(blob).hexdigest().lower()
        if actual != PAWNIO_SETUP_SHA256:
            raise RuntimeError(f"PawnIO_setup.exe SHA-256 mismatch: {actual} != {PAWNIO_SETUP_SHA256}")
        target.write_bytes(blob)
    verify_authenticode(target)
    return target


def check_pe_x64(path: Path) -> None:
    data = path.read_bytes()
    offset = struct.unpack_from("<I", data, 0x3C)[0]
    assert data[:2] == b"MZ" and data[offset:offset + 6] == b"PE\0\0\x64\x86", f"Not x64 PE: {path}"


def check_elf_x64(path: Path) -> None:
    data = path.read_bytes()
    assert data[:4] == b"\x7fELF" and data[4] == 2 and data[18:20] == b"\x3e\x00", f"Not x86-64 ELF: {path}"


def build_win(dotnet: Path, env: dict[str, str], version: str) -> None:
    artifacts = ROOT / "artifacts"
    deps_dir = artifacts / "deps-probe"
    stage_dir = artifacts / "probe-stage-win"
    archive = artifacts / f"ThinkFan-Probe-{version}-win-x64.zip"

    deps_dir.mkdir(parents=True, exist_ok=True)
    if stage_dir.exists():
        shutil.rmtree(stage_dir)
    stage_dir.mkdir(parents=True, exist_ok=True)

    try:
        modules = download_pinned_modules(deps_dir)
        pawnio_setup = download_pawnio_setup(deps_dir)

        subprocess.run([
            str(dotnet), "publish", "src/ThinkFan.Probe/ThinkFan.Probe.csproj",
            "-c", "Release", "-r", "win-x64", "--self-contained", "true",
            "-p:PublishSingleFile=true",
            "-p:IncludeNativeLibrariesForSelfExtract=true",
            "-p:DebugType=none",
            "-o", str(stage_dir), "--nologo",
        ], cwd=ROOT, env=env, check=True)

        probe_exe = stage_dir / "ThinkFan.Probe.exe"
        assert probe_exe.is_file(), f"Missing {probe_exe}"
        check_pe_x64(probe_exe)

        entries: dict[str, bytes] = {
            "Run-Probe.cmd": (ROOT / "release" / "probe" / "Run-Probe.cmd").read_bytes(),
            "Run-Probe.ps1": (ROOT / "release" / "probe" / "Run-Probe.ps1").read_bytes(),
            "README.txt": (ROOT / "release" / "probe" / "README.txt").read_bytes(),
            "bin/ThinkFan.Probe.exe": probe_exe.read_bytes(),
            "bin/LpcACPIEC.bin": modules["LpcACPIEC.bin"].read_bytes(),
            "bin/LpcThinkpadEC.bin": modules["LpcThinkpadEC.bin"].read_bytes(),
            "redist/PawnIO_setup.exe": pawnio_setup.read_bytes(),
        }

        candidate = stage_dir / archive.name
        with zipfile.ZipFile(candidate, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
            for name, content in sorted(entries.items()):
                item = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
                zf.writestr(item, content, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)

        with zipfile.ZipFile(candidate) as zf:
            assert zf.testzip() is None
            assert zf.namelist() == sorted(entries)

        candidate.replace(archive)
        digest = hashlib.sha256(archive.read_bytes()).hexdigest()
        print(f"{archive}: {len(entries)} entries, {archive.stat().st_size} bytes, SHA256 {digest}")
    finally:
        shutil.rmtree(stage_dir, ignore_errors=True)
        shutil.rmtree(deps_dir, ignore_errors=True)


def build_linux(dotnet: Path, env: dict[str, str], version: str) -> None:
    artifacts = ROOT / "artifacts"
    artifacts.mkdir(parents=True, exist_ok=True)
    stage_dir = artifacts / "probe-stage-linux"
    archive = artifacts / f"ThinkFan-Probe-{version}-linux-x64.tar.gz"

    if stage_dir.exists():
        shutil.rmtree(stage_dir)
    stage_dir.mkdir(parents=True, exist_ok=True)

    try:
        subprocess.run([
            str(dotnet), "publish", "src/ThinkFan.Probe/ThinkFan.Probe.csproj",
            "-c", "Release", "-r", "linux-x64", "--self-contained", "true",
            "-p:PublishSingleFile=true",
            "-p:IncludeNativeLibrariesForSelfExtract=true",
            "-p:DebugType=none",
            "-o", str(stage_dir), "--nologo",
        ], cwd=ROOT, env=env, check=True)

        probe_bin = stage_dir / "ThinkFan.Probe"
        assert probe_bin.is_file(), f"Missing {probe_bin}"
        check_elf_x64(probe_bin)

        run_sh = (ROOT / "release" / "probe" / "run-probe.sh").read_bytes().replace(b"\r\n", b"\n")
        readme = (ROOT / "release" / "probe" / "README.txt").read_bytes().replace(b"\r\n", b"\n")

        candidate = stage_dir / archive.name
        with tarfile.open(candidate, "w:gz") as tf:
            def add_bytes(name: str, data: bytes, mode: int) -> None:
                info = tarfile.TarInfo(name=name)
                info.size = len(data)
                info.mode = mode
                info.mtime = 1767225600
                tf.addfile(info, io.BytesIO(data))

            add_bytes("run-probe.sh", run_sh, 0o755)
            add_bytes("README.txt", readme, 0o644)
            add_bytes("bin/ThinkFan.Probe", probe_bin.read_bytes(), 0o755)

        candidate.replace(archive)
        digest = hashlib.sha256(archive.read_bytes()).hexdigest()
        print(f"{archive}: 3 entries, {archive.stat().st_size} bytes, SHA256 {digest}")
    finally:
        shutil.rmtree(stage_dir, ignore_errors=True)


def main() -> None:
    default_rid = "win-x64" if platform.system() == "Windows" else "linux-x64"
    p = argparse.ArgumentParser()
    p.add_argument("--dotnet", type=Path, default=None)
    p.add_argument("--version", default="0.5.1")
    p.add_argument("--rid", choices=("win-x64", "linux-x64", "all"), default=default_rid)
    args = p.parse_args()

    dotnet = args.dotnet or Path(shutil.which("dotnet") or "dotnet")
    dotnet = dotnet.resolve(strict=True)
    env = dict(os.environ, DOTNET_ROOT=str(dotnet.parent))

    if args.rid in ("win-x64", "all"):
        build_win(dotnet, env, args.version)
    if args.rid in ("linux-x64", "all"):
        build_linux(dotnet, env, args.version)


if __name__ == "__main__":
    main()
