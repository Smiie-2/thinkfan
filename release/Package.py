"""Publish and verify the framework-dependent Windows x64 release. Never run it."""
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
args = p.parse_args()
dotnet = args.dotnet.resolve(strict=True)
env = dict(os.environ, DOTNET_ROOT=str(dotnet.parent))
artifacts = root / "artifacts"
artifacts.mkdir(exist_ok=True)
archive = artifacts / "ThinkFan-E14Gen6-0.3.0-win-x64-installer-fix.zip"

with tempfile.TemporaryDirectory(prefix="package-", dir=artifacts) as temp:
    work = Path(temp)
    data = {name: (root / "release" / name).read_bytes() for name in ("README.md", "Install.ps1", "Uninstall.ps1")}
    for component in ("ThinkFan.Service", "ThinkFan.Desktop"):
        target = work / component
        subprocess.run([str(dotnet), "publish", f"src/{component}/{component}.csproj", "-c", "Release", "-r", "win-x64",
                        "--self-contained", "false", "-o", str(target), "--nologo"], cwd=root, env=env, check=True)
        for file in target.iterdir():
            assert file.is_file() and re.fullmatch(r"[A-Za-z0-9_.-]+", file.name), f"Unexpected publish entry: {file}"
            if file.suffix not in {".exe", ".dll", ".json"}:
                assert file.suffix == ".pdb", file
                continue
            key = "payload/" + file.name
            byte_data = file.read_bytes()
            assert key not in data or data[key] == byte_data, f"Conflicting shared library: {file.name}"
            data[key] = byte_data
        pe = data[f"payload/{component}.exe"]
        offset = struct.unpack_from("<I", pe, 0x3C)[0]
        assert pe[:2] == b"MZ" and pe[offset:offset+6] == b"PE\0\0\x64\x86", f"Not x64: {component}"
        cfg = json.loads(data[f"payload/{component}.runtimeconfig.json"])["runtimeOptions"]
        refs = {item["name"]: item["version"] for item in cfg.get("frameworks", [cfg.get("framework", {})])}
        assert cfg["tfm"] == "net10.0" and refs["Microsoft.NETCore.App"].startswith("10.0.")
        if component == "ThinkFan.Desktop":
            assert refs["Microsoft.WindowsDesktop.App"].startswith("10.0.")
        deps = json.loads(data[f"payload/{component}.deps.json"])
        selected = deps["targets"][deps["runtimeTarget"]["name"]]
        for asset in selected.values():
            for dependency in asset.get("runtime", {}):
                assert "payload/" + Path(dependency).name in data, f"Missing published runtime file: {dependency}"
    assert not any("pawnio" in name.lower() or name.lower().endswith((".bin", ".sys")) for name in data)

    candidate = work / archive.name
    with zipfile.ZipFile(candidate, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for name, contents in sorted(data.items()):
            item = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
            z.writestr(item, contents, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
    with zipfile.ZipFile(candidate) as z:
        assert z.testzip() is None
        assert z.namelist() == sorted(data)
        for name, contents in data.items():
            assert z.read(name) == contents, name
    candidate.replace(archive)

payload = archive.read_bytes()
assert len(payload) < 50_000_000
print(f"{archive}: {len(data)} entries, {len(payload)} bytes, SHA256 {hashlib.sha256(payload).hexdigest()}")
