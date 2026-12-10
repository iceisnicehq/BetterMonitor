"""Combine the official Windows x64 host, a native preset and the tested add-on."""
import argparse
import hashlib
import os
from pathlib import Path
import tempfile
import urllib.request
import zipfile


VERSION = "V1.86"
HOST_URL = f"https://github.com/zhongyang219/TrafficMonitor/releases/download/{VERSION}/TrafficMonitor_{VERSION}_x64_Lite.zip"
HOST_SHA256 = "d9774a64268f952b5cb88a1eead399f863f7d4ab64e945f19c096fed89cc1145"
REPO = Path(__file__).resolve().parents[1]


def build(host, addon, output):
    if hashlib.sha256(host.read_bytes()).hexdigest() != HOST_SHA256:
        raise ValueError("Host archive differs from the pinned official TrafficMonitor Lite x64 release")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=output.parent, suffix=".zip", delete=False) as staging:
        stage = Path(staging.name)
    try:
        # Upstream stores some skin names in Chinese DOS/Windows encoding.
        with zipfile.ZipFile(host, metadata_encoding="gb18030") as upstream, zipfile.ZipFile(addon) as plugin, \
                zipfile.ZipFile(stage, "w", zipfile.ZIP_DEFLATED) as result:
            for entry in upstream.infolist():
                if not entry.filename.startswith("TrafficMonitor/") or ".." in entry.filename.split("/"):
                    raise ValueError("Unexpected upstream archive layout")
                if not entry.is_dir():
                    result.writestr(entry.filename, upstream.read(entry))
            for entry in plugin.infolist():
                if not entry.is_dir():
                    result.writestr("TrafficMonitor/" + entry.filename, plugin.read(entry))
            for filename in ("global_cfg.ini", "config.ini"):
                preset = (REPO / "packaging" / filename).read_text(encoding="utf-8")
                result.writestr("TrafficMonitor/" + filename, preset.replace("\n", "\r\n").encode("utf-8"))
        os.replace(stage, output)
    finally:
        stage.unlink(missing_ok=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, help="Local copy of the official pinned host ZIP")
    parser.add_argument("--addon", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    if args.host:
        build(args.host, args.addon, args.out)
    else:
        with tempfile.TemporaryDirectory() as work:
            archive = Path(work) / "upstream.zip"
            urllib.request.urlretrieve(HOST_URL, archive)
            build(archive, args.addon, args.out)
