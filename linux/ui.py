"""Mr.index - vensters (GTK 4.6 of nieuwer)."""
import csv
import os
import re
import shutil
import queue
import sys
import threading
import time
from types import SimpleNamespace
from datetime import datetime

import gi
gi.require_version("Gdk", "4.0")
gi.require_version("Gtk", "4.0")
from gi.repository import Gdk, Gio, GLib, GObject, Gtk, Pango

import core
import lang
from lang import _

APP_ID = "io.github.boltsolusr.MrIndex"
NAME = "Mr.index"
VERSION = "1.9.6"
CONFIG = os.path.join(GLib.get_user_config_dir(), "mrindex")
LAST = os.path.join(CONFIG, "laatste.txt")
KEYS = os.path.join(CONFIG, "sleutels.txt")      # sleutel-id en laatst gebruikte plaats van het sleutelbestand
COLUMNS = ("Naam", "Grootte", "Gewijzigd", "Map", "Schijf")
SIZES = ((0, "Elke grootte"), (1 << 20, "> 1 MB"), (10 << 20, "> 10 MB"), (100 << 20, "> 100 MB"), (1 << 30, "> 1 GB"), (4 << 30, "> 4 GB"))
SETTINGS = os.path.join(CONFIG, "instellingen.txt")
APP_FOLDER = os.path.dirname(os.path.realpath(__file__))
TIPS = "\n\n".join((
    "vakantie 2019\n    beide woorden, in de naam of in een bovenliggende map",
    '"mijn vakantie"\n    exact deze woordgroep',
    "vakantie *.jpg\n    * = eender wat, ? = één teken",
    "vakantie -2019\n    zonder 2019 in naam of map",
    'Schijfnaam en bewaarplaats tellen mee: "doos3 *.mkv" werkt ook.',
    "Ctrl+F zoeken, Esc wissen, Alt+Omhoog map omhoog, F5 index bijwerken.\nGroene stip = nu aangesloten."))


class Settings:
    """Vaste mappen: een voor catalogi en, bewust apart, een voor sleutelbestanden."""

    def __init__(self):
        self.documents = docs = GLib.get_user_special_dir(GLib.UserDirectory.DIRECTORY_DOCUMENTS) or os.path.expanduser("~/Documents")
        self.catalogs = os.path.join(docs, "Mr.index")
        self._keys, self.language, self.theme, self.splash = "", "", "", "1"
        self.encrypt = ""                # id van de sleutel voor nieuwe indexen
        self.format = "1"                # 2 = de verhuizing naar een eigen map (1.9.5) is al voorgesteld
        self.extra = []                  # indexbestanden buiten de vaste map
        try:                             # tot en met versie 1.6: een catalogus, op de laatst gebruikte plaats
            with open(LAST, encoding="utf-8", errors="surrogateescape") as f:
                last = core.new_name(f.read().strip())
            if os.path.exists(last):
                self.catalogs, self.extra = os.path.dirname(last), [last]
        except OSError:
            pass
        try:
            with open(SETTINGS, encoding="utf-8", errors="surrogateescape") as f:
                for line in f:
                    name, eq, value = line.rstrip("\n").partition("=")
                    if value and name in ("catalogs", "language", "theme", "splash", "encrypt", "format"):
                        setattr(self, name, value)
                    elif value and name == "keys":
                        self._keys = value
                    elif value and name == "extra" and value not in self.extra:
                        self.extra.append(value)
        except OSError:
            pass

    @property
    def keys(self):
        """Een bestaande sleutelmap blijft in gebruik, ook na een andere taal of de oude programmanaam."""
        names = ("Mr.index-sleutels", "Mr.index-keys", "Mr.index-cles", "Schijfkast-sleutels")
        found = [p for p in (os.path.expanduser("~/" + n) for n in names) if os.path.isdir(p)]
        return self._keys or (found or [os.path.expanduser("~/Mr.index-" + _("sleutels"))])[0]

    @keys.setter
    def keys(self, value):
        self._keys = value

    def apply_language(self):
        lang.set_language(self.language if self.language in lang.LANGUAGES else lang.system_language(GLib.get_language_names()))

    def apply_theme(self):
        """Leeg = zoals het systeem; anders de lichte of donkere variant van het thema dat al in gebruik is."""
        g = Gtk.Settings.get_default()
        g.reset_property("gtk-theme-name")
        g.reset_property("gtk-application-prefer-dark-theme")
        if self.theme not in ("light", "dark"):
            return
        base = re.sub(r"[-_:](dark|light)$", "", g.get_property("gtk-theme-name"), flags=re.I)
        folders = [os.path.join(p, "themes") for p in [GLib.get_user_data_dir(), *GLib.get_system_data_dirs()]] + [os.path.expanduser("~/.themes")]
        names = [base + "-" + self.theme.capitalize(), base + "-" + self.theme] + ([base] if self.theme == "light" else [])
        found = next((n for n in names for p in folders if os.path.isdir(os.path.join(p, n, "gtk-4.0"))), "Default")
        g.set_property("gtk-theme-name", found)
        g.set_property("gtk-application-prefer-dark-theme", self.theme == "dark")

    def save(self):
        os.makedirs(CONFIG, exist_ok=True)
        with open(SETTINGS, "w", encoding="utf-8", errors="surrogateescape") as f:
            f.write("catalogs=%s\nkeys=%s\nlanguage=%s\ntheme=%s\nsplash=%s\nencrypt=%s\nformat=2\n" % (self.catalogs, self.keys, self.language, self.theme, self.splash, self.encrypt))
            f.writelines("extra=%s\n" % p for p in self.extra)
        if os.path.exists(LAST):
            os.remove(LAST)


def fmt_size(b):
    if b < 1024:
        return "%d %s" % (b, _("B"))
    for unit in ("KB", "MB", "GB", "TB", "PB"):
        b /= 1024
        if b < 1024 or unit == "PB":
            s = ("%.0f" if b >= 100 else "%.1f") % b
            return "%s %s" % (s if lang.code == "en" else s.replace(".", ","), _(unit))


def fmt_date(ticks):
    if ticks <= 0:
        return ""
    try:
        return datetime.fromtimestamp((ticks - core.EPOCH) / 1e7).strftime("%Y-%m-%d %H:%M" if lang.code == "en" else "%d/%m/%Y %H:%M")
    except (ValueError, OverflowError, OSError):
        return ""


def fmt_num(n):
    return f"{n:,}".replace(",", {"nl": ".", "en": ",", "fr": "\u202f"}[lang.code])


def clean(s):
    """GTK aanvaardt alleen geldige UTF-8; bestandsnamen op Linux mogen eender wat zijn."""
    return s.encode("utf-8", "replace").decode()


def err_text(d):
    return _("{0} leesfout" if d.error_count == 1 else "{0} leesfouten", fmt_num(d.error_count))


def incomplete(d):
    return _("ONVOLLEDIG: {0}", err_text(d))


def folder(d, i):
    return d.location if i == 0 else d.rel_path(d.parents[i])


def cat_path(d, i):
    return d.name + ("/" + d.rel_path(i) if i else "")


def stem(path):
    """Naam van een indexbestand zonder map en extensie."""
    return os.path.basename(path).removesuffix(core.EXT).removesuffix(core.OLD_EXT)


class Item(GObject.Object):
    """Een item in de lijst of boom. disk=None is de bovenste knoop "Alle schijven", of met locked een vergrendeld indexbestand."""

    def __init__(self, disk, index, locked=None):
        super().__init__()
        self.disk, self.index, self.locked = disk, index, locked


class Rows(GObject.Object, Gio.ListModel):
    """Lijstmodel dat een GTK-object pas maakt als de rij in beeld komt; zo blijven miljoenen rijen vlot."""

    def __init__(self):
        super().__init__()
        self.rows = []

    def do_get_item_type(self):
        return Item.__gtype__

    def do_get_n_items(self):
        return len(self.rows)

    def do_get_item(self, i):
        return Item(*self.rows[i]) if i < len(self.rows) else None

    def set(self, rows):
        old, self.rows = len(self.rows), rows
        self.items_changed(0, old, len(rows))


def sort_rows(rows, col, desc):
    keys = (
        lambda r: (not r[0].is_dir(r[1]), (r[0].names[r[1]] if r[1] else r[0].name).lower()),
        lambda r: r[0].sizes[r[1]],
        lambda r: r[0].ticks[r[1]],
        lambda r: (folder(*r).lower(), r[0].names[r[1]].lower()),
        lambda r: (r[0].name.lower(), r[0].rel_path(r[1]).lower()),
    )
    rows.sort(key=keys[col], reverse=desc)


def drive_icon(kind):
    names = {"USB": ["drive-harddisk-usb", "drive-removable-media"], "CD ": ["media-optical", "drive-optical"], "Map": ["folder"]}.get(kind[:3], [])
    return Gio.ThemedIcon.new_from_names(names + ["drive-harddisk"])


def icon_for(d, i):
    if i == 0:
        return drive_icon(d.kind)
    if d.is_dir(i):
        return Gio.ThemedIcon.new("folder")
    name = clean(d.names[i])
    return Gio.content_type_get_icon(Gio.content_type_guess(name, None)[0])


def button(label, action=None, handler=None, css=None):
    b = Gtk.Button(label=_(label))
    if action:
        b.set_action_name(action)
    if handler:
        b.connect("clicked", lambda *a: handler())
    if css:
        b.add_css_class(css)
    return b


