using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CropScan
{
    public class ScannerInfo { public string Id, Name; public List<string> Also = new List<string>(); public bool Is(string id) { return Also.Concat(new[] { Id }).Contains(id, StringComparer.OrdinalIgnoreCase); }      // Also: other names Windows has for the same scanner
        public override string ToString() { return Name; } }
    /// <summary>What a scanner says it can do. Sizes in inches.</summary>
    public class ScannerCaps { public double BedW = 8.5, BedH = 11.7; public List<int> Dpi = new List<int>(); public bool Flatbed = true, Feeder, Duplex; }
    public class ScanSettings
    {
        public string Scanner = "", Source = "Flatbed", Size = "Full tray", Color = "Color", Format = "JPEG"; public bool Document, Deskew; public int Dpi = 600, Turns, Bright, Contrast;
        public RectangleF Area;      // inches; empty = the whole tray
    }

    /// <summary>The scanner side, separate so it can be replaced by a pretend scanner in tests.</summary>
    public interface IScanners { List<ScannerInfo> List(); ScannerCaps Caps(string id); List<string> Scan(string id, ScanSettings s, string folder); IDisposable Watch(Action<string> pressed); }

    [ComImport, Guid("2E9A5206-2360-49DF-9D9B-1762B4BEAE77"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface IWiaEvents { [DispId(1)] void OnEvent([MarshalAs(UnmanagedType.BStr)] string eventId, [MarshalAs(UnmanagedType.BStr)] string deviceId, [MarshalAs(UnmanagedType.BStr)] string itemId); }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public class WiaSink : IWiaEvents { public Action<string, string> Got; public void OnEvent(string e, string d, string i) { var g = Got; if (g != null) g(e, d); } }
    /// <summary>Listens for the scan button on any connected scanner, on a thread of its own, until disposed.</summary>
    public class ButtonWatch : IDisposable
    {
        public const string ScanButton = "{A6C5A715-8C6E-11D2-977A-0000F87A926F}"; public readonly ManualResetEvent Ready = new ManualResetEvent(false); public Exception Error; System.Windows.Forms.ApplicationContext ctx; System.Windows.Forms.Control pump;
        public ButtonWatch(Action<string> pressed)
        {
            WiaScanners.Run(() =>
            {
                object m = null; System.Runtime.InteropServices.ComTypes.IConnectionPoint cp = null; int cookie = 0;
                try
                {
                    pump = new System.Windows.Forms.Control(); pump.CreateControl(); var h = pump.Handle; ctx = new System.Windows.Forms.ApplicationContext(); dynamic dm = WiaScanners.New("WIA.DeviceManager"); m = dm;
                    var g = typeof(IWiaEvents).GUID; ((System.Runtime.InteropServices.ComTypes.IConnectionPointContainer)m).FindConnectionPoint(ref g, out cp);
                    cp.Advise(new WiaSink { Got = (e, d) => { if (string.Equals(e, ScanButton, StringComparison.OrdinalIgnoreCase)) pressed(d); } }, out cookie); dm.RegisterEvent(ScanButton, "*");
                }
                catch (Exception ex) { Error = ex; Ready.Set(); return; }
                Ready.Set(); System.Windows.Forms.Application.Run(ctx);
                try { dynamic dm = m; dm.UnregisterEvent(ScanButton, "*"); cp.Unadvise(cookie); } catch (Exception) { }
                pump.Dispose();
            });
        }
        public void Dispose() { if (Ready.WaitOne(2000) && Error == null) try { pump.BeginInvoke((Action)(() => ctx.ExitThread())); } catch (InvalidOperationException) { } }
    }

    /// <summary>Scanners through Windows Image Acquisition, which every scanner driver for Windows supports.</summary>
    public class WiaScanners : IScanners
    {
        const string Bmp = "{B96B3CAB-0728-11D3-9D7B-0000F81EF32E}";
        internal static dynamic New(string n) { var t = Type.GetTypeFromProgID(n); if (t == null) throw new InvalidOperationException("Windows' scanner support is not available on this PC."); return Activator.CreateInstance(t); }
        static dynamic Prop(dynamic o, int id) { foreach (dynamic p in o.Properties) if ((int)p.PropertyID == id) return p; return null; }
        static int Int(dynamic o, int id, int no) { try { dynamic p = Prop(o, id); return p == null ? no : Convert.ToInt32(p.Value); } catch (Exception) { return no; } }
        static bool Put(dynamic o, int id, int v) { try { dynamic p = Prop(o, id); if (p == null) return false; if (Convert.ToInt32(p.Value) != v) p.Value = v; return true; } catch (COMException) { return false; } catch (ArgumentException) { return false; } }

        public List<ScannerInfo> List()
        {
            var l = new List<Tuple<ScannerInfo, string, bool>>(); dynamic m = New("WIA.DeviceManager");
            foreach (dynamic d in m.DeviceInfos)
            {
                int t = Convert.ToInt32(d.Type); if (t != 1 && t != 65535) continue; string id = d.DeviceID, name = "Scanner", port = ""; foreach (dynamic p in d.Properties) { int k = p.PropertyID; if (k == 7) name = Convert.ToString(p.Value); if (k == 6) port = Convert.ToString(p.Value); }
                var g = Regex.Match(port + " " + id, "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.IgnoreCase); l.Add(Tuple.Create(new ScannerInfo { Id = id, Name = name }, g.Success ? g.Value.ToLowerInvariant() : id, id.IndexOf("Escl", StringComparison.OrdinalIgnoreCase) >= 0));
            }
            // A network scanner can be listed twice; the eSCL entry offers more resolutions.
            return l.GroupBy(x => x.Item2).Select(x => { var o = x.OrderByDescending(y => y.Item3).Select(y => y.Item1).ToList(); o[0].Also = o.Skip(1).Select(y => y.Id).ToList(); return o[0]; }).ToList();
        }
        public IDisposable Watch(Action<string> pressed) { return new ButtonWatch(pressed); }
        static dynamic Connect(string id)
        {
            dynamic m = New("WIA.DeviceManager"); foreach (dynamic d in m.DeviceInfos) if ((string)d.DeviceID == id) return d.Connect(); throw new InvalidOperationException("That scanner is no longer connected.");
        }
        public ScannerCaps Caps(string id)
        {
            dynamic dev = Connect(id), it = dev.Items[1]; var c = new ScannerCaps(); int w = Int(dev, 3074, 0), h = Int(dev, 3075, 0); if (w > 500 && h > 500) { c.BedW = w / 1000.0; c.BedH = h / 1000.0; }
            int f = Int(dev, 3086, 2); c.Feeder = (f & 1) != 0; c.Duplex = (f & 4) != 0; c.Flatbed = (f & 2) != 0 || !c.Feeder;
            var usual = new[] { 75, 100, 150, 200, 300, 400, 600, 800, 1200, 2400, 4800 }; dynamic r = Prop(it, 6147);
            try { int st = Convert.ToInt32(r.SubType); if (st == 1) { int lo = r.SubTypeMin, hi = r.SubTypeMax, by = Math.Max(1, (int)r.SubTypeStep); c.Dpi = usual.Where(x => x >= lo && x <= hi && (x - lo) % by == 0).ToList(); } else foreach (object v in r.SubTypeValues) c.Dpi.Add(Convert.ToInt32(v)); } catch (Exception) { }
            if (c.Dpi.Count == 0) c.Dpi.AddRange(new[] { 100, 200, 300, 600 }); c.Dpi = c.Dpi.Distinct().OrderBy(x => x).ToList(); return c;
        }
        static void Level(dynamic it, int id, int v) { if (v == 0) { Put(it, id, 0); return; } int lo = -1000, hi = 1000; try { dynamic p = Prop(it, id); lo = p.SubTypeMin; hi = p.SubTypeMax; } catch (Exception) { } Put(it, id, v < 0 ? (int)(-v / 100.0 * lo) : (int)(v / 100.0 * hi)); }

        public List<string> Scan(string id, ScanSettings s, string folder)
        {
            dynamic dev = Connect(id); var res = new List<string>(); bool feed = s.Source != "Flatbed"; Put(dev, 3088, s.Source == "Flatbed" ? 2 : s.Source == "Feeder, both sides" ? 5 : 1); if (feed) Put(dev, 3096, 1);
            dynamic it = dev.Items[1], ui = New("WIA.CommonDialog");
            int type = s.Color == "Color" ? 3 : s.Color == "Grayscale" ? 2 : 0, bits = type == 3 ? 24 : type == 2 ? 8 : 1; Put(it, 6146, type == 3 ? 1 : type == 2 ? 2 : 4); Put(it, 4103, type); Put(it, 4104, bits);
            if (!Put(it, 6147, s.Dpi) | !Put(it, 6148, s.Dpi)) throw new InvalidOperationException("The scanner didn't accept " + s.Dpi + " dpi. Pick another resolution.");
            double bw = Int(dev, 3074, 8500) / 1000.0, bh = Int(dev, 3075, 11700) / 1000.0; var a = s.Area.IsEmpty ? new RectangleF(0, 0, (float)bw, (float)bh) : s.Area;
            Put(it, 6149, 0); Put(it, 6150, 0);
            Size1(it, 6151, (int)Math.Round(a.Width * s.Dpi)); Size1(it, 6152, (int)Math.Round(a.Height * s.Dpi)); Put(it, 6149, (int)Math.Round(a.X * s.Dpi)); Put(it, 6150, (int)Math.Round(a.Y * s.Dpi));
            Size1(it, 6151, (int)Math.Round(a.Width * s.Dpi)); Size1(it, 6152, (int)Math.Round(a.Height * s.Dpi));      // again: some drivers shrink the size when the position is set
            if (Int(it, 6151, 0) < a.Width * s.Dpi * 0.97 - 8 || Int(it, 6152, 0) < a.Height * s.Dpi * 0.97 - 8) throw new InvalidOperationException("The scanner can't scan that whole area. Pick another size.");
            Level(it, 6154, s.Bright); Level(it, 6155, s.Contrast);
            for (int n = 0; n < (feed ? 500 : 1); n++)
            {
                dynamic img; try { img = ui.ShowTransfer(it, Bmp, true); } catch (COMException ex) { if (feed && n > 0 && (uint)ex.ErrorCode == 0x80210003) break; throw; }
                if (img == null) break; string f = Path.Combine(folder, "vs-" + Guid.NewGuid().ToString("N") + ".bmp"); img.SaveFile(f); res.Add(f); Marshal.FinalReleaseComObject((object)img);
            }
            return res;
        }
        static void Size1(dynamic it, int id, int v) { int hi = v; try { hi = Convert.ToInt32(Prop(it, id).SubTypeMax); } catch (Exception) { } if (!Put(it, id, Math.Min(v, hi))) throw new InvalidOperationException("The scanner didn't accept that size. Pick another size."); }

        /// <summary>WIA needs its own kind of thread. The result comes back on whatever thread done uses.</summary>
        public static void Run(Action a) { var t = new Thread(() => { a(); GC.Collect(); GC.WaitForPendingFinalizers(); }) { IsBackground = true }; t.SetApartmentState(ApartmentState.STA); t.Start(); }
        public static string Explain(Exception e)
        {
            var c = e as COMException; if (c == null) return e.Message;
            switch ((uint)c.ErrorCode)
            {
                case 0x80210006: return "The scanner is in use by another program, such as Epson Scan 2. Close that program and try again.";
                case 0x80210005: case 0x8021000A: case 0x80210015: return "The scanner isn't answering. Check that it's on and connected, then try again.";
                case 0x80210001: return "The scanner reported an error. Turn it off and on, then try again.";
                case 0x80210002: return "Paper is jammed in the scanner.";
                case 0x80210003: return "There is no paper in the feeder.";
                case 0x80210007: return "The scanner is still warming up. Try again in a moment.";
                case 0x80210016: return "The scanner's cover is open.";
                case 0x80210064: return "";      // cancelled
            }
            return "The scan didn't work: " + c.Message;
        }
    }

    /// <summary>Turns the raw scan into the file you asked for.</summary>
    public static class ScanFile
    {
        public static string Ext(string format) { return format == "PNG" ? ".png" : format == "TIFF" ? ".tif" : format == "PDF" ? ".pdf" : ".jpg"; }
        public static string NewName(string dir, string ext) { for (int i = 0; ; i++) { string n = Path.Combine(dir, "img" + DateTime.Now.AddMilliseconds(i * 10).ToString("yyyyMMdd_HHmmssff")); if (Directory.GetFiles(dir, Path.GetFileName(n) + ".*").Length == 0) return n + ext; } }

        /// <summary>How far the page is tilted, in degrees; 0 if there is no clear answer.</summary>
        public static double Skew(Bitmap b)
        {
            double z = Math.Min(1, 1100.0 / Math.Max(b.Width, b.Height)); int w = Math.Max(8, (int)(b.Width * z)), h = Math.Max(8, (int)(b.Height * z)); var px = new byte[w * h]; 
            using (var s = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(s)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(b, new Rectangle(0, 0, w, h), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel); }
                var d = s.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb); var row = new byte[w * 3]; for (int y = 0; y < h; y++) { Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, row.Length); for (int x = 0; x < w; x++) px[y * w + x] = (byte)((row[x * 3] * 29 + row[x * 3 + 1] * 150 + row[x * 3 + 2] * 77) >> 8); } s.UnlockBits(d);
            }
            var pt = new List<Point>(); int m = Math.Max(3, w / 60); for (int y = m; y < h - m; y++) for (int x = m; x < w - m; x++) if (px[y * w + x] - px[(y + 1) * w + x] > 35) pt.Add(new Point(x, y));
            if (pt.Count < 300) return 0; if (pt.Count > 60000) { int k = pt.Count / 60000 + 1; pt = pt.Where((p, i) => i % k == 0).ToList(); }
            Func<double, double> score = a => { double t = Math.Tan(a * Math.PI / 180), s = 0; var c = new int[h + w]; foreach (var p in pt) { int q = (int)Math.Round(p.Y - (p.X - w / 2) * t) + w / 2; if (q >= 0 && q < c.Length) c[q]++; } foreach (int v in c) s += (double)v * v; return s; };
            double best = 0, top = 0, sum = 0; int n = 0; for (double a = -10; a <= 10.001; a += 0.25) { double s = score(a); sum += s; n++; if (s > top) { top = s; best = a; } }
            if (top < 1.35 * sum / n || Math.Abs(best) > 9.8) return 0; double mid = best; for (double a = mid - 0.25; a <= mid + 0.25; a += 0.05) { double s = score(a); if (s > top) { top = s; best = a; } } return best;
        }

        public static string Finish(string raw, ScanSettings s, string outFile)
        {
            Bitmap b = new Bitmap(raw);
            try
            {
                if (s.Deskew)
                {
                    double a = Skew(b); if (Math.Abs(a) >= 0.1)
                    {
                        var o = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb); using (var g = Graphics.FromImage(o)) { g.Clear(Color.White); g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.TranslateTransform(b.Width / 2f, b.Height / 2f); g.RotateTransform((float)-a); g.TranslateTransform(-b.Width / 2f, -b.Height / 2f); g.DrawImage(b, new Rectangle(0, 0, b.Width, b.Height), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel); }
                        b.Dispose(); b = o;
                    }
                }
                if (s.Turns % 4 != 0) b.RotateFlip(s.Turns % 4 == 1 ? RotateFlipType.Rotate90FlipNone : s.Turns % 4 == 2 ? RotateFlipType.Rotate180FlipNone : RotateFlipType.Rotate270FlipNone);
                if (s.Color == "Black & white" && b.PixelFormat != PixelFormat.Format1bppIndexed) { var o = b.Clone(new Rectangle(0, 0, b.Width, b.Height), PixelFormat.Format1bppIndexed); b.Dispose(); b = o; }      // some scanners send gray instead
                b.SetResolution(s.Dpi, s.Dpi); string tmp = outFile + ".part";
                if (s.Format == "PNG") b.Save(tmp, ImageFormat.Png); else if (s.Format == "TIFF") b.Save(tmp, ImageFormat.Tiff);
                else
                {
                    var enc = ImageCodecInfo.GetImageEncoders().First(e => e.MimeType == "image/jpeg"); using (var ps = new EncoderParameters(1)) { ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L); if (s.Format != "PDF") b.Save(tmp, enc, ps); else using (var c = b.PixelFormat == PixelFormat.Format24bppRgb ? null : To24(b)) using (var ms = new MemoryStream()) { (c ?? b).Save(ms, enc, ps); Pdf(ms.ToArray(), b.Width, b.Height, s.Dpi, tmp); } }
                }
                File.Move(tmp, outFile); return outFile;
            }
            finally { b.Dispose(); }
        }
        static Bitmap To24(Bitmap b) { var o = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb); using (var g = Graphics.FromImage(o)) g.DrawImage(b, new Rectangle(0, 0, b.Width, b.Height), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel); return o; }
        /// <summary>A one-page PDF holding the scanned picture at its real size.</summary>
        static void Pdf(byte[] jpg, int w, int h, int dpi, string file)
        {
            var I = System.Globalization.CultureInfo.InvariantCulture; string pw = (w * 72.0 / dpi).ToString("0.##", I), ph = (h * 72.0 / dpi).ToString("0.##", I), draw = "q " + pw + " 0 0 " + ph + " 0 0 cm /I Do Q"; var at = new List<long>();
            using (var f = File.Create(file))
            {
                Action<string> t = x => { var y = Encoding.ASCII.GetBytes(x); f.Write(y, 0, y.Length); }; Action<string> obj = x => { at.Add(f.Position); t(at.Count + " 0 obj\n" + x); };
                t("%PDF-1.4\n"); obj("<</Type/Catalog/Pages 2 0 R>>\nendobj\n"); obj("<</Type/Pages/Kids[3 0 R]/Count 1>>\nendobj\n"); obj("<</Type/Page/Parent 2 0 R/MediaBox[0 0 " + pw + " " + ph + "]/Contents 4 0 R/Resources<</XObject<</I 5 0 R>>>>>>\nendobj\n"); obj("<</Length " + draw.Length + ">>stream\n" + draw + "\nendstream\nendobj\n");
                obj("<</Type/XObject/Subtype/Image/Width " + w + "/Height " + h + "/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/DCTDecode/Length " + jpg.Length + ">>stream\n"); f.Write(jpg, 0, jpg.Length); t("\nendstream\nendobj\n");
                long x0 = f.Position; t("xref\n0 6\n0000000000 65535 f \n"); foreach (var p in at) t(p.ToString("0000000000") + " 00000 n \n"); t("trailer<</Size 6/Root 1 0 R>>\nstartxref\n" + x0 + "\n%%EOF\n");
            }
        }
    }
}
