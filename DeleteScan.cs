using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CropScan
{
    /// <summary>Moves files to the Recycle Bin.</summary>
    static class Bin
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileOp { public IntPtr Owner; public uint Func; public string From, To; public ushort Flags; [MarshalAs(UnmanagedType.Bool)] public bool Aborted; public IntPtr Names; public string Title; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref FileOp op);
        /// <summary>False if any of the files is still there afterwards. Windows asks first if a file is too big for the bin or on a drive without one.</summary>
        public static bool Recycle(IntPtr owner, IEnumerable<string> files)
        {
            var l = files.Where(File.Exists).Select(Path.GetFullPath).ToList(); if (l.Count == 0) return true;
            var op = new FileOp { Owner = owner, Func = 3, From = string.Join("\0", l) + "\0", Flags = 0x40 | 0x10 | 0x4 | 0x400 | 0x4000 }; SHFileOperation(ref op); return !l.Any(File.Exists);
        }
    }

    /// <summary>Deleting whole scans: the original and the photos saved from it.</summary>
    public partial class MainForm
    {
        public Func<string, bool> Sure; readonly HashSet<ScanItem> gone = new HashSet<ScanItem>(); List<string> lastMade = new List<string>(); Button sDelete;
        bool SureTo(string q) { return Sure != null ? Sure(q) : MessageBox.Show(this, q, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes; }
        bool CanDelete(Label say) { if (!saving && !tidying) return true; say.Text = "Wait a moment until the photos are saved, then click it again."; return false; }

        bool DeleteScan(ScanItem s, Label say)
        {
            if (s == null || !scans.Contains(s)) { say.Text = "Click a scan in the list first."; return false; } if (!CanDelete(say)) return false; int n = s.Saved.Count;
            if (!SureTo("Delete the whole scan " + s.Name + "?\n\nThe original scan" + (n == 0 ? "" : n == 1 ? " and the photo saved from it" : " and the " + n + " photos saved from it") + " will go to the Recycle Bin.")) return false;
            if (!scans.Contains(s) || !CanDelete(say)) return false;      // something may have changed while the question was open
            if (!Bin.Recycle(Handle, new[] { s.Path }.Concat(s.Saved.Select(f => Path.Combine(outDir, f))))) { if (File.Exists(s.Path)) { say.Text = s.Name + " is in use and could not be deleted. Try again in a moment."; s.NeedsSave = true; changed = true; return false; } }
            StoreFields(); if (tagWall.Current != null && tagWall.Current.Scan == s) { CropMode(false); tagWall.Current = null; tagBox = null; } if (shown4 == s) { shown4 = null; tagCrop.Image = null; }
            Forget(s); gone.Add(s); int i = scans.IndexOf(s); if (newest == s) newest = null; bool was = cur == s; if (was) { cur = null; shown1 = null; canvas.Image = null; canvas.Selected = null; canvas.Boxes = new List<PhotoBox>(); canvas.Invalidate(); strip.SetItems(new List<GridEntry>()); }
            scans.RemoveAt(i); list.Items.RemoveAt(i); if (was && scans.Count > 0) { i = Math.Min(i, scans.Count - 1); list.Items[i].Selected = true; list.Items[i].EnsureVisible(); }
            lastMade.RemoveAll(f => string.Equals(f, s.Path, StringComparison.OrdinalIgnoreCase)); ShowDelete(); if (tabs.SelectedTab == tagPage) FillTags(); UpdateDupes(); SaveProgress(); Status(); say.Text = "Deleted " + s.Name + ". It is in the Recycle Bin."; return true;
        }
        /// <summary>Drops a deleted scan from the undo steps, keeping steps over several scans together.</summary>
        void Forget(ScanItem s)
        {
            var keep = new List<Tuple<ScanItem, List<PhotoBox>, bool>>();
            foreach (var u in undo) { if (u.Item1 != s) { keep.Add(u); continue; } if (!linked.Remove(u) && keep.Count > 0) linked.Remove(keep[keep.Count - 1]); }
            undo.Clear(); for (int i = keep.Count - 1; i >= 0; i--) undo.Push(keep[i]);
        }
        void ShowDelete() { sDelete.Enabled = !scanning && lastMade.Any(File.Exists); }
        /// <summary>The button on the Scan tab: takes back the scan that was just made, whether photos or a document.</summary>
        void DeleteLast()
        {
            if (scanning) return; var l = lastMade.Where(File.Exists).ToList(); if (l.Count == 0) { ShowDelete(); return; } if (!CanDelete(sInfo)) return;
            var s = l.Count == 1 ? scans.FirstOrDefault(x => string.Equals(x.Path, l[0], StringComparison.OrdinalIgnoreCase)) : null;
            if (s != null) { if (!DeleteScan(s, sInfo)) return; }
            else
            {
                if (!SureTo("Delete the last scan?\n\n" + string.Join("\n", l.Select(Path.GetFileName)) + " will go to the Recycle Bin.")) return;
                if (!Bin.Recycle(Handle, l)) { sInfo.Text = "The file is in use and could not be deleted."; return; } lastMade.Clear(); ShowDelete(); sInfo.Text = "Deleted the last scan. It is in the Recycle Bin.";
            }
            if (tray.Image != null) { tray.Image.Dispose(); tray.Image = null; tray.Invalidate(); }
        }
    }
}