class Window(Gtk.ApplicationWindow):
    def __init__(self, app, path, old=None):
        super().__init__(application=app, default_width=1150, default_height=700, icon_name=APP_ID)
        self.disks = []                  # elke schijf heeft haar eigen bestand (disk.file) en sleutel (disk.key)
        self.keys = {}                   # ontgrendelde sleutels: id -> Key
        self.locked = []                 # versleutelde bestanden die niet geopend zijn
        self.missing = []                # bestanden buiten de vaste map die er nu niet zijn
        self.connect("close-request", lambda *a: self.closing())
        self.settings = Settings()
        self.online = {}
        self.generation = 0
        self.searching = self.updating = False
        self.sort = (0, False)
        self.timer = 0
        self.probe = None
        self._actions()
        self._build()
        self.monitor = Gio.VolumeMonitor.get()
        handlers = [self.monitor.connect(sig, lambda *a: GLib.timeout_add(700, self.check_online)) for sig in ("mount-added", "mount-removed")]
        self.connect("destroy", lambda *a: [self.monitor.disconnect(h) for h in handlers] and handlers.clear())
        self.present()
        if old:                          # andere taal: zelfde catalogus in een nieuw venster
            self.disks, self.keys, self.locked, self.missing, self.online = old.disks, old.keys, old.locked, old.missing, old.online
            self.rebuild()
        else:
            GLib.idle_add(self.start, path)

    # ------------------------------------------------------------ opbouw

    def _actions(self):
        app = self.get_application()
        for name, fn, keys in (
            ("open", self.open_catalog, "<Control>o"), ("copy-as", self.copy_as, None), ("password", self.edit_password, None), ("settings", self.edit_settings, "<Control>comma"),
            ("export", self.export, "<Control>e"), ("add", self.add_disk, "<Control>t"), ("rescan", self.rescan, "F5"), ("rescan-all", self.rescan_all, "<Shift>F5"),
            ("edit", self.edit_disk, "F2"), ("errors", self.show_errors, None), ("delete", self.delete_disk, None),
            ("tips", lambda: self.message("Zoektips", TIPS), "F1"), ("about", self.about, None),
            ("find", self.focus_search, "<Control>f"), ("up", self.go_up, "<Alt>Up"), ("clear", self.clear_and_refill, None),
            ("show", lambda: self.reveal(False), None), ("launch", lambda: self.reveal(True), None),
            ("goto", self.goto_selected, None), ("copy", self.copy_path, None),
        ):
            a = Gio.SimpleAction.new(name, None)
            a.connect("activate", lambda _a, _p, fn=fn: fn())
            self.add_action(a)
            if keys:
                app.set_accels_for_action("win." + name, [keys])
        for name in ("language", "theme"):          # rechtstreeks in het menu, naast het instellingenvenster
            a = Gio.SimpleAction.new_stateful(name, GLib.VariantType.new("s"), GLib.Variant("s", getattr(self.settings, name)))
            a.connect("activate", lambda _a, value, name=name: self.change_look(**{name: value.get_string()}))
            self.add_action(a)

    def _look_menu(self):
        section = Gio.Menu()
        languages = [("", _("Automatisch (taal van het systeem)"))] + list(lang.LANGUAGES.items())
        themes = [("", _("Automatisch (zoals het systeem)")), ("light", _("Licht")), ("dark", _("Donker"))]
        # "Language" erbij: ook te vinden voor wie de huidige taal niet leest
        for name, label, choices in (("language", _("Taal") + ("" if lang.code == "en" else " (Language)"), languages), ("theme", _("Thema"), themes)):
            sub = Gio.Menu()
            for value, text in choices:
                item = Gio.MenuItem.new(text, None)
                item.set_action_and_target_value("win." + name, GLib.Variant("s", value))
                sub.append_item(item)
            section.append_submenu(label, sub)
        return section

    def change_look(self, language=None, theme=None):
        s = self.settings
        if language not in (None, s.language) and self.scanbar.busy:      # een andere taal bouwt het venster opnieuw op
            self.message("Wacht tot het indexeren klaar is.", "Daarna kun je de taal wijzigen.")
            language = None
        if language is not None:
            s.language = language
        if theme is not None:
            s.theme = theme
        for name in ("language", "theme"):
            self.lookup_action(name).set_state(GLib.Variant("s", getattr(s, name)))
        s.apply_theme()
        self.save_settings()
        before = lang.code
        s.apply_language()
        if lang.code != before:
            Window(self.get_application(), None, self)
            self.destroy()

    @staticmethod
    def _menu(*sections):
        m = Gio.Menu()
        for s in sections:
            sec = Gio.Menu()
            for label, action in s:
                sec.append(_(label), "win." + action)
            m.append_section(None, sec)
        return m

    def _build(self):
        disk_items = (("Index bijwerken", "rescan"), ("Eigenschappen…", "edit"), ("Kopie bewaren als…", "copy-as"), ("Leesfouten bekijken…", "errors"), ("Verwijderen uit catalogus…", "delete"))
        bar = Gtk.HeaderBar()
        self.title = Gtk.Label(ellipsize=Pango.EllipsizeMode.MIDDLE)
        self.subtitle = Gtk.Label(ellipsize=Pango.EllipsizeMode.START)
        self.subtitle.add_css_class("subtitle")
        self.title.add_css_class("title")
        titles = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, valign=Gtk.Align.CENTER)
        titles.append(self.title)
        titles.append(self.subtitle)
        bar.set_title_widget(titles)
        bar.pack_start(button("Schijf toevoegen…", "win.add", css="suggested-action"))
        menu = self._menu(
            (("Index openen…", "open"), ("Alle aangesloten schijven bijwerken", "rescan-all"), ("Versleuteling…", "password")),
            disk_items, (("Lijst exporteren naar CSV…", "export"),), (("Instellingen…", "settings"), ("Zoektips", "tips"), ("Over Mr.index", "about")))
        menu.insert_section(menu.get_n_items() - 1, None, self._look_menu())
        bar.pack_end(Gtk.MenuButton(icon_name="open-menu-symbolic", tooltip_text=_("Menu"), menu_model=menu))
        self.set_titlebar(bar)

        # Een gewone Entry: de hint in SearchEntry bestaat pas vanaf GTK 4.10.
        self.entry = Gtk.Entry(hexpand=True, placeholder_text=_("Zoeken in alle schijven, bv.  vakantie *.jpg"))
        self.entry.set_icon_from_icon_name(Gtk.EntryIconPosition.PRIMARY, "system-search-symbolic")
        self.entry.connect("changed", self.later)
        keys = Gtk.EventControllerKey()
        keys.connect("key-pressed", self._entry_key)
        self.entry.add_controller(keys)
        self.type = Gtk.DropDown.new_from_strings([_(t[0]) for t in core.TYPES])
        self.size = Gtk.DropDown.new_from_strings([_(s[1]) for s in SIZES])
        self.scope = Gtk.DropDown.new_from_strings([_("Alle schijven")])
        self.scope_disks = [None]
        for w in (self.type, self.size, self.scope):
            w.connect("notify::selected", self.later)
        self.clear_button = button("Wissen", "win.clear")
        search = Gtk.Box(spacing=6, margin_top=6, margin_bottom=6, margin_start=6, margin_end=6)
        for w in (self.entry, self.type, self.size, self.scope, self.clear_button):
            search.append(w)

        # boom
        self.roots = Gio.ListStore.new(Item)
        self.tree_model = Gtk.TreeListModel.new(self.roots, False, False, self._tree_children)
        self.tree_sel = Gtk.SingleSelection(model=self.tree_model, autoselect=False)
        self.tree_sel.connect("notify::selected-item", self._tree_selected)
        f = Gtk.SignalListItemFactory()
        f.connect("setup", self._tree_setup)
        f.connect("bind", self._tree_bind)
        self.tree = Gtk.ListView(model=self.tree_sel, factory=f)
        self.tree.add_css_class("navigation-sidebar")
        self.tree.connect("activate", self._tree_activate)
        self.tree_menu = self._menu(disk_items)

        # lijst
        self.rows = Rows()
        self.sel = Gtk.SingleSelection(model=self.rows, autoselect=False, can_unselect=True)
        self.sel.connect("notify::selected", lambda *a: self.show_info())
        self.view = Gtk.ColumnView(model=self.sel, show_row_separators=False, reorderable=True)
        self.view.connect("activate", lambda _v, pos: self.activate_row(pos))
        self.view_menu = self._menu((("Tonen in bestandsbeheer", "show"), ("Openen", "launch")), (("Ga naar map in catalogus", "goto"), ("Pad kopiëren", "copy")))
        for k, (name, width) in enumerate(zip(COLUMNS, (300, 90, 145, 0, 140))):
            f = Gtk.SignalListItemFactory()
            f.connect("setup", self._cell_setup, k)
            f.connect("bind", self._cell_bind, k)
            c = Gtk.ColumnViewColumn(title=_(name), factory=f, resizable=True, expand=not width)
            if width:
                c.set_fixed_width(width)
            c.set_sorter(Gtk.CustomSorter.new(self._probe_sort, k))
            self.view.append_column(c)
            if k == 0:
                self.view.sort_by_column(c, Gtk.SortType.ASCENDING)
        self.view.get_sorter().connect("changed", self._sort_changed)

        self.empty = Gtk.Label(justify=Gtk.Justification.CENTER, wrap=True)
        self.empty.add_css_class("dim-label")
        self.stack = Gtk.Stack()
        self.stack.add_named(Gtk.ScrolledWindow(child=self.view), "list")
        self.stack.add_named(self.empty, "empty")
        paned = Gtk.Paned(position=270, vexpand=True, shrink_start_child=False, shrink_end_child=False, resize_start_child=False,
                          start_child=Gtk.ScrolledWindow(child=self.tree, width_request=160), end_child=self.stack)

        self.status = Gtk.Label(xalign=0, hexpand=True, ellipsize=Pango.EllipsizeMode.MIDDLE)
        self.info = Gtk.Label(xalign=1)
        foot = Gtk.Box(spacing=12, margin_top=4, margin_bottom=4, margin_start=8, margin_end=8)
        foot.append(self.status)
        foot.append(self.info)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        self.scanbar = ScanBar(self)
        for w in (self.scanbar, search, Gtk.Separator(), paned, Gtk.Separator(), foot):
            box.append(w)
        self.set_child(box)
        esc = Gtk.EventControllerKey()
        esc.connect("key-pressed", lambda _c, key, *a: key == Gdk.KEY_Escape and self.searching and (self.clear_and_refill() or True))
        self.add_controller(esc)

    def _entry_key(self, _c, key, *_a):
        if key == Gdk.KEY_Down and self.rows.rows:
            self.select_row(0)
            return True
        return False

    def _context(self, widget, li, menu, select):
        g = Gtk.GestureClick(button=3)

        def pressed(_g, _n, x, y):
            if li.get_position() == Gtk.INVALID_LIST_POSITION:
                return
            select(li.get_position())
            p = Gtk.PopoverMenu.new_from_model(menu)
            p.set_parent(widget)
            p.set_has_arrow(False)
            r = Gdk.Rectangle()
            r.x, r.y, r.width, r.height = int(x), int(y), 1, 1
            p.set_pointing_to(r)
            p.connect("closed", lambda p: GLib.idle_add(p.unparent))
            p.popup()
        g.connect("pressed", pressed)
        widget.add_controller(g)

    # ------------------------------------------------------------ indexbestanden

    @property
    def dirty(self):
        return [d for d in self.disks if d.dirty]

    @property
    def key(self):
        """De sleutel voor nieuwe indexen: die van de indexen die al versleuteld zijn."""
        return next((d.key for d in self.disks if d.key), None) or next((k for i, k in self.keys.items() if i.hex() == self.settings.encrypt), None)

    def folders(self):
        return {self.settings.catalogs} | {os.path.dirname(d.file) for d in self.disks if d.file}

    def start(self, path):
        s, previous = self.settings, None
        extra = s.extra
        if s.format == "1" and os.path.normpath(s.catalogs) == os.path.normpath(s.documents):      # tot en met versie 1.6 los tussen de documenten
            previous, s.catalogs = s.catalogs.rstrip("/"), os.path.join(s.documents, "Mr.index")
            extra = extra + [p for p in core.index_files(previous) if p not in extra]
        if s.format == "1" and os.path.exists(SETTINGS):         # eenmalig: wat je daarna zelf kiest, blijft staan
            s.format = "2"
            self.save_settings()
        self.missing = [p for p in extra if not os.path.exists(p) and not os.path.exists(core.new_name(p))]
        files = core.index_files(self.settings.catalogs) + [p for p in extra if p not in self.missing] + ([path] if path else [])

        def done():
            if previous:
                self.folder_changed(previous, _("Mr.index gebruikt voortaan een eigen map: {0}", s.catalogs))
            if self.missing:
                def forget():
                    self.missing = []
                    self.remember()
                self.ask("Indexen niet gevonden", _("Deze indexbestanden zijn er niet meer:\n{0}", "\n".join(self.missing)), (("Niet meer zoeken", forget),), cancel="Sluiten")
        self.load_files(files, done)
        self.check_online()
        self.entry.grab_focus()
        return False

    def load_files(self, files, then=None):
        """Opent indexbestanden een voor een, en vraagt onderweg hoogstens een keer per sleutel om het wachtwoord."""
        todo, errors, skip, new = list(dict.fromkeys(core.new_name(os.path.abspath(p)) for p in files)), [], set(), []

        def step():
            while todo:
                path = todo[0]
                if any(d.file == path for d in self.disks):
                    todo.pop(0)
                    continue
                try:
                    found = core.open_index(path, self.keys)
                    self.disks += found
                    new.extend(found)
                    if path in self.locked:
                        self.locked.remove(path)
                except core.NeedKey as ex:
                    if ex.key_id not in skip:
                        self.rebuild()
                        self.ask_open(path, ex.key_id, step, lambda k=ex.key_id: (skip.add(k), step()))
                        return
                    if path not in self.locked:
                        self.locked.append(path)
                except (OSError, core.CatalogError) as ex:
                    hint = " (" + _("Er staat nog een vorige versie naast: {0}", os.path.basename(path) + ".bak") + ")" if os.path.exists(path + ".bak") else ""
                    errors.append("%s: %s%s" % (path, getattr(ex, "strerror", None) or ex, hint))
                todo.pop(0)
            self.remember()
            self.rebuild(new[0] if len(new) == 1 and len(files) == 1 else None)
            if errors:
                self.message("Niet alle indexen konden geopend worden", "\n\n".join(errors))
            if then:
                then()
        step()

    def key_paths(self):
        try:
            with open(KEYS, encoding="utf-8") as f:
                return dict(line.rstrip("\n").split("\t", 1) for line in f if "\t" in line)
        except (OSError, UnicodeError):
            return {}

    def remember_key(self, key):
        paths = self.key_paths()
        paths[key.id.hex()] = key.path
        try:
            os.makedirs(CONFIG, exist_ok=True)
            with open(KEYS, "w", encoding="utf-8") as f:
                f.writelines("%s\t%s\n" % p for p in paths.items())
        except (OSError, UnicodeError):
            pass

    def ask_open(self, path, key_id, then, cancelled):
        w = Form(self, "Versleutelde index", "Openen")
        w.unlocked = False
        w.keyfile = self.key_paths().get(key_id.hex())
        if w.keyfile and not os.path.exists(w.keyfile):
            w.keyfile = None
        name = Gtk.Label(label=clean(os.path.basename(path)), xalign=0, ellipsize=Pango.EllipsizeMode.MIDDLE)
        pick = Gtk.Button()
        password = Gtk.PasswordEntry(show_peek_icon=True, activates_default=True, hexpand=True)
        for k, (label, widget) in enumerate(((_("Index"), name), (_("Sleutelbestand"), pick), (_("Wachtwoord"), password))):
            w.grid.attach(Gtk.Label(label=label, xalign=0), 0, k, 1, 1)
            w.grid.attach(widget, 1, k, 1, 1)
        hint = Gtk.Label(xalign=0, wrap=True, max_width_chars=50)
        hint.add_css_class("dim-label")
        w.box.append(hint)

        def check(*_a):
            pick.set_label(clean(w.keyfile) if w.keyfile else _("Kiezen…"))
            pick.get_child().set_ellipsize(Pango.EllipsizeMode.START)
            w.ok.set_sensitive(bool(w.keyfile and password.get_text()))

        def chosen(p):
            try:
                if core.Key.id_of(p) != key_id:
                    hint.set_text(_("Dat sleutelbestand hoort bij een andere catalogus."))
                    return
            except (OSError, core.CatalogError) as ex:
                hint.set_text(str(getattr(ex, "strerror", None) or ex))
                return
            w.keyfile = p
            hint.set_text("")
            check()
            password.grab_focus()

        def accept():
            try:
                key = core.Key.read(w.keyfile, password.get_text())
            except core.WrongPassword:
                hint.set_text(_("Dat wachtwoord klopt niet."))
                password.grab_focus()
                password.select_region(0, -1)
                return
            except (OSError, core.CatalogError) as ex:
                hint.set_text(str(getattr(ex, "strerror", None) or ex))
                return
            w.unlocked = True
            w.close()
            self.remember_key(key)
            self.keys[key.id] = key
            then()
        w.accept = accept
        w.connect("close-request", lambda *a: not w.unlocked and GLib.idle_add(lambda: cancelled() and False) and False)
        pick.connect("clicked", lambda *a: self.choose("Sleutelbestand kiezen", Gtk.FileChooserAction.OPEN, chosen,
                                                       patterns=(("Sleutelbestand", ("*.mrkey", "*.dkey")), ("Alle bestanden", "*")), folder=self.settings.keys, parent=w))
        password.connect("changed", check)
        check()
        w.present()
        password.grab_focus() if w.keyfile else pick.grab_focus()

    def edit_password(self):
        """Versleuteling aanzetten, of bij een versleutelde catalogus: wachtwoord wijzigen of uitzetten."""
        if self.locked and not self.key:         # anders zou er een tweede sleutel bij komen
            self.unlock(None, lambda: self.key and self.edit_password())
            return
        w = Form(self, "Versleuteling", "Wachtwoord wijzigen" if self.key else "Versleutelen…")
        intro = Gtk.Label(xalign=0, wrap=True, max_width_chars=55, label=(
            _("Je indexen zijn versleuteld. Sleutelbestand:\n{0}", clean(self.key.path)) if self.key else
            _("Al je indexen worden versleuteld met één sleutelbestand. Om ze te openen heb je dan drie dingen nodig: "
              "de indexbestanden, het sleutelbestand en je wachtwoord.")))
        w.box.prepend(intro)
        a, b = (Gtk.PasswordEntry(show_peek_icon=True, activates_default=True, hexpand=True) for _i in range(2))
        for k, (label, entry) in enumerate(((_("Nieuw wachtwoord" if self.key else "Wachtwoord"), a), (_("Herhaal"), b))):
            w.grid.attach(Gtk.Label(label=label, xalign=0), 0, k, 1, 1)
            w.grid.attach(entry, 1, k, 1, 1)
        hint = Gtk.Label(xalign=0, wrap=True, max_width_chars=55)
        hint.add_css_class("dim-label")
        w.box.append(hint)

        def check(*_a):
            x, y = a.get_text(), b.get_text()
            w.ok.set_sensitive(len(x) >= 8 and x == y)
            hint.set_text(_("Minstens 8 tekens." if x and len(x) < 8 else "De twee wachtwoorden zijn verschillend." if y and x != y else
                          "Zonder sleutelbestand of wachtwoord is de catalogus niet meer te openen: er is geen achterdeur."))
        a.connect("changed", check)
        b.connect("changed", check)
        check()

        def done():
            if not self.key:
                self.create_key(a.get_text())
                return
            try:
                self.key.write(self.key.path, a.get_text())
                self.message("Het wachtwoord is gewijzigd.", "Vervang ook je reservekopie van het sleutelbestand: een oude kopie werkt nog met het oude wachtwoord.")
            except OSError as ex:
                self.message(NAME, _("Wijzigen is mislukt:\n{0}\n\n{1}\n\nHet oude wachtwoord blijft gelden.", self.key.path, ex.strerror))
        w.done = done
        if self.key:
            def remove():
                w.close()

                def go():
                    for d in self.disks:
                        d.key = None
                    self.settings.encrypt = ""
                    self.save_settings()
                    self.password_changed("De versleuteling is uitgezet.", "Je indexen zijn opnieuw voor iedereen leesbaar.")
                self.ask("Versleuteling uitzetten?", "Iedereen met deze bestanden kan je indexen dan lezen.", (("Uitzetten", go),), True)
            plain = [d for d in self.disks if not d.key]
            if plain:
                def rest():
                    key = self.key
                    for d in plain:
                        d.key = key
                    w.close()
                    self.save(plain, keep_backup=False, then=self.readable_backups)
                w.box.append(Gtk.Label(label=clean(_("Niet versleuteld: {0}", ", ".join(d.name for d in plain))), xalign=0, wrap=True))
                w.box.append(button("Ook de andere indexen versleutelen", handler=rest))
            w.box.append(button("Versleuteling uitzetten…", handler=remove, css="destructive-action"))
        w.present()

    def create_key(self, password):
        def pick():
            try:
                os.makedirs(self.settings.keys, mode=0o700, exist_ok=True)
            except OSError:
                pass
            self.choose("Waar bewaar je het sleutelbestand?", Gtk.FileChooserAction.SAVE, chosen,
                        "Mr.index" + core.KEY_EXT, (("Sleutelbestand", "*.mrkey"),),
                        folder=self.settings.keys)

        def chosen(path):
            path = path if path.endswith(core.KEY_EXT) else path + core.KEY_EXT
            if os.path.exists(path):         # nooit de sleutel van een andere catalogus overschrijven
                self.ask("Dat bestand bestaat al", "Kies een nieuwe naam: het kan de sleutel van een andere catalogus zijn.", (("Andere naam…", pick),))
            elif problem := core.key_folder_problem(os.path.dirname(path), self.folders(), APP_FOLDER):
                self.ask("Kies een andere map", problem, (("Andere map…", pick),))
            else:
                create(path)

        def create(path):
            key = core.Key()
            try:
                key.write(path, password)
                core.Key.read(path, password)     # zeker zijn dat de sleutel bruikbaar is voor we versleutelen
            except Exception as ex:
                self.message(NAME, _("Het sleutelbestand kon niet gemaakt worden:\n{0}\n\n{1}", path, getattr(ex, "strerror", None) or ex))
                return
            self.keys[key.id] = key
            for d in self.disks:
                d.key = key
            self.remember_key(key)
            self.settings.encrypt = key.id.hex()
            self.save_settings()
            self.password_changed("Je indexen zijn versleuteld.", _("Maak nu een reservekopie van het sleutelbestand, bijvoorbeeld op een USB-stick:\n{0}\n\n"
                                  "Stonden ze al in een cloudmap? Dan bewaart die dienst mogelijk nog oudere, leesbare versies. Wis die daar zelf.", path))
        pick()

    def password_changed(self, title, text):
        def done():
            self.set_titles()
            self.readable_backups(lambda: self.message(title, text)) if self.key else self.message(title, text)
        self.save(self.disks, keep_backup=False, then=done)

    def readable_backups(self, then=lambda: None):
        """Vorige versies van voor de versleuteling zijn nog gewoon leesbaar: stel voor om ze te wissen."""
        found = [p for folder in sorted(self.folders()) for p in core.backups(folder, True)]
        if not found:
            then()
            return

        def remove():
            errors = []
            for p in found:
                try:
                    os.remove(p)
                except OSError as ex:
                    errors.append("%s: %s" % (p, ex.strerror))
            self.message("Wissen is mislukt", "\n".join(errors)) if errors else then()
        self.ask("Leesbare reservekopieën wissen?", _("Deze vorige versies zijn niet versleuteld, dus iedereen kan ze nog lezen:\n{0}", "\n".join(found)),
                 (("Definitief wissen", remove),), True, "Laten staan", then)

    def unlock_first(self, then):
        """Een nieuwe index moet ook versleuteld worden, dus eerst het wachtwoord als dat nog niet gegeven is."""
        if self.key or not (self.settings.encrypt or self.locked):
            return then()
        self.unlock(None, then, lambda: self.ask(
            "Doorgaan zonder versleuteling?", "Zonder het wachtwoord wordt de nieuwe index niet versleuteld. Iedereen met dat bestand kan ze dan lezen.",
            (("Toch doorgaan", then),), True))

    def unlock(self, path=None, then=None, cancelled=lambda: None):
        """Vraagt het wachtwoord en opent alles wat op slot staat. path: de gekozen index, die daarna getoond wordt."""
        want = bytes.fromhex(self.settings.encrypt)
        name, key_id = "Mr.index", want
        for p in [path] if path else self.locked:
            try:
                found = core.key_id_of(p)
            except OSError:
                continue
            if found and (path or not want or found == want or name == "Mr.index"):
                name, key_id = p, found
                if found == want:
                    break

        def show():
            d = next((d for d in self.disks if path and d.file == path), None)
            if d:
                self.go_to(d, 0)
            if then:
                then()
        if key_id:
            self.ask_open(name, key_id, lambda: self.load_files(list(self.locked), show), cancelled)
        elif then:
            then()

    def remember(self):
        """Onthoudt welke indexbestanden buiten de vaste map staan."""
        s = self.settings
        encrypt = s.encrypt or (self.key.id.hex() if self.key else "")
        extra = sorted(p for p in {d.file for d in self.disks if d.file} | set(self.locked) if os.path.dirname(p) != s.catalogs) + self.missing
        if extra != s.extra or encrypt != s.encrypt or not os.path.exists(SETTINGS) or os.path.exists(LAST):
            s.extra, s.encrypt = extra, encrypt
            self.save_settings()

    def save_settings(self):
        try:
            self.settings.save()
            return True
        except OSError as ex:
            self.message("Opslaan is mislukt", str(ex))
            return False

    def closing(self):
        if not self.scanbar.busy:
            return self.guard(self.destroy)

        def stop():
            self.scanbar.stop()
            self.guard(self.destroy)
        self.ask("Er wordt nog geïndexeerd.", "Als je nu afsluit, wordt de index waar hij mee bezig is niet bewaard.", (("Stoppen en afsluiten", stop),), True, "Verder indexeren")
        return True

    def guard(self, action):
        """Voert action uit, maar vraagt het eerst als er nog iets niet bewaard is."""
        if not self.dirty:
            action()
            return True

        def discard():
            for d in self.disks:
                d.dirty = False
            action()
        self.ask(_("Nog niet bewaard: {0}", ", ".join(clean(d.name) for d in self.dirty)), "Als je nu verdergaat, ben je de laatste wijzigingen kwijt.",
                 (("Niet bewaren", discard), ("Bewaren…", lambda: self.save(self.dirty, then=action))))
        return True

    def save(self, disks, keep_backup=True, force=False, then=None):
        disks = list(disks)
        for d in disks:
            d.dirty = True
        for k, d in enumerate(disks):
            def other():
                self.save_as(d, lambda: self.save(disks[k:], keep_backup, then=then))
            try:
                core.save_disk(d, keep_backup, force and k == 0)
            except core.Changed:
                self.set_titles()
                self.ask("Catalogus intussen gewijzigd", _("Het catalogusbestand is intussen door een ander venster of programma gewijzigd:\n{0}", d.file),
                         (("Opslaan als…", other), ("Overschrijven", lambda: self.save(disks[k:], keep_backup, True, then))))
                return
            except OSError as ex:
                self.set_titles()
                self.ask("Opslaan is mislukt", "%s\n\n%s" % (d.file, ex.strerror or ex), (("Opslaan als…", other),))
                return
        self.remember()
        self.set_titles()
        if then:
            then()

    def choose(self, title, action, done, name=None, patterns=(("Mr.index-catalogus", "*.mrindex"),), folder=None, parent=None):
        c = Gtk.FileChooserNative(title=_(title), transient_for=parent or self, action=action, modal=True)
        for label, p in patterns:
            f = Gtk.FileFilter()
            f.set_name(_(label))
            for x in (p,) if isinstance(p, str) else p:
                f.add_pattern(x)
            c.add_filter(f)
        if name:
            c.set_current_name(name)
        if folder and os.path.isdir(folder):
            c.set_current_folder(Gio.File.new_for_path(folder))
        self._chooser = c                # anders ruimt Python het venster op

        def response(c, r):
            self._chooser = None
            if r == Gtk.ResponseType.ACCEPT and c.get_file():
                done(c.get_file().get_path())
        c.connect("response", response)
        c.show()

    def place_problem(self, path, disk=None):
        """Waarom mag een index niet op deze plaats? None als het wel mag."""
        folder = os.path.dirname(path)
        if core.inside(folder, self.settings.keys):
            return _("Dit is de map voor sleutelbestanden. Bewaar catalogi en sleutels apart.")
        if any(d.file == path and d is not disk for d in self.disks):
            return _("Dat bestand hoort al bij een andere schijf.")
        return core.catalog_folder_problem(folder, {self.settings.keys} | {os.path.dirname(k.path) for k in self.keys.values()})

    def choose_place(self, title, start, done, disk=None, parent=None):
        def chosen(path):
            path = path if path.endswith(core.EXT) else path + core.EXT
            problem = self.place_problem(path, disk)
            if problem:
                self.ask("Kies een andere map", problem, (("Andere map…", lambda: self.choose_place(title, start, done, disk, parent)),))
            else:
                done(path)
        self.choose(title, Gtk.FileChooserAction.SAVE, chosen, os.path.basename(start), folder=os.path.dirname(start), parent=parent)

    def save_as(self, d, then):
        def done(path):
            d.file, d.stamp = path, os.stat(path).st_mtime_ns if os.path.exists(path) else None
            then()
        self.choose_place("Index bewaren als", d.file, done, d)

    def copy_as(self):
        d = self.need_disk()
        if not d:
            return

        def done(path):
            try:
                core.save([d], path, d.key)
                self.status.set_text(clean(path))
            except OSError as ex:
                self.message("Opslaan is mislukt", "%s\n\n%s" % (path, ex.strerror or ex))
        self.choose_place("Kopie bewaren als", d.file, done)

    def edit_settings(self):
        w = Form(self, "Instellingen", "Opslaan")
        values = {"catalogs": self.settings.catalogs, "keys": self.settings.keys}
        hint = Gtk.Label(xalign=0, wrap=True, max_width_chars=60)
        hint.add_css_class("dim-label")

        def check():
            problem = core.key_folder_problem(values["keys"], self.folders() - {self.settings.catalogs} | {values["catalogs"]}, APP_FOLDER) \
                or core.catalog_folder_problem(values["catalogs"], [values["keys"]])
            w.ok.set_sensitive(not problem)
            hint.set_text(clean(problem or _("Dit zijn de voorgestelde mappen; per schijf kun je een andere kiezen. "
                                "Zet de sleutels in een map die niet naar de cloud gesynchroniseerd wordt.")))

        def row(k, label, name):
            b = Gtk.Button(label=clean(values[name]), hexpand=True)
            b.get_child().set_ellipsize(Pango.EllipsizeMode.START)

            def chosen(path):
                values[name] = path
                b.set_label(clean(path))
                b.get_child().set_ellipsize(Pango.EllipsizeMode.START)
                check()
            b.connect("clicked", lambda *a: self.choose(label, Gtk.FileChooserAction.SELECT_FOLDER, chosen, patterns=(), folder=values[name], parent=w))
            w.grid.attach(Gtk.Label(label=_(label), xalign=0), 0, k, 1, 1)
            w.grid.attach(b, 1, k, 1, 1)
        codes = [""] + list(lang.LANGUAGES)
        choice = Gtk.DropDown.new_from_strings([_("Automatisch (taal van het systeem)")] + list(lang.LANGUAGES.values()))
        choice.set_selected(codes.index(self.settings.language) if self.settings.language in codes else 0)
        w.grid.attach(Gtk.Label(label=_("Taal"), xalign=0), 0, 0, 1, 1)
        w.grid.attach(choice, 1, 0, 1, 1)
        themes = ["", "light", "dark"]
        theme = Gtk.DropDown.new_from_strings([_("Automatisch (zoals het systeem)"), _("Licht"), _("Donker")])
        theme.set_selected(themes.index(self.settings.theme) if self.settings.theme in themes else 0)
        w.grid.attach(Gtk.Label(label=_("Thema"), xalign=0), 0, 1, 1, 1)
        w.grid.attach(theme, 1, 1, 1, 1)
        row(2, "Map voor indexen", "catalogs")
        row(3, "Map voor sleutelbestanden", "keys")
        splash = Gtk.CheckButton(label=_("Startscherm tonen"), active=self.settings.splash != "0")
        w.box.append(splash)
        w.box.append(hint)
        check()

        def done():
            s = self.settings
            previous = s.catalogs
            s.catalogs, s.keys, s.splash = values["catalogs"], values["keys"], "1" if splash.get_active() else "0"
            self.remember()
            if not self.save_settings():
                return
            if s.catalogs != previous:
                self.folder_changed(previous)
            self.change_look(codes[choice.get_selected()], themes[theme.get_selected()])
        w.done = done
        w.present()

    def folder_changed(self, previous, intro=""):
        """Andere vaste map: laad wat daar al staat, en stel voor de indexen uit de vorige map te verplaatsen."""
        old = [d for d in self.disks if d.file and os.path.dirname(d.file) == previous]
        shut = [p for p in self.locked if os.path.dirname(p) == previous]

        def load():
            self.load_files(core.index_files(self.settings.catalogs))

        def move():
            try:
                for d in old:
                    core.move_disk(d, core.free_path(self.settings.catalogs, os.path.basename(d.file).removesuffix(core.EXT)))
                for p in shut:                   # vergrendeld: het bestand zelf verplaatsen kan wel
                    new = core.free_path(self.settings.catalogs, os.path.basename(p).removesuffix(core.EXT))
                    shutil.move(p, new)
                    self.locked[self.locked.index(p)] = new
                for p in core.backups(previous):
                    new = os.path.join(self.settings.catalogs, os.path.basename(p))
                    if not os.path.exists(new):
                        shutil.move(p, new)
            except OSError as ex:
                self.message("Opslaan is mislukt", str(ex))
            self.remember()
            load()
        load()
        if old or shut:
            self.ask("Indexen verplaatsen?", (intro + "\n\n" if intro else "") + _("Er staan {0} indexen in de vorige map:\n{1}", len(old) + len(shut), previous), (("Verplaatsen", move),), cancel="Laten staan")

    def open_catalog(self):
        self.choose("Index openen", Gtk.FileChooserAction.OPEN, lambda p: (self.load_files([p]), self.check_online()),
                    patterns=(("Mr.index-catalogus", ("*.mrindex", "*.dcat")),), folder=self.settings.catalogs)

    def set_titles(self):
        d = self.current_disk() if not self.searching else None
        title = d.name if d else NAME
        self.title.set_text(clean(title) + (" 🔒" if (d.key if d else self.key) else ""))
        self.set_title(NAME if title == NAME else clean(title) + " - " + NAME)
        where = d.file if d else self.settings.catalogs if self.disks else ""
        home = os.path.expanduser("~")
        if where and core.inside(where, home):
            where = "~" + where[len(home):]
        text = _("Automatisch bewaard in: {0}", where) if where else ""
        if self.dirty:
            text = _("Nog niet bewaard: {0}", ", ".join(x.name for x in self.dirty))
        if self.locked:
            text += ("   |   " if text else "") + _("Vergrendeld: {0}", len(self.locked))
        self.subtitle.set_text(clean(text))
        self.subtitle.set_visible(bool(text))

    # ------------------------------------------------------------ meldingen

    def ask(self, title, text, buttons, danger=False, cancel="Annuleren", cancelled=None):
        m = Gtk.MessageDialog(transient_for=self, modal=True, text=_(title), secondary_text=clean(_(text)))
        m.add_button(_(cancel), Gtk.ResponseType.CANCEL)
        for k, (label, _x) in enumerate(buttons):
            b = m.add_button(_(label), k)
            if k == len(buttons) - 1:
                b.add_css_class("destructive-action" if danger else "suggested-action")

        def response(m, r):
            m.destroy()
            if r >= 0:
                buttons[r][1]()
            elif cancelled:
                cancelled()
        m.connect("response", response)
        m.present()

    def message(self, title, text=""):
        self.ask(title, text, (), cancel="Sluiten")

    def about(self):
        Gtk.AboutDialog(transient_for=self, modal=True, program_name=NAME, version=VERSION, logo_icon_name=APP_ID,
                        comments=_("Doorzoekbare catalogus van je schijven en USB-sticks"), license_type=Gtk.License.MIT_X11).present()

    # ------------------------------------------------------------ boom

    def _tree_children(self, item, *_a):
        d, i = item.disk, item.index
        if item.locked:
            return None
        store = Gio.ListStore.new(Item)
        if d is None:
            for x in self.disks:
                store.append(Item(x, 0))
            for p in sorted(self.locked, key=lambda p: stem(p).lower()):
                store.append(Item(None, 0, p))
            return store
        kids = [c for c in d.children(i) if d.has_children(c)]
        if not kids:
            return None
        kids.sort(key=lambda c: d.names[c].lower())
        store.splice(0, 0, [Item(d, c) for c in kids])
        return store

    def _tree_setup(self, _f, li):
        box = Gtk.Box(spacing=6)
        box.append(Gtk.Image())
        box.append(Gtk.Label(xalign=0, hexpand=True, ellipsize=Pango.EllipsizeMode.END))
        dot = Gtk.Label(label="<span foreground='#2e9e50'>●</span>", use_markup=True, tooltip_text=_("Nu aangesloten"))
        warn = Gtk.Label(label="<span foreground='#e07b00'>⚠</span>", use_markup=True)
        box.append(warn)
        box.append(dot)
        ex = Gtk.TreeExpander(child=box)
        li.set_child(ex)
        self._context(ex, li, self.tree_menu, self.tree_sel.set_selected)

    def _tree_bind(self, _f, li):
        row = li.get_item()
        ex, item = li.get_child(), row.get_item()
        ex.set_list_row(row)
        image, dot = ex.get_child().get_first_child(), ex.get_child().get_last_child()
        label = image.get_next_sibling()
        d, i = item.disk, item.index
        if item.locked:
            image.set_from_gicon(Gio.ThemedIcon.new_from_names(["changes-prevent-symbolic", "system-lock-screen-symbolic"]))
            dot.set_visible(False)
            dot.get_prev_sibling().set_visible(False)
            label.set_text(clean(stem(item.locked)))
        elif d is None:
            image.set_from_gicon(Gio.ThemedIcon.new_from_names(["drive-multidisk", "drive-harddisk"]))
            dot.set_visible(False)
            dot.get_prev_sibling().set_visible(False)
            label.set_text(_("Alle schijven"))
        else:
            image.set_from_gicon(icon_for(d, i))
            text = d.names[i] if i else d.name + ("  (%s)" % d.location if d.location else "")
            label.set_text(clean(text))
            dot.set_visible(i == 0 and d.serial in self.online)
            warn = dot.get_prev_sibling()
            warn.set_visible(i == 0 and d.error_count > 0)
            warn.set_tooltip_text(incomplete(d) if d.error_count else None)

    def _tree_activate(self, _v, pos):
        row = self.tree_model.get_item(pos)
        if row and row.get_item().locked:
            self.unlock(row.get_item().locked)
        elif row and row.is_expandable():
            row.set_expanded(not row.get_expanded())

    def current(self):
        row = self.tree_sel.get_selected_item()
        return row.get_item() if row else None

    def current_locked(self):
        c = self.current()
        return c.locked if c is not None else None

    def current_disk(self):
        c = self.current()
        if c is not None and c.disk is not None:
            return c.disk
        s = self.selected()
        return s[0] if s else None

    def _tree_selected(self, *_a):
        if not self.updating:
            self.clear_and_refill()

    def rebuild(self, select=None):
        self.updating = True
        self.disks.sort(key=lambda d: d.name.lower())
        self.roots.remove_all()
        self.roots.append(Item(None, 0))
        self.tree_model.get_item(0).set_expanded(True)
        self.tree_sel.set_selected(0)
        self.scope_disks = [None] + self.disks
        self.scope.set_model(Gtk.StringList.new([_("Alle schijven")] + [clean(d.name) for d in self.disks]))
        self.scope.set_selected(0)
        for w in (self.entry, self.type, self.size, self.scope):          # alles op slot: er valt niets te zoeken
            w.set_sensitive(bool(self.disks) or not self.locked)
        self.updating = False
        self.set_titles()
        if select:
            self.go_to(select, 0)
        else:
            self.clear_and_refill()

    def go_to(self, d, index, item=None):
        """Opent een map in de boom en selecteert daarin eventueel een item."""
        chain = []
        i = index
        while i > 0:
            chain.append(i)
            i = d.parents[i]
        chain.append(0)
        self.updating = True
        row = self.tree_model.get_item(0)
        for want in reversed(chain):
            row.set_expanded(True)
            k = 0
            while (child := row.get_child_row(k)) is not None:
                it = child.get_item()
                if it.disk is d and it.index == want:
                    break
                k += 1
            if child is None:
                break
            row = child
        pos = row.get_position()
        self.tree_sel.set_selected(pos)
        self.updating = False
        GLib.idle_add(lambda: self.tree.activate_action("list.scroll-to-item", GLib.Variant("u", pos)) and False)
        self.clear_and_refill()
        if item is not None:
            for k, r in enumerate(self.rows.rows):
                if r[1] == item:
                    GLib.idle_add(self.select_row, k)
                    break

    def go_up(self):
        c = self.current()
        if c is None or c.disk is None or self.searching:
            return
        if c.index:
            self.go_to(c.disk, c.disk.parents[c.index], c.index)
        else:
            self.tree_sel.set_selected(0)

    def check_online(self):
        def work():
            try:
                on = core.online()
            except OSError:
                return
            GLib.idle_add(done, on)

        def done(on):
            if on != self.online:
                self.online = on
                self.refresh_icons()
            return False
        threading.Thread(target=work, daemon=True).start()
        return False

    def refresh_icons(self):
        """Werkt de groene stippen bij zonder de boom dicht te klappen."""
        w = self.tree.get_first_child()
        while w:
            ex = w.get_first_child()
            row = ex.get_list_row() if isinstance(ex, Gtk.TreeExpander) else None
            if row and row.get_item().disk is not None:
                it = row.get_item()
                ex.get_child().get_last_child().set_visible(it.index == 0 and it.disk.serial in self.online)
            w = w.get_next_sibling()
        self.show_info()

    # ------------------------------------------------------------ lijst en zoeken

    def _cell_setup(self, _f, li, k):
        label = Gtk.Label(xalign=1 if k == 1 else 0, ellipsize=Pango.EllipsizeMode.MIDDLE if k == 3 else Pango.EllipsizeMode.END)
        w = label
        if k == 0:
            w = Gtk.Box(spacing=6)
            w.append(Gtk.Image())
            w.append(label)
        li.set_child(w)
        self._context(w, li, self.view_menu, self.sel.set_selected)

    def _cell_bind(self, _f, li, k):
        it, w = li.get_item(), li.get_child()
        d, i = it.disk, it.index
        if k == 0:
            w.get_first_child().set_from_gicon(icon_for(d, i))
            text, w = d.names[i] if i else d.name, w.get_last_child()
        elif k == 1:
            text = fmt_size(d.sizes[i])
        elif k == 2:
            text = fmt_date(d.ticks[i])
        elif k == 3:
            text = folder(d, i)
        else:
            text = d.name if i else d.label
        w.set_text(clean(text))
        w.set_tooltip_text(clean(text) if k in (0, 3) else None)

    # Welke kolom de gebruiker koos, is pas vanaf GTK 4.10 rechtstreeks op te vragen. Daarom sorteren we
    # zelf (sneller) en gebruiken we de sorteerders alleen om te weten welke kolom eerst aan bod komt.
    def _probe_sort(self, _a, _b, k):
        if self.probe is None:
            self.probe = k
        return 1

    def _sort_changed(self, sorter, *_a):
        self.probe = None
        r = sorter.compare(Item(None, 0), Item(None, 0))
        if self.probe is None:
            return
        self.sort = (self.probe, r == Gtk.Ordering.SMALLER)
        rows = self.rows.rows[:]
        sort_rows(rows, *self.sort)
        self.rows.set(rows)
        self.sel.set_selected(Gtk.INVALID_LIST_POSITION)

    def later(self, *_a):
        if self.updating:
            return
        if self.timer:
            GLib.source_remove(self.timer)

        def fire():
            self.timer = 0
            self.refill()
            return False
        self.timer = GLib.timeout_add(180, fire)

    def focus_search(self):
        self.entry.grab_focus()
        self.entry.select_region(0, -1)

    def clear_and_refill(self):
        self.updating = True
        self.entry.set_text("")
        for w in (self.type, self.size, self.scope):
            w.set_selected(0)
        self.updating = False
        self.refill()

    def refill(self):
        text, type_, size = self.entry.get_text(), self.type.get_selected(), SIZES[self.size.get_selected()][0]
        k = self.scope.get_selected()
        only = self.scope_disks[k] if k < len(self.scope_disks) else None
        self.generation += 1
        gen = self.generation
        self.searching = bool(text.strip() or type_ or size)
        self.lookup_action("clear").set_enabled(self.searching or only is not None)
        if not self.searching:
            c = self.current()
            if c is not None and c.locked:
                rows = []
            elif c is None or c.disk is None:
                rows = [(d, 0) for d in self.disks]
            else:
                rows = [(c.disk, i) for i in c.disk.children(c.index)]
            sort_rows(rows, *self.sort)
            self.show_rows(rows)
            return
        self.status.set_text(_("Zoeken…"))
        disks, order = list(self.disks), self.sort

        def work():
            rows = core.search(disks, text, type_, size, only, lambda: gen != self.generation)
            if rows is not None:
                sort_rows(rows, *order)
                GLib.idle_add(done, rows)

        def done(rows):
            if gen == self.generation:
                if order != self.sort:
                    sort_rows(rows, *self.sort)
                self.show_rows(rows)
            return False
        threading.Thread(target=work, daemon=True).start()

    def show_rows(self, rows):
        self.rows.set(rows)
        self.sel.set_selected(Gtk.INVALID_LIST_POSITION)
        if rows:
            self.view.get_vadjustment() and self.view.get_vadjustment().set_value(0)
        c = self.current()
        shut = bool(self.locked) and not self.searching and (not self.disks or c is not None and c.locked is not None)
        self.empty.set_text(_("Deze index is vergrendeld.\n\nKlik bovenaan op \"Ontgrendelen\" om de inhoud te zien en te zoeken." if shut and c is not None and c.locked else
                            "Je indexen zijn vergrendeld.\n\nKlik bovenaan op \"Ontgrendelen\" om de inhoud te zien en te zoeken." if shut else
                            "Nog geen schijven geïndexeerd.\n\nSluit een USB-stick of schijf aan en klik op \"Schijf toevoegen\"." if not self.disks
                            else "Niets gevonden." if self.searching else "Deze map is leeg."))
        self.stack.set_visible_child_name("list" if rows else "empty")
        self.show_info()

    def selected(self):
        k = self.sel.get_selected()
        return self.rows.rows[k] if k < len(self.rows.rows) else None

    def select_row(self, k):
        self.view.grab_focus()
        self.sel.set_selected(k)
        body = self.view.get_last_child()
        if isinstance(body, Gtk.ListView) or body is not None:
            body.activate_action("list.scroll-to-item", GLib.Variant("u", k))
        return False

    def show_info(self):
        self.set_titles()
        files, size = sum(d.file_count for d in self.disks), sum(d.sizes[0] for d in self.disks)
        self.info.set_text(_("{0} schijf, {1} bestanden, {2}" if len(self.disks) == 1 else "{0} schijven, {1} bestanden, {2}", len(self.disks), fmt_num(files), fmt_size(size)))
        s = self.selected()
        if s and (self.searching or s[1]):
            d = s[0]
            t = cat_path(*s) + ("   |   " + _("ligt in: {0}", d.location) if d.location else "")
            if d.serial in self.online:
                t += "   |   " + _("aangesloten op {0}", self.online[d.serial])
        elif self.searching:
            n = len(self.rows.rows)
            t = _("{0} resultaat" if n == 1 else "{0} resultaten", fmt_num(n))
        else:
            t = ""                          # over de schijf zelf staat alles in de balk bovenaan
        self.status.set_text(clean(t))
        self.scanbar.show_idle()

    # ------------------------------------------------------------ openen

    def activate_row(self, k):
        self.sel.set_selected(k)
        s = self.selected()
        if s and s[0].has_children(s[1]):
            self.go_to(*s)
        elif s:
            self.reveal(False)

    def goto_selected(self):
        s = self.selected()
        if s:
            self.go_to(s[0], max(0, s[0].parents[s[1]]), s[1] or None)

    def copy_path(self):
        s = self.selected()
        if s:
            self.get_clipboard().set_content(Gdk.ContentProvider.new_for_value(clean(cat_path(*s))))

    def reveal(self, launch):
        s = self.selected()
        if not s:
            return
        d, i = s
        while d.flags[i] & core.IN_ARCHIVE:       # in een zip: toon de zip zelf
            i = d.parents[i]
        root = core.live_root(d)
        if root is None:
            self.check_online()
            self.message(_("\"{0}\" is niet aangesloten.", clean(d.name)), (_("Bewaarplaats: {0}", d.location) + "\n\n" if d.location else "") + _("Pad: {0}", d.rel_path(i) or "/"))
            return
        path = os.path.join(root, d.rel_path(i)) if i else root
        if not os.path.lexists(path):
            self.message(NAME, _("Niet meer gevonden op de schijf:\n{0}\n\nWerk de index van deze schijf bij.", path))
            return
        uri = Gio.File.new_for_path(path).get_uri()
        if launch or i == 0:
            self._launch(uri)
            return

        def done(bus, res):
            try:
                bus.call_finish(res)
            except GLib.Error:                     # geen bestandsbeheer met deze functie: open dan de map
                self._launch(Gio.File.new_for_path(os.path.dirname(path)).get_uri())
        try:
            Gio.bus_get_sync(Gio.BusType.SESSION).call(
                "org.freedesktop.FileManager1", "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1", "ShowItems",
                GLib.Variant("(ass)", ([uri], "")), None, Gio.DBusCallFlags.NONE, 5000, None, done)
        except GLib.Error:
            self._launch(Gio.File.new_for_path(os.path.dirname(path)).get_uri())

    def _launch(self, uri):
        try:
            Gio.AppInfo.launch_default_for_uri(uri, self.get_display().get_app_launch_context())
        except GLib.Error as ex:
            self.message("Openen is mislukt", ex.message)

    # ------------------------------------------------------------ schijven beheren

    def add_disk(self):
        self.unlock_first(lambda: AddDialog(self).present())

    def add_chosen(self, file, default, path, name, location, options):
        if default:
            self.settings.catalogs = os.path.dirname(file)
            self.remember()
            self.save_settings()
            self.load_files(core.index_files(self.settings.catalogs))
        try:
            vol = core.volume_of(path)
        except OSError:
            vol = None
        old = None
        if vol and vol.serial:
            sub = os.path.relpath(os.path.realpath(path), vol.mount).removeprefix(".")
            old = next((d for d in self.disks if d.serial == vol.serial and d.sub_root == sub), None)
        if old:
            self.ask(NAME, _("Deze schijf staat al in de catalogus als \"{0}\".", old.name), (
                ("Apart toevoegen", lambda: self.run_scan(path, name, location, options, None, file)),
                ("Bijwerken", lambda: self.run_scan(path, name, location or old.location, options, old))))
        else:
            self.run_scan(path, name, location, options, None, file)

    def need_disk(self):
        d = self.current_disk()
        if d is None:
            self.message("Kies eerst links een schijf.")
        return d

    def rescan(self):
        d = self.need_disk()
        if d:
            root = core.live_root(d)
            if root is None:
                self.check_online()
                def locate():
                    self.choose(_("Waar staat \"{0}\" nu?", clean(d.name)), Gtk.FileChooserAction.SELECT_FOLDER,
                                lambda p: self.run_scan(p, d.name, d.location, d.options, d), patterns=())
                self.ask(_("\"{0}\" is niet aangesloten.", clean(d.name)), (_("Bewaarplaats: {0}", d.location) + "\n\n" if d.location else "")
                         + _("Is de schijf wel aangesloten, maar geformatteerd of gekopieerd naar een nieuwe? Wijs dan aan waar ze nu staat."),
                         (("Aanwijzen…", locate),), cancel="Sluiten")
            else:
                self.run_scan(root, d.name, d.location, d.options, d)

    def rescan_all(self):
        try:
            on = core.online()
        except OSError:
            on = {}
        todo = [(d, root) for d in self.disks for root in [core.live_root(d, on)] if root]
        if not todo:
            self.message("Geen enkele geïndexeerde schijf is nu aangesloten.")

        for d, root in todo:
            self.run_scan(root, d.name, d.location, d.options, d)

    def run_scan(self, path, name, location, options, replace, file=None):
        """replace: de schijf waarvan de index bijgewerkt wordt; anders komt er een nieuwe index in file. Loopt er al een, dan komt deze in de wachtrij."""
        if replace is not None and replace not in self.disks:
            return
        c = self.current()
        self.scanbar.add(SimpleNamespace(path=path, name=name, location=location, options=options, replace=replace, file=file,
                                         file_known=bool(file) and os.path.exists(file),       # bestaat al, en in het kiesvenster bevestigd
                                         before=replace and (replace.name, replace.location, replace.options),
                                         view=(c.disk, c.index) if c else (None, 0)))

    def scanned(self, job, disk, alone, then):
        """Een schijf is klaar: bewaar de index, en roep then(gehouden) op."""
        old = job.replace

        def store():
            if old is not None:
                now = (old.name, old.location, old.options)
                if now != job.before:            # eigenschappen gewijzigd tijdens het indexeren
                    disk.name, disk.location, disk.options = now
                    disk.names[0] = disk.name
                disk.file, disk.stamp, disk.key = old.file, old.stamp, old.key
                self.disks.remove(old)
            else:
                disk.file, disk.key = job.file, self.key
                if os.path.exists(disk.file):
                    if job.file_known:
                        disk.stamp = os.stat(disk.file).st_mtime_ns
                    else:                        # intussen door een andere schijf ingenomen
                        disk.file = core.free_path(os.path.dirname(disk.file), disk.name)
            self.disks.append(disk)
            self.save([disk])
            self.show_new(disk, old, job.view if alone else None)
            self.check_online()
            then(True)
        if old is not None and core.new_errors(old, disk):
            self.ask("Welke index wil je houden?", _("Bij het bijwerken van \"{0}\" kwamen er leesfouten bij. De nieuwe index is dus onvolledig."
                     "\n\nOude index: {1} bestanden, geïndexeerd op {2}\nNieuwe index: {3} bestanden, {4}", old.name, fmt_num(old.file_count),
                     fmt_date(old.scanned), fmt_num(disk.file_count), err_text(disk)),
                     (("Nieuwe index gebruiken", store),), True, "Oude index houden", lambda: then(False))
        else:
            store()

    def show_new(self, disk, old, view):
        """Toont de nieuwe index, tenzij de gebruiker intussen ergens anders mee bezig is."""
        c = self.current()
        at, index = (c.disk, c.index) if c else (None, 0)
        scope = self.scope_disks[self.scope.get_selected()] if self.scope.get_selected() < len(self.scope_disks) else None
        if self.searching or scope is not None:
            text, pos, kinds = self.entry.get_text(), self.entry.get_position(), (self.type.get_selected(), self.size.get_selected())
            self.rebuild()
            self.updating = True
            self.entry.set_text(text)
            self.entry.set_position(pos)
            self.type.set_selected(kinds[0])
            self.size.set_selected(kinds[1])
            scope = disk if scope is old else scope
            self.scope.set_selected(self.scope_disks.index(scope) if scope in self.scope_disks else 0)
            self.updating = False
            self.refill()
        elif (at, index) == view or at is not None and at is old:
            self.rebuild(disk)
        else:
            self.rebuild()
            if at is not None:
                self.go_to(at, index)

    def edit_disk(self):
        d = self.need_disk()
        if not d:
            return
        w = Form(self, "Eigenschappen", "OK")
        name, loc = w.entry("Naam", d.name), w.entry("Bewaarplaats", d.location, "optioneel, bv. doos 3 in de kelder")
        w.options("Bij het bijwerken", d.options)
        name.connect("changed", lambda *a: w.ok.set_sensitive(bool(name.get_text().strip())))

        def done():
            old, d.name = d.name, name.get_text().strip()
            d.names[0] = d.name
            d.location = loc.get_text().strip()
            d.options = w.get_options() | d.options & core.AS_ROOT
            if d.name != old and os.path.basename(d.file).startswith(core.safe_name(old)):      # bestandsnaam volgt de schijfnaam
                try:
                    core.move_disk(d, core.free_path(os.path.dirname(d.file), d.name, d.file))
                except OSError:
                    pass
            self.save([d])
            self.rebuild(d)
        w.done = done
        w.present()

    def delete_disk(self):
        d = self.need_disk()
        if d and self.scanbar.uses(d):
            self.message("Deze schijf wordt nu geïndexeerd.", "Stop het indexeren eerst.")
            return

        def go():
            try:
                if os.path.exists(d.file):
                    os.replace(d.file, d.file + ".bak")
            except OSError as ex:
                self.message("Opslaan is mislukt", "%s\n\n%s" % (d.file, ex.strerror))
                return
            self.disks.remove(d)
            self.remember()
            self.rebuild()
        if d:
            self.ask(_("\"{0}\" verwijderen uit Mr.index?", clean(d.name)), "Het indexbestand wordt niet meer geladen en krijgt de extensie .bak. Aan de bestanden op de schijf zelf verandert niets.", (("Verwijderen", go),), True)

    def show_errors(self, d=None):
        d = d or self.need_disk()
        if not d:
            return
        if not d.error_count:
            self.message("Geen leesfouten op deze schijf.")
            return
        more = "\n" + _("... en nog {0}", d.error_count - len(d.errors)) if d.error_count > len(d.errors) else ""
        t = Gtk.TextView(editable=False, monospace=True, left_margin=8, top_margin=8)
        t.get_buffer().set_text(clean("\n".join(d.errors) + more))
        Gtk.Window(title=_("Leesfouten") + " - " + clean(d.name), transient_for=self, modal=True, default_width=800, default_height=400, child=Gtk.ScrolledWindow(child=t)).present()

    def export(self):
        rows = self.rows.rows
        if not rows:
            self.message("De lijst is leeg.")
            return

        def safe(s):     # een naam die met = + - @ begint, mag in een rekenblad geen formule worden
            return clean("'" + s if s[:1] in ("=", "+", "-", "@") and s else s)

        def done(path):
            try:
                with open(path, "w", encoding="utf-8-sig", newline="") as f:
                    w = csv.writer(f, delimiter=";")
                    w.writerow([_(c) for c in ("Schijf", "Bewaarplaats", "Map", "Naam", "Grootte (bytes)", "Gewijzigd")])
                    for d, i in rows:
                        w.writerow((safe(d.name), safe(d.location), safe(folder(d, i) if i else ""), safe(d.names[i]), d.sizes[i], fmt_date(d.ticks[i])))
                self.status.set_text(_("{0} regels geëxporteerd naar {1}", fmt_num(len(rows)), clean(path)))
            except OSError as ex:
                self.message(NAME, _("Exporteren is mislukt:\n{0}", ex.strerror))
        self.choose("Lijst exporteren", Gtk.FileChooserAction.SAVE, done, _("lijst") + ".csv", (("CSV", "*.csv"),))


