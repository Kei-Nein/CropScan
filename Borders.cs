using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace VibeScanner
{
    /// <summary>Trims white print borders, and the little corner holders used in albums, off a photo's box.</summary>
    public static class Borders
    {
        class View { public int W, H; public float[] L, S; }     // brightness and colourfulness
        static View Look(Bitmap src, double scale, PhotoBox b)
        {
            using (var o = Cropper.Render(src, scale, b, 0, false))
            {
                var v = new View { W = o.Width, H = o.Height, L = new float[o.Width * o.Height], S = new float[o.Width * o.Height] }; var d = o.LockBits(new Rectangle(0, 0, v.W, v.H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb); var row = new byte[v.W * 3];
                for (int y = 0; y < v.H; y++) { Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, row.Length); for (int x = 0; x < v.W; x++) { int B = row[x * 3], G = row[x * 3 + 1], R = row[x * 3 + 2], i = y * v.W + x; v.L[i] = B * 0.114f + G * 0.587f + R * 0.299f; v.S[i] = Math.Max(R, Math.Max(G, B)) - Math.Min(R, Math.Min(G, B)); } }
                o.UnlockBits(d); return v;
            }
        }
        // side 0 top, 1 right, 2 bottom, 3 left; d = depth from that edge, t = position along it
        static int At(View v, int side, int d, int t) { return side == 0 ? d * v.W + t : side == 2 ? (v.H - 1 - d) * v.W + t : side == 3 ? t * v.W + d : t * v.W + v.W - 1 - d; }
        static float Median(List<float> l) { l.Sort(); return l[l.Count / 2]; }

        class Edge { public int Depth; public float Paper; public bool Sharp; }
        static Edge Side(View v, int side, double dpi)
        {
            int along = side % 2 == 0 ? v.W : v.H, deep = side % 2 == 0 ? v.H : v.W, max = (int)(deep * 0.45), a = along * 15 / 100, z = along * 85 / 100, step = Math.Max(1, (z - a) / 220); var none = new Edge(); if (max < 8 || z - a < 20) return none;
            float paper = 0, sat = 0; for (int d = 0; d < Math.Min(max, dpi * 0.12); d++) { var l = new List<float>(); var s = new List<float>(); for (int t = a; t < z; t += step) { l.Add(v.L[At(v, side, d, t)]); s.Add(v.S[At(v, side, d, t)]); } float m = Median(l); if (m > paper) { paper = m; sat = Median(s); } }
            if (paper < 165 || sat > 62) return none;
            Func<int, double> f = d => { int ok = 0, n = 0; for (int t = a; t < z; t += step) { n++; int i = At(v, side, d, t); if (v.L[i] >= paper - 30 && v.S[i] < 75) ok++; } return (double)ok / n; };
            int last = -1, miss = 0, first = (int)(dpi * 0.1); for (int d = 0; d < max; d++) { if (f(d) >= 0.86) { last = d; miss = 0; } else if (f(d) >= 0.62) { }      // writing on the border
                else if (++miss > (d < first ? 6 : 2)) break; }
            if (last < 0) return none; if (last >= max - 3) return none;      // never ends: a white sky or wall, not a border
            int q = Math.Min(deep - 1, last + (int)Math.Max(4, dpi * 0.035)); return new Edge { Depth = last + 1, Paper = paper, Sharp = f(q) < 0.62 };
        }
        static PhotoBox Cut(PhotoBox b, double top, double right, double bottom, double left)
        {
            double a = b.Angle * Math.PI / 180, mx = (left - right) / 2, my = (top - bottom) / 2; var o = ScanCanvas.Copy(b); o.W -= left + right; o.H -= top + bottom; o.Cx += mx * Math.Cos(a) - my * Math.Sin(a); o.Cy += mx * Math.Sin(a) + my * Math.Cos(a); return o;
        }

        static PhotoBox White(View v, double scale, double dpi, PhotoBox b, bool any = false)
        {
            var e = Enumerable.Range(0, 4).Select(i => Side(v, i, dpi)).ToArray(); var on = e.Select(x => x.Depth >= dpi * 0.03 && x.Sharp).ToArray(); int n = on.Count(x => x);
            bool pair = n == 2 && e.Where((x, i) => on[i]).Max(x => x.Depth) < 1.6 * e.Where((x, i) => on[i]).Min(x => x.Depth) + 3;
            for (int i = 0; i < 4; i++) if (!(on[i] && (n >= 3 || pair || any)) && !(e[i].Depth > 0 && e[i].Paper > 232 && e[i].Depth <= dpi * 0.13 && e[i].Sharp)) e[i].Depth = 0;
            if (e.All(x => x.Depth == 0)) return null; var c = e.Select(x => x.Depth == 0 ? 0 : (x.Depth + dpi * 0.012) * scale).ToArray(); return Cut(b, c[0], c[1], c[2], c[3]);
        }

        class Holder { public double Leg, Tone, Score; }
        static Holder Corner(View v, int k, double dpi)
        {
            bool r = k == 1 || k == 2, bt = k >= 2; int lim = (int)Math.Min(dpi * 0.95, Math.Min(v.W, v.H) * 0.3); Func<int, int, float> px = (x, y) => v.L[(bt ? v.H - 1 - y : y) * v.W + (r ? v.W - 1 - x : x)]; Holder best = null;
            for (int L = (int)(dpi * 0.12); L < lim * 0.8; L += 2)
            {
                double s = 0, s2 = 0; int n = 0; for (int y = 2; y < L * 0.88; y += 2) for (int x = 2; x + y < L * 0.88; x += 2) { double p = px(x, y); s += p; s2 += p * p; n++; } if (n < 12) continue; double m = s / n, sd = Math.Sqrt(Math.Max(0, s2 / n - m * m)); if (sd > 20) continue;
                int up = 0, dn = 0, c = 0; double gap = 0; for (int t = 3; t < L - 3; t += 2) { int x = t, y = L - t, g = Math.Max(3, (int)(dpi * 0.02)); double i = px(Math.Max(0, x - g), Math.Max(0, y - g)), o = px(x + g, y + g); c++; gap += o - i; if (o - i > 22) up++; else if (o - i < -22) dn++; } if (c < 5) continue;
                double hit = Math.Max(up, dn) / (double)c; if (hit < 0.8) continue; double score = hit * Math.Abs(gap / c); if (best == null || score > best.Score) best = new Holder { Leg = L, Tone = m, Score = score };
            }
            return best;
        }
        static PhotoBox Holders(View v, double scale, double dpi, PhotoBox b)
        {
            var h = Enumerable.Range(0, 4).Select(i => Corner(v, i, dpi)).ToArray(); var got = h.Where(x => x != null).ToList(); if (got.Count < 3) return null;
            double tone = got.OrderBy(x => x.Tone).ElementAt(got.Count / 2).Tone; got = got.Where(x => Math.Abs(x.Tone - tone) < 40).ToList(); if (got.Count < (tone < 75 ? 3 : 4)) return null; double leg = got.OrderBy(x => x.Leg).ElementAt(got.Count / 2).Leg; got = got.Where(x => x.Leg > leg * 0.5 && x.Leg < leg * 1.8).ToList(); if (got.Count < 3) return null;
            double c = (got.Max(x => x.Leg) / 2 + dpi * 0.02) * scale; if (c * 2 > Math.Min(b.W, b.H) * 0.3) return null; return Cut(b, c, c, c, c);
        }

        /// <summary>White-framed prints lying on a darker page, such as an album leaf. Boxes hold just the picture inside the frame.</summary>
        static List<PhotoBox> Frames(WorkImage im, Bitmap src)
        {
            var l = Frames(im, src, 178, 48); foreach (var f in Frames(im, src, 150, 75)) if (!l.Any(o => Holds(o, f) || Holds(f, o))) l.Add(f); return l;      // white paper first, then yellowed paper
        }
        static List<PhotoBox> Frames(WorkImage im, Bitmap src, int bright, int tint)
        {
            int n = im.W * im.H; var m = new bool[n]; var p = im.Px; for (int i = 0, k = 0; i < n; i++, k += 3) { int lo = Math.Min(p[k], Math.Min(p[k + 1], p[k + 2])), hi = Math.Max(p[k], Math.Max(p[k + 1], p[k + 2])); m[i] = lo >= bright && hi - lo < tint; }
            var res = new List<PhotoBox>(); double d = im.Dpi, s = im.Scale;
            foreach (var c in Detector.Components(m, im.W, im.H, (int)(0.12 * d * d)))
            {
                int x0 = c.Min(i => i % im.W), x1 = c.Max(i => i % im.W); int y0 = c.Min(i => i / im.W), y1 = c.Max(i => i / im.W); if (Math.Min(x1 - x0, y1 - y0) < 1.1 * d || (x1 - x0) * (double)(y1 - y0) > n * 0.8) continue;
                var r = Detector.MinRect(Detector.Hull(c, im.W)); if (Math.Min(r.W, r.H) < 1.1 * d || Math.Abs(r.Angle) > 20) continue; r.Cx *= s; r.Cy *= s; r.W *= s; r.H *= s;
                var v = Look(src, s, r); var e = Enumerable.Range(0, 4).Select(i => Side(v, i, d)).ToArray(); var ok = e.Select(x => x.Depth >= d * 0.03 && x.Depth < d * 0.9 && x.Sharp).ToArray();
                // A side may be missing only where the print runs off the edge of the scan.
                double an = r.Angle * Math.PI / 180, near = 0.15 * d * s; if (!(ok[0] || ok[2]) || !(ok[1] || ok[3])) continue;
                bool bad = false; for (int i = 0; i < 4; i++) if (!ok[i]) { double u = i == 1 ? r.W / 2 : i == 3 ? -r.W / 2 : 0, w = i == 0 ? -r.H / 2 : i == 2 ? r.H / 2 : 0, X = r.Cx + u * Math.Cos(an) - w * Math.Sin(an), Y = r.Cy + u * Math.Sin(an) + w * Math.Cos(an); if (X > near && Y > near && X < im.FullW - near && Y < im.FullH - near) bad = true; } if (bad) continue;
                var t = White(v, s, d, r); if (t != null && Math.Min(t.W, t.H) > 0.9 * d * s && t.W * t.H > r.W * r.H * 0.4) { for (int k = 0; k < 2; k++) { var u = White(Look(src, s, t), s, d, t, true); if (u == null || u.W * u.H < t.W * t.H * 0.75) break; t = u; } res.Add(t); }
            }
            return res;
        }
        static bool Holds(PhotoBox b, PhotoBox p) { var q = Geo.ToPhoto(b, p.Cx, p.Cy); return q.X > 0 && q.Y > 0 && q.X < 1 && q.Y < 1; }

        public class Result { public PhotoBox Old, New; public int What; }      // What: 1 white border, 2 corner holders, 4 framed print on a page
        /// <summary>Tidies every photo on a scan. Photos that need nothing come back with New == null; extra photos found on a page have Old == null.</summary>
        public static List<Result> Tidy(WorkImage im, Bitmap src, List<PhotoBox> boxes)
        {
            var frames = Frames(im, src); var used = new HashSet<PhotoBox>(); var res = new List<Result>();
            foreach (var b in boxes)
            {
                var own = frames.Where(f => (Holds(b, f) || Holds(f, b)) && f.W * f.H < b.W * b.H * 1.3).OrderByDescending(f => f.W * f.H).ToList();
                if (own.Count == 1 && own[0].W * own[0].H < b.W * b.H * 0.4) own.Clear();      // a small framed print in a bigger picture
                own.RemoveAll(f => used.Contains(f)); if (own.Count == 1 && own[0].W * own[0].H > b.W * b.H * 0.98) own.Clear(); bool many = own.Count > 1;
                if (own.Count == 0) { int w; var t = Trim(src, im.Scale, im.Dpi, b, out w); res.Add(new Result { Old = b, New = t, What = w }); continue; }
                for (int i = 0; i < own.Count; i++)
                {
                    used.Add(own[i]); var o = ScanCanvas.Copy(b); o.Cx = own[i].Cx; o.Cy = own[i].Cy; o.W = own[i].W; o.H = own[i].H; o.Angle = own[i].Angle; if (many) o.NeedsCheck = true;
                    if (Math.Abs(o.W - b.W) < 12 && Math.Abs(o.H - b.H) < 12 && !many) { res.Add(new Result { Old = b }); continue; }
                    if (i > 0) { o.People = o.Notes = ""; o.Faces = b.Faces.Where(f => f.Known && Geo.Shows(o, f)).Select(f => f.Copy()).ToList(); o.NotDup.Clear(); } res.Add(new Result { Old = i == 0 ? b : null, New = o, What = 4 });
                }
            }
            return res;
        }

        /// <summary>Returns a tighter box, or null if there was nothing to trim. what: 1 = white border, 2 = corner holders.</summary>
        public static PhotoBox Trim(Bitmap src, double scale, double dpi, PhotoBox box, out int what)
        {
            what = 0; var b = box; if (Math.Min(b.W, b.H) / scale < 60) return null;
            for (int i = 0; i < 3; i++) { var t = White(Look(src, scale, b), scale, dpi, b); if (t == null || t.W < box.W * 0.5 || t.H < box.H * 0.5) break; b = t; what |= 1; }
            var c = Holders(Look(src, scale, b), scale, dpi, b); if (c != null) { b = c; what |= 2; }
            return what == 0 ? null : b;
        }
    }
}
