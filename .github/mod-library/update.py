"""The Mod library's updates sent by the modders themselves (.github/workflows/mod-update.yml).

  update.py check <id>     reads update <id> from the library's server, downloads the file, looks into it without unpacking
                           it, and tells the server. The server answers whether it may go online now.
  update.py publish <id>   writes the update (or its undoing) in catalog/mods.json on main, and tells the server.

Nothing of the update comes from the workflow's inputs but its number: the rest is read from the server, which only
answers to this workflow on main (GitHub's own signed identity token, no shared key). The file's programs are never run.
How the parts work together: services/mod-library/README.md.
"""
import datetime
import hashlib
import json
import os
import re
import subprocess
import sys
import urllib.error
import urllib.parse
import urllib.request

LIST = "catalog/mods.json"
MAX_FILE = 5 << 30          # what a player downloads
MAX_UNPACKED = 30 << 30     # what it takes unpacked
MAX_ENTRIES = 20000
SEVEN_ZIP = os.environ.get("SEVEN_ZIP", "7z")
PAK = (".pak", ".utoc", ".ucas")
LIVERY = {"icon.png", "livery.json", "body_livery_albedo.dds", "body_livery_roughness.dds", "body_livery_metallic.dds",
          "body_livery_coat_mask.dds", "window_livery_albedo.dds"}     # Liveries.Files in the launcher
SCRIPTS = (".lua", ".dll", ".asi", ".so")
PROGRAMS = (".exe", ".bat", ".cmd", ".ps1", ".msi", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".scr", ".com", ".pif", ".lnk", ".jar", ".py",
            ".reg", ".hta", ".sh")
ARCHIVES = (".zip", ".7z", ".rar")
# the game's own folders of sound banks: the launcher never replaces a file there (ModInstaller.StockBankFolders)
STOCK_BANKS = {"destruction", "dialogue", "drivetrainai", "drivetrainmain", "engexh", "environment", "master", "misc", "miscai",
               "musicui", "powertrainmain"}


class Refused(Exception):
    """The file can't go in; the text is for the modder."""


# --- the server ---

def identity():
    url = os.environ["ACTIONS_ID_TOKEN_REQUEST_URL"] + "&audience=acr-mod-library"
    req = urllib.request.Request(url, headers={"Authorization": "bearer " + os.environ["ACTIONS_ID_TOKEN_REQUEST_TOKEN"]})
    with urllib.request.urlopen(req, timeout=30) as r:
        return json.load(r)["value"]


def server(what, body):
    base = json.load(open(LIST, encoding="utf-8"))["service"].rstrip("/")
    req = urllib.request.Request(base + "/v1/update/" + what, json.dumps(body).encode(), method="POST", headers={
        "Authorization": "Bearer " + identity(), "Content-Type": "application/json", "User-Agent": "AcrModLibrary"})
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.load(r)


# --- the file ---