# ---------------------------------------------------------------- dialogen

class Form(Gtk.Window):
    def __init__(self, parent, title, ok):
        super().__init__(title=_(title), transient_for=parent, modal=True, default_width=480)
        self.parent, self.done, self.line = parent, None, 0
        bar = Gtk.HeaderBar(show_title_buttons=False)
        bar.pack_start(button("Annuleren", handler=self.close))
        self.ok = button(ok, handler=lambda: self.accept(), css="suggested-action")   # accept kan per venster vervangen worden
        bar.pack_end(self.ok)
        self.set_titlebar(bar)
        self.box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10, margin_top=12, margin_bottom=12, margin_start=12, margin_end=12)
        self.grid = Gtk.Grid(row_spacing=8, column_spacing=12)
        self.box.append(self.grid)
        self.set_child(self.box)
        self.set_default_widget(self.ok)
        keys = Gtk.EventControllerKey()
        keys.connect("key-pressed", lambda _c, key, *a: key == Gdk.KEY_Escape and (self.close() or True))
        self.add_controller(keys)

    def entry(self, label, text="", hint=""):
        e = Gtk.Entry(text=clean(text), placeholder_text=_(hint) if hint else "", hexpand=True, activates_default=True)
        self.grid.attach(Gtk.Label(label=_(label), xalign=0), 0, self.line, 1, 1)
        self.grid.attach(e, 1, self.line, 1, 1)
        self.line += 1
        return e

    def options(self, title, value):
        """Opties voor het indexeren, gedeeld door "toevoegen" en "eigenschappen"."""
        full = core.seven_zip() is not None
        self.archives = Gtk.CheckButton(active=bool(value & core.ARCHIVES), label=_("Archieven indexeren (zip, rar, 7z, tar, iso…)" if full
                                        else "Archieven indexeren (nu alleen zip; installeer 7-Zip voor rar, 7z…)"))
        self.on_password = Gtk.DropDown.new_from_strings([_("Wachtwoord vragen"), _("Archief overslaan")])
        self.on_error = Gtk.DropDown.new_from_strings([_("Overslaan en verdergaan"), _("Telkens vragen")])
        self.on_password.set_selected(1 if value & core.SKIP_PASSWORDS else 0)
        self.on_error.set_selected(1 if value & core.ASK_ERRORS else 0)
        self.archives.bind_property("active", self.on_password, "sensitive", GObject.BindingFlags.SYNC_CREATE)
        if title:
            head = Gtk.Label(label=_(title), xalign=0, margin_top=8)
            head.add_css_class("heading")
            self.grid.attach(head, 0, self.line, 2, 1)
            self.line += 1
        self.grid.attach(self.archives, 0, self.line, 2, 1)
        for k, (label, w) in enumerate((("Bij wachtwoord", self.on_password), ("Bij leesfouten", self.on_error)), 1):
            self.grid.attach(Gtk.Label(label=_(label), xalign=0), 0, self.line + k, 1, 1)
            self.grid.attach(w, 1, self.line + k, 1, 1)
        self.line += 3

    def get_options(self):
        return ((core.ARCHIVES if self.archives.get_active() else 0) | (core.SKIP_PASSWORDS if self.on_password.get_selected() == 1 else 0)
                | (core.ASK_ERRORS if self.on_error.get_selected() == 1 else 0))

    def accept(self):
        self.close()
        self.done()


