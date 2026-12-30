using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace CropScan
{
    /// <summary>
    /// Windows starts one registered program when a scanner's button is pressed; it does not tell programs that are merely open.
    /// This registers CropScan as that program. It is a system setting, so writing it needs an administrator's approval.
    /// </summary>
    public static class ButtonSetup
    {
        const string Me = "{7D0B6C52-3E0B-4C1E-9D0C-5A1F0C2B7E44}"; public static RegistryKey Root = Registry.LocalMachine;
        public static string Devices = @"SYSTEM\CurrentControlSet\Control\Class\{6BDD1FC6-810F-11D0-BEC7-08002BE2092F}";
        public enum State { NoButton, Other, Ours }

        /// <summary>The registry path of the scan button's settings for one scanner, or null if it has no such button.</summary>
        static string Find(string id)
        {
            using (var all = Root.OpenSubKey(Devices))
            {
                if (all == null) return null;
                foreach (var n in all.GetSubKeyNames().Where(x => x.All(char.IsDigit)))
                    using (var d = all.OpenSubKey(n))
                    {
                        if (d == null || !string.Equals(d.GetValue("DeviceID") as string, id, StringComparison.OrdinalIgnoreCase)) continue;
                        using (var ev = d.OpenSubKey("Events"))
                            if (ev != null) foreach (var e in ev.GetSubKeyNames()) using (var k = ev.OpenSubKey(e))
                                if (k != null && string.Equals(k.GetValue("GUID") as string, ButtonWatch.ScanButton, StringComparison.OrdinalIgnoreCase)) return Devices + "\\" + n + "\\Events\\" + e;
                    }
            }
            return null;
        }
        public static State Get(string id, string exe) { string s; return Get(id, exe, out s); }
        /// <summary>Who gets the button now. "other" is the name of another program that has it and is still installed.</summary>
        public static State Get(string id, string exe, out string other)
        {
            other = null;
            try
            {
                string p = Find(id); if (p == null) return State.NoButton;
                using (var k = Root.OpenSubKey(p))
                using (var h = k.OpenSubKey(k.GetValue("DefaultHandler") as string ?? "-"))
                {
                    string cmd = h == null ? "" : h.GetValue("Cmdline") as string ?? ""; if (string.Equals(cmd, Quote(exe), StringComparison.OrdinalIgnoreCase)) return State.Ours;
                    int x = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); if (x > 0 && File.Exists(cmd.Substring(0, x + 4).Trim('"'))) other = h.GetValue("Name") as string;
                    return State.Other;
                }
            }
            catch (SecurityException) { return State.NoButton; } catch (UnauthorizedAccessException) { return State.NoButton; }
        }
        static string Quote(string exe) { return "\"" + exe + "\""; }
        /// <summary>Registers this program for the button. Other programs' entries stay; only the choice between them changes.</summary>
        public static void Set(string id, string exe)
        {
            string p = Find(id); if (p == null) throw new InvalidOperationException("This scanner has no scan button that Windows knows about.");
            using (var h = Root.CreateSubKey(p + "\\" + Me)) { h.SetValue("Name", "CropScan"); h.SetValue("Desc", "Scan with CropScan"); h.SetValue("Icon", exe + ",0"); h.SetValue("Cmdline", Quote(exe)); }
            using (var k = Root.OpenSubKey(p, true)) k.SetValue("DefaultHandler", Me);
        }
        /// <summary>Runs Set with administrator rights, after Windows has asked the user. False if they said no.</summary>
        public static Func<string, string, bool> Elevate = (id, exe) =>
        {
            try { using (var p = Process.Start(new ProcessStartInfo(exe, "/setbutton \"" + id + "\"") { Verb = "runas", UseShellExecute = true })) { p.WaitForExit(); return p.ExitCode == 0; } }
            catch (System.ComponentModel.Win32Exception) { return false; }
        };
        /// <summary>The scanner's ID when Windows started this program for a button press, else null.</summary>
        public static string FromArgs(string[] a) { const string t = "/StiDevice:"; var s = a.FirstOrDefault(x => x.StartsWith(t, StringComparison.OrdinalIgnoreCase)); return s == null ? null : s.Substring(t.Length).Trim('"'); }
    }

    /// <summary>Passes a button press from the copy that Windows starts to the CropScan that is already open.</summary>
    public class ButtonPipe : IDisposable
    {
        public static string Name = "CropScan-button-" + Process.GetCurrentProcess().SessionId; readonly Action<string> got; volatile bool closed; NamedPipeServerStream now;
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
        public ButtonPipe(Action<string> pressed) { got = pressed; Listen(); }
        void Listen()
        {
            NamedPipeServerStream s; try { s = new NamedPipeServerStream(Name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous); } catch (IOException) { return; } catch (UnauthorizedAccessException) { return; }
            now = s; if (closed) { s.Dispose(); return; }
            try
            {
                s.BeginWaitForConnection(r =>
                {
                    string id = null; try { s.EndWaitForConnection(r); using (var rd = new StreamReader(s)) id = rd.ReadLine(); } catch (ObjectDisposedException) { return; } catch (IOException) { }
                    if (closed) return; Listen(); if (!string.IsNullOrEmpty(id)) got(id);
                }, null);
            }
            catch (IOException) { } catch (ObjectDisposedException) { }
        }
        /// <summary>True if a CropScan was open and has taken the press.</summary>
        public static bool Send(string id)
        {
            try { using (var c = new NamedPipeClientStream(".", Name, PipeDirection.Out)) { c.Connect(700); AllowSetForegroundWindow(-1); using (var w = new StreamWriter(c)) w.WriteLine(id); return true; } }
            catch (TimeoutException) { return false; } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
        }
        public void Dispose() { closed = true; var s = now; if (s != null) s.Dispose(); }
    }
}
