// Mr.index - vertalingen. De Nederlandse tekst is de sleutel; shared/strings.tsv geldt voor Windows en Linux samen.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace MrIndex
{
    public static class Lang
    {
        public static readonly string[] Codes = { "nl", "en", "fr" };
        public static readonly string[] Names = { "Nederlands", "English", "Français" };
        public static string Code = "nl";
        static readonly Dictionary<string, string> table = new Dictionary<string, string>();

        public static string SystemLanguage()
        {
            string c = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return Array.IndexOf(Codes, c) >= 0 ? c : "en";
        }

        /// code: "nl", "en", "fr", of leeg voor de taal van het systeem.
        public static void Set(string code)
        {
            Code = Array.IndexOf(Codes, code) >= 0 ? code : SystemLanguage();
            table.Clear();
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("strings.tsv"))
            {
                if (s == null) return;
                using (var r = new StreamReader(s))
                {
                    int col = Array.IndexOf(r.ReadLine().Split('\t'), Code);
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        string[] c = line.Split('\t');
                        table[c[0].Replace("\\n", "\n")] = c[col].Replace("\\n", "\n");
                    }
                }
            }
        }

        static string Part(string s)
        {
            string t;
            if (table.TryGetValue(s, out t)) return t;
            if (s.EndsWith(":") && table.TryGetValue(s.Substring(0, s.Length - 1), out t)) return t + (Code == "fr" ? "\u00a0:" : ":");
            // Menu's: in het Nederlands staat de sneltoets (&) op zijn eigen plaats, in de andere talen vooraan.
            int amp = s.IndexOf('&');
            if (amp >= 0 && table.TryGetValue(s.Remove(amp, 1), out t)) return Code == "nl" ? s : "&" + t;
            // In een samengestelde tekst begint een alinea soms bij {1} of {2}; in de tabel altijd bij {0}.
            var used = new List<string>();
            string key = Regex.Replace(s, @"\{(\d)\}", delegate(Match m) { if (!used.Contains(m.Value)) used.Add(m.Value); return "{" + used.IndexOf(m.Value) + "}"; });
            if (used.Count > 0 && table.TryGetValue(key, out t)) return Regex.Replace(t, @"\{(\d)\}", delegate(Match m) { return used[m.Groups[1].Value[0] - '0']; });
            return s;
        }

        /// Vertaalt per alinea en vult daarna {0}, {1}... in.
        public static string T(string text, params object[] args)
        {
            string[] p = text.Split(new[] { "\n\n" }, StringSplitOptions.None);
            for (int i = 0; i < p.Length; i++) p[i] = Part(p[i]);
            string s = string.Join("\n\n", p);
            if (args.Length == 0) return s;
            return Regex.Replace(s, @"\{(\d)\}", delegate(Match m) { int k = m.Groups[1].Value[0] - '0'; return k < args.Length ? Convert.ToString(args[k]) : m.Value; });
        }
    }
}