class AddDialog(Form):
    def __init__(self, parent):
        super().__init__(parent, "Schijf toevoegen", "Indexeren")
        self.folder, self.auto = None, ""
        self.list = Gtk.ListBox(selection_mode=Gtk.SelectionMode.SINGLE)
        self.list.connect("row-selected", self.pick)
        none = Gtk.Label(label=_("Geen aangesloten schijven gevonden"), margin_top=24)
        self.list.set_placeholder(none)
        sw = Gtk.ScrolledWindow(child=self.list, has_frame=True, min_content_height=150, vexpand=True)
        self.box.prepend(button("Alleen een map kiezen…", handler=self.browse))
        hint = Gtk.Label(label=_("Staat je schijf er niet bij? Open ze dan eerst in Bestanden."), xalign=0, wrap=True)
        hint.add_css_class("dim-label")
        self.box.prepend(hint)
        self.box.prepend(sw)
        self.name = self.entry("Naam")
        self.loc = self.entry("Bewaarplaats", hint="optioneel, bv. doos 3 in de kelder")
        self.name.connect("changed", self.check)
        self.options("", core.ARCHIVES)
        self._target_rows()
        self.done = lambda: parent.add_chosen(self.target(), self.as_default.get_visible() and self.as_default.get_active(), self.list.get_selected_row().path, self.name.get_text().strip(), self.loc.get_text().strip(),
                                              self.get_options() | (core.AS_ROOT if self.root.get_visible() and self.root.get_active() else 0))
        self.handlers = [parent.monitor.connect(s, lambda *a: GLib.timeout_add(700, self.fill)) for s in ("mount-added", "mount-removed")]
        self.connect("close-request", self.closed)
        self.open = True
        self.check()
        self.fill()

    def _target_rows(self):
        self.root = Gtk.CheckButton(label=_("Als beheerder indexeren (vraagt je wachtwoord)"), tooltip_text=_("Zonder beheerdersrechten worden afgeschermde mappen overgeslagen."), visible=False)
        self.grid.attach(self.root, 0, self.line, 2, 1)
        # Waar wordt deze index bewaard?
        self.custom = None                 # zelf gekozen pad; anders volgt het de naam
        self.where = Gtk.Button(hexpand=True)
        self.where.connect("clicked", lambda *a: self.parent.choose_place("Index bewaren als", self.target(), self.chosen, parent=self))
        self.as_default = Gtk.CheckButton(label=_("Deze map voortaan standaard gebruiken"), visible=False)
        self.as_default.connect("toggled", self.show_target)
        self.where_hint = Gtk.Label(xalign=0, wrap=True, max_width_chars=50)
        self.where_hint.add_css_class("dim-label")
        self.grid.attach(Gtk.Label(label=_("Bewaren in"), xalign=0), 0, self.line + 1, 1, 1)
        self.grid.attach(self.where, 1, self.line + 1, 1, 1)
        self.grid.attach(self.as_default, 1, self.line + 2, 1, 1)
        self.grid.attach(self.where_hint, 1, self.line + 3, 1, 1)
        self.line += 4
        self.name.connect("changed", self.show_target)
        self.show_target()

    def target(self):
        return self.custom or core.free_path(self.parent.settings.catalogs, self.name.get_text())

    def chosen(self, path):
        self.custom = path
        self.as_default.set_visible(os.path.dirname(path) != self.parent.settings.catalogs)
        self.show_target()

    def show_target(self, *_a):
        path, home = self.target(), os.path.expanduser("~")
        self.where.set_label(clean("~" + path[len(home):] if core.inside(path, home) else path))
        self.where.get_child().set_ellipsize(Pango.EllipsizeMode.START)
        folder = os.path.dirname(path) if self.as_default.get_visible() and self.as_default.get_active() else self.parent.settings.catalogs
        self.where_hint.set_text(clean(_("Elke schijf krijgt een eigen indexbestand, standaard in {0}. Je kunt per schijf een andere plaats kiezen.", folder)))

    def closed(self, *_a):
        self.open = False
        for h in self.handlers:
            self.parent.monitor.disconnect(h)
        self.handlers = []
        return False

    def fill(self):
        def work():
            try:
                vols = core.volumes()
            except OSError:
                vols = []
            system = ("/boot", "/efi", "/snap", "/var/snap", "/usr", "/etc", "/recovery")
            vols = [v for v in vols if not v.mount.startswith(system)]
            vols.sort(key=lambda v: (not v.kind.startswith(("USB", "CD")), v.mount))
            GLib.idle_add(show, vols)

        def show(vols):
            if not self.open:
                return False
            row = self.list.get_selected_row()
            old = row.path if row else None
            while (c := self.list.get_row_at_index(0)) is not None:
                self.list.remove(c)
            if self.folder:
                self.add(self.folder, "", "Map", "", old)
            for v in vols:
                self.add(v.mount, v.label, v.kind, fmt_size(v.total) if v.total else "", old)
            return False
        threading.Thread(target=work, daemon=True).start()
        return False

    def add(self, path, label, kind, size, select=None):
        g = Gtk.Grid(column_spacing=12, margin_top=6, margin_bottom=6, margin_start=8, margin_end=8)
        g.attach(Gtk.Image(gicon=drive_icon(kind), icon_size=Gtk.IconSize.LARGE), 0, 0, 1, 2)
        g.attach(Gtk.Label(label=clean(label or os.path.basename(path.rstrip("/")) or _("Systeemschijf")), xalign=0, hexpand=True, ellipsize=Pango.EllipsizeMode.END), 1, 0, 1, 1)
        sub = Gtk.Label(label=clean(path), xalign=0, ellipsize=Pango.EllipsizeMode.MIDDLE)
        sub.add_css_class("dim-label")
        g.attach(sub, 1, 1, 1, 1)
        g.attach(Gtk.Label(label=_(kind), xalign=1), 2, 0, 1, 1)
        g.attach(Gtk.Label(label=size, xalign=1), 2, 1, 1, 1)
        row = Gtk.ListBoxRow(child=g)
        row.path, row.label = path, label or os.path.basename(path.rstrip("/")) or _("Systeemschijf")
        self.list.append(row)
        if path == select:
            self.list.select_row(row)

    def browse(self):
        c = Gtk.FileChooserNative(title=_("Welke map wil je indexeren?"), transient_for=self, action=Gtk.FileChooserAction.SELECT_FOLDER, modal=True)
        self._chooser = c

        def response(c, r):
            self._chooser = None
            if r == Gtk.ResponseType.ACCEPT and c.get_file() and c.get_file().get_path():
                self.folder = c.get_file().get_path()
                self.list.select_row(None)
                self.add(self.folder, "", "Map", "", self.folder)
                self.fill()
        c.connect("response", response)
        c.show()

    def pick(self, _l, row):
        # een zelf getypte naam blijft staan; een voorgestelde naam volgt de keuze
        if row and self.name.get_text() in ("", self.auto):
            taken = {d.name.lower() for d in self.parent.disks}
            base = n = clean(row.label)
            k = 2
            while n.lower() in taken:
                n = "%s %d" % (base, k)
                k += 1
            self.auto = n
            self.name.set_text(n)
        if row:
            self.root.set_visible(row.path == "/" and core.root_available())
            self.root.set_active(row.path == "/")
        self.check()

    def check(self, *_a):
        self.ok.set_sensitive(self.list.get_selected_row() is not None and bool(self.name.get_text().strip()))


