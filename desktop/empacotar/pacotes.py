"""Empacota as compilações oficiais do .NET com permissões e licenças. Python 3.9+."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import tempfile
from xml.etree import ElementTree

HERE = Path(__file__).resolve().parent
DESKTOP = HERE.parent
REPO = DESKTOP.parent
PROJECT = DESKTOP / "QuotaDesk.Desktop" / "QuotaDesk.Desktop.csproj"
VERSION = ElementTree.parse(PROJECT).findtext("./PropertyGroup/Version")
ICON = REPO / "src" / "QuotaDesk" / "assets" / "quotadesk.256.png"
CACHE = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget" / "packages")).expanduser()
RIDS = ("linux-x64", "linux-arm64", "osx-arm64", "osx-x64")


def run(*args):
    subprocess.run(list(map(str, args)), check=True)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def copy(source, dest, executable=False):
    dest.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, dest)
    dest.chmod(0o755 if executable else 0o644)


def add_licenses(target, source, rid):
    copy(REPO / "LICENSE.md", target / "QuotaDesk.txt")
    for path in (DESKTOP / "licencas").glob("*.txt"):
        copy(path, target / path.name)
    deps = json.loads((source / "QuotaDesk.deps.json").read_text())["libraries"]
    versions = dict(item.split("/") for item in deps)
    dotnet = "Microsoft.NETCore.App.Runtime." + rid
    framework = CACHE / dotnet.lower() / versions["runtimepack." + dotnet]
    for doc in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
        copy(framework / doc, target / ("dotnet-" + doc))
    platform = "macOS" if rid.startswith("osx-") else "Linux"
    for library in ("SkiaSharp", "HarfBuzzSharp"):
        package = library + ".NativeAssets." + platform
        native = CACHE / package.lower() / versions[package]
        for doc in ("LICENSE.txt", "THIRD-PARTY-NOTICES.txt"):
            copy(native / doc, target / (library + "-" + doc))


def mac(root, dest, icon):
    bundle = root / "QuotaDesk.app"
    contents = bundle / "Contents"
    copy(icon, contents / "Resources" / "QuotaDesk.icns")
    data = (HERE / "macos" / "Info.plist").read_text()
    (contents / "Info.plist").write_text(data.replace("@VERSAO@", VERSION))
    (contents / "PkgInfo").write_bytes(b"APPL????")
    for path in sorted(dest.iterdir()):
        if path.suffix == ".dylib" or path.name == "createdump":
            run("codesign", "--verify", "--strict", path)
    run("codesign", "--force", "--sign", "-", "--timestamp=none", bundle)
    run("codesign", "--verify", "--deep", "--strict", "--verbose=2", bundle)


def linux(root, dest):
    copy(ICON, dest / "quotadesk.png")
    for name in ("comum.sh", "instalar.sh", "desinstalar.sh", "conhecidos-x64.txt",
                 "conhecidos-arm64.txt", "quotadesk.desktop"):
        copy(HERE / "linux" / name, root / name, name.startswith(("instalar", "desinstalar")))
    lines = []
    for p in dest.rglob("*"):
        if not p.is_file():
            continue
        path = p.relative_to(dest).as_posix()
        if any(ch.isspace() for ch in path) or p.is_symlink():
            raise ValueError(path)
        lines.append(f"f {sha(p.read_bytes())} {path}\n")
    body = "".join(sorted(lines)).encode()
    (root / ".quotadesk-manifesto").write_bytes(body + f"fim {sha(body)}\n".encode())


def plain(info):
    info.uid = info.gid = info.mtime = 0
    info.uname = info.gname = ""
    info.pax_headers.clear()
    if info.isdir():
        info.mode = 0o755
    elif info.isfile():
        info.mode = 0o755 if info.mode & 0o111 else 0o644
    else:
        raise ValueError(info.name)
    return info


def package(work, out, rid):
    src = work / "publicado" / rid
    is_mac = rid.startswith("osx-")
    # Keep only signed native code in Contents/MacOS. Managed DLLs are bundled by .NET.
    run("dotnet", "publish", PROJECT, "-c", "Release", "-r", rid, "--self-contained",
        "true", f"-p:PublishSingleFile={str(is_mac).lower()}", "-p:EnableCompressionInSingleFile=false",
        f"-p:ArtifactsPath={work / 'build'}", "-o", src)
    name = (f"QuotaDesk-{VERSION}-macos-{rid[4:]}" if is_mac else f"quotadesk-{VERSION}-{rid}")
    root = work / name
    dest = root / "QuotaDesk.app" / "Contents" / "MacOS" if is_mac else root / "app"
    for p in sorted(src.iterdir()):
        if p.suffix == ".pdb":
            continue
        if not p.is_file() or p.is_symlink():
            raise ValueError(p.name)
        copy(p, dest / p.name, p.suffix in (".so", ".dylib") or p.name in ("QuotaDesk", "createdump"))
    build = work / "build" / "bin" / "QuotaDesk.Desktop" / ("release_" + rid)
    add_licenses(root / "QuotaDesk.app/Contents/Resources/licencas" if is_mac else dest / "licencas", build, rid)
    copy(HERE / ("macos" if is_mac else "linux") / "LEIA-ME.txt", root / "LEIA-ME.txt")
    if is_mac:
        icns = work / "QuotaDesk.icns"
        if not icns.exists():
            run("dotnet", "run", "--project", PROJECT, "-c", "Release",
                "--artifacts-path", work / "build", "--", "--icns", ICON, icns)
        mac(root, dest, icns)
    else:
        linux(root, dest)
    output = out / (name + ".tar.gz")
    with tarfile.open(work / output.name, "w:gz", compresslevel=6) as tar:
        if is_mac:
            for item in sorted(root.iterdir()):
                tar.add(item, arcname=item.name, filter=plain)
        else:
            tar.add(root, arcname=name, filter=plain)
    digest = sha((work / output.name).read_bytes())
    with output.open("xb") as f:
        with (work / output.name).open("rb") as s:
            shutil.copyfileobj(s, f)
    with (out / (output.name + ".sha256.txt")).open("x") as f:
        f.write(f"{digest}  {output.name}\n")
    print(output, flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("saida", type=Path)
    parser.add_argument("sistemas", choices=RIDS, nargs="+")
    args = parser.parse_args()
    if sys.platform != "darwin" and any(r.startswith("osx-") for r in args.sistemas):
        parser.error("Os pacotes de macOS usam a assinatura local do Mac.")
    output = args.saida.resolve()
    output.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="quotadesk-", dir=output.parent))
    print("Pasta de compilação:", work, flush=True)
    for rid in args.sistemas:
        package(work, output, rid)


if __name__ == "__main__":
    main()
