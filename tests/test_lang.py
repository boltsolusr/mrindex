"""Elke tekst in de vensters moet in shared/strings.tsv staan, met dezelfde {0}, {1}... in elke taal."""
import ast, os, re, sys, unittest
ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
sys.path.insert(0, os.path.join(ROOT, "linux"))
import lang


def rows():
    with open(os.path.join(ROOT, "shared", "strings.tsv"), encoding="utf-8") as f:
        return [line.rstrip("\n").split("\t") for line in f]


def python_texts(name):
    """Alle vaste teksten in aanroepen van _(...), en in de hulpfuncties die zelf vertalen."""
    sinks = {"_", "message", "ask", "button", "Form", "entry", "options", "choose", "question", "row", "password_changed", "choose_place"}
    with open(os.path.join(ROOT, "linux", name), encoding="utf-8") as f:
        tree = ast.parse(f.read())
    for call in ast.walk(tree):
        if isinstance(call, ast.Call) and (getattr(call.func, "id", None) or getattr(call.func, "attr", None)) in sinks:
            for arg in call.args:
                for n in ast.walk(arg):
                    if isinstance(n, ast.Constant) and isinstance(n.value, str):
                        yield n.value


def csharp_texts(name):
    with open(os.path.join(ROOT, "windows", "src", name), encoding="utf-8-sig") as f:
        for line in f:
            if re.search(r"Lang\.T\(|Warn\(|Info\(|Ask\(|Item\(m|Line\(|Answers\(|base\(", line):
                for m in re.finditer(r'"((?:[^"\\]|\\.)*)"', line):
                    yield m[1].replace("\\n", "\n").replace('\\"', '"')


# geen vertaalbare tekst: technische namen, en stukken die door het programma samengevoegd worden
IGNORE = re.compile(r"^ \(Language\)$|^--add $|^ - Mr\.index$|^[^A-Za-z]*$|^(DKEY|CSV|Mr\.index-|%s(%s)?|l -slt .*|  \\u25B[2C]|\\r\n|Groen schijficoon.*)$|^(win\.|\*?\.|suggested|destructive|catalogs|keys|csv|dcat|mrindex|Mr\.index( - )?$|X8$|7z|zip|\"\{0\}\"|\{\d\}$)|\|\*\.|^[a-z_.-]+$")


class LangTest(unittest.TestCase):
    def test_table(self):
        head, *body = rows()
        self.assertEqual(head, ["nl", "en", "fr"])
        for r in body:
            self.assertEqual(len(r), 3, r)
            self.assertTrue(all(r), r)
            for x in r[1:]:
                self.assertEqual(sorted(re.findall(r"\{\d\}", x)), sorted(re.findall(r"\{\d\}", r[0])), r)

    def test_complete(self):
        known = {r[0].replace("\\n", "\n") for r in rows()}
        todo = set()
        for f, texts in (("ui.py", python_texts), ("core.py", python_texts), ("Ui.cs", csharp_texts), ("Core.cs", csharp_texts)):
            for t in texts(f):
                for p in t.replace("…", "...").split("\n\n"):
                    p = p.replace("&", "")
                    used = list(dict.fromkeys(re.findall(r"\{(\d)\}", p)))
                    p = re.sub(r"\{(\d)\}", lambda m: "{%d}" % used.index(m[1]), p)
                    if p.strip() and p not in known and p.rstrip(":") not in known and not IGNORE.search(p):
                        todo.add((f, p))
        self.assertEqual(sorted(todo), [])

    def test_translate(self):
        self.addCleanup(lang.set_language, "nl")
        lang.set_language("fr")
        self.assertEqual(lang._("Naam:"), "Nom\u00a0:")
        self.assertEqual(lang._('"{0}" is niet aangesloten.\n\nPad: {1}', "{1}", "x"), "« {1} » n'est pas connecté.\n\nChemin : x")
        self.assertEqual(lang._("Openen…"), "Ouvrir…")
        self.assertEqual(lang.system_language(["fr_BE.UTF-8", "C"]), "fr")
        self.assertEqual(lang.system_language(["de_DE.UTF-8", "C"]), "en")


if __name__ == "__main__":
    unittest.main()
