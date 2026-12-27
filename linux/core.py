"""Mr.index - kern: gegevensmodel, catalogusbestand, volumes, indexeren en zoeken.

Leest en schrijft hetzelfde .mrindex-bestand als de Windows-versie (windows/src/Core.cs).
Python 3.10 of nieuwer; python3-cryptography is alleen nodig voor versleutelde catalogi.
"""
import array
import errno
import glob
import gzip
import hashlib
import hmac
import io
import os
import re
import stat
import shutil
import struct
import subprocess
import threading
import time
import unicodedata
import zipfile
import zlib

from lang import _

DIR, ARCHIVE, IN_ARCHIVE, HIDDEN = 1, 2, 4, 8
VERSION = 1
END_MARK = 0x444E4521
EPOCH = 621355968000000000        # 1-1-1970 in .NET-ticks (100 ns sinds het jaar 1)
MAX_TICKS = 3155378975999999999
MAX_ERRORS = 500
# Opties per schijf. Versie 1.0 bewaarde hier enkel "zip ja/nee" (0 of 1); dat blijft dus geldig.
EXT, KEY_EXT = ".mrindex", ".mrkey"
OLD_EXT, OLD_KEY_EXT = ".dcat", ".dkey"      # tot en met versie 1.5
ARCHIVES, SKIP_PASSWORDS, ASK_ERRORS, AS_ROOT = 1, 2, 4, 8


class CatalogError(Exception):
    pass


class DiskGone(Exception):
    def __init__(self):
        super().__init__(_("De schijf is tijdens het indexeren losgekoppeld. Er is niets gewijzigd in de catalogus."))


def to_ticks(seconds):
    t = int(seconds * 10_000_000) + EPOCH
    return t if 0 < t <= MAX_TICKS else 0


class Disk:
    """Een geindexeerde schijf. Item 0 is de root; een ouder staat altijd voor zijn kinderen."""

    def __init__(self):
        self.name = self.location = self.label = self.filesystem = self.kind = self.root = ""
        self.serial = self.total = self.free = self.scanned = self.error_count = 0
        self.options = ARCHIVES
        self.errors = []
        self.names = []
        self.flags = bytearray()
        self.parents = array.array("i")
        self.ticks = array.array("q")
        self.sizes = array.array("q")
        self.file_count = self.dir_count = 0
        self._kids = {}
        self._low = None
        # het indexbestand van deze schijf
        self.file = self.stamp = self.key = None
        self.dirty = False

    def add(self, name, parent, flags=0, size=0, ticks=0):
        self.names.append(name)
        self.parents.append(parent)
        self.flags.append(flags)
        self.sizes.append(size)
        self.ticks.append(ticks)
        return len(self.names) - 1

    def truncate(self, n):
        for a in (self.names, self.parents, self.flags, self.sizes, self.ticks):
            del a[n:]

    def finish(self):
        """Berekent mapgroottes, tellingen en de lijst van kinderen."""
        flags, parents, sizes, kids = self.flags, self.parents, self.sizes, {}
        files = dirs = 0
        for i, f in enumerate(flags):
            if f & DIR:
                sizes[i] = 0
            if i:
                p = parents[i]
                if p in kids:
                    kids[p].append(i)
                else:
                    kids[p] = [i]
                if not f & IN_ARCHIVE:
                    if f & DIR:
                        dirs += 1
                    else:
                        files += 1
        for i in range(len(flags) - 1, 0, -1):
            p = parents[i]
            if flags[p] & DIR:
                sizes[p] += sizes[i]
        self._kids, self.file_count, self.dir_count, self._low = kids, files, dirs, None

    def children(self, i):
        return self._kids.get(i, ())

    def is_dir(self, i):
        return bool(self.flags[i] & DIR)

    def has_children(self, i):
        return bool(self.flags[i] & (DIR | ARCHIVE))

    def rel_path(self, i):
        parts = []
        while i > 0:
            parts.append(self.names[i])
            i = self.parents[i]
        return "/".join(reversed(parts))

    def low(self):
        if self._low is None:
            self._low = [n.lower() for n in self.names]
        return self._low

    @property
    def sub_root(self):
        """Pad binnen het volume ("" voor een hele schijf).

        Linux bewaart "/media/ik/LABEL/./Foto": wat voor "/./" staat is het koppelpunt.
        Windows bewaart "E:\\Foto".
        """
        if self.root.startswith("/"):
            return self.root.partition("/./")[2].strip("/")
        return re.sub(r"^([A-Za-z]:|\\\\[^\\]+\\[^\\]+)", "", self.root).replace("\\", "/").strip("/")


# ---------------------------------------------------------------- catalogusbestand

def _string(s):
    b = s.encode("utf-8", "replace")
    n, head = len(b), bytearray()
    while n >= 0x80:
        head.append(n & 0x7F | 0x80)
        n >>= 7
    head.append(n)
    return bytes(head) + b


class _Reader:
    def __init__(self, data):
        self.d, self.p = data, 0

    def take(self, fmt):
        v = struct.unpack_from("<" + fmt, self.d, self.p)[0]
        self.p += struct.calcsize("<" + fmt)
        return v

    def string(self):
        d, p, n, shift = self.d, self.p, 0, 0
        while True:
            b = d[p]
            p += 1
            n |= (b & 0x7F) << shift
            if b < 0x80:
                break
            shift += 7
            if shift > 28:
                raise ValueError
        self.p = p + n
        if self.p > len(d):
            raise EOFError
        return str(d[p:self.p], "utf-8", "replace")

    def count(self):
        n = self.take("i")
        if n < 0:
            raise ValueError
        return n


