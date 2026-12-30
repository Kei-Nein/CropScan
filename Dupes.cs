using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace VibeScanner
{
    /// <summary>A small fingerprint of a photo, used to spot the same print scanned twice, whichever way up.</summary>
    public class Sig
    {
        public const int N = 40, W = 32, C = 10;      // full grid, compared window, coarse grid
        public float[] Px;                            // N x N brightness
        public float[][] Coarse = new float[4][];     // the four rotations, unit length
        public double Detail;

        public Sig(Bitmap thumb)
        {
            Px = Gray(thumb, N); var c = Gray(thumb, C);
            for (int r = 0; r < 4; r++) { Coarse[r] = Unit(c); c = Turn(c, C); }
            double m = Px.Average(x => (double)x); Detail = Math.Sqrt(Px.Average(x => (x - m) * (x - m)));
        }
        static float[] Gray(Bitmap b, int n)
        {
            using (var t = new Bitmap(n, n, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(t)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(b, new Rectangle(0, 0, n, n), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel); }
                var d = t.LockBits(new Rectangle(0, 0, n, n), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb); var row = new byte[n * 3]; var o = new float[n * n];
                for (int y = 0; y < n; y++) { Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, n * 3); for (int x = 0; x < n; x++) o[y * n + x] = row[x * 3] * 0.114f + row[x * 3 + 1] * 0.587f + row[x * 3 + 2] * 0.299f; }
                t.UnlockBits(d); return o;
            }
        }
        static float[] Turn(float[] a, int n) { var o = new float[n * n]; for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) o[x * n + n - 1 - y] = a[y * n + x]; return o; }
        static float[] Unit(float[] a) { double m = a.Average(x => (double)x), l = Math.Sqrt(a.Sum(x => (x - m) * (x - m))); if (l < 1e-6) l = 1; return a.Select(x => (float)((x - m) / l)).ToArray(); }
        static float Dot(float[] a, float[] b) { float s = 0; for (int i = 0; i < a.Length; i++) s += a[i] * b[i]; return s; }

        // Brightness (first half) and edges (second half) of one window, each unit length.
        static void Window(float[] p, int ox, int oy, float[] px, float[] ed)
        {
            double m = 0, l = 0, e = 0; for (int y = 0; y < W; y++) for (int x = 0; x < W; x++) m += p[(y + oy) * N + x + ox]; m /= W * W;
            for (int y = 0; y < W; y++) for (int x = 0; x < W; x++)
            {
                int q = (y + oy) * N + x + ox, i = y * W + x; float v = (float)(p[q] - m); px[i] = v; l += v * v;
                float gx = x + 1 < W ? p[q + 1] - p[q] : 0, gy = y + 1 < W ? p[q + N] - p[q] : 0; ed[i * 2] = gx; ed[i * 2 + 1] = gy; e += gx * gx + gy * gy;
            }
            float a = (float)(1 / Math.Sqrt(l + 1e-6)), b = (float)(1 / Math.Sqrt(e + 1e-6)); for (int i = 0; i < px.Length; i++) px[i] *= a; for (int i = 0; i < ed.Length; i++) ed[i] *= b;
        }

        /// <summary>0..1: how alike the fine detail is, allowing any quarter turn and slightly different crops.</summary>
        public static double Match(Sig a, Sig b, out double tone)
        {
            tone = 0; double best = 0; int mid = (N - W) / 2; float[] ap = null, ae = null; var t = b.Px;
            for (int r = 0; r < 4; r++)
            {
                if (r > 0) t = Turn(t, N); if (Dot(a.Coarse[0], b.Coarse[r]) < 0.75f) continue;
                if (ap == null) { ap = new float[W * W]; ae = new float[W * W * 2]; Window(a.Px, mid, mid, ap, ae); }
                var bp = new float[W * W]; var be = new float[W * W * 2];
                for (int dy = -3; dy <= 3; dy++) for (int dx = -3; dx <= 3; dx++) { Window(t, mid + dx, mid + dy, bp, be); double e = Dot(ae, be); if (e > best) { best = e; tone = Dot(ap, bp); } }
            }
            return best;
        }
    }
}
