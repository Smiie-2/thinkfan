"""Build Linux x64 release packages for ThinkFan:
1. Universal tarball: artifacts/ThinkFan-E14Gen6-<ver>-linux-x64.tar.gz
2. Debian/Ubuntu package: artifacts/thinkfan_<ver>_amd64.deb (via dpkg-deb)
3. Portable GUI AppImage: artifacts/ThinkFan-E14Gen6-<ver>-x86_64.AppImage (if appimagetool is present)

Never touches real hardware or installs services on the build host.
"""
import argparse
import hashlib
import io
import os
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def check_elf_x64(path: Path) -> None:
    data = path.read_bytes()
    assert data[:4] == b"\x7fELF" and data[4] == 2 and data[18:20] == b"\x3e\x00", f"Not x86-64 ELF: {path}"


def read_lf(path: Path) -> bytes:
    return path.read_bytes().replace(b"\r\n", b"\n")


def merge_outputs(svc_out: Path, app_out: Path, dest_dir: Path) -> None:
    for source_root in (svc_out, app_out):
        for item in sorted(source_root.rglob("*")):
            rel = item.relative_to(source_root)
            dest = dest_dir / rel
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


def build_tarball(app_stage: Path, artifacts: Path, version: str) -> Path:
    archive = artifacts / f"ThinkFan-E14Gen6-{version}-linux-x64.tar.gz"
    linux_dir = ROOT / "release" / "linux"
    root_name = f"ThinkFan-E14Gen6-{version}-linux-x64"

    if archive.exists():
        archive.unlink()

    with tarfile.open(archive, "w:gz") as tf:
        def add_bytes(rel: str, data: bytes, mode: int) -> None:
            info = tarfile.TarInfo(name=f"{root_name}/{rel}")
            info.size = len(data)
            info.mode = mode
            info.mtime = 1767225600
            tf.addfile(info, io.BytesIO(data))

        add_bytes("install.sh", read_lf(linux_dir / "install.sh"), 0o755)
        add_bytes("uninstall.sh", read_lf(linux_dir / "uninstall.sh"), 0o755)
        add_bytes("thinkfan.service", read_lf(linux_dir / "thinkfan.service"), 0o644)
        add_bytes("thinkpad_acpi.conf", read_lf(linux_dir / "thinkpad_acpi.conf"), 0o644)
        add_bytes("thinkfan.desktop", read_lf(linux_dir / "thinkfan.desktop"), 0o644)
        add_bytes("thinkfan.svg", read_lf(linux_dir / "thinkfan.svg"), 0o644)
        add_bytes("README.md", read_lf(ROOT / "release" / "README.md"), 0o644)

        for item in sorted(app_stage.rglob("*")):
            if item.is_dir():
                continue
            rel = item.relative_to(app_stage).as_posix()
            mode = 0o755 if os.access(item, os.X_OK) or item.name in ("ThinkFan.Service", "ThinkFan.App") else 0o644
            add_bytes(f"app/{rel}", item.read_bytes(), mode)

    digest = hashlib.sha256(archive.read_bytes()).hexdigest()
    print(f"{archive}: {archive.stat().st_size} bytes, SHA256 {digest}")
    return archive


