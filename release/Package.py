"""Publish and verify the framework-dependent Windows x64 ThinkFan release.

Publishes the WinUI dashboard (ThinkFan.App) and the Windows service, verifies the payload is x64,
framework-dependent, references the expected runtimes and contains no driver or PawnIO material,
then writes a deterministic ZIP under artifacts/ and prints its size and SHA-256.

Never installs, starts or elevates anything; never touches hardware.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import tempfile
import zipfile

root = Path(__file__).resolve().parents[1]
p = argparse.ArgumentParser()
p.add_argument("--dotnet", type=Path, required=True)
p.add_argument("--version", default="0.4.0")
args = p.parse_args()
dotnet = args.dotnet.resolve(strict=True)
env = dict(os.environ, DOTNET_ROOT=str(dotnet.parent))
artifacts = root / "artifacts"
artifacts.mkdir(exist_ok=True)
archive = artifacts / f"ThinkFan-E14Gen6-{args.version}-win-x64.zip"

COMPONENTS = ("ThinkFan.Service", "ThinkFan.App")
ALLOWED_SUFFIXES = {".exe", ".dll", ".json", ".pri", ".winmd"}


def publish(component: str, target: Path) -> None:
    subprocess.run([str(dotnet), "publish", f"src/{component}/{component}.csproj", "-c", "Release",
                    "-r", "win-x64", "--self-contained", "false", "-o", str(target), "--nologo"],
                   cwd=root, env=env, check=True)


def check_pe_x64(name: str, data: bytes) -> None:
    offset = struct.unpack_from("<I", data, 0x3C)[0]
    assert data[:2] == b"MZ" and data[offset:offset + 6] == b"PE\0\0\x64\x86", f"Not x64: {name}"


with tempfile.TemporaryDirectory(prefix="package-", dir=artifacts) as temp:
    work = Path(temp)
    data: dict[str, bytes] = {}

    for name in ("README.md", "Install.ps1", "Uninstall.ps1"):
        data[name] = (root / "release" / name).read_bytes()

    app_target = work / "ThinkFan.App"
    svc_target = work / "ThinkFan.Service"
    publish("ThinkFan.Service", svc_target)
    publish("ThinkFan.App", app_target)

    # The service publishes first; the app's payload is a superset of the shared runtime files, so
    # its copy wins and identical shared files must match byte for byte.
    for target in (svc_target, app_target):
        for file in sorted(target.iterdir()):
            assert file.is_file(), f"Unexpected publish directory: {file}"
            assert re.fullmatch(r"[A-Za-z0-9_.-]+", file.name), f"Unexpected publish entry: {file.name}"
            if file.suffix not in ALLOWED_SUFFIXES:
                assert file.suffix == ".pdb", f"Unexpected payload suffix: {file.name}"
                continue
            key = "payload/" + file.name
            blob = file.read_bytes()
            if key in data and target is svc_target:
                assert data[key] == blob, f"Conflicting shared file: {file.name}"
            data[key] = blob

    # x64 + framework-dependent checks for both executables.
    for component in COMPONENTS:
        check_pe_x64(component, data[f"payload/{component}.exe"])
        cfg = json.loads(data[f"payload/{component}.runtimeconfig.json"])["runtimeOptions"]
        refs = {item["name"]: item["version"]
                for item in cfg.get("frameworks", [cfg.get("framework", {})])}
        assert cfg["tfm"] == "net10.0", cfg["tfm"]
        assert refs["Microsoft.NETCore.App"].startswith("10.0."), refs
        if component == "ThinkFan.App":
            # WinUI 3 does not reference Microsoft.WindowsDesktop.App (that is WPF/WinForms);
            # the Windows App Runtime 1.8 is a separate machine install checked by Install.ps1.
            assert "Microsoft.NETCore.App" in refs, refs
            deps = json.loads(data["payload/ThinkFan.App.deps.json"])
            assert any(k.startswith("Microsoft.WindowsAppSDK/") for k in deps["libraries"]), \
                "WindowsAppSDK library missing from the app payload"
            assert "payload/ThinkFan.App.pri" in data, "Missing WinUI resource index (.pri)"

    # Never ship driver material or PawnIO binaries.
    assert not any(re.search(r"pawnio|\.bin$|\.sys$", name.lower()) for name in data)

    # Every runtime file declared by deps.json must be present.
    for component in COMPONENTS:
        deps = json.loads(data[f"payload/{component}.deps.json"])
        selected = deps["targets"][deps["runtimeTarget"]["name"]]
        for asset in selected.values():
            for dependency in asset.get("runtime", {}):
                assert "payload/" + Path(dependency).name in data, f"Missing runtime file: {dependency}"

    candidate = work / archive.name
    with zipfile.ZipFile(candidate, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for name, contents in sorted(data.items()):
            item = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
            z.writestr(item, contents, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)

    with zipfile.ZipFile(candidate) as z:
        assert z.testzip() is None
        assert z.namelist() == sorted(data), "Archive manifest mismatch"
        for name, contents in data.items():
            assert z.read(name) == contents, name
    candidate.replace(archive)

payload = archive.read_bytes()
assert len(payload) < 50_000_000, f"Archive is {len(payload)} bytes; Telegram limit is 50 MB"
print(f"{archive}: {len(data)} entries, {len(payload)} bytes, SHA256 {hashlib.sha256(payload).hexdigest()}")