def clock(seconds):
    s = int(seconds)
    return "%d:%02d:%02d" % (s // 3600, s // 60 % 60, s % 60) if s >= 3600 else "%d:%02d" % (s // 60, s % 60)


class ScanBar(Gtk.Revealer):
    """Balk bovenaan het venster: info over de gekozen schijf met een knop om ze bij te werken, voortgang met pauze en stop, en het resultaat."""
    CSS = b"""
    .scanbar { padding: 8px 12px; }
    .scanbar.run { background: alpha(#3584e4, .15); }
    .scanbar.done { background: alpha(#2e9e50, .25); }
    .scanbar.warn { background: alpha(#e07b00, .25); }
    .scanbar.fail { background: alpha(#d03030, .25); }
    .scanbar.idle { background: alpha(currentColor, .1); }
    .scanbar.info { background: alpha(currentColor, .05); }
    .scanbar .what { font-weight: bold; }
    """

    def __init__(self, window):
        super().__init__(reveal_child=False)
        css = Gtk.CssProvider()
        css.load_from_data(self.CSS)
        Gtk.StyleContext.add_provider_for_display(window.get_display(), css, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
        self.window, self.jobs, self.job, self.scanner, self.results = window, [], None, None, []
        self.paused = self.sticky = False
        self.at = None
        self.what = Gtk.Label(xalign=0, ellipsize=Pango.EllipsizeMode.END)
        self.what.add_css_class("what")
        self.detail = Gtk.Label(xalign=0, ellipsize=Pango.EllipsizeMode.END)
        self.bar = Gtk.ProgressBar(margin_top=4)
        texts = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, hexpand=True, valign=Gtk.Align.CENTER, spacing=2)
        for w in (self.what, self.detail, self.bar):
            texts.append(w)
        self.play_icon, self.play_label = Gtk.Image(), Gtk.Label()
        inside = Gtk.Box(spacing=6)
        inside.append(self.play_icon)
        inside.append(self.play_label)
        self.pause_button = Gtk.Button(valign=Gtk.Align.CENTER, child=inside)
        self.pause_button.connect("clicked", lambda *a: self.toggle())
        self.stop_button = Gtk.Button(icon_name="media-playback-stop-symbolic", tooltip_text=_("Stoppen"), valign=Gtk.Align.CENTER)
        self.stop_button.connect("clicked", lambda *a: self.stop())
        self.look = Gtk.Button(valign=Gtk.Align.CENTER)
        self.look.connect("clicked", lambda *a: self.look_at())
        self.close_button = Gtk.Button(icon_name="window-close-symbolic", tooltip_text=_("Sluiten"), valign=Gtk.Align.CENTER, has_frame=False)
        self.close_button.connect("clicked", lambda *a: self.dismiss())
        self.box = Gtk.Box(spacing=8)
        self.box.add_css_class("scanbar")
        for w in (texts, self.look, self.pause_button, self.stop_button, self.close_button):
            self.box.append(w)
        self.set_child(self.box)

    @property
    def busy(self):
        return self.job is not None

    def uses(self, disk):
        return any(j.replace is disk for j in self.jobs + [self.job] if j)

    def add(self, job):
        if any(j.path == job.path and j.replace is job.replace for j in self.jobs + [self.job] if j):
            return
        self.jobs.append(job)
        if not self.busy:
            self.results = []
            self.next()

    def style(self, name):
        for c in ("run", "done", "warn", "fail", "idle", "info"):
            self.box.remove_css_class(c)
        self.box.add_css_class(name)
        running = name == "run"
        self.bar.set_opacity(1 if running else 0)          # blijft plaats innemen, zodat het venster niet verspringt
        self.stop_button.set_sensitive(running)
        self.close_button.set_visible(name not in ("run", "info"))
        self.set_reveal_child(True)

    def play(self, icon, label, tip):
        self.play_icon.set_from_icon_name("media-playback-%s-symbolic" % icon)
        self.play_label.set_text(_(label))
        self.pause_button.set_tooltip_text(tip)

    def dismiss(self):
        self.sticky = False
        self.show_idle()

    def show_idle(self):
        """Niets bezig: toon de gekozen schijf. Een resultaat blijft staan tot je het sluit of een andere schijf kiest."""
        w = self.window
        if self.busy:
            return
        d = w.current_disk()
        if d:
            self.play("start", "Bijwerken", _("Index bijwerken") + ": " + clean(d.name))
        elif w.current_locked():
            self.play("start", "Bijwerken", _("Ontgrendel deze index eerst."))
        else:
            self.play("start", "Alles bijwerken", _("Alle aangesloten schijven bijwerken"))
        shut = w.current_locked()
        self.pause_button.set_sensitive(bool(w.disks) and not shut)
        self.stop_button.set_tooltip_text(_("Stoppen"))
        if self.sticky and not shut and (w.searching or d is self.at):
            t = self.target                  # "Naar schijf" heeft geen zin als je er al bent
            self.look.set_visible(t is not None and (t.error_count > 0 or w.searching or d is not t))
            return
        self.sticky = False
        if not w.disks and not w.locked:
            self.set_reveal_child(False)
            return
        if shut or w.locked and not d:
            self.target = None
            self.look.set_label(_("Ontgrendelen"))
        self.look.set_visible(bool(d and d.error_count or shut or w.locked and not d))
        self.target = d
        if shut:
            t = [_("vergrendeld"), shut]
            self.what.set_text(clean(stem(shut)))
        elif d:
            root = core.live_root(d, w.online)
            t = [_("aangesloten op {0}", root) if root else _("niet aangesloten"), _("geïndexeerd op {0}", fmt_date(d.scanned)),
                 _("{0} bestanden in {1} mappen, {2}", fmt_num(d.file_count), fmt_num(d.dir_count), fmt_size(d.sizes[0]))]
            if d.total:
                t.append(_("{0} vrij van {1}", fmt_size(d.free), fmt_size(d.total)) + (" (%s)" % d.filesystem if d.filesystem else ""))
            if d.error_count:
                t.insert(0, incomplete(d))
                self.look.set_label(_("Leesfouten"))
            self.what.set_text(clean(d.name + ("  (%s)" % d.location if d.location else "")))
        else:
            here = sum(core.live_root(x, w.online) is not None for x in w.disks)
            bad = sum(x.error_count > 0 for x in w.disks)
            t = [_("{0} van {1} schijven aangesloten", here, len(w.disks)), _("{0} bestanden, {1}", fmt_num(sum(x.file_count for x in w.disks)), fmt_size(sum(x.sizes[0] for x in w.disks)))]
            if bad:
                t.append(_("{0} onvolledig", bad))
            if w.locked:
                t = (t if w.disks else []) + [_("{0} vergrendeld", len(w.locked))]
            self.what.set_text(_("Alle schijven"))
        self.detail.set_text(clean("   |   ".join(t)))
        self.detail.set_tooltip_text(self.detail.get_text())
        self.style("info")

    def next(self):
        if not self.jobs:
            self.updated = self.job.replace is not None
            self.job = self.scanner = None
            self.finish()
            return
        job = self.job = self.jobs.pop(0)
        s = self.scanner = core.RootScanner() if job.options & core.AS_ROOT and core.root_available() else core.Scanner()
        s.on_password = lambda *a: self.wait_for(self.ask_password, *a)
        s.on_error = lambda *a: self.wait_for(self.ask_error, *a)
        job.result, job.error, job.finished, job.changes = None, None, False, None
        job.total = len(job.replace.names) if job.replace else 0
        self.spent, self.since = 0, time.monotonic()
        self.show_pause(False)
        self.detail.set_tooltip_text(None)
        self.pause_button.set_sensitive(True)
        self.stop_button.set_sensitive(True)
        self.look.set_visible(False)
        self.style("run")

        def work():
            try:
                job.result = s.scan(job.path, job.name, job.location, job.options)
                if job.result and job.replace:
                    job.changes = core.changes(job.replace, job.result)
            except core.DiskGone as ex:
                job.error = str(ex)
            except OSError as ex:
                job.error = "%s: %s" % (job.path, ex.strerror or ex)
            except Exception as ex:
                job.error = str(ex) or repr(ex)
            job.finished = True
        threading.Thread(target=work, daemon=True).start()
        try:
            vol = core.volume_of(job.path)
            job.used = vol.total - vol.free if vol and os.path.realpath(job.path) == vol.mount else 0
        except OSError:
            job.used = 0
        self.tick(job)
        GLib.timeout_add(100, self.tick, job)

    def elapsed(self):
        return self.spent + (0 if self.paused else time.monotonic() - self.since)

    def show_pause(self, on):
        self.paused = on
        update = self.job.replace is not None
        self.play("start" if on else "pause", "Verder" if on else "Pauze", _(("Verder met bijwerken" if update else "Verder met indexeren") if on else ("Bijwerken pauzeren" if update else "Indexeren pauzeren")))
        self.stop_button.set_tooltip_text(_("Bijwerken stoppen" if update else "Indexeren stoppen"))

    def toggle(self):
        if not self.busy:
            self.window.rescan() if self.window.current_disk() else self.window.rescan_all()
            return
        if self.paused:
            self.since = time.monotonic()
        else:
            self.spent = self.elapsed()
        self.show_pause(not self.paused)
        self.scanner.pause(self.paused)

    def stop(self):
        """Stopt ook wat nog in de wachtrij staat."""
        self.jobs = []
        if self.busy:
            self.stop_button.set_sensitive(False)
            self.scanner.stop()

    def fraction(self, job):
        """Schatting: bij bijwerken tegenover de vorige keer, anders tegenover de gebruikte ruimte. None als er niets te schatten valt."""
        if job.total > 1:
            return min(self.scanner.count / job.total, .99)
        return min(self.scanner.bytes / job.used, .99) if job.used > 0 else None

    def tick(self, job):
        w = self.window
        if self.job is not job or not w.get_application():        # venster gesloten
            return False
        if job.finished:
            # Nooit iets vervangen terwijl er een venster over een schijf openstaat.
            if any(t.get_visible() and t.get_modal() and t.get_transient_for() is w for t in Gtk.Window.list_toplevels()):
                return True
            self.ended(job)
            return False
        part = self.fraction(job)
        if part is not None:
            self.bar.set_fraction(part)
        elif not self.paused:
            self.bar.pulse()
        name = clean(job.name) + ("" if part is None else "  -  %d%%" % (part * 100))
        self.what.set_text(_(("Bijwerken gepauzeerd: {0}" if self.paused else "Bijwerken: {0}") if job.replace else ("Indexeren gepauzeerd: {0}" if self.paused else "Indexeren: {0}"), name) + ("   (" + _("nog {0} in de wachtrij", len(self.jobs)) + ")" if self.jobs else ""))
        s, spent = self.scanner, self.elapsed()
        t = [_("{0} items gevonden", fmt_num(s.count)), fmt_size(s.bytes), clock(spent)]
        if spent >= 2:
            t.append(_("{0} per seconde", fmt_num(int(s.count / spent))))
            if part and part >= .03 and spent >= 4:
                t.append(_("nog ongeveer {0}", clock(spent * (1 - part) / part)))
        if s.errors:
            t.append(_("{0} leesfout" if s.errors == 1 else "{0} leesfouten", fmt_num(s.errors)))
        self.detail.set_text(clean("   |   ".join(t + [s.current])))
        return True

    def ended(self, job):
        took = clock(self.elapsed()) if self.elapsed() >= 1 else _("minder dan 1 seconde")

        def then(kept):
            d = job.result
            if not kept:
                self.results.append(("done", job.name, _("Oude index gehouden"), job.replace))
            else:
                t = [_("{0} bestanden geïndexeerd in {1}", fmt_num(d.file_count), took), _("{0} mappen", fmt_num(d.dir_count)), fmt_size(d.sizes[0])]
                if job.changes:
                    t.insert(0, _("{0} nieuw, {1} verdwenen, {2} gewijzigd", *map(fmt_num, job.changes)) if any(job.changes) else _("geen wijzigingen"))
                if d.error_count:
                    t.insert(0, incomplete(d))
                self.results.append(("warn" if d.error_count else "done", d.name, "   |   ".join(t), d))
            self.next()
        if job.error:
            self.results.append(("fail", job.name, job.error, None))
            self.next()
        elif job.result is None:
            self.results.append(("fail", job.name, None, None))
            self.next()
        else:
            self.window.scanned(job, job.result, not self.jobs and not self.results, then)

    def finish(self):
        update = self.updated
        kinds = [r[0] for r in self.results]
        kind = next(k for k in ("fail", "warn", "done") if k in kinds)
        stopped = any(k == "fail" and text is None for k, _n, text, _d in self.results)
        if len(self.results) == 1:
            _k, name, text, disk = self.results[0]
            title = "Gestopt: {0}" if stopped else {"fail": "Mislukt: {0}", "warn": "Bijgewerkt, maar onvolledig: {0}" if update else "Klaar, maar onvolledig: {0}",
                                                          "done": "Bijgewerkt: {0}" if update and text != _("Oude index gehouden") else "Klaar: {0}"}[kind]
            self.what.set_text(clean(_(title, name)))
            self.detail.set_text(clean(text or _("Er is niets bewaard. Een bestaande index blijft zoals hij was.")))
            self.target = disk
        else:
            good = sum(k != "fail" for k in kinds)
            self.what.set_text(_("Klaar: {0} van {1} schijven geïndexeerd", good, len(kinds)))
            self.detail.set_text(clean("   |   ".join("%s: %s" % (n, text or _("gestopt")) for k, n, text, _d in self.results if k != "done") or ", ".join(r[1] for r in self.results)))
            self.target = None
        self.look.set_label(_("Leesfouten" if self.target and self.target.error_count else "Naar schijf"))
        self.style("idle" if stopped and len(kinds) == 1 else kind)
        w = self.window
        self.detail.set_tooltip_text(self.detail.get_text())          # op een smal venster past niet alles
        self.sticky, self.at = True, w.current_disk()
        self.show_idle()                     # zet de knop klaar; het resultaat blijft staan
        if not w.is_active() and not stopped:
            n = Gio.Notification.new(self.what.get_text())
            n.set_body(self.detail.get_text())
            w.get_application().send_notification("scan", n)

    def look_at(self):
        d = self.target
        if d is None and self.window.locked:
            self.window.unlock(self.window.current_locked())
        elif d in self.window.disks:
            if d.error_count:
                self.window.show_errors(d)
            else:
                self.at = d                  # het resultaat blijft staan
                self.window.go_to(d, 0)

    def wait_for(self, ask, *args):
        """Vanuit de indexeerthread: stel de vraag in het venster en wacht op het antwoord."""
        q = queue.Queue()
        GLib.idle_add(lambda: ask(q.put, *args) and False)
        return q.get()

    def question(self, title, text, buttons, answer, default):
        m = Gtk.MessageDialog(transient_for=self.window, modal=True, text=_(title), secondary_text=clean(text))
        for k, (label, _x) in enumerate(buttons):
            m.add_button(_(label), k)

        def response(m, r):
            value = buttons[r][1] if r >= 0 else default
            value = value() if callable(value) else value
            m.destroy()
            answer(value)
        m.connect("response", response)
        return m

    def ask_password(self, answer, path, wrong):
        entry = Gtk.PasswordEntry(show_peek_icon=True, activates_default=True, margin_start=18, margin_end=18, margin_bottom=12)
        m = self.question("Dat wachtwoord klopt niet." if wrong else "Archief met wachtwoord", path, (
            ("Alle overslaan", core.SKIP_ALL), ("Overslaan", None), ("OK", entry.get_text)), answer, None)
        m.get_content_area().append(entry)
        m.set_default_response(2)
        m.set_response_sensitive(2, False)
        m.get_widget_for_response(2).add_css_class("suggested-action")
        entry.connect("changed", lambda *a: m.set_response_sensitive(2, bool(entry.get_text())))
        m.present()
        entry.grab_focus()

    def ask_error(self, answer, path, text):
        m = self.question("Leesfout", "%s\n\n%s" % (text, path), (
            ("Stoppen", "stop"), ("Opnieuw proberen", "retry"), ("Alle overslaan", "skip_all"), ("Overslaan", "skip")), answer, "skip")
        m.set_default_response(3)
        m.present()
        m.get_widget_for_response(3).grab_focus()


class Splash(Gtk.Window):
    def __init__(self, app, then):
        super().__init__(application=app, title=NAME, icon_name=APP_ID, decorated=False, resizable=False)
        image = Gtk.Picture.new_for_filename(next(p for p in (os.path.join(APP_FOLDER, "splash.jpg"), os.path.join(APP_FOLDER, "..", "shared", "splash.jpg")) if os.path.exists(p)))
        # Ongeveer een derde van het scherm breed, maar nooit reusachtig.
        monitor = Gdk.Display.get_default().get_monitors().get_item(0)
        width = max(360, min(640, monitor.get_geometry().width * 35 // 100)) if monitor else 560
        image.set_can_shrink(True)
        picture, image = image.get_paintable(), Gtk.ScrolledWindow(child=image, hscrollbar_policy=Gtk.PolicyType.EXTERNAL, vscrollbar_policy=Gtk.PolicyType.EXTERNAL)
        image.set_size_request(width, round(width / picture.get_intrinsic_aspect_ratio()))
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        box.append(image)
        box.append(Gtk.Label(label=_("Doorzoekbare catalogus van je schijven en USB-sticks") + "   |   " + VERSION, margin_top=8, margin_bottom=10))
        self.set_child(box)
        self.then = then
        click = Gtk.GestureClick()
        click.connect("pressed", lambda *a: self.go())
        self.add_controller(click)
        keys = Gtk.EventControllerKey()
        keys.connect("key-pressed", lambda *a: self.go() or True)
        self.add_controller(keys)
        self.present()
        GLib.timeout_add(2000, self.go)

    def go(self):
        then, self.then = self.then, None
        if then:
            then()
            self.destroy()
        return False


class App(Gtk.Application):
    def __init__(self):
        super().__init__(application_id=APP_ID, flags=Gio.ApplicationFlags.HANDLES_OPEN)

    def do_activate(self):
        w = self.get_active_window()
        w.present() if w else self.launch([None])

    def do_open(self, files, *_a):
        paths = [f.get_path() for f in files]
        w = next((w for w in self.get_windows() if isinstance(w, Window)), None)
        if w:
            w.load_files(paths)
            w.present()
        else:
            self.launch(paths)

    def launch(self, paths):
        def go():
            w = Window(self, paths[0])
            if paths[1:]:
                GLib.idle_add(lambda: w.load_files(paths[1:]) and False)
        first = not self.get_windows()
        settings = Settings()
        if first:
            settings.apply_language()
            settings.apply_theme()
        if first and settings.splash != "0":
            Splash(self, go)
        else:
            go()


def main():
    old = os.path.join(GLib.get_user_config_dir(), "schijfkast")      # naam tot en met versie 1.3
    if os.path.isdir(old) and not os.path.exists(CONFIG):
        try:
            os.rename(old, CONFIG)
        except OSError:
            pass
    GLib.set_prgname(APP_ID)
    GLib.set_application_name(NAME)
    return App().run(sys.argv)
