"""The Mod library's updates sent by the modders themselves (.github/workflows/mod-update.yml).

  update.py check <id>     reads update <id> from the library's server, downloads the file, looks into it without unpacking
                           it, and tells the server. The server answers whether it may go online now.
  update.py publish <id>   writes the update (or its undoing) in catalog/mods.json on main, and tells the server.

An update can also be a new mod ("Add a new mod"): then its picture is made here too, and it gets an entry of its own.

Nothing of the update comes from the workflow's inputs but its number: the rest is read from the server, which only
answers to this workflow on main (GitHub's own signed identity token, no shared key). The file's programs are never run.
How the parts work together: services/mod-library/README.md.
"""
import base64
import datetime
import hashlib
import io
import json
import os
import re
import subprocess
import sys
import unicodedata
import urllib.error
import urllib.parse
import urllib.request

LIST = "catalog/mods.json"
MAX_FILE = 5 << 30          # what a player downloads
MAX_UNPACKED = 30 << 30     # what it takes unpacked
MAX_ENTRIES = 20000
MAX_PICTURE = 10 << 20
PICTURE = (640, 360)
LOGOS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "logos")   # brand logos, transparent: <brand>.png
SHINE = os.path.join(os.path.dirname(LOGOS), "shine_48.png")   # the light and the edges the game's own livery icons have
MAX_ICON = 1 << 20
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
    if (new := stems - known) and "download" in entry:   # a new mod's are all new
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
    folder = lambda p: p.lower().rpartition("/")[0]
    folders = {folder(p) for p in liveries}
    if bare := folders - {folder(p) for p in liveries if name(p).lower() == "icon.png"}:
        notes.append(("The livery has no icon" if len(folders) == 1 else f"{len(bare)} of the {len(folders)} liveries in the file {'has' if len(bare) == 1 else 'have'} no icon")
                     + ": the game shows a default one, and the Mod library shows none. Please add an icon.png of 48 x 48 pixels next to livery.json and send the file as a new version.")
    if not (stems or liveries or scripts or banks):
        raise Refused("The file holds nothing the launcher can install.")
    return team, notes


def numbers(version):
    return [int(n) for n in re.findall(r"\d+", version)]


def pak_names(files):
    """The archive's paks as the list names them: no folder, no extension."""
    return sorted({os.path.splitext(p.rsplit("/", 1)[-1])[0] for p, _ in files if p.lower().endswith(PAK)}, key=str.lower)


def well_made(path):
    r = seven_zip("t", "--", path)
    if r.returncode != 0:
        print(r.stdout[-2000:], r.stderr[-2000:])
        raise Refused("The archive is damaged: some of its files can't be read.")


def file_name(mod, version, kind):
    return f"{mod}-{re.sub(r'[^0-9A-Za-z.]+', '-', version).strip('-.')}{kind}"


# --- a new mod ---

def simple(s):
    return "".join(c for c in unicodedata.normalize("NFD", s) if not unicodedata.combining(c)).lower()


def is_free(data, job):
    if not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,79}", job["mod"]):
        raise Refused("The name can't be used.")
    if any(m["id"] == job["mod"] or simple(m["name"]) == simple(job["new"]["name"]) for m in data["mods"]):
        raise Refused("A mod with this name is in the Mod library by now.")


