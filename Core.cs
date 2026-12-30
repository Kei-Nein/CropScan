using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;
using WM = System.Windows.Media;
using WI = System.Windows.Media.Imaging;

namespace CropScan
{
    /// <summary>One photo on a scan. Position and size are in full-resolution scan pixels.</summary>
    public class PhotoBox
    {
        public double Cx, Cy, W, H;
        public double Angle;      // tilt on the scan, degrees clockwise
        public int Turns;         // clockwise quarter turns applied after straightening
        public bool NeedsCheck;   // the program was not sure about this one
        public bool Seen;         // you have looked at it or tagged it on the review tab
        public Bitmap Thumb;
        public List<Face> Faces = new List<Face>(); public bool FacesDone; public List<PointF> Dropped = new List<PointF>();   // Dropped: places you said are not a face
        public Sig Sig; public Bitmap SigOf; public List<string> NotDup = new List<string>();   // NotDup: photos you said are not a duplicate of this one
        public string People = "", Place = "", Year = "", Notes = "";

        public PointF[] Corners()
        {
            double a = Angle * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            double[] dx = { -W / 2, W / 2, W / 2, -W / 2 }, dy = { -H / 2, -H / 2, H / 2, H / 2 };
            var p = new PointF[4];
            for (int i = 0; i < 4; i++)
                p[i] = new PointF((float)(Cx + dx[i] * c - dy[i] * s), (float)(Cy + dx[i] * s + dy[i] * c));
            return p;
        }
    }

    /// <summary>Reduced-size copy of a scan, 3 bytes per pixel (B, G, R).</summary>
    public class WorkImage
    {
        public int W, H, FullW, FullH;
        public double Dpi;        // of the reduced copy
        public byte[] Px;
        public double Scale { get { return (double)FullW / W; } }

