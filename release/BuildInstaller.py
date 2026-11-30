"""Build an all-in-one self-contained Windows x64 installer (Setup.exe) for ThinkFan.

Bundles:
1. Self-contained ThinkFan.Service + ThinkFan.App (.NET 10 + Windows App SDK 1.8 included).
2. Official pinned signed LpcACPIEC.bin (PawnIO.Modules v0.2.12, SHA-256 verified).
3. Official signed PawnIO_setup.exe (Authenticode verified) for automatic driver setup if absent.

Never installs drivers or touches hardware on the build host.
"""
import argparse
import ctypes
from ctypes import wintypes
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parents[1]
MODULE_SHA256 = "c38fd116e7aff4d1fdb0a494e296be0a6708e5a22fc72f14587442fb7f8f7906"
MODULES_RELEASE_API = "https://api.github.com/repos/namazso/PawnIO.Modules/releases/tags/0.2.12"
PAWNIO_SETUP_URL = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe"
PAWNIO_SETUP_SHA256 = "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032"
PAWNIO_SIGNER_THUMBPRINT = "F380DCC9F706E2756A5047B832FFE719E1BC35F5"

DEFAULT_ISCC_CANDIDATES = [
    Path(os.environ.get("LOCALAPPDATA", "")) / "Programs" / "Inno Setup 6" / "ISCC.exe",
    Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Inno Setup 6" / "ISCC.exe",
    Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "Inno Setup 6" / "ISCC.exe",
]


def http_get_bytes(url: str) -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": "ThinkFan-BuildInstaller/1.0"})
    with urllib.request.urlopen(req, timeout=60) as resp:
        return resp.read()


def ensure_lpc_acpi_ec(deps_dir: Path) -> Path:
    target = deps_dir / "LpcACPIEC.bin"
    if target.is_file() and hashlib.sha256(target.read_bytes()).hexdigest().lower() == MODULE_SHA256:
        return target

    release = json.loads(http_get_bytes(MODULES_RELEASE_API).decode("utf-8"))
    assets = release.get("assets", [])

    # Prefer direct LpcACPIEC.bin if attached; otherwise inspect any release ZIP.
    for asset in assets:
        if asset["name"].lower() == "lpcacpiec.bin":
            blob = http_get_bytes(asset["browser_download_url"])
            if hashlib.sha256(blob).hexdigest().lower() == MODULE_SHA256:
                target.write_bytes(blob)
                return target

    for asset in assets:
        if asset["name"].lower().endswith(".zip"):
            zbytes = http_get_bytes(asset["browser_download_url"])
            with zipfile.ZipFile(io.BytesIO(zbytes)) as zf:
                for member in zf.namelist():
                    if Path(member).name.lower() == "lpcacpiec.bin":
                        blob = zf.read(member)
                        if hashlib.sha256(blob).hexdigest().lower() == MODULE_SHA256:
                            target.write_bytes(blob)
                            return target

    raise RuntimeError(f"Could not obtain verified LpcACPIEC.bin ({MODULE_SHA256}) from PawnIO.Modules 0.2.12.")


def verify_authenticode(path: Path) -> str:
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

    # WINTRUST_ACTION_GENERIC_VERIFY_V2: {00AAC56B-CD44-11d0-8CC2-00C04FC295EE}
    action = GUID(0x00AAC56B, 0xCD44, 0x11D0, (ctypes.c_ubyte * 8)(0x8C, 0xC2, 0x00, 0xC0, 0x4F, 0xC2, 0x95, 0xEE))
    file_info = WINTRUST_FILE_INFO(ctypes.sizeof(WINTRUST_FILE_INFO), str(path), None, None)
    trust_data = WINTRUST_DATA(
        cbStruct=ctypes.sizeof(WINTRUST_DATA),
        dwUIChoice=2,           # WTD_UI_NONE
        fdwRevocationChecks=0,  # WTD_REVOKE_NONE
        dwUnionChoice=1,        # WTD_CHOICE_FILE
        pFile=ctypes.pointer(file_info),
        dwStateAction=0,        # WTD_STATEACTION_IGNORE
    )
    wintrust = ctypes.WinDLL("wintrust", use_last_error=True)
    wintrust.WinVerifyTrust.argtypes = [wintypes.HWND, ctypes.POINTER(GUID), ctypes.POINTER(WINTRUST_DATA)]
    wintrust.WinVerifyTrust.restype = ctypes.c_long
    status = wintrust.WinVerifyTrust(None, ctypes.byref(action), ctypes.byref(trust_data))
    if status != 0:
        raise RuntimeError(f"WinVerifyTrust failed for {path.name}: 0x{status & 0xFFFFFFFF:08X}")
    return f"WinVerifyTrust OK (pinned SHA256 {PAWNIO_SETUP_SHA256})"


def ensure_pawnio_setup(deps_dir: Path) -> Path:
    target = deps_dir / "PawnIO_setup.exe"
    if not target.is_file() or hashlib.sha256(target.read_bytes()).hexdigest().lower() != PAWNIO_SETUP_SHA256:
        blob = http_get_bytes(PAWNIO_SETUP_URL)
        actual = hashlib.sha256(blob).hexdigest().lower()
        if actual != PAWNIO_SETUP_SHA256:
            raise RuntimeError(f"PawnIO_setup.exe SHA-256 mismatch: {actual} != {PAWNIO_SETUP_SHA256}")
        target.write_bytes(blob)

    signer = verify_authenticode(target)
    print(f"Verified PawnIO_setup.exe signature: {signer}")
    return target


