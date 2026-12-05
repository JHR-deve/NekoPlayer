"""Build the v1.0.2-compatible update ZIP from the published player and a v1.0.2 bridge build."""
from hashlib import file_digest, sha256
from pathlib import Path, PurePosixPath
from zipfile import ZipFile, ZIP_DEFLATED
import sys

target_digest = "b09bcea77b33978749e9a78aa098ea216aea979a213d63155b539bd9d9f9e792"
prefix = "versions/v2.0.0/"
bridge, portable, output = map(Path, sys.argv[1:])
base = bridge / "versions/v1.0.2"
if (base / "portable-schema.txt").read_text().strip() != "10:4":
    raise ValueError("Expected the genuine v1.0.2 bridge runtime")
with portable.open("rb") as stream:
    if file_digest(stream, "sha256").hexdigest() != target_digest:
        raise ValueError("Expected the original v2.0.0 portable ZIP")

with ZipFile(portable) as published, ZipFile(output, "x", ZIP_DEFLATED, compresslevel=6) as update:
    update.writestr("NekoPlayer.exe", published.read("NekoPlayer.exe"))
    update.writestr("current.txt", "v2.0.0")
    hashes = {}
    for file in sorted(base.rglob("*")):
        if file.is_file():
            name = file.relative_to(base).as_posix()
            data = file.read_bytes()
            hashes[name] = sha256(data).hexdigest()
            update.writestr(prefix + name, data)

    manifest = []
    for entry in published.infolist():
        name = entry.filename.replace("\\", "/")
        if entry.is_dir() or not name.startswith(prefix):
            continue
        path = name.removeprefix(prefix)
        if PurePosixPath(path).is_absolute() or any(part in ("", ".", "..") for part in path.split("/")):
            raise ValueError(path)
        data = published.read(entry)
        digest = sha256(data).hexdigest()
        shared = hashes.get(path) == digest
        if not shared:
            update.writestr(prefix + "upgrade-v200/files/" + path, data)
        manifest.append(f"{'shared' if shared else 'new'}\t{digest}\t{path}\n")
    update.writestr(prefix + "upgrade-v200/files.tsv", "".join(manifest))
print(f"{len(manifest)} player files. Update: {output.stat().st_size:,} bytes")