class NeedKey(Exception):
    """De catalogus is versleuteld; er is een ontgrendelde sleutel met dit id nodig."""

    def __init__(self, key_id):
        super().__init__("De catalogus is versleuteld.")
        self.key_id = key_id


class WrongPassword(Exception):
    pass


DAMAGED = "Het catalogusbestand is onvolledig of beschadigd."


def _seal(secret, label, head, data):
    """head + IV + AES-256-CBC(data) + HMAC-SHA256 over alles daarvoor"""
    from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes
    iv, pad = os.urandom(16), 16 - len(data) % 16
    enc = Cipher(algorithms.AES(hmac.digest(secret, label + b"-enc", "sha256")), modes.CBC(iv)).encryptor()
    out = head + iv + enc.update(data + bytes([pad]) * pad) + enc.finalize()
    return out + hmac.digest(hmac.digest(secret, label + b"-mac", "sha256"), out, "sha256")


def _unseal(secret, label, blob, head):
    """-> inhoud, of None als de sleutel niet klopt of het bestand gewijzigd is. Controleert eerst, ontcijfert dan pas."""
    from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes
    if not hmac.compare_digest(hmac.digest(hmac.digest(secret, label + b"-mac", "sha256"), blob[:-32], "sha256"), blob[-32:]):
        return None
    dec = Cipher(algorithms.AES(hmac.digest(secret, label + b"-enc", "sha256")), modes.CBC(blob[head:head + 16])).decryptor()
    data = dec.update(blob[head + 16:-32]) + dec.finalize()
    return data[:-data[-1]]


class Key:
    """Willekeurige sleutel van een catalogus. Staat in een sleutelbestand (.mrkey) dat zelf met een wachtwoord versleuteld is.

    Zie docs/FORMAT.md voor de bestandsformaten.
    """
    HEAD = 4 + 1 + 16 + 4 + 16

    def __init__(self, key_id=None, secret=None, path=None):
        self.id, self.secret, self.path = key_id or os.urandom(16), secret or os.urandom(32), path

    @staticmethod
    def _stretch(password, salt, iterations):
        # NFC: hetzelfde wachtwoord met accenten moet op elk systeem dezelfde bytes geven
        return hashlib.pbkdf2_hmac("sha256", unicodedata.normalize("NFC", password).encode("utf-8"), salt, iterations)

    def write(self, path, password, iterations=600_000):
        salt = os.urandom(16)
        head = b"DKEY\x01" + self.id + struct.pack("<I", iterations) + salt
        blob = _seal(self._stretch(password, salt, iterations), b"keyfile", head, self.secret)
        tmp = path + ".tmp"
        with open(os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600), "wb") as f:
            f.write(blob)
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp, path)
        self.path = path

    @classmethod
    def _load(cls, path):
        with open(path, "rb") as f:
            b = f.read(4096)
        if b[:4] != b"DKEY":
            raise CatalogError(_("Dit is geen sleutelbestand van Mr.index."))
        if b[4:5] != b"\x01":
            raise CatalogError(_("Dit sleutelbestand is gemaakt met een nieuwere versie van Mr.index."))
        if len(b) != cls.HEAD + 16 + 48 + 32 or not 1000 <= struct.unpack_from("<I", b, 21)[0] <= 20_000_000:
            raise CatalogError(_("Het sleutelbestand is onvolledig of beschadigd."))
        return b

    @classmethod
    def id_of(cls, path):
        return cls._load(path)[5:21]

    @classmethod
    def read(cls, path, password):
        b = cls._load(path)
        secret = _unseal(cls._stretch(password, b[25:41], struct.unpack_from("<I", b, 21)[0]), b"keyfile", b, cls.HEAD)
        if secret is None:
            raise WrongPassword()
        return cls(b[5:21], secret, path)


def inside(path, folder):
    path, folder = os.path.realpath(path), os.path.realpath(folder)
    return path == folder or path.startswith(folder.rstrip("/") + "/")


def key_folder_problem(folder, catalog_folders, app_folder):
    """Waarom mag een sleutelbestand niet in deze map? None als het wel mag."""
    if inside(folder, app_folder):
        return _("Een sleutelbestand mag niet in de programmamap staan.")
    for c in catalog_folders:
        if c and inside(folder, c):
            return _("Een sleutelbestand mag niet bij de catalogi staan ({0}): dan wordt het mee gesynchroniseerd.", c)
    if any(glob.glob(glob.escape(folder) + "/*" + x) for x in (EXT, OLD_EXT)):
        return _("In deze map staan catalogi. Bewaar het sleutelbestand ergens anders.")
    return None


def catalog_folder_problem(folder, key_folders):
    """Waarom mag een catalogus niet in deze map? None als het wel mag."""
    for k in key_folders:
        if k and (inside(folder, k) or inside(k, folder)):
            return _("In of onder deze map staan sleutelbestanden ({0}). Bewaar catalogi en sleutels apart.", k)
    return None