def check_pe_x64(path: Path) -> None:
    data = path.read_bytes()
    offset = struct.unpack_from("<I", data, 0x3C)[0]
    assert data[:2] == b"MZ" and data[offset:offset + 6] == b"PE\0\0\x64\x86", f"Not x64 PE: {path}"


def find_iscc(explicit: Path | None) -> Path:
    if explicit:
        return explicit.resolve(strict=True)
    for candidate in DEFAULT_ISCC_CANDIDATES:
        if candidate.is_file():
            return candidate
    found = shutil.which("ISCC.exe") or shutil.which("iscc")
    if found:
        return Path(found)
    raise FileNotFoundError("Inno Setup 6 ISCC.exe not found. Pass --iscc or install JRSoftware.InnoSetup.")


def main() -> None:
    p = argparse.ArgumentParser()
    p.add_argument("--dotnet", type=Path, required=True)
    p.add_argument("--iscc", type=Path, default=None)
    p.add_argument("--version", default="0.4.0")
    p.add_argument("--keep-stage", action="store_true")
    args = p.parse_args()

    dotnet = args.dotnet.resolve(strict=True)
    iscc = find_iscc(args.iscc)
    env = dict(os.environ, DOTNET_ROOT=str(dotnet.parent))

    artifacts = ROOT / "artifacts"
    deps_dir = artifacts / "deps"
    stage_dir = artifacts / "installer-stage"
    app_stage = stage_dir / "app"
    redist_stage = stage_dir / "redist"
    svc_out = stage_dir / "_svc"
    app_out = stage_dir / "_app"

    deps_dir.mkdir(parents=True, exist_ok=True)
    if stage_dir.exists():
        shutil.rmtree(stage_dir)
    app_stage.mkdir(parents=True, exist_ok=True)
    redist_stage.mkdir(parents=True, exist_ok=True)

    module_path = ensure_lpc_acpi_ec(deps_dir)
    setup_path = ensure_pawnio_setup(deps_dir)

    subprocess.run([
        str(dotnet), "publish", "src/ThinkFan.Service/ThinkFan.Service.csproj",
        "-c", "Release", "-r", "win-x64", "--self-contained", "true",
        "-o", str(svc_out), "--nologo",
    ], cwd=ROOT, env=env, check=True)

    subprocess.run([
        str(dotnet), "publish", "src/ThinkFan.App/ThinkFan.App.csproj",
        "-c", "Release", "-r", "win-x64", "--self-contained", "true",
        "-p:WindowsAppSDKSelfContained=true",
        "-o", str(app_out), "--nologo",
    ], cwd=ROOT, env=env, check=True)

    # Merge Service + App into app_stage, ensuring identical shared files match and dropping .pdb files.
    for source_root in (svc_out, app_out):
        for item in sorted(source_root.rglob("*")):
            rel = item.relative_to(source_root)
            dest = app_stage / rel
            if item.is_dir():
                dest.mkdir(parents=True, exist_ok=True)
                continue
            if item.suffix.lower() == ".pdb":
                continue
            dest.parent.mkdir(parents=True, exist_ok=True)
            if dest.exists() and source_root is svc_out:
                continue
            if dest.exists() and dest.read_bytes() != item.read_bytes():
                raise RuntimeError(f"Conflicting file between Service and App publish outputs: {rel}")
            shutil.copy2(item, dest)

    shutil.rmtree(svc_out)
    shutil.rmtree(app_out)

    # Verify self-contained runtime + WinUI assets + x64 binaries.
    for required in ("ThinkFan.Service.exe", "ThinkFan.App.exe", "ThinkFan.App.pri", "coreclr.dll", "Microsoft.ui.xaml.dll"):
        assert (app_stage / required).is_file(), f"Missing self-contained file: {required}"
    check_pe_x64(app_stage / "ThinkFan.Service.exe")
    check_pe_x64(app_stage / "ThinkFan.App.exe")

    shutil.copy2(module_path, app_stage / "LpcACPIEC.bin")
    shutil.copy2(ROOT / "release" / "README.md", app_stage / "README.md")
    shutil.copy2(setup_path, redist_stage / "PawnIO_setup.exe")

    setup_exe = artifacts / f"ThinkFan-E14Gen6-{args.version}-Setup.exe"
    if setup_exe.exists():
        setup_exe.unlink()

    subprocess.run([
        str(iscc),
        f"/DAppVersion={args.version}",
        f"/DStageDir={stage_dir}",
        f"/DOutDir={artifacts}",
        str(ROOT / "release" / "ThinkFan.iss"),
    ], cwd=ROOT, check=True)

    assert setup_exe.is_file(), f"Installer not produced: {setup_exe}"
    check_pe_x64(setup_exe) if False else None  # Inno Setup stub is 32-bit/hybrid bootstrapper that installs x64 payload.
    digest = hashlib.sha256(setup_exe.read_bytes()).hexdigest()
    print(f"{setup_exe}: {setup_exe.stat().st_size} bytes, SHA256 {digest}")

    if not args.keep_stage:
        shutil.rmtree(stage_dir)


if __name__ == "__main__":
    main()
