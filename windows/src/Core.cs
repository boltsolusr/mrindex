// Mr.index - kern: gegevensmodel, catalogusbestand, indexeren en zoeken.
// Bewust C# 5, zodat de compiler die in Windows zelf zit dit kan bouwen (zie bouw.bat).
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace MrIndex
{
    [Flags]
    public enum EntryFlags : byte { None = 0, Dir = 1, Archive = 2, InArchive = 4, Hidden = 8 }

    /// Opties per schijf. Versie 1.0 bewaarde hier enkel "zip ja/nee" (0 of 1); dat blijft dus geldig.
    [Flags]
    public enum ScanOptions : byte { None = 0, Archives = 1, SkipPasswords = 2, AskErrors = 4, AsRoot = 8 }   // AsRoot: enkel op Linux

    public struct Entry
    {
        public string Name;
        public long Size;      // bestand: grootte; map: totaal van alles eronder
        public long Ticks;     // laatst gewijzigd, UTC (0 = onbekend)
        public int Parent;     // altijd kleiner dan de eigen index; -1 voor de root
        public EntryFlags Flags;
        public bool IsDir { get { return (Flags & EntryFlags.Dir) != 0; } }
        public bool IsArchive { get { return (Flags & EntryFlags.Archive) != 0; } }
        public bool InArchive { get { return (Flags & EntryFlags.InArchive) != 0; } }
        public bool HasChildren { get { return (Flags & (EntryFlags.Dir | EntryFlags.Archive)) != 0; } }
    }

    public class Disk
    {
        public string Name = "", Location = "", Label = "", FileSystem = "", Kind = "";
        public string RootPath = "";   // zoals gescand, bv. "E:\" of "E:\Foto's"
        public uint Serial;            // volumeserienummer, 0 = onbekend
        public long Total, Free, ScannedTicks;
        public ScanOptions Options = ScanOptions.Archives;
        public int ErrorCount;
        public List<string> Errors = new List<string>();
        public Entry[] Entries = new Entry[0];
        public int FileCount, DirCount;
        int[] first, next;

        /// { nieuw, verdwenen, gewijzigd }: aantal bestanden tegenover een oudere index, zonder de inhoud van archieven.
        public int[] Changes(Disk old)
        {
            Dictionary<string, int> a = old.Files(), b = Files();
            int added = 0, gone = 0, changed = 0, i;
            foreach (string p in b.Keys) if (!a.ContainsKey(p)) added++;
            foreach (KeyValuePair<string, int> x in a)
            {
                if (!b.TryGetValue(x.Key, out i)) { gone++; continue; }
                Entry e = old.Entries[x.Value], f = Entries[i];
                // FAT bewaart plaatselijke tijd op 2 seconden na: hele uren verschil komt van zomertijd of het andere systeem
                long t = e.Ticks > 0 && f.Ticks > 0 ? Math.Abs(e.Ticks - f.Ticks) / 10000000 : 0;
                if (e.Size != f.Size || t > 2 && !(t <= 14 * 3600 && Math.Min(t % 3600, 3600 - t % 3600) <= 2)) changed++;
            }
            return new[] { added, gone, changed };
        }
        Dictionary<string, int> Files()
        {
            var paths = new string[Entries.Length]; var l = new Dictionary<string, int>();
            for (int i = 0; i < Entries.Length; i++)
            {
                Entry e = Entries[i];
                paths[i] = i == 0 ? "" : paths[e.Parent] + "/" + e.Name;
                if (i > 0 && !e.IsDir && !e.InArchive) l[paths[i]] = i;
            }
            return l;
        }

        /// Zijn er bij het bijwerken leesfouten bij gekomen? Vergelijkt paden binnen de schijf, los van stationsletter of koppelpunt.
        public bool NewErrors(Disk fresh)
        {
            if (fresh.ErrorCount > ErrorCount) return true;
            HashSet<string> old = ErrorPlaces();
            foreach (string s in fresh.ErrorPlaces()) if (!old.Contains(s)) return true;
            return false;
        }
        HashSet<string> ErrorPlaces()
        {
            int at = RootPath.StartsWith("/") ? RootPath.IndexOf("/./", StringComparison.Ordinal) : -1;
            string root = (at < 0 ? RootPath : RootPath.Remove(at, 2)).Replace('\\', '/').TrimEnd('/');
            var l = new HashSet<string>();
            foreach (string e in Errors)
            {
                int end = e.IndexOf("  -  ", StringComparison.Ordinal);
                string p = (end < 0 ? e : e.Substring(0, end)).Replace('\\', '/');
                l.Add(p.StartsWith(root, StringComparison.Ordinal) ? p.Substring(root.Length) : p);
            }
            return l;
        }

        // Het indexbestand van deze schijf.
        public string File;
        public DateTime Stamp;
        public CatalogKey Key;
        public bool Dirty;

        /// Pad binnen het volume, zonder schijfletter ("" voor een hele schijf).
        public string SubRoot
        {
            get
            {
                // Gemaakt met de Linux-versie: "/media/ik/LABEL/./Foto", met het koppelpunt voor "/./".
                if (RootPath.StartsWith("/"))
                {
                    int at = RootPath.IndexOf("/./", StringComparison.Ordinal);
                    return at < 0 ? "" : RootPath.Substring(at + 3).Trim('/').Replace('/', '\\');
                }
                string r = Path.GetPathRoot(RootPath) ?? "";
                return RootPath.Substring(Math.Min(r.Length, RootPath.Length)).Trim('\\', '/');
            }
        }

        /// Berekent mapgroottes, tellingen en de kind-index.
        public void Finish()
        {
            int n = Entries.Length;
            first = new int[n]; next = new int[n];
            FileCount = DirCount = 0;
            for (int i = 0; i < n; i++) { first[i] = -1; next[i] = -1; if (Entries[i].IsDir) Entries[i].Size = 0; }
            for (int i = n - 1; i > 0; i--)
            {
                int p = Entries[i].Parent;
                next[i] = first[p]; first[p] = i;
                if (Entries[p].IsDir) Entries[p].Size += Entries[i].Size;
                if (!Entries[i].InArchive) { if (Entries[i].IsDir) DirCount++; else FileCount++; }
            }
        }

        public IEnumerable<int> Children(int i)
        {
            for (int c = first[i]; c >= 0; c = next[c]) yield return c;
        }

        /// Pad vanaf de root van de geindexeerde schijf, zonder de schijfnaam.
        public string RelPath(int i)
        {
            if (i <= 0) return "";
            var parts = new List<string>();
            for (int k = i; k > 0; k = Entries[k].Parent) parts.Add(Entries[k].Name);
            parts.Reverse();
            return string.Join("\\", parts.ToArray());
        }
    }

    public class Catalog
    {
        const int Version = 1;
        static readonly byte[] Magic = { (byte)'D', (byte)'C', (byte)'A', (byte)'T' };
        const int EndMark = 0x444E4521;
        public List<Disk> Disks = new List<Disk>();

        public const string Ext = ".mrindex", OldExt = ".dcat";      // .dcat tot en met versie 1.5

        /// Geeft een catalogus van voor versie 1.6 (.dcat) de nieuwe extensie. Geeft het pad waar de catalogus nu staat.
        public static string NewName(string path)
        {
            if (path == null || !path.EndsWith(OldExt, StringComparison.OrdinalIgnoreCase)) return path;
            string to = path.Substring(0, path.Length - OldExt.Length) + Ext;
            if (File.Exists(to)) return File.Exists(path) ? path : to;
            try { File.Move(path, to); } catch (Exception) { return path; }
            try { if (File.Exists(path + ".bak")) File.Move(path + ".bak", to + ".bak"); } catch (Exception) { }
            return to;
        }

        /// Sleutel als de catalogus versleuteld is, anders null.
        public CatalogKey Key;

        /// keepBackup = false wist de vorige versie: nodig na het versleutelen,
        /// anders blijft er een leesbare kopie staan.
        public void Save(string path, bool keepBackup = true)
        {
            string tmp = path + ".tmp", bak = path + ".bak";
            byte[] blob = null;
            if (Key != null) using (var ms = new MemoryStream()) { Write(ms); blob = Key.SealCatalog(ms.ToArray()); }
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (blob != null) fs.Write(blob, 0, blob.Length);
                else { fs.Write(Magic, 0, 4); fs.WriteByte(Version); Write(fs); }
                fs.Flush(true);
            }
            // Pas vervangen als de nieuwe versie volledig op schijf staat; de vorige blijft als .bak.
            if (File.Exists(path))
            {
                if (File.Exists(bak)) File.Delete(bak);
                File.Move(path, bak);
            }
            File.Move(tmp, path);
            if (!keepBackup && File.Exists(bak)) File.Delete(bak);
        }

        void Write(Stream fs)
        {
                using (var gz = new GZipStream(fs, CompressionLevel.Fastest, true))
                using (var bs = new BufferedStream(gz, 1 << 16))
                using (var w = new BinaryWriter(bs, new UTF8Encoding(false)))
                {
                    w.Write(Disks.Count);
                    foreach (Disk d in Disks)
                    {
                        w.Write(d.Name); w.Write(d.Location); w.Write(d.Label); w.Write(d.FileSystem);
                        w.Write(d.Kind); w.Write(d.RootPath); w.Write(d.Serial); w.Write(d.Total); w.Write(d.Free);
                        w.Write(d.ScannedTicks); w.Write((byte)d.Options); w.Write(d.ErrorCount);
                        w.Write(d.Errors.Count);
                        foreach (string e in d.Errors) w.Write(e);
                        w.Write(d.Entries.Length);
                        foreach (Entry e in d.Entries)
                        {
                            w.Write(e.Name); w.Write((byte)e.Flags); w.Write(e.Parent); w.Write(e.Ticks);
                            if (!e.IsDir) w.Write(e.Size);
                        }
                    }
                    w.Write(EndMark);
                }
        }

        /// Geeft KeyNeededException als de catalogus versleuteld is en de sleutel ontbreekt of van een andere catalogus is.
        public static Catalog Load(string path, CatalogKey key = null)
        {
            try { return LoadCore(path, key); }
            catch (KeyNeededException) { throw; }
            catch (UnauthorizedAccessException) { throw; }
            catch (InvalidDataException) { throw; }
            catch (EndOfStreamException) { throw new InvalidDataException(Lang.T("Het catalogusbestand is onvolledig of beschadigd.")); }
            catch (IOException) { throw; }
            catch (Exception ex) { throw new InvalidDataException(Lang.T("Het catalogusbestand is onvolledig of beschadigd.") + " (" + ex.Message + ")"); }
        }

        static Catalog LoadCore(string path, CatalogKey key)
        {
            var cat = new Catalog();
            byte[] blob = File.ReadAllBytes(path);
            {
                for (int i = 0; i < 4; i++)
                    if (blob.Length < 5 || blob[i] != Magic[i]) throw new InvalidDataException(Lang.T("Dit is geen Mr.index-catalogus."));
                Stream fs;
                if (blob[4] == 2) { fs = new MemoryStream(CatalogKey.UnsealCatalog(blob, key)); cat.Key = key; }
                else if (blob[4] == Version) fs = new MemoryStream(blob, 5, blob.Length - 5);
                else throw new InvalidDataException(Lang.T("Deze catalogus is gemaakt met een nieuwere versie van Mr.index."));
                using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                using (var bs = new BufferedStream(gz, 1 << 16))
                using (var r = new BinaryReader(bs, new UTF8Encoding(false)))
                {
                    int disks = Count(r);
                    for (int k = 0; k < disks; k++)
                    {
                        var d = new Disk();
                        d.Name = r.ReadString(); d.Location = r.ReadString(); d.Label = r.ReadString(); d.FileSystem = r.ReadString();
                        d.Kind = r.ReadString(); d.RootPath = r.ReadString(); d.Serial = r.ReadUInt32(); d.Total = r.ReadInt64(); d.Free = r.ReadInt64();
                        d.ScannedTicks = r.ReadInt64(); d.Options = (ScanOptions)r.ReadByte(); d.ErrorCount = r.ReadInt32();
                        int errs = Count(r);
                        for (int i = 0; i < errs; i++) d.Errors.Add(r.ReadString());
                        int n = Count(r);
                        if (n < 1) throw new InvalidDataException(Lang.T("Het catalogusbestand is onvolledig of beschadigd."));
                        var list = new List<Entry>(Math.Min(n, 1 << 20));
                        for (int i = 0; i < n; i++)
                        {
                            var e = new Entry();
                            e.Name = r.ReadString(); e.Flags = (EntryFlags)r.ReadByte(); e.Parent = r.ReadInt32(); e.Ticks = r.ReadInt64();
                            if (!e.IsDir) e.Size = r.ReadInt64();
                            if (i == 0 ? e.Parent != -1 : (e.Parent < 0 || e.Parent >= i))
                                throw new InvalidDataException(Lang.T("Het catalogusbestand is onvolledig of beschadigd."));
                            list.Add(e);
                        }
                        d.Entries = list.ToArray();
                        d.Finish();
                        cat.Disks.Add(d);
                    }
                    if (r.ReadInt32() != EndMark) throw new InvalidDataException(Lang.T("Het catalogusbestand is onvolledig of beschadigd."));
                }
            }
            return cat;
        }

        static int Count(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0) throw new InvalidDataException(Lang.T("Het catalogusbestand is onvolledig of beschadigd."));
            return n;
        }
    }

    public class ChangedException : Exception { }

    /// Elke schijf heeft een eigen indexbestand.
    public static class IndexFile
    {
        /// Schijfnaam -> bestandsnaam die overal mag.
        public static string SafeName(string name)
        {
            string s = System.Text.RegularExpressions.Regex.Replace(name, @"[<>:""/\\|?*\x00-\x1f]+", "_");
            if (s.Length > 100) s = s.Substring(0, 100);
            s = s.Trim(' ', '.', '_');
            if (s.Length == 0) s = "index";
            return System.Text.RegularExpressions.Regex.IsMatch(s, @"^(con|prn|aux|nul|com\d|lpt\d)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "_" + s : s;
        }

        /// Vrij pad voor de index van een schijf; but mag wel (het huidige bestand van die schijf).
        public static string FreePath(string folder, string name, string but = null)
        {
            string b = Path.Combine(folder, SafeName(name)), p = b;
            for (int k = 2; File.Exists(p + Catalog.Ext) && !Same(p + Catalog.Ext, but); k++) p = b + " " + k;
            return p + Catalog.Ext;
        }

        public static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        public static void Save(Disk d, bool keepBackup = true, bool force = false)
        {
            d.Dirty = true;
            if (!force && File.Exists(d.File) && File.GetLastWriteTimeUtc(d.File) != d.Stamp) throw new ChangedException();
            Directory.CreateDirectory(Path.GetDirectoryName(d.File));
            Write(d, d.File, keepBackup);
            d.Stamp = File.GetLastWriteTimeUtc(d.File); d.Dirty = false;
        }

        public static void Write(Disk d, string path, bool keepBackup = true)
        {
            var c = new Catalog { Key = d.Key };
            c.Disks.Add(d);
            c.Save(path, keepBackup);
        }

        /// Verplaatst of hernoemt het indexbestand, met zijn .bak.
        public static void Move(Disk d, string path)
        {
            if (Same(d.File, path) && d.File == path) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.Move(d.File, path);
            try { if (File.Exists(d.File + ".bak")) { if (File.Exists(path + ".bak")) File.Delete(path + ".bak"); File.Move(d.File + ".bak", path + ".bak"); } } catch (IOException) { }
            d.File = path; d.Stamp = File.GetLastWriteTimeUtc(path);
        }

        public static List<string> InFolder(string folder)
        {
            var l = new List<string>();
            if (Directory.Exists(folder)) foreach (string x in new[] { Catalog.Ext, Catalog.OldExt })
                foreach (string f in Directory.GetFiles(folder, "*" + x)) if (f.EndsWith(x, StringComparison.OrdinalIgnoreCase)) l.Add(f);
            return l;
        }

        static byte[] Head(string path, int n)
        {
            var b = new byte[n];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { int got = 0, k; while (got < n && (k = fs.Read(b, got, n - got)) > 0) got += k; }
            return b;
        }

        /// Id van de sleutel van een versleuteld indexbestand, of null.
        public static string KeyIdOf(string path)
        {
            byte[] b = Head(path, 21);
            if (Encoding.ASCII.GetString(b, 0, 4) != "DCAT" || b[4] != 2) return null;
            return BitConverter.ToString(b, 5, 16).Replace("-", "").ToLowerInvariant();
        }

        /// Vorige versies (.bak) van indexen; plainOnly: enkel wat zonder wachtwoord leesbaar is.
        public static List<string> Backups(string folder, bool plainOnly)
        {
            var l = new List<string>();
            if (Directory.Exists(folder)) foreach (string x in new[] { Catalog.Ext, Catalog.OldExt })
                foreach (string f in Directory.GetFiles(folder, "*" + x + ".bak"))
                    try { byte[] b = Head(f, 5); if (Encoding.ASCII.GetString(b, 0, 4) == "DCAT" && !(plainOnly && b[4] == 2)) l.Add(f); } catch (Exception) { }
            return l;
        }

        /// Een bestand van voor versie 1.7 met meer schijven wordt gesplitst; het origineel blijft als .bak.
        public static List<Disk> Open(string path, IDictionary<string, CatalogKey> keys)
        {
            path = Catalog.NewName(path);
            DateTime stamp = File.GetLastWriteTimeUtc(path);
            Catalog c; CatalogKey key = null;
            try { c = Catalog.Load(path); }
            catch (KeyNeededException ex) { if (!keys.TryGetValue(ex.KeyId, out key)) throw; c = Catalog.Load(path, key); }
            foreach (Disk d in c.Disks) { d.File = path; d.Stamp = stamp; d.Key = key; }
            if (c.Disks.Count > 1)
            {
                var made = new List<string>();
                try
                {
                    foreach (Disk d in c.Disks)
                    {
                        d.File = FreePath(Path.GetDirectoryName(path), d.Name); d.Stamp = DateTime.MinValue;
                        Save(d); made.Add(d.File);
                    }
                }
                catch (Exception) { foreach (string m in made) File.Delete(m); throw; }
                if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
                File.Move(path, path + ".bak");
            }
            return c.Disks;
        }
    }

    /// Catalogi en sleutelbestanden moeten apart staan, anders worden ze samen gesynchroniseerd.
    public static class Places
    {
        static string Norm(string p) { return Path.GetFullPath(p).TrimEnd('\\', '/') + "\\"; }
        public static bool Inside(string path, string folder) { return Norm(path).StartsWith(Norm(folder), StringComparison.OrdinalIgnoreCase); }

        /// Waarom mag een sleutelbestand niet in deze map? null als het wel mag.
        public static string KeyProblem(string folder, string appFolder, params string[] catalogFolders)
        {
            if (Inside(folder, appFolder)) return Lang.T("Een sleutelbestand mag niet in de programmamap staan.");
            foreach (string c in catalogFolders)
                if (!string.IsNullOrEmpty(c) && Inside(folder, c)) return Lang.T("Een sleutelbestand mag niet bij de catalogi staan ({0}): dan wordt het mee gesynchroniseerd.", c);
            if (Directory.Exists(folder) && (Directory.GetFiles(folder, "*" + Catalog.Ext).Length > 0 || Directory.GetFiles(folder, "*" + Catalog.OldExt).Length > 0)) return Lang.T("In deze map staan catalogi. Bewaar het sleutelbestand ergens anders.");
            return null;
        }

        /// Waarom mag een catalogus niet in deze map? null als het wel mag.
        public static string CatalogProblem(string folder, string keyFolder)
        {
            if (string.IsNullOrEmpty(keyFolder) || !(Inside(folder, keyFolder) || Inside(keyFolder, folder))) return null;
            return Lang.T("In of onder deze map staan sleutelbestanden ({0}). Bewaar catalogi en sleutels apart.", keyFolder);
        }
    }

    /// De catalogus is versleuteld; er is een ontgrendelde sleutel met dit id nodig.
    public class KeyNeededException : Exception
    {
        public readonly string KeyId;
        public KeyNeededException(string id) { KeyId = id; }
    }
    public class WrongPasswordException : Exception { public WrongPasswordException() : base(Lang.T("Dat wachtwoord klopt niet.")) { } }

    /// Willekeurige sleutel van een catalogus. Staat in een sleutelbestand (.mrkey) dat zelf met een wachtwoord versleuteld is.
    /// Zie docs/FORMAT.md voor de bestandsformaten.
    public class CatalogKey
    {
        const int Head = 41, MacSize = 32, FileSize = Head + 16 + 48 + MacSize;
        readonly byte[] id, secret;
        public string FilePath { get; private set; }
        public string Id { get { return Hex(id); } }

        public CatalogKey() : this(Random(16), Random(32), null) { }
        CatalogKey(byte[] id, byte[] secret, string path) { this.id = id; this.secret = secret; FilePath = path; }

        // --- sleutelbestand

        public void Write(string path, string password)
        {
            byte[] salt = Random(16), head = new byte[Head];
            const int iterations = 600000;
            Encoding.ASCII.GetBytes("DKEY\u0001").CopyTo(head, 0);
            id.CopyTo(head, 5);
            for (int i = 0; i < 4; i++) head[21 + i] = (byte)(iterations >> (8 * i));
            salt.CopyTo(head, 25);
            byte[] blob = Seal(Stretch(password, salt, iterations), "keyfile", head, secret);
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) { fs.Write(blob, 0, blob.Length); fs.Flush(true); }
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            FilePath = path;
        }

        static byte[] LoadFile(string path)
        {
            if (new FileInfo(path).Length > 4096) throw new InvalidDataException(Lang.T("Dit is geen sleutelbestand van Mr.index."));
            byte[] b = File.ReadAllBytes(path);
            if (b.Length < 5 || Encoding.ASCII.GetString(b, 0, 4) != "DKEY") throw new InvalidDataException(Lang.T("Dit is geen sleutelbestand van Mr.index."));
            if (b[4] != 1) throw new InvalidDataException(Lang.T("Dit sleutelbestand is gemaakt met een nieuwere versie van Mr.index."));
            uint it = b.Length == FileSize ? BitConverter.ToUInt32(b, 21) : 0;
            if (it < 1000 || it > 20000000) throw new InvalidDataException(Lang.T("Het sleutelbestand is onvolledig of beschadigd."));
            return b;
        }

        public static string IdOf(string path) { return Hex(Part(LoadFile(path), 5, 16)); }

        public static CatalogKey Read(string path, string password)
        {
            byte[] b = LoadFile(path);
            byte[] s = Unseal(Stretch(password, Part(b, 25, 16), BitConverter.ToUInt32(b, 21)), "keyfile", b, Head);
            if (s == null) throw new WrongPasswordException();
            return new CatalogKey(Part(b, 5, 16), s, path);
        }

        // --- catalogus

        public byte[] SealCatalog(byte[] data)
        {
            var head = new byte[21];
            Encoding.ASCII.GetBytes("DCAT\u0002").CopyTo(head, 0); id.CopyTo(head, 5);
            return Seal(secret, "catalog", head, data);
        }

        public static byte[] UnsealCatalog(byte[] b, CatalogKey key)
        {
            string damaged = Lang.T("Het catalogusbestand is onvolledig of beschadigd.");
            int n = b.Length - 21 - 16 - MacSize;
            if (n < 16 || n % 16 != 0) throw new InvalidDataException(damaged);
            string want = Hex(Part(b, 5, 16));
            if (key == null || key.Id != want) throw new KeyNeededException(want);
            byte[] data = Unseal(key.secret, "catalog", b, 21);
            if (data == null) throw new InvalidDataException(damaged);
            return data;
        }

        // --- bouwstenen: head + IV + AES-256-CBC(data) + HMAC-SHA256 over alles daarvoor

        static byte[] Seal(byte[] secret, string label, byte[] head, byte[] data)
        {
            byte[] iv = Random(16), body;
            using (Aes a = Cipher(secret, label, iv)) using (ICryptoTransform t = a.CreateEncryptor()) body = t.TransformFinalBlock(data, 0, data.Length);
            int n = head.Length + 16 + body.Length;
            var o = new byte[n + MacSize];
            head.CopyTo(o, 0); iv.CopyTo(o, head.Length); body.CopyTo(o, head.Length + 16);
            Mac(Mac(secret, label + "-mac"), o, n).CopyTo(o, n);
            return o;
        }

        /// Geeft null als de sleutel niet klopt of het bestand gewijzigd is. Controleert eerst, ontcijfert dan pas.
        static byte[] Unseal(byte[] secret, string label, byte[] b, int head)
        {
            int n = b.Length - MacSize, diff = 0;
            byte[] m = Mac(Mac(secret, label + "-mac"), b, n);
            for (int i = 0; i < MacSize; i++) diff |= m[i] ^ b[n + i];
            if (diff != 0) return null;
            using (Aes a = Cipher(secret, label, Part(b, head, 16))) using (ICryptoTransform t = a.CreateDecryptor()) return t.TransformFinalBlock(b, head + 16, n - head - 16);
        }

        static byte[] Stretch(string password, byte[] salt, uint iterations)
        {
            // NFC: hetzelfde wachtwoord met accenten moet op elk systeem dezelfde bytes geven.
            byte[] raw = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)), o = new byte[32];
            IntPtr alg;     // rechtstreeks via Windows (CNG): veel sneller dan de .NET-versie
            Check(Native.BCryptOpenAlgorithmProvider(out alg, "SHA256", null, 8));
            try { Check(Native.BCryptDeriveKeyPBKDF2(alg, raw, raw.Length, salt, salt.Length, iterations, o, o.Length, 0)); }
            finally { Native.BCryptCloseAlgorithmProvider(alg, 0); }
            return o;
        }

        static void Check(int status) { if (status != 0) throw new CryptographicException(Lang.T("Versleuteling is mislukt ({0}).", status.ToString("X8"))); }
        static byte[] Random(int n) { var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }
        static byte[] Part(byte[] b, int at, int n) { var o = new byte[n]; Array.Copy(b, at, o, 0, n); return o; }
        static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }
        static byte[] Mac(byte[] key, byte[] data, int length) { using (var h = new HMACSHA256(key)) return h.ComputeHash(data, 0, length); }
        static byte[] Mac(byte[] key, string label) { byte[] d = Encoding.ASCII.GetBytes(label); return Mac(key, d, d.Length); }
        static Aes Cipher(byte[] secret, string label, byte[] iv)
        {
            Aes a = Aes.Create();
            a.Mode = CipherMode.CBC; a.Padding = PaddingMode.PKCS7; a.KeySize = 256; a.Key = Mac(secret, label + "-enc"); a.IV = iv;
            return a;
        }
    }

    // ------------------------------------------------------------------ volumes

    public class VolumeInfo { public string Label = "", FileSystem = "", Kind = ""; public uint Serial; public long Total, Free; }

    public static class Volumes
    {
        public static readonly bool Windows = Environment.OSVersion.Platform == PlatformID.Win32NT;

        public static VolumeInfo Get(string path)
        {
            var v = new VolumeInfo();
            string root = Path.GetPathRoot(Path.GetFullPath(path));
            if (!root.EndsWith("\\") && Windows) root += "\\";
            try
            {
                if (!root.StartsWith("\\\\"))
                {
                    var di = new DriveInfo(root);
                    v.Kind = KindName(di.DriveType);
                    v.Total = di.TotalSize; v.Free = di.TotalFreeSpace; v.Label = di.VolumeLabel ?? ""; v.FileSystem = di.DriveFormat ?? "";
                }
                else v.Kind = "Netwerk";
            }
            catch (Exception) { }
            v.Serial = Serial(root);
            return v;
        }

        public static uint Serial(string root)
        {
            if (!Windows) return 0;
            uint serial, a, b;
            if (Native.GetVolumeInformation(root, null, 0, out serial, out a, out b, null, 0)) return serial;
            return 0;
        }

        /// Wordt zo in de catalogus bewaard (altijd Nederlands); vertalen gebeurt bij het tonen.
        public static string KindName(DriveType t)
        {
            switch (t)
            {
                case DriveType.Removable: return "USB / verwisselbaar";
                case DriveType.Fixed: return "Schijf";
                case DriveType.CDRom: return "CD / DVD";
                case DriveType.Network: return "Netwerk";
                default: return "Overig";
            }
        }

        /// Welke volumes zijn nu aangesloten? serienummer -> root ("E:\")
        public static Dictionary<uint, string> Online()
        {
            var map = new Dictionary<uint, string>();
            if (!Windows) return map;
            foreach (DriveInfo di in DriveInfo.GetDrives())
            {
                try
                {
                    if (di.DriveType == DriveType.Network || !di.IsReady) continue;
                    uint s = Serial(di.Name);
                    if (s != 0 && !map.ContainsKey(s)) map[s] = di.Name;
                }
                catch (Exception) { }
            }
            return map;
        }
    }

    // ------------------------------------------------------------------ indexeren

    public class DiskGoneException : IOException
    {
        public DiskGoneException() : base(Lang.T("De schijf is tijdens het indexeren losgekoppeld. Er is niets gewijzigd in de catalogus.")) { }
    }

    public enum ErrorAnswer { Skip, SkipAll, Retry, Stop }

    public class Scanner
    {
        public volatile bool Cancel;
        public volatile int Count;
        long bytes;                                             // grootte van de gevonden bestanden, voor het percentage
        public long Bytes { get { return Interlocked.Read(ref bytes); } }
        public int Errors { get { Disk d = disk; return d == null ? 0 : d.ErrorCount; } }
        readonly ManualResetEvent running = new ManualResetEvent(true);

        /// Pauzeert tussen twee mappen of archieven; er blijft dan niets open staan.
        public void Pause(bool on) { if (on) running.Reset(); else running.Set(); }
        public volatile string Current = "";
        const int MaxErrors = 500;
        readonly List<Entry> list = new List<Entry>();
        Disk disk;
        string root, seven;
        bool askErrors, askPasswords;
        int missing;
        Process process;
        readonly object gate = new object();
        readonly List<string> passwords = new List<string>();   // alleen in het geheugen, voor volgende archieven

        // Vragen aan de gebruiker; zonder deze functies wordt er overgeslagen.
        public Func<string, bool, string> OnPassword;           // (pad, was fout) -> wachtwoord, null (overslaan) of SkipAll
        public Func<string, string, ErrorAnswer> OnError;       // (pad, melding)
        public static readonly string SkipAll = new string('*', 3);

        public void Stop()
        {
            Cancel = true; running.Set();
            lock (gate) if (process != null) try { process.Kill(); } catch (Exception) { }
        }

        /// Geeft null terug als de gebruiker annuleert.
        public Disk Scan(string path, string name, string location, ScanOptions options)
        {
            root = Path.GetFullPath(path);
            VolumeInfo v = Volumes.Get(root);
            disk = new Disk
            {
                Name = name, Location = location, RootPath = root, Options = options, Label = v.Label, FileSystem = v.FileSystem,
                Kind = v.Kind, Serial = v.Serial, Total = v.Total, Free = v.Free, ScannedTicks = DateTime.UtcNow.Ticks
            };
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException(Lang.T("Kan {0} niet lezen.", root));
            list.Add(new Entry { Name = name, Parent = -1, Flags = EntryFlags.Dir, Ticks = disk.ScannedTicks });

            askErrors = (options & ScanOptions.AskErrors) != 0;
            askPasswords = (options & ScanOptions.SkipPasswords) == 0;
            seven = SevenZip.Find();
            var todo = new Stack<KeyValuePair<int, string>>();
            todo.Push(new KeyValuePair<int, string>(0, root));
            while (todo.Count > 0)
            {
                running.WaitOne();
                if (Cancel) return null;
                KeyValuePair<int, string> job = todo.Pop();
                Current = job.Value;
                int from = list.Count;
                string error;
                while ((error = Volumes.Windows ? ListWindows(job.Value, job.Key) : ListOther(job.Value, job.Key)) != null && Error(job.Value, error))
                    list.RemoveRange(from, list.Count - from);
                int to = list.Count;
                long sum = 0;
                for (int i = from; i < to; i++) sum += list[i].Size;
                Interlocked.Add(ref bytes, sum);
                for (int i = to - 1; i >= from; i--)
                    if (list[i].IsDir) todo.Push(new KeyValuePair<int, string>(i, Join(job.Value, list[i].Name)));
                if ((options & ScanOptions.Archives) != 0)
                    for (int i = from; i < to && !Cancel; i++)
                    {
                        if (list[i].IsDir) continue;
                        if (IsZip(list[i].Name) || SevenZip.Handles(list[i].Name)) running.WaitOne();
                        if (IsZip(list[i].Name)) ReadArchive(Join(job.Value, list[i].Name), i, true);
                        else if (SevenZip.Handles(list[i].Name)) { if (seven == null) missing++; else ReadArchive(Join(job.Value, list[i].Name), i, false); }
                    }
                Count = list.Count;
            }
            if (Cancel) return null;
            if (!Directory.Exists(root)) throw new DiskGoneException();
            if (missing > 0) { disk.ErrorCount++; disk.Errors.Add(Lang.T("{0} archieven (rar, 7z, tar, iso...) niet bekeken: 7-Zip is niet geïnstalleerd", missing)); }
            disk.Entries = list.ToArray();
            disk.Finish();
            return disk;
        }

        static string Join(string dir, string name)
        {
            char s = Volumes.Windows ? '\\' : '/';
            return dir.Length > 0 && dir[dir.Length - 1] == s ? dir + name : dir + s + name;
        }

        static bool IsZip(string n)
        {
            return n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".cbz", StringComparison.OrdinalIgnoreCase);
        }

        /// Noteert een leesfout. Geeft true als de gebruiker opnieuw wil proberen.
        bool Error(string path, string message)
        {
            if (!Directory.Exists(root)) throw new DiskGoneException();
            if (askErrors && OnError != null && !Cancel)
            {
                ErrorAnswer a = OnError(path, message);
                if (a == ErrorAnswer.Retry) return true;
                if (a == ErrorAnswer.SkipAll) askErrors = false;
                if (a == ErrorAnswer.Stop) Stop();
            }
            Note(path, message);
            return false;
        }

        void Note(string path, string message)
        {
            disk.ErrorCount++;
            if (disk.Errors.Count < MaxErrors) disk.Errors.Add(path + "  -  " + message);
        }

        bool Skip(string name, int parent)
        {
            return parent == 0 && (name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)
                || name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase));
        }

        // Rechtstreeks via de Windows-API: snel (geen extra vraag per bestand) en zonder de limiet van 260 tekens.
        string ListWindows(string dir, int parent)
        {
            Native.WIN32_FIND_DATA fd;
            IntPtr h = Native.FindFirstFileEx(Join(Native.Long(dir), "*"), 1, out fd, 0, IntPtr.Zero, 2);
            if (h == Native.Invalid)
            {
                int err = Marshal.GetLastWin32Error();
                return err == 2 || err == 18 ? null : new System.ComponentModel.Win32Exception(err).Message;
            }
            try
            {
                do
                {
                    string n = fd.cFileName;
                    if (n == "." || n == ".." || Skip(n, parent)) continue;
                    var e = new Entry { Name = n, Parent = parent };
                    if ((fd.dwFileAttributes & 2) != 0) e.Flags |= EntryFlags.Hidden;
                    if ((fd.dwFileAttributes & 0x10) != 0)
                    {
                        // Koppelingen (junction/symlink) niet volgen: anders dubbels of een eindeloze lus.
                        if ((fd.dwFileAttributes & 0x400) != 0 && (fd.dwReserved0 == 0xA0000003 || fd.dwReserved0 == 0xA000000C)) continue;
                        e.Flags |= EntryFlags.Dir;
                    }
                    else e.Size = ((long)fd.nFileSizeHigh << 32) | fd.nFileSizeLow;
                    long ft = ((long)fd.ftWriteHigh << 32) | fd.ftWriteLow;
                    try { if (ft > 0) e.Ticks = DateTime.FromFileTimeUtc(ft).Ticks; } catch (ArgumentException) { }
                    list.Add(e);
                } while (Native.FindNextFile(h, out fd));
                int last = Marshal.GetLastWin32Error();
                return last == 18 || last == 0 ? null : new System.ComponentModel.Win32Exception(last).Message;
            }
            finally { Native.FindClose(h); }
        }

        string ListOther(string dir, int parent)
        {
            try
            {
                foreach (FileSystemInfo f in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    if (Skip(f.Name, parent)) continue;
                    var e = new Entry { Name = f.Name, Parent = parent, Ticks = f.LastWriteTimeUtc.Ticks };
                    var fi = f as FileInfo;
                    if (fi == null)
                    {
                        if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        e.Flags |= EntryFlags.Dir;
                    }
                    else e.Size = fi.Exists ? fi.Length : 0;
                    list.Add(e);
                }
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        void ReadArchive(string path, int index, bool zip)
        {
            int start = list.Count;
            while (!Cancel)
            {
                string error;
                try
                {
                    var tree = new Tree(list, index);
                    if (zip ? ReadZip(path, tree) : ReadSeven(path, tree))
                    {
                        Entry z = list[index];
                        z.Flags |= EntryFlags.Archive;
                        list[index] = z;
                    }
                    return;
                }
                catch (Exception ex) { error = Lang.T("archief niet leesbaar: {0}", ex.Message); }
                // Het archief zelf blijft in de catalogus, de halve inhoud niet.
                list.RemoveRange(start, list.Count - start);
                if (Cancel || !Error(path, error)) return;
            }
        }

        // De bestandslijst van een zip is nooit versleuteld; hier is dus geen wachtwoord nodig.
        bool ReadZip(string path, Tree tree)
        {
            using (var fs = new FileStream(Volumes.Windows ? Native.Long(path) : path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var za = new ZipArchive(fs, ZipArchiveMode.Read))
                foreach (ZipArchiveEntry ze in za.Entries)
                {
                    long ticks = 0;
                    try { ticks = ze.LastWriteTime.UtcDateTime.Ticks; } catch (Exception) { }
                    tree.Add(ze.FullName, ze.FullName.EndsWith("/") || ze.FullName.EndsWith("\\"), ze.Length, ticks);
                }
            return true;
        }

        /// Leest de lijst via 7-Zip. Geeft false als het archief een wachtwoord heeft en overgeslagen is.
        bool ReadSeven(string path, Tree tree)
        {
            string body = RunSeven(path, "");
            var known = new Stack<string>(passwords);
            bool wrong = false;
            while (body == null)
            {
                if (Cancel) return false;
                string pw = null;
                if (known.Count > 0) pw = known.Pop();
                else
                {
                    if (askPasswords && OnPassword != null) pw = OnPassword(path, wrong);
                    if (ReferenceEquals(pw, SkipAll)) { askPasswords = false; pw = null; }
                    if (pw == null) { Note(path, Lang.T("met wachtwoord beveiligd, overgeslagen")); return false; }
                    wrong = true;
                }
                body = RunSeven(path, pw);
                if (body != null && !passwords.Contains(pw)) passwords.Add(pw);
            }
            string name = null, attr = "", folder = "", size = "", date = "";
            foreach (string line in (body + "\n").Split('\n'))
            {
                if (line.Length > 0)
                {
                    int eq = line.IndexOf(" = ", StringComparison.Ordinal);
                    if (eq < 0) continue;
                    string v = line.Substring(eq + 3);
                    switch (line.Substring(0, eq))
                    {
                        case "Path": name = v; break;
                        case "Attributes": attr = v; break;
                        case "Folder": folder = v; break;
                        case "Size": size = v; break;
                        case "Modified": date = v; break;
                    }
                    continue;
                }
                if (!string.IsNullOrEmpty(name))
                {
                    long bytes; DateTime t;
                    long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out bytes);
                    long ticks = date.Length >= 19 && DateTime.TryParseExact(date.Substring(0, 19), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out t) ? t.Ticks : 0;
                    tree.Add(name, folder == "+" || attr.StartsWith("D", StringComparison.Ordinal), bytes, ticks);
                }
                name = null; attr = folder = size = date = "";
            }
            return true;
        }

        /// Geeft de lijst, of null als er een (ander) wachtwoord nodig is. Het wachtwoord gaat via stdin, niet via de opdrachtregel.
        string RunSeven(string path, string password)
        {
            var p = new Process();
            p.StartInfo = new ProcessStartInfo(seven, "l -slt -sccUTF-8 -- \"" + path + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            var err = new StringBuilder();
            p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (err) err.Append(e.Data).Append('\n'); };
            using (p)
            {
                p.Start();
                lock (gate) process = p;
                try
                {
                    if (Cancel) Stop();
                    p.BeginErrorReadLine();
                    try
                    {
                        byte[] b = Encoding.UTF8.GetBytes(password.Length > 0 ? password + "\n" : "");
                        p.StandardInput.BaseStream.Write(b, 0, b.Length);
                        p.StandardInput.Close();
                    }
                    catch (IOException) { }     // 7-Zip was al klaar
                    string o = p.StandardOutput.ReadToEnd().Replace("\r", "");
                    p.WaitForExit();
                    int at = o.IndexOf("\n----------\n", StringComparison.Ordinal);
                    if ((p.ExitCode == 0 || p.ExitCode == 1) && at >= 0) return o.Substring(at + 12);
                    string er; lock (err) er = err.ToString();
                    if (o.Contains("Enter password") || er.Contains("Wrong password")) return null;
                    string msg = Lang.T("7-Zip geeft fout {0}", p.ExitCode);
                    foreach (string l in er.Split('\n')) if (l.Trim().Length > 0 && !l.Trim().StartsWith("ERROR", StringComparison.Ordinal)) msg = l.Trim();
                    throw new InvalidDataException(msg);
                }
                finally { lock (gate) process = null; }
            }
        }

        /// Bouwt de mappen binnen een archief op uit losse paden.
        class Tree
        {
            readonly List<Entry> list;
            readonly int index;
            readonly Dictionary<string, int> dirs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public Tree(List<Entry> l, int i) { list = l; index = i; }
            public void Add(string full, bool isDir, long size, long ticks)
            {
                string[] p = full.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length == 0) return;
                int parent = index;
                string key = "";
                int depth = isDir ? p.Length : p.Length - 1;
                for (int i = 0; i < depth; i++)
                {
                    key += "/" + p[i];
                    int at;
                    if (!dirs.TryGetValue(key, out at))
                    {
                        at = list.Count;
                        list.Add(new Entry { Name = p[i], Parent = parent, Flags = EntryFlags.Dir | EntryFlags.InArchive });
                        dirs[key] = at;
                    }
                    parent = at;
                }
                if (isDir) { Entry d = list[parent]; d.Ticks = ticks; list[parent] = d; }
                else list.Add(new Entry { Name = p[p.Length - 1], Parent = parent, Size = size, Ticks = ticks, Flags = EntryFlags.InArchive });
            }
        }
    }

    public static class SevenZip
    {
        static readonly string[] Ext = { ".rar", ".7z", ".tar", ".iso", ".cab", ".arj", ".lzh", ".lha", ".cbr", ".cb7" };

        public static bool Handles(string name)
        {
            // Van een gesplitste rar telt alleen het eerste deel.
            if (System.Text.RegularExpressions.Regex.IsMatch(name, @"\.part0*([2-9]|[1-9]\d+)\.rar$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return false;
            foreach (string e in Ext) if (name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static string Find()
        {
            foreach (string v in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
            {
                string dir = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "7-Zip\\7z.exe"))) return Path.Combine(dir, "7-Zip\\7z.exe");
            }
            try
            {
                foreach (string root in new[] { "HKEY_LOCAL_MACHINE", "HKEY_CURRENT_USER" })
                {
                    string dir = Microsoft.Win32.Registry.GetValue(root + "\\SOFTWARE\\7-Zip", "Path", null) as string;
                    if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "7z.exe"))) return Path.Combine(dir, "7z.exe");
                }
            }
            catch (Exception) { }
            return null;
        }
    }

    // ------------------------------------------------------------------ zoeken

    public struct Row { public Disk D; public int I; public Row(Disk d, int i) { D = d; I = i; } }

    public class Query
    {
        public string Text = "";
        public int Type;          // index in FileTypes.Names
        public long MinSize;
        public Disk Only;         // null = alle schijven
        public bool IsEmpty { get { return Text.Trim().Length == 0 && Type == 0 && MinSize == 0; } }
    }

    public static class FileTypes
    {
        public static readonly string[] Names = { "Alle types", "Mappen", "Afbeeldingen", "Video", "Audio", "Documenten", "Archieven", "Programma's" };
        static readonly HashSet<string>[] Ext =
        {
            null, null,
            Set("jpg jpeg png gif bmp tif tiff webp heic heif svg psd ai raw nef cr2 cr3 arw dng orf rw2 raf ico"),
            Set("mp4 mkv avi mov wmv mpg mpeg m4v flv webm ts m2ts vob 3gp mts divx ogv"),
            Set("mp3 flac wav wma aac ogg m4a opus aif aiff ape mid midi als alp"),
            Set("pdf doc docx odt rtf txt md xls xlsx ods csv ppt pptx odp epub mobi htm html eml msg pst"),
            Set("zip rar 7z tar gz tgz bz2 xz cab iso img cbz cbr arj lzh ace dmg"),
            Set("exe msi bat cmd ps1 com jar apk appimage deb rpm dll sh")
        };
        static HashSet<string> Set(string s) { return new HashSet<string>(s.Split(' '), StringComparer.OrdinalIgnoreCase); }
        public static bool Match(int type, ref Entry e)
        {
            if (type == 0) return true;
            if (type == 1) return e.IsDir;
            if (e.IsDir) return false;
            int dot = e.Name.LastIndexOf('.');
            return dot >= 0 && Ext[type].Contains(e.Name.Substring(dot + 1));
        }
    }

    public static class Search
    {
        struct Term { public string Text; public bool Not, Wild; }

        static List<Term> Parse(string s)
        {
            var terms = new List<Term>();
            int i = 0;
            while (i < s.Length)
            {
                if (char.IsWhiteSpace(s[i])) { i++; continue; }
                var t = new Term();
                if (s[i] == '-' && i + 1 < s.Length && !char.IsWhiteSpace(s[i + 1])) { t.Not = true; i++; }
                int end;
                if (s[i] == '"')
                {
                    end = s.IndexOf('"', i + 1);
                    if (end < 0) end = s.Length;
                    t.Text = s.Substring(i + 1, end - i - 1);
                    i = end + 1;
                }
                else
                {
                    end = i;
                    while (end < s.Length && !char.IsWhiteSpace(s[end])) end++;
                    t.Text = s.Substring(i, end - i);
                    i = end;
                }
                if (t.Text.Length == 0) continue;
                t.Wild = t.Text.IndexOfAny(new[] { '*', '?' }) >= 0;
                if (t.Wild) t.Text = t.Text.ToUpperInvariant();
                terms.Add(t);
                if (terms.Count == 30) break;
            }
            return terms;
        }

        static bool Hit(ref Term t, string name)
        {
            return t.Wild ? Wild(t.Text, name) : name.IndexOf(t.Text, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// Hele naam tegen een patroon met * en ? (patroon staat al in hoofdletters).
        public static bool Wild(string p, string s)
        {
            int i = 0, j = 0, star = -1, mark = 0;
            while (j < s.Length)
            {
                if (i < p.Length && p[i] == '*') { star = i++; mark = j; }
                else if (i < p.Length && (p[i] == '?' || p[i] == char.ToUpperInvariant(s[j]))) { i++; j++; }
                else if (star >= 0) { i = star + 1; j = ++mark; }
                else return false;
            }
            while (i < p.Length && p[i] == '*') i++;
            return i == p.Length;
        }

        /// Elk woord moet voorkomen in de naam of in een bovenliggende map (of schijfnaam/locatie),
        /// en minstens een woord in de naam zelf. "-woord" sluit uit.
        public static List<Row> Run(IList<Disk> disks, Query q, Func<bool> cancelled)
        {
            var result = new List<Row>();
            List<Term> all = Parse(q.Text);
            Term[] pos = all.FindAll(delegate(Term t) { return !t.Not; }).ToArray();
            Term[] neg = all.FindAll(delegate(Term t) { return t.Not; }).ToArray();
            int full = (1 << pos.Length) - 1;
            const int Excluded = 1 << 30;
            foreach (Disk d in disks)
            {
                if (q.Only != null && q.Only != d) continue;
                Entry[] es = d.Entries;
                var mask = new int[es.Length];
                for (int i = 0; i < es.Length; i++)
                {
                    if ((i & 0xFFF) == 0 && cancelled()) return null;
                    int own = 0;
                    string name = i == 0 ? d.Name + "\n" + d.Location : es[i].Name;
                    for (int k = 0; k < pos.Length; k++) if (Hit(ref pos[k], name)) own |= 1 << k;
                    for (int k = 0; k < neg.Length; k++) if (Hit(ref neg[k], name)) own |= Excluded;
                    int m = i == 0 ? own : own | mask[es[i].Parent];
                    mask[i] = m;
                    if (m != full || (pos.Length > 0 && own == 0)) continue;
                    if (i == 0 && pos.Length == 0) continue;
                    if (es[i].Size < q.MinSize || !FileTypes.Match(q.Type, ref es[i])) continue;
                    // Bij alleen een groottefilter zijn mappen ruis.
                    if (pos.Length == 0 && q.Type == 0 && es[i].IsDir) continue;
                    result.Add(new Row(d, i));
                }
            }
            return result;
        }
    }

    // ------------------------------------------------------------------ Windows-API

    public static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct FLASHWINFO { public int cbSize; public IntPtr hwnd; public int dwFlags, uCount, dwTimeout; }
        [DllImport("user32.dll")]
        public static extern bool FlashWindowEx(ref FLASHWINFO f);
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);
        public static readonly IntPtr Invalid = new IntPtr(-1);

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        public static extern int BCryptOpenAlgorithmProvider(out IntPtr alg, string id, string provider, uint flags);
        [DllImport("bcrypt.dll")]
        public static extern int BCryptDeriveKeyPBKDF2(IntPtr prf, byte[] pw, int pwLen, byte[] salt, int saltLen, ulong iterations, byte[] key, int keyLen, uint flags);
        [DllImport("bcrypt.dll")]
        public static extern int BCryptCloseAlgorithmProvider(IntPtr alg, uint flags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            public uint ftCreateLow, ftCreateHigh, ftAccessLow, ftAccessHigh, ftWriteLow, ftWriteHigh;
            public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternate;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "FindFirstFileExW")]
        public static extern IntPtr FindFirstFileEx(string name, int level, out WIN32_FIND_DATA data, int op, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "FindNextFileW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FindNextFile(IntPtr h, out WIN32_FIND_DATA data);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FindClose(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetVolumeInformationW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetVolumeInformation(string root, StringBuilder label, int labelLen, out uint serial, out uint maxLen, out uint flags, StringBuilder fs, int fsLen);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEINFO
        {
            public IntPtr hIcon; public int iIcon; public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
        public static extern IntPtr SHGetFileInfo(string path, uint attr, ref SHFILEINFO info, int size, uint flags);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
        public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr h, string app, string id);
        [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);

        public static string Long(string p)
        {
            if (p.StartsWith("\\\\?\\")) return p;
            return p.StartsWith("\\\\") ? "\\\\?\\UNC\\" + p.Substring(2) : "\\\\?\\" + p;
        }
    }
}
