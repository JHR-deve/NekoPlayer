"""Build the Pages update manifest from gh api --paginate --slurp output."""
import json
import re
import sys
from pathlib import Path

RELEASES = "https://github.com/JHR-deve/NekoPlayer/releases"
TAG = r"v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)"


def build_manifest(pages):
    stable = {}
    for page in pages:
        for item in page:
            match = re.fullmatch(TAG, item["tag_name"], re.ASCII)
            if match and not item["draft"] and not item["prerelease"] and item["published_at"]:
                stable[tuple(map(int, match.groups()))] = item
    if not stable:
        raise ValueError("No published stable version")
    release = stable[max(stable)]
    tag = release["tag_name"]
    name = f"NekoPlayer-{tag}-win-x64.zip"
    zip_asset, = [asset for asset in release["assets"] if asset["name"] == name]
    if (zip_asset["state"] != "uploaded" or zip_asset["size"] <= 0
            or zip_asset["browser_download_url"] != f"{RELEASES}/download/{tag}/{name}"
            or not re.fullmatch(r"sha256:[0-9a-fA-F]{64}", zip_asset.get("digest") or "")):
        raise ValueError(f"Missing or invalid update package for {tag}")

    manifest = {k: release[k] for k in ("tag_name", "name", "body", "html_url", "published_at", "prerelease", "draft")}
    if manifest["html_url"] != f"{RELEASES}/tag/{tag}":
        raise ValueError("Unexpected release URL")
    manifest["assets"] = [{k: zip_asset[k] for k in ("name", "size", "digest", "browser_download_url")}]
    return manifest


def main():
    site = Path(sys.argv[1])
    manifest = build_manifest(json.load(sys.stdin.buffer))
    data = (json.dumps(manifest, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    if len(data) > 512 * 1024:
        raise ValueError("Manifest exceeds the player size limit")
    (site / "update.json").write_bytes(data)
    # Only change the deployment artifact. A build before publication must still
    # link to the last public assets, even when the source already targets a new tag.
    index = site / "index.html"
    tag = manifest["tag_name"]
    html = index.read_text(encoding="utf-8")
    html = re.sub(r"(?<=/releases/tag/)v[0-9.]+", tag, html)
    html = re.sub(r"(?<=/releases/download/)v[0-9.]+/NekoPlayer-v[0-9.]+", f"{tag}/NekoPlayer-{tag}", html)
    html = re.sub(r"(?<=下载安装版 <small>)v[0-9.]+", tag, html)
    index.write_text(html, encoding="utf-8")
    print(f"Published update metadata for {tag}")


if __name__ == "__main__":
    main()
