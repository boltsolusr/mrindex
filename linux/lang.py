"""Vertalingen. De Nederlandse tekst is de sleutel; shared/strings.tsv geldt voor Linux en Windows samen."""
import os
import re

LANGUAGES = {"nl": "Nederlands", "en": "English", "fr": "Français"}
code = "nl"
_table = {}
missing = set()          # voor de tests: teksten waarvoor geen vertaling gevonden is


def _file():
    here = os.path.dirname(os.path.realpath(__file__))
    for p in (os.path.join(here, "strings.tsv"), os.path.join(here, "..", "shared", "strings.tsv")):
        if os.path.exists(p):
            return p


def system_language(names):
    """names: voorkeurstalen van het systeem, bv. ["nl_BE.UTF-8", "nl", "C"]"""
    for n in names:
        if n[:2] in LANGUAGES:
            return n[:2]
    return "en"


def set_language(new):
    global code
    code = new
    _table.clear()
    with open(_file(), encoding="utf-8") as f:
        column = next(f).rstrip("\n").split("\t").index(new)
        for line in f:
            row = [c.replace("\\n", "\n") for c in line.rstrip("\n").split("\t")]
            _table[row[0]] = row[column]


def _part(s):
    if s in _table:
        return _table[s]
    if s.endswith(":") and s[:-1] in _table:
        return _table[s[:-1]] + ("\u00a0:" if code == "fr" else ":")
    # In een samengestelde tekst begint een alinea soms bij {1} of {2}; in de tabel altijd bij {0}.
    used = list(dict.fromkeys(re.findall(r"\{(\d)\}", s)))
    key = re.sub(r"\{(\d)\}", lambda m: "{%d}" % used.index(m[1]), s)
    if key in _table:
        return re.sub(r"\{(\d)\}", lambda m: "{%s}" % used[int(m[1])], _table[key])
    missing.add(s)
    return s


def _(text, *args):
    """Vertaalt per alinea en vult daarna {0}, {1}... in."""
    s = "\n\n".join(_part(p) for p in text.replace("…", "...").split("\n\n")).replace("...", "…")
    return re.sub(r"\{(\d)\}", lambda m: str(args[int(m[1])]) if int(m[1]) < len(args) else m[0], s) if args else s
