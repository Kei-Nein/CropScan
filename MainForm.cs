using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace CropScan
{
    public class ScanItem
    {
        public string Path, Error; public bool Done, Edited, NeedsSave = true, Busy, Fresh;      // Fresh: just scanned here, so its photos are saved without waiting for a change
       
        public DateTime EditAt; public int Version;                                 // bumped on every change so late results are ignored
        public List<PhotoBox> Boxes = new List<PhotoBox>();
        public List<string> Saved = new List<string>();     // files this program wrote for the scan
        public string Name { get { return System.IO.Path.GetFileNameWithoutExtension(Path); } }
    }

    public partial class MainForm : Form
    {
        readonly List<ScanItem> scans = new List<ScanItem>();
        readonly LinkedList<Action<Uprighter>> jobs = new LinkedList<Action<Uprighter>>();
        readonly Stack<Tuple<ScanItem, List<PhotoBox>, bool>> undo = new Stack<Tuple<ScanItem, List<PhotoBox>, bool>>();
        string inDir, outDir; ScanItem cur; int pending, total; volatile bool closing, stopSave; bool saving, quiet, saveAllNext, closeNext, loading, changed;

        TabControl tabs; ListView list; ScanCanvas canvas; PhotoGrid strip; TrackBar split, trim, tilt; Label splitL, trimL, tiltL, status; ProgressBar bar;
        CheckBox autoSave, drawBoxes, trimWhite; Button saveBtn; readonly System.Windows.Forms.Timer slide = new System.Windows.Forms.Timer { Interval = 250 }, auto = new System.Windows.Forms.Timer { Interval = 2000 };

        public MainForm(string startDir)
        {
            Text = "CropScan"; Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); BackColor = Ui.Back; ForeColor = Ui.Text; Font = new Font("Segoe UI", 9f); KeyPreview = true;
            ClientSize = new Size(Ui.S(1360), Ui.S(840)); MinimumSize = new Size(Ui.S(1000), Ui.S(640)); StartPosition = FormStartPosition.CenterScreen;
            Build();
            slide.Tick += (s, e) => { slide.Stop(); if (cur != null && !cur.Edited) Queue(cur, true); };
            auto.Tick += (s, e) => { if (changed) SaveProgress(); AutoSave(false); }; auto.Start();
            int workers = Math.Max(1, Math.Min(6, Environment.ProcessorCount / 2));
            for (int i = 0; i < workers; i++) new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
            StartFaces(); dupTimer.Tick += (s, e) => DupTick(); dupTimer.Start();
            Shown += (s, e) => { var d = startDir ?? LastFolder(); if (d != null && Directory.Exists(d)) OpenFolder(d); };
            FormClosing += (s, e) =>
            {
                StoreFields(); if (!saving) AutoSave(true);
                if (saving && quiet) { e.Cancel = true; closeNext = true; Enabled = false; status.Text = "Saving your last changes, then closing..."; return; }
                if (saving && MessageBox.Show(this, "Photos are still being saved. Close anyway?", Text, MessageBoxButtons.YesNo) == DialogResult.No) { e.Cancel = true; return; }
                Look(null); closing = true; stopSave = true; if (changed) SaveProgress();
            };
        }

        // ---------- layout ----------
        Button Btn(string t, EventHandler h, bool main = false)
        {
            var b = new Button { Text = t, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = main ? Ui.Accent : Ui.Panel, ForeColor = main ? Color.White : Ui.Text, Margin = new Padding(Ui.S(3)), Padding = new Padding(Ui.S(5), Ui.S(2), Ui.S(5), Ui.S(2)), UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderColor = Color.FromArgb(80, 82, 88); b.Click += h; return b;
        }
        static Label Lbl(string t) { return new Label { Text = t, AutoSize = true, Margin = new Padding(Ui.S(4), Ui.S(8), Ui.S(4), 0) }; }
        static FlowLayoutPanel Flow(params Control[] c) { var f = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(Ui.S(4)) }; f.Controls.AddRange(c); return f; }
        TrackBar Slider(int min, int max, int v, int tick) { return new TrackBar { Minimum = min, Maximum = max, Value = v, TickFrequency = tick, Width = Ui.S(300), Height = Ui.S(36), AutoSize = false, BackColor = Ui.Back }; }

        TabPage autoPage, tagPage;
        void Build()
        {
            var top = Flow(Btn("Open scans folder...", (s, e) => PickIn()), scanNext = Btn("Scan next", (s, e) => StartScan(false), true), Btn("Save photos to...", (s, e) => PickOut()), saveBtn = Btn("Save all photos", (s, e) => SaveAll(), true), Btn("Undo  (Ctrl+Z)", (s, e) => Undo()), autoSave = new CheckBox { Text = "Save my changes automatically", Checked = true, AutoSize = true, Margin = new Padding(Ui.S(8), Ui.S(8), 0, 0) });
            bar = new ProgressBar { Width = Ui.S(200), Height = Ui.S(20), Margin = new Padding(Ui.S(14), Ui.S(9), Ui.S(4), 0), Visible = false }; status = Lbl("Open the folder with your scans to begin."); status.Margin = new Padding(Ui.S(8), Ui.S(10), 0, 0);
            top.Controls.Add(bar); top.Controls.Add(status);

            tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(Ui.S(16), Ui.S(5)) };
            var p1 = autoPage = new TabPage("2. Auto crop and rotate") { BackColor = Ui.Back }; tagPage = BuildTags(); BuildDupes(); BuildScan();
            tabs.TabPages.AddRange(new[] { scanPage, autoPage, tagPage, dupPage }); tabs.SelectedTab = autoPage;      // Scan comes first, but the program opens on the photos

            list = new ListView { Dock = DockStyle.Left, Width = Ui.S(230), View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, BackColor = Ui.Panel, ForeColor = Ui.Text, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable };
            list.Columns.Add("Scan", Ui.S(140)); list.Columns.Add("Photos", Ui.S(66));
            list.SelectedIndexChanged += (s, e) => { if (list.SelectedIndices.Count > 0) ShowScan(scans[list.SelectedIndices[0]]); };

            canvas = new ScanCanvas { Dock = DockStyle.Fill, Message = "Open the folder with your scans to begin." };
            var hint = new Label { Dock = DockStyle.Bottom, AutoSize = false, Height = Ui.S(24), ForeColor = Ui.Dim, TextAlign = ContentAlignment.MiddleCenter, Text = "Before: drag an outline to fix it. Drag on an empty area to add a photo. Orange = worth checking." };
            drawBoxes = new CheckBox { Text = "Draw boxes: every drag adds a photo", AutoSize = true, Margin = new Padding(Ui.S(6), Ui.S(8), Ui.S(8), 0) }; drawBoxes.CheckedChanged += (s, e) => canvas.DrawMode = drawBoxes.Checked;
            var canvasTools = Flow(drawBoxes, Btn("Clear all boxes on this scan", (s, e) => ClearBoxes()), scanNote = Lbl("")); scanNext.Visible = false; scanNote.ForeColor = Ui.Accent;
            canvas.SelectionChanged += () => { var it = strip.Items.FirstOrDefault(i => i.Box == canvas.Selected); strip.Current = it; strip.Invalidate(); };
            canvas.BeforeEdit += () => PushUndo(cur); canvas.EditFinished += () => BoxChanged(cur, canvas.Selected);

            split = Slider(0, 100, 50, 10); trim = Slider(0, 100, 50, 10); splitL = Lbl(""); trimL = Lbl(""); trimWhite = new CheckBox { Text = "Trim white borders and corner holders", Checked = true, AutoSize = true, Margin = new Padding(Ui.S(6)) };
            EventHandler sl = (s, e) =>
            {
                SliderText();
                if (cur != null && cur.Edited) { status.Text = "You fixed this scan by hand, so the sliders leave it alone. Use \"Detect this scan again\" to start it over."; return; }
                slide.Stop(); slide.Start();
            };
            split.ValueChanged += sl; trim.ValueChanged += sl; trimWhite.CheckedChanged += sl; SliderText();
            var side = new Panel { Dock = DockStyle.Right, Width = Ui.S(336), Padding = new Padding(Ui.S(4)) }; sidePanel = side;
            var set = Flow(splitL, split, trimL, trim, trimWhite, Btn("Trim borders on all photos", (s, e) => TidyAll()), Btn("Detect this scan again", (s, e) => Redetect()), Btn("Use for all scans", (s, e) => ApplyAll()), Btn("Reset", (s, e) => { split.Value = 50; trim.Value = 50; }));
            strip = new PhotoGrid { Dock = DockStyle.Fill, Cell = 152, Fit = true, Empty = "Cropped photos appear here." };
            strip.CurrentChanged += () => { canvas.Selected = strip.Current == null ? null : strip.Current.Box; canvas.Invalidate(); };
            strip.Opened += () => OpenInReview(strip.Current); strip.RotateClicked += () => Turn(1); strip.DeleteClicked += Remove;
            var rot = Flow(Btn("Rotate 90°", (s, e) => Turn(1), true), Btn("Edit crop", (s, e) => { if (strip.Current == null) { status.Text = "Click a photo first."; return; } OpenInReview(strip.Current); CropMode(true); }), Btn("Delete photo", (s, e) => Remove()), Btn("Delete scan", (s, e) => DeleteScan(cur, status))); rot.Dock = DockStyle.Bottom;
            var after = new Label { Dock = DockStyle.Top, Height = Ui.S(24), Text = "  After (double-click a photo to edit it)", ForeColor = Ui.Dim, TextAlign = ContentAlignment.MiddleLeft };
            side.Controls.Add(strip); side.Controls.Add(rot); side.Controls.Add(after); side.Controls.Add(set);
            p1.Controls.Add(canvas); p1.Controls.Add(canvasTools); p1.Controls.Add(hint);
            var sideEdge = new Splitter { Dock = DockStyle.Right, Width = Ui.S(6), BackColor = Ui.Panel, MinSize = Ui.S(336), MinExtra = Ui.S(260) }; var listEdge = new Splitter { Dock = DockStyle.Left, Width = Ui.S(6), BackColor = Ui.Panel, MinSize = Ui.S(120), MinExtra = Ui.S(260) };
            p1.Controls.Add(sideEdge); p1.Controls.Add(side); p1.Controls.Add(listEdge); p1.Controls.Add(list); sideEdge.SplitterMoved += (s, e) => { if (!sizing) sideWish = side.Width; }; listEdge.SplitterMoved += (s, e) => SizeSide(); p1.Resize += (s, e) => SizeSide();

            tabs.Deselecting += (s, e) => { if (tabs.SelectedTab == tagPage) { StoreFields(); CropMode(false); Look(null); } };
            tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedTab == dupPage) ShowDupes(); else if (tabs.SelectedTab == tagPage) { tagBox = null; FillTags(); if (tagWall.Current == null && tagWall.Items.Count > 0) tagWall.Go(0); } else if (cur != null) ShowScan(cur); };
            Controls.Add(tabs); Controls.Add(top);
        }

        void SliderText()
        {
            splitL.Text = "Photo splitting: " + (split.Value < 40 ? "fewer, larger photos" : split.Value > 60 ? "more, smaller photos" : "normal") + " (" + split.Value + ")";
            trimL.Text = "Edge trimming: " + (trim.Value < 30 ? "leave a margin" : trim.Value > 60 ? "crop tighter" : "normal") + " (" + trim.Value + ")";
        }

        // ---------- folders and progress file ----------
        void PickIn()
        {
            using (var d = new FolderBrowserDialog { Description = "Choose the folder with your scans", SelectedPath = inDir ?? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) })
                if (d.ShowDialog(this) == DialogResult.OK) OpenFolder(d.SelectedPath);
        }
        void PickOut()
        {
            if (saving) return;
            using (var d = new FolderBrowserDialog { Description = "Choose where the cropped photos are saved", SelectedPath = outDir ?? "" })
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    if (inDir != null && string.Equals(Path.GetFullPath(d.SelectedPath).TrimEnd('\\'), Path.GetFullPath(inDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { MessageBox.Show(this, "Pick a different folder from the scans, so the two don't get mixed up.", Text); return; }
                    outDir = d.SelectedPath; foreach (var s in scans) { s.Saved.Clear(); s.NeedsSave = true; }
                    changed = true; Status();
                }
        }

        void OpenFolder(string dir)
        {
            if (saving) return;
            if (changed) SaveProgress();
            string[] ext = { ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".bmp" }; string[] files;
            try { files = Directory.GetFiles(dir).Where(f => ext.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray(); }
            catch (Exception ex) { MessageBox.Show(this, "That folder can't be read.\n\n" + ex.Message, Text); return; }
            if (files.Length == 0) { MessageBox.Show(this, "No pictures were found in that folder.", Text); return; }
            StoreFields(); lock (faceQ) { faceQ.Clear(); facesLeft = 0; } CropMode(false); shown4 = null; tagCrop.Image = null; tagWall.Current = null; tagBox = null;
            lock (jobs) jobs.Clear(); pending = 0; total = 0; undo.Clear(); linked.Clear(); dupPairs.Clear(); compared.Clear(); dupAt = 0; gone.Clear(); cur = null; canvas.Image = null;
            inDir = dir; var parent = Directory.GetParent(dir); outDir = Path.Combine(parent == null ? dir : parent.FullName, "Cropped photos");
            scans.Clear(); foreach (var f in files) scans.Add(new ScanItem { Path = f });
            LoadProgress(); try { if (LastFile != null) File.WriteAllText(LastFile, Path.GetFullPath(dir)); } catch (Exception) { }
            list.BeginUpdate(); list.Items.Clear(); foreach (var s in scans) list.Items.Add(new ListViewItem(new[] { s.Name, "" })); list.EndUpdate();
            foreach (var s in scans) { Row(s); Queue(s, false); }
            list.Items[0].Selected = true; if (tabs.SelectedTab == tagPage) FillTags(); Status();
        }

        public static string DataRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        /// <summary>Where progress and settings are kept. The program used to be called VibeCropper, then VibeScanner; what it stored is copied over once and left in place.</summary>
        static string DataDir()
        {
            string d = Path.Combine(DataRoot, "CropScan"), old = Path.Combine(DataRoot, "VibeScanner"), t = d + ".new"; if (Directory.Exists(d)) return d; if (!Directory.Exists(old)) old = Path.Combine(DataRoot, "VibeCropper");
            if (Directory.Exists(old))
            {
                try { if (Directory.Exists(t)) Directory.Delete(t, true); Directory.CreateDirectory(t); foreach (var f in Directory.GetFiles(old, "*.txt")) { string n = Path.Combine(t, Path.GetFileName(f)); File.Copy(f, n); File.SetLastWriteTimeUtc(n, File.GetLastWriteTimeUtc(f)); } Directory.Move(t, d); return d; }
                catch (IOException) { return old; } catch (UnauthorizedAccessException) { return old; }      // never start with empty progress
            }
            Directory.CreateDirectory(d); return d;
        }

        // The folder that was open last, so the program can start where you left off.
        public static string LastFile;
        static string LastFolder()
        {
            try
            {
                if (LastFile == null) return null; if (File.Exists(LastFile)) return File.ReadAllText(LastFile).Trim();
                // First start of this version: work it out from the newest progress file, which is named after its scan folder.
                foreach (var f in new DirectoryInfo(Path.GetDirectoryName(LastFile)).GetFiles("*-????????.txt").OrderByDescending(x => x.LastWriteTime))
                {
                    var o = File.ReadLines(f.FullName).Take(2).FirstOrDefault(l => l.StartsWith("OUT\t")); if (o == null) continue; var p = Directory.GetParent(o.Substring(4)); if (p == null) continue;
                    string d = Path.Combine(p.FullName, f.Name.Substring(0, f.Name.Length - 13)); if (Directory.Exists(d)) return d;
                }
            }
            catch (Exception) { }
            return null;
        }

        // Progress lives in the user's app data, keyed by scan folder, so nothing is added to the photo folders.
        string ProgressFile()
        {
            string d = DataDir();
            uint h = 2166136261; foreach (char c in Path.GetFullPath(inDir).TrimEnd('\\').ToLowerInvariant()) h = unchecked((h ^ c) * 16777619);
            return Path.Combine(d, new DirectoryInfo(inDir).Name.Replace(":", "").Replace("\\", "") + "-" + h.ToString("x8") + ".txt");
        }
        static string E(string s) { return Uri.EscapeDataString(s ?? ""); }
        static string D(string s) { return Uri.UnescapeDataString(s); }
        static string Pack(float[] p) { if (p == null) return ""; var b = new byte[p.Length * 4]; Buffer.BlockCopy(p, 0, b, 0, b.Length); return Convert.ToBase64String(b); }
        static float[] Unpack(string s) { if (s == "") return null; var b = Convert.FromBase64String(s); var p = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, p, 0, b.Length); return p; }
        void SaveProgress()
        {
            if (inDir == null) return; var I = CultureInfo.InvariantCulture; var l = new List<string> { "CropScan 1", "OUT\t" + outDir, "SET\t" + split.Value + "\t" + trim.Value + "\t" + (showFaces.Checked ? "1" : "0") + "\t" + (trimWhite.Checked ? "1" : "0") };
            foreach (var s in scans.Where(x => x.Done))
            {
                l.Add("SCAN\t" + Path.GetFileName(s.Path) + "\t" + (s.Edited ? 1 : 0) + "\t" + (s.NeedsSave ? 1 : 0));
                foreach (var b in s.Boxes)
                {
                    l.Add(string.Join("\t", "BOX", b.Cx.ToString("R", I), b.Cy.ToString("R", I), b.W.ToString("R", I), b.H.ToString("R", I), b.Angle.ToString("R", I), b.Turns.ToString(I), b.NeedsCheck ? "1" : "0", b.FacesDone ? "1" : "0", E(b.People), E(b.Place), E(b.Year), E(b.Notes), string.Join(";", b.Dropped.Select(d => d.X.ToString("R", I) + ":" + d.Y.ToString("R", I))), string.Join(";", b.NotDup), b.Seen ? "1" : "0"));
                    foreach (var f in b.Faces) l.Add(string.Join("\t", "FACE", f.X.ToString("R", I), f.Y.ToString("R", I), f.Size.ToString("R", I), E(f.Name), f.Auto ? "1" : "0", string.Join(";", f.No.Select(E)), Pack(f.Print)));
                }
                foreach (var f in s.Saved) l.Add("FILE\t" + f);
            }
            try { string f = ProgressFile(), t = f + ".tmp"; File.WriteAllLines(t, l); File.Copy(t, f, true); File.Delete(t); changed = false; }
            catch (Exception ex) { status.Text = "Progress could not be stored: " + ex.Message; }
        }
        void LoadProgress()
        {
            try
            {
                string f = ProgressFile(); if (!File.Exists(f)) return; var I = CultureInfo.InvariantCulture; ScanItem s = null; var map = scans.ToDictionary(x => Path.GetFileName(x.Path), StringComparer.OrdinalIgnoreCase);
                loading = true;
                foreach (var line in File.ReadAllLines(f))
                {
                    var p = line.Split('\t');
                    if (p[0] == "OUT") outDir = p[1];
                    else if (p[0] == "SET") { if (p.Length > 3) showFaces.Checked = p[3] == "1"; if (p.Length > 4) trimWhite.Checked = p[4] == "1"; split.Value = int.Parse(p[1]); trim.Value = int.Parse(p[2]); }
                    else if (p[0] == "SCAN") { if (map.TryGetValue(p[1], out s)) { s.Done = true; s.Edited = p[2] == "1"; s.NeedsSave = p[3] == "1"; } }
                    else if (p[0] == "BOX" && s != null)
                    {
                        var b = new PhotoBox { Cx = double.Parse(p[1], I), Cy = double.Parse(p[2], I), W = double.Parse(p[3], I), H = double.Parse(p[4], I), Angle = double.Parse(p[5], I), Turns = int.Parse(p[6]), NeedsCheck = p[7] == "1" }; s.Boxes.Add(b);
                        if (p.Length > 15) b.Seen = p[15] == "1"; else if (p.Length > 12) b.Seen = p[9] + p[10] + p[11] + p[12] != "";      // stored before this was tracked: tagged means done
                        if (p.Length > 14) b.NotDup.AddRange(p[14].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries));
                        if (p.Length > 13) { b.FacesDone = p[8] == "1"; b.People = D(p[9]); b.Place = D(p[10]); b.Year = D(p[11]); b.Notes = D(p[12]); foreach (var d in p[13].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) { var q = d.Split(':'); b.Dropped.Add(new PointF(float.Parse(q[0], I), float.Parse(q[1], I))); } }
                    }
                    else if (p[0] == "FACE" && s != null && s.Boxes.Count > 0)
                    {
                        var fc = new Face { X = double.Parse(p[1], I), Y = double.Parse(p[2], I), Size = double.Parse(p[3], I), Name = p[4] == "" ? null : D(p[4]), Auto = p[5] == "1", Print = Unpack(p[7]) };
                        foreach (var n in p[6].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) fc.No.Add(D(n)); s.Boxes[s.Boxes.Count - 1].Faces.Add(fc);
                    }
                    else if (p[0] == "FILE" && s != null) s.Saved.Add(p[1]);
                }
            }
            catch (Exception) { foreach (var s in scans) { s.Done = false; s.Edited = false; s.Boxes.Clear(); s.Saved.Clear(); s.NeedsSave = true; } status.Text = "Earlier progress could not be read, so the scans are being processed again."; }
            finally { loading = false; slide.Stop(); }
        }

        // ---------- background work ----------
        void Work()
        {
            Uprighter up = null;
            while (!closing)
            {
                Action<Uprighter> j = null;
                lock (jobs) { if (jobs.Count > 0) { j = jobs.First.Value; jobs.RemoveFirst(); } }
                if (j == null) { Thread.Sleep(30); continue; }
                if (up == null) { try { up = new Uprighter(); } catch (Exception) { up = null; } }
                try { j(up); } catch (Exception) { }
            }
        }
        void Ui1(Action a) { try { if (!closing) BeginInvoke(a); } catch (InvalidOperationException) { } }

        /// <summary>Detects photos in a scan, or only rebuilds thumbnails if it is already done.</summary>
        void Queue(ScanItem s, bool now)
        {
            int ver = ++s.Version, sp = split.Value, tr = trim.Value; bool tidy = trimWhite.Checked, redo = !s.Done || now; var keep = s.Boxes.Select(ScanCanvas.Copy).ToList();
            pending++; total++; bar.Visible = true;
            Action<Uprighter> job = up =>
            {
                List<PhotoBox> r = null; string err = null;
                try
                {
                    var im = WorkImage.Load(s.Path, 150); r = redo ? Detector.Find(im, sp, tr) : keep;
                    using (var b = im.ToBitmap())
                    {
                      if (redo && tidy) r = Borders.Tidy(im, b, r).Select(t => t.New ?? t.Old).ToList();
                      foreach (var x in r)
                      {
                        if (redo) { if (up != null) up.Apply(b, im.Scale, x); else x.NeedsCheck = true; }
                        x.Thumb = Cropper.Render(b, im.Scale, x, 280, true);
                      }
                    }
                }
                catch (Exception ex) { err = ex.Message; }
                Ui1(() =>
                {
                    if (!scans.Contains(s) && !gone.Contains(s)) return;
                    pending--; if (pending <= 0) { pending = 0; total = 0; bar.Visible = false; }
                    if (gone.Contains(s)) { if (pending == 0) Rematch(); Status(); return; }
                    if (ver == s.Version)
                    {
                        s.Error = err;
                        if (err == null)
                        {
                            if (redo) { s.Boxes = r; s.Done = true; s.Edited = false; s.NeedsSave = true; changed = true; }
                            else for (int i = 0; i < s.Boxes.Count && i < r.Count; i++) s.Boxes[i].Thumb = r[i].Thumb;
                        }
                        QueueFaces(s); if (pending == 0) Rematch(); Row(s); if (s == cur) ShowBoxes(); if (tabs.SelectedTab == tagPage) FillTags();
                    }
                    Status();
                });
            };
            lock (jobs) { if (now) jobs.AddFirst(job); else jobs.AddLast(job); }
        }

        void Status()
        {
            int n = scans.Sum(s => s.Boxes.Count), chk = scans.Sum(s => s.Boxes.Count(b => b.NeedsCheck)), bad = scans.Count(s => s.Error != null);
            if (total > 0) { bar.Maximum = total; bar.Value = Math.Max(0, Math.Min(total, total - pending)); }
            ScanNote(); if (saving) return;
            status.Text = scans.Count == 0 ? "Open the folder with your scans to begin." :
                (pending > 0 ? "Working: " + (total - pending) + " of " + total + " scans.  " : "") + (pending == 0 && facesLeft > 0 ? "Finding faces: " + facesLeft + " scans left.  " : "") + n + " photos found, " + chk + " worth checking." + (bad > 0 ? "  " + bad + " scans could not be read." : "") + "  Saves to: " + outDir;
        }
        void Row(ScanItem s)
        {
            int i = scans.IndexOf(s); if (i < 0 || i >= list.Items.Count) return; var it = list.Items[i]; bool w = s.Boxes.Any(b => b.NeedsCheck);
            it.SubItems[1].Text = s.Error != null ? "error" : !s.Done ? "..." : s.Boxes.Count + (w ? "  check" : ""); it.ForeColor = s.Error != null ? Color.Salmon : !s.Done ? Ui.Dim : w ? Ui.Warn : Ui.Text;
        }

        // ---------- showing things ----------
        ScanItem shown1;
        void LoadInto(ScanCanvas c, ScanItem s, Action then)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Bitmap b = null; double k = 1; string err = null;
                try { var im = WorkImage.Load(s.Path, c == canvas ? 150 : 220); b = im.ToBitmap(); k = im.Scale; } catch (Exception ex) { err = ex.Message; }
                Ui1(() =>
                {
                    if ((c == canvas ? shown1 : shown4) != s) { if (b != null) b.Dispose(); return; }
                    if (c.Image != null) c.Image.Dispose(); c.Image = b; c.ImgScale = k; if (err != null) c.Message = "This scan could not be opened: " + err; then(); c.FitView();
                });
            });
        }
        void ShowScan(ScanItem s)
        {
            cur = s; canvas.Selected = null; ShowBoxes();
            if (shown1 != s) { shown1 = s; imageOf = null; LoadInto(canvas, s, () => { imageOf = s; Sharpen(); }); }
        }
        void ShowBoxes()
        {
            canvas.Boxes = cur.Boxes; if (!cur.Boxes.Contains(canvas.Selected)) canvas.Selected = null; canvas.Invalidate();
            strip.SetItems(cur.Boxes.Select((b, i) => new GridEntry { Scan = cur, Box = b, Caption = (i + 1).ToString() }).ToList()); Sharpen();
        }
        Panel sidePanel; int sideWish; bool sizing;      // sideWish: the width you dragged the photo side to, 0 = automatic
        /// <summary>The scan has the shape of the scanner glass, so it needs only so much width. The photos get all the rest.</summary>
        void SizeSide()
        {
            if (autoPage.Width < 100 || sizing) return; int free = autoPage.Width - list.Width - Ui.S(12), scan = (int)((autoPage.Height - Ui.S(84)) * 0.74) + Ui.S(24);
            int w = Math.Max(Ui.S(336), Math.Min(sideWish > 0 ? sideWish : free - scan, free - Ui.S(260))); if (sidePanel.Width == w) return; sizing = true; sidePanel.Width = w; sizing = false;
        }
        readonly Dictionary<PhotoBox, Tuple<Bitmap, Bitmap>> sharp = new Dictionary<PhotoBox, Tuple<Bitmap, Bitmap>>(); ScanItem imageOf;
        /// <summary>Gives the large photos beside the scan a sharper picture than the small previews.</summary>
        void Sharpen()
        {
            if (cur == null || imageOf != cur || canvas.Image == null) return;
            foreach (var k in sharp.Keys.Where(b => !cur.Boxes.Contains(b)).ToList()) { sharp[k].Item2.Dispose(); sharp.Remove(k); }
            foreach (var g in strip.Items)
            {
                Tuple<Bitmap, Bitmap> t; if (g.Box.Thumb == null) continue;
                if (!sharp.TryGetValue(g.Box, out t) || t.Item1 != g.Box.Thumb) { if (t != null) t.Item2.Dispose(); t = Tuple.Create(g.Box.Thumb, Cropper.Render(canvas.Image, canvas.ImgScale, g.Box, 900, true)); sharp[g.Box] = t; }
                g.Big = t.Item2;
            }
            strip.Invalidate();
        }
        void OpenInReview(GridEntry g)
        {
            if (g == null) return; tabs.SelectedTab = tagPage; people.SelectedIndex = 0; FillTags();
            int i = tagWall.Items.FindIndex(x => x.Box == g.Box); if (i >= 0) tagWall.Go(i);
        }
        void ClearBoxes()
        {
            if (cur == null || cur.Boxes.Count == 0) return; PushUndo(cur); cur.Boxes = new List<PhotoBox>(); cur.Edited = true; Touch(cur); drawBoxes.Checked = true;
            status.Text = "Boxes cleared. Drag a box around each photo. Ctrl+Z brings the old ones back.";
        }

        // ---------- editing ----------
        void PushUndo(ScanItem s) { if (s != null) undo.Push(Tuple.Create(s, s.Boxes.Select(ScanCanvas.Copy).ToList(), s.Edited)); }
        void Undo()
        {
            if (undo.Count == 0) return; var u = undo.Pop(); if (!scans.Contains(u.Item1)) return;
            bool crop = cropping, draw = tagCrop.DrawMode; var from = drawFrom; int at = tabs.SelectedTab == tagPage && tagWall.Current != null && tagWall.Current.Scan == u.Item1 ? u.Item1.Boxes.IndexOf(tagWall.Current.Box) : -1;
            if (linked.Contains(u) && undo.Count > 0 && linked.Contains(undo.Peek()))
            {
                // A step over many scans: put them all back, then refresh the screen once.
                bulk = true; while (true) { bool grew = u.Item2.Count > u.Item1.Boxes.Count; u.Item1.Boxes = u.Item2; u.Item1.Edited = u.Item3 || grew; Touch(u.Item1); if (!linked.Remove(u) || undo.Count == 0) break; u = undo.Pop(); } bulk = false;
                Refresh1(); status.Text = "Undone."; return;
            }
            // Bringing back a deleted photo: go to it.
            var had = u.Item1.Boxes; int back = u.Item2.Count > had.Count ? u.Item2.FindIndex(b => !had.Any(c => c.Cx == b.Cx && c.Cy == b.Cy && c.W == b.W && c.H == b.H)) : -1;
            if (back >= 0 && tabs.SelectedTab == tagPage && !draw) at = back;
            u.Item1.Boxes = u.Item2; u.Item1.Edited = u.Item3 || back >= 0; Touch(u.Item1);
            foreach (var b in u.Item2) if (b.Thumb == null) { Queue(u.Item1, false); break; }
            if (at >= 0 && at < u.Item2.Count)
            {
                int i = tagWall.Items.FindIndex(x => x.Box == u.Item2[at]); if (i < 0) { people.SelectedIndex = 0; i = tagWall.Items.FindIndex(x => x.Box == u.Item2[at]); }
                if (i >= 0) { tagWall.Go(i); if (crop) CropMode(true); if (crop && draw) { TagRedraw(true); drawFrom = from; } }
            }
            if (back >= 0) dupGo = u.Item2[back]; UpdateDupes();
            if (linked.Remove(u)) Undo();      // steps that were done together are undone together
        }
        void Touch(ScanItem s)
        {
            s.Version++; s.EditAt = DateTime.UtcNow; s.NeedsSave = true; changed = true; Row(s); if (bulk) { if (s.Boxes.Any(b => !b.FacesDone)) QueueFaces(s); return; } if (s == cur) ShowBoxes(); if (tabs.SelectedTab == tagPage) { tagBox = null; FillTags(); } QueueFaces(s); UpdateDupes(); Status();
        }
        void BoxChanged(ScanItem s, PhotoBox b)
        {
            if (s == null || b == null) return; b.NeedsCheck = false; b.FacesDone = false; s.Edited = true;
            var c = tabs.SelectedTab == tagPage ? tagCrop : canvas; if (c.Image != null) b.Thumb = Cropper.Render(c.Image, c.ImgScale, b, 280, true);
            Touch(s);
        }
        GridEntry Active() { return tabs.SelectedTab == dupPage || tabs.SelectedTab == scanPage ? null : tabs.SelectedTab == tagPage ? tagWall.Current : strip.Current; }
        void Turn(int q)
        {
            var g = Active(); if (g == null) { status.Text = "Click a photo first."; return; }
            PushUndo(g.Scan); g.Box.Turns = (g.Box.Turns + q) % 4; g.Box.NeedsCheck = false; g.Scan.Edited = true; if (!g.Box.Faces.Any(f => f.Known)) g.Box.FacesDone = false;
            if (g.Box.Thumb != null) { var t = new Bitmap(g.Box.Thumb); t.RotateFlip(q == 1 ? RotateFlipType.Rotate90FlipNone : q == 2 ? RotateFlipType.Rotate180FlipNone : RotateFlipType.Rotate270FlipNone); g.Box.Thumb = t; }
            Touch(g.Scan);
        }
        void Remove()
        {
            var g = Active(); if (g == null) return; var w = tabs.SelectedTab == tagPage ? tagWall : null; int i = w != null ? w.Items.IndexOf(g) : -1;
            PushUndo(g.Scan); g.Scan.Boxes.Remove(g.Box); g.Scan.Edited = true; Touch(g.Scan); if (w != null && w.Items.Count > 0) w.Go(Math.Min(i, w.Items.Count - 1)); status.Text = "Photo deleted. Your scan is untouched, and Undo brings the photo back.";
        }
        void Ok()
        {
            StoreFields(); var g = tagWall.Current; if (g == null) { tagWall.Go(0); return; }
            Reviewed(g.Box); int i = tagWall.Items.IndexOf(g); if (g.Box.NeedsCheck) { PushUndo(g.Scan); g.Box.NeedsCheck = false; g.Scan.Edited = true; Row(g.Scan); changed = true; }
            if (i + 1 < tagWall.Items.Count) tagWall.Go(i + 1); else status.Text = "That was the last photo."; FillTags();
        }
        void Redetect()
        {
            if (cur == null) return;
            if (cur.Edited && MessageBox.Show(this, "This replaces the changes you made by hand on this scan. Continue?", Text, MessageBoxButtons.YesNo) == DialogResult.No) return;
            PushUndo(cur); Queue(cur, true);
        }
        bool bulk, tidying;
        void Refresh1() { if (cur != null) ShowBoxes(); if (tabs.SelectedTab == tagPage) { tagBox = null; FillTags(); } UpdateDupes(); Status(); }
        /// <summary>Trims borders and corner holders off every photo that is already cropped, as one step that Undo takes back.</summary>
        void TidyAll()
        {
            if (scans.Count == 0 || tidying) return; if (pending > 0) { status.Text = "Wait until all scans are processed, then try again."; return; }
            if (MessageBox.Show(this, "Trim white borders and corner holders off all " + scans.Sum(s => s.Boxes.Count) + " photos?\n\nThis includes photos you cropped by hand. Names, places and notes stay. Undo takes it all back until you close the program or open another folder.", Text, MessageBoxButtons.YesNo) == DialogResult.No) return;
            StoreFields(); CropMode(false); tidying = true; var dir = inDir; var all = scans.Where(s => s.Done && s.Boxes.Count > 0).ToList(); int left = all.Count; var res = new List<Tuple<ScanItem, int, List<Borders.Result>>>(); if (left == 0) { tidying = false; return; }
            foreach (var s0 in all)
            {
                var s = s0; int ver = s.Version; var live = s.Boxes.ToList(); var snap = live.Select(ScanCanvas.Copy).ToList(); pending++; total++; bar.Visible = true;
                Action<Uprighter> job = up =>
                {
                    List<Borders.Result> r = null;
                    try
                    {
                        var im = WorkImage.Load(s.Path, 150); using (var b = im.ToBitmap())
                        {
                            r = Borders.Tidy(im, b, snap); foreach (var x in r) if (x.New != null) x.New.Thumb = Cropper.Render(b, im.Scale, x.New, 280, true);
                            foreach (var x in r) if (x.Old != null) x.Old = live[snap.IndexOf(x.Old)];
                        }
                    }
                    catch (Exception) { r = null; }
                    Ui1(() =>
                    {
                        if (inDir != dir || !scans.Contains(s)) { tidying = false; return; }
                        pending--; if (pending <= 0) { pending = 0; total = 0; bar.Visible = false; } if (r != null && r.Any(x => x.New != null)) res.Add(Tuple.Create(s, ver, r)); Status();
                        if (--left == 0) { tidying = false; TidyDone(res); }
                    });
                };
                lock (jobs) jobs.AddLast(job);
            }
            Status();
        }
        void TidyDone(List<Tuple<ScanItem, int, List<Borders.Result>>> res)
        {
            StoreFields(); int cut = 0, more = 0; var l = res.Where(x => x.Item1.Version == x.Item2).OrderBy(x => scans.IndexOf(x.Item1)).ToList(); int skipped = res.Count - l.Count; PushTogether(l.Select(x => x.Item1)); bulk = true;
            foreach (var x in l)
            {
                foreach (var r in x.Item3) if (r.New != null)
                {
                    if (r.Old == null) { r.New.FacesDone = false; x.Item1.Boxes.Add(r.New); more++; continue; }
                    var b = r.Old; b.Cx = r.New.Cx; b.Cy = r.New.Cy; b.W = r.New.W; b.H = r.New.H; b.Angle = r.New.Angle; b.Thumb = r.New.Thumb; b.NeedsCheck = r.New.NeedsCheck; cut++;
                }
                Touch(x.Item1);
            }
            bulk = false; CropMode(false); Refresh1(); status.Text = "Trimmed " + cut + " photos" + (more > 0 ? " and found " + more + " more on album pages" : "") + (skipped > 0 ? "; skipped " + skipped + " scans you changed meanwhile" : "") + ". Undo takes it back.";
        }
        void ApplyAll()
        {
            if (scans.Count == 0) return; int hand = scans.Count(s => s.Edited);
            if (MessageBox.Show(this, "Detect the photos again in all " + (scans.Count - hand) + " scans with these slider settings?" + (hand > 0 ? "\n\nThe " + hand + " scans you fixed by hand stay as they are." : ""), Text, MessageBoxButtons.YesNo) == DialogResult.No) return;
            lock (jobs) jobs.Clear(); pending = 0; total = 0;
            foreach (var s in scans) { if (s.Edited) { if (s.Boxes.Any(b => b.Thumb == null)) Queue(s, false); } else { s.Done = false; Row(s); Queue(s, false); } }
            Status();
        }

        // ---------- saving ----------
        void SaveAll()
        {
            if (saving) { if (quiet) saveAllNext = true; else stopSave = true; return; }
            if (scans.Count == 0) return;
            if (pending > 0) { MessageBox.Show(this, "The scans are still being processed. Save once that has finished.", Text); return; }
            var todo = scans.Where(s => s.Done && s.NeedsSave).ToList();
            if (todo.Count == 0) { MessageBox.Show(this, "Everything is already saved in:\n" + outDir, Text); return; }
            Save(todo, false);
        }
        // Scans you changed, or that were saved before, are written again a moment after the last change.
        void AutoSave(bool now)
        {
            if (!autoSave.Checked || saving || scans.Count == 0) return;
            var todo = scans.Where(s => s.Done && s.NeedsSave && (s.Edited || s.Fresh || s.Saved.Count > 0) && s.Error == null && (now || (DateTime.UtcNow - s.EditAt).TotalSeconds > 2.5)).ToList();
            if (todo.Count > 0) Save(todo, true);
        }
        void Save(List<ScanItem> todo, bool silent)
        {
            var plan = todo.Select(s => new { S = s, Ver = s.Version, Boxes = s.Boxes.Select(ScanCanvas.Copy).ToList(), Old = s.Saved.ToList() }).ToList();
            var claimed = new HashSet<string>(scans.SelectMany(s => s.Saved), StringComparer.OrdinalIgnoreCase); string dir = outDir;
            try { Directory.CreateDirectory(dir); } catch (Exception ex) { autoSave.Checked = false; MessageBox.Show(this, "The save folder can't be created.\n\n" + ex.Message, Text); return; }
            saving = true; quiet = silent; stopSave = false; if (!silent) { saveBtn.Text = "Stop saving"; bar.Visible = true; bar.Maximum = plan.Count; bar.Value = 0; } int done = 0, photos = 0, next = -1; var errors = new List<string>();
            int threads = Math.Max(1, Math.Min(3, Environment.ProcessorCount / 4)), left = threads;
            for (int t = 0; t < threads; t++) new Thread(() =>
            {
                int k;
                while (!stopSave && (k = Interlocked.Increment(ref next)) < plan.Count)
                {
                    var p = plan[k]; var names = new List<string>(); string err = null;
                    try
                    {
                        if (p.Boxes.Count > 0) using (var fs = new FileStream(p.S.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) using (var src = new Bitmap(fs))
                        {
                            float dpi = src.HorizontalResolution > 1 ? src.HorizontalResolution : 300;
                            for (int i = 0; i < p.Boxes.Count; i++)
                            {
                                string n = p.S.Name + "_" + (i + 1).ToString("00") + ".jpg"; int extra = 1;
                                // Never write over a file this program did not make for this scan.
                                lock (claimed) { while (!p.Old.Contains(n, StringComparer.OrdinalIgnoreCase) && (claimed.Contains(n) || File.Exists(Path.Combine(dir, n)))) n = p.S.Name + "_" + (i + 1).ToString("00") + " (" + (++extra) + ").jpg"; claimed.Add(n); }
                                using (var o = Cropper.Render(src, 1, p.Boxes[i], 0, true)) Cropper.SaveJpeg(o, Path.Combine(dir, n), dpi, p.Boxes[i]);
                                names.Add(n); Interlocked.Increment(ref photos);
                            }
                        }
                        // Remove our own earlier output for photos that no longer exist.
                        foreach (var o in p.Old.Except(names, StringComparer.OrdinalIgnoreCase)) { string f = Path.Combine(dir, o); if (File.Exists(f)) File.Delete(f); }
                    }
                    catch (Exception ex) { err = p.S.Name + ": " + ex.Message; }
                    Ui1(() =>
                    {
                        done++; if (!silent) bar.Value = Math.Min(bar.Maximum, done); if (!silent) status.Text = "Saving: " + done + " of " + plan.Count + " scans, " + photos + " photos.";
                        if (err != null) { errors.Add(err); p.S.Saved = p.Old.Union(names).ToList(); } else { p.S.Saved = names; if (p.S.Version == p.Ver) p.S.NeedsSave = false; ScanNote(); }
                        changed = true;
                    });
                }
                if (Interlocked.Decrement(ref left) == 0) Ui1(() =>
                {
                    saving = false; quiet = false; if (!silent) { bar.Visible = pending > 0; saveBtn.Text = "Save all photos"; } SaveProgress(); Status();
                    if (silent)
                    {
                        if (errors.Count > 0) { autoSave.Checked = false; Enabled = true; closeNext = false; MessageBox.Show(this, "Automatic saving was turned off because of a problem:\n" + string.Join("\n", errors.Take(8)), Text); return; }
                        status.Text = "Saved your changes (" + photos + " photos).  Saves to: " + dir;
                        if (closeNext) { Close(); return; }
                        if (saveAllNext) { saveAllNext = false; SaveAll(); }
                        return;
                    }
                    string m = (stopSave ? "Stopped. " : "") + photos + " photos saved in:\n" + dir + (errors.Count > 0 ? "\n\n" + errors.Count + " scans had a problem:\n" + string.Join("\n", errors.Take(8)) : "");
                    if (MessageBox.Show(this, m + "\n\nOpen the folder?", Text, MessageBoxButtons.YesNo) == DialogResult.Yes) System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
                });
            }) { IsBackground = true }.Start();
        }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (tabs.SelectedTab == tagPage && k == (Keys.Control | Keys.Z) && !(ActiveControl is TextBoxBase) && !(ActiveControl is ComboBox)) { Undo(); return true; }
            if (tabs.SelectedTab == tagPage && k == Keys.Escape && cropping) { if (tagCrop.DrawMode) TagRedraw(false); else CropMode(false); return true; }
            if (tabs.SelectedTab == tagPage && k == Keys.Delete && ActiveControl == tagWall) { Remove(); return true; }
            if (tabs.SelectedTab == tagPage || tabs.SelectedTab == scanPage) return base.ProcessCmdKey(ref m, k);      // letters belong to the text boxes here
            if (k == (Keys.Control | Keys.Z)) { Undo(); return true; }
            if (!(ActiveControl is TrackBar) || k == Keys.Space)
            {
                if (k == Keys.R) { Turn(1); return true; }
                if (k == Keys.L) { Turn(3); return true; }
                if (k == Keys.U) { Turn(2); return true; }
                if (k == Keys.Delete) { if (canvas.Selected != null) strip.Current = strip.Items.FirstOrDefault(i => i.Box == canvas.Selected); Remove(); return true; }
            }
            return base.ProcessCmdKey(ref m, k);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [STAThread]
        static void Main(string[] a)
        {
            string exe = Application.ExecutablePath, press = ButtonSetup.FromArgs(a);
            if (a.Length == 2 && a[0] == "/setbutton") { try { ButtonSetup.Set(a[1], exe); } catch (Exception) { Environment.ExitCode = 1; } return; }
            if (press != null && ButtonPipe.Send(press)) return;      // the open CropScan does the scan
            SetProcessDPIAware(); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Ui.K = g.DpiX / 96f;
            Application.ThreadException += (s, e) => MessageBox.Show("Something went wrong, but your scans are untouched.\n\n" + e.Exception.Message, "CropScan");
            // First start under the new name: the old program must be closed, or its latest changes would be missed.
            while (!Directory.Exists(Path.Combine(DataRoot, "CropScan")) && System.Diagnostics.Process.GetProcessesByName("VibeScanner").Length > 0)
                if (MessageBox.Show("CropScan is the new name for VibeScanner.\n\nClose VibeScanner first, then click Retry. Your work will carry over.", "CropScan", MessageBoxButtons.RetryCancel) == DialogResult.Cancel) return;
            LastFile = Path.Combine(DataDir(), "last-folder.txt"); Application.Run(new MainForm(a.Length > 0 && press == null ? a[0] : null) { PressAtStart = press });
        }
    }
}
