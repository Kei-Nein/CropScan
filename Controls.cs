using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace CropScan
{
    static class Ui
    {
        public static float K = 1;                       // screen scaling
        public static int S(int px) { return (int)Math.Round(px * K); }
        public static readonly Color Back = Color.FromArgb(32, 33, 36), Panel = Color.FromArgb(45, 46, 50), Text = Color.FromArgb(232, 234, 237),
            Dim = Color.FromArgb(160, 164, 170), Accent = Color.FromArgb(76, 141, 246), Good = Color.FromArgb(84, 200, 120), Warn = Color.FromArgb(255, 167, 38);
    }

    /// <summary>Shows a scan with the photo outlines on it. Outlines can be moved, resized, tilted, added.</summary>
    public class ScanCanvas : Control
    {
        public Bitmap Image; public double ImgScale = 1;  // full-resolution pixels per bitmap pixel
        public List<PhotoBox> Boxes = new List<PhotoBox>();
        public PhotoBox Selected; public bool Focused1;   // zoom in on the selected photo
        public event Action SelectionChanged, BeforeEdit, Edited, EditFinished;
        public string Message = "";
        public int ViewTurns;                     // quarter turns the scan is shown at, so a sideways photo can be cropped upright
        public double Zoom { get { return z; } } public bool DrawMode, ReplaceOnDraw;     // every drag draws a box; ReplaceOnDraw redraws the selected photo's box
        double z = 1, ox, oy; int drag = -1; PointF start; PhotoBox orig; bool changed;
        new const int Move = 8; const int Tilt = 9, Draw = 10;

        public ScanCanvas()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Ui.Back;
        }

        public void FitView()
        {
            if (Image == null || Width < 10 || Height < 10) return;
            double x0 = 0, y0 = 0, x1 = Image.Width * ImgScale, y1 = Image.Height * ImgScale;
            if (Focused1 && Selected != null)
            {
                var c = Selected.Corners(); double pad = Math.Max(Selected.W, Selected.H) * 0.12;
                x0 = c.Min(p => p.X) - pad; x1 = c.Max(p => p.X) + pad; y0 = c.Min(p => p.Y) - pad; y1 = c.Max(p => p.Y) + pad;
            }
            var v0 = Spin(x0, y0); var v1 = Spin(x1, y1); x0 = Math.Min(v0.X, v1.X); x1 = Math.Max(v0.X, v1.X); y0 = Math.Min(v0.Y, v1.Y); y1 = Math.Max(v0.Y, v1.Y);
            z = Math.Min((Width - Ui.S(24)) / (x1 - x0), (Height - Ui.S(24)) / (y1 - y0));
            ox = Width / 2.0 - (x0 + x1) / 2 * z; oy = Height / 2.0 - (y0 + y1) / 2 * z;
            Invalidate();
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); FitView(); }

        PointF Spin(double x, double y) { for (int i = ((ViewTurns % 4) + 4) % 4; i > 0; i--) { double t = x; x = -y; y = t; } return new PointF((float)x, (float)y); }
        PointF ToView(double x, double y) { var p = Spin(x, y); return new PointF((float)(p.X * z + ox), (float)(p.Y * z + oy)); }
        PointF ToImg(Point p) { double x = (p.X - ox) / z, y = (p.Y - oy) / z; for (int i = ((ViewTurns % 4) + 4) % 4; i > 0; i--) { double t = x; x = y; y = -t; } return new PointF((float)x, (float)y); }

        // 0-3 corners, 4-7 edges (top, right, bottom, left), 8 unused, 9 tilt knob
        PointF[] Handles(PhotoBox b)
        {
            var c = b.Corners(); var h = new PointF[10];
            for (int i = 0; i < 4; i++) { h[i] = ToView(c[i].X, c[i].Y); }
            for (int i = 0; i < 4; i++) h[4 + i] = new PointF((h[i].X + h[(i + 1) % 4].X) / 2, (h[i].Y + h[(i + 1) % 4].Y) / 2);
            h[8] = new PointF(-999, -999);
            double a = b.Angle * Math.PI / 180, d = Ui.S(26);
            // Knob sits inside the top edge so it is never off-screen.
            h[9] = ToView((c[0].X + c[1].X) / 2 - Math.Sin(a) * d / z, (c[0].Y + c[1].Y) / 2 + Math.Cos(a) * d / z);
            return h;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(BackColor);
            if (Image == null)
            {
                TextRenderer.DrawText(g, Message, Font, ClientRectangle, Ui.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            g.InterpolationMode = drag >= 0 ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.Half;
            PointF o = ToView(0, 0), u = ToView(1000, 0), w = ToView(0, 1000);
            using (var m = new Matrix((u.X - o.X) / 1000, (u.Y - o.Y) / 1000, (w.X - o.X) / 1000, (w.Y - o.Y) / 1000, o.X, o.Y)) { g.Transform = m; g.DrawImage(Image, 0f, 0f, (float)(Image.Width * ImgScale), (float)(Image.Height * ImgScale)); g.ResetTransform(); }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int n = 0;
            foreach (var b in Boxes)
            {
                n++; bool sel = b == Selected; var p = b.Corners().Select(q => ToView(q.X, q.Y)).ToArray();
                var col = sel ? Ui.Accent : b.NeedsCheck ? Ui.Warn : Ui.Good;
                if (sel && Focused1)
                    using (var path = new GraphicsPath()) using (var br = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
                    { path.AddRectangle(new Rectangle(-10, -10, Width + 20, Height + 20)); path.AddPolygon(p); g.FillPath(br, path); }
                else if (Focused1) continue;
                using (var pen = new Pen(col, Ui.S(sel ? 3 : 2))) g.DrawPolygon(pen, p);
                if (!Focused1)
                {
                    float r = Ui.S(11), cx = p.Average(q => q.X), cy = p.Average(q => q.Y);
                    using (var br = new SolidBrush(Color.FromArgb(210, col))) g.FillEllipse(br, cx - r, cy - r, 2 * r, 2 * r);
                    TextRenderer.DrawText(g, n.ToString(), Font, new Rectangle((int)(cx - r), (int)(cy - r), (int)(2 * r), (int)(2 * r)), Color.Black, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                if (sel)
                {
                    var h = Handles(b); float s = Ui.S(5);
                    using (var pen = new Pen(Ui.Accent, Ui.S(2))) { g.DrawLine(pen, h[4], h[9]); }
                    for (int i = 0; i < 8; i++) { g.FillRectangle(Brushes.White, h[i].X - s, h[i].Y - s, 2 * s, 2 * s); using (var pen = new Pen(Ui.Accent, Ui.K)) g.DrawRectangle(pen, h[i].X - s, h[i].Y - s, 2 * s, 2 * s); }
                    using (var br = new SolidBrush(Ui.Accent)) g.FillEllipse(br, h[9].X - s * 1.4f, h[9].Y - s * 1.4f, s * 2.8f, s * 2.8f);
                    g.DrawEllipse(Pens.White, h[9].X - s * 1.4f, h[9].Y - s * 1.4f, s * 2.8f, s * 2.8f);
                }
            }
        }

        static bool Inside(PhotoBox b, PointF p)
        {
            double a = b.Angle * Math.PI / 180, x = p.X - b.Cx, y = p.Y - b.Cy;
            return Math.Abs(x * Math.Cos(a) + y * Math.Sin(a)) <= b.W / 2 && Math.Abs(-x * Math.Sin(a) + y * Math.Cos(a)) <= b.H / 2;
        }
        int HitHandle(Point m)
        {
            if (Selected == null) return -1; var h = Handles(Selected); double lim = Ui.S(11); int best = -1;
            for (int i = 0; i < 10; i++) { double d = Math.Sqrt(Math.Pow(h[i].X - m.X, 2) + Math.Pow(h[i].Y - m.Y, 2)); if (d < lim) { lim = d; best = i; } }
            return best;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus(); if (Image == null || e.Button != MouseButtons.Left) return;
            start = ToImg(e.Location); changed = false; int h = DrawMode ? Draw : HitHandle(e.Location);
            if (h < 0)
            {
                if (Selected != null && Inside(Selected, start)) h = Move;
                else if (!Focused1)
                {
                    var hit = Boxes.LastOrDefault(b => Inside(b, start));
                    if (hit != Selected) { Selected = hit; if (SelectionChanged != null) SelectionChanged(); Invalidate(); }
                    h = hit != null ? Move : Draw;
                }
            }
            drag = h; if (Selected != null) orig = Copy(Selected);
        }
        public static PhotoBox Copy(PhotoBox b) { return new PhotoBox { Cx = b.Cx, Cy = b.Cy, W = b.W, H = b.H, Angle = b.Angle, Turns = b.Turns, NeedsCheck = b.NeedsCheck, Seen = b.Seen, Thumb = b.Thumb, Faces = b.Faces.Select(f => f.Copy()).ToList(), FacesDone = b.FacesDone, Dropped = b.Dropped.ToList(), Sig = b.Sig, SigOf = b.SigOf, NotDup = b.NotDup.ToList(), People = b.People, Place = b.Place, Year = b.Year, Notes = b.Notes }; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (Image == null) return;
            if (drag < 0 && DrawMode) { Cursor = Cursors.Cross; return; }
            if (drag < 0)
            {
                int h = HitHandle(e.Location); var q = ToImg(e.Location);
                Cursor = h == Tilt ? Cursors.Hand : h >= 0 ? Cursors.SizeAll : Selected != null && Inside(Selected, q) ? Cursors.SizeAll : Focused1 ? Cursors.Default : Boxes.Any(b => Inside(b, q)) ? Cursors.Hand : Cursors.Cross;
                return;
            }
            var p = ToImg(e.Location); double dx = p.X - start.X, dy = p.Y - start.Y;
            if (!changed)
            {
                if (Math.Sqrt(dx * dx + dy * dy) * z < Ui.S(4)) return;
                if (BeforeEdit != null) BeforeEdit(); changed = true;
                if (drag == Draw && ReplaceOnDraw && Selected != null) Selected.Angle = 0;
                else if (drag == Draw) { Selected = new PhotoBox { Cx = start.X, Cy = start.Y, W = 1, H = 1 }; Boxes.Add(Selected); if (SelectionChanged != null) SelectionChanged(); }
            }
            var s = Selected; if (s == null) return; double min = 40;
            if (drag == Draw)
            {
                s.Cx = (start.X + p.X) / 2; s.Cy = (start.Y + p.Y) / 2; s.W = Math.Max(min, Math.Abs(dx)); s.H = Math.Max(min, Math.Abs(dy));
            }
            else if (drag == Move) { s.Cx = orig.Cx + dx; s.Cy = orig.Cy + dy; }
            else if (drag == Tilt)
            {
                double t = Math.Atan2(p.Y - s.Cy, p.X - s.Cx) * 180 / Math.PI + 90; t -= Math.Round(t / 360) * 360;
                s.Angle = Math.Max(-45, Math.Min(45, t));
            }
            else
            {
                double a = orig.Angle * Math.PI / 180, c = Math.Cos(a), n = Math.Sin(a), lx = dx * c + dy * n, ly = -dx * n + dy * c;
                double l = -orig.W / 2, r = orig.W / 2, t = -orig.H / 2, b = orig.H / 2;
                if (drag == 0 || drag == 3 || drag == 7) l = Math.Min(l + lx, r - min);
                if (drag == 1 || drag == 2 || drag == 5) r = Math.Max(r + lx, l + min);
                if (drag == 0 || drag == 1 || drag == 4) t = Math.Min(t + ly, b - min);
                if (drag == 2 || drag == 3 || drag == 6) b = Math.Max(b + ly, t + min);
                double mx = (l + r) / 2, my = (t + b) / 2;
                s.W = r - l; s.H = b - t; s.Cx = orig.Cx + mx * c - my * n; s.Cy = orig.Cy + mx * n + my * c;
            }
            Invalidate(); if (Edited != null) Edited();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (drag >= 0 && changed) { if (EditFinished != null) EditFinished(); }
            drag = -1; Invalidate();
        }
    }

    public class GridEntry { public ScanItem Scan; public PhotoBox Box; public string Caption; public Bitmap Big; }

    /// <summary>Scrolling wall of cropped photos.</summary>
    public class PhotoGrid : ScrollableControl
    {
        public List<GridEntry> Items = new List<GridEntry>();
        public int Cell = 150; public GridEntry Current; public string Empty = "";
        public event Action CurrentChanged, Opened, RotateClicked, DeleteClicked;
        public PhotoGrid()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Ui.Back; AutoScroll = true;
        }
        /// <summary>Makes the photos as large as the space allows instead of a fixed size.</summary>
        public bool Fit, ShowSeen; int fitW, fitH, fitCols = 1;
        int Cw { get { return Fit && fitW > 0 ? fitW : Ui.S(Cell); } }
        int Ch { get { return Fit && fitH > 0 ? fitH : Ui.S(Cell + 18); } }
        int Cols { get { return Fit && fitW > 0 ? fitCols : Math.Max(1, (Width - SystemInformation.VerticalScrollBarWidth) / Cw); } }
        void FitCells()
        {
            int n = Items.Count; fitW = 0; if (n == 0 || Width < 40 || Height < 40) return; double best = 0; int least = Ui.S(Cell);
            for (int c = 1; c <= n; c++)
            {
                int w = Width / c, h = (Height - 4) / ((n + c - 1) / c); if (w < least || h < least) continue; double sum = 0, aw = w - Ui.S(16), ah = h - Ui.S(32);
                foreach (var it in Items) { var t = it.Box.Thumb; double x = t == null ? 1.5 : t.Width, y = t == null ? 1 : t.Height, k = Math.Min(aw / x, ah / y); sum += k * x * k * y; }
                if (sum > best) { best = sum; fitW = w; fitH = h; fitCols = c; }
            }
            if (fitW > 0) return; int room = Width - SystemInformation.VerticalScrollBarWidth; fitCols = Math.Max(1, room / least); fitW = Math.Max(1, room / fitCols); fitH = fitW + Ui.S(18);      // too many to show at once: scroll
        }
        public void SetItems(List<GridEntry> l)
        {
            var b = Current == null ? null : Current.Box; Items = l;
            Current = l.FirstOrDefault(i => i.Box == b); Relayout();
        }
        void Relayout() { if (Fit) FitCells(); AutoScrollMinSize = new Size(0, (Items.Count + Cols - 1) / Cols * Ch + 4); Invalidate(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }
        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(BackColor); int cols = Cols, top = -AutoScrollPosition.Y;
            if (Items.Count == 0) { TextRenderer.DrawText(g, Empty, Font, ClientRectangle, Ui.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak); return; }
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            for (int i = top / Ch * cols; i < Items.Count && i / cols * Ch < top + Height; i++)
            {
                var it = Items[i]; var r = new Rectangle(i % cols * Cw, i / cols * Ch - top, Cw, Ch); r.Inflate(-Ui.S(3), -Ui.S(3));
                using (var br = new SolidBrush(it == Current ? Color.FromArgb(60, 90, 140) : Ui.Panel)) g.FillRectangle(br, r);
                var a = new Rectangle(r.X + Ui.S(5), r.Y + Ui.S(5), r.Width - Ui.S(10), r.Height - Ui.S(26)); var t = it.Big ?? it.Box.Thumb;
                if (t != null)
                {
                    double k = Math.Min((double)a.Width / t.Width, (double)a.Height / t.Height); int w = (int)(t.Width * k), h = (int)(t.Height * k);
                    g.DrawImage(t, a.X + (a.Width - w) / 2, a.Y + (a.Height - h) / 2, w, h);
                }
                if (ShowSeen && it.Box.Seen) using (var pen = new Pen(Ui.Good, Ui.S(3))) { var q = r; q.Inflate(-Ui.S(1), -Ui.S(1)); g.DrawRectangle(pen, q); }
                var rb = RotateButton(i, top);
                using (var br = new SolidBrush(Color.FromArgb(225, Ui.Accent))) g.FillEllipse(br, rb);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(Color.White, Ui.S(2)) { CustomEndCap = new AdjustableArrowCap(3, 3) }) { var q = rb; q.Inflate(-Ui.S(7), -Ui.S(7)); g.DrawArc(pen, q, 150, 290); }
                var db = DeleteButton(i, top); using (var br = new SolidBrush(Color.FromArgb(225, 190, 60, 60))) g.FillEllipse(br, db);
                using (var pen = new Pen(Color.White, Ui.S(2))) { var q = db; q.Inflate(-Ui.S(9), -Ui.S(9)); g.DrawLine(pen, q.Left, q.Top, q.Right, q.Bottom); g.DrawLine(pen, q.Left, q.Bottom, q.Right, q.Top); }
                if (it.Box.NeedsCheck) using (var br = new SolidBrush(Ui.Warn)) g.FillEllipse(br, r.Right - Ui.S(16), r.Y + Ui.S(4), Ui.S(12), Ui.S(12));
                TextRenderer.DrawText(g, it.Caption, Font, new Rectangle(r.X + 2, r.Bottom - Ui.S(20), r.Width - 4, Ui.S(18)), Ui.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
            }
        }
        Rectangle RotateButton(int i, int top) { int d = Ui.S(28); return new Rectangle(i % Cols * Cw + Ui.S(7), (i / Cols + 1) * Ch - top - Ui.S(25) - d, d, d); }
        Rectangle DeleteButton(int i, int top) { var r = RotateButton(i, top); r.X = (i % Cols + 1) * Cw - Ui.S(7) - r.Width; return r; }
        int At(MouseEventArgs e) { int i = (e.Y - AutoScrollPosition.Y) / Ch * Cols + e.X / Cw; return e.X / Cw < Cols && i >= 0 && i < Items.Count ? i : -1; }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus(); int i = At(e); if (i < 0 || e.Button != MouseButtons.Left) return;
            bool turn = RotateButton(i, -AutoScrollPosition.Y).Contains(e.Location);
            bool del = DeleteButton(i, -AutoScrollPosition.Y).Contains(e.Location);
            if (del && e.Clicks > 1) return;      // a double-click must not also delete the photo that slides into place
            if ((!turn && !del) || Current != Items[i]) Go(i);
            if (del) { if (DeleteClicked != null) DeleteClicked(); return; }
            if (turn && RotateClicked != null) RotateClicked();
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { int i = At(e); if (i >= 0 && !RotateButton(i, -AutoScrollPosition.Y).Contains(e.Location) && !DeleteButton(i, -AutoScrollPosition.Y).Contains(e.Location) && Opened != null) Opened(); }
        public void Go(int i)
        {
            if (Items.Count == 0) return; i = Math.Max(0, Math.Min(Items.Count - 1, i)); Current = Items[i];
            int y = i / Cols * Ch, top = -AutoScrollPosition.Y;
            if (y < top) AutoScrollPosition = new Point(0, y); else if (y + Ch > top + Height) AutoScrollPosition = new Point(0, y + Ch - Height);
            Invalidate(); if (CurrentChanged != null) CurrentChanged();
        }
        public void Step(int d) { Go(Current == null ? 0 : Items.IndexOf(Current) + d); }
        protected override bool IsInputKey(Keys k) { return true; }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Step(-1); else if (e.KeyCode == Keys.Right) Step(1);
            else if (e.KeyCode == Keys.Up) Step(-Cols); else if (e.KeyCode == Keys.Down) Step(Cols);
            else if (e.KeyCode == Keys.Enter && Current != null && Opened != null) Opened();
            else base.OnKeyDown(e);
        }
    }
}