class HttpsOnly(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        if not newurl.lower().startswith("https://"):
            raise Refused("The link leads to an address without https.")
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def fetch(url):
    # the same name the launcher gives: a site that refuses it would refuse the players too
    req = urllib.request.Request(url, headers={"User-Agent": "AcrLauncher"})
    return urllib.request.build_opener(HttpsOnly()).open(req, timeout=60)


def download(url, to):
    """Returns (size, sha256)."""
    size, h = 0, hashlib.sha256()
    try:
        with fetch(url) as r, open(to, "wb") as f:
            total = int(r.headers.get("Content-Length") or 0)
            if total > MAX_FILE:
                raise Refused(f"The file is larger than {MAX_FILE >> 30} GB.")
            while block := r.read(1 << 20):
                size += len(block)
                if size > MAX_FILE:
                    raise Refused(f"The file is larger than {MAX_FILE >> 30} GB.")
                h.update(block)
                f.write(block)
            if total and size != total:
                raise Refused("The download stopped before its end. Please try again.")
    except urllib.error.HTTPError as e:
        raise Refused(f"The link doesn't answer with a file (error {e.code}).")
    except (urllib.error.URLError, TimeoutError, ConnectionError, ValueError) as e:
        print("download:", e)
        raise Refused("The link can't be reached.")
    return size, h.hexdigest()


def kind_of(path):
    head = open(path, "rb").read(512)
    if head[:4] == b"PK\x03\x04":
        return ".zip"
    if head[:6] == b"7z\xbc\xaf\x27\x1c":
        return ".7z"
    if head[:7] in (b"Rar!\x1a\x07\x00", b"Rar!\x1a\x07\x01"):
        return ".rar"
    if b"<html" in head.lower() or b"<!doctype" in head.lower():
        raise Refused("The link opens a web page, not the file itself. It must be a direct download link.")
    raise Refused("The file is not a .zip, .7z or .rar archive.")


def seven_zip(*args):
    # an empty password: an archive that needs one fails instead of asking
    return subprocess.run([SEVEN_ZIP, args[0], "-p", "-sccUTF-8", *args[1:]], stdin=subprocess.DEVNULL, capture_output=True, encoding="utf-8", errors="replace")


def listing(path):
    """[(path with "/", size)] of the archive's files."""
    r = seven_zip("l", "-slt", "--", path)
    if r.returncode != 0:
        print(r.stdout[-2000:], r.stderr[-2000:])
        raise Refused("The archive can't be opened: it is damaged, or has a password.")
    files = []
    for part in r.stdout.split("----------", 1)[-1].split("\n\n"):
        f = dict(line.split(" = ", 1) for line in part.strip().splitlines() if " = " in line)
        if "Path" not in f:
            continue
        if f.get("Encrypted") == "+":
            raise Refused("The archive has a password.")
        if f.get("Folder") == "+" or f.get("Attributes", "").startswith("D"):
            continue
        if f.get("Symbolic Link") or f.get("Hard Link"):
            raise Refused("The archive holds links to other files.")
        files.append((f["Path"].replace("\\", "/"), int(f.get("Size") or 0)))
    if not files:
        raise Refused("The archive is empty.")
    if len(files) > MAX_ENTRIES:
        raise Refused(f"The archive holds more than {MAX_ENTRIES} files.")
    if sum(s for _, s in files) > MAX_UNPACKED:
        raise Refused(f"Unpacked, the archive takes more than {MAX_UNPACKED >> 30} GB.")
    return files


def some(names):
    names = sorted(set(names), key=str.lower)
    return ", ".join(names[:5]) + (f" and {len(names) - 5} more" if len(names) > 5 else "")


def look(files, entry):
    """What is in the archive against the mod's entry: (reasons the team must look, remarks for the modder)."""
    team, notes = [], []
    for p, _ in files:
        if p.startswith("/") or ":" in p or any(s.strip() == ".." for s in p.split("/")):
            raise Refused("The archive holds a file with a path outside its folder.")
    name = lambda p: p.rsplit("/", 1)[-1]
    ext = lambda p: os.path.splitext(p)[1].lower()

    sets = {}
    for p, _ in files:
        if ext(p) in PAK:
            sets.setdefault(os.path.splitext(p)[0].lower(), set()).add(ext(p))
    for stem, have in sets.items():
        missing = [e for e in PAK if e not in have]
        if missing and (".utoc" in have or ".ucas" in have):
            raise Refused(f"{name(stem)} is incomplete: {missing[0]} is missing. A mod's .pak, .utoc and .ucas files go together.")
    stems = {name(s) for s in sets}
    if len(stems) < len(sets):
        team.append("The same .pak is there more than once")
    known = {p.lower() for p in entry.get("paks", [])}
    if gone := [p for p in entry.get("paks", []) if p.lower() not in stems]:
        raise Refused(f"The file doesn't hold {some(gone)} (.pak): it must be the same mod, with the same file names. "
                      "If you renamed the files, write to the launcher team.")
    if new := stems - known:
        team.append("New .pak names: " + some(new))

    liveries = [p for p, _ in files if name(p).lower() in LIVERY]
    if entry["kind"] == "livery" and not known and not liveries:
        raise Refused("The file holds no livery (livery.json, body_livery_albedo.dds…).")
    if entry["kind"] != "livery" and liveries and not known:
        team.append("It holds liveries")
    scripts = [name(p) for p, _ in files if ext(p) in SCRIPTS]
    if scripts:
        team.append("It holds scripts, which run on the players' PCs: " + some(scripts))
    if programs := [name(p) for p, _ in files if ext(p) in PROGRAMS]:
        team.append("It holds programs (the launcher never runs them): " + some(programs))
    if inner := [name(p) for p, _ in files if ext(p) in ARCHIVES]:
        team.append("It holds other archives: " + some(inner))

    banks = []
    for p, _ in files:
        s = p.lower().split("/")
        at = next((i for i in range(1, len(s) - 1) if s[i] == "desktop" and s[i - 1] == "fmod"), None)
        if ext(p) == ".bank" and at is not None:
            banks.append(p)
            if s[at + 1] in STOCK_BANKS and "stock" not in notes:
                notes.append("stock")
    if notes:
        notes = ["The sound files are in one of the game's own FMod folders: players who already have the mod keep their old sound files, "
                 "because the launcher replaces nothing there. Put them in a folder of your own to be able to update them."]
    if not (stems or liveries or scripts or banks):
        raise Refused("The file holds nothing the launcher can install.")
    return team, notes


def numbers(version):
    return [int(n) for n in re.findall(r"\d+", version)]


def check(job, entry, path):
    now = entry.get("version") or ""
    if job["version"].strip().lower() == now.strip().lower():
        raise Refused(f"Version {now} is already in the Mod library: the new one needs a new number.")
    if numbers(job["version"]) < numbers(now):
        raise Refused(f"Version {job['version']} is older than {now}, the one in the Mod library.")
    size, sha = download(job["url"], path)
    if sha == ((entry.get("download") or {}).get("sha256") or "").lower():
        raise Refused(f"The file is the same as version {now}, the one in the Mod library.")
    kind = kind_of(path)
    files = listing(path)
    team, notes = look(files, entry)
    r = seven_zip("t", "--", path)
    if r.returncode != 0:
        print(r.stdout[-2000:], r.stderr[-2000:])
        raise Refused("The archive is damaged: some of its files can't be read.")
    if not entry.get("download"):
        team.append("Until now the launcher only opened this mod's page: this would be its first direct download")
    slug = re.sub(r"[^0-9A-Za-z.]+", "-", job["version"]).strip("-.")
    return {"size": size, "sha256": sha, "file": f"{entry['id']}-{slug}{kind}", "approval": team, "notes": notes}


# --- the list ---

def find(data, mod):
    entry = next((m for m in data["mods"] if m["id"] == mod), None)
    if entry is None:
        raise Refused("This mod isn't in the Mod library any more.")
    return entry


KEPT = ("version", "page", "download", "checked_file")   # what an update changes, and its undoing puts back


def apply(text, job):
    """mods.json with the update (or its undoing) in it, and what was there before."""
    data = json.loads(text)
    entry = find(data, job["mod"])
    before = {k: entry[k] for k in KEPT if k in entry}
    if job["action"] == "undo":
        if entry.get("version") != job["version"] or (entry.get("download") or {}).get("sha256") != job["sha256"]:
            raise Refused("Another version is online by now: nothing was changed.")
        for k in KEPT:
            entry.pop(k, None)
        put = job["prev"]
    else:
        entry.pop("checked_file", None)
        put = {"version": job["version"], "download": {"url": job["url"], "file": job["file"], "size": job["size"], "sha256": job["sha256"]}}
    entry.update(put)
    # the order of the fields stays the one of docs/MOD_CATALOG.md
    order = ["id", "name", "author", "author_url", "kind", "version", "description", "image", "page", "paks", "download", "checked_file"]
    fields = sorted(entry.items(), key=lambda kv: order.index(kv[0]) if kv[0] in order else len(order))
    entry.clear()
    entry.update(fields)
    data["updated"] = datetime.datetime.now(datetime.timezone.utc).date().isoformat()
    return json.dumps(data, indent=2, ensure_ascii=False) + "\n", before, entry["name"]


def git(*args, fail=True):
    r = subprocess.run(["git", *args], capture_output=True, encoding="utf-8", errors="replace")
    if r.returncode != 0:
        print("git", args[0], r.stdout, r.stderr)
        if fail:
            raise RuntimeError("git " + args[0])
    return r.returncode == 0


def publish(job):
    git("config", "user.name", "github-actions[bot]")
    git("config", "user.email", "41898282+github-actions[bot]@users.noreply.github.com")
    for _ in range(6):   # someone else may push in between: start again from the new list
        git("fetch", "--depth=1", "origin", "main")
        git("reset", "--hard", "FETCH_HEAD")
        with open(LIST, encoding="utf-8", newline="") as f:
            text, before, name = apply(f.read(), job)
        with open(LIST, "w", encoding="utf-8", newline="") as f:
            f.write(text)
        git("add", LIST)
        git("commit", "-m", f"Mod library: {name}, " + (f"back to {before_name(job)}" if job["action"] == "undo" else job["version"]))
        if git("push", "origin", "HEAD:main", fail=False):
            return before
    raise RuntimeError("push")


def before_name(job):
    return job["prev"].get("version") or "the version before"


def still_there(d):
    """Whether an earlier version's file still answers, with the size it had."""
    try:
        with fetch(d["url"]) as r:
            size = r.headers.get("Content-Length")
            return bool(r.read(1)) and (size is None or int(size) == d["size"])
    except Exception as e:
        print("the file before:", e)
        return False


def output(value):
    print("publish:", value)
    if os.environ.get("GITHUB_OUTPUT"):
        with open(os.environ["GITHUB_OUTPUT"], "a") as f:
            f.write(f"publish={'true' if value else 'false'}\n")


def main(what, number):
    job = server("job", {"id": number})
    print("update", number, "-", job["action"])
    if job["action"] in ("test", "none"):
        return output(False) if what == "check" else None
    if what == "check":
        if job["action"] == "undo":
            return output(True)
        try:
            entry = find(json.load(open(LIST, encoding="utf-8")), job["mod"])
            answer = {"ok": True, **check(job, entry, os.path.join(os.environ.get("RUNNER_TEMP", "."), "mod-update.bin"))}
        except Refused as e:
            answer = {"ok": False, "error": str(e)}
        except Exception as e:
            print(type(e).__name__, e)
            server("checked", {"id": number, "ok": False, "broken": True, "error": "The check itself failed."})
            raise
        return output(server("checked", {"id": number, **answer})["publish"])
    try:
        before = publish(job)
        warning = ""
        if job["action"] == "undo" and job["prev"].get("download") and not still_there(job["prev"]["download"]):
            warning = "The earlier version's file isn't at its address any more: players can't download the mod until a new version comes."
        answer = {"ok": True, "prev": before, "warning": warning}
    except Refused as e:
        answer = {"ok": False, "error": str(e)}
    except Exception as e:
        print(type(e).__name__, e)
        server("done", {"id": number, "ok": False, "error": "The Mod library's list could not be written."})
        raise
    server("done", {"id": number, **answer})


if __name__ == "__main__":
    main(sys.argv[1], int(sys.argv[2]))