def build_deb(app_stage: Path, stage_dir: Path, artifacts: Path, version: str) -> Path | None:
    dpkg_deb = shutil.which("dpkg-deb")
    if not dpkg_deb:
        print("Skipping .deb build: dpkg-deb not found.")
        return None

    linux_dir = ROOT / "release" / "linux"
    with tempfile.TemporaryDirectory(prefix="thinkfan-deb-") as tmp_dir:
        deb_root = Path(tmp_dir) / "deb"
        (deb_root / "DEBIAN").mkdir(parents=True, exist_ok=True)
        os.chmod(deb_root / "DEBIAN", 0o755)
        (deb_root / "opt" / "thinkfan").mkdir(parents=True, exist_ok=True)
        (deb_root / "etc" / "systemd" / "system").mkdir(parents=True, exist_ok=True)
        (deb_root / "etc" / "modprobe.d").mkdir(parents=True, exist_ok=True)
        (deb_root / "usr" / "share" / "applications").mkdir(parents=True, exist_ok=True)
        (deb_root / "usr" / "share" / "icons" / "hicolor" / "scalable" / "apps").mkdir(parents=True, exist_ok=True)

        shutil.copytree(app_stage, deb_root / "opt" / "thinkfan", dirs_exist_ok=True)
        os.chmod(deb_root / "opt" / "thinkfan" / "ThinkFan.Service", 0o755)
        os.chmod(deb_root / "opt" / "thinkfan" / "ThinkFan.App", 0o755)

        (deb_root / "etc" / "systemd" / "system" / "thinkfan.service").write_bytes(read_lf(linux_dir / "thinkfan.service"))
        (deb_root / "etc" / "modprobe.d" / "thinkpad_acpi.conf").write_bytes(read_lf(linux_dir / "thinkpad_acpi.conf"))
        (deb_root / "usr" / "share" / "applications" / "thinkfan.desktop").write_bytes(read_lf(linux_dir / "thinkfan.desktop"))
        (deb_root / "usr" / "share" / "icons" / "hicolor" / "scalable" / "apps" / "thinkfan.svg").write_bytes(
            read_lf(linux_dir / "thinkfan.svg"))

        installed_kb = sum(p.stat().st_size for p in deb_root.rglob("*") if p.is_file()) // 1024
        control = (
            f"Package: thinkfan\n"
            f"Version: {version}\n"
            f"Section: utils\n"
            f"Priority: optional\n"
            f"Architecture: amd64\n"
            f"Installed-Size: {installed_kb}\n"
            f"Maintainer: ThinkFan Contributors\n"
            f"Depends: systemd, kmod\n"
            f"Description: Fan control service and desktop dashboard for ThinkPad E14 Gen 6\n"
        ).encode("utf-8")
        (deb_root / "DEBIAN" / "control").write_bytes(control)

        postinst = (
            "#!/bin/sh\nset -e\n"
            "TARGET_USER=\"${SUDO_USER:-root}\"\n"
            "/opt/thinkfan/ThinkFan.Service --configure-install live \"$TARGET_USER\" || true\n"
            "if [ -d /run/systemd/system ]; then\n"
            "  systemctl daemon-reload || true\n"
            "  systemctl enable thinkfan.service || true\n"
            "  systemctl restart thinkfan.service || true\n"
            "fi\n"
        ).encode("utf-8")
        prerm = (
            "#!/bin/sh\nset -e\n"
            "if [ -d /run/systemd/system ]; then\n"
            "  systemctl disable --now thinkfan.service || true\n"
            "fi\n"
        ).encode("utf-8")
        postrm = (
            "#!/bin/sh\nset -e\n"
            "if [ \"$1\" = \"purge\" ]; then\n"
            "  rm -rf /etc/thinkfan /run/thinkfan\n"
            "fi\n"
            "if [ -d /run/systemd/system ]; then\n"
            "  systemctl daemon-reload || true\n"
            "fi\n"
        ).encode("utf-8")

        for name, body in (("postinst", postinst), ("prerm", prerm), ("postrm", postrm)):
            p = deb_root / "DEBIAN" / name
            p.write_bytes(body)
            os.chmod(p, 0o755)

        deb_out = artifacts / f"thinkfan_{version}_amd64.deb"
        if deb_out.exists():
            deb_out.unlink()
        subprocess.run([dpkg_deb, "--build", "--root-owner-group", str(deb_root), str(deb_out)], check=True)
    digest = hashlib.sha256(deb_out.read_bytes()).hexdigest()
    print(f"{deb_out}: {deb_out.stat().st_size} bytes, SHA256 {digest}")
    return deb_out