def _write(disks, f):
    with gzip.GzipFile("", "wb", 3, f) as gz, io.BufferedWriter(gz, 1 << 18) as w:
        w.write(struct.pack("<i", len(disks)))
        for d in disks:
            for s in (d.name, d.location, d.label, d.filesystem, d.kind, d.root):
                w.write(_string(s))
            w.write(struct.pack("<IqqqBii", d.serial, d.total, d.free, d.scanned, d.options, d.error_count, len(d.errors)))
            for e in d.errors:
                w.write(_string(e))
            w.write(struct.pack("<i", len(d.names)))
            a, b = struct.Struct("<Biq").pack, struct.Struct("<Biqq").pack
            for name, fl, parent, ticks, size in zip(d.names, d.flags, d.parents, d.ticks, d.sizes):
                w.write(_string(name))
                w.write(a(fl, parent, ticks) if fl & DIR else b(fl, parent, ticks, size))
        w.write(struct.pack("<i", END_MARK))


def save(disks, path, key=None, keep_backup=True):
    """Schrijft eerst een volledig nieuw bestand en vervangt dan pas; het vorige blijft als .bak.

    keep_backup=False wist de vorige versie: nodig na het versleutelen,
    anders blijft er een leesbare kopie staan.
    """
    if key:
        buf = io.BytesIO()
        _write(disks, buf)
        blob = _seal(key.secret, b"catalog", b"DCAT\x02" + key.id, buf.getvalue())
    tmp, bak = path + ".tmp", path + ".bak"
    with open(tmp, "wb") as f:
        if key:
            f.write(blob)
        else:
            f.write(b"DCAT" + bytes([VERSION]))
            _write(disks, f)
        f.flush()
        os.fsync(f.fileno())
    if keep_backup and os.path.exists(path):
        os.replace(path, bak)
    os.replace(tmp, path)
    if not keep_backup and os.path.exists(bak):
        os.remove(bak)


def new_name(path):
    """Geeft een catalogus van voor versie 1.6 (.dcat) de nieuwe extensie. -> het pad waar de catalogus nu staat"""
    if not path.endswith(OLD_EXT):
        return path
    new = path.removesuffix(OLD_EXT) + EXT
    if os.path.exists(new):
        return path if os.path.exists(path) else new
    try:
        os.rename(path, new)
    except OSError:
        return path
    try:
        if os.path.exists(path + ".bak"):
            os.rename(path + ".bak", new + ".bak")
    except OSError:
        pass
    return new


def load(path, key=None):
    """-> schijven. Geeft NeedKey als de catalogus versleuteld is en key ontbreekt of van een andere catalogus is."""
    with open(path, "rb") as f:
        blob = f.read()
    if blob[:4] != b"DCAT":
        raise CatalogError(_("Dit is geen Mr.index-catalogus."))
    version = blob[4:5]
    if version == b"\x02":
        if len(blob) < 21 + 16 + 16 + 32 or (len(blob) - 21 - 48) % 16:
            raise CatalogError(_(DAMAGED))
        if key is None or key.id != blob[5:21]:
            raise NeedKey(blob[5:21])
        data = _unseal(key.secret, b"catalog", blob, 21)
        if data is None:
            raise CatalogError(_(DAMAGED))
    elif version == b"\x01":
        data = memoryview(blob)[5:]
    else:
        raise CatalogError(_("Deze catalogus is gemaakt met een nieuwere versie van Mr.index."))
    try:
        with gzip.GzipFile(fileobj=io.BytesIO(data)) as gz:
            return _parse(_Reader(gz.read()))
    except (EOFError, ValueError, IndexError, struct.error, zlib.error, gzip.BadGzipFile, OverflowError):
        raise CatalogError(_(DAMAGED)) from None


# ---------------------------------------------------------------- een indexbestand per schijf

class Changed(Exception):
    """Het indexbestand is intussen door een ander programma gewijzigd."""


def safe_name(name):
    """Schijfnaam -> bestandsnaam die ook op Windows en in cloudmappen mag."""
    s = re.sub(r'[<>:"/\\|?*\x00-\x1f]+', "_", name.encode("utf-8", "replace").decode())[:100].strip(" ._") or "index"
    return "_" + s if re.fullmatch(r"(?i)con|prn|aux|nul|com\d|lpt\d", s) else s


def free_path(folder, name, but=None):
    """Vrij pad voor de index van een schijf; but mag wel (het huidige bestand van die schijf)."""
    base = p = os.path.join(folder, safe_name(name))
    k = 2
    while os.path.lexists(p + EXT) and p + EXT != but:
        p = "%s %d" % (base, k)
        k += 1
    return p + EXT


def save_disk(d, keep_backup=True, force=False):
    d.dirty = True
    if not force and os.path.exists(d.file) and os.stat(d.file).st_mtime_ns != d.stamp:
        raise Changed()
    os.makedirs(os.path.dirname(d.file), exist_ok=True)
    save([d], d.file, d.key, keep_backup)
    d.stamp, d.dirty = os.stat(d.file).st_mtime_ns, False


def move_disk(d, path):
    """Verplaatst of hernoemt het indexbestand, met zijn .bak."""
    os.makedirs(os.path.dirname(path), exist_ok=True)
    shutil.move(d.file, path)
    if os.path.exists(d.file + ".bak"):
        shutil.move(d.file + ".bak", path + ".bak")
    d.file, d.stamp = path, os.stat(path).st_mtime_ns


