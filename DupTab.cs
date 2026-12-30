using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CropScan
{
    /// <summary>The "Duplicates" tab: sets of matching photos, side by side.</summary>
    public partial class MainForm
    {
        const double SamePhoto = 0.90, VerySimilar = 0.60;       // measured on 1,945 real photos: below 0.6 unrelated photos start to appear
        class DupSet { public List<GridEntry> Photos; public double Score; }
        readonly List<Tuple<Sig, Sig, double>> dupPairs = new List<Tuple<Sig, Sig, double>>(); readonly HashSet<Sig> compared = new HashSet<Sig>();
        readonly HashSet<Tuple<ScanItem, List<PhotoBox>, bool>> linked = new HashSet<Tuple<ScanItem, List<PhotoBox>, bool>>();
        readonly System.Windows.Forms.Timer dupTimer = new System.Windows.Forms.Timer { Interval = 150 };
        List<DupSet> dupSets = new List<DupSet>(); int dupAt; bool dupBusy; PhotoBox dupGo; TabPage dupPage; TableLayoutPanel dupGrid; Label dupInfo; Button dupPrev, dupNext, dupNone; List<PhotoBox> dupShown = new List<PhotoBox>();

        TabPage BuildDupes()
        {
            dupPage = new TabPage("4. Duplicates") { BackColor = Ui.Back }; dupInfo = Lbl(""); dupInfo.Margin = new Padding(Ui.S(8), Ui.S(10), 0, 0);
            var top = Flow(dupPrev = Btn("< Previous set", (s, e) => StepDup(-1)), dupNext = Btn("Next set >", (s, e) => StepDup(1), true), dupNone = Btn("Keep them all: not duplicates", (s, e) => NotDupes()), dupInfo);
            dupGrid = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Ui.Back }; dupPage.Controls.Add(dupGrid); dupPage.Controls.Add(top); return dupPage;
        }

        // ---------- finding ----------
        void DupTick()
        {
            if (dupBusy || pending > 0 || scans.Count == 0) return; var sw = System.Diagnostics.Stopwatch.StartNew(); var all = scans.SelectMany(s => s.Boxes).ToList(); bool more = false;
            foreach (var b in all) if (b.Thumb != null && b.SigOf != b.Thumb) { if (sw.ElapsedMilliseconds > 40) { more = true; break; } b.Sig = new Sig(b.Thumb); b.SigOf = b.Thumb; }
            if (more) return; var fresh = all.Where(b => b.Sig != null && !compared.Contains(b.Sig)).Select(b => b.Sig).ToArray(); if (fresh.Length == 0) return;
            var known = all.Where(b => b.Sig != null && compared.Contains(b.Sig)).Select(b => b.Sig).ToArray(); var list = fresh.Concat(known).ToArray(); var folder = inDir; dupBusy = true; UpdateDupes();
            Task.Factory.StartNew(() =>
            {
                var hits = new List<Tuple<Sig, Sig, double>>();
                Parallel.For(0, fresh.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 3) }, i =>
                {
                    if (list[i].Detail < 4) return;      // a blank picture matches anything
                    for (int j = i + 1; j < list.Length && !closing; j++) { if (list[j].Detail < 4) continue; double t, m = Sig.Match(list[i], list[j], out t); if (m >= VerySimilar) lock (hits) hits.Add(Tuple.Create(list[i], list[j], m)); }
                });
                Ui1(() => { dupBusy = false; if (inDir != folder) return; foreach (var s in fresh) compared.Add(s); dupPairs.AddRange(hits); UpdateDupes(); });
            });
        }

        static string Spot(GridEntry g) { return E(g.Scan.Name) + ":" + g.Box.Cx.ToString("0", CultureInfo.InvariantCulture) + ":" + g.Box.Cy.ToString("0", CultureInfo.InvariantCulture); }
        static bool Told(GridEntry a, GridEntry b)
        {
            foreach (var k in a.Box.NotDup)
            {
                var p = k.Split(':'); double x, y; if (p.Length != 3 || D(p[0]) != b.Scan.Name || !double.TryParse(p[1], NumberStyles.Any, CultureInfo.InvariantCulture, out x) || !double.TryParse(p[2], NumberStyles.Any, CultureInfo.InvariantCulture, out y)) continue;
                double d = Math.Min(b.Box.W, b.Box.H) / 3; if (Math.Abs(x - b.Box.Cx) < d && Math.Abs(y - b.Box.Cy) < d) return true;
            }
            return false;
        }
        List<DupSet> FindSets()
        {
            var at = new Dictionary<Sig, GridEntry>(); foreach (var s in scans) for (int i = 0; i < s.Boxes.Count; i++) if (s.Boxes[i].Sig != null) at[s.Boxes[i].Sig] = new GridEntry { Scan = s, Box = s.Boxes[i], Caption = s.Name + " #" + (i + 1) };
            var up = new Dictionary<Sig, Sig>(); Func<Sig, Sig> root = x => { while (up.ContainsKey(x)) x = up[x]; return x; }; var ok = new List<Tuple<Sig, Sig, double>>();
            foreach (var p in dupPairs) { GridEntry a, b; if (!at.TryGetValue(p.Item1, out a) || !at.TryGetValue(p.Item2, out b) || Told(a, b) || Told(b, a)) continue; ok.Add(p); var x = root(p.Item1); var y = root(p.Item2); if (x != y) up[x] = y; }
            return ok.GroupBy(p => root(p.Item1)).Select(g => new DupSet { Score = g.Min(p => p.Item3), Photos = g.SelectMany(p => new[] { p.Item1, p.Item2 }).Distinct().Select(q => at[q]).OrderBy(e => e.Caption, StringComparer.OrdinalIgnoreCase).ToList() })
                .OrderByDescending(d => d.Score).ThenBy(d => d.Photos[0].Caption, StringComparer.OrdinalIgnoreCase).ToList();
        }
        void UpdateDupes()
        {
            var keep = dupAt < dupSets.Count ? dupSets[dupAt].Photos.Select(p => p.Box).ToList() : null; dupSets = FindSets();
            int same = dupGo != null ? dupSets.FindIndex(d => d.Photos.Any(p => p.Box == dupGo)) : keep == null ? -1 : dupSets.FindIndex(d => d.Photos.Any(p => keep.Contains(p.Box)));
            if (same >= 0) dupAt = same; dupGo = null; dupAt = Math.Max(0, Math.Min(dupAt, dupSets.Count - 1));
            string t = "4. Duplicates" + (dupSets.Count > 0 ? "  (" + dupSets.Count + ")" : ""); if (dupPage.Text != t) dupPage.Text = t; if (tabs.SelectedTab == dupPage) Ui1(ShowDupes);
        }

        // ---------- showing ----------
        void StepDup(int d) { if (dupSets.Count == 0) return; dupAt = Math.Max(0, Math.Min(dupSets.Count - 1, dupAt + d)); ShowDupes(); }
        void ShowDupes()
        {
            var set = dupAt < dupSets.Count ? dupSets[dupAt] : null; bool busy = dupBusy || pending > 0;
            dupInfo.Text = set == null ? (busy ? "Looking for duplicates..." : scans.Count == 0 ? "Open a folder of scans first." : "No duplicates left to review.") : "Set " + (dupAt + 1) + " of " + dupSets.Count + ".  " + (set.Score >= SamePhoto ? "These look like the same photo." : "Very similar. These could be two shots of the same moment.") + (busy ? "  Still looking for more..." : "");
            dupPrev.Enabled = set != null && dupAt > 0; dupNext.Enabled = set != null && dupAt < dupSets.Count - 1; dupNone.Enabled = set != null;
            var boxes = set == null ? new List<PhotoBox>() : set.Photos.Select(p => p.Box).ToList(); if (boxes.SequenceEqual(dupShown) && dupGrid.Controls.Count == boxes.Count) return; dupShown = boxes;
            dupGrid.SuspendLayout(); foreach (var c in dupGrid.Controls.Cast<Control>().ToList()) { foreach (var pb in c.Controls.OfType<PictureBox>()) if (pb.Image != null) { var im = pb.Image; pb.Image = null; im.Dispose(); } c.Dispose(); }
            dupGrid.Controls.Clear(); dupGrid.ColumnStyles.Clear(); dupGrid.RowStyles.Clear(); int n = boxes.Count, cols = n <= 3 ? Math.Max(1, n) : (int)Math.Ceiling(Math.Sqrt(n)), rows = Math.Max(1, (n + cols - 1) / cols); dupGrid.ColumnCount = cols; dupGrid.RowCount = rows;
            for (int i = 0; i < cols; i++) dupGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / cols)); for (int i = 0; i < rows; i++) dupGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / rows));
            if (set != null) for (int i = 0; i < n; i++) dupGrid.Controls.Add(Card(set.Photos[i]), i % cols, i / cols); dupGrid.ResumeLayout();
        }
        /// <summary>The size of the saved photo file, if it is saved and up to date.</summary>
        string FileSize(GridEntry g)
        {
            int i = g.Scan.Boxes.IndexOf(g.Box); if (g.Scan.NeedsSave || i < 0 || i >= g.Scan.Saved.Count) return "";
            try { var f = new FileInfo(Path.Combine(outDir, g.Scan.Saved[i])); return f.Exists ? ",  " + (f.Length / 1048576.0).ToString("0.0") + " MB" : ""; } catch (Exception) { return ""; }
        }
        Control Card(GridEntry g)
        {
            var b = g.Box; bool side = b.Turns % 2 != 0; var p = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Panel, Margin = new Padding(Ui.S(5)) }; var pic = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Image = b.Thumb == null ? null : new Bitmap(b.Thumb) };
            var tags = Tags.People(b).Concat(new[] { b.Place, b.Year }).Where(x => !string.IsNullOrEmpty(x)).ToArray();
            var info = new Label { Dock = DockStyle.Bottom, Height = Ui.S(60), ForeColor = Ui.Text, TextAlign = ContentAlignment.MiddleCenter, Text = g.Caption + "\nImage size: " + (side ? b.H : b.W).ToString("0") + " x " + (side ? b.W : b.H).ToString("0") + " pixels" + FileSize(g) + "\n" + (tags.Length > 0 ? string.Join(", ", tags) : "No tags") };
            var act = Flow(Btn("Keep this one, delete the rest", (s, e) => KeepOne(g), true), Btn("Delete this one", (s, e) => DeleteDup(g)), Btn("Open to edit", (s, e) => OpenInReview(g))); act.Dock = DockStyle.Bottom;
            p.Controls.Add(pic); p.Controls.Add(info); p.Controls.Add(act); var snap = ScanCanvas.Copy(b);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Bitmap o = null; try { var im = WorkImage.Load(g.Scan.Path, 220); using (var src = im.ToBitmap()) o = Cropper.Render(src, im.Scale, snap, 1200, true); } catch (Exception) { return; }
                Ui1(() => { if (pic.IsDisposed) { o.Dispose(); return; } var old = pic.Image; pic.Image = o; if (old != null) old.Dispose(); });
            });
            return p;
        }

        // ---------- deciding ----------
        void PushTogether(IEnumerable<ScanItem> l) { bool first = true; foreach (var s in l.Distinct().ToList()) { PushUndo(s); if (!first) linked.Add(undo.Peek()); first = false; } }
        void KeepOne(GridEntry g)
        {
            var set = dupSets.FirstOrDefault(d => d.Photos.Any(p => p.Box == g.Box)); if (set == null) return; var rest = set.Photos.Where(p => p.Box != g.Box).ToList(); PushTogether(set.Photos.Select(p => p.Scan)); var k = g.Box;
            foreach (var o in rest)
            {
                // Tags you typed on a copy that goes away move to the one that stays.
                var b = o.Box; if (k.Place == "") k.Place = b.Place; if (k.Year == "") k.Year = b.Year; if (k.Notes == "") k.Notes = b.Notes;
                var add = b.Faces.Where(f => f.Known && Geo.Shows(b, f)).Select(f => f.Name).Concat(Tags.Split(b.People)).Where(x => !Tags.People(k).Contains(x, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (add.Length > 0) k.People = string.Join(", ", Tags.Split(k.People).Concat(add)); o.Scan.Boxes.Remove(b);
            }
            foreach (var s in set.Photos.Select(p => p.Scan).Distinct().ToList()) { s.Edited = true; Touch(s); }
            status.Text = "Kept 1, deleted " + rest.Count + ". Your scans are untouched, and Undo brings " + (rest.Count == 1 ? "it" : "them") + " back.";
        }
        void DeleteDup(GridEntry g) { if (!g.Scan.Boxes.Contains(g.Box)) return; PushUndo(g.Scan); g.Scan.Boxes.Remove(g.Box); g.Scan.Edited = true; Touch(g.Scan); status.Text = "Photo deleted. Your scan is untouched, and Undo brings the photo back."; }
        void NotDupes()
        {
            if (dupAt >= dupSets.Count) return; var set = dupSets[dupAt]; foreach (var a in set.Photos) foreach (var b in set.Photos) if (a.Box != b.Box && !Told(a, b)) a.Box.NotDup.Add(Spot(b));
            changed = true; SaveProgress(); UpdateDupes(); status.Text = "Kept all of them. This set won't be shown again.";
        }
    }
}
