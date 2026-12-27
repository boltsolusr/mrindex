// Mr.index - vensters.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Mr.index")]
[assembly: AssemblyProduct("Mr.index")]
[assembly: AssemblyVersion("1.9.6.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace MrIndex
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // Geen systeemvenster "Plaats een schijf in station..." bij lege kaartlezers.
            if (Volumes.Windows) Native.SetErrorMode(1);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var settings = new Settings();
            Lang.Set(settings.Language); Theme.Set(settings.Theme);
            if (settings.Splash && !(args.Length > 1 && args[0] == "--add")) using (var s = new SplashForm(2000)) Application.Run(s);
            // "--add C:\\": na herstarten als administrator meteen verder met deze schijf.
            string addDrive = args.Length > 1 && args[0] == "--add" ? args[1] : null;
            // Na het wisselen van taal wordt het venster opnieuw opgebouwd met dezelfde indexen.
            Session session = null;
            do
            {
                using (var f = new MainForm(args.Length > 0 && addDrive == null ? args[0] : null, session, addDrive)) { Application.Run(f); session = f.Next; }
            } while (session != null);
        }
    }

    class Session { public Catalog Cat; public Dictionary<string, CatalogKey> Keys; public List<string> Locked, Missing; public Rectangle Bounds; }

    /// Startscherm; met 0 milliseconden blijft het staan tot een klik (Over Mr.index).
    class SplashForm : Form
    {
        readonly Image image;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        public SplashForm(int ms)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("splash.jpg")) if (s != null) image = new Bitmap(s);
            float k; using (Graphics g = CreateGraphics()) k = g.DpiX / 96f;
            Text = "Mr.index"; Font = SystemFonts.MessageBoxFont; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = ms > 0; StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(249, 244, 232); DoubleBuffered = true; KeyPreview = true;
            // Ongeveer een derde van het scherm breed, maar nooit reusachtig.
            int w = (int)Math.Max(360 * k, Math.Min(640 * k, Screen.PrimaryScreen.Bounds.Width * 0.35f));
            ClientSize = new Size(w, ImageHeight(w) + (int)(36 * k));
            Rectangle area = Screen.PrimaryScreen.WorkingArea;      // zelf centreren: het venster bestaat al sinds CreateGraphics
            StartPosition = FormStartPosition.Manual; Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
            Click += delegate { Close(); }; KeyDown += delegate { Close(); };
            if (ms > 0) { timer.Interval = ms; timer.Tick += delegate { timer.Stop(); Close(); }; Shown += delegate { timer.Start(); }; }
        }
        int ImageHeight(int w) { return image == null ? 0 : w * image.Height / image.Width; }
        protected override void OnPaint(PaintEventArgs e)
        {
            int w = ClientSize.Width, h = ClientSize.Height, ih = ImageHeight(w);
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (image != null) e.Graphics.DrawImage(image, 0, 0, w, ih);
            Version v = Assembly.GetExecutingAssembly().GetName().Version;
            TextRenderer.DrawText(e.Graphics, Lang.T("Doorzoekbare catalogus van je schijven en USB-sticks") + "   |   " + v.Major + "." + v.Minor + "." + v.Build,
                Font, new Rectangle(0, ih, w, h - ih), Color.FromArgb(70, 70, 75), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            using (var p = new Pen(Color.FromArgb(150, 150, 145))) e.Graphics.DrawRectangle(p, 0, 0, w - 1, h - 1);
        }
        protected override void Dispose(bool d) { if (d) { timer.Dispose(); if (image != null) image.Dispose(); } base.Dispose(d); }
    }

    static class Fmt
    {
        public static string Size(long b)
        {
            if (b < 1024) return b + " " + Lang.T("B");
            string[] u = { "KB", "MB", "GB", "TB", "PB" };
            double v = b; int i = -1;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return v.ToString(v >= 100 ? "0" : "0.0") + " " + Lang.T(u[i]);
        }
        public static string Date(long ticks)
        {
            if (ticks <= 0 || ticks > DateTime.MaxValue.Ticks) return "";
            return new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString(Lang.Code == "en" ? "yyyy-MM-dd HH:mm" : "dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        }
        public static string Num(long n) { return n.ToString("N0"); }
    }

    /// Pictogrammen: echte Windows-iconen per extensie, met eigen tekening voor schijven.
    class Icons
    {
        public readonly ImageList List = new ImageList();
        readonly int px;
        public readonly float Scale;
        readonly Dictionary<string, int> index = new Dictionary<string, int>();
        public int Index(string key)
        {
            int i;
            if (!index.TryGetValue(key, out i)) index[key] = i = List.Images.IndexOfKey(key);
            return i;
        }
        public Icons(float scale)
        {
            Scale = scale;
            px = (int)Math.Round(16 * scale);
            List.ColorDepth = ColorDepth.Depth32Bit;
            List.ImageSize = new Size(px, px);
            List.Images.Add("disk-off", DrawDisk(Color.FromArgb(150, 155, 165)));
            List.Images.Add("disk-on", DrawDisk(Color.FromArgb(40, 160, 80)));
            List.Images.Add("disk-off-err", Warning(DrawDisk(Color.FromArgb(150, 155, 165))));
            List.Images.Add("disk-on-err", Warning(DrawDisk(Color.FromArgb(40, 160, 80))));
            List.Images.Add("lock", DrawLock());
            List.Images.Add("all", DrawDisk(Color.FromArgb(40, 110, 200)));
            List.Images.Add("dir", Shell("map", 0x10) ?? Draw(Color.FromArgb(240, 195, 80), true));
            List.Images.Add("file", Shell("bestand", 0x80) ?? Draw(Color.White, false));
        }
        public string Key(ref Entry e)
        {
            if (e.IsDir) return "dir";
            int dot = e.Name.LastIndexOf('.');
            if (dot < 0 || dot == e.Name.Length - 1 || e.Name.Length - dot > 12) return "file";
            string ext = e.Name.Substring(dot).ToLowerInvariant();
            if (!List.Images.ContainsKey(ext))
            {
                if (List.Images.Count > 1500) return "file";
                Image im = Shell("x" + ext, 0x80);
                if (im == null) return "file";
                List.Images.Add(ext, im);
            }
            return ext;
        }
        Image Shell(string name, uint attr)
        {
            if (!Volumes.Windows) return null;
            try
            {
                var info = new Native.SHFILEINFO();
                // ICON | USEFILEATTRIBUTES | SMALLICON (groot vanaf 150 % schaal)
                uint flags = 0x100 | 0x10 | (px >= 24 ? 0u : 1u);
                if (Native.SHGetFileInfo(name, attr, ref info, Marshal.SizeOf(info), flags) == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
                try
                {
                    using (Icon ic = Icon.FromHandle(info.hIcon))
                    using (Bitmap src = ic.ToBitmap())
                    {
                        var b = new Bitmap(px, px);
                        using (Graphics g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(src, 0, 0, px, px); }
                        return b;
                    }
                }
                finally { Native.DestroyIcon(info.hIcon); }
            }
            catch (Exception) { return null; }
        }
        /// Oranje driehoekje: de index is onvolledig.
        Bitmap Warning(Bitmap b)
        {
            float s = px / 16f;
            using (Graphics g = Graphics.FromImage(b))
            using (var fill = new SolidBrush(Color.FromArgb(255, 150, 0)))
            using (var edge = new Pen(Color.White, s))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var t = new[] { new PointF(10.5f * s, 5 * s), new PointF(15.5f * s, 15 * s), new PointF(5.5f * s, 15 * s) };
                g.FillPolygon(fill, t); g.DrawPolygon(edge, t);
                g.FillRectangle(Brushes.Black, 10 * s, 8.5f * s, 1.2f * s, 3 * s); g.FillRectangle(Brushes.Black, 10 * s, 12.5f * s, 1.2f * s, 1.2f * s);
            }
            return b;
        }
        Bitmap DrawDisk(Color c)
        {
            var b = new Bitmap(px, px);
            float s = px / 16f;
            using (Graphics g = Graphics.FromImage(b))
            using (var body = new SolidBrush(c))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillRectangle(body, 1 * s, 4 * s, 14 * s, 9 * s);
                g.FillRectangle(Brushes.White, 3 * s, 9.5f * s, 6 * s, 1.5f * s);
                g.FillEllipse(Brushes.White, 11 * s, 9 * s, 2.4f * s, 2.4f * s);
            }
            return b;
        }
        Bitmap DrawLock()
        {
            var b = new Bitmap(px, px);
            float s = px / 16f; Color c = Theme.Dark ? Color.FromArgb(190, 195, 200) : Color.FromArgb(95, 100, 110);
            using (Graphics g = Graphics.FromImage(b))
            using (var br = new SolidBrush(c))
            using (var pen = new Pen(c, 1.8f * s))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawArc(pen, 5 * s, 2 * s, 6 * s, 7 * s, 180, 180); g.DrawLine(pen, 5 * s, 5.5f * s, 5 * s, 8 * s); g.DrawLine(pen, 11 * s, 5.5f * s, 11 * s, 8 * s);
                g.FillRectangle(br, 3 * s, 7.5f * s, 10 * s, 7 * s);
            }
            return b;
        }
        Bitmap Draw(Color c, bool dir)
        {
            var b = new Bitmap(px, px);
            float s = px / 16f;
            using (Graphics g = Graphics.FromImage(b))
            using (var br = new SolidBrush(c))
            {
                if (dir) { g.FillRectangle(br, 1 * s, 3 * s, 6 * s, 3 * s); g.FillRectangle(br, 1 * s, 5 * s, 14 * s, 9 * s); }
                else { g.FillRectangle(br, 3 * s, 1 * s, 10 * s, 14 * s); g.DrawRectangle(Pens.Gray, 3 * s, 1 * s, 9 * s, 13 * s); }
            }
            return b;
        }
    }

    /// Vaste mappen: een voor catalogi en, bewust apart, een voor sleutelbestanden.
    class Settings
    {
        public string Catalogs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mr.index"), Keys, Language = "";
        public string Format = "1";                         // 2 = de verhuizing naar een eigen map (1.9.5) is al voorgesteld
        public string Encrypt = "";                         // id van de sleutel voor nieuwe indexen
        public List<string> Extra = new List<string>();      // indexbestanden buiten de vaste map
        static string LastFile { get { return Path.Combine(Dir, "laatste.txt"); } }
        public bool Splash = true;
        public string Theme = "";                           // "" = zoals Windows, "light" of "dark"
        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mr.index"); } }
        static string FilePath { get { return Path.Combine(Dir, "instellingen.txt"); } }

        public Settings()
        {
            string old = Path.Combine(Path.GetDirectoryName(Dir), "Schijfkast");      // naam tot en met versie 1.3
            try { if (Directory.Exists(old) && !Directory.Exists(Dir)) Directory.Move(old, Dir); } catch (Exception) { }
            try     // tot en met versie 1.6: een catalogus, op de laatst gebruikte plaats
            {
                string last = File.Exists(LastFile) ? Catalog.NewName(File.ReadAllText(LastFile).Trim()) : null;
                if (!string.IsNullOrEmpty(last) && File.Exists(last)) { Catalogs = Path.GetDirectoryName(last); Extra.Add(last); }
            }
            catch (Exception) { }
            try
            {
                if (File.Exists(FilePath)) foreach (string l in File.ReadAllLines(FilePath))
                {
                    int eq = l.IndexOf('=');
                    if (eq < 0 || eq == l.Length - 1) continue;
                    string v = l.Substring(eq + 1);
                    switch (l.Substring(0, eq))
                    {
                        case "catalogs": Catalogs = v; break;
                        case "keys": Keys = v; break;
                        case "language": Language = v; break;
                        case "format": Format = v; break;
                        case "encrypt": Encrypt = v; break;
                        case "theme": Theme = v; break;
                        case "splash": Splash = v != "0"; break;
                        case "extra": if (!Extra.Contains(v)) Extra.Add(v); break;
                    }
                }
            }
            catch (Exception) { }
        }

        /// Een bestaande sleutelmap blijft in gebruik, ook na een andere taal of de oude programmanaam.
        public string KeyFolder
        {
            get
            {
                if (Keys != null) return Keys;
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                foreach (string n in new[] { "Mr.index-sleutels", "Mr.index-keys", "Mr.index-cles", "Schijfkast-sleutels" })
                    if (Directory.Exists(Path.Combine(home, n))) return Path.Combine(home, n);
                return Path.Combine(home, "Mr.index-" + Lang.T("sleutels"));
            }
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            var l = new List<string> { "catalogs=" + Catalogs, "keys=" + KeyFolder, "language=" + Language, "theme=" + Theme, "encrypt=" + Encrypt, "format=2", "splash=" + (Splash ? "1" : "0") };
            foreach (string x in Extra) l.Add("extra=" + x);
            File.WriteAllLines(FilePath, l.ToArray());
            if (File.Exists(LastFile)) File.Delete(LastFile);
        }
    }

    /// Licht of donker. Licht is gewoon Windows; donker kleurt de standaardonderdelen zelf.
    static class Theme
    {
        public static bool Dark;
        public static Color Back { get { return Dark ? Color.FromArgb(32, 33, 36) : SystemColors.Control; } }
        public static Color Field { get { return Dark ? Color.FromArgb(41, 42, 45) : SystemColors.Window; } }
        public static Color Text { get { return Dark ? Color.FromArgb(232, 234, 237) : SystemColors.ControlText; } }
        public static Color Dim { get { return Dark ? Color.FromArgb(154, 160, 166) : SystemColors.GrayText; } }
        public static Color Error { get { return Dark ? Color.FromArgb(255, 138, 128) : Color.Firebrick; } }
        static readonly Color Line = Color.FromArgb(80, 82, 87), Hot = Color.FromArgb(62, 64, 70);

        public static void Set(string name)
        {
            Dark = name == "dark" || name != "light" && SystemDark();
            if (SystemInformation.HighContrast) Dark = false;      // eigen kleuren van de gebruiker gaan voor
        }

        static bool SystemDark()
        {
            try { return Equals(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1), 0); }
            catch (Exception) { return false; }
        }

        public static void Apply(Form f)
        {
            if (!Dark) return;
            f.BackColor = Back; f.ForeColor = Text;
            WithHandle(f, delegate { int on = 1; try { Native.DwmSetWindowAttribute(f.Handle, 20, ref on, 4); } catch (Exception) { } });
            foreach (Control c in f.Controls) Paint(c);
        }

        static void WithHandle(Control c, Action a)
        {
            if (!Volumes.Windows) return;
            if (c.IsHandleCreated) a();
            c.HandleCreated += delegate { a(); };
        }

        static void Paint(Control c)
        {
            var strip = c as ToolStrip; var b = c as Button; var combo = c as ComboBox; var l = c as ListView; var t = c as TextBoxBase;
            if (strip != null) { Menu(strip); return; }
            if (b != null) { b.FlatStyle = FlatStyle.Flat; b.BackColor = Hot; b.ForeColor = Text; b.FlatAppearance.BorderColor = Line; }
            else if (combo != null) { combo.FlatStyle = FlatStyle.Flat; combo.BackColor = Field; combo.ForeColor = Text; }
            else if (t != null) { t.BackColor = t.ReadOnly && t.BorderStyle == BorderStyle.None ? Back : Field; t.ForeColor = Text; if (t.BorderStyle == BorderStyle.Fixed3D) t.BorderStyle = BorderStyle.FixedSingle; }
            else if (c is ListBox || c is TreeView || l != null) { c.BackColor = Field; c.ForeColor = Text; }
            else if (c is SplitContainer) c.BackColor = Line;
            else if (c is Panel) c.BackColor = Back;
            if (c is TreeView || c is ListView || c is TextBox || c is ListBox) WithHandle(c, delegate { Native.SetWindowTheme(c.Handle, "DarkMode_Explorer", null); });
            var tv = c as TreeView;
            if (tv != null)     // zonder focus zou de gekozen regel lichte tekst op lichte achtergrond krijgen
            {
                tv.HideSelection = true; tv.FullRowSelect = false; tv.DrawMode = TreeViewDrawMode.OwnerDrawText;
                tv.DrawNode += delegate(object s, DrawTreeNodeEventArgs e)
                {
                    if (e.Bounds.Width == 0) return;
                    using (var back = new SolidBrush(e.Node == tv.SelectedNode ? Line : Field)) e.Graphics.FillRectangle(back, e.Bounds);
                    TextRenderer.DrawText(e.Graphics, e.Node.Text, tv.Font, e.Bounds, Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                };
            }
            if (l != null)
            {
                l.HideSelection = true;
                WithHandle(l, delegate { Native.SetWindowTheme(Native.SendMessage(l.Handle, 0x101F, IntPtr.Zero, null), "DarkMode_ItemsView", null); });     // LVM_GETHEADER
                l.OwnerDraw = true;       // de kolomkoppen blijven anders licht
                l.DrawItem += delegate(object s, DrawListViewItemEventArgs e) { e.DrawDefault = true; };
                l.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e) { e.DrawDefault = true; };
                l.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
                {
                    using (var back = new SolidBrush(Back)) e.Graphics.FillRectangle(back, e.Bounds);
                    using (var pen = new Pen(Line)) { e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + 3, e.Bounds.Right - 1, e.Bounds.Bottom - 4); e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1); }
                    Rectangle r = e.Bounds; r.Inflate(-5, 0);
                    TextRenderer.DrawText(e.Graphics, e.Header.Text, l.Font, r, Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                        | (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left));
                };
            }
            foreach (Control k in c.Controls) Paint(k);
        }

        public static void Menu(ToolStrip s)
        {
            if (!Dark) return;
            s.Renderer = new DarkRenderer(); s.BackColor = Back; s.ForeColor = Text;
        }

        class DarkRenderer : ToolStripProfessionalRenderer
        {
            public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = !e.Item.Enabled ? Dim : e.Item.ForeColor == Error ? Error : Theme.Text;
                base.OnRenderItemText(e);
            }
        }

        class DarkColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Field; } }
            public override Color ImageMarginGradientBegin { get { return Field; } }
            public override Color ImageMarginGradientMiddle { get { return Field; } }
            public override Color ImageMarginGradientEnd { get { return Field; } }
            public override Color MenuBorder { get { return Line; } }
            public override Color MenuItemBorder { get { return Line; } }
            public override Color MenuItemSelected { get { return Hot; } }
            public override Color MenuItemSelectedGradientBegin { get { return Hot; } }
            public override Color MenuItemSelectedGradientEnd { get { return Hot; } }
            public override Color MenuItemPressedGradientBegin { get { return Field; } }
            public override Color MenuItemPressedGradientMiddle { get { return Field; } }
            public override Color MenuItemPressedGradientEnd { get { return Field; } }
            public override Color MenuStripGradientBegin { get { return Back; } }
            public override Color MenuStripGradientEnd { get { return Back; } }
            public override Color StatusStripGradientBegin { get { return Back; } }
            public override Color StatusStripGradientEnd { get { return Back; } }
            public override Color SeparatorDark { get { return Line; } }
            public override Color SeparatorLight { get { return Field; } }
        }
    }

    class FastList : ListView
    {
        public FastList() { DoubleBuffered = true; }
    }

    class MainForm : Form
    {
        Catalog cat = new Catalog();     // alle geladen schijven; elke schijf heeft haar eigen bestand en sleutel
        Dictionary<string, CatalogKey> keys = new Dictionary<string, CatalogKey>();    // ontgrendelde sleutels
        List<string> locked = new List<string>();      // versleutelde bestanden die niet geopend zijn
        List<string> missing = new List<string>();     // bestanden buiten de vaste map die er nu niet zijn
        Dictionary<uint, string> online = new Dictionary<uint, string>();
        Icons icons;
        readonly Settings settings = new Settings();
        public Session Next;
        readonly TextBox search = new TextBox();
        readonly ComboBox type = new ComboBox(), size = new ComboBox(), scope = new ComboBox();
        readonly Button clear = new Button(), add = new Button();
        readonly TreeView tree = new TreeView();
        readonly FastList list = new FastList();
        readonly SplitContainer split = new SplitContainer();
        readonly Label empty = new Label();
        ScanBar scanBar;
        readonly ToolStripStatusLabel status = new ToolStripStatusLabel(), info = new ToolStripStatusLabel();
        readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer(), devices = new System.Windows.Forms.Timer();
        ToolStripMenuItem mScan, mErr;
        List<Row> rows = new List<Row>();
        int sortCol; bool sortDesc;
        bool searching, updating;
        volatile int generation;
        static readonly long[] Sizes = { 0, 1L << 20, 10L << 20, 100L << 20, 1L << 30, 4L << 30 };
        static readonly string[] Columns = { "Naam", "Grootte", "Gewijzigd", "Map", "Schijf" };

        static string AppDir { get { return Settings.Dir; } }
        public MainForm(string open, Session session, string addDrive)
        {
            Text = "Mr.index";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1100, 660);
            MinimumSize = new Size(720, 400);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
            using (Graphics g = CreateGraphics()) icons = new Icons(g.DpiX / 96f);

            BuildLayout();
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (Next != null) return;
                if (scanBar.Busy)
                    using (var q = new QuestionForm("Mr.index", Lang.T("Er wordt nog geïndexeerd.\n\nAls je nu afsluit, wordt de index waar hij mee bezig is niet bewaard."), "Verder indexeren", "Stoppen en afsluiten"))
                    {
                        q.ShowDialog(this);
                        if (q.Answer != 1) { e.Cancel = true; return; }
                        scanBar.StopAll();
                    }
                if (!MayDiscard()) e.Cancel = true;
            };
            debounce.Interval = 180;
            debounce.Tick += delegate { debounce.Stop(); Refill(); };
            devices.Interval = 1200;
            devices.Tick += delegate { devices.Stop(); CheckOnline(); };
            if (session != null) { StartPosition = FormStartPosition.Manual; Bounds = session.Bounds; }
            Shown += delegate
            {
                if (session == null) { Start(open); if (addDrive != null) AddDisk(addDrive); return; }
                cat = session.Cat; keys = session.Keys; locked = session.Locked; missing = session.Missing;
                Rebuild(null, 0); CheckOnline(); search.Focus();
            };
        }

        void BuildLayout()
        {
            var menu = new MenuStrip();
            var mCat = new ToolStripMenuItem(Lang.T("&Catalogus"));
            Item(mCat, "Index &openen...", Keys.Control | Keys.O, delegate { OpenCatalog(); });
            Item(mCat, "&Versleuteling...", Keys.None, delegate { EditEncryption(); });
            Item(mCat, "&Instellingen...", Keys.None, delegate { EditSettings(); });
            // Rechtstreeks in het menu, naast het instellingenvenster; "Language" erbij voor wie de huidige taal niet leest.
            var mLang = new ToolStripMenuItem(Lang.T("Taal") + (Lang.Code == "en" ? "" : " (Language)"));
            Choice(mLang, Lang.T("Automatisch (taal van het systeem)"), settings.Language == "", delegate { ChangeLook("", settings.Theme); });
            for (int i = 0; i < Lang.Codes.Length; i++) { string code = Lang.Codes[i]; Choice(mLang, Lang.Names[i], settings.Language == code, delegate { ChangeLook(code, settings.Theme); }); }
            var mTheme = new ToolStripMenuItem(Lang.T("Thema"));
            Choice(mTheme, Lang.T("Automatisch (zoals het systeem)"), settings.Theme == "", delegate { ChangeLook(settings.Language, ""); });
            Choice(mTheme, Lang.T("Licht"), settings.Theme == "light", delegate { ChangeLook(settings.Language, "light"); });
            Choice(mTheme, Lang.T("Donker"), settings.Theme == "dark", delegate { ChangeLook(settings.Language, "dark"); });
            mCat.DropDownItems.Add(mLang); mCat.DropDownItems.Add(mTheme);
            mCat.DropDownItems.Add(new ToolStripSeparator());
            Item(mCat, "Lijst &exporteren naar CSV...", Keys.Control | Keys.E, delegate { Export(); });
            mCat.DropDownItems.Add(new ToolStripSeparator());
            Item(mCat, "A&fsluiten", Keys.None, delegate { Close(); });
            var mDisk = new ToolStripMenuItem(Lang.T("&Schijf"));
            Item(mDisk, "&Toevoegen...", Keys.Control | Keys.T, delegate { AddDisk(null); });
            mScan = Item(mDisk, "&Index bijwerken", Keys.F5, delegate { Rescan(); });
            Item(mDisk, "&Alle aangesloten schijven bijwerken", Keys.Shift | Keys.F5, delegate { RescanAll(); });
            Item(mDisk, "&Eigenschappen...", Keys.F2, delegate { EditDisk(); });
            Item(mDisk, "&Kopie bewaren als...", Keys.None, delegate { CopyAs(); });
            mErr = Item(mDisk, "&Leesfouten bekijken...", Keys.None, delegate { ShowErrors(); });
            mDisk.DropDownItems.Add(new ToolStripSeparator());
            Item(mDisk, "&Verwijderen uit catalogus...", Keys.None, delegate { DeleteDisk(); });
            mDisk.DropDownOpening += delegate { UpdateMenu(); };
            var mHelp = new ToolStripMenuItem(Lang.T("&Help"));
            Item(mHelp, "&Zoektips", Keys.F1, delegate { Tips(); });
            Item(mHelp, "&Over Mr.index", Keys.None, delegate { using (var s = new SplashForm(0)) s.ShowDialog(this); });
            menu.Items.AddRange(new ToolStripItem[] { mCat, mDisk, mHelp });

            var bar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 6, RowCount = 1, Padding = new Padding(6, 6, 6, 6) };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            add.Text = Lang.T("Schijf toevoegen..."); add.AutoSize = true; add.Padding = new Padding(6, 1, 6, 1);
            add.Click += delegate { AddDisk(null); };
            search.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            search.TextChanged += delegate { Later(); };
            search.HandleCreated += delegate { if (Volumes.Windows) Native.SendMessage(search.Handle, 0x1501, (IntPtr)1, Lang.T("Zoeken in alle schijven, bv.  vakantie *.jpg")); };
            Combo(type, 130, FileTypes.Names);
            Combo(size, 135, "Elke grootte", "> 1 MB", "> 10 MB", "> 100 MB", "> 1 GB", "> 4 GB");
            Combo(scope, 170, "Alle schijven");
            clear.Text = Lang.T("Wissen"); clear.AutoSize = true; clear.Click += delegate { ClearSearch(); search.Focus(); };
            Control[] cs = { add, search, type, size, scope, clear };
            for (int i = 0; i < cs.Length; i++) { if (cs[i] != search) cs[i].Anchor = AnchorStyles.Left; bar.Controls.Add(cs[i], i, 0); }

            tree.Dock = DockStyle.Fill; tree.BackColor = Theme.Field; tree.HideSelection = false; tree.ImageList = icons.List; tree.BorderStyle = BorderStyle.None;
            tree.ShowLines = false; tree.FullRowSelect = true; tree.ShowRootLines = true; tree.ShowNodeToolTips = true;
            tree.BeforeExpand += delegate(object s, TreeViewCancelEventArgs e) { Fill(e.Node); };
            tree.AfterSelect += delegate { if (!updating) { ClearSearch(); Refill(); } };
            tree.NodeMouseClick += delegate(object s, TreeNodeMouseClickEventArgs e) { if (e.Button == MouseButtons.Right || searching) { if (tree.SelectedNode == e.Node && searching) { ClearSearch(); Refill(); } else tree.SelectedNode = e.Node; } };
            tree.NodeMouseDoubleClick += delegate(object s, TreeNodeMouseClickEventArgs e) { if (e.Node.Tag is string) BeginInvoke((MethodInvoker)delegate { Unlock(CurrentLocked()); }); };
            tree.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter && CurrentLocked() != null) { e.SuppressKeyPress = true; BeginInvoke((MethodInvoker)delegate { Unlock(CurrentLocked()); }); } };
            var tm = new ContextMenuStrip();
            ToolStripItem t1 = tm.Items.Add(Lang.T("Index bijwerken"), null, delegate { Rescan(); });
            ToolStripItem t2 = tm.Items.Add(Lang.T("Eigenschappen..."), null, delegate { EditDisk(); });
            ToolStripItem t3 = tm.Items.Add(Lang.T("Leesfouten bekijken..."), null, delegate { ShowErrors(); });
            ToolStripItem t4 = tm.Items.Add(Lang.T("Verwijderen uit catalogus..."), null, delegate { DeleteDisk(); });
            tm.Opening += delegate { Disk d = CurrentDisk(); t1.Enabled = t2.Enabled = t4.Enabled = d != null; t3.Enabled = d != null && d.ErrorCount > 0; };
            Theme.Menu(tm); tree.ContextMenuStrip = tm;

            list.Dock = DockStyle.Fill; list.View = View.Details; list.VirtualMode = true; list.FullRowSelect = true; list.HideSelection = false;
            list.SmallImageList = icons.List; list.BorderStyle = BorderStyle.None; list.MultiSelect = false; list.AllowColumnReorder = true; list.ShowItemToolTips = true;
            int[] w = { 270, 80, 120, 215, 115 };
            for (int i = 0; i < Columns.Length; i++) list.Columns.Add(Lang.T(Columns[i]), (int)(w[i] * icons.Scale), i == 1 ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            Headers();
            list.RetrieveVirtualItem += delegate(object s, RetrieveVirtualItemEventArgs e) { e.Item = MakeItem(e.ItemIndex); };
            list.ColumnClick += delegate(object s, ColumnClickEventArgs e)
            {
                if (sortCol == e.Column) sortDesc = !sortDesc; else { sortCol = e.Column; sortDesc = e.Column == 1 || e.Column == 2; }
                Headers();
                Cursor = Cursors.WaitCursor;
                Sort(rows, sortCol, sortDesc); list.Invalidate();
                Cursor = Cursors.Default;
            };
            list.ItemActivate += delegate { Activate(Selected()); };
            list.SelectedIndexChanged += delegate { ShowInfo(); };
            var lm = new ContextMenuStrip();
            ToolStripItem l1 = lm.Items.Add(Lang.T("Tonen in Verkenner"), null, delegate { Explore(Selected(), false); });
            ToolStripItem l2 = lm.Items.Add(Lang.T("Openen"), null, delegate { Explore(Selected(), true); });
            ToolStripItem l3 = lm.Items.Add(Lang.T("Ga naar map in catalogus"), null, delegate { Row? r = Selected(); if (r != null) GoTo(r.Value.D, r.Value.I == 0 ? 0 : r.Value.D.Entries[r.Value.I].Parent, r.Value.I); });
            ToolStripItem l4 = lm.Items.Add(Lang.T("Pad kopiëren"), null, delegate { Row? r = Selected(); if (r != null) try { Clipboard.SetText(CatPath(r.Value)); } catch (ExternalException) { } });
            lm.Opening += delegate { Row? r = Selected(); l1.Enabled = l3.Enabled = l4.Enabled = r != null; l2.Enabled = r != null && !r.Value.D.Entries[r.Value.I].InArchive; };
            Theme.Menu(lm); list.ContextMenuStrip = lm;

            empty.Dock = DockStyle.Fill; empty.TextAlign = ContentAlignment.MiddleCenter; empty.BackColor = Theme.Field; empty.ForeColor = Theme.Dim;
            split.Dock = DockStyle.Fill; split.FixedPanel = FixedPanel.Panel1; split.Size = new Size(1100, 500); split.SplitterDistance = 270;
            split.Panel1.Controls.Add(tree); split.Panel2.Controls.Add(list); split.Panel2.Controls.Add(empty);
            empty.BringToFront();

            var sb = new StatusStrip();
            status.Spring = true; status.TextAlign = ContentAlignment.MiddleLeft;
            sb.Items.Add(status); sb.Items.Add(info);
            scanBar = new ScanBar(this, icons.Scale);
            Controls.Add(split); Controls.Add(bar); Controls.Add(scanBar); Controls.Add(menu); Controls.Add(sb);
            MainMenuStrip = menu;
            Theme.Apply(this);
        }

        static void Choice(ToolStripMenuItem m, string text, bool on, EventHandler h) { m.DropDownItems.Add(new ToolStripMenuItem(text, null, h) { Checked = on }); }

        static ToolStripMenuItem Item(ToolStripMenuItem m, string text, Keys k, EventHandler h)
        {
            var i = new ToolStripMenuItem(Lang.T(text), null, h);
            if (k != Keys.None) i.ShortcutKeys = k;
            m.DropDownItems.Add(i);
            return i;
        }

        void Combo(ComboBox c, int width, params string[] items)
        {
            c.DropDownStyle = ComboBoxStyle.DropDownList; c.Width = width; foreach (string s in items) c.Items.Add(Lang.T(s)); c.SelectedIndex = 0;
            c.SelectedIndexChanged += delegate { if (!updating) Later(); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Volumes.Windows && !Theme.Dark) { Native.SetWindowTheme(tree.Handle, "explorer", null); Native.SetWindowTheme(list.Handle, "explorer", null); }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x219) { devices.Stop(); devices.Start(); }   // schijf aangesloten of verwijderd
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            if (k == (Keys.Control | Keys.F)) { search.Focus(); search.SelectAll(); return true; }
            if (k == Keys.Escape && searching) { ClearSearch(); Refill(); return true; }
            if (k == Keys.Down && search.Focused && rows.Count > 0) { list.Focus(); Select(0); return true; }
            if (k == Keys.Back && list.Focused && tree.SelectedNode != null && tree.SelectedNode.Parent != null) { tree.SelectedNode = tree.SelectedNode.Parent; return true; }
            return base.ProcessCmdKey(ref msg, k);
        }

        // -------------------------------------------------------------- indexbestanden

        List<Disk> Dirty { get { return cat.Disks.FindAll(delegate(Disk d) { return d.Dirty; }); } }

        /// De sleutel voor nieuwe indexen: die van de indexen die al versleuteld zijn.
        CatalogKey LibraryKey { get { Disk k = cat.Disks.Find(delegate(Disk d) { return d.Key != null; }); CatalogKey own; return k != null ? k.Key : keys.TryGetValue(settings.Encrypt, out own) ? own : null; } }

        bool InMain(string path) { return IndexFile.Same(Path.GetDirectoryName(path), settings.Catalogs.TrimEnd('\\')); }
        static string Names(List<Disk> l) { return string.Join(", ", l.ConvertAll(delegate(Disk d) { return d.Name; }).ToArray()); }

        void Start(string open)
        {
            string previous = null, docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments).TrimEnd('\\');
            var files = new List<string>();
            bool first = settings.Format == "1";     // eenmalig: wat je daarna zelf kiest, blijft staan
            if (first && docs.Length > 0 && IndexFile.Same(settings.Catalogs.TrimEnd('\\'), docs))      // tot en met versie 1.6 los tussen de documenten
            {
                previous = docs; files.AddRange(IndexFile.InFolder(docs));
                settings.Catalogs = Path.Combine(docs, "Mr.index");
            }
            if (first) { settings.Format = "2"; SaveSettings(); }
            files.AddRange(IndexFile.InFolder(settings.Catalogs));
            foreach (string p in settings.Extra) if (File.Exists(p) || File.Exists(Catalog.NewName(p))) files.Add(p); else missing.Add(p);
            if (open != null) files.Add(open);
            LoadFiles(files);
            if (previous != null) FolderChanged(previous, Lang.T("Mr.index gebruikt voortaan een eigen map: {0}", settings.Catalogs) + "\n\n");
            if (missing.Count > 0)
                using (var f = new QuestionForm("Mr.index", Lang.T("Deze indexbestanden zijn er niet meer:\n{0}", string.Join("\n", missing.ToArray())), "Sluiten", "Niet meer zoeken"))
                {
                    f.ShowDialog(this);
                    if (f.Answer == 1) { missing.Clear(); Remember(); }
                }
            CheckOnline();
            search.Focus();
        }

        /// Opent indexbestanden, en vraagt hoogstens een keer per sleutel om het wachtwoord.
        void LoadFiles(List<string> files)
        {
            var errors = new List<string>(); var skip = new List<string>(); var seen = new List<string>();
            Disk only = null; int found = 0;
            Cursor = Cursors.WaitCursor;
            foreach (string f0 in files)
            {
                string p = Catalog.NewName(Path.GetFullPath(f0));
                if (seen.Exists(delegate(string x) { return IndexFile.Same(x, p); }) || cat.Disks.Exists(delegate(Disk d) { return IndexFile.Same(d.File, p); })) continue;
                seen.Add(p);
                while (true)
                    try
                    {
                        List<Disk> l = IndexFile.Open(p, keys);
                        cat.Disks.AddRange(l); locked.Remove(p);
                        found += l.Count; if (l.Count > 0) only = l[0];
                        break;
                    }
                    catch (KeyNeededException ex)
                    {
                        if (!skip.Contains(ex.KeyId))
                        {
                            Cursor = Cursors.Default;
                            using (var f = new OpenKeyForm(p, ex.KeyId, KeyPath(ex.KeyId), settings.KeyFolder))
                                if (f.ShowDialog(this) == DialogResult.OK) { keys[ex.KeyId] = f.Key; RememberKey(f.Key); Cursor = Cursors.WaitCursor; continue; }
                            Cursor = Cursors.WaitCursor;
                            skip.Add(ex.KeyId);
                        }
                        if (!locked.Contains(p)) locked.Add(p);
                        break;
                    }
                    catch (Exception ex)
                    {
                        errors.Add(p + ": " + ex.Message + (File.Exists(p + ".bak") ? " (" + Lang.T("Er staat nog een vorige versie naast: {0}", Path.GetFileName(p) + ".bak") + ")" : ""));
                        break;
                    }
            }
            Cursor = Cursors.Default;
            Remember();
            Rebuild(files.Count == 1 && found == 1 ? only : null, 0);
            if (errors.Count > 0) Warn("Niet alle indexen konden geopend worden:\n\n{0}", string.Join("\n\n", errors.ToArray()));
        }

        /// Onthoudt welke indexbestanden buiten de vaste map staan.
        void Remember()
        {
            var extra = new List<string>();
            foreach (Disk d in cat.Disks) if (!InMain(d.File)) extra.Add(d.File);
            foreach (string p in locked) if (!InMain(p)) extra.Add(p);
            extra.AddRange(missing);
            string encrypt = settings.Encrypt.Length == 0 && LibraryKey != null ? LibraryKey.Id : settings.Encrypt;
            if (encrypt == settings.Encrypt && string.Join("|", extra.ToArray()) == string.Join("|", settings.Extra.ToArray()) && File.Exists(Path.Combine(AppDir, "instellingen.txt"))) return;
            settings.Extra = extra; settings.Encrypt = encrypt;
            SaveSettings();
        }

        void SaveSettings()
        {
            try { settings.Save(); } catch (Exception ex) { Warn("Opslaan is mislukt:\n{0}", ex.Message); }
        }

        bool Save(List<Disk> disks, bool keepBackup = true)
        {
            foreach (Disk d in disks) d.Dirty = true;
            bool ok = true;
            foreach (Disk d in disks)
            {
                bool force = false;
                while (d.Dirty)
                {
                    Cursor = Cursors.WaitCursor;
                    try { IndexFile.Save(d, keepBackup, force); Cursor = Cursors.Default; continue; }
                    catch (ChangedException)
                    {
                        Cursor = Cursors.Default;
                        if (Ask("Het catalogusbestand is intussen door een ander venster of programma gewijzigd:\n{0}\n\nToch overschrijven met deze versie?", d.File)) { force = true; continue; }
                    }
                    catch (Exception ex) { Cursor = Cursors.Default; Warn("Opslaan is mislukt:\n{0}\n\nKies een andere plaats.", ex.Message); }
                    string p = ChoosePlace("Index bewaren als", d.File, d);
                    if (p == null) { ok = false; break; }
                    d.File = p; force = true;
                }
            }
            Remember(); Title(); ShowInfo();
            return ok;
        }
        bool Save(Disk d) { return Save(new List<Disk> { d }); }

        /// Vraagt het eerst als er nog iets niet bewaard is. Geeft false als de gebruiker annuleert.
        bool MayDiscard()
        {
            if (Dirty.Count == 0) return true;
            using (var f = new UnsavedForm(Names(Dirty)))
            {
                f.ShowDialog(this);
                return f.Answer == DialogResult.No || f.Answer == DialogResult.Yes && Save(Dirty);
            }
        }

        /// Waarom mag een index niet op deze plaats? null als het wel mag.
        string PlaceProblem(string path, Disk disk)
        {
            string dir = Path.GetDirectoryName(path);
            if (Places.Inside(dir, settings.KeyFolder)) return Lang.T("Dit is de map voor sleutelbestanden. Bewaar catalogi en sleutels apart.");
            if (cat.Disks.Exists(delegate(Disk d) { return d != disk && IndexFile.Same(d.File, path); })) return Lang.T("Dat bestand hoort al bij een andere schijf.");
            foreach (CatalogKey k in keys.Values) { string s = Places.CatalogProblem(dir, Path.GetDirectoryName(k.FilePath)); if (s != null) return s; }
            return Places.CatalogProblem(dir, settings.KeyFolder);
        }

        internal string ChoosePlace(string title, string start, Disk disk)
        {
            using (var d = new SaveFileDialog { Title = Lang.T(title), Filter = Lang.T("Mr.index-catalogus") + " (*.mrindex)|*.mrindex", DefaultExt = "mrindex", InitialDirectory = Path.GetDirectoryName(start), FileName = Path.GetFileName(start) })
                while (true)
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return null;
                    string problem = PlaceProblem(d.FileName, disk);
                    if (problem == null) return d.FileName;
                    Warn("{0}\n\nKies een andere map.", problem);
                }
        }

        void CopyAs()
        {
            Disk d = CurrentDisk();
            if (d == null) { Warn("Kies eerst links een schijf."); return; }
            string p = ChoosePlace("Kopie bewaren als", d.File, null);
            if (p == null) return;
            try { IndexFile.Write(d, p); status.Text = p; } catch (Exception ex) { Warn("Opslaan is mislukt:\n{0}", ex.Message); }
        }

        // Per sleutel-id de laatst gebruikte plaats van het sleutelbestand.
        static string KeysFile { get { return Path.Combine(AppDir, "sleutels.txt"); } }
        static string KeyPath(string id)
        {
            try { foreach (string l in File.ReadAllLines(KeysFile)) if (l.StartsWith(id + "\t") && File.Exists(l.Substring(id.Length + 1))) return l.Substring(id.Length + 1); }
            catch (Exception) { }
            return null;
        }
        static void RememberKey(CatalogKey k)
        {
            try
            {
                Directory.CreateDirectory(AppDir);
                var lines = new List<string>();
                if (File.Exists(KeysFile)) foreach (string l in File.ReadAllLines(KeysFile)) if (!l.StartsWith(k.Id + "\t")) lines.Add(l);
                lines.Add(k.Id + "\t" + k.FilePath);
                File.WriteAllLines(KeysFile, lines.ToArray());
            }
            catch (Exception) { }
        }

        void Info(string s, params object[] a) { MessageBox.Show(this, Lang.T(s, a), "Mr.index", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        bool Ask(string s, params object[] a) { return MessageBox.Show(this, Lang.T(s, a), "Mr.index", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes; }

        /// Versleuteling aanzetten, of als ze al aan staat: wachtwoord wijzigen, uitbreiden of uitzetten.
        void EditEncryption()
        {
            if (locked.Count > 0 && LibraryKey == null && (!Unlock(null) || LibraryKey == null)) return;      // anders zou er een tweede sleutel bij komen
            CatalogKey key = LibraryKey;
            List<Disk> plain = cat.Disks.FindAll(delegate(Disk d) { return d.Key == null; });
            using (var f = new EncryptForm(key, key == null ? "" : Names(plain)))
            {
                DialogResult r = f.ShowDialog(this);
                if (r == DialogResult.OK && key == null) CreateKey(f.Password);
                else if (r == DialogResult.OK)
                {
                    Cursor = Cursors.WaitCursor;
                    try
                    {
                        key.Write(key.FilePath, f.Password);
                        Info("Het wachtwoord is gewijzigd.\n\nVervang ook je reservekopie van het sleutelbestand: een oude kopie werkt nog met het oude wachtwoord.");
                    }
                    catch (Exception ex) { Warn("Wijzigen is mislukt:\n{0}\n\n{1}\n\nHet oude wachtwoord blijft gelden.", key.FilePath, ex.Message); }
                    finally { Cursor = Cursors.Default; }
                }
                else if (r == DialogResult.Yes) { foreach (Disk d in plain) d.Key = key; if (Save(plain, false)) ReadableBackups(); }
                else if (r == DialogResult.No && Ask("Versleuteling uitzetten?\n\nIedereen met deze bestanden kan je indexen dan lezen."))
                {
                    foreach (Disk d in cat.Disks) d.Key = null;
                    settings.Encrypt = ""; SaveSettings();
                    Save(new List<Disk>(cat.Disks), false);
                }
            }
        }

        /// Vorige versies van voor de versleuteling zijn nog gewoon leesbaar: stel voor om ze te wissen.
        void ReadableBackups()
        {
            var folders = new List<string> { settings.Catalogs.TrimEnd('\\') };
            foreach (Disk d in cat.Disks) { string p = Path.GetDirectoryName(d.File); if (!folders.Exists(delegate(string x) { return IndexFile.Same(x, p); })) folders.Add(p); }
            var found = new List<string>();
            foreach (string p in folders) found.AddRange(IndexFile.Backups(p, true));
            if (found.Count == 0) return;
            using (var f = new QuestionForm("Leesbare reservekopieën wissen?", Lang.T("Deze vorige versies zijn niet versleuteld, dus iedereen kan ze nog lezen:\n{0}", string.Join("\n", found.ToArray())), "Laten staan", "Definitief wissen"))
            {
                f.ShowDialog(this);
                if (f.Answer != 1) return;
            }
            try { foreach (string p in found) File.Delete(p); } catch (Exception ex) { Warn("Wissen is mislukt:\n{0}", ex.Message); }
        }

        /// Een nieuwe index moet ook versleuteld worden, dus eerst het wachtwoord als dat nog niet gegeven is. Geeft false als de gebruiker afziet.
        bool UnlockFirst()
        {
            if (LibraryKey != null || settings.Encrypt.Length == 0 && locked.Count == 0) return true;
            if (locked.Count == 0 && settings.Encrypt.Length == 0 || Unlock(null)) return true;
            using (var q = new QuestionForm("Doorgaan zonder versleuteling?", "Zonder het wachtwoord wordt de nieuwe index niet versleuteld. Iedereen met dat bestand kan ze dan lezen.", "Annuleren", "Toch doorgaan"))
            {
                q.ShowDialog(this);
                return q.Answer == 1;
            }
        }

        /// Vraagt het wachtwoord en opent alles wat op slot staat. path: de gekozen index, die daarna getoond wordt.
        internal bool Unlock(string path)
        {
            string name = "Mr.index", id = settings.Encrypt;
            foreach (string p in path != null ? new List<string> { path } : locked)
                try
                {
                    string k = IndexFile.KeyIdOf(p);
                    if (k == null || name != "Mr.index" && k != settings.Encrypt) continue;
                    name = p; id = k;
                    if (k == settings.Encrypt) break;
                }
                catch (Exception) { }
            if (id.Length == 0) return true;
            using (var f = new OpenKeyForm(name, id, KeyPath(id), settings.KeyFolder))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return false;
                keys[id] = f.Key; RememberKey(f.Key);
            }
            LoadFiles(new List<string>(locked));
            Disk d = path == null ? null : cat.Disks.Find(delegate(Disk x) { return IndexFile.Same(x.File, path); });
            if (d != null) GoTo(d, 0, -1);
            CheckOnline();
            return true;
        }

        string KeyProblem(string dir)
        {
            var l = new List<string> { settings.Catalogs };
            foreach (Disk d in cat.Disks) l.Add(Path.GetDirectoryName(d.File));
            return Places.KeyProblem(dir, Application.StartupPath, l.ToArray());
        }

        void CreateKey(string password)
        {
            string path;
            try { Directory.CreateDirectory(settings.KeyFolder); } catch (Exception) { }
            while (true)
            {
                using (var d = new SaveFileDialog { Title = Lang.T("Waar bewaar je het sleutelbestand?"), Filter = Lang.T("Sleutelbestand") + " (*.mrkey)|*.mrkey", DefaultExt = "mrkey", OverwritePrompt = false,
                    InitialDirectory = settings.KeyFolder, FileName = "Mr.index.mrkey" })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    path = d.FileName;
                }
                // Nooit de sleutel van andere indexen overschrijven.
                if (File.Exists(path)) { Warn("Dat bestand bestaat al. Kies een nieuwe naam: het kan de sleutel van een andere catalogus zijn."); continue; }
                string problem = KeyProblem(Path.GetDirectoryName(path));
                if (problem != null) { Warn("{0}\n\nKies een andere map.", problem); continue; }
                break;
            }
            var key = new CatalogKey();
            Cursor = Cursors.WaitCursor;
            try { key.Write(path, password); CatalogKey.Read(path, password); }   // zeker zijn dat de sleutel bruikbaar is voor we versleutelen
            catch (Exception ex) { Warn("Het sleutelbestand kon niet gemaakt worden:\n{0}\n\n{1}", path, ex.Message); return; }
            finally { Cursor = Cursors.Default; }
            keys[key.Id] = key; RememberKey(key);
            foreach (Disk d in cat.Disks) d.Key = key;
            settings.Encrypt = key.Id; SaveSettings();
            if (Save(new List<Disk>(cat.Disks), false))
            {
                ReadableBackups();
                Info("Je indexen zijn versleuteld.\n\nMaak nu een reservekopie van het sleutelbestand, bijvoorbeeld op een USB-stick:\n{0}"
                    + "\n\nStonden ze al in een cloudmap? Dan bewaart die dienst mogelijk nog oudere, leesbare versies. Wis die daar zelf.", path);
            }
        }

        void EditSettings()
        {
            using (var f = new SettingsForm(settings, KeyProblem))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                string previous = settings.Catalogs;
                settings.Catalogs = f.Catalogs; settings.Keys = f.Keys; settings.Splash = f.Splash;
                Remember(); SaveSettings();
                if (!IndexFile.Same(previous, settings.Catalogs)) FolderChanged(previous);
                ChangeLook(f.Language, f.ThemeName);
            }
        }

        void ChangeLook(string language, string theme)
        {
            if (language == settings.Language && theme == settings.Theme) return;
            if (scanBar.Busy) { Info("Wacht tot het indexeren klaar is.\n\nDaarna kun je de taal of het thema wijzigen."); return; }
            settings.Language = language; settings.Theme = theme; SaveSettings();
            Lang.Set(language); Theme.Set(theme);
            // Het venster wordt opnieuw opgebouwd, ook voor de vinkjes in het menu.
            Next = new Session { Cat = cat, Keys = keys, Locked = locked, Missing = missing, Bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds };
            Close();
        }

        /// Andere vaste map: laad wat daar al staat, en stel voor de indexen uit de vorige map te verplaatsen.
        void FolderChanged(string previous, string intro = "")
        {
            List<Disk> old = cat.Disks.FindAll(delegate(Disk d) { return IndexFile.Same(Path.GetDirectoryName(d.File), previous.TrimEnd('\\')); });
            LoadFiles(IndexFile.InFolder(settings.Catalogs));
            List<string> shut = locked.FindAll(delegate(string p) { return IndexFile.Same(Path.GetDirectoryName(p), previous.TrimEnd('\\')); });
            if (old.Count + shut.Count == 0) return;
            using (var f = new QuestionForm("Indexen verplaatsen?", intro + Lang.T("Er staan {0} indexen in de vorige map:\n{1}", old.Count + shut.Count, previous), "Verplaatsen", "Laten staan"))
            {
                f.ShowDialog(this);
                if (f.Answer != 0) return;
                try
                {
                    foreach (Disk d in old) IndexFile.Move(d, IndexFile.FreePath(settings.Catalogs, Path.GetFileNameWithoutExtension(d.File)));
                    Directory.CreateDirectory(settings.Catalogs);
                    foreach (string p in shut)       // vergrendeld: het bestand zelf verplaatsen kan wel
                    {
                        string to = IndexFile.FreePath(settings.Catalogs, Path.GetFileNameWithoutExtension(p));
                        File.Move(p, to); locked[locked.IndexOf(p)] = to;
                    }
                    foreach (string p in IndexFile.Backups(previous, false)) { string to = Path.Combine(settings.Catalogs, Path.GetFileName(p)); if (!File.Exists(to)) File.Move(p, to); }
                }
                catch (Exception ex) { Warn("Opslaan is mislukt:\n{0}", ex.Message); }
                Remember(); Title(); ShowInfo();
            }
        }

        void OpenCatalog()
        {
            using (var d = new OpenFileDialog { Title = Lang.T("Index openen"), Multiselect = true, Filter = Lang.T("Mr.index-catalogus") + " (*.mrindex)|*.mrindex;*.dcat", InitialDirectory = settings.Catalogs })
                if (d.ShowDialog(this) == DialogResult.OK) { LoadFiles(new List<string>(d.FileNames)); CheckOnline(); }
        }

        void Title() { Text = "Mr.index" + (LibraryKey != null ? " (" + Lang.T("versleuteld") + ")" : "") + (Dirty.Count > 0 ? " - " + Lang.T("NIET BEWAARD") : ""); }
        void Warn(string s, params object[] a) { MessageBox.Show(this, Lang.T(s, a), "Mr.index", MessageBoxButtons.OK, MessageBoxIcon.Warning); }

        // -------------------------------------------------------------- boom

        /// Bouwt de boom opnieuw op en selecteert een schijf (null = alle schijven).
        void Rebuild(Disk select, int index)
        {
            generation++;
            updating = true;
            tree.BeginUpdate(); tree.Nodes.Clear();
            var root = new TreeNode(Lang.T("Alle schijven")) { ImageKey = "all", SelectedImageKey = "all" };
            tree.Nodes.Add(root);
            cat.Disks.Sort(delegate(Disk a, Disk b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
            foreach (Disk d in cat.Disks) root.Nodes.Add(DiskNode(d));
            var shut = new List<string>(locked); shut.Sort(StringComparer.CurrentCultureIgnoreCase);
            foreach (string p in shut) root.Nodes.Add(new TreeNode(Path.GetFileNameWithoutExtension(p)) { Tag = p, ImageKey = "lock", SelectedImageKey = "lock", ToolTipText = Lang.T("vergrendeld") });
            search.Enabled = type.Enabled = size.Enabled = scope.Enabled = cat.Disks.Count > 0 || locked.Count == 0;      // alles op slot: er valt niets te zoeken
            root.Expand();
            object old = scope.SelectedIndex > 0 ? scope.SelectedItem : null;
            scope.Items.Clear(); scope.Items.Add(Lang.T("Alle schijven"));
            foreach (Disk d in cat.Disks) scope.Items.Add(new DiskItem(d));
            scope.SelectedIndex = 0;
            if (old != null) for (int i = 1; i < scope.Items.Count; i++) if (((DiskItem)scope.Items[i]).D == ((DiskItem)old).D) scope.SelectedIndex = i;
            tree.EndUpdate();
            tree.SelectedNode = root;
            updating = false;
            Title();
            if (select != null) GoTo(select, index, -1); else { ClearSearch(); Refill(); }
        }

        class DiskItem { public Disk D; public DiskItem(Disk d) { D = d; } public override string ToString() { return D.Name; } }

        string DiskIcon(Disk d) { return (IsOnline(d) ? "disk-on" : "disk-off") + (d.ErrorCount > 0 ? "-err" : ""); }
        internal static string Incomplete(Disk d) { return Lang.T("ONVOLLEDIG: {0}", ErrText(d)); }

        TreeNode DiskNode(Disk d)
        {
            string key = DiskIcon(d);
            var n = new TreeNode(d.Name + (d.Location.Length > 0 ? "  (" + d.Location + ")" : "") + (d.ErrorCount > 0 ? "  - " + Lang.T("onvolledig") : "")) { ToolTipText = d.ErrorCount > 0 ? Incomplete(d) : "", Tag = new Row(d, 0), ImageKey = key, SelectedImageKey = key };
            Dummy(n);
            return n;
        }

        static void Dummy(TreeNode n)
        {
            Row r = (Row)n.Tag;
            foreach (int c in r.D.Children(r.I)) if (r.D.Entries[c].HasChildren) { n.Nodes.Add(new TreeNode("...")); return; }
        }

        void Fill(TreeNode n)
        {
            if (n.Nodes.Count != 1 || n.Nodes[0].Tag != null) return;
            Row r = (Row)n.Tag;
            var kids = new List<int>();
            foreach (int c in r.D.Children(r.I)) if (r.D.Entries[c].HasChildren) kids.Add(c);
            Entry[] es = r.D.Entries;
            kids.Sort(delegate(int a, int b) { return string.Compare(es[a].Name, es[b].Name, StringComparison.CurrentCultureIgnoreCase); });
            var nodes = new List<TreeNode>();
            foreach (int c in kids)
            {
                string key = icons.Key(ref es[c]);
                var k = new TreeNode(es[c].Name) { Tag = new Row(r.D, c), ImageKey = key, SelectedImageKey = key };
                Dummy(k); nodes.Add(k);
            }
            tree.BeginUpdate(); n.Nodes.Clear(); n.Nodes.AddRange(nodes.ToArray()); tree.EndUpdate();
        }

        /// Opent een map in de boom en selecteert daarin eventueel een item.
        void GoTo(Disk d, int dir, int item)
        {
            ClearSearch();
            var chain = new List<int>();
            for (int k = dir; k > 0; k = d.Entries[k].Parent) chain.Add(k);
            chain.Reverse();
            TreeNode n = null;
            foreach (TreeNode x in tree.Nodes[0].Nodes) if (x.Tag is Row && ((Row)x.Tag).D == d) n = x;
            if (n == null) return;
            foreach (int c in chain)
            {
                Fill(n); n.Expand();
                foreach (TreeNode x in n.Nodes) if (((Row)x.Tag).I == c) { n = x; break; }
            }
            updating = true; tree.SelectedNode = n; updating = false;
            n.EnsureVisible();
            Refill();
            if (item >= 0) for (int i = 0; i < rows.Count; i++) if (rows[i].I == item) { list.Focus(); Select(i); break; }
        }

        internal bool Searching { get { return searching; } }
        internal List<Disk> Disks { get { return cat.Disks; } }
        internal string OnlineAt(Disk d) { string r; return online.TryGetValue(d.Serial, out r) && d.Serial != 0 ? r : null; }
        internal void Update(bool all) { if (all) RescanAll(); else Rescan(); }

        internal Disk CurrentDisk()
        {
            TreeNode n = tree.SelectedNode;
            if (!searching && n != null && n.Tag == null) { Row? r = Selected(); return r == null ? null : r.Value.D; }
            return n == null || !(n.Tag is Row) ? null : ((Row)n.Tag).D;
        }
        internal string CurrentLocked() { TreeNode n = tree.SelectedNode; return n == null ? null : n.Tag as string; }
        internal List<string> Locked { get { return locked; } }

        bool IsOnline(Disk d) { return d.Serial != 0 && online.ContainsKey(d.Serial); }

        void CheckOnline()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                Dictionary<uint, string> m;
                try { m = Volumes.Online(); } catch (Exception) { return; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        online = m;
                        if (tree.Nodes.Count == 0) return;
                        foreach (TreeNode n in tree.Nodes[0].Nodes) if (n.Tag is Row) n.ImageKey = n.SelectedImageKey = DiskIcon(((Row)n.Tag).D);
                        list.Invalidate();
                        scanBar.ShowIdle();
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        // -------------------------------------------------------------- lijst en zoeken

        void Later() { if (updating) return; debounce.Stop(); debounce.Start(); }

        void ClearSearch()
        {
            updating = true;
            search.Text = ""; type.SelectedIndex = 0; size.SelectedIndex = 0; if (scope.Items.Count > 0) scope.SelectedIndex = 0;
            updating = false;
            debounce.Stop();
        }

        void Refill()
        {
            var q = new Query { Text = search.Text, Type = type.SelectedIndex, MinSize = Sizes[size.SelectedIndex] };
            var di = scope.SelectedItem as DiskItem;
            q.Only = di == null ? null : di.D;
            int gen = ++generation;
            searching = !q.IsEmpty;
            clear.Enabled = searching || di != null;
            if (!searching)
            {
                var r = new List<Row>();
                TreeNode n = tree.SelectedNode;
                if (n != null && n.Tag is string) { }
                else if (n == null || n.Tag == null) foreach (Disk d in cat.Disks) r.Add(new Row(d, 0));
                else { Row x = (Row)n.Tag; foreach (int c in x.D.Children(x.I)) r.Add(new Row(x.D, c)); }
                Sort(r, sortCol, sortDesc);
                Show(r);
                return;
            }
            status.Text = Lang.T("Zoeken...");
            Disk[] disks = cat.Disks.ToArray();
            int col = sortCol; bool desc = sortDesc;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Row> r = Search.Run(disks, q, delegate { return gen != generation; });
                if (r == null) return;
                Sort(r, col, desc);
                try { BeginInvoke((MethodInvoker)delegate { if (gen == generation) { if (col != sortCol || desc != sortDesc) Sort(r, sortCol, sortDesc); Show(r); } }); }
                catch (InvalidOperationException) { }
            });
        }

        void Show(List<Row> r)
        {
            list.SelectedIndices.Clear();
            rows = r;
            list.VirtualListSize = r.Count;
            if (r.Count > 0) list.EnsureVisible(0);
            list.Invalidate();
            empty.Visible = r.Count == 0;
            string shut = CurrentLocked();
            empty.Text = Lang.T(!searching && shut != null ? "Deze index is vergrendeld.\n\nKlik bovenaan op \"Ontgrendelen\" om de inhoud te zien en te zoeken."
                : !searching && cat.Disks.Count == 0 && locked.Count > 0 ? "Je indexen zijn vergrendeld.\n\nKlik bovenaan op \"Ontgrendelen\" om de inhoud te zien en te zoeken."
                : cat.Disks.Count == 0
                ? "Nog geen schijven geïndexeerd.\n\nSluit een USB-stick of schijf aan en klik op \"Schijf toevoegen\"."
                : searching ? "Niets gevonden." : "Deze map is leeg.");
            ShowInfo();
        }

        void ShowInfo()
        {
            long files = 0, bytes = 0;
            foreach (Disk d in cat.Disks) { files += d.FileCount; bytes += d.Entries[0].Size; }
            info.Text = Lang.T(cat.Disks.Count == 1 ? "{0} schijf, {1} bestanden, {2}" : "{0} schijven, {1} bestanden, {2}", cat.Disks.Count, Fmt.Num(files), Fmt.Size(bytes))
                + (locked.Count > 0 ? "   |   " + Lang.T("Vergrendeld: {0}", locked.Count) : "")
                + (Dirty.Count > 0 ? "   |   " + Lang.T("NIET BEWAARD") : "");
            info.ForeColor = Dirty.Count > 0 ? Theme.Error : Theme.Text;
            Row? s = Selected();
            if (s != null && (searching || s.Value.I > 0))
            {
                Disk d = s.Value.D;
                status.Text = CatPath(s.Value) + (d.Location.Length > 0 ? "   |   " + Lang.T("ligt in: {0}", d.Location) : "") + (IsOnline(d) ? "   |   " + Lang.T("aangesloten op {0}", online[d.Serial]) : "");
            }
            else if (searching) status.Text = Lang.T(rows.Count == 1 ? "{0} resultaat" : "{0} resultaten", Fmt.Num(rows.Count));
            else
            {
                Disk d = CurrentDisk();
                if (d == null) status.Text = cat.Disks.Count > 0 && Dirty.Count == 0 ? Lang.T("Automatisch bewaard in: {0}", settings.Catalogs) : "";
                else status.Text = d.Dirty ? "" : Lang.T("Automatisch bewaard in: {0}", d.File);
            }
            scanBar.ShowIdle();
        }

        Row? Selected()
        {
            if (list.SelectedIndices.Count == 0) return null;
            int i = list.SelectedIndices[0];
            return i < rows.Count ? (Row?)rows[i] : null;
        }

        void Select(int i)
        {
            list.SelectedIndices.Clear(); list.SelectedIndices.Add(i); list.EnsureVisible(i);
            try { list.FocusedItem = list.Items[i]; } catch (Exception) { }
        }

        static string Folder(Row r)
        {
            return r.I == 0 ? r.D.Location : r.D.RelPath(r.D.Entries[r.I].Parent);
        }
        static string CatPath(Row r) { string p = r.D.RelPath(r.I); return r.D.Name + (p.Length > 0 ? "\\" + p : ""); }

        ListViewItem MakeItem(int i)
        {
            if (i >= rows.Count) return new ListViewItem(new[] { "", "", "", "", "" });
            Row r = rows[i];
            Entry e = r.D.Entries[r.I];
            string folder = Folder(r);
            var it = new ListViewItem(new[] { r.I == 0 ? r.D.Name : e.Name, Fmt.Size(e.Size), Fmt.Date(e.Ticks), folder, r.I == 0 ? r.D.Label : r.D.Name });
            // Een virtuele lijst werkt alleen met een index, niet met ImageKey.
            it.ImageIndex = icons.Index(r.I == 0 ? DiskIcon(r.D) : icons.Key(ref e));
            return it;
        }

        void Headers()
        {
            for (int i = 0; i < Columns.Length; i++) list.Columns[i].Text = Lang.T(Columns[i]) + (i == sortCol ? (sortDesc ? "  \u25BC" : "  \u25B2") : "");
        }

        static void Sort(List<Row> r, int col, bool desc)
        {
            string[] keys = null;
            Row[] a = r.ToArray();
            if (col == 3 || col == 0 || col == 4)
            {
                keys = new string[a.Length];
                for (int i = 0; i < a.Length; i++)
                    keys[i] = col == 0 ? (a[i].D.Entries[a[i].I].IsDir ? "\u0001" : "\u0002") + (a[i].I == 0 ? a[i].D.Name : a[i].D.Entries[a[i].I].Name)
                        : col == 3 ? Folder(a[i]) + "\u0001" + a[i].D.Entries[a[i].I].Name : a[i].D.Name + "\u0001" + a[i].D.RelPath(a[i].I);
                Array.Sort(keys, a, StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                var nums = new long[a.Length];
                for (int i = 0; i < a.Length; i++) nums[i] = col == 1 ? a[i].D.Entries[a[i].I].Size : a[i].D.Entries[a[i].I].Ticks;
                Array.Sort(nums, a);
            }
            if (desc) Array.Reverse(a);
            r.Clear(); r.AddRange(a);
        }

        // -------------------------------------------------------------- openen

        void Activate(Row? s)
        {
            if (s == null) return;
            if (s.Value.D.Entries[s.Value.I].HasChildren) GoTo(s.Value.D, s.Value.I, -1);
            else Explore(s, false);
        }

        void Explore(Row? s, bool open)
        {
            if (s == null) return;
            Disk d = s.Value.D;
            int i = s.Value.I;
            while (d.Entries[i].InArchive) i = d.Entries[i].Parent;   // in een zip: toon de zip zelf
            string root = LiveRoot(d);
            if (root == null) CheckOnline();
            if (root == null)
            {
                Info("\"{0}\" is niet aangesloten." + (d.Location.Length > 0 ? "\n\nBewaarplaats: {1}" : "") + "\n\nPad: {2}", d.Name, d.Location, d.RelPath(i));
                return;
            }
            string p = Path.Combine(root, d.RelPath(i));
            if (!File.Exists(p) && !Directory.Exists(p)) { Warn("Niet meer gevonden op de schijf:\n{0}\n\nWerk de index van deze schijf bij.", p); return; }
            try
            {
                if (open || i == 0) Process.Start(p);
                else Process.Start("explorer.exe", "/select,\"" + p + "\"");
            }
            catch (Exception ex) { Warn(ex.Message); }
        }

        /// Waar staat de geindexeerde schijf nu? De schijfletter mag veranderd zijn.
        string LiveRoot(Disk d)
        {
            if (d.Serial != 0)
            {
                string r;
                online = Volumes.Online();
                if (online.TryGetValue(d.Serial, out r)) return Path.Combine(r, d.SubRoot);
                if (!d.Kind.Equals("Netwerk")) return null;
            }
            if (d.RootPath.StartsWith("/")) return null;   // Linux-pad
            string root = Path.GetPathRoot(d.RootPath);
            if (!Directory.Exists(d.RootPath)) return null;
            // Zonder serienummer kan een andere schijf nu dezelfde letter hebben: vergelijk dan de grootte.
            if (d.Serial == 0 && d.Total != 0 && Volumes.Get(d.RootPath).Total != d.Total) return null;
            return d.Serial == 0 || Volumes.Serial(root.EndsWith("\\") ? root : root + "\\") == d.Serial ? d.RootPath : null;
        }

        // -------------------------------------------------------------- schijven beheren

        void AddDisk(string preselect)
        {
            if (!UnlockFirst()) return;
            using (var f = new AddForm(cat, settings, this, preselect))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                if (f.RestartAsAdmin) { Elevate(f.SelectedPath); return; }
                if (f.MakeDefault)
                {
                    settings.Catalogs = Path.GetDirectoryName(f.Target);
                    Remember(); SaveSettings();
                    LoadFiles(IndexFile.InFolder(settings.Catalogs));
                }
                Disk old = null;
                VolumeInfo v = Volumes.Get(f.SelectedPath);
                string sub = new Disk { RootPath = Path.GetFullPath(f.SelectedPath) }.SubRoot;
                foreach (Disk d in cat.Disks) if (v.Serial != 0 && d.Serial == v.Serial && d.SubRoot.Equals(sub, StringComparison.OrdinalIgnoreCase)) old = d;
                if (old != null)
                {
                    using (var x = new ExistsForm(old.Name, f.SelectedPath))
                    {
                        x.ShowDialog(this);
                        if (x.Answer == DialogResult.Cancel) return;
                        if (x.Answer == DialogResult.No) old = null;
                    }
                }
                RunScan(f.SelectedPath, f.DiskName, f.DiskLocation, f.Options, old, f.Target);
            }
        }

        /// Start opnieuw met beheerdersrechten en gaat daar verder met deze schijf.
        void Elevate(string drive)
        {
            if (scanBar.Busy) { Info("Wacht tot het indexeren klaar is."); return; }
            if (!MayDiscard()) return;
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--add " + drive.TrimEnd('\\') + "\\") { UseShellExecute = true, Verb = "runas" });
                foreach (Disk d in cat.Disks) d.Dirty = false;
                Close();
            }
            catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode != 1223) Warn(ex.Message); }     // 1223: geannuleerd
        }

        void Rescan()
        {
            Disk d = CurrentDisk();
            if (d == null) { Warn("Kies eerst links een schijf."); return; }
            string root = LiveRoot(d);
            if (root == null)
            {
                CheckOnline();
                using (var f = new QuestionForm("Mr.index", Lang.T("\"{0}\" is niet aangesloten." + (d.Location.Length > 0 ? "\n\nBewaarplaats: {1}" : "")
                    + "\n\nIs de schijf wel aangesloten, maar geformatteerd of gekopieerd naar een nieuwe? Wijs dan aan waar ze nu staat.", d.Name, d.Location), "Sluiten", "Aanwijzen..."))
                {
                    f.ShowDialog(this);
                    if (f.Answer != 1) return;
                }
                using (var b = new FolderBrowserDialog { Description = Lang.T("Waar staat \"{0}\" nu?", d.Name), ShowNewFolderButton = false })
                {
                    if (b.ShowDialog(this) != DialogResult.OK) return;
                    root = b.SelectedPath;
                }
            }
            RunScan(root, d.Name, d.Location, d.Options, d, null);
        }

        void RescanAll()
        {
            int n = 0;
            foreach (Disk d in cat.Disks.ToArray())
            {
                string root = LiveRoot(d);
                if (root == null) continue;
                n++;
                RunScan(root, d.Name, d.Location, d.Options, d, null);
            }
            if (n == 0) Info("Geen enkele geïndexeerde schijf is nu aangesloten.");
        }

        /// replace: de schijf waarvan de index bijgewerkt wordt; anders komt er een nieuwe index in target. Loopt er al een, dan komt deze in de wachtrij.
        void RunScan(string path, string name, string location, ScanOptions options, Disk replace, string target)
        {
            if (replace != null && !cat.Disks.Contains(replace)) return;
            var job = new ScanJob { Path = path, Name = name, Location = location, Options = options, Replace = replace, Target = target, TargetKnown = target != null && File.Exists(target) };
            if (replace != null) { job.OldName = replace.Name; job.OldLocation = replace.Location; job.OldOptions = replace.Options; }
            CurrentView(out job.ViewDisk, out job.ViewIndex);
            scanBar.Add(job);
        }

        void CurrentView(out Disk d, out int i)
        {
            TreeNode n = tree.SelectedNode;
            d = null; i = 0;
            if (n != null && n.Tag is Row) { Row x = (Row)n.Tag; d = x.D; i = x.I; }
        }

        /// Een schijf is klaar: bewaar de index. Geeft false als de gebruiker de oude wil houden.
        internal bool Scanned(ScanJob job, bool alone)
        {
            Disk d = job.Result, old = job.Replace;
            if (old != null && old.NewErrors(d))
                using (var q = new QuestionForm("Welke index wil je houden?", Lang.T("Bij het bijwerken van \"{0}\" kwamen er leesfouten bij. De nieuwe index is dus onvolledig."
                    + "\n\nOude index: {1} bestanden, geïndexeerd op {2}\nNieuwe index: {3} bestanden, {4}", old.Name, Fmt.Num(old.FileCount),
                    Fmt.Date(old.ScannedTicks), Fmt.Num(d.FileCount), ErrText(d)), "Oude index houden", "Nieuwe index gebruiken"))
                {
                    q.ShowDialog(this);
                    if (q.Answer != 1) return false;      // ook bij sluiten: niets weggooien
                }
            if (old != null)
            {
                if (old.Name != job.OldName || old.Location != job.OldLocation || old.Options != job.OldOptions)      // eigenschappen gewijzigd tijdens het indexeren
                { d.Name = d.Entries[0].Name = old.Name; d.Location = old.Location; d.Options = old.Options; }
                d.File = old.File; d.Stamp = old.Stamp; d.Key = old.Key; cat.Disks.Remove(old);
            }
            else
            {
                d.File = job.Target; d.Key = LibraryKey;
                if (File.Exists(d.File))
                {
                    if (job.TargetKnown) d.Stamp = File.GetLastWriteTimeUtc(d.File);                 // in het kiesvenster bevestigd
                    else d.File = IndexFile.FreePath(Path.GetDirectoryName(d.File), d.Name);         // intussen door een andere schijf ingenomen
                }
            }
            cat.Disks.Add(d);
            Save(d);
            ShowNew(d, old, job, alone);
            CheckOnline();
            return true;
        }

        /// Toont de nieuwe index, tenzij de gebruiker intussen ergens anders mee bezig is.
        void ShowNew(Disk d, Disk old, ScanJob job, bool alone)
        {
            Disk at; int index; CurrentView(out at, out index);
            var di = scope.SelectedItem as DiskItem;
            if (searching || di != null)
            {
                string text = search.Text; int pos = search.SelectionStart, t = type.SelectedIndex, z = size.SelectedIndex;
                Disk only = di == null ? null : di.D == old ? d : di.D;
                bool focus = search.Focused;
                Rebuild(null, 0);
                updating = true;
                search.Text = text; search.SelectionStart = pos; type.SelectedIndex = t; size.SelectedIndex = z;
                if (only != null) for (int i = 1; i < scope.Items.Count; i++) if (((DiskItem)scope.Items[i]).D == only) scope.SelectedIndex = i;
                updating = false;
                if (focus) search.Focus();
                Refill();
            }
            else if (at != null && at == old || alone && at == job.ViewDisk && index == job.ViewIndex) Rebuild(d, 0);
            else if (at != null) Rebuild(at, index);
            else Rebuild(null, 0);
        }

        internal void LookAt(Disk d)
        {
            if (!cat.Disks.Contains(d)) return;
            if (d.ErrorCount > 0) ShowErrors(d); else GoTo(d, 0, -1);
        }

        void EditDisk()
        {
            Disk d = CurrentDisk();
            if (d == null) { Warn("Kies eerst links een schijf."); return; }
            using (var f = new EditForm(d))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                string old = d.Name;
                d.Name = d.Entries[0].Name = f.DiskName; d.Location = f.DiskLocation; d.Options = f.Options | d.Options & ScanOptions.AsRoot;
                if (d.Name != old && Path.GetFileName(d.File).StartsWith(IndexFile.SafeName(old), StringComparison.OrdinalIgnoreCase))      // bestandsnaam volgt de schijfnaam
                    try { IndexFile.Move(d, IndexFile.FreePath(Path.GetDirectoryName(d.File), d.Name, d.File)); } catch (Exception) { }
                Save(d); Rebuild(d, 0);
            }
        }

        void DeleteDisk()
        {
            Disk d = CurrentDisk();
            if (d == null) { Warn("Kies eerst links een schijf."); return; }
            if (scanBar.Uses(d)) { Warn("Deze schijf wordt nu geïndexeerd.\n\nStop het indexeren eerst."); return; }
            if (!Ask("\"{0}\" verwijderen uit Mr.index?\n\nHet indexbestand wordt niet meer geladen en krijgt de extensie .bak. Aan de bestanden op de schijf zelf verandert niets.", d.Name)) return;
            try
            {
                if (File.Exists(d.File)) { if (File.Exists(d.File + ".bak")) File.Delete(d.File + ".bak"); File.Move(d.File, d.File + ".bak"); }
            }
            catch (Exception ex) { Warn("Opslaan is mislukt:\n{0}", ex.Message); return; }
            cat.Disks.Remove(d); Remember(); Rebuild(null, 0);
        }

        void UpdateMenu()
        {
            Disk d = CurrentDisk();
            string n = d == null ? "" : " \"" + d.Name.Replace("&", "&&") + "\"";
            mScan.Text = Lang.T("&Index bijwerken") + n;
            mErr.Text = Lang.T("&Leesfouten bekijken...") + (d != null && d.ErrorCount > 0 ? " (" + d.ErrorCount + ")" : "");
        }

        void ShowErrors(Disk d = null)
        {
            if (d == null) d = CurrentDisk();
            if (d == null || d.ErrorCount == 0) { Info(d == null ? "Kies eerst links een schijf." : "Geen leesfouten op deze schijf."); return; }
            string more = d.ErrorCount > d.Errors.Count ? "\r\n" + Lang.T("... en nog {0}", d.ErrorCount - d.Errors.Count) : "";
            using (var f = new Form { Text = Lang.T("Leesfouten") + " - " + d.Name, ClientSize = new Size(800, 400), StartPosition = FormStartPosition.CenterParent, Font = Font, ShowIcon = false })
            {
                var t = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false, Text = string.Join("\r\n", d.Errors.ToArray()) + more };
                t.Select(0, 0);
                f.Controls.Add(t); f.ShowDialog(this);
            }
        }

        void Export()
        {
            if (rows.Count == 0) { Warn("De lijst is leeg."); return; }
            using (var d = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", DefaultExt = "csv", FileName = Lang.T("lijst") })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    using (var w = new StreamWriter(d.FileName, false, new UTF8Encoding(true)))
                    {
                        w.WriteLine(string.Join(";", Array.ConvertAll(new[] { "Schijf", "Bewaarplaats", "Map", "Naam", "Grootte (bytes)", "Gewijzigd" }, delegate(string c) { return Lang.T(c); })));
                        foreach (Row r in rows)
                        {
                            Entry e = r.D.Entries[r.I];
                            w.WriteLine(Csv(r.D.Name) + ";" + Csv(r.D.Location) + ";" + Csv(r.I == 0 ? "" : Folder(r)) + ";" + Csv(e.Name) + ";" + e.Size + ";" + Fmt.Date(e.Ticks));
                        }
                    }
                    status.Text = Lang.T("{0} regels geëxporteerd naar {1}", Fmt.Num(rows.Count), d.FileName);
                }
                catch (Exception ex) { Warn("Exporteren is mislukt:\n{0}", ex.Message); }
            }
        }

        static string Csv(string s)
        {
            // Een bestandsnaam die met = + - @ begint, mag in Excel geen formule worden.
            if (s.Length > 0 && "=+-@".IndexOf(s[0]) >= 0) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        internal static string ErrText(Disk d) { return Lang.T(d.ErrorCount == 1 ? "{0} leesfout" : "{0} leesfouten", Fmt.Num(d.ErrorCount)); }

        void Tips()
        {
            MessageBox.Show(this, Lang.T(
                "vakantie 2019\n    beide woorden, in de naam of in een bovenliggende map\n\n" +
                "\"mijn vakantie\"\n    exact deze woordgroep\n\n" +
                "vakantie *.jpg\n    * = eender wat, ? = één teken\n\n" +
                "vakantie -2019\n    zonder 2019 in naam of map\n\n" +
                "Schijfnaam en bewaarplaats tellen mee: \"doos3 *.mkv\" werkt ook.\n\n" +
                "Ctrl+F zoeken, Esc wissen, Backspace map omhoog, F5 index bijwerken.\n" +
                "Groen schijficoon = nu aangesloten."), Lang.T("Zoektips"), MessageBoxButtons.OK, MessageBoxIcon.None);
        }
    }

    // ------------------------------------------------------------------ dialogen

    class Dialog : Form
    {
        protected override void OnLoad(EventArgs e) { Theme.Apply(this); base.OnLoad(e); }
        protected readonly TableLayoutPanel Grid = new TableLayoutPanel();
        protected readonly Button Ok = new Button(), No = new Button();
        protected Dialog(string title, string ok)
        {
            Text = Lang.T(title); Font = SystemFonts.MessageBoxFont;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false; StartPosition = FormStartPosition.CenterParent;
            Grid.Dock = DockStyle.Fill; Grid.Padding = new Padding(10); Grid.ColumnCount = 2;
            Grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(Grid);
            Ok.Text = Lang.T(ok); Ok.AutoSize = true; Ok.DialogResult = DialogResult.OK; No.Text = Lang.T("Annuleren"); No.AutoSize = true; No.DialogResult = DialogResult.Cancel;
            AcceptButton = Ok; CancelButton = No;
        }
        protected void Line(string label, Control c)
        {
            Grid.Controls.Add(new Label { Text = Lang.T(label), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 8, 6) });
            c.Anchor = AnchorStyles.Left | AnchorStyles.Right; Grid.Controls.Add(c);
        }
        protected void Wide(Control c) { Grid.Controls.Add(c); Grid.SetColumnSpan(c, 2); }
        // Opties voor het indexeren, gedeeld door "toevoegen" en "eigenschappen".
        CheckBox archives; ComboBox onPassword, onError;
        protected void OptionLines(ScanOptions o)
        {
            archives = new CheckBox { Text = Lang.T(SevenZip.Find() != null ? "Archieven indexeren (zip, rar, 7z, tar, iso...)" : "Archieven indexeren (nu alleen zip; installeer 7-Zip voor rar, 7z...)"), AutoSize = true };
            onPassword = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            onPassword.Items.AddRange(new object[] { Lang.T("Wachtwoord vragen"), Lang.T("Archief overslaan") });
            onError = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            onError.Items.AddRange(new object[] { Lang.T("Overslaan en verdergaan"), Lang.T("Telkens vragen") });
            archives.CheckedChanged += delegate { onPassword.Enabled = archives.Checked; };
            Wide(archives); Line("Bij wachtwoord:", onPassword); Line("Bij leesfouten:", onError);
            archives.Checked = (o & ScanOptions.Archives) != 0; onPassword.Enabled = archives.Checked;
            onPassword.SelectedIndex = (o & ScanOptions.SkipPasswords) != 0 ? 1 : 0;
            onError.SelectedIndex = (o & ScanOptions.AskErrors) != 0 ? 1 : 0;
        }
        public ScanOptions Options
        {
            get
            {
                return (archives.Checked ? ScanOptions.Archives : 0) | (onPassword.SelectedIndex == 1 ? ScanOptions.SkipPasswords : 0)
                    | (onError.SelectedIndex == 1 ? ScanOptions.AskErrors : 0);
            }
        }
        protected void Buttons()
        {
            var p = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0) };
            p.Controls.Add(No); p.Controls.Add(Ok); Wide(p);
        }
    }

    class SettingsForm : Dialog
    {
        public string Catalogs, Keys;
        readonly ComboBox lang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly CheckBox splash = new CheckBox { AutoSize = true, Text = Lang.T("Startscherm tonen") };
        public string Language { get { return lang.SelectedIndex <= 0 ? "" : Lang.Codes[lang.SelectedIndex - 1]; } }
        public bool Splash { get { return splash.Checked; } }
        readonly ComboBox theme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        static readonly string[] Themes = { "", "light", "dark" };
        public string ThemeName { get { return Themes[Math.Max(0, theme.SelectedIndex)]; } }
        readonly Func<string, string> keyProblem;
        readonly Label hint = new Label { AutoSize = true, MaximumSize = new Size(530, 0), Margin = new Padding(3, 10, 3, 3) };
        public SettingsForm(Settings s, Func<string, string> keyProblem) : base("Instellingen", "Opslaan")
        {
            Catalogs = s.Catalogs; Keys = s.KeyFolder; this.keyProblem = keyProblem;
            ClientSize = new Size(580, 305);
            lang.Items.Add(Lang.T("Automatisch (taal van het systeem)")); lang.Items.AddRange(Lang.Names);
            lang.SelectedIndex = Array.IndexOf(Lang.Codes, s.Language) + 1; splash.Checked = s.Splash;
            theme.Items.AddRange(new object[] { Lang.T("Automatisch (zoals het systeem)"), Lang.T("Licht"), Lang.T("Donker") }); theme.SelectedIndex = Math.Max(0, Array.IndexOf(Themes, s.Theme));
            Line("Taal:", lang); Line("Thema:", theme);
            Line("Map voor indexen:", Picker(Catalogs, delegate(string p) { Catalogs = p; }));
            Line("Map voor sleutelbestanden:", Picker(Keys, delegate(string p) { Keys = p; }));
            Wide(splash); Wide(hint); Buttons(); Check();
        }
        Button Picker(string path, Action<string> set)
        {
            var b = new Button { Text = path, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Height = 25, UseMnemonic = false };
            b.Click += delegate
            {
                using (var d = new FolderBrowserDialog { SelectedPath = b.Text })
                    if (d.ShowDialog(this) == DialogResult.OK) { b.Text = d.SelectedPath; set(d.SelectedPath); Check(); }
            };
            return b;
        }
        void Check()
        {
            string problem = Places.KeyProblem(Keys, Application.StartupPath, Catalogs) ?? keyProblem(Keys) ?? Places.CatalogProblem(Catalogs, Keys);
            Ok.Enabled = problem == null;
            hint.ForeColor = problem == null ? Theme.Text : Theme.Error;
            hint.Text = problem ?? Lang.T("Dit zijn de voorgestelde mappen; per schijf kun je een andere kiezen. Zet de sleutels in een map die niet naar de cloud gesynchroniseerd wordt.");
        }
    }

    class OpenKeyForm : Dialog
    {
        readonly TextBox pw = new TextBox { UseSystemPasswordChar = true };
        readonly Button pick = new Button { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Height = 25 };
        readonly Label hint = new Label { AutoSize = true, MaximumSize = new Size(460, 0), ForeColor = Theme.Error, Margin = new Padding(3, 6, 3, 3) };
        readonly string id; string path;
        public CatalogKey Key;
        readonly string folder;
        public OpenKeyForm(string catalog, string id, string keyPath, string keyFolder) : base("Versleutelde index", "Openen")
        {
            this.id = id; path = keyPath; folder = keyFolder;
            ClientSize = new Size(490, 185);
            Line("Index:", new Label { Text = Path.GetFileName(catalog), AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft });
            Line("Sleutelbestand:", pick); Line("Wachtwoord:", pw); Wide(hint); Buttons();
            pick.Click += delegate { Pick(); };
            pw.TextChanged += delegate { Check(); };
            Ok.DialogResult = DialogResult.None; Ok.Click += delegate { Unlock(); };
            Shown += delegate { if (path == null) pick.Focus(); else pw.Focus(); };
            Check();
        }
        void Check() { pick.Text = path ?? Lang.T("Kiezen..."); Ok.Enabled = path != null && pw.Text.Length > 0; }
        void Pick()
        {
            using (var d = new OpenFileDialog { Title = Lang.T("Sleutelbestand kiezen"), Filter = Lang.T("Sleutelbestand") + " (*.mrkey)|*.mrkey;*.dkey|" + Lang.T("Alle bestanden") + "|*.*", InitialDirectory = folder })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    if (CatalogKey.IdOf(d.FileName) != id) { hint.Text = Lang.T("Dat sleutelbestand hoort bij een andere catalogus."); return; }
                    path = d.FileName; hint.Text = ""; Check(); pw.Focus();
                }
                catch (Exception ex) { hint.Text = ex.Message; }
            }
        }
        void Unlock()
        {
            Cursor = Cursors.WaitCursor;
            try { Key = CatalogKey.Read(path, pw.Text); DialogResult = DialogResult.OK; }
            catch (Exception ex) { hint.Text = ex.Message; pw.Focus(); pw.SelectAll(); }
            finally { Cursor = Cursors.Default; }
        }
    }

    class EncryptForm : Dialog
    {
        readonly TextBox a = new TextBox { UseSystemPasswordChar = true }, b = new TextBox { UseSystemPasswordChar = true };
        readonly Label hint = new Label { AutoSize = true, MaximumSize = new Size(460, 0), Margin = new Padding(3, 8, 3, 3) };
        public string Password { get { return a.Text; } }
        public EncryptForm(CatalogKey key, string plain) : base("Versleuteling", key != null ? "Wachtwoord wijzigen" : "Versleutelen...")
        {
            ClientSize = new Size(490, key == null ? 220 : plain.Length > 0 ? 320 : 250);
            Wide(new Label { AutoSize = true, MaximumSize = new Size(460, 0), Margin = new Padding(3, 3, 3, 8), Text = key != null
                ? Lang.T("Je indexen zijn versleuteld. Sleutelbestand:\n{0}", key.FilePath)
                : Lang.T("Al je indexen worden versleuteld met één sleutelbestand. Om ze te openen heb je dan drie dingen nodig: de indexbestanden, het sleutelbestand en je wachtwoord.") });
            Line(key != null ? "Nieuw wachtwoord:" : "Wachtwoord:", a); Line("Herhaal:", b); Wide(hint);
            if (key != null && plain.Length > 0)
            {
                Wide(new Label { Text = Lang.T("Niet versleuteld: {0}", plain), AutoSize = true, MaximumSize = new Size(460, 32), AutoEllipsis = true, Margin = new Padding(3, 8, 3, 3) });
                Wide(new Button { Text = Lang.T("Ook de andere indexen versleutelen"), AutoSize = true, DialogResult = DialogResult.Yes });
            }
            if (key != null) Wide(new Button { Text = Lang.T("Versleuteling uitzetten..."), AutoSize = true, DialogResult = DialogResult.No });
            Buttons();
            a.TextChanged += delegate { Check(); }; b.TextChanged += delegate { Check(); };
            Check();
            Shown += delegate { a.Focus(); };
        }
        void Check()
        {
            Ok.Enabled = a.Text.Length >= 8 && a.Text == b.Text;
            hint.Text = Lang.T(a.Text.Length > 0 && a.Text.Length < 8 ? "Minstens 8 tekens." : b.Text.Length > 0 && a.Text != b.Text ? "De twee wachtwoorden zijn verschillend."
                : "Zonder sleutelbestand of wachtwoord is de catalogus niet meer te openen: er is geen achterdeur.");
        }
    }

    class EditForm : Dialog
    {
        readonly TextBox name = new TextBox(), loc = new TextBox();
        public string DiskName { get { return name.Text.Trim(); } }
        public string DiskLocation { get { return loc.Text.Trim(); } }
        public EditForm(Disk d) : base("Eigenschappen", "OK")
        {
            ClientSize = new Size(460, 285);
            name.Text = d.Name; loc.Text = d.Location;
            Line("Naam:", name); Line("Bewaarplaats:", loc);
            Wide(new Label { Text = Lang.T("Bij het bijwerken:"), AutoSize = true, Margin = new Padding(3, 10, 3, 3) });
            OptionLines(d.Options); Buttons();
            name.TextChanged += delegate { Ok.Enabled = DiskName.Length > 0; };
        }
    }

    class AddForm : Dialog
    {
        readonly ListView drives = new ListView();
        readonly TextBox name = new TextBox(), loc = new TextBox();
        readonly Catalog cat;
        readonly Settings settings;
        readonly MainForm main;
        string folder, autoName = "", preselect;
        public string SelectedPath { get; private set; }
        public string DiskName { get { return name.Text.Trim(); } }
        public string DiskLocation { get { return loc.Text.Trim(); } }

        // Waar wordt deze index bewaard? Zonder eigen keuze volgt het bestand de naam.
        string custom;
        public string Target { get { return custom ?? IndexFile.FreePath(settings.Catalogs, DiskName); } }
        public bool MakeDefault { get { return asDefault.Checked && custom != null && !InDefault; } }
        bool InDefault { get { return IndexFile.Same(Path.GetDirectoryName(Target), settings.Catalogs.TrimEnd('\\')); } }
        readonly Button where = new Button { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Height = 25, UseMnemonic = false };
        readonly CheckBox asDefault = new CheckBox { AutoSize = true, Text = Lang.T("Deze map voortaan standaard gebruiken"), Visible = false };
        readonly Label whereHint = new Label { AutoSize = true, MaximumSize = new Size(530, 0), Margin = new Padding(3, 3, 3, 3) };

        // Systeemschijf: zonder beheerdersrechten blijven veel mappen dicht.
        public bool RestartAsAdmin;
        readonly Label adminHint = new Label { AutoSize = true, ForeColor = Theme.Error, Text = Lang.T("Zonder beheerdersrechten worden afgeschermde mappen overgeslagen."), Margin = new Padding(3, 8, 3, 3) };
        readonly Button admin = new Button { AutoSize = true, FlatStyle = FlatStyle.System, Text = Lang.T("Herstarten als administrator") };
        static bool IsAdmin()
        {
            using (var id = System.Security.Principal.WindowsIdentity.GetCurrent()) return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }

        void TargetLines()
        {
            Line("Bewaren in:", where); Wide(asDefault); Wide(whereHint);
            where.Click += delegate { string p = main.ChoosePlace("Index bewaren als", Target, null); if (p != null) { custom = p; asDefault.Visible = !InDefault; ShowTarget(); } };
            asDefault.CheckedChanged += delegate { ShowTarget(); };
            name.TextChanged += delegate { ShowTarget(); };
            ShowTarget();
        }

        void ShowTarget()
        {
            where.Text = Target;
            whereHint.Text = Lang.T("Elke schijf krijgt een eigen indexbestand, standaard in {0}. Je kunt per schijf een andere plaats kiezen.", MakeDefault ? Path.GetDirectoryName(Target) : settings.Catalogs);
        }

        public AddForm(Catalog c, Settings settings, MainForm main, string preselect) : base("Schijf toevoegen", "Indexeren")
        {
            cat = c; this.settings = settings; this.main = main; this.preselect = preselect;
            ClientSize = new Size(560, 600);
            drives.View = View.Details; drives.FullRowSelect = true; drives.HideSelection = false; drives.MultiSelect = false; drives.Dock = DockStyle.Fill;
            drives.Columns.Add(Lang.T("Station"), 150); drives.Columns.Add(Lang.T("Label"), 130); drives.Columns.Add(Lang.T("Type"), 130); drives.Columns.Add(Lang.T("Grootte"), 90, HorizontalAlignment.Right);
            using (Graphics g = CreateGraphics()) foreach (ColumnHeader h in drives.Columns) h.Width = (int)(h.Width * g.DpiX / 96f);
            drives.SelectedIndexChanged += delegate { Pick(); };
            drives.ItemActivate += delegate { if (Ok.Enabled) Ok.PerformClick(); };
            Grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Wide(drives);
            var browse = new Button { Text = Lang.T("Alleen een map kiezen..."), AutoSize = true };
            browse.Click += delegate { Browse(); };
            Wide(browse);
            Wide(adminHint); Wide(admin);
            adminHint.Visible = admin.Visible = false;
            admin.HandleCreated += delegate { if (Volumes.Windows) Native.SendMessage(admin.Handle, 0x160C, IntPtr.Zero, "1"); };     // BCM_SETSHIELD
            admin.Click += delegate { RestartAsAdmin = true; DialogResult = DialogResult.OK; };
            Line("Naam:", name); Line("Bewaarplaats:", loc); OptionLines(ScanOptions.Archives); TargetLines(); Buttons();
            name.TextChanged += delegate { Check(); };
            loc.HandleCreated += delegate { if (Volumes.Windows) Native.SendMessage(loc.Handle, 0x1501, (IntPtr)1, Lang.T("optioneel, bv. doos 3 in de kelder")); };
            Check();
            Shown += delegate { Fill(); };
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x219 && IsHandleCreated && Visible) { int w = m.WParam.ToInt32(); if (w == 0x8000 || w == 0x8004 || w == 7) Fill(); }
        }

        int filling;
        void Fill()
        {
            // Op de achtergrond: een trage of slapende schijf mag het venster niet blokkeren.
            int turn = ++filling;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var items = new List<ListViewItem>();
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady) continue;
                        items.Add(new ListViewItem(new[] { d.Name, d.VolumeLabel, Lang.T(Volumes.KindName(d.DriveType)), Fmt.Size(d.TotalSize) }) { Tag = d.Name });
                    }
                    catch (Exception) { }
                }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (turn != filling) return;
                        string sel = drives.SelectedItems.Count > 0 ? (string)drives.SelectedItems[0].Tag : null;
                        drives.Items.Clear();
                        if (folder != null) drives.Items.Add(new ListViewItem(new[] { folder, "", Lang.T("Map"), "" }) { Tag = folder });
                        drives.Items.AddRange(items.ToArray());
                        if (preselect != null) { sel = preselect; preselect = null; }
                        foreach (ListViewItem i in drives.Items) if (IndexFile.Same((string)i.Tag, sel)) i.Selected = true;
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        void Browse()
        {
            using (var b = new FolderBrowserDialog { Description = Lang.T("Welke map wil je indexeren?"), ShowNewFolderButton = false })
            {
                if (b.ShowDialog(this) != DialogResult.OK) return;
                if (folder != null && drives.Items.Count > 0 && (string)drives.Items[0].Tag == folder) drives.Items.RemoveAt(0);
                folder = b.SelectedPath;
                drives.Items.Insert(0, new ListViewItem(new[] { folder, "", Lang.T("Map"), "" }) { Tag = folder });
                drives.SelectedItems.Clear(); drives.Items[0].Selected = true;
            }
        }

        void Pick()
        {
            if (drives.SelectedItems.Count == 0) { Check(); return; }
            ListViewItem i = drives.SelectedItems[0];
            SelectedPath = (string)i.Tag;
            bool system = IndexFile.Same(Path.GetPathRoot(SelectedPath), Path.GetPathRoot(Environment.SystemDirectory)) && SelectedPath.Length <= 3 && !IsAdmin();
            adminHint.Visible = admin.Visible = system;
            // Een zelf getypte naam blijft staan; een voorgestelde naam volgt de keuze.
            if (name.Text == "" || name.Text == autoName)
            {
                string n = i.SubItems[1].Text;
                if (n == "") n = Path.GetFileName(SelectedPath.TrimEnd('\\', '/'));
                if (n == "") n = Lang.T("Schijf {0}", SelectedPath.TrimEnd('\\', '/'));
                string u = n; int k = 2;
                while (cat.Disks.Exists(delegate(Disk d) { return d.Name.Equals(u, StringComparison.CurrentCultureIgnoreCase); })) u = n + " " + k++;
                autoName = name.Text = u;
            }
            Check();
        }

        void Check() { Ok.Enabled = drives.SelectedItems.Count > 0 && DiskName.Length > 0; }
    }

    class ScanJob
    {
        public string Path, Name, Location, Target, OldName, OldLocation, Error;
        public ScanOptions Options, OldOptions;
        public Disk Replace, ViewDisk, Result;
        public int ViewIndex, Total;
        public long Used;
        public bool TargetKnown;
        public int[] Changes;
        public volatile bool Finished;
    }

    /// Balk bovenaan het venster: info over de gekozen schijf met een knop om ze bij te werken, voortgang met pauze en stop, en het resultaat.
    class ScanBar : TableLayoutPanel
    {
        class Outcome { public string Kind, Name, Text; public Disk D; }
        readonly MainForm main;
        readonly float k;
        readonly Label what = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        readonly Label detail = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        readonly ProgressBar progress = new ProgressBar { Dock = DockStyle.Fill, Maximum = 100 };
        readonly Button pause = new Button(), stop = new Button(), close = new Button(), look = new Button { AutoSize = true, Anchor = AnchorStyles.None };
        readonly ToolTip tips = new ToolTip();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 100 };
        readonly Stopwatch watch = new Stopwatch();
        readonly List<ScanJob> jobs = new List<ScanJob>();
        readonly List<Outcome> results = new List<Outcome>();
        ScanJob job;
        Scanner scanner;
        bool paused, ending, updated, sticky;
        Disk target, at;

        public bool Busy { get { return job != null; } }

        public ScanBar(MainForm main, float scale)
        {
            this.main = main; k = scale;
            Dock = DockStyle.Top; Visible = false; Height = (int)(58 * k); Padding = new Padding((int)(8 * k), (int)(4 * k), (int)(6 * k), (int)(4 * k));
            what.Font = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold);
            ColumnCount = 5; RowCount = 3;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            RowStyles.Add(new RowStyle(SizeType.Percent, 50)); RowStyles.Add(new RowStyle(SizeType.Percent, 50)); RowStyles.Add(new RowStyle(SizeType.Absolute, 10 * k));
            Controls.Add(what, 0, 0); Controls.Add(detail, 0, 1); Controls.Add(progress, 0, 2);
            Button[] b = { look, pause, stop, close };
            for (int i = 0; i < b.Length; i++)
            {
                Controls.Add(b[i], i + 1, 0); SetRowSpan(b[i], 3);
                if (b[i] == look) continue;
                b[i].Size = new Size((int)(34 * k), (int)(30 * k)); b[i].Anchor = AnchorStyles.None;
                if (b[i] == pause) { pause.AutoSize = true; pause.MinimumSize = pause.Size; pause.TextImageRelation = TextImageRelation.ImageBeforeText; pause.UseMnemonic = false; }
                else b[i].Paint += Symbol;
            }
            pause.Click += delegate { Toggle(); }; stop.Click += delegate { StopAll(); };
            close.Click += delegate { sticky = false; ShowIdle(); }; look.Click += delegate { if (target == null) { main.Unlock(main.CurrentLocked()); return; } if (target.ErrorCount == 0) at = target; main.LookAt(target); };
            tips.SetToolTip(close, Lang.T("Sluiten"));
            close.AccessibleName = Lang.T("Sluiten");
            timer.Tick += delegate { Step(); };
        }

        protected override void Dispose(bool d) { if (d) { timer.Dispose(); tips.Dispose(); } base.Dispose(d); }

        void Symbol(object sender, PaintEventArgs e)
        {
            var b = (Button)sender;
            float x = b.Width / 2f, y = b.Height / 2f, r = 5.5f * k;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color c = b.Enabled ? Theme.Text : Theme.Dim;
            using (var brush = new SolidBrush(c))
            using (var pen = new Pen(c, 1.6f * k))
                if (b == stop) e.Graphics.FillRectangle(brush, x - r, y - r, 2 * r, 2 * r);
                else { r *= .75f; e.Graphics.DrawLine(pen, x - r, y - r, x + r, y + r); e.Graphics.DrawLine(pen, x - r, y + r, x + r, y - r); }
        }

        void Play(bool triangle, string label, string tip)
        {
            int n = (int)(14 * k); float r = 5 * k, c = n / 2f;
            var b = new Bitmap(n, n);
            using (Graphics g = Graphics.FromImage(b))
            using (var brush = new SolidBrush(Theme.Text))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (triangle) g.FillPolygon(brush, new[] { new PointF(c - r * .8f, c - r), new PointF(c + r, c), new PointF(c - r * .8f, c + r) });
                else { g.FillRectangle(brush, c - r, c - r, r * .7f, 2 * r); g.FillRectangle(brush, c + r * .3f, c - r, r * .7f, 2 * r); }
            }
            Image old = pause.Image; pause.Image = b; if (old != null) old.Dispose();
            pause.Text = Lang.T(label); pause.AccessibleName = tip; tips.SetToolTip(pause, tip);
        }

        /// Niets bezig: toon de gekozen schijf. Een resultaat blijft staan tot je het sluit of een andere schijf kiest.
        public void ShowIdle()
        {
            if (Busy) return;
            Disk d = main.CurrentDisk();
            string shut = main.CurrentLocked(); bool some = main.Locked.Count > 0;
            pause.Enabled = main.Disks.Count > 0 && shut == null;
            if (d != null) Play(true, "Bijwerken", Lang.T("Index bijwerken") + ": " + d.Name); else if (shut != null) Play(true, "Bijwerken", Lang.T("Ontgrendel deze index eerst.")); else Play(true, "Alles bijwerken", Lang.T("Alle aangesloten schijven bijwerken"));
            stop.AccessibleName = Lang.T("Stoppen"); tips.SetToolTip(stop, stop.AccessibleName);
            if (sticky && shut == null && (main.Searching || d == at))
            {
                look.Visible = target != null && (target.ErrorCount > 0 || main.Searching || d != target);      // "Naar schijf" heeft geen zin als je er al bent
                return;
            }
            sticky = false;
            if (main.Disks.Count == 0 && !some) { Visible = false; return; }
            target = d; look.Visible = d != null ? d.ErrorCount > 0 : some; look.Text = Lang.T(d == null ? "Ontgrendelen" : "Leesfouten");
            var t = new List<string>();
            if (shut != null) { t.Add(Lang.T("vergrendeld")); t.Add(shut); what.Text = Path.GetFileNameWithoutExtension(shut); }
            else if (d != null)
            {
                string root = main.OnlineAt(d);
                if (d.ErrorCount > 0) t.Add(MainForm.Incomplete(d));
                t.Add(root != null ? Lang.T("aangesloten op {0}", root) : Lang.T("niet aangesloten")); t.Add(Lang.T("geïndexeerd op {0}", Fmt.Date(d.ScannedTicks)));
                t.Add(Lang.T("{0} bestanden in {1} mappen, {2}", Fmt.Num(d.FileCount), Fmt.Num(d.DirCount), Fmt.Size(d.Entries[0].Size)));
                if (d.Total > 0) t.Add(Lang.T("{0} vrij van {1}", Fmt.Size(d.Free), Fmt.Size(d.Total)) + (d.FileSystem.Length > 0 ? " (" + d.FileSystem + ")" : ""));
                what.Text = d.Name + (d.Location.Length > 0 ? "  (" + d.Location + ")" : "");
            }
            else
            {
                int here = 0, bad = 0; long files = 0, bytes = 0;
                foreach (Disk x in main.Disks) { if (main.OnlineAt(x) != null) here++; if (x.ErrorCount > 0) bad++; files += x.FileCount; bytes += x.Entries[0].Size; }
                t.Add(Lang.T("{0} van {1} schijven aangesloten", here, main.Disks.Count)); t.Add(Lang.T("{0} bestanden, {1}", Fmt.Num(files), Fmt.Size(bytes)));
                if (bad > 0) t.Add(Lang.T("{0} onvolledig", bad));
                if (some) { if (main.Disks.Count == 0) t.Clear(); t.Add(Lang.T("{0} vergrendeld", main.Locked.Count)); }
                what.Text = Lang.T("Alle schijven");
            }
            detail.Text = string.Join("   |   ", t.ToArray());
            Style("info");
        }

        public bool Uses(Disk d) { return job != null && job.Replace == d || jobs.Exists(delegate(ScanJob j) { return j.Replace == d; }); }

        public void Add(ScanJob j)
        {
            Predicate<ScanJob> same = delegate(ScanJob x) { return IndexFile.Same(x.Path, j.Path) && x.Replace == j.Replace; };
            if (job != null && same(job) || jobs.Exists(same)) return;
            jobs.Add(j);
            if (!Busy) { results.Clear(); Next(); }
        }

        void Style(string kind)
        {
            Color c = kind == "run" ? Color.FromArgb(53, 132, 228) : kind == "done" ? Color.FromArgb(46, 158, 80) : kind == "warn" ? Color.FromArgb(224, 123, 0) : kind == "fail" ? Color.FromArgb(208, 48, 48) : Color.Gray;
            float a = kind == "info" ? .06f : kind == "run" || kind == "idle" ? .15f : .25f;
            Color b = Theme.Back;
            BackColor = Color.FromArgb((int)(b.R + (c.R - b.R) * a), (int)(b.G + (c.G - b.G) * a), (int)(b.B + (c.B - b.B) * a));
            what.ForeColor = detail.ForeColor = Theme.Text;
            what.BackColor = detail.BackColor = BackColor;
            bool run = kind == "run";
            progress.Visible = stop.Enabled = run; stop.Invalidate(); close.Visible = !run && kind != "info";
            Visible = true;
        }

        void ShowPause(bool on)
        {
            paused = on;
            bool update = job.Replace != null;
            Play(on, on ? "Verder" : "Pauze", on ? Lang.T(update ? "Verder met bijwerken" : "Verder met indexeren") : Lang.T(update ? "Bijwerken pauzeren" : "Indexeren pauzeren"));
            stop.AccessibleName = Lang.T(update ? "Bijwerken stoppen" : "Indexeren stoppen");
            tips.SetToolTip(stop, stop.AccessibleName);
        }

        void Next()
        {
            if (jobs.Count == 0) { updated = job.Replace != null; job = null; scanner = null; timer.Stop(); Finish(); return; }
            ScanJob j = job = jobs[0]; jobs.RemoveAt(0);
            Scanner s = scanner = new Scanner();
            s.OnPassword = delegate(string p, bool wrong) { return Question<string>(s, null, delegate { using (var f = new PasswordForm(p, wrong)) { f.ShowDialog(main); return f.Answer; } }); };
            s.OnError = delegate(string p, string message) { return Question<ErrorAnswer>(s, ErrorAnswer.Skip, delegate { using (var f = new ErrorForm(p, message)) { f.ShowDialog(main); return f.Answer; } }); };
            j.Total = j.Replace == null ? 0 : j.Replace.Entries.Length;
            ShowPause(false); stop.Enabled = pause.Enabled = true; look.Visible = false;
            watch.Reset(); watch.Start();
            Style("run");
            var t = new Thread(delegate()
            {
                try
                {
                    VolumeInfo v = Volumes.Get(j.Path);
                    if (Path.GetPathRoot(Path.GetFullPath(j.Path)) == Path.GetFullPath(j.Path)) j.Used = v.Total - v.Free;
                    j.Result = s.Scan(j.Path, j.Name, j.Location, j.Options);
                    if (j.Result != null && j.Replace != null) j.Changes = j.Result.Changes(j.Replace);
                }
                catch (Exception ex) { j.Error = ex.Message; }
                j.Finished = true;
            });
            t.IsBackground = true; t.Start();
            Step(); timer.Start();
        }

        /// Vanuit de indexeerthread: wacht tot er geen ander venster openstaat en stel dan de vraag.
        T Question<T>(Scanner s, T otherwise, Func<T> ask)
        {
            try
            {
                while (!s.Cancel)
                {
                    bool free = false; T answer = otherwise;
                    main.Invoke((MethodInvoker)delegate { if (!main.CanFocus) return; free = true; answer = ask(); });
                    if (free) return answer;
                    Thread.Sleep(200);
                }
            }
            catch (InvalidOperationException) { s.Stop(); }     // venster gesloten
            return otherwise;
        }

        void Toggle()
        {
            if (!Busy) { main.Update(main.CurrentDisk() == null); return; }
            ShowPause(!paused);
            if (paused) watch.Stop(); else watch.Start();
            scanner.Pause(paused);
            Step();
        }

        /// Stopt ook wat nog in de wachtrij staat.
        public void StopAll()
        {
            jobs.Clear();
            if (Busy) { stop.Enabled = false; scanner.Stop(); }
        }

        static string Clock(TimeSpan t) { return t.TotalHours >= 1 ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds) : string.Format("{0}:{1:00}", t.Minutes, t.Seconds); }

        void Step()
        {
            if (job == null || ending) return;
            if (job.Finished)
            {
                if (!main.CanFocus) return;      // nooit iets vervangen terwijl er een venster over een schijf openstaat
                ending = true;
                try { Ended(job); } finally { ending = false; }
                return;
            }
            // Schatting: bij bijwerken tegenover de vorige keer, anders tegenover de gebruikte ruimte.
            double part = job.Total > 1 ? (double)scanner.Count / job.Total : job.Used > 0 ? (double)scanner.Bytes / job.Used : -1;
            int percent = part < 0 ? -1 : (int)Math.Min(99, part * 100);
            ProgressBarStyle style = percent < 0 && !paused ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
            if (progress.Style != style) progress.Style = style;
            if (percent >= 0) progress.Value = percent;
            what.Text = Lang.T(job.Replace != null ? paused ? "Bijwerken gepauzeerd: {0}" : "Bijwerken: {0}" : paused ? "Indexeren gepauzeerd: {0}" : "Indexeren: {0}", job.Name + (percent < 0 ? "" : "  -  " + percent + "%")) + (jobs.Count > 0 ? "   (" + Lang.T("nog {0} in de wachtrij", jobs.Count) + ")" : "");
            double spent = watch.Elapsed.TotalSeconds;
            var t = new List<string> { Lang.T("{0} items gevonden", Fmt.Num(scanner.Count)), Fmt.Size(scanner.Bytes), Clock(watch.Elapsed) };
            if (spent >= 2) t.Add(Lang.T("{0} per seconde", Fmt.Num((long)(scanner.Count / spent))));
            if (spent >= 4 && part >= .03) t.Add(Lang.T("nog ongeveer {0}", Clock(TimeSpan.FromSeconds(spent * (1 - Math.Min(.99, part)) / Math.Min(.99, part)))));
            if (scanner.Errors > 0) t.Add(Lang.T(scanner.Errors == 1 ? "{0} leesfout" : "{0} leesfouten", Fmt.Num(scanner.Errors)));
            t.Add(scanner.Current);
            detail.Text = string.Join("   |   ", t.ToArray());
        }

        void Ended(ScanJob j)
        {
            watch.Stop();
            if (j.Error != null) results.Add(new Outcome { Kind = "fail", Name = j.Name, Text = j.Error });
            else if (j.Result == null) results.Add(new Outcome { Kind = "fail", Name = j.Name });
            else if (!main.Scanned(j, jobs.Count == 0 && results.Count == 0)) results.Add(new Outcome { Kind = "done", Name = j.Name, Text = Lang.T("Oude index gehouden"), D = j.Replace });
            else
            {
                Disk d = j.Result; int[] c = j.Changes;
                var t = new List<string>();
                if (d.ErrorCount > 0) t.Add(MainForm.Incomplete(d));
                t.Add(Lang.T("{0} bestanden geïndexeerd in {1}", Fmt.Num(d.FileCount), watch.Elapsed.TotalSeconds < 1 ? Lang.T("minder dan 1 seconde") : Clock(watch.Elapsed)));
                t.Add(Lang.T("{0} mappen", Fmt.Num(d.DirCount))); t.Add(Fmt.Size(d.Entries[0].Size));
                if (c != null) t.Insert(0, c[0] + c[1] + c[2] > 0 ? Lang.T("{0} nieuw, {1} verdwenen, {2} gewijzigd", Fmt.Num(c[0]), Fmt.Num(c[1]), Fmt.Num(c[2])) : Lang.T("geen wijzigingen"));
                results.Add(new Outcome { Kind = d.ErrorCount > 0 ? "warn" : "done", Name = d.Name, Text = string.Join("   |   ", t.ToArray()), D = d });
            }
            Next();
        }

        void Finish()
        {
            string kind = "done"; int good = 0; bool stopped = false;
            var bad = new List<string>(); var all = new List<string>();
            foreach (Outcome o in results)
            {
                if (o.Kind == "fail" || o.Kind == "warn" && kind == "done") kind = o.Kind;
                if (o.Kind != "fail") good++; else if (o.Text == null) stopped = true;
                if (o.Kind != "done") bad.Add(o.Name + ": " + (o.Text ?? Lang.T("gestopt")));
                all.Add(o.Name);
            }
            target = null;
            if (results.Count == 1)
            {
                Outcome o = results[0];
                what.Text = Lang.T(stopped ? "Gestopt: {0}" : kind == "fail" ? "Mislukt: {0}" : kind == "warn" ? updated ? "Bijgewerkt, maar onvolledig: {0}" : "Klaar, maar onvolledig: {0}"
                    : updated && o.Text != Lang.T("Oude index gehouden") ? "Bijgewerkt: {0}" : "Klaar: {0}", o.Name);
                detail.Text = o.Text ?? Lang.T("Er is niets bewaard. Een bestaande index blijft zoals hij was.");
                target = o.D;
            }
            else
            {
                what.Text = Lang.T("Klaar: {0} van {1} schijven geïndexeerd", good, results.Count);
                detail.Text = bad.Count > 0 ? string.Join("   |   ", bad.ToArray()) : string.Join(", ", all.ToArray());
            }
            look.Text = Lang.T(target != null && target.ErrorCount > 0 ? "Leesfouten" : "Naar schijf");
            Style(stopped && results.Count == 1 ? "idle" : kind);
            sticky = true; at = main.CurrentDisk();
            ShowIdle();     // zet de knop klaar; het resultaat blijft staan
            if (!stopped && Volumes.Windows && Form.ActiveForm == null)     // venster op de achtergrond: laat de taakbalkknop knipperen
            {
                var f = new Native.FLASHWINFO { hwnd = main.Handle, dwFlags = 2 | 12, uCount = 3 };
                f.cbSize = Marshal.SizeOf(f);
                Native.FlashWindowEx(ref f);
            }
        }
    }

    /// Vraag tijdens het indexeren, met onderaan een rij antwoorden.
    class AskForm : Dialog
    {
        readonly FlowLayoutPanel row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0) };
        protected AskForm(string title, string text, string path) : base(title, "")
        {
            ClientSize = new Size(560, 190); AcceptButton = null; CancelButton = null;
            Wide(new Label { Text = Lang.T(text), AutoSize = true, MaximumSize = new Size(530, 0), Margin = new Padding(3, 3, 3, 6) });
            if (path.Length > 0) Wide(new TextBox { Text = path, ReadOnly = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, TabStop = false });
        }
        protected Button Answers(string text, Action set)
        {
            var b = new Button { Text = Lang.T(text), AutoSize = true };
            b.Click += delegate { set(); Close(); };
            row.Controls.Add(b);
            return b;
        }
        protected void Done() { Wide(row); }
    }

    class PasswordForm : AskForm
    {
        public string Answer;      // null = overslaan
        public PasswordForm(string path, bool wrong)
            : base("Wachtwoord nodig", wrong ? "Dat wachtwoord klopt niet. Probeer opnieuw:" : "Dit archief is beveiligd met een wachtwoord:", path)
        {
            var pw = new TextBox { UseSystemPasswordChar = true };
            var show = new CheckBox { Text = Lang.T("Wachtwoord tonen"), AutoSize = true };
            show.CheckedChanged += delegate { pw.UseSystemPasswordChar = !show.Checked; };
            Line("Wachtwoord:", pw); Wide(show);
            Button ok = Answers("OK", delegate { Answer = pw.Text; });
            ok.Enabled = false; pw.TextChanged += delegate { ok.Enabled = pw.Text.Length > 0; };
            CancelButton = Answers("Overslaan", delegate { Answer = null; });
            Answers("Alle met wachtwoord overslaan", delegate { Answer = Scanner.SkipAll; });
            AcceptButton = ok; Done();
            Shown += delegate { Activate(); pw.Focus(); };
        }
    }

    /// Korte vraag met eigen knoppen; Answer is het nummer van de knop. Sluiten telt als "Sluiten" of de laatste knop.
    class QuestionForm : AskForm
    {
        public int Answer = -1;
        public QuestionForm(string title, string text, params string[] buttons) : base(title, text, "")
        {
            for (int i = 0; i < buttons.Length; i++) { int k = i; Button b = Answers(buttons[i], delegate { Answer = k; }); if (i == 0) AcceptButton = b; }
            Done();
        }
    }

    class ExistsForm : AskForm
    {
        public DialogResult Answer = DialogResult.Cancel;
        public ExistsForm(string name, string path) : base("Schijf toevoegen", Lang.T("Deze schijf staat al in de catalogus als \"{0}\".", name), path)
        {
            AcceptButton = Answers("Bijwerken", delegate { Answer = DialogResult.Yes; });
            Answers("Apart toevoegen", delegate { Answer = DialogResult.No; });
            CancelButton = Answers("Annuleren", delegate { Answer = DialogResult.Cancel; });
            Done();
        }
    }

    class UnsavedForm : AskForm
    {
        public DialogResult Answer = DialogResult.Cancel;
        public UnsavedForm(string path) : base("Mr.index", "Nog niet bewaard:\n\nAls je nu verdergaat, ben je de laatste wijzigingen kwijt.", path)
        {
            AcceptButton = Answers("Bewaren...", delegate { Answer = DialogResult.Yes; });
            Answers("Niet bewaren", delegate { Answer = DialogResult.No; });
            CancelButton = Answers("Annuleren", delegate { Answer = DialogResult.Cancel; });
            Done();
        }
    }

    class ErrorForm : AskForm
    {
        public ErrorAnswer Answer = ErrorAnswer.Skip;
        public ErrorForm(string path, string message) : base("Leesfout", message, path)
        {
            AcceptButton = CancelButton = Answers("Overslaan", delegate { Answer = ErrorAnswer.Skip; });
            Answers("Alle fouten overslaan", delegate { Answer = ErrorAnswer.SkipAll; });
            Answers("Opnieuw proberen", delegate { Answer = ErrorAnswer.Retry; });
            Answers("Indexeren stoppen", delegate { Answer = ErrorAnswer.Stop; });
            Done();
        }
    }
}
