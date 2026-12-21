"""Check a portable Windows build without starting hardware or touching user data."""
import re
import sys
from pathlib import Path
from zipfile import ZipFile


def verify_release(archive: Path, version: str) -> None:
    prefix = f"ezgmhub_v{version}/"
    with ZipFile(archive) as z:
        if z.testzip() is not None:
            raise ValueError("ZIP integrity check failed")
        paths = [name.removeprefix(prefix) for name in z.namelist()]
        if any(not name.startswith(prefix) for name in z.namelist()):
            raise ValueError("Unexpected archive root")
        files = {name.lower() for name in paths}
        if len(files) != len(paths):
            raise ValueError("Duplicate Windows paths")
        required = {
            "ezgmhub.exe", "ezgmhub.dll", "ezgmhub.runtimeconfig.json", "coreclr.dll",
            "webview2loader.dll", "wwwroot/index.html", "license", "third_party_notices.md",
            "native/libryzenadj.dll", "native/pawnio/ryzensmu.bin", "native/pawnio/lpcacpiec.bin",
        }
        if required - files:
            raise ValueError(f"Missing runtime files: {required - files}")
        for name in files:
            parts = name.split("/")
            if any(part in ("", "..", ".", "webview2cache", "logs", "qa", "tools", ".git") for part in parts) or (
                parts[-1] in {"config.json", "game_cache.json", "play_history.json", "battery_log.json", ".env"}
                or name.endswith((".pdb", ".log", ".bak", ".tmp", ".local.json"))
            ):
                raise ValueError(f"Unexpected release file: {name}")
        html = z.read(prefix + "wwwroot/index.html").decode()
        assets = re.findall(r'(?:src|href)="[.]/(assets/[^"]+)"', html)
        if not any(a.endswith(".js") for a in assets) or not any(a.endswith(".css") for a in assets):
            raise ValueError("Missing frontend entrypoints")
        for asset in assets:
            if "wwwroot/" + asset not in paths:
                raise ValueError(f"Missing frontend asset: {asset}")
    print(f"[verify] {version} · {len(paths)} files · CRC and portable layout OK")


if __name__ == "__main__":
    archive = Path(sys.argv[1])
    verify_release(archive, archive.stem.removeprefix("ezgmhub_v"))
