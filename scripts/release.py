#!/usr/bin/env python3
"""
ezgmhub unified build, QA, packaging, and version-bump script.

Pipeline highlights:
- Auto-discovers .NET 8 SDK (%LOCALAPPDATA%\\Microsoft\\dotnet first, then PATH)
- Never kills a running session or its recording to clear file locks
- Protects user %LOCALAPPDATA%\\ezgmhub\\config.json with backup/restore around QA
- Single-source version bump via src/EzgmHub.App/EzgmHub.App.csproj <Version>
- Supports incremental frontend-only / backend-only builds, QA flags, and ZIP packaging
"""
import argparse
import json
import os
import re
import shutil
import subprocess
import time
import zipfile
from verify_release import verify_release
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
APP_DIR = ROOT / "src" / "EzgmHub.App"
CSPROJ = APP_DIR / "EzgmHub.App.csproj"
FRONTEND_DIR = ROOT / "src" / "frontend"
DIST_DIR = ROOT / "dist"
LOCAL_APP_DATA = Path(os.environ.get("LOCALAPPDATA", ""))
APP_DATA = LOCAL_APP_DATA / "ezgmhub"
EXE_NAME = "ezgmhub.exe"


def find_dotnet() -> str:
    local_dotnet = LOCAL_APP_DATA / "Microsoft" / "dotnet" / "dotnet.exe"
    if local_dotnet.exists():
        out = subprocess.run([str(local_dotnet), "--list-sdks"], capture_output=True, text=True)
        if "8." in out.stdout:
            return str(local_dotnet)
    which = shutil.which("dotnet")
    if which:
        out = subprocess.run([which, "--list-sdks"], capture_output=True, text=True)
        if "8." in out.stdout:
            return which
    raise RuntimeError("Could not locate .NET 8 SDK (checked %LOCALAPPDATA%\\Microsoft\\dotnet and PATH).")


def read_version() -> str:
    text = CSPROJ.read_text(encoding="utf-8")
    m = re.search(r"<Version>([^<]+)</Version>", text)
    if not m:
        raise RuntimeError(f"<Version> not found in {CSPROJ}")
    return m.group(1).strip()


def bump_version(new_ver: str) -> str:
    if not re.fullmatch(r"\d+\.\d+\.\d+", new_ver):
        raise ValueError(f"Version must look like X.Y.Z, got: {new_ver}")
    text = CSPROJ.read_text(encoding="utf-8")
    updated, count = re.subn(r"<Version>[^<]+</Version>", f"<Version>{new_ver}</Version>", text, count=1)
    if count != 1:
        raise RuntimeError("Failed to update <Version> in EzgmHub.App.csproj")
    CSPROJ.write_text(updated, encoding="utf-8")
    manifest = APP_DIR / "app.manifest"
    manifest.write_text(re.sub(r'(<assemblyIdentity version=")[^"]+', rf'\g<1>{new_ver}.0', manifest.read_text(encoding="utf-8")), encoding="utf-8")
    for name in ("package.json", "package-lock.json"):
        package = FRONTEND_DIR / name
        data = json.loads(package.read_text(encoding="utf-8"))
        data["version"] = new_ver
        if name == "package-lock.json":
            data["packages"][""]["version"] = new_ver
        package.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"[version] Bumped EzgmHub.App.csproj -> {new_ver}")
    return new_ver


def run_step(name: str, cmd: list[str], cwd: Path, env: dict | None = None) -> float:
    t0 = time.perf_counter()
    print(f"[{name}] $ {' '.join(cmd)}")
    proc = subprocess.run(cmd, cwd=str(cwd), env=env)
    dt = time.perf_counter() - t0
    if proc.returncode != 0:
        raise SystemExit(f"[{name}] FAILED (exit {proc.returncode}) after {dt:.1f}s")
    print(f"[{name}] OK ({dt:.1f}s)")
    return dt


