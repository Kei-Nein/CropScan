using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Windows.AI.MachineLearning;

namespace VibeScanner
{
    /// <summary>A face on a scan. Position is in full-resolution scan pixels, so it survives cropping and rotating.</summary>
    public class Face
    {
        public double X, Y, Size; public float[] Print;     // Print: 128 numbers describing the face, unit length
        public string Name, Suggest; public bool Auto;      // Auto: the program filled the name in
        public HashSet<string> No = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool Known { get { return !string.IsNullOrEmpty(Name) && !Auto; } }
        public Face Copy() { var f = (Face)MemberwiseClone(); f.No = new HashSet<string>(No, StringComparer.OrdinalIgnoreCase); return f; }
    }

    /// <summary>Finds faces (YuNet) and turns each into a comparable print (SFace). Runs on this PC through Windows ML.</summary>
    public class FaceEngine
    {
        readonly LearningModelSession det, rec;
        public static string Folder { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "models"); } }
        public static bool Available { get { return File.Exists(Path.Combine(Folder, "face_detection_yunet_2023mar.onnx")) && File.Exists(Path.Combine(Folder, "face_recognition_sface_2021dec.onnx")); } }

        public FaceEngine()
        {
            var cpu = new LearningModelDevice(LearningModelDeviceKind.Cpu);
            det = new LearningModelSession(LearningModel.LoadFromFilePath(Path.Combine(Folder, "face_detection_yunet_2023mar.onnx")), cpu);
            rec = new LearningModelSession(LearningModel.LoadFromFilePath(Path.Combine(Folder, "face_recognition_sface_2021dec.onnx")), cpu);
        }

        class Hit { public float Score, X, Y, W, H; public PointF[] K = new PointF[5]; }

        static float[] Tensor(Bitmap b, bool rgb)
        {
            int w = b.Width, h = b.Height, n = w * h; var o = new float[n * 3]; var row = new byte[w * 3];
            var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, w * 3);
                for (int x = 0; x < w; x++) for (int c = 0; c < 3; c++) o[(rgb ? 2 - c : c) * n + y * w + x] = row[x * 3 + c];
            }
            b.UnlockBits(d); return o;
        }
        static Dictionary<string, float[]> Run(LearningModelSession s, float[] data, int size)
        {
            var bind = new LearningModelBinding(s);
            bind.Bind(s.Model.InputFeatures[0].Name, TensorFloat.CreateFromArray(new List<long> { 1, 3, size, size }, data));
            var r = s.Evaluate(bind, "x"); var o = new Dictionary<string, float[]>();
            foreach (var kv in r.Outputs) { var v = ((TensorFloat)kv.Value).GetAsVectorView(); o[kv.Key] = v.ToArray(); }
            return o;
        }

        // Looks at one square window of the photo, scaled to the 640 pixels the model expects.
        void Detect(Bitmap b, RectangleF win, List<Hit> hits)
        {
            const int N = 640; float k = N / win.Width;
            using (var t = new Bitmap(N, N, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(t)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(b, new RectangleF(-win.X * k, -win.Y * k, b.Width * k, b.Height * k), new RectangleF(0, 0, b.Width, b.Height), GraphicsUnit.Pixel); }
                var o = Run(det, Tensor(t, false), N);
                foreach (int s in new[] { 8, 16, 32 })
                {
                    int m = N / s; float[] cls = o["cls_" + s], obj = o["obj_" + s], box = o["bbox_" + s], kps = o["kps_" + s];
                    for (int i = 0; i < m * m; i++)
                    {
                        float sc = (float)Math.Sqrt(Math.Max(0, Math.Min(1, cls[i])) * Math.Max(0, Math.Min(1, obj[i]))); if (sc < 0.75f) continue;
                        int r = i / m, c = i % m; float w = (float)Math.Exp(box[i * 4 + 2]) * s, h = (float)Math.Exp(box[i * 4 + 3]) * s;
                        var f = new Hit { Score = sc, W = w / k, H = h / k, X = ((c + box[i * 4]) * s) / k + win.X, Y = ((r + box[i * 4 + 1]) * s) / k + win.Y };
                        for (int q = 0; q < 5; q++) f.K[q] = new PointF((kps[i * 10 + q * 2] + c) * s / k + win.X, (kps[i * 10 + q * 2 + 1] + r) * s / k + win.Y);
                        hits.Add(f);
                    }
                }
            }
        }

        static readonly PointF[] Std = { new PointF(38.2946f, 51.6963f), new PointF(73.5318f, 51.5014f), new PointF(56.0252f, 71.7366f), new PointF(41.5493f, 92.3655f), new PointF(70.7299f, 92.2041f) };

        float[] Print(Bitmap b, Hit f)
        {
            // Best move + turn + zoom taking the eyes, nose and mouth to their standard places.
            double mx = f.K.Average(p => p.X), my = f.K.Average(p => p.Y), sx = Std.Average(p => p.X), sy = Std.Average(p => p.Y), a = 0, c = 0, n = 0;
            for (int i = 0; i < 5; i++) { double x = f.K[i].X - mx, y = f.K[i].Y - my, u = Std[i].X - sx, v = Std[i].Y - sy; a += x * u + y * v; c += x * v - y * u; n += x * x + y * y; }
            if (n < 1e-6) return null; a /= n; c /= n;
            using (var t = new Bitmap(112, 112, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(t)) using (var m = new Matrix((float)a, (float)c, (float)-c, (float)a, (float)(sx - a * mx + c * my), (float)(sy - c * mx - a * my)))
                { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.Transform = m; g.DrawImage(b, new Rectangle(0, 0, b.Width, b.Height), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel); }
                var v = Run(rec, Tensor(t, true), 112).Values.First(); double l = Math.Sqrt(v.Sum(q => (double)q * q)); if (l < 1e-6) return null;
                return v.Select(q => (float)(q / l)).ToArray();
            }
        }

        /// <summary>All faces in one photo. src is a reduced scan, scale = full-resolution pixels per src pixel.</summary>
        public List<Face> Find(Bitmap src, double scale, PhotoBox box)
        {
            var res = new List<Face>();
            using (var b = Cropper.Render(src, scale, box, 0, true))
            {
                var hits = new List<Hit>(); float side = Math.Max(b.Width, b.Height);
                Detect(b, new RectangleF((b.Width - side) / 2, (b.Height - side) / 2, side, side), hits);
                // Group pictures: look again closer up for small faces.
                if (side > 760)
                {
                    float w = Math.Max(640, side * 0.56f); int nx = b.Width > w ? 2 : 1, ny = b.Height > w ? 2 : 1;
                    for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++) Detect(b, new RectangleF(nx == 1 ? (b.Width - w) / 2 : x * (b.Width - w), ny == 1 ? (b.Height - w) / 2 : y * (b.Height - w), w, w), hits);
                }
                var keep = new List<Hit>();
                foreach (var h in hits.OrderByDescending(h => h.Score))
                {
                    if (h.X < 0 || h.Y < 0 || h.X > b.Width || h.Y > b.Height || h.W < 16) continue;
                    if (keep.Any(k => Math.Abs(k.X - h.X) < (k.W + h.W) * 0.3 && Math.Abs(k.Y - h.Y) < (k.H + h.H) * 0.3)) continue;
                    keep.Add(h);
                }
                foreach (var h in keep)
                {
                    var p = Print(b, h); if (p == null) continue; var q = Geo.ToScan(box, h.X / b.Width, h.Y / b.Height);
                    res.Add(new Face { X = q.X, Y = q.Y, Size = Math.Max(h.W, h.H) * scale, Print = p });
                }
            }
            return res;
        }
    }

    /// <summary>Converts between scan pixels and 0..1 positions on the finished, upright photo.</summary>
    public static class Geo
    {
        public static PointF ToPhoto(PhotoBox b, double x, double y)
        {
            double a = b.Angle * Math.PI / 180, dx = x - b.Cx, dy = y - b.Cy, u = (dx * Math.Cos(a) + dy * Math.Sin(a)) / b.W, v = (-dx * Math.Sin(a) + dy * Math.Cos(a)) / b.H;
            for (int i = ((b.Turns % 4) + 4) % 4; i > 0; i--) { double t = u; u = -v; v = t; }
            return new PointF((float)(u + 0.5), (float)(v + 0.5));
        }
        public static PointF ToScan(PhotoBox b, double u, double v)
        {
            u -= 0.5; v -= 0.5; for (int i = ((b.Turns % 4) + 4) % 4; i > 0; i--) { double t = u; u = v; v = -t; }
            double a = b.Angle * Math.PI / 180, x = u * b.W, y = v * b.H;
            return new PointF((float)(b.Cx + x * Math.Cos(a) - y * Math.Sin(a)), (float)(b.Cy + x * Math.Sin(a) + y * Math.Cos(a)));
        }
        public static bool Shows(PhotoBox b, Face f) { var p = ToPhoto(b, f.X, f.Y); return p.X > 0 && p.Y > 0 && p.X < 1 && p.Y < 1; }
    }

    public static class Matcher
    {
        public const double Sure = 0.60, Maybe = 0.42;   // similarity. Checked against real scans: relatives and babies can reach 0.5 to 0.6, so those are only suggested
        public static double Like(float[] a, float[] b) { double s = 0; for (int i = 0; i < a.Length; i++) s += a[i] * b[i]; return s; }

        /// <summary>Compares every face you have not named with those you have. Returns the photos whose names changed.</summary>
        public static HashSet<PhotoBox> Run(IEnumerable<PhotoBox> photos)
        {
            var all = photos.ToList(); var changed = new HashSet<PhotoBox>();
            var people = all.SelectMany(b => b.Faces).Where(f => f.Known && f.Print != null).GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(f => f.Print).ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (var b in all)
            {
                // One person appears once per photo.
                var used = new HashSet<string>(b.Faces.Where(f => f.Known).Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
                var cand = new List<Tuple<double, double, Face, string>>();
                var old = b.Faces.Select(f => f.Auto ? f.Name : null).ToList();
                foreach (var f in b.Faces.Where(f => !f.Known && f.Print != null))
                {
                    f.Name = null; f.Auto = false; f.Suggest = null; double best = -1, second = -1; string who = null;
                    foreach (var p in people)
                    {
                        if (f.No.Contains(p.Key) || used.Contains(p.Key)) continue;
                        double s = p.Value.Max(q => Like(q, f.Print)); if (s > best) { second = best; best = s; who = p.Key; } else if (s > second) second = s;
                    }
                    if (who != null && best >= Maybe) cand.Add(Tuple.Create(best, best - second, f, who));
                }
                foreach (var c in cand.OrderByDescending(c => c.Item1))
                {
                    if (!used.Add(c.Item4)) continue;
                    if (c.Item1 >= Sure && c.Item2 >= 0.08) { c.Item3.Name = c.Item4; c.Item3.Auto = true; } else c.Item3.Suggest = c.Item4;
                }
                for (int i = 0; i < b.Faces.Count; i++) if ((b.Faces[i].Auto ? b.Faces[i].Name : null) != old[i]) changed.Add(b);
            }
            return changed;
        }
    }

    /// <summary>Writes people, place, date and notes into the JPEG itself, in the standard XMP and EXIF fields.</summary>
    public static class Tags
    {
        public static string[] Split(string s) { return (s ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToArray(); }
        public static string[] People(PhotoBox b) { return b.Faces.Where(f => !string.IsNullOrEmpty(f.Name) && Geo.Shows(b, f)).Select(f => f.Name).Concat(Split(b.People)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); }

        /// <summary>Accepts 1987, 1987-06, 1987-06-14 (also with / or month first). Returns null if it is not a date.</summary>
        public static string Date(string s)
        {
            s = (s ?? "").Trim(); if (s == "") return ""; int y, m = 0, d = 0; var p = s.Split('-', '/', '.');
            var n = new int[p.Length]; for (int i = 0; i < p.Length; i++) if (!int.TryParse(p[i], out n[i])) return null;
            if (p.Length > 3) return null;
            if (n[0] >= 1000) { y = n[0]; if (n.Length > 1) m = n[1]; if (n.Length > 2) d = n[2]; }
            else if (n.Length == 2) { m = n[0]; y = n[1]; } else if (n.Length == 3) { m = n[0]; d = n[1]; y = n[2]; } else return null;
            if (y < 1800 || y > DateTime.Now.Year + 1 || (n.Length > 1 && (m < 1 || m > 12)) || (n.Length > 2 && (d < 1 || d > DateTime.DaysInMonth(y, m)))) return null;
            return y.ToString("0000") + (m > 0 ? "-" + m.ToString("00") : "") + (d > 0 ? "-" + d.ToString("00") : "");
        }
        public static bool Any(PhotoBox b) { return People(b).Length > 0 || !string.IsNullOrEmpty(b.Place) || !string.IsNullOrEmpty(b.Year) || !string.IsNullOrEmpty(b.Notes); }

        static string X(string s) { return System.Security.SecurityElement.Escape(new string(s.Where(c => c >= ' ' || c == '\n').ToArray())); }
        static string Bag(string tag, IEnumerable<string> v, string kind = "Bag") { var l = v.ToList(); return l.Count == 0 ? "" : "<" + tag + "><rdf:" + kind + ">" + string.Concat(l.Select(x => "<rdf:li>" + X(x) + "</rdf:li>")) + "</rdf:" + kind + "></" + tag + ">"; }

        public static byte[] Xmp(PhotoBox b, int w, int h)
        {
            var I = System.Globalization.CultureInfo.InvariantCulture; var ppl = People(b); var s = new StringBuilder(); string year = string.IsNullOrEmpty(b.Year) ? null : b.Year.Substring(0, 4);
            s.Append("<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:photoshop=\"http://ns.adobe.com/photoshop/1.0/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmlns:Iptc4xmpCore=\"http://iptc.org/std/Iptc4xmpCore/1.0/xmlns/\" xmlns:Iptc4xmpExt=\"http://iptc.org/std/Iptc4xmpExt/2008-02-29/\" xmlns:digiKam=\"http://www.digikam.org/ns/1.0/\" xmlns:MicrosoftPhoto=\"http://ns.microsoft.com/photo/1.0/\" xmlns:mwg-rs=\"http://www.metadataworkinggroup.com/schemas/regions/\" xmlns:stArea=\"http://ns.adobe.com/xmp/sType/Area#\" xmlns:stDim=\"http://ns.adobe.com/xap/1.0/sType/Dimensions#\">");
            var words = ppl.Concat(string.IsNullOrEmpty(b.Place) ? new string[0] : new[] { b.Place }).Concat(year == null ? new string[0] : new[] { year }).ToList();
            s.Append(Bag("dc:subject", words)).Append(Bag("MicrosoftPhoto:LastKeywordXMP", words)).Append(Bag("Iptc4xmpExt:PersonInImage", ppl));
            s.Append(Bag("digiKam:TagsList", ppl.Select(p => "People/" + p.Replace('/', '-')).Concat(string.IsNullOrEmpty(b.Place) ? new string[0] : new[] { "Places/" + b.Place.Replace('/', '-') }), "Seq"));
            if (!string.IsNullOrEmpty(b.Place)) s.Append("<Iptc4xmpCore:Location>" + X(b.Place) + "</Iptc4xmpCore:Location>");
            if (year != null) s.Append("<photoshop:DateCreated>" + b.Year + "</photoshop:DateCreated>");
            if (!string.IsNullOrEmpty(b.Notes)) s.Append("<dc:description><rdf:Alt><rdf:li xml:lang=\"x-default\">" + X(b.Notes) + "</rdf:li></rdf:Alt></dc:description>");
            var fc = b.Faces.Where(f => !string.IsNullOrEmpty(f.Name) && Geo.Shows(b, f)).ToList();
            if (fc.Count > 0)
            {
                s.Append("<mwg-rs:Regions rdf:parseType=\"Resource\"><mwg-rs:AppliedToDimensions stDim:w=\"" + w + "\" stDim:h=\"" + h + "\" stDim:unit=\"pixel\"/><mwg-rs:RegionList><rdf:Bag>");
                foreach (var f in fc) { var p = Geo.ToPhoto(b, f.X, f.Y); s.Append("<rdf:li><rdf:Description mwg-rs:Name=\"" + X(f.Name) + "\" mwg-rs:Type=\"Face\"><mwg-rs:Area stArea:x=\"" + p.X.ToString("0.#####", I) + "\" stArea:y=\"" + p.Y.ToString("0.#####", I) + "\" stArea:w=\"" + (f.Size / (b.Turns % 2 == 0 ? b.W : b.H)).ToString("0.#####", I) + "\" stArea:h=\"" + (f.Size / (b.Turns % 2 == 0 ? b.H : b.W)).ToString("0.#####", I) + "\" stArea:unit=\"normalized\"/></rdf:Description></rdf:li>"); }
                s.Append("</rdf:Bag></mwg-rs:RegionList></mwg-rs:Regions>");
            }
            s.Append("</rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>"); return Encoding.UTF8.GetBytes(s.ToString());
        }

        /// <summary>Adds the tags to a finished JPEG held in memory.</summary>
        public static byte[] Embed(byte[] jpg, PhotoBox b, int w, int h)
        {
            var head = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0"); var x = Xmp(b, w, h); int len = head.Length + x.Length + 2; if (len > 65533) return jpg;
            int at = 2; while (at + 4 < jpg.Length && jpg[at] == 0xFF && (jpg[at + 1] == 0xE0 || jpg[at + 1] == 0xE1)) at += 2 + (jpg[at + 2] << 8 | jpg[at + 3]);
            var o = new MemoryStream(jpg.Length + len + 2); o.Write(jpg, 0, at); o.WriteByte(0xFF); o.WriteByte(0xE1); o.WriteByte((byte)(len >> 8)); o.WriteByte((byte)len);
            o.Write(head, 0, head.Length); o.Write(x, 0, x.Length); o.Write(jpg, at, jpg.Length - at); return o.ToArray();
        }
        public static void SetExifDate(Bitmap b, string year)
        {
            if (string.IsNullOrEmpty(year)) return; var p = year.Split('-');
            var v = Encoding.ASCII.GetBytes(p[0] + ":" + (p.Length > 1 ? p[1] : "01") + ":" + (p.Length > 2 ? p[2] : "01") + " 00:00:00\0");
            var it = (PropertyItem)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(PropertyItem)); it.Id = 0x9003; it.Type = 2; it.Len = v.Length; it.Value = v; b.SetPropertyItem(it);
        }
    }
}
