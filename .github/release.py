"""Builds the plugin zip and repo.json for one release. Called by workflows/release.yml.

usage: release.py version          print the version from the project file
       release.py pack <dalamud>   write dist/TailTailor.zip, dist/notes.md and repo.json
"""
import json, os, pathlib, re, sys, time, zipfile

NAME = "TailTailor"
root = pathlib.Path(__file__).resolve().parent.parent
project = root / NAME


def version():
    v = re.search(r"<Version>([\d.]+)</Version>", (project / f"{NAME}.csproj").read_text(encoding="utf-8"))[1]
    assert re.fullmatch(r"\d+\.\d+\.\d+\.\d+", v), f"Version needs four numbers, such as 1.2.3.0, not {v}"
    return v


def pack(dalamud):
    repo = os.environ["GITHUB_REPOSITORY"]
    v = version()
    url = f"https://github.com/{repo}"
    manifest = json.loads((project / f"{NAME}.json").read_text(encoding="utf-8"))
    level = int(json.loads((pathlib.Path(dalamud) / "dalamud-version.json").read_text(encoding="utf-8-sig"))["AssemblyVersion"].split(".")[0])
    assert manifest["DalamudApiLevel"] == level, \
        f"Dalamud is now at API level {level}, but {NAME}.json says {manifest['DalamudApiLevel']}. Check the code against the new version first."
    manifest |= {"Author": os.environ.get("AUTHOR") or repo.split("/")[0], "AssemblyVersion": v, "RepoUrl": url}

    text = (root / "CHANGELOG.md").read_text(encoding="utf-8")
    found = re.search(rf"^## {re.escape(v)}\n(.*?)(?=^## |\Z)", text, re.S | re.M)
    notes = found[1].strip() if found else f"Version {v}"

    # Dalamud looks for the plugin at the top level of the zip.
    dist = root / "dist"
    dist.mkdir(exist_ok=True)
    out = project / "bin" / "Release"
    with zipfile.ZipFile(dist / f"{NAME}.zip", "w", zipfile.ZIP_DEFLATED) as z:
        z.write(out / f"{NAME}.dll", f"{NAME}.dll")
        z.write(out / f"{NAME}.deps.json", f"{NAME}.deps.json")
        z.writestr(f"{NAME}.json", json.dumps(manifest, indent=2, ensure_ascii=False))
    (dist / "notes.md").write_text(notes + "\n", encoding="utf-8")

    link = f"{url}/releases/download/v{v}/{NAME}.zip"
    entry = manifest | {
        "Changelog": notes, "IsHide": False, "IsTestingExclusive": False, "LastUpdate": int(time.time()),
        "DownloadLinkInstall": link, "DownloadLinkUpdate": link, "DownloadLinkTesting": link,
    }
    (root / "repo.json").write_text(json.dumps([entry], indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


if sys.argv[1] == "version":
    print(version())
else:
    pack(sys.argv[2])