def build_appimage(app_out: Path, stage_dir: Path, artifacts: Path, version: str) -> Path | None:
    tool = shutil.which("appimagetool")
    if not tool:
        print("Skipping AppImage build: appimagetool not found.")
        return None

    linux_dir = ROOT / "release" / "linux"
    appdir = stage_dir / "ThinkFan.AppDir"
    bin_dir = appdir / "usr" / "bin"
    bin_dir.mkdir(parents=True, exist_ok=True)
    shutil.copytree(app_out, bin_dir, dirs_exist_ok=True)
    os.chmod(bin_dir / "ThinkFan.App", 0o755)

    apprun = appdir / "AppRun"
    apprun.write_bytes(b"#!/bin/sh\nHERE=\"$(dirname \"$(readlink -f \"$0\")\")\"\nexec \"$HERE/usr/bin/ThinkFan.App\" \"$@\"\n")
    os.chmod(apprun, 0o755)

    desktop = read_lf(linux_dir / "thinkfan.desktop").replace(b"Exec=/opt/thinkfan/ThinkFan.App", b"Exec=ThinkFan.App")
    (appdir / "thinkfan.desktop").write_bytes(desktop)
    (appdir / "thinkfan.svg").write_bytes(read_lf(linux_dir / "thinkfan.svg"))

    out = artifacts / f"ThinkFan-E14Gen6-{version}-x86_64.AppImage"
    if out.exists():
        out.unlink()
    env = dict(os.environ, ARCH="x86_64")
    env.setdefault("APPIMAGE_EXTRACT_AND_RUN", "1")
    subprocess.run([tool, str(appdir), str(out)], env=env, check=True)
    digest = hashlib.sha256(out.read_bytes()).hexdigest()
    print(f"{out}: {out.stat().st_size} bytes, SHA256 {digest}")
    return out


def main() -> None:
    p = argparse.ArgumentParser()
    p.add_argument("--dotnet", type=Path, default=None)
    p.add_argument("--version", default="0.5.1")
    p.add_argument("--skip-deb", action="store_true")
    p.add_argument("--skip-appimage", action="store_true")
    p.add_argument("--keep-stage", action="store_true")
    args = p.parse_args()

    dotnet = (args.dotnet or Path(shutil.which("dotnet") or "dotnet")).resolve(strict=True)
    env = dict(os.environ, DOTNET_ROOT=str(dotnet.parent))

    artifacts = ROOT / "artifacts"
    stage_dir = artifacts / "linux-stage"
    app_stage = stage_dir / "app"
    svc_out = stage_dir / "_svc"
    app_out = stage_dir / "_app"

    artifacts.mkdir(parents=True, exist_ok=True)
    if stage_dir.exists():
        shutil.rmtree(stage_dir)
    app_stage.mkdir(parents=True, exist_ok=True)

    subprocess.run([
        str(dotnet), "publish", "src/ThinkFan.Service/ThinkFan.Service.csproj",
        "-c", "Release", "-r", "linux-x64", "--self-contained", "true",
        "-o", str(svc_out), "--nologo",
    ], cwd=ROOT, env=env, check=True)

    subprocess.run([
        str(dotnet), "publish", "src/ThinkFan.App/ThinkFan.App.csproj",
        "-c", "Release", "-r", "linux-x64", "--self-contained", "true",
        "-o", str(app_out), "--nologo",
    ], cwd=ROOT, env=env, check=True)

    merge_outputs(svc_out, app_out, app_stage)
    check_elf_x64(app_stage / "ThinkFan.Service")
    check_elf_x64(app_stage / "ThinkFan.App")

    build_tarball(app_stage, artifacts, args.version)
    if not args.skip_deb:
        build_deb(app_stage, stage_dir, artifacts, args.version)
    if not args.skip_appimage:
        build_appimage(app_out, stage_dir, artifacts, args.version)

    if not args.keep_stage:
        shutil.rmtree(stage_dir, ignore_errors=True)


if __name__ == "__main__":
    main()