        public static WorkImage Load(string path, double targetDpi)
        {
            int fw, fh; double dpi;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var fr = WI.BitmapFrame.Create(fs, WI.BitmapCreateOptions.DelayCreation, WI.BitmapCacheOption.None);
                fw = fr.PixelWidth; fh = fr.PixelHeight; dpi = fr.DpiX;
            }
            // Files without a real resolution: assume a letter-width scanner page.
            if (dpi < 140) dpi = Math.Max(fw, fh) / 11.7;
            int tw = Math.Min(fw, Math.Max(200, (int)Math.Round(fw * targetDpi / dpi)));
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var bi = new WI.BitmapImage();
                bi.BeginInit();
                bi.CacheOption = WI.BitmapCacheOption.OnLoad;
                bi.CreateOptions = WI.BitmapCreateOptions.IgnoreColorProfile;
                bi.DecodePixelWidth = tw;
                bi.StreamSource = fs;
                bi.EndInit();
                bi.Freeze();
                var c = new WI.FormatConvertedBitmap(bi, WM.PixelFormats.Bgr24, null, 0);
                var r = new WorkImage { W = c.PixelWidth, H = c.PixelHeight, FullW = fw, FullH = fh };
                r.Dpi = dpi * r.W / fw;
                r.Px = new byte[r.W * r.H * 3];
                c.CopyPixels(r.Px, r.W * 3, 0);
                return r;
            }
        }

        public Bitmap ToBitmap()
        {
            var b = new Bitmap(W, H, PixelFormat.Format24bppRgb);
            var d = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, b.PixelFormat);
            for (int y = 0; y < H; y++) Marshal.Copy(Px, y * W * 3, d.Scan0 + y * d.Stride, W * 3);
            b.UnlockBits(d);
            return b;
        }
    }

    public static class Cropper
    {
        /// <summary>Cuts a photo out of src. srcScale = full-resolution pixels per src pixel; maxSide 0 = keep native size.</summary>
        public static Bitmap Render(Bitmap src, double srcScale, PhotoBox b, int maxSide, bool applyTurns)
        {
            double w = b.W / srcScale, h = b.H / srcScale, z = 1;
            if (maxSide > 0) z = Math.Min(1, maxSide / Math.Max(w, h));
            int turns = applyTurns ? ((b.Turns % 4) + 4) % 4 : 0;
            int ow = Math.Max(1, (int)Math.Round(w * z)), oh = Math.Max(1, (int)Math.Round(h * z));
            var o = turns % 2 == 0 ? new Bitmap(ow, oh, PixelFormat.Format24bppRgb) : new Bitmap(oh, ow, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(o))
            {
                g.Clear(Color.White);
                g.InterpolationMode = maxSide > 0 && maxSide < 400 ? InterpolationMode.HighQualityBilinear : InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TranslateTransform(o.Width / 2f, o.Height / 2f);
                g.RotateTransform(90 * turns);
                g.ScaleTransform((float)z, (float)z);
                g.RotateTransform((float)-b.Angle);
                g.TranslateTransform((float)(-b.Cx / srcScale), (float)(-b.Cy / srcScale));
                g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
            }
            return o;
        }

        public static void SaveJpeg(Bitmap b, string path, float dpi, PhotoBox info)
        {
            b.SetResolution(dpi, dpi);
            var enc = ImageCodecInfo.GetImageEncoders().First(e => e.MimeType == "image/jpeg");
            using (var ps = new EncoderParameters(1))
            {
                ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
                string tmp = path + ".part"; Tags.SetExifDate(b, info.Year);
                using (var ms = new MemoryStream()) { b.Save(ms, enc, ps); File.WriteAllBytes(tmp, Tags.Any(info) ? Tags.Embed(ms.ToArray(), info, b.Width, b.Height) : ms.ToArray()); }
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
        }
    }

    /// <summary>Finds the separate photos on a scanned page.</summary>
    public class Detector
    {
        const double MinSide = 1.25;   // inches; smaller pieces are ignored
        static readonly double[][] Prints = {
            new[]{3.5,5.0}, new[]{4.0,6.0}, new[]{5.0,7.0}, new[]{3.5,3.5}, new[]{3.0,5.0}, new[]{8.0,10.0},
            new[]{3.5,4.25}, new[]{2.5,3.5}, new[]{3.5,4.5}, new[]{3.0,3.0}, new[]{4.0,5.0}, new[]{4.0,4.0}, new[]{5.0,5.0}, new[]{3.5,5.25}, new[]{4.0,7.0}, new[]{2.5,2.5} };

        WorkImage im; int W, H; bool[] mask; bool album, leafFound;
        public static int Rescued;

        double split, trim;

        /// <param name="split">0-100: how readily one shape is cut into several photos (50 = normal).</param>
        /// <param name="trim">0-100: how much is shaved off every edge (50 = normal, below 30 leaves a margin).</param>
        public static List<PhotoBox> Find(WorkImage im, int split = 50, int trim = 50)
        {
            return new Detector { im = im, W = im.W, H = im.H, split = split, trim = trim }.Run();
        }

        List<PhotoBox> Run()
        {
            BuildMask();
            var res = new List<PhotoBox>();
            foreach (var comp in Components(mask, W, H, (int)(MinSide * MinSide * 0.6 * im.Dpi * im.Dpi)))
            {
                var one = new bool[W * H];
                foreach (int i in comp) one[i] = true;
                var r = Fit(comp, one);
                if (Math.Min(r.W, r.H) < MinSide * im.Dpi) continue;
                if (!AlbumLeaf(one, r, res)) Split(one, r, res, 0);
            }
            // Safety net: any sizeable area no box covers still gets a box, flagged for checking.
            if (!album && !leafFound)
            {
                var left = (bool[])mask.Clone(); int grow = (int)(0.08 * im.Dpi);
                foreach (var b in res)
                {
                    double a = b.Angle * Math.PI / 180, ca = Math.Cos(a), sa = Math.Sin(a);
                    for (int i = 0; i < left.Length; i++)
                    {
                        if (!left[i]) continue;
                        double px = i % W + 0.5 - b.Cx, py = i / W + 0.5 - b.Cy;
                        if (Math.Abs(px * ca + py * sa) < b.W / 2 + grow && Math.Abs(-px * sa + py * ca) < b.H / 2 + grow) left[i] = false;
                    }
                }
                foreach (var c in Components(left, W, H, (int)(1.5 * im.Dpi * im.Dpi)))
                {
                    var r = MinRect(Hull(c, W)); if (Math.Min(r.W, r.H) < 0.9 * im.Dpi) continue;
                    r.NeedsCheck = true; res.Add(r); Rescued++;
                }
            }
            double page = (double)W * H, got = res.Sum(b => b.W * b.H);
            if (res.Count == 0 || (album && got < page * 0.2))
            {
                res.Clear();
                res.Add(new PhotoBox { Cx = W / 2.0, Cy = H / 2.0, W = W, H = H, NeedsCheck = true });
            }
            double s = im.Scale, inset = (trim - 30) * 0.00075 * im.Dpi;
            foreach (var b in res)
            {
                b.W = Math.Max(4, b.W - 2 * inset) * s; b.H = Math.Max(4, b.H - 2 * inset) * s; b.Cx *= s; b.Cy *= s;
                if (album) b.NeedsCheck = true;
            }
            // Reading order: rows from the top, then left to right.
            return res.OrderBy(b => Math.Floor((b.Cy - b.H / 2) / (im.FullH / 6.0))).ThenBy(b => b.Cx).ToList();
        }

        void BuildMask()
        {
            int n = W * H; var p = im.Px;
            var m = new bool[n]; int white = 0;
            for (int i = 0, k = 0; i < n; i++, k += 3)
            {
                int lo = Math.Min(p[k], Math.Min(p[k + 1], p[k + 2]));
                if (lo >= 251) white++; else m[i] = true;
            }
            album = white < n * 0.05;
            if (album)
            {
                // Album page or a photo filling the glass: background is the most common flat colour.
                var hist = new int[4096]; var sum = new long[4096, 3];
                for (int y = 2; y < H - 2; y += 2) for (int x = 2; x < W - 2; x += 2)
                {
                    int k = (y * W + x) * 3, d = Math.Abs(p[k + 1] - p[k - 5]) + Math.Abs(p[k + 1] - p[k + 1 + W * 6]);
                    if (d > 12) continue;
                    int q = (p[k] >> 4) << 8 | (p[k + 1] >> 4) << 4 | p[k + 2] >> 4;
                    hist[q]++; for (int c = 0; c < 3; c++) sum[q, c] += p[k + c];
                }
                int best = 0; for (int q = 1; q < 4096; q++) if (hist[q] > hist[best]) best = q;
                int cnt = Math.Max(1, hist[best]);
                int b0 = (int)(sum[best, 0] / cnt), g0 = (int)(sum[best, 1] / cnt), r0 = (int)(sum[best, 2] / cnt);
                for (int i = 0, k = 0; i < n; i++, k += 3)
                    m[i] = Math.Max(Math.Abs(p[k] - b0), Math.Max(Math.Abs(p[k + 1] - g0), Math.Abs(p[k + 2] - r0))) > 38;
            }
            int cl = Math.Max(1, (int)Math.Round(im.Dpi * 0.012));
            m = Morph(m, W, H, cl, true); m = Morph(m, W, H, cl, false);
            FillHoles(m);
            int op = Math.Max(2, (int)Math.Round(im.Dpi * 0.04));
            m = Morph(m, W, H, op, false); m = Morph(m, W, H, op, true);
            mask = m;
        }

        // Square dilation / erosion with running counts. Outside the page counts as "unchanged".
        static bool[] Morph(bool[] a, int w, int h, int r, bool dilate)
        {
            var t = new bool[a.Length]; var o = new bool[a.Length];
            for (int y = 0; y < h; y++)
            {
                int c = 0, row = y * w;
                for (int x = -r; x < w; x++)
                {
                    if (x + r < w && a[row + x + r] == dilate) c++;
                    if (x - r - 1 >= 0 && a[row + x - r - 1] == dilate) c--;
                    if (x >= 0) t[row + x] = c > 0 ? dilate : !dilate;
                }
            }
            for (int x = 0; x < w; x++)
            {
                int c = 0;
                for (int y = -r; y < h; y++)
                {
                    if (y + r < h && t[(y + r) * w + x] == dilate) c++;
                    if (y - r - 1 >= 0 && t[(y - r - 1) * w + x] == dilate) c--;
                    if (y >= 0) o[y * w + x] = c > 0 ? dilate : !dilate;
                }
            }
            return o;
        }

        void FillHoles(bool[] m)
        {
            var seen = new bool[m.Length]; var st = new Stack<int>();
            Action<int> push = i => { if (!m[i] && !seen[i]) { seen[i] = true; st.Push(i); } };
            for (int x = 0; x < W; x++) { push(x); push((H - 1) * W + x); }
            for (int y = 0; y < H; y++) { push(y * W); push(y * W + W - 1); }
            while (st.Count > 0)
            {
                int i = st.Pop(), x = i % W, y = i / W;
                if (x > 0) push(i - 1); if (x < W - 1) push(i + 1);
                if (y > 0) push(i - W); if (y < H - 1) push(i + W);
            }
            for (int i = 0; i < m.Length; i++) if (!seen[i]) m[i] = true;
        }

        internal static List<List<int>> Components(bool[] m, int w, int h, int minArea)
        {
            var seen = new bool[m.Length]; var res = new List<List<int>>(); var st = new Stack<int>();
            for (int s = 0; s < m.Length; s++)
            {
                if (!m[s] || seen[s]) continue;
                var c = new List<int>(); seen[s] = true; st.Push(s);
                while (st.Count > 0)
                {
                    int i = st.Pop(), x = i % w; c.Add(i);
                    if (x > 0 && m[i - 1] && !seen[i - 1]) { seen[i - 1] = true; st.Push(i - 1); }
                    if (x < w - 1 && m[i + 1] && !seen[i + 1]) { seen[i + 1] = true; st.Push(i + 1); }
                    if (i >= w && m[i - w] && !seen[i - w]) { seen[i - w] = true; st.Push(i - w); }
                    if (i + w < m.Length && m[i + w] && !seen[i + w]) { seen[i + w] = true; st.Push(i + w); }
                }
                if (c.Count >= minArea) res.Add(c);
            }
            return res;
        }

        internal static List<PointF> Hull(List<int> comp, int w)
        {
            var lo = new Dictionary<int, int>(); var hi = new Dictionary<int, int>();
            foreach (int i in comp)
            {
                int x = i % w, y = i / w, v;
                if (!lo.TryGetValue(y, out v) || x < v) lo[y] = x;
                if (!hi.TryGetValue(y, out v) || x > v) hi[y] = x;
            }
            var pts = new List<PointF>();
            foreach (var k in lo) { pts.Add(new PointF(k.Value, k.Key)); pts.Add(new PointF(k.Value, k.Key + 1)); }
            foreach (var k in hi) { pts.Add(new PointF(k.Value + 1, k.Key)); pts.Add(new PointF(k.Value + 1, k.Key + 1)); }
            pts = pts.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
            var u = new List<PointF>();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = u.Count;
                foreach (var p in pts)
                {
                    while (u.Count >= start + 2 && Cross(u[u.Count - 2], u[u.Count - 1], p) <= 0) u.RemoveAt(u.Count - 1);
                    u.Add(p);
                }
                u.RemoveAt(u.Count - 1); pts.Reverse();
            }
            return u;
        }
        static double Cross(PointF o, PointF a, PointF b) { return (double)(a.X - o.X) * (b.Y - o.Y) - (double)(a.Y - o.Y) * (b.X - o.X); }

        // Smallest rectangle around the hull; angle kept within +-45 degrees.
        internal static PhotoBox MinRect(List<PointF> hull)
        {
            PhotoBox best = null; double area = double.MaxValue;
            for (int i = 0; i < hull.Count; i++)
            {
                var a = hull[i]; var b = hull[(i + 1) % hull.Count];
                double t = Math.Atan2(b.Y - a.Y, b.X - a.X), q = Math.PI / 2;
                t -= Math.Round(t / q) * q;
                double c = Math.Cos(t), s = Math.Sin(t), x0 = 1e9, x1 = -1e9, y0 = 1e9, y1 = -1e9;
                foreach (var p in hull)
                {
                    double x = p.X * c + p.Y * s, y = -p.X * s + p.Y * c;
                    if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y;
                }
                double ar = (x1 - x0) * (y1 - y0);
                if (ar < area)
                {
                    area = ar; double mx = (x0 + x1) / 2, my = (y0 + y1) / 2;
                    best = new PhotoBox { Cx = mx * c - my * s, Cy = mx * s + my * c, W = x1 - x0, H = y1 - y0, Angle = t * 180 / Math.PI };
                }
            }
            return best;
        }

        // A normal print that runs off the edge of the glass: one side matches, the other is short.
        bool ClippedPrint(PhotoBox r)
        {
            double t = 0.12 * im.Dpi; if (Math.Abs(r.Angle) > 4) return false;
            bool cx = r.Cx - r.W / 2 < t || r.Cx + r.W / 2 > W - t, cy = r.Cy - r.H / 2 < t || r.Cy + r.H / 2 > H - t;
            double w = r.W / im.Dpi, h = r.H / im.Dpi;
            foreach (var p in Prints) for (int f = 0; f < 2; f++)
            {
                double a = p[f], b = p[1 - f];
                if (cx && Math.Abs(h - b) < 0.2 && w < a && w > a * 0.6) return true;
                if (cy && Math.Abs(w - a) < 0.2 && h < b && h > b * 0.6) return true;
            }
            return false;
        }

        PhotoBox Fit(List<int> c, bool[] one)
        {
            var r = MinRect(Hull(c, W));
            if (c.Count < 0.88 * r.W * r.H)   // several photos at mixed angles: work square to the page
            {
                int ax = c.Min(i => i % W), bx = c.Max(i => i % W) + 1, ay = c.Min(i => i / W), by = c.Max(i => i / W) + 1;
                r = new PhotoBox { Cx = (ax + bx) / 2.0, Cy = (ay + by) / 2.0, W = bx - ax, H = by - ay };
            }
            return Tighten(one, r);
        }

        // Pulls in sides that only a stray sliver reaches (shadow lines, a neighbour's corner).
        PhotoBox Tighten(bool[] m, PhotoBox r)
        {
            double a = r.Angle * Math.PI / 180, ca = Math.Cos(a), sa = Math.Sin(a);
            int w = (int)Math.Ceiling(r.W), h = (int)Math.Ceiling(r.H);
            var ins = new bool[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                double dx = x + 0.5 - r.W / 2, dy = y + 0.5 - r.H / 2;
                int sx = (int)Math.Floor(r.Cx + dx * ca - dy * sa), sy = (int)Math.Floor(r.Cy + dx * sa + dy * ca);
                ins[y * w + x] = sx >= 0 && sy >= 0 && sx < W && sy < H && m[sy * W + sx];
            }
            int x0 = 0, x1 = w, y0 = 0, y1 = h; bool go = true;
            Func<int, int, int, int, double> occ = (ax, bx, ay, by) =>
            {
                int c = 0; for (int y = ay; y < by; y++) for (int x = ax; x < bx; x++) if (ins[y * w + x]) c++;
                return c / (double)Math.Max(1, (bx - ax) * (by - ay));
            };
            while (go && x1 - x0 > 20 && y1 - y0 > 20)
            {
                go = false;
                if (occ(x0, x0 + 1, y0, y1) < 0.45) { x0++; go = true; }
                if (occ(x1 - 1, x1, y0, y1) < 0.45) { x1--; go = true; }
                if (occ(x0, x1, y0, y0 + 1) < 0.45) { y0++; go = true; }
                if (occ(x0, x1, y1 - 1, y1) < 0.45) { y1--; go = true; }
            }
            double mx = (x0 + x1) / 2.0 - r.W / 2, my = (y0 + y1) / 2.0 - r.H / 2;
            return new PhotoBox { Cx = r.Cx + mx * ca - my * sa, Cy = r.Cy + mx * sa + my * ca, W = x1 - x0, H = y1 - y0, Angle = r.Angle };
        }

        // A page from an album: a flat coloured sheet with photos stuck on it. Returns the photos on it instead.
        bool AlbumLeaf(bool[] piece, PhotoBox r, List<PhotoBox> res)
        {
            if (Math.Min(r.W, r.H) < 4.6 * im.Dpi || Math.Max(r.W, r.H) < 6 * im.Dpi) return false;
            var p = im.Px; var hist = new int[4096]; var sum = new long[4096, 3]; int seen = 0;
            for (int y = 2; y < H - 2; y += 2) for (int x = 2; x < W - 2; x += 2)
            {
                int i = y * W + x, k = i * 3; if (!piece[i]) continue; seen++;
                int q = (p[k] >> 4) << 8 | (p[k + 1] >> 4) << 4 | p[k + 2] >> 4;
                hist[q]++; for (int c = 0; c < 3; c++) sum[q, c] += p[k + c];
            }
            int best = 0; for (int q = 1; q < 4096; q++) if (hist[q] > hist[best]) best = q;
            if (hist[best] == 0) return false;
            int b0 = (int)(sum[best, 0] / hist[best]), g0 = (int)(sum[best, 1] / hist[best]), r0 = (int)(sum[best, 2] / hist[best]);
            if (Math.Min(b0, Math.Min(g0, r0)) > 205) return false;           // white photo paper, not a page
            var m = new bool[W * H]; int flat = 0, tot = 0;
            for (int i = 0, k = 0; i < m.Length; i++, k += 3)
            {
                if (!piece[i]) continue; tot++;
                m[i] = Math.Max(Math.Abs(p[k] - b0), Math.Max(Math.Abs(p[k + 1] - g0), Math.Abs(p[k + 2] - r0))) > 34;
                if (!m[i]) flat++;
            }
            if (flat < tot * 0.2) return false;
            // Most of the rim must be page colour.
            double a = r.Angle * Math.PI / 180, ca = Math.Cos(a), sa = Math.Sin(a), ins = 0.12 * im.Dpi; int rim = 0, page = 0;
            for (int side = 0; side < 4; side++) for (int s = 0; s <= 200; s++)
            {
                double f = s / 200.0 - 0.5, dx = side < 2 ? f * (r.W - 2 * ins) : (side == 2 ? -1 : 1) * (r.W / 2 - ins), dy = side < 2 ? (side == 0 ? -1 : 1) * (r.H / 2 - ins) : f * (r.H - 2 * ins);
                int sx = (int)(r.Cx + dx * ca - dy * sa), sy = (int)(r.Cy + dx * sa + dy * ca);
                if (sx < 0 || sy < 0 || sx >= W || sy >= H || !piece[sy * W + sx]) continue;
                rim++; if (!m[sy * W + sx]) page++;
            }
            if (rim == 0 || page < rim * 0.6) return false;
            int cl = Math.Max(1, (int)Math.Round(im.Dpi * 0.012)), op = Math.Max(2, (int)Math.Round(im.Dpi * 0.06));
            m = Morph(Morph(m, W, H, cl, true), W, H, cl, false); FillHoles(m);
            m = Morph(Morph(m, W, H, op, false), W, H, op, true);
            var found = new List<PhotoBox>(); double solid = 0;
            foreach (var c in Components(m, W, H, (int)(1.6 * im.Dpi * im.Dpi)))
            {
                var one = new bool[W * H]; foreach (int i in c) one[i] = true;
                var rr = Tighten(one, MinRect(Hull(c, W)));
                if (Math.Min(rr.W, rr.H) < MinSide * im.Dpi) continue;
                double fill = c.Count / (rr.W * rr.H);
                if (fill < 0.9) { if (c.Count > 3 * im.Dpi * im.Dpi) return false; continue; }   // ragged shape: a dark photo, not a page
                if (Math.Abs(rr.Angle) > 9) return false;
                solid += rr.W * rr.H;
                bool was = album; album = true; Split(one, rr, found, 1); album = was;
            }
            if (found.Count == 0 || solid < r.W * r.H * 0.08 || solid > r.W * r.H * 0.93) return false;
            leafFound = true; foreach (var b in found) { b.NeedsCheck = true; res.Add(b); }
            return true;
        }

        double PrintFit(double w, double h)
        {
            double a = Math.Min(w, h) / im.Dpi, b = Math.Max(w, h) / im.Dpi, best = 9;
            foreach (var p in Prints) best = Math.Min(best, Math.Max(Math.Abs(a - p[0]), Math.Abs(b - p[1])));
            return best;
        }

        // Looks for a straight seam across the piece; cuts there and repeats on both halves.
        void Split(bool[] piece, PhotoBox r, List<PhotoBox> res, int depth)
        {
            double a = r.Angle * Math.PI / 180, ca = Math.Cos(a), sa = Math.Sin(a);
            int w = (int)Math.Ceiling(r.W), h = (int)Math.Ceiling(r.H), min = (int)(1.7 * im.Dpi);
            var ins = new bool[w * h]; var idx = new int[w * h]; int area = 0;
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                double dx = x + 0.5 - r.W / 2, dy = y + 0.5 - r.H / 2;
                int sx = (int)Math.Floor(r.Cx + dx * ca - dy * sa), sy = (int)Math.Floor(r.Cy + dx * sa + dy * ca), i = y * w + x;
                idx[i] = -1;
                if (sx < 0 || sy < 0 || sx >= W || sy >= H) continue;
                idx[i] = sy * W + sx;
                if (piece[idx[i]]) { ins[i] = true; area++; }
            }
            double fill = area / (double)(w * h), fit = PrintFit(r.W, r.H);
            if (depth > 0 && !album && AlbumLeaf(piece, r, res)) return;
            double sm = Math.Min(r.W, r.H) / im.Dpi, lg = Math.Max(r.W, r.H) / im.Dpi;
            bool single = fill > 0.9 && sm < 4.5 && lg < 7.3 && (fit < 0.36 || ClippedPrint(r));
            double bs = 0, bp = 0, bt = 0, braw = 0; bool bv = false;
            if (depth < 7) for (int dir = 0; dir < 2; dir++)
            {
                bool v = dir == 0; int len = v ? w : h, acr = v ? h : w;
                if (len < 2 * min || acr < 1.2 * im.Dpi) continue;
                var ev = Evidence(ins, idx, w, h, v, single);
                for (int ti = -8; ti <= 8; ti++)
                {
                    double t = Math.Tan(ti * 0.3 * Math.PI / 180);
                    for (int pos = min; pos < len - min; pos++)
                    {
                        int hit = 0, tot = 0;
                        for (int q = 0; q < acr; q += 2)
                        {
                            int x = pos + (int)Math.Round((q - acr / 2.0) * t);
                            if (x < 0 || x >= len) continue;
                            tot++; hit += ev[v ? q * w + x : x * w + q];
                        }
                        double raw = tot == 0 ? 0 : hit / (100.0 * tot), sc = raw;
                        double f1 = PrintFit(pos, acr), f2 = PrintFit(len - pos, acr);
                        if (Math.Min(f1, f2) < 0.2) sc += 0.04;
                        if (Math.Max(f1, f2) < 0.2) sc += 0.08;
                        sc -= Math.Abs(ti) * 0.002;
                        if (sc > bs) { bs = sc; bp = pos; bt = t; bv = v; braw = raw; }
                    }
                }
            }
            double need = 0.90 - (split - 50) * 0.005;
            if (fill < 0.90) need -= 0.12;
            if (fill < 0.82) need -= 0.08;
            if (fit > 0.35) need -= 0.04;
            if (album) need += 0.06;
            if (single) need = 0.88 - (split - 50) * 0.005;   // looks like one ordinary print: only a clear seam line counts
            if (bs >= need)
            {
                var m1 = new bool[W * H]; var m2 = new bool[W * H];
                double nx = bv ? 1 : -bt, ny = bv ? -bt : 1;
                double ox = bv ? bp - r.W / 2 : 0, oy = bv ? 0 : bp - r.H / 2;
                for (int i = 0; i < piece.Length; i++)
                {
                    if (!piece[i]) continue;
                    double px = i % W + 0.5 - r.Cx, py = i / W + 0.5 - r.Cy;
                    double lx = px * ca + py * sa, ly = -px * sa + py * ca;
                    double d = (lx - ox) * nx + (ly - oy) * ny;
                    if (d < -1) m1[i] = true; else if (d > 1) m2[i] = true;
                }
                int before = res.Count;
                foreach (var m in new[] { m1, m2 })
                {
                    var op = Math.Max(2, (int)(im.Dpi * 0.04));
                    var mm = Morph(Morph(m, W, H, op, false), W, H, op, true);
                    foreach (var c in Components(mm, W, H, (int)(MinSide * MinSide * 0.6 * im.Dpi * im.Dpi)))
                    {
                        var one = new bool[W * H]; foreach (int i in c) one[i] = true;
                        var rr = Fit(c, one);
                        if (Math.Min(rr.W, rr.H) < MinSide * im.Dpi) continue;
                        Split(one, rr, res, depth + 1);
                    }
                }
                if (bs < need + 0.05) for (int i = before; i < res.Count; i++) res[i].NeedsCheck = true;
                if (res.Count > before) return;
            }
            r.NeedsCheck = fill < 0.93 || bs > need - 0.05 || Math.Abs(r.Angle) > 12;
            res.Add(r);
        }

        // 0..100 per pixel: how much it looks like a photo edge running along the cut direction.
        byte[] Evidence(bool[] ins, int[] idx, int w, int h, bool vertical, bool lineOnly)
        {
            var o = new byte[w * h]; var p = im.Px; int step = vertical ? 1 : w, len = vertical ? w : h;
            int g = Math.Max(1, (int)Math.Round(im.Dpi * 0.01));
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int i = y * w + x, c = vertical ? x : y;
                if (!ins[i]) { o[i] = 100; continue; }
                if (c < g || c >= len - g) continue;
                int i0 = i - g * step, i1 = i + g * step;
                if (!ins[i0] || !ins[i1]) { o[i] = 100; continue; }
                int a = idx[i0] * 3, b = idx[i1] * 3, m = idx[i] * 3; if (a < 0 || b < 0 || m < 0) continue;
                int d = 0, line = 255, dark = 255;
                for (int k = 0; k < 3; k++)
                {
                    d = Math.Max(d, Math.Abs(p[a + k] - p[b + k]));
                    line = Math.Min(line, p[m + k] - Math.Max(p[a + k], p[b + k]));
                    dark = Math.Min(dark, Math.Min(p[a + k], p[b + k]) - p[m + k]);
                }
                int e = lineOnly ? Math.Max(line, dark) * 3 : Math.Max(d, line * 2);
                o[i] = (byte)(e >= 28 ? 100 : e <= 8 ? 0 : (e - 8) * 5);
            }
            // Let the seam wander by one pixel.
            var s = new byte[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int i = y * w + x, c = vertical ? x : y; byte v = o[i];
                if (c > 0 && o[i - step] > v) v = o[i - step];
                if (c < len - 1 && o[i + step] > v) v = o[i + step];
                s[i] = v;
            }
            return s;
        }
    }

    /// <summary>Uses the face detector built into Windows to decide which way is up.</summary>
    public class Uprighter
    {
        readonly FaceDetector det;

        static T Wait<T>(IAsyncOperation<T> op)
        {
            while (op.Status == AsyncStatus.Started) System.Threading.Thread.Sleep(1);
            return op.GetResults();
        }

        static Windows.Storage.Streams.IBuffer ToBuffer(byte[] b)
        {
            using (var w = new Windows.Storage.Streams.DataWriter()) { w.WriteBytes(b); return w.DetachBuffer(); }
        }

        public Uprighter()
        {
            if (FaceDetector.IsSupported) det = Wait(FaceDetector.CreateAsync());
        }

        /// <summary>Sets Turns. Leaves the photo as scanned and flags it when faces give no clear answer.</summary>
        public double[] Apply(Bitmap work, double scale, PhotoBox b)
        {
            var sc = new double[4]; b.Turns = 0;
            if (det == null) { b.NeedsCheck = true; return sc; }
            using (var c = Cropper.Render(work, scale, b, 1000, false))
            {
                int w = c.Width, h = c.Height; var g = new byte[w * h]; var row = new byte[w * 3];
                var d = c.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, w * 3);
                    for (int x = 0; x < w; x++) g[y * w + x] = (byte)((row[x * 3] * 29 + row[x * 3 + 1] * 150 + row[x * 3 + 2] * 77) >> 8);
                }
                c.UnlockBits(d);
                for (int t = 0; t < 4; t++)
                {
                    using (var sb = SoftwareBitmap.CreateCopyFromBuffer(ToBuffer(g), BitmapPixelFormat.Gray8, w, h))
                    {
                        var faces = Wait(det.DetectFacesAsync(sb));
                        foreach (var f in faces) sc[t] += 1 + Math.Min(2.0, f.FaceBox.Width / 60.0);
                    }
                    var n = new byte[g.Length];                    // turn 90 degrees clockwise
                    for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) n[x * h + (h - 1 - y)] = g[y * w + x];
                    g = n; int z = w; w = h; h = z;
                }
            }
            int best = 0; for (int t = 1; t < 4; t++) if (sc[t] > sc[best]) best = t;
            double second = 0; for (int t = 0; t < 4; t++) if (t != best) second = Math.Max(second, sc[t]);
            if (sc[best] > 0 && sc[best] > second) b.Turns = best;
            if (sc[best] == 0 || second > sc[best] * 0.6) b.NeedsCheck = true;
            return sc;
        }
    }
}
