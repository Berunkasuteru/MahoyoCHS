"""Compile a single Windows executable from the patch data in a release ZIP."""

from argparse import ArgumentParser
from hashlib import sha256
import json
from os import environ
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


SOURCE = Path(__file__).resolve().parent
PREFIX = "MahoyoCHS/patch/payload/"
REFERENCES = (
    "System.Drawing.dll",
    "System.IO.Compression.dll",
    "System.Web.Extensions.dll",
    "System.Windows.Forms.dll",
)


def write_utc(archive, name, data, stamp):
    info = ZipInfo(name, stamp)
    info.create_system = 0
    info.compress_type = ZIP_DEFLATED
    archive.writestr(info, data)


def embed(source, resource, stamp):
    with ZipFile(source) as release, ZipFile(resource, "x", ZIP_DEFLATED) as output:
        manifest_bytes = release.read(PREFIX + "manifest.json")
        manifest = json.loads(manifest_bytes)
        builds = [build["build_id"] for build in manifest["builds"]]
        if manifest["app_id"] != "2052410" or builds != ["13060638", "27223256"]:
            raise ValueError("The release ZIP has an unsupported Steam version.")

        font_pages = {f"FONT_zc_{n:03}.mzx" for n in range(35)}
        font_pages.update(f"FONT_zc_font3_{n:02}.mzx" for n in range(13))
        runtime_artifacts = font_pages | {"Font020000.ccit", "FONT_zc_H01_original.mzx"} | {"data02000.hfa.delta", "data02002.hfa.delta"} | {"FONT_zc_H00.mzx", "FONT_zc_H01.mzx", "script_text_zc.ctd"}
        expected = runtime_artifacts | {"script_text_zc.utf8"}
        if set(manifest["artifacts"]) != expected:
            raise ValueError("The release manifest has missing or unexpected payload files.")

        write_utc(output, "payload/manifest.json", manifest_bytes, stamp)
        for name in sorted(expected):
            data = release.read(PREFIX + name)
            recorded = manifest["artifacts"][name]
            if len(data) != recorded["bytes"] or sha256(data).hexdigest() != recorded["sha256"]:
                raise ValueError(f"The release payload does not match its manifest for {name}.")
            if name in runtime_artifacts:
                write_utc(output, f"payload/{name}", data, stamp)


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("release", type=Path, help="Release ZIP that contains MahoyoCHS/patch/payload/ (not part of this repository)")
    parser.add_argument("output", type=Path, help="New EXE path")
    parser.add_argument("--zip", action="store_true", help="Also package the EXE and README.md in a sibling ZIP")
    args = parser.parse_args()
    output = args.output.resolve()
    if output.exists() or output.suffix.lower() != ".exe" or not output.parent.is_dir():
        raise ValueError("Choose a new .exe file in an existing output directory.")
    package = output.with_suffix(".zip") if args.zip else None
    if package is not None and package.exists():
        raise ValueError(f"Output already exists: {package}")

    framework = Path(environ["SystemRoot"]) / "Microsoft.NET/Framework64/v4.0.30319"
    roslyn = Path(environ["ProgramFiles(x86)"]) / "Microsoft Visual Studio/2022/BuildTools/MSBuild/Current/Bin/Roslyn/csc.exe"
    compiler = Path(environ.get("MAHOYO_CSC", roslyn))
    if not compiler.is_file():
        raise FileNotFoundError("Set MAHOYO_CSC to the path of a Roslyn csc.exe.")
    stamp = (2026, 12, 31, 0, 0, 0)
    icon = SOURCE / "Aoko.ico"
    readme = SOURCE / "README.md"
    if not readme.is_file():
        readme = SOURCE.parent / "README.md"
    with TemporaryDirectory(prefix=".mahoyochs-build-", dir=output.parent) as name:
        root = Path(name).resolve()
        resource = root / "payload.zip"
        executable = root / output.name
        embed(args.release, resource, stamp)
        run([
            str(compiler), "/deterministic+", "/pathmap:" + str(SOURCE) + "=Build",
            "/nologo", "/utf8output", "/codepage:65001", "/langversion:5",
            "/target:winexe", "/optimize+", "/warnaserror+",
            f"/out:{executable}", f"/resource:{resource},MahoyoCHS.Payload",
            *([f"/win32icon:{icon}"] if icon.is_file() else []),
            f"/win32manifest:{SOURCE / 'app.manifest'}",
            *(f"/reference:{framework / lib}" for lib in REFERENCES),
            str(SOURCE / "Installer.cs"), str(SOURCE / "LegacyMigration.cs"), str(SOURCE / "Program.cs"), str(SOURCE / "兼容安装.cs"),
        ], check=True)
        if package is not None:
            archive = root / package.name
            with ZipFile(archive, "x", ZIP_DEFLATED) as release:
                write_utc(release, "MahoyoCHS.exe", executable.read_bytes(), stamp)
                write_utc(release, "README.md", readme.read_bytes(), stamp)
            archive.rename(package)
        executable.rename(output)
    print(f"{output} ({output.stat().st_size:,} bytes)")
    if package is not None:
        print(f"{package} ({package.stat().st_size:,} bytes)")


if __name__ == "__main__":
    main()