def build_frontend() -> None:
    npm = shutil.which("npm.cmd") or shutil.which("npm")
    if not npm:
        raise RuntimeError("npm not found on PATH")
    tsc_bin = FRONTEND_DIR / "node_modules" / ".bin" / "tsc.cmd"
    if not tsc_bin.exists():
        install_cmd = [npm, "ci"] if (FRONTEND_DIR / "package-lock.json").exists() else [npm, "install"]
        run_step("frontend-deps", install_cmd, cwd=FRONTEND_DIR)
    run_step("frontend", [npm, "run", "build"], cwd=FRONTEND_DIR)


def publish_backend(dotnet: str, out_dir: Path) -> None:
    env = os.environ.copy()
    dotnet_root = str(Path(dotnet).parent)
    env["DOTNET_ROOT"] = dotnet_root
    env["PATH"] = dotnet_root + os.pathsep + env.get("PATH", "")
    cmd = [
        dotnet,
        "publish",
        str(CSPROJ),
        "-c", "Release",
        "-r", "win-x64",
        "--self-contained", "true",
        "-o", str(out_dir),
        "/p:PublishSingleFile=false",
    ]
    run_step("publish", cmd, cwd=APP_DIR, env=env)
    for name in ("LICENSE", "THIRD_PARTY_NOTICES.md", "README.md", "README.ko.md"):
        shutil.copy2(ROOT / name, out_dir / name)
    # Remove any leftover xml/pdb from previous incremental publishes in same dir
    removed = 0
    for pattern in ("*.pdb", "Microsoft.Web.WebView2.*.xml"):
        for f in out_dir.glob(pattern):
            f.unlink(missing_ok=True)
            removed += 1
    if removed:
        print(f"[publish] Cleaned {removed} non-runtime debug/doc files")


def run_qa(exe_path: Path, flags: list[str]) -> None:
    if not exe_path.exists():
        raise FileNotFoundError(f"Expected executable not found for QA: {exe_path}")

    cfg_path = APP_DATA / "config.json"
    backup_path = APP_DATA / "config.release_backup.json"
    had_cfg = cfg_path.exists()
    if had_cfg:
        shutil.copy2(cfg_path, backup_path)
    try:
        for flag in flags:
            t0 = time.perf_counter()
            print(f"[qa] Running {EXE_NAME} {flag} ...")
            proc = subprocess.run([str(exe_path), flag], cwd=str(exe_path.parent))
            dt = time.perf_counter() - t0
            print(f"[qa] {flag} exit={proc.returncode} ({dt:.1f}s)")
            if flag == "--self-test":
                rep = APP_DATA / "self_test.json"
                if rep.exists():
                    data = json.loads(rep.read_text(encoding="utf-8"))
                    checks = data.get("report", {})
                    failed = [k for k, v in checks.items() if isinstance(v, dict) and v.get("pass") is False]
                    print(f"[qa] self-test: allPass={data.get('allPass')} total={len(checks)} failed={failed}")
            elif flag == "--diag":
                rep = APP_DATA / "diag_report.json"
                if rep.exists():
                    data = json.loads(rep.read_text(encoding="utf-8"))
                    ec = data.get("ec", {})
                    ryz = data.get("ryzen", {})
                    print(
                        f"[qa] diag: ver={data.get('appVersion')} ecSim={ec.get('simulationMode')} "
                        f"ryzenReady={ryz.get('isReady')} items={len(data.get('diagnostics', []))}"
                    )
            elif flag == "--qa-keys":
                rep = APP_DATA / "qa" / "qa_keys.json"
                if rep.exists():
                    data = json.loads(rep.read_text(encoding="utf-8"))
                    checks = data.get("report", {})
                    failed = [k for k, v in checks.items() if isinstance(v, dict) and v.get("pass") is False]
                    print(f"[qa] qa-keys: allPass={data.get('allPass')} total={len(checks)} failed={failed}")
            elif flag == "--qa-live":
                rep = APP_DATA / "qa" / "qa_live_report.json"
                if rep.exists():
                    data = json.loads(rep.read_text(encoding="utf-8"))
                    r = data.get("report", {})
                    print(
                        f"[qa] qa-live: allPass={data.get('allPass')} memMb={r.get('memoryMb')} "
                        f"jsErrors={r.get('jsErrors', {}).get('pass')}"
                    )
            if proc.returncode != 0:
                raise SystemExit(f"[qa] {flag} FAILED (exit {proc.returncode})")
    finally:
        if had_cfg and backup_path.exists():
            shutil.copy2(backup_path, cfg_path)
            backup_path.unlink(missing_ok=True)
            print("[qa] Restored user config.json")
        elif not had_cfg and cfg_path.exists() and not (APP_DATA / ".migrated_from_ayanova").exists():
            cfg_path.unlink(missing_ok=True)
            print("[qa] Removed temporary QA config.json")


