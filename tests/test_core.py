"""python3 -m unittest discover tests"""
import os, subprocess, sys, tempfile, unittest, zipfile
sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "linux"))
import core


class CoreTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.usb = os.path.join(self.tmp.name, "usb")
        for path, size in (("Foto/Vakantie/2019/IMG_001.jpg", 5000), ("Foto/Vakantie/2019/IMG_002.jpg", 100), ("Foto/Vakantie/2021/strand.JPG", 100),
                           ("Documenten/Mijn CV.pdf", 100), ("Documenten/Café [1].txt", 100), ("Film/groot.mkv", 3 << 20), ("kapot.zip", 100), ("lost+found/x", 1)):
            p = os.path.join(self.usb, path)
            os.makedirs(os.path.dirname(p), exist_ok=True)
            with open(p, "wb") as f:
                f.write(b"x" * size)
        with zipfile.ZipFile(self.usb + "/backup.zip", "w") as z:
            z.writestr("oud/binnenin.docx", "hallo")
        os.symlink("..", self.usb + "/Foto/lus")
        self.cat = os.path.join(self.tmp.name, "t.dcat")
        self.disk = core.Scanner().scan(self.usb, "USB Rood", "doos 3")

    def n(self, text="", **k):
        return len(core.search([self.disk], text, **k))

    def test_scan(self):
        d = self.disk
        self.assertEqual((d.file_count, d.dir_count, d.error_count), (9, 6, 1))
        self.assertIn("kapot.zip", d.errors[0])
        self.assertEqual(d.sizes[0], sum(d.sizes[i] for i in range(len(d.names)) if not d.flags[i] & (core.DIR | core.IN_ARCHIVE)))

    def test_search(self):
        for text, want in (("vakantie 2019", 1), ("vakantie *.jpg", 3), ("vakantie *.jpg -2019", 1), ('"mijn cv"', 1), ("BINNENIN", 1), ("CAFÉ", 1),
                           ("*[1].txt", 1), ("doos *.pdf", 1), ("xyz", 0), ("kapot.zip", 1), ("rood", 1), ("-", 0)):
            self.assertEqual(self.n(text), want, text)
        self.assertEqual(self.n(type_=2), 3)
        self.assertEqual(self.n(min_size=1 << 20), 1)
        self.assertIsNone(core.search([self.disk], "a", cancelled=lambda: True))

    def test_roundtrip_and_damage(self):
        core.save([self.disk], self.cat)
        core.save([self.disk], self.cat)
        self.assertTrue(os.path.exists(self.cat + ".bak"))
        self.assertFalse(os.path.exists(self.cat + ".tmp"))
        d, = core.load(self.cat)
        for a in ("name", "location", "root", "serial", "total", "options", "errors", "names", "flags", "parents", "ticks", "sizes", "file_count"):
            self.assertEqual(getattr(d, a), getattr(self.disk, a), a)
        with open(self.cat, "rb") as f:
            data = f.read()
        for cut in range(0, len(data), 7):
            with open(self.cat, "wb") as f:
                f.write(data[:cut])
            with self.assertRaises(core.CatalogError):
                core.load(self.cat)

    def test_encryption(self):
        core.save([self.disk], self.cat)                       # eerst leesbaar
        os.mkdir(self.tmp.name + "/k")
        path = self.tmp.name + "/k/t.dkey"
        key = core.Key()
        key.write(path, "gehe\u0301im 123", 1000)               # é als twee tekens
        self.assertEqual(os.stat(path).st_mode & 0o777, 0o600)
        core.save([self.disk], self.cat, key, keep_backup=False)
        self.assertEqual(sorted(os.listdir(self.tmp.name)), ["k", "t.dcat", "usb"])     # geen leesbare .bak
        with self.assertRaises(core.NeedKey) as cm:
            core.load(self.cat)
        self.assertEqual(cm.exception.key_id, core.Key.id_of(path))
        for password in ("", "fout", "geheim 123"):
            with self.assertRaises(core.WrongPassword):
                core.Key.read(path, password)
        opened = core.Key.read(path, "geh\u00e9im 123")
        self.assertEqual(core.load(self.cat, opened)[0].names, self.disk.names)
        with self.assertRaises(core.NeedKey):
            core.load(self.cat, core.Key())
        opened.write(path, "nieuw wachtwoord", 1000)           # wachtwoord wijzigen raakt de catalogus niet
        with self.assertRaises(core.WrongPassword):
            core.Key.read(path, "geh\u00e9im 123")
        self.assertEqual(len(core.load(self.cat, core.Key.read(path, "nieuw wachtwoord"))), 1)

        def damage(file, action):
            with open(file, "rb") as f:
                data = f.read()
            for n in range(0, len(data), 5):
                for bad in (data[:n], data[:n] + bytes([data[n] ^ 1]) + data[n + 1:]):
                    with open(file, "wb") as f:
                        f.write(bad)
                    with self.assertRaises((core.NeedKey, core.WrongPassword, core.CatalogError)):
                        action()
        damage(self.cat, lambda: core.load(self.cat, key))
        damage(path, lambda: self.assertEqual(core.Key.read(path, "nieuw wachtwoord").id, b""))

    def test_places(self):
        t = self.tmp.name
        for d in ("cat/sub", "keys", "app", "cat2"):
            os.makedirs(os.path.join(t, d))
        open(t + "/cat2/x.dcat", "w").close()
        os.symlink(t + "/cat", t + "/link")

        def key(d):
            return core.key_folder_problem(os.path.join(t, d), [t + "/cat", None], t + "/app")
        self.assertIsNone(key("keys"))
        for d in ("cat", "cat/sub", "link/sub", "app", "cat2"):
            self.assertTrue(key(d), d)
        self.assertIsNone(core.catalog_folder_problem(t + "/cat", [t + "/keys", None]))
        self.assertIsNone(core.catalog_folder_problem(t + "/keys2", [t + "/keys"]))
        for d in (t, t + "/keys", t + "/keys/sub"):
            self.assertTrue(core.catalog_folder_problem(d, [t + "/keys"]), d)

    def test_new_extension(self):
        core.save([self.disk], self.cat)
        core.save([self.disk], self.cat)
        new = core.new_name(self.cat)
        self.assertEqual(sorted(n for n in os.listdir(self.tmp.name) if n != "usb"), ["t.mrindex", "t.mrindex.bak"])
        self.assertEqual((core.new_name(self.cat), core.new_name(new)), (new, new))      # al hernoemd
        self.assertEqual(len(core.load(new)), 1)
        core.save([self.disk], self.cat)
        self.assertEqual(core.new_name(self.cat), self.cat)                              # nooit een bestaand bestand overschrijven

    def test_one_file_per_disk(self):
        t = os.path.join(self.tmp.name, "ix")
        os.mkdir(t)
        names = []
        for name in ("USB: rood", "usb/rood", "USB_rood", "NUL"):
            d = core.Scanner().scan(self.usb, name, "")
            d.file = core.free_path(t, name)
            core.save_disk(d)
            names.append(os.path.basename(d.file))
        self.assertEqual(names, ["USB_ rood.mrindex", "usb_rood.mrindex", "USB_rood.mrindex", "_NUL.mrindex"])
        self.assertEqual(core.free_path(t, "NUL"), t + "/_NUL 2.mrindex")
        self.assertEqual(core.free_path(t, "NUL", t + "/_NUL.mrindex"), t + "/_NUL.mrindex")
        core.move_disk(d, t + "/sub/x.mrindex")
        self.assertEqual((os.path.exists(t + "/_NUL.mrindex"), core.index_files(t + "/sub")), (False, [d.file]))
        os.utime(d.file, (1, 1))
        with self.assertRaises(core.Changed):
            core.save_disk(d)
        self.assertTrue(d.dirty)
        core.save_disk(d, force=True)
        self.assertFalse(d.dirty)

    def test_split(self):
        for key in (None, core.Key()):
            t = tempfile.mkdtemp(dir=self.tmp.name)
            a, b = (core.Scanner().scan(self.usb, n, "") for n in ("A", "B"))
            core.save([a, b], t + "/Samen.dcat", key)
            keys = {key.id: key} if key else {}
            disks = core.open_index(t + "/Samen.dcat", keys)
            self.assertEqual(sorted(os.listdir(t)), ["A.mrindex", "B.mrindex", "Samen.mrindex.bak"])
            for d, n in zip(disks, "AB"):
                again, = core.open_index(d.file, keys)
                self.assertEqual((again.name, again.file, again.key, again.names), (n, d.file, key, d.names))
            if key:
                with self.assertRaises(core.NeedKey):
                    core.open_index(d.file)

    def test_helper(self):
        s = core.RootScanner()
        s.command = [sys.executable, core.HELPER]          # zonder pkexec
        d = s.scan(self.usb, "Systeem", "hier", core.ARCHIVES | core.AS_ROOT)
        self.assertEqual((d.name, d.names[0], d.location, d.options, d.file_count), ("Systeem", "Systeem", "hier", 9, self.disk.file_count))
        self.assertEqual(d.names[1:], self.disk.names[1:])
        with self.assertRaises(Exception):
            s.scan(self.usb + "/bestaat niet", "x")

    def test_cancel(self):
        s = core.Scanner()
        s.cancel = True
        self.assertIsNone(s.scan(self.usb, "x"))

    @unittest.skipUnless(core.seven_zip(), "7-Zip niet aanwezig")
    def test_archives(self):
        box = os.path.join(self.tmp.name, "arch")
        os.makedirs(box + "/map")
        with open(box + "/map/geheim.txt", "w") as f:
            f.write("x" * 9)
        for name, *extra in (("open.7z",), ("a.7z", "-peen", "-mhe=on"), ("b.7z", "-peen", "-mhe=on"), ("c.7z", "-ptwéé", "-mhe=on"), ("d.tar",)):
            subprocess.run([core.seven_zip(), "a", *extra, name, "map"], cwd=box, check=True, stdout=subprocess.DEVNULL,
                           env=dict(os.environ, LC_ALL="C.UTF-8"))       # anders verminkt een oude 7-Zip het wachtwoord met accenten
        with open(box + "/kapot.7z", "wb") as f:
            f.write(b"7z\xbc\xaf\x27\x1c rommel")

        def run(options, passwords=(), errors=()):
            s, asked = core.Scanner(), []
            answer, errors = passwords if callable(passwords) else lambda name, nth: passwords[nth - 1], list(errors)
            s.on_password = lambda p, wrong: (asked.append((os.path.basename(p), wrong)), answer(os.path.basename(p), len(asked)))[1]
            s.on_error = lambda p, text: (asked.append((os.path.basename(p), text)), errors.pop(0))[1]
            d = s.scan(box, "x", "", options)
            return asked, d and len(core.search([d], "geheim.txt")), d and d.error_count

        A, S, E = core.ARCHIVES, core.SKIP_PASSWORDS, core.ASK_ERRORS
        self.assertEqual(run(0), ([], 1, 0))
        self.assertEqual(run(A | S), ([], 3, 4))
        # De volgorde van de bestanden verschilt per schijf: antwoord dus op naam, na een eerste fout.
        answers = {"a.7z": "een", "b.7z": "een", "c.7z": "twéé"}
        asked, hits, errors = run(A, lambda name, nth: "fout" if nth == 1 else answers[name])
        self.assertEqual((len(asked), asked[1][1], hits, errors), (3, True, 6, 1))     # "een" werkt vanzelf ook voor het tweede
        self.assertEqual((len(run(A, [core.SKIP_ALL])[0]), run(A, [core.SKIP_ALL])[1:]), (1, (3, 4)))
        asked, hits, errors = run(A | S | E, errors=["retry", "skip"])
        self.assertEqual(([a[0] for a in asked], hits, errors), (["kapot.7z"] * 2, 3, 4))
        self.assertIsNone(run(A | S | E, errors=["stop"])[1])

    def test_archive_kind(self):
        for name, want in (("a.ZIP", "zip"), ("a.rar", "7z"), ("a.part1.rar", "7z"), ("a.part01.rar", "7z"), ("a.part2.rar", None), ("a.part10.rar", None), ("a.txt", None)):
            self.assertEqual(core.archive_kind(name), want, name)

    def test_serial(self):
        self.assertEqual(core.serial_from_uuid("1A2B-3C4D"), 0x1A2B3C4D)            # FAT / exFAT
        self.assertEqual(core.serial_from_uuid("01D8F2E31A2B3C4D"), 0x1A2B3C4D)     # NTFS

    def test_changes(self):
        def disk(*files):
            d = core.Disk()
            d.add("x", -1, core.DIR, 0, 0)
            d.add("map", 0, core.DIR, 0, 0)
            for name, size, seconds in files:
                d.add(name, 1, 0, size, core.to_ticks(1_700_000_000 + seconds))
            return d
        old = disk(("weg", 1, 0), ("gelijk", 1, 0), ("groter", 1, 0), ("later", 1, 0), ("zomertijd", 1, 0))
        new = disk(("gelijk", 1, 1), ("groter", 2, 0), ("later", 1, 90), ("zomertijd", 1, 3600), ("erbij", 1, 0))
        self.assertEqual(core.changes(old, new), (1, 1, 2))
        self.assertEqual(core.changes(old, old), (0, 0, 0))

    def test_new_errors(self):
        def disk(root, *errors):
            d = core.Disk()
            d.root, d.errors, d.error_count = root, list(errors), len(errors)
            return d
        old = disk("E:\\", "E:\\kapot.zip  -  fout")
        self.assertFalse(core.new_errors(old, disk("/media/ik/STICK/./", "/media/ik/STICK/kapot.zip  -  error")))     # zelfde fout, andere plaats
        self.assertFalse(core.new_errors(old, disk("G:\\")))
        self.assertTrue(core.new_errors(old, disk("G:\\", "G:\\Foto  -  fout")))
        self.assertTrue(core.new_errors(disk("E:\\"), old))

    def test_roots(self):
        d = core.Disk()
        for root, sub in (("E:\\", ""), ("E:\\Foto\\2019", "Foto/2019"), ("\\\\nas\\share\\x", "x"), ("/media/ik/STICK/./", ""), ("/media/ik/STICK/./Foto", "Foto")):
            d.root = root
            self.assertEqual(d.sub_root, sub, root)
        d.root, d.serial = "E:\\Foto", 7
        self.assertEqual(core.live_root(d, {7: "/media/ik/STICK"}), "/media/ik/STICK/Foto")
        self.assertIsNone(core.live_root(d, {}))


if __name__ == "__main__":
    unittest.main()