def key_id_of(path):
    """Id van de sleutel van een versleuteld indexbestand, of None."""
    with open(path, "rb") as f:
        head = f.read(21)
    return head[5:] if head[:5] == b"DCAT\x02" and len(head) == 21 else None


def backups(folder, plain_only=False):
    """Vorige versies (.bak) van indexen; plain_only: enkel wat zonder wachtwoord leesbaar is."""
    out = []
    for ext in (EXT, OLD_EXT):
        for p in sorted(glob.glob(glob.escape(folder) + "/*" + ext + ".bak")):
            try:
                with open(p, "rb") as f:
                    head = f.read(5)
            except OSError:
                continue
            if head[:4] == b"DCAT" and not (plain_only and head[4:] == b"\x02"):
                out.append(p)
    return out


def index_files(folder):
    out = []
    for ext in (EXT, OLD_EXT):
        out += sorted(glob.glob(glob.escape(folder) + "/*" + ext))
    return out


def open_index(path, keys=None):
    """-> schijven. keys: id -> Key. Een bestand van voor versie 1.7 met meer schijven wordt gesplitst; het origineel blijft als .bak."""
    path = new_name(path)
    stamp = os.stat(path).st_mtime_ns
    key = None
    try:
        disks = load(path)
    except NeedKey as ex:
        key = (keys or {}).get(ex.key_id)
        disks = load(path, key)
    for d in disks:
        d.file, d.stamp, d.key = path, stamp, key
    if len(disks) > 1:
        made = []
        try:
            for d in disks:
                d.file, d.stamp = free_path(os.path.dirname(path), d.name), None
                save_disk(d)
                made.append(d.file)
        except OSError:
            for p in made:
                os.remove(p)
            raise
        os.replace(path, path + ".bak")
    return disks


def _parse(r):
    disks = []
    for _i in range(r.count()):
        d = Disk()
        d.name, d.location, d.label, d.filesystem, d.kind, d.root = (r.string() for _i in range(6))
        d.serial, d.total, d.free, d.scanned = r.take("I"), r.take("q"), r.take("q"), r.take("q")
        d.options, d.error_count = r.take("B"), r.take("i")
        d.errors = [r.string() for _i in range(r.count())]
        n = r.count()
        if n < 1:
            raise ValueError
        head, num = struct.Struct("<Biq"), struct.Struct("<q")
        data, string, add = r.d, r.string, d.add
        for i in range(n):
            name = string()
            flags, parent, ticks = head.unpack_from(data, r.p)
            r.p += 13
            size = 0
            if not flags & DIR:
                size, = num.unpack_from(data, r.p)
                r.p += 8
            if parent != -1 if i == 0 else not 0 <= parent < i:
                raise ValueError
            add(name, parent, flags, size, ticks)
        d.finish()
        disks.append(d)
    if r.take("i") != END_MARK:
        raise ValueError
    return disks


# ---------------------------------------------------------------- volumes

NETWORK = {"nfs", "nfs4", "cifs", "smb3", "smbfs", "9p", "fuse.sshfs", "fuse.rclone", "afs", "davfs"}
VIRTUAL = {"proc", "sysfs", "devtmpfs", "devpts", "tmpfs", "cgroup", "cgroup2", "securityfs", "debugfs", "tracefs", "configfs",
           "pstore", "bpf", "mqueue", "hugetlbfs", "fusectl", "autofs", "binfmt_misc", "efivarfs", "ramfs", "squashfs",
           "overlay", "nsfs", "rpc_pipefs", "fuse.portal", "fuse.gvfsd-fuse", "fuse.snapfuse", "selinuxfs"}


class Volume:
    def __init__(self, mount, source, fs):
        self.mount, self.source, self.fs = mount, source, fs
        self.label, self.kind, self.serial, self.total, self.free = "", "", 0, 0, 0


def _unescape(s):
    return re.sub(r"\\([0-7]{3})", lambda m: chr(int(m[1], 8)), s).encode("latin-1", "replace").decode("utf-8", "surrogateescape")


def _by(what):
    """apparaat -> naam uit /dev/disk/by-uuid of by-label (daar zijn geen rootrechten voor nodig)."""
    out = {}
    for link in glob.glob("/dev/disk/by-%s/*" % what):
        raw = os.fsencode(os.path.basename(link))
        name = re.sub(rb"\\x([0-9a-fA-F]{2})", lambda m: bytes([int(m[1], 16)]), raw).decode("utf-8", "replace")
        out[os.path.realpath(link)] = name
    return out


def serial_from_uuid(uuid):
    """Hetzelfde 32-bits serienummer als Windows voor FAT, exFAT en NTFS; voor de rest een vaste hash."""
    if not uuid:
        return 0
    if re.fullmatch(r"[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}", uuid):
        return int(uuid.replace("-", ""), 16)
    if re.fullmatch(r"[0-9A-Fa-f]{16}", uuid):
        return int(uuid[8:], 16)
    return zlib.crc32(uuid.lower().encode())


def _is_usb(dev):
    """Volgt ook versleutelde (LUKS) en LVM-volumes naar het onderliggende apparaat."""
    name = os.path.basename(dev)
    slaves = glob.glob("/sys/class/block/%s/slaves/*" % glob.escape(name))
    if slaves:
        return any(_is_usb(s) for s in slaves)
    return "/usb" in os.path.realpath("/sys/class/block/" + name)