def icon_of(path, files):
    """The icon.png of the archive's livery (the first one's, as Car Studio draws it), None when it has none that opens."""
    from PIL import Image
    folder = lambda p: p.lower().rpartition("/")[0]
    painted = {folder(p) for p, _ in files if p.lower().rsplit("/", 1)[-1] == "body_livery_albedo.dds"}
    all_ = sorted({folder(p) for p, _ in files if p.rsplit("/", 1)[-1].lower() in LIVERY}, key=lambda d: (d not in painted, d))
    found = next((f for f in files if all_ and f[0].lower() == (all_[0] + "/icon.png").lstrip("/")), None)
    if not found or found[1] > MAX_ICON:
        return None
    r = subprocess.run([SEVEN_ZIP, "x", "-so", "-spd", "-p", "--", path, found[0].replace("/", os.sep)], stdin=subprocess.DEVNULL, capture_output=True,
                       creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    try:
        im = Image.open(io.BytesIO(r.stdout), formats=("PNG", "JPEG"))
        return im.convert("RGBA") if im.width * im.height <= 4_000_000 else None
    except Exception as e:
        print("the icon:", type(e).__name__, e)
        return None


def check_new(job, data, path):
    is_free(data, job)
    new, team = job["new"], []
    size, sha = download(job["url"], path)
    if same := next((m for m in data["mods"] if ((m.get("download") or {}).get("sha256") or "").lower() == sha), None):
        raise Refused(f"This file is already in the Mod library: {same['name']}.")
    kind = kind_of(path)
    files = listing(path)
    found, notes = look(files, {"kind": new["kind"], "paks": []})
    paks = pak_names(files)
    for m in data["mods"]:
        if both := {p.lower() for p in paks} & {p.lower() for p in m.get("paks", [])}:
            raise Refused(f"{some(both)} (.pak) is the name of a file of {m['name']}, which is in the Mod library: two mods can't have the same file names. "
                          "Is it a new version of that mod? Then use \"Update your mod\".")
    well_made(path)
    if new["kind"] in ("car", "stage") and not paks:
        team.append("It holds no .pak, as a car or a stage normally does")
    answer = {"size": size, "sha256": sha, "file": file_name(job["mod"], job["version"], kind), "paks": paks, "notes": notes}
    if new.get("pictures"):   # the first check: later the server has the picture
        jpg, remark = picture([(p["name"], opened(get_picture(p["url"]))) for p in new["pictures"]], new,
                              icon_of(path, files) if new["kind"] == "livery" else None)
        answer["jpg"] = base64.b64encode(jpg).decode()
        if remark:
            team.append(remark)
    return {**answer, "approval": found + team}


def get_picture(url):
    try:
        with fetch(url) as r:
            data = r.read(MAX_PICTURE + 1)
    except (OSError, ValueError) as e:   # URLError, HTTPError and timeouts are OSErrors
        print("the picture:", e)
        raise Refused("The picture could not be read. Please send it again.")
    if len(data) > MAX_PICTURE:
        raise Refused(f"The picture is larger than {MAX_PICTURE >> 20} MB.")
    return data


def opened(data):
    from PIL import Image, ImageOps   # only here: an update needs none of it
    try:
        im = Image.open(io.BytesIO(data), formats=("PNG", "JPEG", "WEBP"))
        w, h = im.size
        if w * h > 60_000_000:
            raise Refused("The picture has too many pixels: 7680 x 4320 is plenty.")
        return ImageOps.exif_transpose(im).convert("RGBA")
    except Refused:
        raise
    except Exception as e:
        print("the picture:", type(e).__name__, e)
        raise Refused("The picture can't be opened: it must be a .png, .jpg or .webp file.")


def which_plate(sent):
    """Of a stage's two files, the picture and the rally plate: the plate is the see-through one, else the one called so."""
    clear = [im.getchannel("A").getextrema()[0] < 128 for _, im in sent]
    called = ["plate" in name.lower() for name, _ in sent]
    for signs in (clear, called):
        if len(sent) == 2 and signs[0] != signs[1]:
            plate = signs.index(True)
            return sent[1 - plate][1], sent[plate][1]
    raise Refused("It isn't clear which of the two files is the rally plate: it must be a PNG with a transparent background, "
                  "and the picture must have none. Or put \"plate\" in the plate's file name.")


def picture(sent, new, icon=None):
    """From [(file name, image)]: (the launcher's JPEG, with the stage's rally plate or the car's brand logo and the livery's icon, a remark for the team or None)."""
    from PIL import Image, ImageOps
    im, plate = which_plate(sent) if new["kind"] == "stage" else (sent[0][1], None)
    if im.width < PICTURE[0] or im.height < PICTURE[1]:
        raise Refused(f"The picture is too small ({im.width} x {im.height}): it must be {PICTURE[0]} x {PICTURE[1]} or larger.")
    im = ImageOps.fit(Image.alpha_composite(Image.new("RGBA", im.size, (0, 0, 0, 255)), im).convert("RGB"), PICTURE, Image.LANCZOS)
    remark = None
    if plate:
        im = with_plate(im, plate)
    elif new["kind"] in ("car", "livery"):
        words = re.findall(r"[a-z0-9]+", simple(new["name"].split(" - ")[0]))
        brand = next((w for w in words if os.path.isfile(os.path.join(LOGOS, w + ".png"))), None)
        if brand:
            im = with_logo(im, os.path.join(LOGOS, brand + ".png"))
        else:
            remark = "The picture has no brand logo: there is none for this car yet (.github/mod-library/logos)"
    if icon:
        im = stamp(im, shining(icon), 176 - 7 - 26, 6, 26, 26, 75, 2)   # the other corner
    out = io.BytesIO()
    im.save(out, "JPEG", quality=93, subsampling=0, optimize=True)
    return out.getvalue(), remark


# the sizes are in the pixels of the picture as the launcher shows it, 176 wide

def with_logo(im, logo):
    """The brand's logo, small, in the top left corner, as on the other pictures of the library."""
    from PIL import Image
    p = Image.open(logo).convert("RGBA")
    p = p.crop(p.getchannel("A").getbbox())
    ratio = p.width / p.height
    h = min((430 / ratio) ** 0.5, 21)   # the same area for a wide logo and a tall one, their middles at one height
    return stamp(im, p, 7, 6 + (21 - h) / 2, h * ratio, h, 75, 2)


def with_plate(im, p):
    """The rally plate, in the same corner, as on the other stages."""
    box = p.getchannel("A").getbbox()
    p = p.crop(box) if box else p
    if p.width < 240 or p.height < 40:
        raise Refused(f"The rally plate is too small ({p.width} x {p.height} without its empty border): it must be at least 240 pixels wide.")
    w = min(66, 50 * p.width / p.height)   # a tall one stays inside the picture
    return stamp(im, p, 5, 5, w, w * p.height / p.width, 55, 1.6)


def shining(icon):
    """A livery's icon, 48 x 48, with the shine of the game's own ones: put on when it isn't there yet (LiveryShine in the launcher does the same)."""
    from PIL import Image
    shine = Image.open(SHINE).convert("RGBA")
    if icon.size != shine.size:
        icon = icon.resize(shine.size, Image.LANCZOS)
    icon = Image.alpha_composite(Image.new("RGBA", icon.size, (0, 0, 0, 255)), icon.convert("RGBA"))
    n, px, over = shine.width, icon.load(), shine.load()
    clear = [(x, y) for y in range(n) for x in range(n) if over[x, y][3] == 0]
    left, right, top, bottom = min(x for x, _ in clear), max(x for x, _ in clear), min(y for _, y in clear), max(y for _, y in clear)
    plain = lit = 0   # how far the edges are from the colours beside them, as they are and with the shine over them
    for y in range(n):
        for x in range(n):
            a = over[x, y][3] / 255
            if a < 0.12:
                continue
            beside = px[min(max(x, left), right), min(max(y, top), bottom)]
            for c in range(3):
                plain += abs(px[x, y][c] - beside[c])
                lit += abs(px[x, y][c] - (beside[c] * (1 - a) + over[x, y][c] * a))
    return icon if lit < plain / 2 else Image.alpha_composite(icon, shine)


def stamp(im, p, x, y, w, h, dark, blur):
    from PIL import Image, ImageFilter
    k = im.width / 176
    p = p.resize((round(w * k), round(h * k)), Image.LANCZOS)
    at = (round(x * k), round(y * k))
    shade = Image.new("L", im.size)
    shade.paste(p.getchannel("A").point(lambda a: a * dark // 100), (at[0], at[1] + round(k)))
    im.paste((0, 0, 0), mask=shade.filter(ImageFilter.GaussianBlur(blur * k)))
    im.paste(p, at, p)
    return im


# --- an update ---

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
    team, notes = look(files, {"download": None, **entry})
    well_made(path)
    if not entry.get("download"):
        team.append("Until now the launcher only opened this mod's page: this would be its first direct download")
    return {"size": size, "sha256": sha, "file": file_name(entry["id"], job["version"], kind), "approval": team, "notes": notes}


# --- the list ---

def find(data, mod):
    entry = next((m for m in data["mods"] if m["id"] == mod), None)
    if entry is None:
        raise Refused("This mod isn't in the Mod library any more.")
    return entry


KEPT = ("version", "page", "download", "checked_file")   # what an update changes, and its undoing puts back


def apply(text, job):
    """mods.json with the update (or its undoing) in it, what was there before, the mod's name, and the picture that comes or goes."""
    data = json.loads(text)
    if job.get("new"):
        return apply_new(data, job)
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
    return written(data), before, entry["name"], None


def written(data):
    data["updated"] = datetime.datetime.now(datetime.timezone.utc).date().isoformat()
    return json.dumps(data, indent=2, ensure_ascii=False) + "\n"


def apply_new(data, job):
    new, mods = job["new"], data["mods"]
    if job["action"] == "undo":
        entry = find(data, job["mod"])
        if entry.get("version") != job["version"] or (entry.get("download") or {}).get("sha256") != job["sha256"]:
            raise Refused("Another version is online by now: undo that one first.")
        mods.remove(entry)
        image = entry.get("image", "")
        used = any(m.get("image") == image for m in mods)
        return written(data), {}, entry["name"], image if re.fullmatch(r"images/[\w-]+\.jpg", image) and not used else None
    is_free(data, job)
    # its own name each time: launchers keep the pictures they have by name
    image = f"images/{job['mod']}-{hashlib.sha256(base64.b64decode(new['jpg'])).hexdigest()[:8]}.jpg"
    entry = {"id": job["mod"], "name": new["name"], "author": new["author"], "author_url": new["author_url"], "kind": new["kind"],
             "version": job["version"], "description": new["description"], "image": image, "page": "", "paks": new["paks"],
             "download": {"url": job["url"], "file": job["file"], "size": job["size"], "sha256": job["sha256"]}}
    if not entry["author_url"]:
        del entry["author_url"]
    at = max((n for n, m in enumerate(mods) if m["kind"] == entry["kind"]), default=len(mods) - 1) + 1
    mods.insert(at, entry)
    return written(data), {}, entry["name"], image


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
            text, before, name, image = apply(f.read(), job)
        with open(LIST, "w", encoding="utf-8", newline="") as f:
            f.write(text)
        git("add", LIST)
        what = job["version"]
        if job["action"] == "undo":
            what = "taken out" if job.get("new") else f"back to {before_name(job)}"
        if image:
            image = "catalog/" + image
            if job["action"] == "undo":
                git("rm", "-q", "--ignore-unmatch", "--", image)
            else:
                what += ", new"
                os.makedirs(os.path.dirname(image), exist_ok=True)
                with open(image, "wb") as f:
                    f.write(base64.b64decode(job["new"]["jpg"]))
                git("add", "--", image)
        git("commit", "-m", f"Mod library: {name}, {what}")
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
            data, path = json.load(open(LIST, encoding="utf-8")), os.path.join(os.environ.get("RUNNER_TEMP", "."), "mod-update.bin")
            answer = {"ok": True, **(check_new(job, data, path) if job.get("new") else check(job, find(data, job["mod"]), path))}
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
        if job["action"] == "undo" and (job["prev"] or {}).get("download") and not still_there(job["prev"]["download"]):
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
