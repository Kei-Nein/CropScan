using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace CropScan
{
    /// <summary>Shows a finished photo with its faces outlined; click a face to pick it, drag to mark one the program missed.</summary>
    public class FaceView : Control
    {
        public bool Squares = true; public Bitmap Image; public PhotoBox Box; public Face Picked; public event Action FacePicked; public event Action<PointF, double> FaceDrawn; Point? from; Point to;
        public FaceView() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = Ui.Back; }
        Rectangle Area() { if (Image == null) return Rectangle.Empty; double k = Math.Min((double)Width / Image.Width, (double)Height / Image.Height); int w = (int)(Image.Width * k), h = (int)(Image.Height * k); return new Rectangle((Width - w) / 2, (Height - h) / 2, w, h); }
        public RectangleF FaceRect(Face f) { var a = Area(); var p = Geo.ToPhoto(Box, f.X, f.Y); float s = (float)(f.Size / (Box.Turns % 2 == 0 ? Box.W : Box.H) * a.Width); return new RectangleF(a.X + p.X * a.Width - s / 2, a.Y + p.Y * a.Height - s / 2, s, s); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(BackColor); if (Image == null || Box == null) { TextRenderer.DrawText(g, "Click a photo on the left.", Font, ClientRectangle, Ui.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); return; }
            g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(Image, Area()); g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Squares) foreach (var f in Box.Faces.Where(f => Geo.Shows(Box, f)))
            {
                var r = FaceRect(f); bool named = !string.IsNullOrEmpty(f.Name); var col = f == Picked ? Ui.Accent : named ? Ui.Good : f.Suggest != null ? Ui.Warn : Color.White;
                using (var pen = new Pen(col, Ui.S(f == Picked ? 3 : 2))) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                string t = named ? f.Name : f.Suggest != null ? f.Suggest + "?" : null; if (t == null) continue;
                var z = TextRenderer.MeasureText(t, Font); var q = new Rectangle((int)(r.X + r.Width / 2 - z.Width / 2f), (int)r.Bottom + 1, z.Width, z.Height); if (q.Bottom > Height) q.Y = (int)r.Y - q.Height;
                using (var br = new SolidBrush(Color.FromArgb(200, 20, 20, 22))) g.FillRectangle(br, q); TextRenderer.DrawText(g, t, Font, q, col);
            }
            if (from != null) using (var pen = new Pen(Ui.Accent, 2)) g.DrawRectangle(pen, Math.Min(from.Value.X, to.X), Math.Min(from.Value.Y, to.Y), Math.Abs(to.X - from.Value.X), Math.Abs(to.Y - from.Value.Y));
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus(); if (Image == null || Box == null || !Squares) return; var f = Box.Faces.Where(x => Geo.Shows(Box, x) && FaceRect(x).Contains(e.Location)).OrderBy(x => x.Size).FirstOrDefault();
            if (f != null) { Picked = f; Invalidate(); if (FacePicked != null) FacePicked(); } else { from = to = e.Location; }
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (from != null) { to = e.Location; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (from == null) return; var a = Area(); var s = from.Value; from = null; Invalidate(); double d = Math.Max(Math.Abs(e.X - s.X), Math.Abs(e.Y - s.Y)); if (d < Ui.S(12)) return;
            var p = new PointF(((s.X + e.X) / 2f - a.X) / a.Width, ((s.Y + e.Y) / 2f - a.Y) / a.Height); if (p.X <= 0 || p.Y <= 0 || p.X >= 1 || p.Y >= 1) return;
            if (FaceDrawn != null) FaceDrawn(p, d / a.Width * (Box.Turns % 2 == 0 ? Box.W : Box.H));
        }
    }

    public partial class MainForm
    {
        ListBox people; PhotoGrid tagWall; FaceView faceView; ComboBox faceName; TextBox tPeople, tPlace, tYear, tNotes; Label faceInfo; Button yes, no; bool filling; PhotoBox tagBox;
        readonly LinkedList<ScanItem> faceQ = new LinkedList<ScanItem>(); int facesLeft; bool faceOk = true, cropping; ScanItem shown3, shown4; ScanCanvas tagCrop; CheckBox showFaces; Button cropBtn, cropNew; Control faceRow; Label cropHint; Control tiltRow; PhotoBox drawFrom;     // drawFrom: the crop as it was when drawing began
        const string AllPhotos = "All photos", Check = "Worth checking (orange dot)", Unnamed = "Faces without a name", Ask = "Is this them? (please confirm)", NoTags = "Photos with no tags yet";

        TabPage BuildTags()
        {
            var p = new TabPage("3. Review and tag photos") { BackColor = Ui.Back };
            people = new ListBox { Dock = DockStyle.Left, Width = Ui.S(230), BackColor = Ui.Panel, ForeColor = Ui.Text, BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Ui.S(24) };
            people.DrawItem += (s, e) => { if (e.Index < 0) return; e.DrawBackground(); TextRenderer.DrawText(e.Graphics, people.Items[e.Index].ToString(), people.Font, e.Bounds, (e.State & DrawItemState.Selected) != 0 ? Color.White : Ui.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis); };
            people.SelectedIndexChanged += (s, e) => { if (!filling) { FillTagWall(); if (tagWall.Items.Count > 0 && tagWall.Current == null) tagWall.Go(0); } };
            tagWall = new PhotoGrid { Dock = DockStyle.Fill, Cell = 130, ShowSeen = true, Empty = "No photos here." }; tagWall.CurrentChanged += ShowTags; tagWall.RotateClicked += () => Turn(1); tagWall.DeleteClicked += () => { StoreFields(); Remove(); };

            var right = new Panel { Dock = DockStyle.Right, Width = Ui.S(620) };
            faceView = new FaceView { Dock = DockStyle.Fill }; faceView.FacePicked += () => { FaceRow(); faceName.Focus(); };
            faceView.FaceDrawn += (c, size) =>
            {
                PushUndo(tagWall.Current.Scan); var q = Geo.ToScan(tagBox, c.X, c.Y); var f = new Face { X = q.X, Y = q.Y, Size = size }; tagBox.Faces.Add(f); faceView.Picked = f; faceView.Invalidate(); TagEdited(); FaceRow(); faceName.Focus();
            };
            faceName = new ComboBox { Width = Ui.S(200), AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems, Margin = new Padding(Ui.S(3), Ui.S(8), Ui.S(3), 0) };
            faceName.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; NameFace(faceName.Text); } };
            faceInfo = Lbl(""); faceInfo.AutoSize = false; faceInfo.Width = Ui.S(590); faceInfo.Height = Ui.S(20);
            yes = Btn("Yes, that's them", (s, e) => { if (faceView.Picked != null) NameFace(faceView.Picked.Suggest ?? faceView.Picked.Name); }, true); no = Btn("No, someone else", (s, e) => NotThem());
            var face = Flow(faceInfo, faceName, Btn("Name this face", (s, e) => NameFace(faceName.Text), true), yes, no, Btn("Not a face", (s, e) => DropFace())); face.Dock = DockStyle.Bottom; faceRow = face;

            // cropping without leaving this tab
            tagCrop = new ScanCanvas { Dock = DockStyle.Fill, Focused1 = true, Visible = false };
            tagCrop.BeforeEdit += () => PushUndo(tagWall.Current.Scan); tagCrop.EditFinished += () => { if (tagCrop.DrawMode) { BoxDrawn(); return; } BoxChanged(tagWall.Current.Scan, tagCrop.Selected); tagCrop.FitView(); SyncTilt(); };
            tilt = Slider(-150, 150, 0, 50); tilt.Width = Ui.S(300); tiltL = Lbl("Straighten 0.0°"); tiltL.AutoSize = false; tiltL.Width = Ui.S(110); bool tilting = false;
            tilt.MouseDown += (s, e) => { if (tagWall.Current != null) { PushUndo(tagWall.Current.Scan); tilting = true; } };
            tilt.ValueChanged += (s, e) =>
            {
                tiltL.Text = "Straighten " + (tilt.Value / 10.0).ToString("0.0") + "°"; if (loading || !cropping || tagWall.Current == null) return;
                if (!tilting) PushUndo(tagWall.Current.Scan);
                tagWall.Current.Box.Angle = -tilt.Value / 10.0; tagCrop.Invalidate(); if (!tilting) BoxChanged(tagWall.Current.Scan, tagWall.Current.Box);
            };
            tilt.MouseUp += (s, e) => { if (tilting && tagWall.Current != null) BoxChanged(tagWall.Current.Scan, tagWall.Current.Box); tilting = false; };
            tiltRow = Flow(tiltL, tilt); tiltRow.Dock = DockStyle.Bottom; tiltRow.Visible = false;
            showFaces = new CheckBox { Text = "Show squares around faces", Checked = true, AutoSize = true, ForeColor = Ui.Text, Margin = new Padding(Ui.S(6), Ui.S(9), Ui.S(12), 0) };
            showFaces.CheckedChanged += (s, e) => { faceView.Squares = showFaces.Checked; faceRow.Visible = showFaces.Checked && !cropping; faceView.Invalidate(); changed = true; };
            cropBtn = Btn("Edit crop", (s, e) => CropMode(!cropping)); cropNew = Btn("Draw boxes", (s, e) => TagRedraw(!tagCrop.DrawMode)); cropNew.Visible = false;
            var top = Flow(showFaces, cropBtn, cropNew); top.Dock = DockStyle.Top;
            cropHint = new Label { Dock = DockStyle.Bottom, Height = Ui.S(26), ForeColor = Ui.Dim, TextAlign = ContentAlignment.MiddleCenter, Visible = false, Text = "Drag the white squares to crop, drag inside to move, drag the blue dot to tilt" };

            tPeople = Box("Other people in the photo, separated by commas"); tPlace = Box("Place"); tYear = Box("Year, or a full date such as 1987-06-14"); tNotes = Box("Notes");
            var grid = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2, Padding = new Padding(Ui.S(6)) }; grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int r = 0; foreach (var kv in new[] { Tuple.Create("Other people", tPeople), Tuple.Create("Place", tPlace), Tuple.Create("Year or date", tYear), Tuple.Create("Notes", tNotes) }) { grid.Controls.Add(Lbl(kv.Item1), 0, r); grid.Controls.Add(kv.Item2, 1, r++); }
            var act = Flow(Btn("< Previous", (s, e) => { StoreFields(); tagWall.Step(-1); }), Btn("Next >", (s, e) => { StoreFields(); tagWall.Step(1); }), Btn("Looks good, next", (s, e) => Ok(), true), Btn("Rotate 90°", (s, e) => Turn(1)), Btn("Delete photo", (s, e) => { StoreFields(); Remove(); }), Btn("Copy place/year to whole scan", (s, e) => CopyToScan())); act.Dock = DockStyle.Bottom;
            right.Controls.Add(faceView); right.Controls.Add(tagCrop); right.Controls.Add(top); right.Controls.Add(cropHint); right.Controls.Add(tiltRow); right.Controls.Add(face); right.Controls.Add(grid); right.Controls.Add(act);
            p.Controls.Add(tagWall); p.Controls.Add(right); p.Controls.Add(people); FaceRow(); return p;
        }
        TextBox Box(string tip)
        {
            var t = new TextBox { Dock = DockStyle.Fill, BackColor = Ui.Panel, ForeColor = Ui.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(Ui.S(3), Ui.S(5), Ui.S(3), Ui.S(2)) };
            tips.SetToolTip(t, tip); t.Leave += (s, e) => StoreFields(); t.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; StoreFields(); } }; return t;
        }
        readonly ToolTip tips = new ToolTip();

        // ---------- finding faces in the background ----------
        void StartFaces()
        {
            if (!FaceEngine.Available) { faceOk = false; return; }
            for (int i = 0; i < (Environment.ProcessorCount >= 8 ? 2 : 1); i++) new Thread(FaceWork) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
        }
        void QueueFaces(ScanItem s) { if (!faceOk || !s.Done || s.Boxes.All(b => b.FacesDone)) return; lock (faceQ) { if (!faceQ.Contains(s)) { faceQ.AddLast(s); facesLeft++; } } }
        void FaceWork()
        {
            FaceEngine en; try { en = new FaceEngine(); } catch (Exception ex) { Ui1(() => { faceOk = false; status.Text = "Face matching is not available: " + ex.Message; }); return; }
            while (!closing)
            {
                ScanItem s = null; if (pending == 0) lock (faceQ) { if (faceQ.Count > 0) { s = faceQ.First.Value; faceQ.RemoveFirst(); } }
                if (s == null) { Thread.Sleep(60); continue; }
                List<PhotoBox> todo = null; try { Invoke((Action)(() => todo = s.Boxes.Where(b => !b.FacesDone).ToList())); } catch (Exception) { return; }
                var snap = todo.Select(ScanCanvas.Copy).ToList(); var found = new List<List<Face>>();
                try { if (todo.Count > 0) { var im = WorkImage.Load(s.Path, 200); using (var b = im.ToBitmap()) foreach (var x in snap) found.Add(en.Find(b, im.Scale, x)); } } catch (Exception) { found = null; }
                Ui1(() =>
                {
                    facesLeft = Math.Max(0, facesLeft - 1); if (!scans.Contains(s)) return; bool again = false;
                    for (int i = 0; i < todo.Count; i++)
                    {
                        var b = todo[i]; if (!s.Boxes.Contains(b)) continue; if (found == null) { b.FacesDone = true; continue; }
                        if (b.Turns != snap[i].Turns || b.Cx != snap[i].Cx || b.Cy != snap[i].Cy || b.W != snap[i].W || b.H != snap[i].H || b.Angle != snap[i].Angle) { again = true; continue; }
                        // Keep faces you already named; replace the rest.
                        var keep = b.Faces.Where(f => f.Known || f.No.Count > 0 || f.Print == null).ToList();
                        foreach (var k in keep.Where(k => k.Print == null)) { var m = found[i].FirstOrDefault(f => Same(f, k)); if (m != null) k.Print = m.Print; }
                        b.Faces = keep.Concat(found[i].Where(f => !keep.Any(k => Same(f, k)) && !b.Dropped.Any(d => Math.Abs(d.X - f.X) < f.Size * 0.5 && Math.Abs(d.Y - f.Y) < f.Size * 0.5))).ToList(); b.FacesDone = true;
                    }
                    changed = true; if (again) QueueFaces(s); if (facesLeft == 0 || scans.IndexOf(s) % 8 == 0) Rematch(); else if (tagBox != null && s.Boxes.Contains(tagBox)) ShowTags(); Status();
                });
            }
        }
        static bool Same(Face a, Face b) { double d = Math.Max(a.Size, b.Size) * 0.5; return Math.Abs(a.X - b.X) < d && Math.Abs(a.Y - b.Y) < d; }
        int Rematch()
        {
            var ch = Matcher.Run(scans.SelectMany(s => s.Boxes)); if (ch.Count > 0) { foreach (var s in scans) if (s.Boxes.Any(ch.Contains)) { s.NeedsSave = true; if (saving) s.Version++; s.EditAt = DateTime.UtcNow; } changed = true; }
            if (tabs.SelectedTab == tagPage) FillTags(); return ch.Count;
        }

        // ---------- showing ----------
        string Filter() { string t = people.SelectedItem as string ?? AllPhotos; int i = t.LastIndexOf("  ("); return i > 0 ? t.Substring(0, i) : t; }
        void FillTags()
        {
            string f = Filter(); var boxes = scans.SelectMany(s => s.Boxes).ToList(); var names = boxes.SelectMany(b => Tags.People(b)).GroupBy(n => n, StringComparer.CurrentCultureIgnoreCase).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
            var l = new List<string> { AllPhotos + "  (" + boxes.Count + ")", Check + "  (" + boxes.Count(b => b.NeedsCheck) + ")", Unnamed + "  (" + boxes.Count(HasUnnamed) + ")", Ask + "  (" + boxes.Count(HasAsk) + ")", NoTags + "  (" + boxes.Count(b => !Tags.Any(b)) + ")" }; l.AddRange(names.Select(g => g.Key + "  (" + g.Count() + ")"));
            filling = true; people.BeginUpdate(); int top = people.TopIndex; people.Items.Clear(); people.Items.AddRange(l.ToArray()); int at = l.FindIndex(x => x.StartsWith(f + "  (")); people.SelectedIndex = Math.Max(0, at); if (top >= 0 && top < l.Count) people.TopIndex = top; people.EndUpdate();
            if (!faceName.Focused) { string t = faceName.Text; faceName.Items.Clear(); faceName.Items.AddRange(names.Select(g => (object)g.Key).ToArray()); faceName.Text = t; }
            filling = false; FillTagWall();
        }
        static bool HasUnnamed(PhotoBox b) { return b.Faces.Any(f => string.IsNullOrEmpty(f.Name) && Geo.Shows(b, f)); }
        static bool HasAsk(PhotoBox b) { return b.Faces.Any(f => string.IsNullOrEmpty(f.Name) && f.Suggest != null && Geo.Shows(b, f)); }
        void FillTagWall()
        {
            string f = Filter(); int i0 = people.SelectedIndex; Func<PhotoBox, bool> show = b => i0 <= 0 || (i0 == 1 ? b.NeedsCheck : i0 == 2 ? HasUnnamed(b) : i0 == 3 ? HasAsk(b) : i0 == 4 ? !Tags.Any(b) : Tags.People(b).Contains(f, StringComparer.CurrentCultureIgnoreCase)) || b == tagBox;
            tagWall.SetItems(scans.SelectMany(s => s.Boxes.Select((b, i) => new GridEntry { Scan = s, Box = b, Caption = Tags.People(b).Length > 0 ? string.Join(", ", Tags.People(b)) : s.Name + " #" + (i + 1) })).Where(g => show(g.Box)).ToList()); ShowTags();
        }
        void CropMode(bool on)
        {
            var g = tagWall.Current; if (on && g == null) { status.Text = "Click a photo first."; return; }
            if (on || cropping) TagRedraw(false); cropping = on; tagCrop.Visible = cropNew.Visible = cropHint.Visible = tiltRow.Visible = on; faceView.Visible = !on; faceRow.Visible = !on && showFaces.Checked; cropBtn.Text = on ? "Done cropping" : "Edit crop"; if (!on) return;
            tagCrop.Boxes = g.Scan.Boxes; tagCrop.Selected = g.Box; tagCrop.ViewTurns = g.Box.Turns; SyncTilt(); if (shown4 == g.Scan && tagCrop.Image != null) { tagCrop.FitView(); return; }
            shown4 = g.Scan; if (tagCrop.Image != null) tagCrop.Image.Dispose(); tagCrop.Image = null; tagCrop.Message = "Loading..."; tagCrop.Invalidate(); LoadInto(tagCrop, g.Scan, () => { });
        }
        void SyncTilt() { loading = true; if (tagWall.Current != null) tilt.Value = Math.Max(-150, Math.Min(150, (int)Math.Round(-tagWall.Current.Box.Angle * 10))); tiltL.Text = "Straighten " + (tilt.Value / 10.0).ToString("0.0") + "°"; loading = false; }
        void TagRedraw(bool on)
        {
            if (on && (tagCrop.Image == null || tagCrop.Selected == null)) return; if (on && !tagCrop.DrawMode) drawFrom = ScanCanvas.Copy(tagCrop.Selected);
            tagCrop.DrawMode = on; tagCrop.Focused1 = !on; tiltRow.Visible = cropping && !on; cropNew.Text = on ? "Done drawing" : "Draw boxes";
            cropHint.Text = on ? "Drag a box around each photo. Every box is saved as its own picture." : "Drag the white squares to crop, drag inside to move, drag the blue dot to tilt"; tagCrop.FitView();
        }
        /// <summary>The first box drawn over the photo being edited becomes its new crop; every other box is a new photo.</summary>
        void BoxDrawn()
        {
            var g = tagWall.Current; var n = tagCrop.Selected; var t = g.Box; if (n == t) return; tagCrop.Selected = t;
            if (Math.Min(n.W, n.H) * tagCrop.Zoom < Ui.S(12)) { g.Scan.Boxes.Remove(n); undo.Pop(); tagCrop.Invalidate(); return; }      // a slip of the mouse
            n.Turns = t.Turns; bool untouched = drawFrom != null && t.Cx == drawFrom.Cx && t.Cy == drawFrom.Cy && t.W == drawFrom.W && t.H == drawFrom.H; var c = Geo.ToPhoto(t, n.Cx, n.Cy);
            if (untouched && c.X > 0 && c.Y > 0 && c.X < 1 && c.Y < 1) { g.Scan.Boxes.Remove(n); t.Cx = n.Cx; t.Cy = n.Cy; t.W = n.W; t.H = n.H; t.Angle = 0; BoxChanged(g.Scan, t); }
            else
            {
                n.Place = t.Place; n.Year = t.Year; n.Faces = t.Faces.Where(f => f.Known && Geo.Shows(n, f)).Select(f => f.Copy()).ToList(); BoxChanged(g.Scan, n);
            }
            status.Text = "This scan now has " + g.Scan.Boxes.Count + " photos. Draw another box, or click Done drawing.";
        }
        // ---------- which photos you have been through ----------
        PhotoBox lookBox; DateTime lookFrom;
        void Reviewed(PhotoBox b) { if (b == null || b.Seen) return; b.Seen = true; changed = true; tagWall.Invalidate(); }
        /// <summary>Another photo is shown now, or none. The one before counts as looked at, unless it only flashed by.</summary>
        void Look(PhotoBox b) { if (b == lookBox) return; if (lookBox != null && (DateTime.UtcNow - lookFrom).TotalMilliseconds > 400) Reviewed(lookBox); lookBox = b; lookFrom = DateTime.UtcNow; }
        void ShowTags()
        {
            if (tabs.SelectedTab == tagPage) Look(tagWall.Current == null ? null : tagWall.Current.Box);
            var g = tagWall.Current;
            if (cropping) { if (g == null || tagCrop.Selected != g.Box) CropMode(false); else if (tagCrop.ViewTurns != g.Box.Turns) { tagCrop.ViewTurns = g.Box.Turns; tagCrop.FitView(); } }
            if (g == null) { tagBox = null; faceView.Box = null; faceView.Picked = null; if (faceView.Image != null) faceView.Image.Dispose(); faceView.Image = null; shown3 = null; faceView.Invalidate(); Fields(null); FaceRow(); return; }
            if (tagBox != g.Box) { tagBox = g.Box; faceView.Picked = g.Box.Faces.FirstOrDefault(f => string.IsNullOrEmpty(f.Name) && f.Suggest != null && Geo.Shows(g.Box, f)) ?? g.Box.Faces.FirstOrDefault(f => string.IsNullOrEmpty(f.Name) && Geo.Shows(g.Box, f)); Fields(g.Box); TagPicture(g); }
            else if (faceView.Picked != null && !g.Box.Faces.Contains(faceView.Picked)) faceView.Picked = null;
            faceView.Invalidate(); FaceRow();
        }
        void TagPicture(GridEntry g)
        {
            faceView.Box = g.Box; if (faceView.Image != null) faceView.Image.Dispose(); faceView.Image = g.Box.Thumb == null ? null : new Bitmap(g.Box.Thumb); shown3 = g.Scan; var snap = ScanCanvas.Copy(g.Box);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Bitmap o = null; try { var im = WorkImage.Load(g.Scan.Path, 200); using (var b = im.ToBitmap()) o = Cropper.Render(b, im.Scale, snap, 1100, true); } catch (Exception) { return; }
                Ui1(() => { if (tagBox != g.Box || tagBox.Turns != snap.Turns || tagBox.Cx != snap.Cx || tagBox.Cy != snap.Cy || tagBox.W != snap.W || tagBox.H != snap.H || tagBox.Angle != snap.Angle) { o.Dispose(); return; } if (faceView.Image != null) faceView.Image.Dispose(); faceView.Image = o; faceView.Invalidate(); });
            });
        }
        void Fields(PhotoBox b) { filling = true; tPeople.Text = b == null ? "" : b.People; tPlace.Text = b == null ? "" : b.Place; tYear.Text = b == null ? "" : b.Year; tNotes.Text = b == null ? "" : b.Notes; tYear.BackColor = Ui.Panel; filling = false; }
        void FaceRow()
        {
            var f = faceView.Picked; bool ask = f != null && string.IsNullOrEmpty(f.Name) && f.Suggest != null, auto = f != null && f.Auto; yes.Visible = no.Visible = ask || auto;
            int n = tagBox == null ? 0 : tagBox.Faces.Count(x => Geo.Shows(tagBox, x));
            faceInfo.Text = !faceOk ? "Face matching is unavailable (the models folder is missing). You can still type people in below." : tagBox == null ? "" : f == null ? (n == 0 ? (tagBox.FacesDone ? "No faces found. Drag a box over a face to add one." : "Looking for faces...") : "Click a face to name it, or drag a box over one that was missed.") : ask ? "Is this " + f.Suggest + "?" : auto ? "Named " + f.Name + " automatically. Is that right?" : f.Name != null ? "This is " + f.Name + "." : "Who is this?";
            if (!faceName.Focused || f == null || !string.IsNullOrEmpty(f.Name)) faceName.Text = f == null ? "" : f.Name ?? "";
        }

        // ---------- editing ----------
        void TagEdited()
        {
            var g = tagWall.Current; if (g == null) return; Reviewed(g.Box); var s = g.Scan; s.Edited = true; s.NeedsSave = true; s.Version++; s.EditAt = DateTime.UtcNow; changed = true; Row(s);
        }
        void NameFace(string name)
        {
            var f = faceView.Picked; name = (name ?? "").Trim().Replace(",", " ").Replace(";", " "); if (f == null) { status.Text = "Click a face in the photo first."; return; } if (name == "") return;
            // Reuse the spelling you used before.
            name = scans.SelectMany(s => s.Boxes).SelectMany(b => b.Faces).Where(x => x.Known && string.Equals(x.Name, name, StringComparison.CurrentCultureIgnoreCase)).Select(x => x.Name).FirstOrDefault() ?? name;
            PushUndo(tagWall.Current.Scan); f.Name = name; f.Auto = false; f.Suggest = null; f.No.Remove(name); TagEdited();
            int n = Rematch(); var all = scans.SelectMany(s => s.Boxes).SelectMany(b => b.Faces).ToList(); int auto = all.Count(x => x.Auto && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)), ask = all.Count(x => string.IsNullOrEmpty(x.Name) && string.Equals(x.Suggest, name, StringComparison.OrdinalIgnoreCase));
            faceView.Picked = tagBox == null ? null : tagBox.Faces.FirstOrDefault(x => string.IsNullOrEmpty(x.Name) && Geo.Shows(tagBox, x)); faceName.Text = ""; FillTags(); FaceRow(); faceView.Invalidate(); Status();
            status.Text = name + ": added to " + auto + " more photos automatically, " + ask + " to confirm." + (f.Print == null ? "  This face can't be matched because it was marked by hand." : "");
        }
        void NotThem()
        {
            var f = faceView.Picked; string n = f == null ? null : f.Auto ? f.Name : f.Suggest; if (n == null) return; PushUndo(tagWall.Current.Scan); f.No.Add(n); f.Name = null; f.Auto = false; f.Suggest = null; TagEdited(); Rematch(); FillTags(); FaceRow(); faceView.Invalidate();
        }
        void DropFace()
        {
            var f = faceView.Picked; if (f == null) return; PushUndo(tagWall.Current.Scan); tagBox.Faces.Remove(f); tagBox.Dropped.Add(new PointF((float)f.X, (float)f.Y)); faceView.Picked = null; TagEdited(); Rematch(); FillTags(); FaceRow(); faceView.Invalidate();
        }
        void StoreFields()
        {
            if (filling || tagBox == null || tagWall.Current == null) return; var b = tagBox; string y = Tags.Date(tYear.Text); tYear.BackColor = y == null ? Color.FromArgb(110, 45, 45) : Ui.Panel;
            if (y == null) { status.Text = "That date isn't clear. Use a year like 1987, or a date like 1987-06-14."; y = b.Year; }
            string p = tPeople.Text.Trim(), l = tPlace.Text.Trim(), n = tNotes.Text.Trim(); if (p == b.People && l == b.Place && y == b.Year && n == b.Notes) return;
            PushUndo(tagWall.Current.Scan); b.People = p; b.Place = l; b.Year = y; b.Notes = n; TagEdited();
        }
        void CopyToScan()
        {
            StoreFields(); var g = tagWall.Current; if (g == null) return; PushUndo(g.Scan); foreach (var b in g.Scan.Boxes) { if (tagBox.Place != "") b.Place = tagBox.Place; if (tagBox.Year != "") b.Year = tagBox.Year; } TagEdited(); FillTags(); status.Text = "Place and year copied to all " + g.Scan.Boxes.Count + " photos on this scan.";
        }
    }
}