def _mountinfo():
    with open("/proc/self/mountinfo", encoding="utf-8", errors="surrogateescape") as f:
        for line in f:
            left, _sep, right = line.partition(" - ")
            fs, source = right.split()[:2]
            yield Volume(_unescape(left.split()[4]), _unescape(source), fs)


def volumes():
    """Alle gekoppelde echte volumes, met label, serienummer en grootte."""
    uuids, labels = _by("uuid"), _by("label")
    out = {}
    for v in _mountinfo():
        network = v.fs in NETWORK
        if v.fs in VIRTUAL or not (network or v.source.startswith("/dev/")) or v.source.startswith("/dev/loop"):
            continue
        dev = os.path.realpath(v.source)
        v.serial = 0 if network else serial_from_uuid(uuids.get(dev))
        v.label = labels.get(dev, "")
        if network:
            v.kind = "Netwerk"
        elif os.path.basename(dev).startswith("sr"):
            v.kind = "CD / DVD"
        else:
            v.kind = "USB / verwisselbaar" if _is_usb(dev) else "Schijf"
        if not network:      # een onbereikbare netwerkschijf zou hier blijven hangen
            _usage(v)
        out[v.mount] = v     # een latere mount op dezelfde plaats dekt de vorige af
    return list(out.values())


def _usage(v):
    try:
        s = os.statvfs(v.mount)
        v.total, v.free = s.f_blocks * s.f_frsize, s.f_bavail * s.f_frsize
    except OSError:
        pass


def volume_of(path, vols=None):
    path = os.path.realpath(path)
    best = None
    for v in volumes() if vols is None else vols:
        if (path == v.mount or path.startswith(v.mount.rstrip("/") + "/")) and (best is None or len(v.mount) > len(best.mount)):
            best = v
    return best


def online():
    """serienummer -> koppelpunt. Bij meerdere koppelpunten (btrfs) telt het kortste."""
    out = {}
    for v in sorted(volumes(), key=lambda v: len(v.mount)):
        if v.serial:
            out.setdefault(v.serial, v.mount)
    return out


def live_root(disk, on=None):
    """Waar staat deze schijf nu? None als ze niet aangesloten is."""
    if disk.serial:
        mount = (online() if on is None else on).get(disk.serial)
        if mount:
            return os.path.join(mount, disk.sub_root) if disk.sub_root else mount
    path = disk.root
    if path[:3].upper() == "Z:\\":      # gemaakt met de Windows-versie onder Wine
        path = path[2:].replace("\\", "/")
    elif disk.serial or not path.startswith("/"):
        return None
    return os.path.normpath(path) if os.path.isdir(path) else None


# ---------------------------------------------------------------- indexeren

SKIP = {"system volume information", "$recycle.bin", "lost+found"}


