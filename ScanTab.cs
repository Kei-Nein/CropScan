using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CropScan
{
    /// <summary>The scanner's glass: shows the preview and the area that will be scanned. Drag to choose an area.</summary>
    public class TrayView : Control
    {
        public double BedW = 8.5, BedH = 11.7; public Bitmap Image; public RectangleF ImageArea { get; set; } public RectangleF Area { get; set; } public event Action Drawn; PointF from; bool drag;
        public TrayView() { DoubleBuffered = true; BackColor = Ui.Back; }
        Rectangle Bed() { double z = Math.Min((Width - Ui.S(30)) / BedW, (Height - Ui.S(30)) / BedH); if (z < 1) z = 1; int w = (int)(BedW * z), h = (int)(BedH * z); return new Rectangle((Width - w) / 2, (Height - h) / 2, w, h); }
        Rectangle Px(RectangleF a) { var r = Bed(); double z = r.Width / BedW; return new Rectangle(r.X + (int)(a.X * z), r.Y + (int)(a.Y * z), (int)(a.Width * z), (int)(a.Height * z)); }
        PointF Inch(Point p) { var r = Bed(); double z = r.Width / BedW; return new PointF((float)Math.Max(0, Math.Min(BedW, (p.X - r.X) / z)), (float)Math.Max(0, Math.Min(BedH, (p.Y - r.Y) / z))); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var r = Bed(); g.FillRectangle(Brushes.White, r); g.InterpolationMode = InterpolationMode.HighQualityBilinear; if (Image != null) g.DrawImage(Image, Px(ImageArea.IsEmpty ? new RectangleF(0, 0, (float)BedW, (float)BedH) : ImageArea));
            else TextRenderer.DrawText(g, "Click Preview to see what's on the glass.\nDrag here to scan only part of it.", Font, r, Color.Gray, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            var a = Area.IsEmpty ? r : Px(Area); using (var dim = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) using (var o = new Region(r)) { o.Exclude(a); g.FillRegion(dim, o); } using (var p = new Pen(Ui.Accent, Ui.S(2))) g.DrawRectangle(p, a);
        }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { drag = true; from = Inch(e.Location); } }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = Cursors.Cross; if (!drag) return; var q = Inch(e.Location); var a = RectangleF.FromLTRB(Math.Min(q.X, from.X), Math.Min(q.Y, from.Y), Math.Max(q.X, from.X), Math.Max(q.Y, from.Y)); if (a.Width < 0.4 || a.Height < 0.4) return; Area = a; Invalidate(); if (Drawn != null) Drawn();
        }
        protected override void OnMouseUp(MouseEventArgs e) { drag = false; }
    }

    public partial class MainForm
    {
        public static IScanners Scanners = new WiaScanners(); public static string DocDir;
        static readonly object[][] Sizes = { new object[] { "Letter (8.5 x 11 in)", 8.5, 11.0 }, new object[] { "Legal (8.5 x 14 in)", 8.5, 14.0 }, new object[] { "A4 (210 x 297 mm)", 8.27, 11.69 }, new object[] { "A5 (148 x 210 mm)", 5.83, 8.27 }, new object[] { "Photo 8 x 10 in", 8.0, 10.0 }, new object[] { "Photo 5 x 7 in", 5.0, 7.0 }, new object[] { "Photo 4 x 6 in", 4.0, 6.0 }, new object[] { "Photo 3.5 x 5 in", 3.5, 5.0 }, new object[] { "Business card", 3.5, 2.0 } };
        const string Drawn1 = "Area I drew on the preview", Full = "Full tray";
        TabPage scanPage; ComboBox sScanner, sMode, sSource, sSize, sColor, sDpi, sRotate, sFormat; CheckBox sSkew; IDisposable watch; DateTime lastScan; bool pressedEarly; Button scanNext; Label scanNote; ScanItem newest; TrackBar sBright, sContrast; Label sBrightL, sContrastL, sDir, sInfo; Button sPreview, sScan; TrayView tray; ScannerCaps caps = new ScannerCaps(); bool scanning, scanFill, scanAsked; string scanDir; readonly Dictionary<string, string> scanSet = new Dictionary<string, string>();

        ComboBox Pick(params string[] l) { var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Ui.Panel, ForeColor = Ui.Text, Width = Ui.S(212), Margin = new Padding(Ui.S(3), Ui.S(5), Ui.S(3), Ui.S(3)) }; c.Items.AddRange(l); if (l.Length > 0) c.SelectedIndex = 0; return c; }
        static void Choose(ComboBox c, string v) { int i = c.Items.Cast<object>().ToList().FindIndex(o => o.ToString() == v); if (i >= 0) c.SelectedIndex = i; else if (c.SelectedIndex < 0 && c.Items.Count > 0) c.SelectedIndex = 0; }
        TabPage BuildScan()
        {
            scanPage = new TabPage("1. Scan") { BackColor = Ui.Back }; tray = new TrayView { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10f) };
            sScanner = Pick(); sMode = Pick("Photo", "Document"); sSource = Pick("Flatbed"); sSize = Pick(Full, Drawn1); sColor = Pick("Color", "Grayscale", "Black & white"); sDpi = Pick("300 dpi", "600 dpi"); sRotate = Pick("None", "90° right", "180°", "90° left"); sFormat = Pick("JPEG", "PNG", "TIFF"); sSkew = new CheckBox { Text = "Correct skew", AutoSize = true, Margin = new Padding(Ui.S(4), Ui.S(8), 0, 0) };
            sBright = Slider(-100, 100, 0, 25); sContrast = Slider(-100, 100, 0, 25); sBright.Width = sContrast.Width = Ui.S(212); sBrightL = Lbl(""); sContrastL = Lbl(""); sDir = Lbl(""); sDir.MaximumSize = new Size(Ui.S(212), 0); sInfo = Lbl(""); sInfo.MaximumSize = new Size(Ui.S(330), 0); sInfo.ForeColor = Ui.Dim;
            var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(Ui.S(4)) }; int n = 0; Action<Control, Control> row = (a, b) => { t.Controls.Add(a, 0, n); t.Controls.Add(b, 1, n++); };
            row(Lbl("Scanner"), sScanner); row(Lbl(""), Btn("Look for scanners", (s, e) => FindScanners())); row(Lbl(""), sSetBtn = Btn("Set up the scanner's button...", (s, e) => SetUpButton())); sSetBtn.Visible = false; row(Lbl("Mode"), sMode); row(Lbl("Source"), sSource); row(Lbl("Size"), sSize); row(Lbl("Image type"), sColor); row(Lbl("Resolution"), sDpi); row(Lbl("Rotate"), sRotate); row(Lbl(""), sSkew); row(sBrightL, sBright); row(sContrastL, sContrast); row(Lbl("File type"), sFormat); row(Lbl("Saves to"), sDir); row(Lbl(""), Btn("Change folder...", (s, e) => PickScanDir()));
            var side = new Panel { Dock = DockStyle.Left, Width = Ui.S(370), AutoScroll = true }; side.Controls.Add(t); var foot = Flow(sPreview = Btn("Preview", (s, e) => StartScan(true)), sScan = Btn("Scan", (s, e) => StartScan(false), true), sDelete = Btn("Delete last scan", (s, e) => DeleteLast()), sInfo); sDelete.Enabled = false; foot.Dock = DockStyle.Bottom; var left = new Panel { Dock = DockStyle.Left, Width = Ui.S(370) }; side.Dock = DockStyle.Fill; left.Controls.Add(side); left.Controls.Add(foot);
            scanPage.Controls.Add(tray); scanPage.Controls.Add(left);
            sScanner.SelectedIndexChanged += (s, e) => { if (!scanFill) LoadCaps(); };
            sMode.SelectedIndexChanged += (s, e) => ScanMode(); EventHandler up = (s, e) => ScanInfo(); sColor.SelectedIndexChanged += up; sDpi.SelectedIndexChanged += up; sBright.ValueChanged += up; sContrast.ValueChanged += up;
            sSize.SelectedIndexChanged += (s, e) => { if (scanFill) return; string v = sSize.Text; var z = Sizes.FirstOrDefault(x => (string)x[0] == v); if (v == Full) tray.Area = RectangleF.Empty; else if (z != null) tray.Area = new RectangleF(0, 0, (float)Math.Min(caps.BedW, (double)z[1]), (float)Math.Min(caps.BedH, (double)z[2])); tray.Invalidate(); ScanInfo(); };
            tray.Drawn += () => { scanFill = true; sSize.SelectedItem = Drawn1; scanFill = false; ScanInfo(); };
            tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedTab != scanPage) return; ScanInfo(); if (!scanAsked) { scanAsked = true; FindScanners(); } };
            FormClosing += (s, e) => SaveScanSet(); FormClosed += (s, e) => WatchButton(false); Shown += (s, e) => { LoadScanSet(); WatchButton(true); if (PressAtStart != null) ButtonPressed(PressAtStart); }; ScanMode(); return scanPage;
        }
        public string PressAtStart; Button sSetBtn; ButtonPipe pipe;
        void WatchButton(bool on)
        {
            if (watch != null) { watch.Dispose(); watch = null; } if (pipe != null) { pipe.Dispose(); pipe = null; }
            if (on) { Action<string> p = id => Ui1(() => ButtonPressed(id)); watch = Scanners.Watch(p); pipe = new ButtonPipe(p); }
        }
        /// <summary>The ID under which Windows knows the chosen scanner's button, and who gets it now.</summary>
        ButtonSetup.State ButtonNow(out string id, out string other)
        {
            id = other = null; var d = sScanner.SelectedItem as ScannerInfo; if (d == null) return ButtonSetup.State.NoButton;
            foreach (var x in new[] { d.Id }.Concat(d.Also ?? new List<string>())) { var s = ButtonSetup.Get(x, Application.ExecutablePath, out other); if (s != ButtonSetup.State.NoButton) { id = x; return s; } }
            return ButtonSetup.State.NoButton;
        }
        void ShowButtonSetup() { string id, other; sSetBtn.Visible = ButtonNow(out id, out other) == ButtonSetup.State.Other; }
        void SetUpButton()
        {
            string id, other; if (ButtonNow(out id, out other) != ButtonSetup.State.Other) { ShowButtonSetup(); return; }
            if (other != null && MessageBox.Show(this, "The scanner's button now opens " + other + ".\n\nUse it for CropScan instead?", "CropScan", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            sSetBtn.Enabled = false; sInfo.Text = "Windows will ask for permission. Click Yes."; string exe = Application.ExecutablePath;
            System.Threading.ThreadPool.QueueUserWorkItem(_ => { bool ok = ButtonSetup.Elevate(id, exe); Ui1(() => { sSetBtn.Enabled = true; ShowButtonSetup(); sInfo.Text = ok && !sSetBtn.Visible ? "Done. Press the button on the scanner to scan." : "The scanner's button was not set up."; }); });
        }
        /// <summary>The button on the scanner: the same as clicking Scan, with the settings on the Scan tab.</summary>
        void ButtonPressed(string id)
        {
            if ((DateTime.UtcNow - lastScan).TotalSeconds < 2) return; if (scanning) { return; }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; Activate(); scanSet["scanner"] = id; int i = sScanner.Items.Cast<ScannerInfo>().ToList().FindIndex(x => x.Is(id));
            if (i >= 0 && i == sScanner.SelectedIndex) { StartScan(false); return; }
            pressedEarly = true; if (i >= 0) { tabs.SelectedTab = scanPage; sScanner.SelectedIndex = i; } else if (scanAsked) { tabs.SelectedTab = scanPage; FindScanners(); } else tabs.SelectedTab = scanPage;      // choose that scanner first; UseCaps goes on from here
        }
        bool DocMode { get { return sMode.SelectedIndex == 1; } }
        void ScanMode()
        {
            // The usual choice for each mode; everything can still be changed.
            string f = sFormat.Text; sFormat.Items.Clear(); sFormat.Items.AddRange(DocMode ? new object[] { "PDF", "JPEG", "PNG", "TIFF" } : new object[] { "JPEG", "PNG", "TIFF" }); Choose(sFormat, DocMode ? "PDF" : f == "PDF" ? "JPEG" : f); Choose(sDpi, DocMode ? "300 dpi" : "600 dpi"); sSkew.Checked = DocMode; ScanInfo();
        }
        string SaveDir() { return DocMode ? DocDir ?? (DocDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Scanned documents")) : scanDir ?? inDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Scans"); }
        string PhotoDir() { string d = SaveDir(); if (inDir != null && string.Equals(Path.GetFullPath(inDir).TrimEnd('\\'), Path.GetFullPath(d).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return outDir; var p = Directory.GetParent(d.TrimEnd('\\')); return Path.Combine(p == null ? d : p.FullName, "Cropped photos"); }
        ScanSettings ScanNow(bool preview)
        {
            var s = new ScanSettings { Document = DocMode, Source = sSource.Text, Size = sSize.Text, Color = sColor.Text, Dpi = Dpi1(), Bright = sBright.Value, Contrast = sContrast.Value, Turns = sRotate.SelectedIndex, Deskew = sSkew.Checked, Format = sFormat.Text, Area = tray.Area };
            if (preview) { s.Area = RectangleF.Empty; s.Dpi = caps.Dpi.Where(d => d >= 75).DefaultIfEmpty(100).Min(); s.Turns = 0; s.Deskew = false; s.Format = "PNG"; s.Source = caps.Flatbed ? "Flatbed" : s.Source; } return s;
        }
        int Dpi1() { int d; return int.TryParse(sDpi.Text.Replace(" dpi", ""), out d) ? d : 300; }
        double Pixels() { double w = tray.Area.IsEmpty ? caps.BedW : tray.Area.Width, h = tray.Area.IsEmpty ? caps.BedH : tray.Area.Height; return w * h * Dpi1() * (double)Dpi1(); }
        void ScanInfo()
        {
            if (sInfo == null || sContrastL == null) return; sBrightL.Text = "Brightness (" + sBright.Value + ")"; sContrastL.Text = "Contrast (" + sContrast.Value + ")"; sDir.Text = DocMode ? SaveDir() : "Original scans: " + SaveDir() + "\nCropped photos: " + PhotoDir(); if (scanning) return; double mp = Pixels() / 1e6;
            sInfo.Text = mp > 320 ? "That is too big to handle (" + mp.ToString("0") + " megapixels). Pick a lower resolution or a smaller area." : DocMode ? "Documents are saved as they are, without photo cropping." : "Each scan is cropped, rotated and saved as separate photos. The original scan is kept too."; sInfo.ForeColor = mp > 320 ? Ui.Warn : Ui.Dim; sScan.Enabled = mp <= 320 && sScanner.SelectedItem != null; sPreview.Enabled = sScanner.SelectedItem != null;
        }

        // ---------- scanner ----------
        void Busy(bool on, string text) { scanning = on; scanNext.Enabled = !on; scanNext.Text = on ? "Scanning..." : "Scan next"; sScan.Enabled = sPreview.Enabled = sScanner.Enabled = !on; ShowDelete(); if (!on) ScanInfo(); if (text != null) { sInfo.Text = text; sInfo.ForeColor = Ui.Text; } }
        void FindScanners()
        {
            if (scanning) return; Busy(true, "Looking for scanners..."); var want = pressedEarly || sScanner.SelectedItem == null ? Get1("scanner") : ((ScannerInfo)sScanner.SelectedItem).Id;
            WiaScanners.Run(() =>
            {
                List<ScannerInfo> l = null; string err = null; try { l = Scanners.List(); } catch (Exception ex) { err = WiaScanners.Explain(ex); }
                Ui1(() =>
                {
                    scanFill = true; sScanner.Items.Clear(); if (l != null) sScanner.Items.AddRange(l.ToArray()); int i = l == null ? -1 : l.FindIndex(x => x.Is(want)); if (i < 0) pressedEarly = false; if (sScanner.Items.Count > 0) sScanner.SelectedIndex = Math.Max(0, i); scanFill = false;
                    Busy(false, err ?? (sScanner.Items.Count == 0 ? "No scanner found. Turn it on, connect it, then click Look for scanners." : null)); if (sScanner.Items.Count > 0) LoadCaps();
                });
            });
        }
        void LoadCaps()
        {
            var d = sScanner.SelectedItem as ScannerInfo; if (d == null || scanning) return; Busy(true, "Asking the scanner what it can do...");
            WiaScanners.Run(() =>
            {
                ScannerCaps c = null; string err = null; try { c = Scanners.Caps(d.Id); } catch (Exception ex) { err = WiaScanners.Explain(ex); }
                Ui1(() => { if (c == null) { c = new ScannerCaps(); c.Dpi.AddRange(new[] { 100, 200, 300, 600, 1200 }); capsOk = false; } else capsOk = true; UseCaps(c); ShowButtonSetup(); Busy(false, err); if (pressedEarly) { pressedEarly = false; if (err == null) StartScan(false); } });
            });
        }
        bool capsOk;
        void UseCaps(ScannerCaps c)
        {
            caps = c; tray.BedW = c.BedW; tray.BedH = c.BedH; string size = sSize.Text, src = sSource.Text, dpi = sDpi.Text; scanFill = true;
            sSource.Items.Clear(); if (c.Flatbed) sSource.Items.Add("Flatbed"); if (c.Feeder) sSource.Items.Add("Feeder, one side"); if (c.Feeder && c.Duplex) sSource.Items.Add("Feeder, both sides"); Choose(sSource, src);
            sSize.Items.Clear(); sSize.Items.Add(Full); foreach (var z in Sizes) if ((double)z[1] <= c.BedW + 0.05 && (double)z[2] <= c.BedH + 0.05) sSize.Items.Add(z[0]); sSize.Items.Add(Drawn1); Choose(sSize, size); if (tray.Area.Right > c.BedW + 0.01 || tray.Area.Bottom > c.BedH + 0.01) { tray.Area = RectangleF.Empty; sSize.SelectedItem = Full; }
            sDpi.Items.Clear(); foreach (int d in c.Dpi) sDpi.Items.Add(d + " dpi"); Choose(sDpi, c.Dpi.Any(d => d + " dpi" == dpi) ? dpi : c.Dpi.OrderBy(d => Math.Abs(d - (DocMode ? 300 : 600))).First() + " dpi"); scanFill = false; tray.Invalidate();
        }
        void StartScan(bool preview)
        {
            var d = sScanner.SelectedItem as ScannerInfo; if (d == null || scanning) return; var s = ScanNow(preview); if (!preview && Pixels() > 320e6) return; string dir = SaveDir(); bool doc = DocMode, ask = !capsOk; SaveScanSet(); Busy(true, preview ? "Previewing..." : "Scanning...");
            WiaScanners.Run(() =>
            {
                string err = null; var made = new List<string>(); Bitmap show = null; ScannerCaps fresh = null; string tmp = Path.Combine(Path.GetTempPath(), "CropScan-scan"); var raw = new List<string>();
                try
                {
                    Directory.CreateDirectory(tmp); if (ask) fresh = Scanners.Caps(d.Id); raw = Scanners.Scan(d.Id, s, tmp);
                    if (raw.Count > 0) { if (!preview) { Directory.CreateDirectory(dir); foreach (var r in raw) made.Add(ScanFile.Finish(r, s, ScanFile.NewName(dir, ScanFile.Ext(s.Format)))); } show = Small(raw[raw.Count - 1]); }
                }
                catch (Exception ex) { err = WiaScanners.Explain(ex); }
                foreach (var r in raw) try { File.Delete(r); } catch (Exception) { }
                Ui1(() =>
                {
                    if (fresh != null) { capsOk = true; UseCaps(fresh); } if (show != null) { if (tray.Image != null) tray.Image.Dispose(); tray.Image = show; tray.ImageArea = s.Area; tray.Invalidate(); }
                    if (!preview && made.Count > 0) lastMade = made; if (!doc) foreach (var f in made) AddScan(f); if (!string.IsNullOrEmpty(err)) tabs.SelectedTab = scanPage; if (!preview) lastScan = DateTime.UtcNow;
                    Busy(false, err == "" || (err == null && raw.Count == 0) ? "Scan cancelled." : err ?? (preview ? "Drag on the preview to scan only part of it, or click Scan." : "Saved " + string.Join(", ", made.Select(Path.GetFileName)) + (s.Deskew || s.Turns > 0 ? " (the picture here shows it before straightening and rotating)" : "") + (doc ? "." : " and cropped it. Put the next photos on the glass and click Scan next.")));
                });
            });
        }
        static Bitmap Small(string f) { using (var b = new Bitmap(f)) { double z = Math.Min(1, 1400.0 / Math.Max(b.Width, b.Height)); var o = new Bitmap(Math.Max(1, (int)(b.Width * z)), Math.Max(1, (int)(b.Height * z))); using (var g = Graphics.FromImage(o)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(b, new Rectangle(0, 0, o.Width, o.Height), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel); } return o; } }
        /// <summary>Puts a new scan in the list and lets it be cropped, without disturbing anything else.</summary>
        void AddScan(string f)
        {
            if (saving) { var w = new Timer { Interval = 500 }; w.Tick += (o, e) => { if (saving) return; w.Dispose(); AddScan(f); }; w.Start(); return; }
            string dir = Path.GetDirectoryName(f); if (inDir == null || !string.Equals(Path.GetFullPath(inDir).TrimEnd('\\'), Path.GetFullPath(dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { OpenFolder(dir); ShowNew(scans.FirstOrDefault(x => string.Equals(x.Path, f, StringComparison.OrdinalIgnoreCase))); return; }
            if (scans.Any(x => string.Equals(x.Path, f, StringComparison.OrdinalIgnoreCase))) return; var s = new ScanItem { Path = f }; scans.Add(s); list.Items.Add(new ListViewItem(new[] { s.Name, "" })); Row(s); Queue(s, false); ShowNew(s);
        }
        /// <summary>After a scan: show it on the auto crop tab, where its crop squares appear, ready to fix or to scan the next one.</summary>
        void ShowNew(ScanItem s)
        {
            if (s == null) return; s.Fresh = true; newest = s; scanNext.Visible = true; drawBoxes.Checked = false; tabs.SelectedTab = autoPage; int i = scans.IndexOf(s); list.Items[i].Selected = true; list.Items[i].EnsureVisible(); Status();
        }
        void ScanNote()
        {
            if (scanNote == null) return; var s = newest; if (s == null || !scans.Contains(s)) { scanNote.Text = ""; return; } int n = s.Boxes.Count; string p = n == 1 ? "1 photo" : n + " photos";
            scanNote.Text = s.Error != null ? "The new scan could not be read." : !s.Done ? "Cropping the new scan..." : "New scan: " + p + (!s.NeedsSave ? " saved, original kept. Fix anything here, or click Scan next." : autoSave.Checked ? ", saving..." : ". Automatic saving is off, so click Save all photos.");
        }
        void PickScanDir()
        {
            using (var d = new FolderBrowserDialog { Description = DocMode ? "Choose where scanned documents are saved" : "Choose where new scans are saved", SelectedPath = SaveDir() })
                if (d.ShowDialog(this) == DialogResult.OK) { if (DocMode) DocDir = d.SelectedPath; else scanDir = d.SelectedPath; ScanInfo(); }
        }

        // ---------- remembering the settings ----------
        string Get1(string k) { string v; return scanSet.TryGetValue(k, out v) ? v : ""; }
        static string ScanSetFile() { return LastFile == null ? null : Path.Combine(Path.GetDirectoryName(LastFile), "scan-settings.txt"); }
        void LoadScanSet()
        {
            try
            {
                string f = ScanSetFile(); if (f == null || !File.Exists(f)) return; foreach (var l in File.ReadAllLines(f)) { int i = l.IndexOf('='); if (i > 0) scanSet[l.Substring(0, i)] = l.Substring(i + 1); }
                int px; if (int.TryParse(Get1("listwidth"), out px) && px >= 100 && px < 1000) list.Width = Ui.S(px); if (int.TryParse(Get1("photowidth"), out px) && px > 0) sideWish = Ui.S(px); SizeSide();
                Choose(sMode, Get1("mode")); Choose(sColor, Get1("color")); if (Get1("dpi") != "") { if (!sDpi.Items.Contains(Get1("dpi"))) sDpi.Items.Add(Get1("dpi")); Choose(sDpi, Get1("dpi")); } Choose(sFormat, Get1("format")); int n; if (int.TryParse(Get1("rotate"), out n) && n >= 0 && n < 4) sRotate.SelectedIndex = n; sSkew.Checked = Get1("skew") == "1"; if (int.TryParse(Get1("bright"), out n)) sBright.Value = Math.Max(-100, Math.Min(100, n)); if (int.TryParse(Get1("contrast"), out n)) sContrast.Value = Math.Max(-100, Math.Min(100, n)); if (Get1("docs") != "") DocDir = Get1("docs");
                string z = Get1("size"); if (z != "" && z != Drawn1) { if (!sSize.Items.Contains(z)) sSize.Items.Insert(1, z); Choose(sSize, z); }
            }
            catch (Exception) { }
        }
        void SaveScanSet()
        {
            string f = ScanSetFile(); if (f == null) return; var d = sScanner.SelectedItem as ScannerInfo;
            try { File.WriteAllLines(f, new[] { "scanner=" + (d == null ? Get1("scanner") : d.Id), "mode=" + sMode.Text, "size=" + sSize.Text, "color=" + sColor.Text, "dpi=" + sDpi.Text, "rotate=" + sRotate.SelectedIndex, "skew=" + (sSkew.Checked ? 1 : 0), "bright=" + sBright.Value, "contrast=" + sContrast.Value, "format=" + sFormat.Text, "docs=" + (DocDir ?? ""), "listwidth=" + (int)Math.Round(list.Width / Ui.K), "photowidth=" + (int)Math.Round(sideWish / Ui.K) }); } catch (Exception) { }
        }
    }
}