def make_zip(out_dir: Path, zip_path: Path) -> None:
    t0 = time.perf_counter()
    zip_path.parent.mkdir(parents=True, exist_ok=True)
    temp = zip_path.with_suffix(".zip.tmp")
    try:
        with zipfile.ZipFile(temp, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as zf:
            for p in sorted(out_dir.rglob("*")):
                if p.is_file():
                    zf.write(p, arcname=str(Path(zip_path.stem) / p.relative_to(out_dir)))
        verify_release(temp, read_version())
        temp.replace(zip_path)
    finally:
        temp.unlink(missing_ok=True)
    mb = zip_path.stat().st_size / 1048576
    print(f"[zip] Created {zip_path.name} ({mb:.1f} MB, {time.perf_counter() - t0:.1f}s)")


def main() -> None:
    ap = argparse.ArgumentParser(description="ezgmhub unified build/QA/package pipeline")
    ap.add_argument("--bump", help="Set new X.Y.Z version in EzgmHub.App.csproj before building")
    ap.add_argument("--skip-frontend", action="store_true", help="Skip npm run build (backend-only fast loop)")
    ap.add_argument("--frontend-only", action="store_true", help="Only build React frontend into wwwroot")
    ap.add_argument("--out", help="Override publish output folder (default: dist/ezgmhub_v<ver>)")
    ap.add_argument("--test", action="store_true", help="Run --self-test and --diag on built exe")
    ap.add_argument("--qa-keys", action="store_true", help="Also run --qa-keys hardware shortcut audit")
    ap.add_argument("--qa-live", action="store_true", help="Also run --qa-live full UI screenshot/ring audit")
    ap.add_argument("--zip", action="store_true", help="Package portable folder as dist/ezgmhub_v<ver>.zip")
    args = ap.parse_args()

    t_all = time.perf_counter()
    ver = bump_version(args.bump) if args.bump else read_version()
    out_dir = Path(args.out) if args.out else DIST_DIR / f"ezgmhub_v{ver}"

    if not args.skip_frontend:
        build_frontend()
    if args.frontend_only:
        print(f"[done] Frontend-only build complete in {time.perf_counter() - t_all:.1f}s")
        return

    dotnet = find_dotnet()
    publish_backend(dotnet, out_dir)

    exe_path = out_dir / EXE_NAME
    qa_flags: list[str] = []
    if args.test:
        qa_flags.extend(["--self-test", "--diag"])
    if args.qa_keys:
        qa_flags.append("--qa-keys")
    if args.qa_live:
        qa_flags.append("--qa-live")
    if qa_flags:
        run_qa(exe_path, qa_flags)

    if args.zip:
        make_zip(out_dir, DIST_DIR / f"ezgmhub_v{ver}.zip")

    total_files = sum(1 for p in out_dir.rglob("*") if p.is_file())
    total_mb = sum(p.stat().st_size for p in out_dir.rglob("*") if p.is_file()) / 1048576
    print(f"[done] ezgmhub v{ver} ready at {out_dir} ({total_files} files, {total_mb:.1f} MB) in {time.perf_counter() - t_all:.1f}s")


if __name__ == "__main__":
    main()