class Scanner:
    def __init__(self):
        self.cancel = False
        self.count = 0
        self.current = ""
        # Vragen aan de gebruiker; zonder deze functies wordt er overgeslagen.
        self.on_password = None           # (pad, was_fout) -> wachtwoord, None (overslaan) of SKIP_ALL
        self.on_error = None              # (pad, melding) -> "skip", "skip_all", "retry" of "stop"
        self.passwords = []               # alleen in het geheugen, voor volgende archieven in deze scan
        self.missing = 0
        self.process = None
        self.disk = None
        self.bytes = 0                    # grootte van de gevonden bestanden, voor het percentage
        self.running = threading.Event()
        self.running.set()
        self.as_root = False              # als root geen 7-Zip loslaten op archieven van wie dan ook

    @property
    def errors(self):
        return self.disk.error_count if self.disk else 0

    def pause(self, on):
        """Pauzeert tussen twee mappen of archieven; er blijft dan niets open staan."""
        self.running.clear() if on else self.running.set()

    def stop(self):
        self.cancel = True
        self.running.set()
        p = self.process
        if p:
            p.kill()

    def scan(self, path, name, location="", options=ARCHIVES):
        """Geeft een Disk, of None als er geannuleerd werd."""
        path = os.path.realpath(path)
        d = self.disk = Disk()
        vol = volume_of(path)
        if vol:
            if vol.kind == "Netwerk":
                _usage(vol)
            d.label, d.filesystem, d.kind, d.serial, d.total, d.free = vol.label, vol.fs, vol.kind, vol.serial, vol.total, vol.free
            d.root = vol.mount.rstrip("/") + "/./" + os.path.relpath(path, vol.mount).removeprefix(".")
        else:
            d.root = path
        d.name, d.location, d.options, d.scanned = name, location, options, to_ticks(time.time())
        self.root, self.source = path, vol.source if vol and vol.source.startswith("/dev/") else None
        self.dev = os.stat(path).st_dev
        os.listdir(path)                  # meteen een duidelijke fout als de root onleesbaar is
        mounts = {v.mount for v in _mountinfo()}
        d.add(name, -1, DIR, 0, d.scanned)
        self.ask_errors, self.ask_passwords = bool(options & ASK_ERRORS), not options & SKIP_PASSWORDS
        self.seven = None if self.as_root else seven_zip()
        todo = [(0, path)]
        while todo:
            self.running.wait()
            if self.cancel:
                return None
            index, folder = todo.pop()
            self.current = folder
            first = len(d.names)
            while True:
                sub = []
                try:
                    with os.scandir(folder) as it:
                        # Op inodevolgorde: op een harde schijf hoeft de leeskop dan veel minder heen en weer.
                        for e in sorted(it, key=os.DirEntry.inode):
                            if index == 0 and (e.name.lower() in SKIP or e.name.startswith(".Trash-")):
                                continue
                            self._entry(e, index, mounts, sub)
                    break
                except OSError as ex:
                    kept = len(d.names)
                    if not self._error(folder, ex):
                        break
                    d.truncate(min(first, kept))
            last = len(d.names)
            self.bytes += sum(d.sizes[first:last])
            if options & ARCHIVES:
                for i in range(first, last):
                    if not d.flags[i] & DIR and not self.cancel:
                        kind = archive_kind(d.names[i])
                        if kind:
                            self.running.wait()
                            self._archive(os.path.join(folder, d.names[i]), i, kind)
            todo.extend(reversed(sub))
            self.count = len(d.names)
        if self.cancel:
            return None
        self._still_there()
        if self.missing:
            d.error_count += 1
            d.errors.append(_("{0} archieven (rar, 7z, tar, iso...) niet bekeken: dat gebeurt om veiligheidsredenen niet als beheerder" if self.as_root
                              else "{0} archieven (rar, 7z, tar, iso...) niet bekeken: 7-Zip is niet geïnstalleerd", self.missing))
        d.finish()
        return d

    def _entry(self, e, parent, mounts, sub):
        flags = HIDDEN if e.name.startswith(".") else 0
        try:
            st = e.stat(follow_symlinks=False)
            size, ticks, is_dir = st.st_size, st.st_mtime_ns // 100 + EPOCH, stat.S_ISDIR(st.st_mode)
            if not stat.S_ISREG(st.st_mode):
                size = 0
            if not 0 < ticks <= MAX_TICKS:
                ticks = 0
        except OSError as ex:
            self._error(e.path, ex, False)
            size, ticks, is_dir = 0, 0, False
        if not is_dir:
            self.disk.add(e.name, parent, flags, size, ticks)
            return
        i = self.disk.add(e.name, parent, flags | DIR, 0, ticks)
        if e.path not in mounts:          # een andere schijf die hier gekoppeld is, hoort er niet bij
            sub.append((i, e.path))

    def _still_there(self):
        try:
            if os.stat(self.root).st_dev != self.dev or (self.source and not os.path.exists(self.source)):
                raise DiskGone()
        except OSError:
            raise DiskGone() from None

    def _error(self, path, ex, ask=True):
        """Noteert een leesfout. Geeft True als de gebruiker opnieuw wil proberen."""
        if getattr(ex, "errno", 0) in (errno.ENODEV, errno.ENXIO, errno.ENOTCONN):
            raise DiskGone()
        self._still_there()
        text = str(getattr(ex, "strerror", None) or ex)
        if ask and self.ask_errors and self.on_error and not self.cancel:
            answer = self.on_error(path, text)
            if answer == "retry":
                self._still_there()
                return True
            if answer == "skip_all":
                self.ask_errors = False
            elif answer == "stop":
                self.stop()
        self._note(path, text)
        return False

    def _note(self, path, text):
        d = self.disk
        d.error_count += 1
        if len(d.errors) < MAX_ERRORS:
            d.errors.append("%s  -  %s" % (path, text))

    # -------------------------------------------------------- archieven

    def _archive(self, path, index, kind):
        d, start = self.disk, len(self.disk.names)
        if kind == "7z" and not self.seven:
            self.missing += 1
            return
        while not self.cancel:
            try:
                if (self._zip if kind == "zip" else self._seven)(path, _Tree(d, index)):
                    d.flags[index] |= ARCHIVE
                return
            except Exception as ex:       # het archief zelf blijft in de catalogus, de halve inhoud niet
                d.truncate(start)
                if self.cancel:
                    return
                if not isinstance(ex, OSError):
                    ex = Exception(_("archief niet leesbaar: {0}", ex))
                if not self._error(path, ex):
                    return

    def _zip(self, path, tree):
        # De bestandslijst van een zip is nooit versleuteld; hier is dus geen wachtwoord nodig.
        with zipfile.ZipFile(path) as z:
            for info in z.infolist():
                try:
                    ticks = to_ticks(time.mktime(info.date_time + (0, 0, -1)))
                except (ValueError, OverflowError):
                    ticks = 0
                tree.add(info.filename, info.filename.endswith(("/", "\\")), info.file_size, ticks)
        return True

    def _seven(self, path, tree):
        """Leest de lijst via 7-Zip. Geeft False als het archief een wachtwoord heeft en overgeslagen is."""
        lines = self._list(path, "")
        known = list(self.passwords)
        wrong = False
        while lines is None:
            if self.cancel:
                return False
            if known:
                password = known.pop()
            else:
                password = self.on_password(path, wrong) if self.ask_passwords and self.on_password else None
                if password is SKIP_ALL:
                    self.ask_passwords = False
                    password = None
                if password is None:
                    self._note(path, _("met wachtwoord beveiligd, overgeslagen"))
                    return False
                wrong = True
            lines = self._list(path, password)
            if lines is not None and password not in self.passwords:
                self.passwords.append(password)
        item = {}
        for line in lines + [""]:
            if line:
                key, eq, value = line.partition(" = ")
                if eq:
                    item[key] = value
                continue
            if item.get("Path"):
                size = item.get("Size", "")
                is_dir = item.get("Folder") == "+" or item.get("Attributes", "").startswith("D")
                tree.add(item["Path"], is_dir, int(size) if size.isdigit() else 0, _local_ticks(item.get("Modified", "")))
            item = {}
        return True

    def _list(self, path, password):
        """-> regels, of None als er een (ander) wachtwoord nodig is. Het wachtwoord gaat via stdin, niet via de opdrachtregel."""
        env = dict(os.environ, LC_ALL="C.UTF-8")
        p = self.process = subprocess.Popen([self.seven, "l", "-slt", "-sccUTF-8", "--", path], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                            stderr=subprocess.PIPE, env=env, start_new_session=True)
        try:
            if self.cancel:
                p.kill()
            out, err = p.communicate((password + "\n").encode() if password else b"")
        finally:
            self.process = None
        out, err = out.decode("utf-8", "replace"), err.decode("utf-8", "replace")
        head, sep, body = out.partition("\n----------\n")
        if p.returncode in (0, 1) and sep:
            return body.replace("\r", "").split("\n")
        if "Enter password" in out or "Wrong password" in err:
            return None
        raise Exception(seven_error(err, p.returncode))


