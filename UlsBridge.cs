// UlsBridge - lets LightBurn (or any app that draws thin lines with "geometric" pens)
// send vector cut lines to a Universal Laser Systems printer driver.
//
// The ULS driver only treats COSMETIC pens as vector lines; geometric pens get rasterised.
// LightBurn always prints with geometric pens. This program watches a paused helper queue,
// takes each job's EMF pages, rewrites every solid geometric pen into a cosmetic pen, and
// replays the pages 1:1 on the real laser queue (keeping the job's driver settings).
//
// It also nudges near-miss line/fill colours onto the exact ULS pen colours (for example
// LightBurn's green 00E000 becomes 00FF00), so layers map onto pens predictably.
//
// Settings come from UlsBridge.ini next to the exe (source=, target=, snap=0|1), or from
// the command line: UlsBridge.exe ["source queue"] ["target printer"]
//
// settings=laser (default): each job is sent with the laser queue's current default driver settings.
// settings=dialog: each job keeps the settings chosen in the print dialog of the helper queue.
//
// manual=auto (default): a job that uses any colour other than black, red and blue is switched to the
// driver's Manual Control mode, because its Materials Database mode only understands those three.
// manual=always switches every job; manual=never leaves the driver's mode alone.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

public static class UlsBridge
{
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool OpenPrinter(string name, out IntPtr h, IntPtr def);
    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool ClosePrinter(IntPtr h);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool EnumJobs(IntPtr h, int first, int count, int level, IntPtr buf, int cb, out int needed, out int returned);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetJob(IntPtr h, int id, int level, IntPtr buf, int cb, out int needed);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetJob(IntPtr h, int id, int level, IntPtr buf, int cmd);
    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool ReadPrinter(IntPtr h, byte[] buf, int cb, out int read);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int DocumentProperties(IntPtr hwnd, IntPtr h, string dev, IntPtr outp, IntPtr inp, int mode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DOCINFO { public int cbSize; public string lpszDocName; public string lpszOutput; public string lpszDatatype; public int fwType; }
    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct JOB_INFO_1
    {
        public int JobId;
        public IntPtr pPrinterName, pMachineName, pUserName, pDocument, pDatatype, pStatus;
        public int Status, Priority, Position, TotalPages, PagesPrinted;
        public short wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMs;
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDC(string drv, string dev, string outp, IntPtr dm);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int StartDoc(IntPtr hdc, ref DOCINFO di);
    [DllImport("gdi32.dll")] static extern int EndDoc(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern int AbortDoc(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern int StartPage(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern int EndPage(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr hdc, int i);
    [DllImport("gdi32.dll")] static extern IntPtr SetEnhMetaFileBits(int cb, byte[] data);
    [DllImport("gdi32.dll")] static extern bool PlayEnhMetaFile(IntPtr hdc, IntPtr hemf, ref RECT r);
    [DllImport("gdi32.dll")] static extern bool DeleteEnhMetaFile(IntPtr hemf);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBox(IntPtr hwnd, string text, string caption, uint type);

    const int JOB_STATUS_DELETING = 0x4, JOB_STATUS_SPOOLING = 0x8, JOB_CONTROL_DELETE = 5;
    const uint EMR_EXTCREATEPEN = 0x5F, PS_TYPE_MASK = 0xF0000, PS_GEOMETRIC = 0x10000, PS_STYLE_MASK = 0xF;

    static string source = "LightBurn to ULS";
    static string target = "PLS6.75";
    static string logPath;
    static bool snap = true;
    static bool dialogSettings = false;
    static string manualMode = "auto";
    const int SnapDistance = 80; // max RGB distance for a colour to be pulled onto a ULS pen colour
    // The eight ULS pen colours as COLORREF (0x00BBGGRR): black, red, green, yellow, blue, magenta, cyan, orange.
    static readonly uint[] UlsColors = { 0x000000, 0x0000FF, 0x00FF00, 0x00FFFF, 0xFF0000, 0xFF00FF, 0xFFFF00, 0x0066FF };

    static void LoadIni()
    {
        try
        {
            string ini = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UlsBridge.ini");
            if (!File.Exists(ini)) return;
            foreach (string raw in File.ReadAllLines(ini))
            {
                string line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant(), v = line.Substring(eq + 1).Trim();
                if (k == "source" && v.Length > 0) source = v;
                else if (k == "target" && v.Length > 0) target = v;
                else if (k == "snap") snap = v != "0";
                else if (k == "settings") dialogSettings = v.ToLowerInvariant() == "dialog";
                else if (k == "manual") manualMode = v.ToLowerInvariant();
            }
        }
        catch { }
    }

    // Returns the ULS pen colour if c is close to (but not exactly) one, otherwise c unchanged.
    static uint Snap(uint c)
    {
        c &= 0x00FFFFFF;
        int r = (int)(c & 0xFF), g = (int)((c >> 8) & 0xFF), b = (int)((c >> 16) & 0xFF);
        uint best = c; int bestD = int.MaxValue;
        foreach (uint u in UlsColors)
        {
            int dr = r - (int)(u & 0xFF), dg = g - (int)((u >> 8) & 0xFF), db = b - (int)((u >> 16) & 0xFF);
            int d = dr * dr + dg * dg + db * db;
            if (d < bestD) { bestD = d; best = u; }
        }
        return bestD <= SnapDistance * SnapDistance ? best : c;
    }

    // True for the colours the driver's Materials Database mode understands (black, red, blue) and white.
    static bool Basic(byte[] emf, int off)
    {
        uint c = BitConverter.ToUInt32(emf, off) & 0x00FFFFFF;
        return c == 0x000000 || c == 0x0000FF || c == 0xFF0000 || c == 0xFFFFFF;
    }

    // Switches a ULS DEVMODE from Materials Database mode to Manual Control (all eight pens usable).
    // The flag is the int at private offset 0x728 (0 = Manual Control); verified on driver 5.39.62.
    static string ForceManual(IntPtr dm)
    {
        int dmSize = (ushort)Marshal.ReadInt16(dm, 68), extra = (ushort)Marshal.ReadInt16(dm, 70);
        if (extra < 0x72C || Marshal.ReadInt32(dm, dmSize + 0x280) != 0x5045444D /* "MDEP" */)
            return ", Manual Control switch skipped (unrecognised driver settings layout)";
        if (Marshal.ReadInt32(dm, dmSize + 0x728) == 0) return "";
        Marshal.WriteInt32(dm, dmSize + 0x728, 0);
        return ", switched to Manual Control";
    }

    static bool SnapAt(byte[] emf, int off)
    {
        if (!snap) return false;
        uint c = BitConverter.ToUInt32(emf, off);
        if ((c & 0xFF000000) != 0) return false; // palette-relative colour, leave alone
        uint n = Snap(c);
        if (n == c) return false;
        Buffer.BlockCopy(BitConverter.GetBytes(n), 0, emf, off, 4);
        return true;
    }

    static void Log(string s)
    {
        try
        {
            if (File.Exists(logPath) && new FileInfo(logPath).Length > 1000000) File.Delete(logPath);
            File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + Environment.NewLine);
        }
        catch { }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        LoadIni();
        if (args.Length > 0) source = args[0];
        if (args.Length > 1) target = args[1];
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UlsBridge");
        Directory.CreateDirectory(dir);
        logPath = Path.Combine(dir, "log.txt");

        bool created;
        Mutex m = new Mutex(true, "UlsBridge_" + source, out created);
        if (!created) return 0; // already running in this session

        Log("started: \"" + source + "\" -> \"" + target + "\"" + (snap ? ", colour snap on" : ", colour snap off"));
        HashSet<string> handled = new HashSet<string>();
        bool warnedMissing = false;
        while (true)
        {
            IntPtr hq;
            if (!OpenPrinter(source, out hq, IntPtr.Zero))
            {
                if (!warnedMissing) { Log("source queue not found (error " + Marshal.GetLastWin32Error() + "), waiting"); warnedMissing = true; }
                Thread.Sleep(5000);
                continue;
            }
            warnedMissing = false;
            try { Poll(hq, handled); }
            catch (Exception ex) { Log("poll error: " + ex.Message); }
            ClosePrinter(hq);
            Thread.Sleep(400);
        }
    }

    static void Poll(IntPtr hq, HashSet<string> handled)
    {
        int needed, returned;
        EnumJobs(hq, 0, 64, 1, IntPtr.Zero, 0, out needed, out returned);
        if (needed == 0) return;
        IntPtr buf = Marshal.AllocHGlobal(needed);
        try
        {
            if (!EnumJobs(hq, 0, 64, 1, buf, needed, out needed, out returned)) return;
            int sz = Marshal.SizeOf(typeof(JOB_INFO_1));
            for (int i = 0; i < returned; i++)
            {
                JOB_INFO_1 j = (JOB_INFO_1)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + (long)i * sz), typeof(JOB_INFO_1));
                if ((j.Status & (JOB_STATUS_SPOOLING | JOB_STATUS_DELETING)) != 0) continue;
                string user = Marshal.PtrToStringUni(j.pUserName) ?? "";
                if (!string.Equals(user, Environment.UserName, StringComparison.OrdinalIgnoreCase)) continue;
                string key = j.JobId + ":" + j.wDay + ":" + j.wHour + ":" + j.wMinute + ":" + j.wSecond + ":" + j.wMs;
                if (handled.Contains(key)) continue;
                handled.Add(key);
                string doc = Marshal.PtrToStringUni(j.pDocument) ?? "LightBurn";
                try
                {
                    string info = Convert(hq, j.JobId, doc);
                    Log("job " + j.JobId + " \"" + doc + "\": " + info);
                    if (!SetJob(hq, j.JobId, 0, IntPtr.Zero, JOB_CONTROL_DELETE))
                        Log("job " + j.JobId + ": could not remove from helper queue (error " + Marshal.GetLastWin32Error() + ")");
                }
                catch (Exception ex)
                {
                    Log("job " + j.JobId + " \"" + doc + "\" FAILED: " + ex.Message);
                    MessageBox(IntPtr.Zero, "The job \"" + doc + "\" could not be passed to " + target + ".\n\n" + ex.Message +
                        "\n\nThe job is still in the \"" + source + "\" queue. Log: " + logPath, "LightBurn to ULS", 0x10 | 0x40000);
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    static byte[] ReadJob(int id)
    {
        IntPtr hj;
        if (!OpenPrinter(source + ",Job " + id, out hj, IntPtr.Zero))
            throw new Exception("cannot open spooled job (error " + Marshal.GetLastWin32Error() + ")");
        try
        {
            MemoryStream ms = new MemoryStream();
            byte[] chunk = new byte[1 << 20];
            int read;
            while (ReadPrinter(hj, chunk, chunk.Length, out read) && read > 0) ms.Write(chunk, 0, read);
            return ms.ToArray();
        }
        finally { ClosePrinter(hj); }
    }

    static bool IsEmf(byte[] b, int off, int len)
    {
        return len >= 88 && BitConverter.ToUInt32(b, off) == 1 && BitConverter.ToUInt32(b, off + 40) == 0x464D4520;
    }

    // EMF spool file: header, then records { id, size, data }. Page metafiles are records 1 and 0x0C.
    static List<byte[]> ExtractPages(byte[] spl)
    {
        List<byte[]> pages = new List<byte[]>();
        if (spl.Length < 16) return pages;
        long pos = BitConverter.ToUInt32(spl, 4);
        while (pos + 8 <= spl.Length)
        {
            uint id = BitConverter.ToUInt32(spl, (int)pos);
            long size = BitConverter.ToUInt32(spl, (int)pos + 4);
            long data = pos + 8;
            if (size == 0 || data + size > spl.Length) break;
            if ((id == 1 || id == 0x0C) && IsEmf(spl, (int)data, (int)size))
            {
                byte[] p = new byte[size];
                Buffer.BlockCopy(spl, (int)data, p, 0, (int)size);
                pages.Add(p);
            }
            pos = data + size;
        }
        return pages;
    }

    // Turn every solid-brush geometric pen into a 1-pixel cosmetic pen (keeps colour and dash style),
    // and snap near-miss pen and solid-brush colours onto the ULS pen colours.
    static void Patch(byte[] emf, ref int pens, ref int colors, ref bool extra)
    {
        long pos = 0;
        while (pos + 8 <= emf.Length)
        {
            uint type = BitConverter.ToUInt32(emf, (int)pos);
            long size = BitConverter.ToUInt32(emf, (int)pos + 4);
            if (size < 8 || pos + size > emf.Length) break;
            int o = (int)pos;
            if (type == EMR_EXTCREATEPEN && size >= 52)
            {
                uint style = BitConverter.ToUInt32(emf, o + 28);
                uint brush = BitConverter.ToUInt32(emf, o + 36);
                uint line = style & PS_STYLE_MASK;
                if (brush == 0)
                {
                    if ((style & PS_TYPE_MASK) == PS_GEOMETRIC && line != 5 /*PS_NULL*/ && line != 6 /*PS_INSIDEFRAME*/)
                    {
                        Buffer.BlockCopy(BitConverter.GetBytes(line), 0, emf, o + 28, 4);   // PS_COSMETIC | line style
                        Buffer.BlockCopy(BitConverter.GetBytes((uint)1), 0, emf, o + 32, 4); // width 1
                        pens++;
                    }
                    if (SnapAt(emf, o + 40)) colors++;
                    if (line != 5 && !Basic(emf, o + 40)) extra = true;
                }
            }
            else if (type == 0x26 && size >= 28) { if (SnapAt(emf, o + 24)) colors++; if (BitConverter.ToUInt32(emf, o + 12) != 5 && !Basic(emf, o + 24)) extra = true; }  // EMR_CREATEPEN
            else if (type == 0x27 && size >= 24)                                          // EMR_CREATEBRUSHINDIRECT
            {
                if (BitConverter.ToUInt32(emf, o + 12) == 0) // BS_SOLID only
                {
                    if (SnapAt(emf, o + 16)) colors++;
                    if (!Basic(emf, o + 16)) extra = true;
                }
            }
            if (type == 14) break; // EMR_EOF
            pos += size;
        }
    }
    // The target printer's current default settings, straight from its driver (caller frees with FreeHGlobal).
    static IntPtr FreshDevMode()
    {
        IntPtr h;
        if (!OpenPrinter(target, out h, IntPtr.Zero)) return IntPtr.Zero;
        try
        {
            int n = DocumentProperties(IntPtr.Zero, h, target, IntPtr.Zero, IntPtr.Zero, 0);
            if (n <= 0) return IntPtr.Zero;
            IntPtr p = Marshal.AllocHGlobal(n);
            if (DocumentProperties(IntPtr.Zero, h, target, p, IntPtr.Zero, 2 /*DM_OUT_BUFFER*/) < 0) { Marshal.FreeHGlobal(p); return IntPtr.Zero; }
            return p;
        }
        finally { ClosePrinter(h); }
    }

    static string Convert(IntPtr hq, int id, string doc)
    {
        byte[] spl = ReadJob(id);
        List<byte[]> pages = ExtractPages(spl);
        if (pages.Count == 0)
            throw new Exception("the job has no EMF pages (" + spl.Length + " bytes). In the helper queue's printer properties, 'Enable advanced printing features' must be on.");
        int pens = 0, colors = 0; bool extra = false;
        foreach (byte[] p in pages) Patch(p, ref pens, ref colors, ref extra);

        // Driver settings: the laser queue's current defaults, or (settings=dialog) the job's own.
        int needed;
        GetJob(hq, id, 2, IntPtr.Zero, 0, out needed);
        IntPtr jbuf = needed > 0 ? Marshal.AllocHGlobal(needed) : IntPtr.Zero;
        IntPtr hdc = IntPtr.Zero, fresh = IntPtr.Zero;
        try
        {
            IntPtr pdm = IntPtr.Zero;
            if (dialogSettings && jbuf != IntPtr.Zero && GetJob(hq, id, 2, jbuf, needed, out needed))
            {
                pdm = Marshal.ReadIntPtr(jbuf, IntPtr.Size * 10);
                if (pdm != IntPtr.Zero)
                {
                    for (int i = 0; i < 64; i++) Marshal.WriteByte(pdm, i, 0);
                    for (int i = 0; i < target.Length && i < 31; i++) Marshal.WriteInt16(pdm, i * 2, (short)target[i]);
                }
            }
            if (!dialogSettings) { fresh = FreshDevMode(); pdm = fresh; }
            string modeNote = "";
            if (pdm != IntPtr.Zero && (manualMode == "always" || (manualMode != "never" && extra))) modeNote = ForceManual(pdm);
            if (pdm != IntPtr.Zero) hdc = CreateDC("WINSPOOL", target, null, pdm);
            bool usedJobSettings = hdc != IntPtr.Zero;
            if (hdc == IntPtr.Zero) hdc = CreateDC("WINSPOOL", target, null, IntPtr.Zero);
            if (hdc == IntPtr.Zero) throw new Exception("cannot open printer \"" + target + "\" (error " + Marshal.GetLastWin32Error() + ")");

            int resX = GetDeviceCaps(hdc, 8), resY = GetDeviceCaps(hdc, 10);
            DOCINFO di = new DOCINFO();
            di.cbSize = Marshal.SizeOf(typeof(DOCINFO));
            di.lpszDocName = doc;
            if (StartDoc(hdc, ref di) <= 0) throw new Exception("StartDoc failed (error " + Marshal.GetLastWin32Error() + ")");
            bool ok = false;
            try
            {
                foreach (byte[] p in pages)
                {
                    // Frame (0.01 mm) -> pixels of the device the page was recorded for -> pixels of the target.
                    double devX = BitConverter.ToInt32(p, 72), devY = BitConverter.ToInt32(p, 76);
                    double mmX = BitConverter.ToInt32(p, 80), mmY = BitConverter.ToInt32(p, 84);
                    if (devX <= 0 || devY <= 0 || mmX <= 0 || mmY <= 0) throw new Exception("bad EMF header");
                    double sx = devX / (mmX * 100.0) * (resX / devX), sy = devY / (mmY * 100.0) * (resY / devY);
                    RECT r = new RECT();
                    r.left = (int)Math.Round(BitConverter.ToInt32(p, 24) * sx);
                    r.top = (int)Math.Round(BitConverter.ToInt32(p, 28) * sy);
                    r.right = (int)Math.Round(BitConverter.ToInt32(p, 32) * sx);
                    r.bottom = (int)Math.Round(BitConverter.ToInt32(p, 36) * sy);
                    IntPtr hemf = SetEnhMetaFileBits(p.Length, p);
                    if (hemf == IntPtr.Zero) throw new Exception("page is not a valid EMF");
                    try
                    {
                        if (StartPage(hdc) <= 0) throw new Exception("StartPage failed");
                        if (!PlayEnhMetaFile(hdc, hemf, ref r)) throw new Exception("PlayEnhMetaFile failed");
                        if (EndPage(hdc) <= 0) throw new Exception("EndPage failed");
                    }
                    finally { DeleteEnhMetaFile(hemf); }
                }
                ok = true;
            }
            finally { if (ok) EndDoc(hdc); else AbortDoc(hdc); }
            return "sent " + pages.Count + " page(s), " + pens + " pen(s) converted, " + colors + " colour(s) snapped, " + resX + "x" + resY + " px" + (!usedJobSettings ? ", driver defaults" : dialogSettings ? ", print-dialog settings" : ", laser queue settings") + modeNote;
        }
        finally
        {
            if (hdc != IntPtr.Zero) DeleteDC(hdc);
            if (fresh != IntPtr.Zero) Marshal.FreeHGlobal(fresh);
            if (jbuf != IntPtr.Zero) Marshal.FreeHGlobal(jbuf);
        }
    }
}