HELPER = os.path.join(os.path.dirname(os.path.realpath(__file__)), "mrindex-helper")


def root_available():
    """Alleen het geinstalleerde hulpprogramma, dat gewone gebruikers niet kunnen wijzigen, mag als root draaien."""
    try:
        return os.geteuid() != 0 and bool(shutil.which("pkexec")) and os.stat(HELPER).st_uid == 0 and os.access(HELPER, os.X_OK)
    except OSError:
        return False


class RootScanner:
    """Zelfde gebruik als Scanner, maar het lezen gebeurt door mrindex-helper als root. Het venster zelf draait nooit als root."""
    command = ["pkexec", HELPER]

    def __init__(self):
        self.count, self.bytes, self.current, self.cancel, self.process = 0, 0, "", False, None
        self.on_password = self.on_error = None
        self.errors = 0

    def pause(self, on):
        try:
            self.process.stdin.write(b"p" if on else b"r")
            self.process.stdin.flush()
        except (AttributeError, OSError, ValueError):
            pass

    def stop(self):
        self.cancel = True
        try:
            self.process.stdin.close()     # het hulpprogramma stopt als stdin dichtgaat; zelf mogen we root niet stoppen
        except (AttributeError, OSError):
            pass

    def scan(self, path, name, location="", options=ARCHIVES):
        p = self.process = subprocess.Popen(self.command + [path, str(options)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        error = []

        def progress():
            for line in p.stderr:
                kind, _tab, rest = line.decode("utf-8", "surrogateescape").rstrip("\n").partition("\t")
                if kind == "P":
                    n, size, bad, self.current = rest.split("\t", 3)
                    self.count, self.bytes, self.errors = int(n), int(size), int(bad)
                elif kind == "E":
                    error.append(rest)
        t = threading.Thread(target=progress, daemon=True)
        t.start()
        data = p.stdout.read()
        code = p.wait()
        t.join(2)
        for pipe in (p.stdin, p.stdout, p.stderr):
            pipe.close()
        if self.cancel:
            return None
        if code in (126, 127):
            raise OSError(errno.EACCES, _("Je hebt geen toestemming gegeven om als beheerder te indexeren."))
        if code or not data:
            raise Exception(error[-1] if error else "mrindex-helper: %s" % code)
        d, = _parse(_Reader(gzip.decompress(data)))
        d.name, d.location, d.options = name, location, options
        d.names[0] = name
        return d


SKIP_ALL = object()


def seven_error(err, code):
    lines = [s.strip() for s in err.splitlines() if s.strip() and not s.strip().startswith("ERROR")]
    return lines[-1] if lines else _("7-Zip geeft fout {0}", code)


def seven_zip():
    return next(filter(None, map(shutil.which, ("7zz", "7z", "7za"))), None)


SEVEN = (".rar", ".7z", ".tar", ".iso", ".cab", ".arj", ".lzh", ".lha", ".cbr", ".cb7")


def archive_kind(name):
    n = name.lower()
    if n.endswith((".zip", ".cbz")):
        return "zip"
    # van een gesplitste rar telt alleen het eerste deel
    if n.endswith(SEVEN) and not re.search(r"\.part0*([2-9]|[1-9]\d+)\.rar$", n):
        return "7z"
    return None


def _local_ticks(s):
    try:
        return to_ticks(time.mktime(time.strptime(s[:19], "%Y-%m-%d %H:%M:%S")))
    except (ValueError, OverflowError):
        return 0


class _Tree:
    """Bouwt de mappen binnen een archief op uit losse paden."""

    def __init__(self, disk, index):
        self.disk, self.index, self.dirs = disk, index, {}

    def add(self, full, is_dir, size, ticks):
        d = self.disk
        parts = [p for p in full.replace("\\", "/").split("/") if p]
        parent, key = self.index, ""
        for p in parts if is_dir else parts[:-1]:
            key += "/" + p.lower()
            if key not in self.dirs:
                self.dirs[key] = d.add(p, parent, DIR | IN_ARCHIVE)
            parent = self.dirs[key]
        if not parts:
            return
        if is_dir:
            d.ticks[parent] = ticks
        else:
            d.add(parts[-1], parent, IN_ARCHIVE, min(size, 2 ** 62), ticks)


# ---------------------------------------------------------------- zoeken

def _ext(s):
    return frozenset(s.split())


TYPES = [
    ("Alle types", None), ("Mappen", None),
    ("Afbeeldingen", _ext("jpg jpeg png gif bmp tif tiff webp heic heif svg psd ai raw nef cr2 cr3 arw dng orf rw2 raf ico")),
    ("Video", _ext("mp4 mkv avi mov wmv mpg mpeg m4v flv webm ts m2ts vob 3gp mts divx ogv")),
    ("Audio", _ext("mp3 flac wav wma aac ogg m4a opus aif aiff ape mid midi als alp")),
    ("Documenten", _ext("pdf doc docx odt rtf txt md xls xlsx ods csv ppt pptx odp epub mobi htm html eml msg pst")),
    ("Archieven", _ext("zip rar 7z tar gz tgz bz2 xz cab iso img cbz cbr arj lzh ace dmg")),
    ("Programma's", _ext("exe msi bat cmd ps1 com jar apk appimage deb rpm dll sh")),
]


def parse_query(text):
    """-> lijst van (uitsluiten, woord in kleine letters, regex of None)"""
    out = []
    for m in re.finditer(r'(-(?=\S))?(?:"([^"]*)"?|(\S+))', text):
        word = (m[2] if m[2] is not None else m[3]).lower()
        if not word:
            continue
        rx = None
        if "*" in word or "?" in word:
            rx = re.compile("".join(".*" if c == "*" else "." if c == "?" else re.escape(c) for c in re.sub(r"\*+", "*", word)), re.S)
        out.append((bool(m[1]), word, rx))
        if len(out) == 30:
            break
    return out


def changes(old, new):
    """(nieuw, verdwenen, gewijzigd): aantal bestanden, zonder de inhoud van archieven."""
    def files(d):
        paths, out = [""], {}
        for i in range(1, len(d.names)):
            p = paths[d.parents[i]] + "/" + d.names[i]
            paths.append(p)
            if not d.flags[i] & (DIR | IN_ARCHIVE):
                out[p] = i
        return out

    def differs(i, j):
        if old.sizes[i] != new.sizes[j]:
            return True
        # FAT bewaart plaatselijke tijd op 2 seconden na: hele uren verschil komt van zomertijd of het andere systeem
        t = abs(old.ticks[i] - new.ticks[j]) // 10_000_000 if old.ticks[i] and new.ticks[j] else 0
        return t > 2 and not (t <= 14 * 3600 and min(t % 3600, 3600 - t % 3600) <= 2)
    a, b = files(old), files(new)
    return len(b.keys() - a.keys()), len(a.keys() - b.keys()), sum(differs(i, b[p]) for p, i in a.items() if p in b)


def new_errors(old, new):
    """Zijn er bij het bijwerken leesfouten bij gekomen? Vergelijkt paden binnen de schijf, los van stationsletter of koppelpunt."""
    def places(d):
        root = d.root.replace("/./", "/", 1).replace("\\", "/").rstrip("/")
        return {e.partition("  -  ")[0].replace("\\", "/").removeprefix(root) for e in d.errors}
    return new.error_count > old.error_count or not places(new) <= places(old)


def search(disks, text="", type_=0, min_size=0, only=None, cancelled=lambda: False):
    """Elk woord moet voorkomen in de naam of in een bovenliggende map (of schijfnaam/bewaarplaats),
    en minstens een woord in de naam zelf. "-woord" sluit uit. Geeft [(disk, index)], of None bij annuleren."""
    terms = parse_query(text)
    npos = sum(not t[0] for t in terms)
    full, excluded = (1 << npos) - 1, 1 << 30
    exts = TYPES[type_][1]
    result = []
    for d in disks:
        if only is not None and d is not only:
            continue
        n = len(d.names)
        low = d.low()
        own = [0] * n
        bit = 1
        root = (d.name + "\n" + d.location).lower()
        for neg, word, rx in terms:
            if cancelled():
                return None
            b = excluded if neg else bit
            if not neg:
                bit <<= 1
            hits = [i for i, s in enumerate(low) if rx.fullmatch(s)] if rx else [i for i, s in enumerate(low) if word in s]
            for i in hits:
                if i:
                    own[i] |= b
            if rx.fullmatch(root) if rx else word in root:
                own[0] |= b
        if npos and not any(own):
            continue
        if cancelled():
            return None
        if terms:
            mask, parents = own[:], d.parents
            for i in range(1, n):
                m = mask[parents[i]]
                if m:
                    mask[i] |= m
            cand = [i for i in range(n) if mask[i] == full and (own[i] or not npos)]
        else:
            cand = range(n)
        if cancelled():
            return None
        flags, sizes = d.flags, d.sizes
        for i in cand:
            if (i == 0 and not npos) or sizes[i] < min_size:
                continue
            is_dir = flags[i] & DIR
            if type_ == 1:
                if not is_dir:
                    continue
            elif type_ > 1:
                if is_dir or "." not in low[i] or low[i].rpartition(".")[2] not in exts:
                    continue
            elif not npos and is_dir:     # alleen een groottefilter: mappen zijn dan ruis
                continue
            result.append((d, i))
    return result
