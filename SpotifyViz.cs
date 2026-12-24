// Winamp-style spectrum analyzer that listens only to Spotify, or to the music files it plays itself (WASAPI process loopback).
// Drawing is in Gl.cs, song info in Track.cs, file playback in Player.cs, playlist window in Playlist.cs, lyrics in Lyrics.cs, record labels in Labels.cs. Needs Windows 10 2004+. Build with build.cmd (uses the compiler that ships with Windows).
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioClient {
    [PreserveSig] int Initialize(int shareMode, uint flags, long duration, long period, IntPtr format, IntPtr session);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, IntPtr closest);
    [PreserveSig] int GetMixFormat(out IntPtr format);
    [PreserveSig] int GetDevicePeriod(out long def, out long min);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr handle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioCaptureClient {
    [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePos, out ulong qpc);
    [PreserveSig] int ReleaseBuffer(uint frames);
    [PreserveSig] int GetNextPacketSize(out uint frames);
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IActivateOperation {
    void GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object result);
}

[ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IActivateHandler { void ActivateCompleted(IActivateOperation op); }

// Marker interface: Windows refuses the callback unless it is free-threaded.
[ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAgileObject { }

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
class ActivateHandler : IActivateHandler, IAgileObject {
    public readonly ManualResetEvent Done = new ManualResetEvent(false);
    public int Hr = -1;
    public object Result;
    public void ActivateCompleted(IActivateOperation op) {
        try { op.GetActivateResult(out Hr, out Result); }
        finally { Done.Set(); }
    }
}

class SpotifyCapture {
    public const int Rate = 44100;
    [DllImport("Mmdevapi.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int ActivateAudioInterfaceAsync(string path, ref Guid iid, IntPtr prms, IActivateHandler handler, out IActivateOperation op);

    readonly float[] ring = new float[16384];
    int pos;
    readonly object gate = new object();
    readonly int forcedPid;
    public volatile bool Own;         // listen to this app's own playback instead of Spotify
    public volatile string Status = "starting";
    public volatile bool Connected;

    public SpotifyCapture(int pid) {
        forcedPid = pid;
        var t = new Thread(Loop);
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
    }

    // Copies the newest samples, oldest first.
    public void Latest(float[] dest) {
        lock (gate)
            for (int i = 0; i < dest.Length; i++)
                dest[i] = ring[(pos - dest.Length + i + ring.Length) % ring.Length];
    }

    // Spotify runs several processes; the oldest is the root, and we capture its whole tree.
    Process FindTarget() {
        if (Own) return Process.GetCurrentProcess();
        if (forcedPid != 0) return Process.GetProcessById(forcedPid);
        Process best = null;
        foreach (var p in Process.GetProcessesByName("Spotify"))
            if (best == null || p.StartTime < best.StartTime) best = p;
        return best;
    }

    void Loop() {
        while (true) {
            bool was = Own;
            try {
                var p = FindTarget();
                if (p == null) Status = "Spotify isn't running";
                else Capture(p);
            } catch (Exception e) { Status = e.Message; }
            Connected = false;
            lock (gate) Array.Clear(ring, 0, ring.Length);
            for (int i = 0; i < 20 && Own == was; i++) Thread.Sleep(100);
        }
    }

    static void Check(int hr, string what) {
        if (hr < 0) throw new Exception(what + " failed: 0x" + hr.ToString("X8"));
    }

    static IAudioClient Activate(int pid) {
        IntPtr blob = Marshal.AllocHGlobal(12), prop = Marshal.AllocHGlobal(24);
        try {
            Marshal.WriteInt32(blob, 0, 1);    // process loopback
            Marshal.WriteInt32(blob, 4, pid);
            Marshal.WriteInt32(blob, 8, 0);    // include the process tree
            for (int i = 0; i < 24; i += 8) Marshal.WriteInt64(prop, i, 0);
            Marshal.WriteInt16(prop, 0, 65);   // VT_BLOB
            Marshal.WriteInt32(prop, 8, 12);
            Marshal.WriteIntPtr(prop, 16, blob);
            var iid = typeof(IAudioClient).GUID;
            var handler = new ActivateHandler();
            IActivateOperation op;
            Check(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, prop, handler, out op), "Activate");
            if (!handler.Done.WaitOne(5000)) throw new Exception("Activate timed out");
            Check(handler.Hr, "Activate result");
            GC.KeepAlive(op);
            return (IAudioClient)handler.Result;
        } finally { Marshal.FreeHGlobal(prop); Marshal.FreeHGlobal(blob); }
    }

    void Capture(Process target) {
        IAudioClient client = Activate(target.Id);
        IAudioCaptureClient cap = null;
        IntPtr fmt = Marshal.AllocHGlobal(18);
        try {
            using (var ready = new AutoResetEvent(false)) {
                Marshal.WriteInt16(fmt, 0, 1);         // PCM
                Marshal.WriteInt16(fmt, 2, 2);         // stereo
                Marshal.WriteInt32(fmt, 4, Rate);
                Marshal.WriteInt32(fmt, 8, Rate * 4);
                Marshal.WriteInt16(fmt, 12, 4);
                Marshal.WriteInt16(fmt, 14, 16);
                Marshal.WriteInt16(fmt, 16, 0);
                // loopback | event callback | auto-convert | default-quality resampler
                Check(client.Initialize(0, 0x88060000u, 200000, 0, fmt, IntPtr.Zero), "Initialize");
                Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");
                var iid = typeof(IAudioCaptureClient).GUID;
                object svc;
                Check(client.GetService(ref iid, out svc), "GetService");
                cap = (IAudioCaptureClient)svc;
                Check(client.Start(), "Start");
                bool was = Own;
                Status = was ? "playing your music" : "listening to " + target.ProcessName + " pid " + target.Id;
                Connected = true;
                var buf = new short[0];
                while (!target.HasExited && Own == was) {
                    if (!ready.WaitOne(100)) {         // nothing playing: feed silence so bars drop
                        lock (gate) for (int i = 0; i < Rate / 10; i++) Push(0);
                        continue;
                    }
                    uint n;
                    while (true) {
                        Check(cap.GetNextPacketSize(out n), "GetNextPacketSize");
                        if (n == 0) break;
                        IntPtr data; uint flags; ulong a, b;
                        Check(cap.GetBuffer(out data, out n, out flags, out a, out b), "GetBuffer");
                        int count = (int)n * 2;
                        bool silent = (flags & 2) != 0;
                        if (buf.Length < count) buf = new short[count];
                        if (!silent) Marshal.Copy(data, buf, 0, count);
                        Check(cap.ReleaseBuffer(n), "ReleaseBuffer");
                        lock (gate)
                            for (int i = 0; i < count; i += 2)
                                Push(silent ? 0f : (buf[i] + buf[i + 1]) / 65536f);
                    }
                }
                client.Stop();
            }
        } finally {
            Marshal.FreeHGlobal(fmt);
            if (cap != null) Marshal.ReleaseComObject(cap);
            Marshal.ReleaseComObject(client);
        }
    }

    void Push(float v) { ring[pos] = v; pos = (pos + 1) % ring.Length; }
}

class Spectrum {
    readonly int n;
    readonly float[] samples;
    readonly double[] window, re, im, cos, sin;
    public readonly double[] Mag;

    // fall = samples from the window's peak to the newest sample. Keeping it short on the
    // long window gives finer bass detail without the bars lagging behind the beat.
    public Spectrum(int size, int fall) {
        n = size;
        samples = new float[n]; window = new double[n]; re = new double[n]; im = new double[n];
        cos = new double[n / 2]; sin = new double[n / 2]; Mag = new double[n / 2];
        int rise = n - fall;
        for (int i = 0; i < n; i++)
            window[i] = i < rise ? 0.5 - 0.5 * Math.Cos(Math.PI * i / rise)
                                 : 0.5 + 0.5 * Math.Cos(Math.PI * (i - rise) / fall);
        for (int i = 0; i < n / 2; i++) {
            cos[i] = Math.Cos(-2 * Math.PI * i / n);
            sin[i] = Math.Sin(-2 * Math.PI * i / n);
        }
    }

    public void Update(SpotifyCapture cap) {
        cap.Latest(samples);
        for (int i = 0; i < n; i++) { re[i] = samples[i] * window[i]; im[i] = 0; }
        Fft();
        for (int i = 0; i < n / 2; i++) Mag[i] = Math.Sqrt(re[i] * re[i] + im[i] * im[i]) * 4 / n;
    }

    // Loudest point between two frequencies, in dB.
    public double Band(double f0, double f1) {
        double x0 = f0 * n / SpotifyCapture.Rate, x1 = f1 * n / SpotifyCapture.Rate;
        double m = Math.Max(At(x0), At((x0 + x1) / 2));
        for (int i = (int)Math.Ceiling(x0); i < x1 && i < n / 2; i++) m = Math.Max(m, Mag[i]);
        return 20 * Math.Log10(m + 1e-9);
    }

    double At(double x) {
        int i = Math.Min((int)x, n / 2 - 2);
        double f = Math.Min(1, x - i);
        return Mag[i] * (1 - f) + Mag[i + 1] * f;
    }

    void Fft() {
        for (int i = 1, j = 0; i < n; i++) {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { double t = re[i]; re[i] = re[j]; re[j] = t; }
        }
        for (int len = 2; len <= n; len <<= 1)
            for (int k = 0; k < len / 2; k++) {
                double wr = cos[k * (n / len)], wi = sin[k * (n / len)];
                for (int i = k; i < n; i += len) {
                    int j = i + len / 2;
                    double xr = re[j] * wr - im[j] * wi, xi = re[j] * wi + im[j] * wr;
                    re[j] = re[i] - xr; im[j] = im[i] - xi;
                    re[i] += xr; im[i] += xi;
                }
            }
    }
}

class Analyzer {
    readonly Spectrum fast = new Spectrum(2048, 1024), fine = new Spectrum(8192, 1024);
    double reference = -30;

    // Fills levels with 0..1 per band.
    public void Run(SpotifyCapture cap, double[] levels) {
        fast.Update(cap);
        // More bars need finer bass detail; the small 19-bar view doesn't use it.
        double detail = Math.Min(1, (levels.Length - 19) / 20.0);
        if (detail > 0) fine.Update(cap);

        double top = -100;
        double lo = 50, ratio = Math.Pow(16000 / lo, 1.0 / levels.Length);
        for (int b = 0; b < levels.Length; b++) {
            double f0 = lo * Math.Pow(ratio, b), f1 = f0 * ratio, mid = Math.Sqrt(f0 * f1);
            double db = fast.Band(f0, f1);
            // All fine below 300 Hz, fading to all fast by 1200 Hz.
            double mix = detail * Math.Max(0, Math.Min(1, Math.Log(1200 / mid, 2) / 2));
            if (mix > 0) db += (fine.Band(f0, f1) - db) * mix;
            // Music falls off toward the treble, so tilt it up 3 dB per octave.
            db += 3 * Math.Log(mid / 1000, 2);
            levels[b] = db;
            top = Math.Max(top, db);
        }
        // Auto gain: Spotify's own volume slider changes what we hear, so follow the loudest band.
        if (top > reference) reference += (top - reference) * 0.3;
        else reference = Math.Max(-55, reference - 0.03);
        for (int b = 0; b < levels.Length; b++)
            levels[b] = Math.Max(0, Math.Min(1, (levels[b] - reference + 36) / 36));
    }
}

class Theme {
    public string Name;
    public int[] Stops;               // bar colours, top first
    public int Back, Dots, Peak, Accent, Accent2;
    public double Glow;
    public bool Zones;                // LEDs use solid green / yellow / red instead of the bar colours

    public static readonly Theme[] All = {
        // Winamp's default viscolor.txt.
        new Theme { Name = "Winamp classic", Zones = true, Dots = 0x182129, Peak = 0x969696, Accent = 0x29CE10, Accent2 = 0x188408,
            Stops = new[] { 0xEF3110, 0xCE2910, 0xD65A00, 0xD66600, 0xD67300, 0xC67B08, 0xDEA518, 0xD6B521,
                            0xBDDE29, 0x94DE21, 0x29CE10, 0x32BE10, 0x39B510, 0x319C08, 0x299400, 0x188408 } },
        new Theme { Name = "Neon", Back = 0x07030F, Dots = 0x1B0F2C, Peak = 0xE8FBFF, Accent = 0xFF2A9D, Accent2 = 0x7A1FFF, Glow = 1,
            Stops = new[] { 0x00F0FF, 0x9B30FF, 0xFF2A8A } },
        // Colours from the site's style.css.
        new Theme { Name = "Conspicuous Technologist", Back = 0x050510, Dots = 0x101A2A, Peak = 0xB0C8E0, Accent = 0x00D4FF, Accent2 = 0x7722BB, Glow = 0.8,
            Stops = new[] { 0xCC44FF, 0x6688FF, 0x00D4FF, 0x00AAFF } },
        new Theme { Name = "Album art" },
    };

    public static Theme FromArt(int[] c) {
        if (c == null) return All[1];
        var stops = new int[c.Length - 2];
        Array.Copy(c, 2, stops, 0, stops.Length);
        // Text and grid lines use the main colour. Deep blue is hard to read on black, so dark ones are lightened.
        double light = (.30 * (c[0] >> 16 & 255) + .59 * (c[0] >> 8 & 255) + .11 * (c[0] & 255)) / 255;
        return new Theme { Name = "Album art", Back = Mix(0x040406, c[0], 0.03), Dots = Mix(0x08080C, c[0], 0.13), Peak = Mix(stops[0], 0xFFFFFF, 0.6),
            Accent = Mix(c[0], 0xFFFFFF, Math.Max(0, .4 - light)), Accent2 = c[1], Glow = 0.9, Stops = stops };
    }

    public static int Mix(int from, int to, double t) {
        int c = 0;
        for (int shift = 0; shift <= 16; shift += 8) {
            int a = from >> shift & 255, b = to >> shift & 255;
            c |= (int)Math.Round(a + (b - a) * t) << shift;
        }
        return c;
    }

    public int Bar(double t) {        // 0 = top colour, 1 = bottom colour
        double x = t * (Stops.Length - 1);
        int i = Math.Min((int)x, Stops.Length - 2);
        return Mix(Stops[i], Stops[i + 1], x - i);
    }
}

class Settings {
    public bool Led, Crt, Grid, Rain, Title, See, TimeLeft, List, Lyrics, Mtv, OnTop = true;
    public int Clear = 50;            // how see-through see-through mode is, percent
    public int TvW, TvH;              // picture size of the TV set, which can be any shape; 0 = same as without the TV
    public int Theme, Scale = 6, X = int.MinValue, Y;
    public int Attach = 1, ListW = 462, ListH = 300, ListX, ListY, ListOff;   // playlist: 0 = floating, 1 = below the visualizer, 2 = above; ListOff = how far right of its left edge
    public string Path, Music = "";    // Music: last folder opened

    public void Load() {
        if (!System.IO.File.Exists(Path)) return;
        foreach (var line in System.IO.File.ReadAllLines(Path)) {
            int eq = line.IndexOf('=');
            var f = eq < 0 ? null : GetType().GetField(line.Substring(0, eq));
            if (f == null || f.Name == "Path") continue;
            try { f.SetValue(this, Convert.ChangeType(line.Substring(eq + 1), f.FieldType, System.Globalization.CultureInfo.InvariantCulture)); }
            catch (FormatException) { } catch (OverflowException) { }
        }
        Clear = Math.Max(0, Math.Min(90, Clear));
        Theme = Math.Max(0, Math.Min(global::Theme.All.Length - 1, Theme));
    }

    public void Save() {
        var text = new System.Text.StringBuilder();
        foreach (var f in GetType().GetFields())
            if (f.Name != "Path") text.AppendLine(f.Name + "=" + Convert.ToString(f.GetValue(this), System.Globalization.CultureInfo.InvariantCulture));
        try {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
            System.IO.File.WriteAllText(Path, text.ToString());
        } catch (System.IO.IOException) { } catch (UnauthorizedAccessException) { }
    }
}

class VizForm : Form {
    // Smallest grid is Winamp's analyzer: 19 bars, 3 px wide with a 1 px gap, 16 px tall.
    // Up to Block screen pixels per grid pixel it just scales; past that the grid grows instead.
    const int W = 19 * 4 + 1, H = 18, Block = 6;
    const int MinScale = 2, MaxScale = 48, Grip = 10;

    readonly SpotifyCapture cap;
    readonly TrackWatcher track = new TrackWatcher();
    readonly Settings set;
    readonly Player player;
    readonly PlaylistForm playlist;
    readonly LyricFinder finder;
    readonly LabelFinder labels;
    readonly CoverPopup bigCover = new CoverPopup();
    double onCover;                   // how long the mouse has been on the small cover
    TrackInfo Now { get { return cap.Own ? player.Info : track.Current; } }
    readonly Analyzer analyzer = new Analyzer();
    double[] levels = new double[0], bars = new double[0], peaks = new double[0], fall = new double[0]; // all 0..1
    int block, gridW, gridH;
    int pitch = 4, seg = 2;           // bar spacing, and LED segment spacing, in grid pixels
    int[] pixels;
    int vizH, strip, textPx, horizon, barsX, barsY;
    readonly Stopwatch clock = Stopwatch.StartNew();
    double last, rainTime, scroll, delta;
    bool fullScreen, listWasOpen;
    public bool FullScreen { get { return fullScreen; } }
    Point windowedAt;
    Theme theme;
    TrackInfo themeTrack;
    int themeIndex = -1;
    string drawnText, timer = "", drawnTimer;
    int ledW;                         // LED timer width in text pixels
    bool timerPressed;
    bool mayDrag, onBars;             // the mouse is down and hasn't moved yet, and whether that was on the bars
    Point downAt;
    double pauseAt = -1, pausedAt = -10, menuClosed = -10;   // when a click will pause the song, when one last did, and when the menu last closed
    byte[] drawnArt;
    int coverPx, artW;                // size of the cover inside its outline, and the room it takes up

    IntPtr dc, rc;
    Program scene, finish;
    Texture canvasTex, textTex, glyphTex, sceneTex, buttonTex, ledTex, coverTex, lyricTex, creditTex, floorTex, badgeTex;
    const int Cell = 11;              // window buttons are 11x11 pixel art: minimize, full screen, close
    double buttonShow, mouseMovedAt = -10;
    Point mouseWas;
    Rectangle words;                  // where the lyrics are in the picture; empty when there are none
    string drawnWords;
    double glitchAt = -1, glitchFrom = -100;   // when the CRT next acts up, and when it last started to
    bool degauss;                     // that one was a degauss, not static
    public int ForceGlitch;           // testing only: every few seconds, 1 = static, 2 = degauss
    Rectangle plate, listKey, modeKey;   // the TV's nameplate, its playlist button and its Expert / Novice switch
    bool keyPressed, modePressed;
    bool OnKey(Point p) { return Panel > 0 && listKey.Contains(p); }
    bool OnMode(Point p) { return Panel > 0 && modeKey.Contains(p); }
    int plateFor;
    bool crtForMtv;                   // MTV mode turned CRT on by itself
    double dial;                      // the TV's channel knob, in radians
    int channel;
    string dialSong;
    double wordsShow, lineShow;       // 0 to 1: all of the lyrics fading in or out, and the change from one line to the next
    // Now and then the album art rides in on the synthwave grid.
    const int TileSize = 3;           // in grid squares
    const double GridSpeed = 1.1, GridDepth = 2.2;   // the same numbers as in the Scene shader
    readonly Random dice = new Random();
    int tileX;
    double tileY, tileAt = -1;        // near edge, and when the next one sets off
    bool tileOut;
    string tileSong;
    Rectangle credits;                // the music video credits in the picture
    double creditShow;                // 0 to 1 as they fade in and out
    string drawnCredits;
    int wordsTop, wordRows;           // untimed lyrics: first row shown, and how many rows there are
    int wordsGoal;                    // the row to show once the current ones have faded out
    bool wordsPressed;
    Lyrics wrapped;
    int wrappedFor;
    readonly System.Collections.Generic.List<string> rowsOfWords = new System.Collections.Generic.List<string>();
    int hot = -1, pressed = -1, buttonsDrawn = -1;
    public int ForceHover = -1;       // testing only: pretend the mouse is over this button
    readonly Texture[] emit = new Texture[2];
    readonly int[] fbo = new int[2];
    int turn;

    [StructLayout(LayoutKind.Sequential)] struct Blur { public int Flags; public bool Enable; public IntPtr Region; public bool Max; }
    [StructLayout(LayoutKind.Sequential)] struct Msg { public IntPtr Hwnd; public int Message; public IntPtr W, L; public int Time, X, Y; }
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool PeekMessage(out Msg m, IntPtr h, int min, int max, int remove);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("dwmapi.dll")] static extern int DwmEnableBlurBehindWindow(IntPtr h, ref Blur b);

    public VizForm(SpotifyCapture c, Settings s, double volume) {
        cap = c;
        set = s;
        Text = "Spotify Viz";
        FormBorderStyle = FormBorderStyle.None;
        SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        TopMost = set.OnTop;
        set.Scale = Math.Max(MinScale, Math.Min(MaxScale, set.Scale));
        ClientSize = WindowSize();
        StartPosition = FormStartPosition.CenterScreen;
        if (set.X != int.MinValue) {
            var spot = new Rectangle(set.X, set.Y, ClientSize.Width, ClientSize.Height);
            foreach (var screen in Screen.AllScreens) {
                var seen = Rectangle.Intersect(screen.WorkingArea, spot);
                if (seen.Width >= 60 && seen.Height >= 30) { StartPosition = FormStartPosition.Manual; Location = spot.Location; }
            }
        }
        finder = new LyricFinder(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(set.Path), "lyrics"));
        labels = new LabelFinder(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(set.Path), "labels"));
        BuildMenu();
        StartGraphics();
        player = new Player(this, volume);
        playlist = new PlaylistForm(this, player, set, paths => Open(paths, true), i => { cap.Own = true; player.PlayAt(i); }, key => Do(key));
        playlist.ContextMenuStrip = ContextMenuStrip;
        player.Changed += delegate { if (player.Files.Count == 0) cap.Own = false; };   // emptied the list: back to Spotify
        LocationChanged += delegate { playlist.Follow(); };
        SizeChanged += delegate { playlist.Follow(); };
        AllowDrop = true;
        DragEnter += delegate(object o, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        DragDrop += delegate(object o, DragEventArgs e) { Open((string[])e.Data.GetData(DataFormats.FileDrop), false); };
    }

    // Draw whenever Windows has nothing else for us; the timer covers menus and window dragging.
    public void RunLoop() {
        timeBeginPeriod(1);   // without this, short sleeps round up to a whole frame
        var timer = new System.Windows.Forms.Timer { Interval = 15 };
        timer.Tick += delegate { if (clock.Elapsed.TotalSeconds - last > 0.03) Frame(); };
        timer.Start();
        Application.Idle += delegate {
            Msg m;
            while (!IsDisposed && !PeekMessage(out m, IntPtr.Zero, 0, 0, 0)) {
                if (WindowState == FormWindowState.Minimized) { Thread.Sleep(50); continue; }
                double wait = 0.006 - (clock.Elapsed.TotalSeconds - last);
                if (wait > 0) Thread.Sleep((int)(wait * 1000) + 1);
                Frame();
            }
        };
        Shown += delegate { if (player.Files.Count == 0) player.Restore(ListFile); if (set.List) { playlist.Open(); Activate(); } };
        Application.Run(this);
    }

    // Dropping on the visualizer starts a new list. Dropping on the playlist adds to it.
    public void Open(string[] paths, bool add) {
        ThreadPool.QueueUserWorkItem(delegate {
            var files = Player.Find(paths);
            try {
                BeginInvoke((Action)delegate {
                    if (files.Count == 0) return;
                    if (!add || player.Index < 0) cap.Own = true;
                    player.Load(files, add);
                });
            } catch (InvalidOperationException) { }
        });
    }

    void OpenFiles() {
        using (var pick = new OpenFileDialog { Multiselect = true, Filter = Player.Filter, InitialDirectory = set.Music })
            if (pick.ShowDialog(this) == DialogResult.OK) { set.Music = System.IO.Path.GetDirectoryName(pick.FileName); set.Save(); Open(pick.FileNames, false); }
    }

    void OpenFolder() {
        using (var pick = new FolderBrowserDialog { Description = "Pick a folder of music", ShowNewFolderButton = false, SelectedPath = set.Music })
            if (pick.ShowDialog(this) == DialogResult.OK) { set.Music = pick.SelectedPath; set.Save(); Open(new[] { pick.SelectedPath }, false); }
    }

    string ListFile { get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(set.Path), "playlist.txt"); } }

    void TogglePlaylist() { if (playlist.Visible) playlist.Hide(); else playlist.Open(); }

    void BuildMenu() {
        var menu = new ContextMenuStrip();
        var status = new ToolStripMenuItem("") { Enabled = false };
        menu.Items.Add(status);
        menu.Items.Add(new ToolStripSeparator());
        Item(menu, "Open files...", "O", Keys.O);
        menu.Items.Add("Open folder...", null, delegate { OpenFolder(); });
        var showList = Item(menu, "Playlist", "P", Keys.P);
        var controls = new[] { Item(menu, "Play / pause", "Space", Keys.Space), Item(menu, "Previous", "Left", Keys.Left), Item(menu, "Next", "Right", Keys.Right) };
        var back = new ToolStripMenuItem("Back to Spotify", null, delegate { player.Pause(); cap.Own = false; });
        menu.Items.Add(back);
        menu.Items.Add(new ToolStripSeparator());
        var themes = new ToolStripMenuItem("Theme");
        for (int i = 0; i < Theme.All.Length; i++) {
            int n = i;
            themes.DropDownItems.Add(new ToolStripMenuItem(Theme.All[i].Name, null, delegate { set.Theme = n; set.Save(); }));
        }
        themes.ShortcutKeyDisplayString = "T";
        menu.Items.Add(themes);
        var led = Item(menu, "LED style", "B", Keys.B);
        menu.Items.Add(new ToolStripSeparator());
        var title = Item(menu, "Song title", "N", Keys.N);
        var lyrics = Item(menu, "Karaoke mode", "L", Keys.L);
        var rain = Item(menu, "Code rain", "R", Keys.R);
        var grid = Item(menu, "Synthwave grid (bigger sizes)", "G", Keys.G);
        var crt = Item(menu, "CRT", "C", Keys.C);
        var mtv = Item(menu, "MTV mode (looks labels up on musicbrainz.org)", "M", Keys.M);
        var see = Item(menu, "See-through", "S", Keys.S);
        var amount = new ToolStripMenuItem("") { Enabled = false };
        var slider = new TrackBar { Minimum = 0, Maximum = 90, TickStyle = TickStyle.None, AutoSize = false,
            Size = new Size(200, 30), SmallChange = 5, LargeChange = 10, BackColor = ProfessionalColors.ToolStripDropDownBackground };
        slider.ValueChanged += delegate {
            amount.Text = "See-through amount: " + slider.Value + "%";
            if (slider.Value == set.Clear) return;
            set.Clear = slider.Value;
            if (!set.See) { Do(Keys.S); see.Checked = true; }   // moving it means you want to see it
        };
        menu.Items.Add(amount);
        menu.Items.Add(new ToolStripControlHost(slider) { AutoSize = false, Size = new Size(200, 30) });
        menu.Closed += delegate { set.Save(); menuClosed = clock.Elapsed.TotalSeconds; };
        menu.Items.Add(new ToolStripSeparator());
        var top = new ToolStripMenuItem("Always on top", null, delegate { TopMost = set.OnTop = !set.OnTop; set.Save(); });
        menu.Items.Add(top);
        Item(menu, "Bigger", "+", Keys.Add);
        Item(menu, "Smaller", "-", Keys.Subtract);
        Item(menu, "Full screen", "F11", Keys.F11);
        menu.Items.Add("Exit", null, delegate { Close(); });
        menu.Opening += delegate {
            status.Text = cap.Status;
            slider.Value = set.Clear;
            foreach (var item in controls) item.Enabled = player.Files.Count > 0 || track.Found;
            showList.Checked = playlist.Visible;
            back.Visible = cap.Own;
            amount.Text = "See-through amount: " + set.Clear + "%";
            lyrics.Checked = set.Lyrics; mtv.Checked = set.Mtv;
            string state = finder.State;
            lyrics.Text = "Karaoke mode" + (!set.Lyrics ? " (looks lyrics up on lrclib.net)" : state == "searching" ? " (searching)" : state == "none" ? " (no lyrics for this song)"
                : state == "offline" ? " (can't reach lrclib.net)" : state == "plain" ? " (not timed, click them for the next lines)" : "");
            led.Checked = set.Led; title.Checked = set.Title; rain.Checked = set.Rain; grid.Checked = set.Grid;
            crt.Checked = set.Crt; see.Checked = set.See; top.Checked = set.OnTop;
            for (int i = 0; i < themes.DropDownItems.Count; i++) ((ToolStripMenuItem)themes.DropDownItems[i]).Checked = i == set.Theme;
        };
        ContextMenuStrip = menu;
    }

    ToolStripMenuItem Item(ContextMenuStrip menu, string text, string shown, Keys key) {
        var item = new ToolStripMenuItem(text, null, delegate { Do(key); }) { ShortcutKeyDisplayString = shown };
        menu.Items.Add(item);
        return item;
    }

    bool Do(Keys key) {
        switch (key) {
            case Keys.Add: case Keys.Oemplus: case Keys.Oemplus | Keys.Shift: Rescale(1); return true;
            case Keys.Subtract: case Keys.OemMinus: Rescale(-1); return true;
            case Keys.O: OpenFiles(); return true;
            case Keys.P: TogglePlaylist(); return true;
            case Keys.Space: PlayPause(); return true;
            case Keys.Play:                                                // the playlist's own play button
                if (player.Files.Count == 0) return true;
                if (cap.Own) player.Toggle(); else { cap.Own = true; player.Resume(); }
                return true;
            case Keys.Left: case Keys.Right:
                Skip(key == Keys.Left ? -1 : 1);
                return true;
            case Keys.D: if (set.Crt) { degauss = !degauss; glitchFrom = last; } return true;   // see a CRT glitch now: degauss, then static, in turn
            case Keys.F11: ToggleFullScreen(); return true;
            case Keys.Escape: if (fullScreen) ToggleFullScreen(); return true;
            case Keys.T: set.Theme = (set.Theme + 1) % Theme.All.Length; break;
            case Keys.B: set.Led = !set.Led; break;
            case Keys.L: set.Lyrics = !set.Lyrics; if (!fullScreen) ClientSize = WindowSize(); break;
            case Keys.R: set.Rain = !set.Rain; break;
            case Keys.G: set.Grid = !set.Grid; break;
            case Keys.M: case Keys.C:
                int before = Bezel;
                if (key == Keys.C) { set.Crt = !set.Crt; crtForMtv = false; }
                else {
                    set.Mtv = !set.Mtv;                                    // it's a TV, so CRT comes on with it and goes off again
                    if (set.Mtv && !set.Crt) set.Crt = crtForMtv = true;
                    else if (!set.Mtv && crtForMtv) set.Crt = crtForMtv = false;
                }
                int moved = before - Bezel;     // grow outward so the picture stays put
                if (!fullScreen) Bounds = new Rectangle(new Point(Left + moved, Top + moved), WindowSize());
                break;
            case Keys.S: set.See = !set.See; if (fullScreen) Bounds = FullBounds(); break;
            case Keys.N: set.Title = !set.Title; if (!fullScreen) ClientSize = WindowSize(); break;
            default: return false;
        }
        set.Save();
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key) { return Do(key) || base.ProcessCmdKey(ref msg, key); }
    protected override void OnMouseWheel(MouseEventArgs e) {
        // Over untimed lyrics the wheel moves them back or ahead. Anywhere else it resizes.
        if (OnWords(e.Location)) wordsGoal = TopRow(wordsGoal - Math.Sign(e.Delta));
        else Rescale(Math.Sign(e.Delta));
    }

    protected override void OnMouseDown(MouseEventArgs e) {
        if (e.Button != MouseButtons.Left) return;
        pressed = ButtonAt(e.Location);
        if (pressed >= 0) return;
        keyPressed = OnKey(e.Location);
        modePressed = OnMode(e.Location);
        if (keyPressed || modePressed) return;
        timerPressed = TimerBox.Contains(e.Location);
        if (timerPressed) return;
        wordsPressed = OnWords(e.Location);
        if (wordsPressed) return;
        double now = clock.Elapsed.TotalSeconds;
        if (e.Clicks == 2) {
            // The first click of a double-click isn't a pause. If it already paused, undo that.
            if (pauseAt < 0 && now - pausedAt < .6) { if (cap.Own) player.Toggle(); else track.Toggle(); }
            pauseAt = pausedAt = -10;
            if (Panel > 0 && !new Rectangle(new Point(Bezel, Bezel), Inner).Contains(e.Location)) StandardTv(); else ToggleFullScreen();
            return;
        }
        mayDrag = true;
        downAt = e.Location;
        onBars = new Rectangle(Bezel, Bezel, Inner.Width, vizH).Contains(e.Location) && now - menuClosed > .3;   // a click that only closes the menu doesn't count
    }

    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if (!mayDrag || Math.Abs(e.X - downAt.X) < 4 && Math.Abs(e.Y - downAt.Y) < 4) return;
        mayDrag = false;
        if (fullScreen || e.Button != MouseButtons.Left) return;
        ReleaseCapture();
        SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // drag as if by the title bar
    }

    // The song on the display, for the playlist's slider.
    public double SongAt { get { return cap.Own ? player.Position : track.Time.Now; } }
    public double SongLength { get { return cap.Own ? player.Length : track.Time.Length; } }
    public void SeekSong(double seconds) { if (cap.Own) player.Seek(seconds); else track.Seek(seconds); }

    // The playlist's Expert / Novice switch. Off pauses Spotify and hands the display to the playlist.
    public bool SpotifyOn { get { return !cap.Own; } }
    public void SwitchSpotify() {
        bool on = cap.Own;
        if (on) player.Pause();
        cap.Own = !on;
        if (track.Found) track.Play(on);
    }

    // Skips a song in whichever is playing, by the same rule as PlayPause.
    void Skip(int by) {
        if (!(cap.Own && player.Playing) && track.Time.Playing) cap.Own = false;
        if (!cap.Own && track.Found) { track.Skip(by); return; }
        if (player.Files.Count == 0) return;
        cap.Own = true;
        player.Skip(by);
    }

    // Pauses whichever is playing. With nothing playing, resumes whatever is on the display.
    void PlayPause() {
        if (cap.Own && player.Playing) { player.Toggle(); return; }
        if (track.Time.Playing) cap.Own = false;                           // Spotify is on, even if a stopped file is on the display
        if (!cap.Own && track.Found) { track.Toggle(); return; }
        if (player.Files.Count == 0) return;
        cap.Own = true;
        player.Resume();
    }

    protected override void OnMouseUp(MouseEventArgs e) {
        int hit = e.Button == MouseButtons.Left ? ButtonAt(e.Location) : -1;
        if (hit >= 0 && hit == pressed) {
            if (hit == 0) WindowState = FormWindowState.Minimized;
            else if (hit == 1) ToggleFullScreen();
            else Close();
        }
        pressed = -1;
        if (keyPressed && OnKey(e.Location)) TogglePlaylist();
        if (modePressed && OnMode(e.Location)) SwitchSpotify();
        keyPressed = modePressed = false;
        if (timerPressed && TimerBox.Contains(e.Location)) { set.TimeLeft = !set.TimeLeft; set.Save(); }
        timerPressed = false;
        if (wordsPressed && OnWords(e.Location)) wordsGoal = TopRow(wordsGoal + LyricRows);   // on to the next lines
        wordsPressed = false;
        if (mayDrag && onBars && e.Button == MouseButtons.Left) pauseAt = clock.Elapsed.TotalSeconds + .25;   // wait a moment, in case it's a double-click
        mayDrag = false;
        base.OnMouseUp(e);
    }

    Rectangle TimerBox {
        get { return set.Title ? new Rectangle(Bezel + Inner.Width - ledW * textPx, Bezel + vizH, ledW * textPx, strip) : Rectangle.Empty; }
    }

    int ButtonPx { get { return Inner.Width < W * 4 ? 1 : Inner.Width < 1400 ? 2 : 3; } }
    Rectangle ButtonBox {
        get {
            int px = ButtonPx, w = Cell * 3 * px, gap = 3 * px;
            return new Rectangle(Bezel + Inner.Width - gap - w, Bezel + gap, w, Cell * px);
        }
    }
    int ButtonAt(Point p) {
        var box = ButtonBox;
        return buttonShow > 0.2 && box.Contains(p) ? (p.X - box.X) / (Cell * ButtonPx) : -1;
    }

    // The buttons fade in while the mouse is over the window. In full screen they hide again when it rests.
    void TrackMouse() {
        var at = Cursor.Position;
        if (at != mouseWas) { mouseWas = at; mouseMovedAt = last; }
        bool over = Bounds.Contains(at) && WindowFromPoint(at) == Handle;
        bool show = ForceHover >= 0 || over && (!fullScreen || last - mouseMovedAt < 2);
        buttonShow = Math.Max(0, Math.Min(1, buttonShow + (show ? 1 : -1) * delta / 0.15));
        onCover = ForceHover == 3 || over && MouseButtons == MouseButtons.None && ArtBox.Contains(PointToClient(at)) ? onCover + delta : 0;
        if (onCover > 0.12 && drawnArt != null) bigCover.ShowFor(this, RectangleToScreen(ArtBox), drawnArt, theme.Accent);
        else if (bigCover.Visible) bigCover.Hide();
        hot = ForceHover >= 0 ? ForceHover : over ? ButtonAt(PointToClient(at)) : -1;
    }

    void DrawButtons() {
        int state = (hot + 1) * 2 + (fullScreen ? 1 : 0);
        if (state == buttonsDrawn) return;
        buttonsDrawn = state;
        string[][] icons = {
            new[] { "", "", "", "", "", "", "", "  #######" },
            fullScreen
                ? new[] { "", "", "    #####", "    #   #", "  ##### #", "  #   # #", "  #   ###", "  #   #", "  #####" }
                : new[] { "", "", "  #######", "  #######", "  #     #", "  #     #", "  #     #", "  #     #", "  #######" },
            new[] { "", "", "  #     #", "   #   #", "    # #", "     #", "    # #", "   #   #", "  #     #" } };
        var art = new int[Cell * 3 * Cell];
        for (int n = 0; n < 3; n++)
            for (int y = 0; y < Cell; y++)
                for (int x = 0; x < Cell; x++) {
                    bool ink = y < icons[n].Length && x < icons[n][y].Length && icons[n][y][x] == '#';
                    int back = n != hot ? unchecked((int)0xC814161C) : n == 2 ? unchecked((int)0xFFC42B1C) : unchecked((int)0xF0444B5C);
                    art[y * Cell * 3 + n * Cell + x] = ink ? unchecked((int)(n == hot ? 0xFFFFFFFF : 0xFFC8CCD6)) : back;
                }
        buttonTex.Set(Cell * 3, Cell, art);
    }

    protected override void OnFormClosing(FormClosingEventArgs e) {
        var at = fullScreen ? windowedAt : WindowState == FormWindowState.Minimized ? RestoreBounds.Location : Location;
        set.X = at.X; set.Y = at.Y;
        set.List = playlist.Visible || fullScreen && listWasOpen;   // full screen only hides it for now
        set.Save();
        player.Save(ListFile);
        player.Close();
        base.OnFormClosing(e);
    }

    static int TextPx(int width) { return width < W * Block ? 1 : 2 + (width - W * Block) / 1000; }
    const int StripRows = 15;         // height of the title strip in text pixels; the title itself is 13
    int StripFor(int width) { return set.Title ? TextPx(width) * StripRows : 0; }
    // Karaoke mode's strip, below the title.
    const int LyricRows = 3;
    static int LyricPx(int width) { return Math.Max(width < 300 ? 10 : 11, Math.Min(64, width / 66)); }
    static int LyricRowH(int width) { return LyricPx(width) * 5 / 4; }
    int LyricsFor(int width) { return set.Lyrics ? LyricRowH(width) * LyricRows + LyricPx(width) / 2 : 0; }
    // Thickness of the CRT's plastic surround, which goes around the picture instead of over it.
    // Full screen doesn't get one.
    int BezelFor(int width) { return set.Crt ? Math.Max(9, Math.Min(44, 14 + (width - W * Block) / 48)) : 0; }
    int Bezel { get { return fullScreen ? 0 : BezelFor(PicW); } }
    // MTV mode turns the frame into a TV set, with a panel of knobs on the right.
    bool Tv { get { return set.Crt && set.Mtv; } }
    int PanelFor(int width, int height) { return Tv ? Math.Max(36, Math.Min(width * 18 / 100, height * 8 / 10)) : 0; }
    int Panel { get { return fullScreen ? 0 : PanelFor(PicW, PicH); } }
    // The TV is a bit taller below the screen, to fit its nameplate.
    int ChinFor(int width) { return Tv ? Math.Max(12, Math.Min(48, width / 32)) : 0; }
    int Chin { get { return fullScreen ? 0 : ChinFor(PicW); } }
    // Size of the bars' part of the window.
    int PicW { get { return Tv && set.TvW > 0 ? Math.Max(W * MinScale, Math.Min(W * MaxScale, set.TvW)) : W * set.Scale; } }
    int PicH { get { return Tv && set.TvH > 0 ? Math.Max(H * MinScale, Math.Min(W * MaxScale, set.TvH)) : H * set.Scale; } }
    Size Inner { get { int b = Bezel * 2; return new Size(Math.Max(1, ClientSize.Width - b - Panel), Math.Max(1, ClientSize.Height - b - Chin)); } }
    Size WindowSize() {
        int w = PicW, h = PicH;
        return new Size(w + BezelFor(w) * 2 + PanelFor(w, h), h + Extra(w));
    }
    // Height of everything that isn't bars.
    int Extra(int width) { return StripFor(width) + LyricsFor(width) + BezelFor(width) * 2 + ChinFor(width); }

    // Double-clicking the TV itself, not the picture, brings back a normal 4:3 set, centered where it was.
    void StandardTv() {
        set.TvW = 640;
        set.TvH = 480 - StripFor(640) - LyricsFor(640);
        var size = WindowSize();
        var area = Screen.FromControl(this).WorkingArea;
        Bounds = new Rectangle(new Point(Math.Max(area.Left, Math.Min(area.Right - size.Width, Left + (Width - size.Width) / 2)),
            Math.Max(area.Top, Math.Min(area.Bottom - size.Height, Top + (Height - size.Height) / 2))), size);
        set.Save();
    }

    // Fits the TV's picture to a window of this size.
    void FitTv(int width, int height) {
        int w = W * MinScale, over = W * MaxScale + 1;                      // w always fits, over never does
        while (over - w > 1) {
            int mid = (w + over) / 2;
            if (mid + BezelFor(mid) * 2 + PanelFor(mid, height - Extra(mid)) <= width) w = mid; else over = mid;
        }
        set.TvW = w;
        set.TvH = Math.Max(H * MinScale, height - Extra(w));
    }

    void Rescale(int d) {
        if (fullScreen) return;
        if (Tv) {                                                          // keeps whatever shape it has
            int w = PicW, h = PicH, to = Math.Max(W * MinScale, Math.Min(W * MaxScale, w + d * W));
            set.TvW = to;
            set.TvH = Math.Max(H * MinScale, (int)Math.Round(h * (double)to / w));
            var size = WindowSize();
            var most = Screen.FromControl(this).WorkingArea.Size;
            if (d > 0 && (size.Width > most.Width || size.Height > most.Height)) { set.TvW = w; set.TvH = h; }   // as big as the screen allows
        } else set.Scale = Math.Max(MinScale, Math.Min(MaxScale, set.Scale + d));
        ClientSize = WindowSize();
        set.Save();
    }

    // Windows stops blending a window that exactly covers the screen, so see-through is a pixel taller.
    Rectangle FullBounds() {
        var b = Screen.FromControl(this).Bounds;
        if (set.See) b.Height++;
        return b;
    }

    void ToggleFullScreen() {
        // An attached playlist steps aside for full screen. P still brings it up over the bottom.
        if (!fullScreen) { listWasOpen = playlist.Visible && playlist.Attached; if (listWasOpen) playlist.Hide(); }
        fullScreen = !fullScreen;
        if (fullScreen) { windowedAt = Location; Bounds = FullBounds(); }
        else {
            Bounds = new Rectangle(windowedAt, WindowSize());
            if (listWasOpen && !playlist.Visible) { playlist.Open(); Activate(); }
        }
    }

    protected override CreateParams CreateParams {
        get { var p = base.CreateParams; p.ClassStyle |= 0x20; p.Style |= 0x20000; return p; }   // CS_OWNDC for OpenGL; WS_MINIMIZEBOX so the taskbar can minimize it
    }

    protected override void WndProc(ref Message m) {
        if (m.Msg == 0xA3 && Panel > 0) { StandardTv(); return; }          // double-click on the TV's resizing edge
        base.WndProc(ref m);
        if (fullScreen) return;
        if (m.Msg == 0x84) {          // WM_NCHITTEST: make the edges and corners grabbable
            int xy = unchecked((int)m.LParam.ToInt64());
            var p = PointToClient(new Point((short)xy, (short)(xy >> 16)));
            int col = p.X < Grip ? 0 : p.X >= ClientSize.Width - Grip ? 2 : 1;
            int row = p.Y < Grip ? 0 : p.Y >= ClientSize.Height - Grip ? 2 : 1;
            // The timer sits in the corner, so leave it clickable and keep just a thin edge for resizing.
            bool onTimer = TimerBox.Contains(p) && p.X < ClientSize.Width - 3 && p.Y < ClientSize.Height - 3;
            if ((row != 1 || col != 1) && ButtonAt(p) < 0 && !onTimer && !OnKey(p) && !OnMode(p))
                m.Result = (IntPtr)new[] { 13, 12, 14, 10, 1, 11, 16, 15, 17 }[row * 3 + col];
        } else if (m.Msg == 0x214) {  // WM_SIZING: snap to whole pixel sizes and keep the shape, except for the TV
            int edge = m.WParam.ToInt32();
            int l = Marshal.ReadInt32(m.LParam, 0), t = Marshal.ReadInt32(m.LParam, 4);
            int r = Marshal.ReadInt32(m.LParam, 8), b = Marshal.ReadInt32(m.LParam, 12);
            if (Tv) FitTv(r - l, b - t);
            else {
                int rim = Bezel * 2;
                double sx = (r - l - rim) / (double)W, sy = (b - t - rim - StripFor(W * set.Scale) - LyricsFor(W * set.Scale)) / (double)H;
                double want = edge <= 2 ? sx : edge == 3 || edge == 6 ? sy : Math.Max(sx, sy);
                set.Scale = Math.Max(MinScale, Math.Min(MaxScale, (int)Math.Round(want)));
            }
            var size = WindowSize();
            if (edge == 1 || edge == 4 || edge == 7) l = r - size.Width; else r = l + size.Width;
            if (edge >= 3 && edge <= 5) t = b - size.Height; else b = t + size.Height;
            Marshal.WriteInt32(m.LParam, 0, l); Marshal.WriteInt32(m.LParam, 4, t);
            Marshal.WriteInt32(m.LParam, 8, r); Marshal.WriteInt32(m.LParam, 12, b);
            m.Result = (IntPtr)1;
        }
    }

    // Picks the block size and grid for the current window size.
    void FitGrid() {
        var area = Inner;
        textPx = TextPx(area.Width);
        strip = StripFor(area.Width);
        vizH = Math.Max(1, area.Height - strip - LyricsFor(area.Width));
        horizon = set.Grid && vizH >= 200 ? (int)(vizH * 0.64) : 0;
        int room = horizon > 0 ? horizon : vizH;
        int size = Math.Max(1, Math.Min(Block, area.Width / W));
        size = Math.Max(size, area.Width / 320);   // keep blocks in proportion on 1440p and 4K
        int h = Math.Max(3, room / size);
        // LED bars get fatter as the window grows, topping out around 32 bars of 44 segments.
        pitch = set.Led ? Math.Max(4, Math.Min(10, area.Width / size / 32)) : 4;
        seg = Math.Max(2, Math.Min(4, (h - 2) / 44));
        int count = Math.Max(1, (area.Width / size - 1) / pitch), w = count * pitch + 1;
        block = size;
        barsX = (area.Width - w * size) / 2;
        // With the floor on, the bars stand right on the horizon.
        barsY = horizon > 0 ? horizon - (h - 1) * size : (room - h * size) / 2;
        if (pixels == null || w != gridW || h != gridH) { gridW = w; gridH = h; pixels = new int[w * h]; }
        if (count == bars.Length) return;
        levels = new double[count];
        bars = Spread(bars, count); peaks = Spread(peaks, count); fall = Spread(fall, count);
    }

    // Carries bar heights over to a new bar count so resizing doesn't blink.
    static double[] Spread(double[] old, int count) {
        var a = new double[count];
        if (old.Length > 0) for (int i = 0; i < count; i++) a[i] = old[i * old.Length / count];
        return a;
    }

    void Step() {
        FitGrid();
        double now = clock.Elapsed.TotalSeconds;
        delta = Math.Min(0.1, now - last);
        last = now;
        var info = Now;
        if (themeIndex != set.Theme || themeTrack != info) {
            theme = set.Theme == Theme.All.Length - 1 ? Theme.FromArt(info.ArtColors) : Theme.All[set.Theme];
            themeIndex = set.Theme; themeTrack = info;
        }
        analyzer.Run(cap, levels);
        double loud = 0;
        for (int b = 0; b < bars.Length; b++) {
            bars[b] = Math.Max(levels[b], bars[b] - 2.5 * delta);
            if (bars[b] >= peaks[b]) { peaks[b] = bars[b]; fall[b] = 0; }
            else { fall[b] += 1.5625 * delta; peaks[b] = Math.Max(0, peaks[b] - fall[b] * delta); }
            loud += bars[b] / bars.Length;
        }
        rainTime += delta * (0.35 + 2.2 * loud);
        scroll += delta * 28;
        Array.Clear(pixels, 0, pixels.Length);
        // Dots and unlit LEDs would sit on top of the backgrounds, so they step aside.
        bool plain = !set.Rain && horizon == 0;
        if (set.Led) PaintLeds(plain); else PaintBars(plain);
    }

    const int Lit = unchecked((int)0xFF000000), Dim = unchecked((int)0x80000000);

    void PaintBars(bool dots) {
        int rows = gridH - 2;
        if (dots)
            for (int y = 1; y < gridH; y += 2)
                for (int x = 0; x < gridW; x += 2) pixels[y * gridW + x] = Dim | theme.Dots;
        for (int i = 0; i < rows; i++) {
            int color = Lit | theme.Bar(rows > 1 ? (rows - 1 - i) / (double)(rows - 1) : 1), row = (gridH - 2 - i) * gridW;
            for (int b = 0; b < bars.Length; b++)
                if (i < (int)Math.Round(bars[b] * rows))
                    for (int x = 1 + b * 4; x < 4 + b * 4; x++) pixels[row + x] = color;
        }
        for (int b = 0; b < bars.Length; b++) {
            int p = (int)Math.Round(peaks[b] * rows);
            if (p > 0) for (int x = 1 + b * 4; x < 4 + b * 4; x++) pixels[(gridH - 1 - p) * gridW + x] = Lit | theme.Peak;
        }
    }

    void PaintLeds(bool unlitToo) {
        int count = Math.Max(1, (gridH - 2) / seg);
        for (int i = 0; i < count; i++) {
            double at = (i + 0.5) / count;
            int lit = !theme.Zones ? theme.Bar(1 - at) : at > 0.82 ? 0xEF3110 : at > 0.62 ? 0xDEB518 : 0x29CE10;
            int unlit = (lit >> 3) & 0x1F1F1F;
            for (int b = 0; b < bars.Length; b++) {
                bool on = i < (int)Math.Round(bars[b] * count) || i == (int)Math.Round(peaks[b] * count) - 1;
                if (!on && !unlitToo) continue;
                for (int y = 0; y < seg - 1; y++)
                    for (int x = 1; x < pitch; x++)
                        pixels[(gridH - 2 - i * seg - y) * gridW + b * pitch + x] = on ? Lit | lit : Dim | unlit;
            }
        }
    }

    void StartGraphics() {
        dc = GetDC(Handle);
        rc = GL.Start(dc);
        var blur = new Blur { Flags = 3, Enable = true, Region = CreateRectRgn(0, 0, -1, -1) };
        DwmEnableBlurBehindWindow(Handle, ref blur);   // empty blur region = honour our alpha channel
        DeleteObject(blur.Region);
        scene = new Program(Shaders.Scene);
        finish = new Program(Shaders.Finish);
        canvasTex = new Texture(false, false);
        textTex = new Texture(false, false);
        glyphTex = new Texture(false, false);
        buttonTex = new Texture(false, false);
        ledTex = new Texture(false, false);
        coverTex = new Texture(false, false);
        lyricTex = new Texture(false, false);
        creditTex = new Texture(false, false);
        floorTex = new Texture(true, true);
        badgeTex = new Texture(false, false);
        sceneTex = new Texture(true, false);
        for (int i = 0; i < 2; i++) { emit[i] = new Texture(true, true); GL.GenFramebuffers(1, out fbo[i]); }
        SetTexture(glyphTex, Glyphs());
    }

    static void SetTexture(Texture t, Bitmap bmp) {
        var data = new int[bmp.Width * bmp.Height];
        var d = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(d.Scan0, data, 0, data.Length);
        bmp.UnlockBits(d);
        t.Set(bmp.Width, bmp.Height, data);
        bmp.Dispose();
    }

    // 64 mirrored half-width katakana and digits, 8x12 each.
    static Bitmap Glyphs() {
        var sheet = new Bitmap(64, 96, PixelFormat.Format32bppArgb);
        using (var font = new Font("MS Gothic", 12, GraphicsUnit.Pixel))
            for (int i = 0; i < 64; i++)
                using (var one = new Bitmap(8, 12, PixelFormat.Format32bppArgb)) {
                    using (var g = Graphics.FromImage(one)) {
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
                        string c = i < 56 ? ((char)(0xFF66 + i)).ToString() : (i - 56 + 2).ToString();
                        g.DrawString(c, font, Brushes.White, 1, 0, StringFormat.GenericTypographic);
                    }
                    for (int y = 0; y < 12; y++)
                        for (int x = 0; x < 8; x++) sheet.SetPixel(i % 8 * 8 + 7 - x, i / 8 * 12 + y, one.GetPixel(x, y));
                }
        return sheet;
    }

    // Outer size of the art's outline. Stays clear of the window's bevelled bottom edge.
    int ArtFrame { get { return strip - Math.Max(3, textPx * 2); } }

    Rectangle ArtBox {
        get { return set.Title && artW > 0 ? new Rectangle(Bezel + Inner.Width - ledW * textPx - artW + textPx, Bezel + vizH, ArtFrame, ArtFrame) : Rectangle.Empty; }
    }

    // Shrinks the album art to the exact size it's shown at, cropped square.
    void DrawCover() {
        var art = Now.Art;
        int size = ArtFrame - textPx * 2;
        if (art == drawnArt && size == coverPx) return;
        drawnArt = art; coverPx = size;
        artW = 0;
        if (art == null) return;
        try {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) CoverPopup.DrawArt(g, art, new Rectangle(0, 0, size, size));
            SetTexture(coverTex, bmp);
            artW = strip + textPx;
        } catch (ArgumentException) { }                                    // not a picture Windows can read
    }

    // Seven-segment digits like a CD player: 5 wide, 11 tall, with the unlit segments faintly visible.
    void DrawTimer() {
        double at = cap.Own ? player.Position : track.Time.Now, length = cap.Own ? player.Length : track.Time.Length;
        timer = "";
        if (length > 0 || cap.Own && player.Files.Count > 0) {
            int s = (int)(set.TimeLeft ? Math.Ceiling(Math.Max(0, length - at)) : at), total = (int)Math.Ceiling(length);
            string mins = total >= 3600 ? s / 3600 + ":" + (s / 60 % 60).ToString("00") : (s / 60).ToString(total >= 600 ? "00" : "0");
            timer = (set.TimeLeft ? "-" : " ") + mins + ":" + (s % 60).ToString("00");
        }
        if (timer == drawnTimer) return;
        drawnTimer = timer;
        ledW = 0;
        if (timer == "") return;
        foreach (char c in timer) ledW += c == ':' ? 3 : 6;
        ledW += 4;
        var art = new int[ledW * 13];
        // Segments lit for each digit: top, top right, bottom right, bottom, bottom left, top left, middle.
        int[] digits = { 0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F };
        int[,] box = { { 1, 0, 3, 1 }, { 4, 1, 1, 4 }, { 4, 6, 1, 4 }, { 1, 10, 3, 1 }, { 0, 6, 1, 4 }, { 0, 1, 1, 4 }, { 1, 5, 3, 1 } };
        int x0 = 3;
        foreach (char c in timer) {
            if (c == ':') { art[4 * ledW + x0] = art[8 * ledW + x0] = -1; x0 += 3; continue; }
            int lit = c == '-' ? 0x40 : c == ' ' ? 0 : digits[c - '0'];
            for (int i = 0; i < 7; i++) {
                if ((c == '-' || c == ' ') && i != 6) continue;
                for (int y = 0; y < box[i, 3]; y++)
                    for (int x = 0; x < box[i, 2]; x++)
                        art[(1 + box[i, 1] + y) * ledW + x0 + box[i, 0] + x] = (lit >> i & 1) != 0 ? -1 : 0x40FFFFFF;
            }
            x0 += 6;
        }
        ledTex.Set(ledW, 13, art);
    }

    // Draws the title one bit per pixel, so it stays chunky when blown up.
    void DrawTitle() {
        string text = Now.Text;
        if (text == "") text = cap.Own ? "MP3" : "Spotify";
        int room = Inner.Width - ledW * textPx - artW;
        string key = text + "|" + room;
        if (key == drawnText) return;
        drawnText = key;
        scroll = 0;
        using (var font = new Font("Tahoma", 11, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var probe = new Bitmap(1, 1))
        using (var pg = Graphics.FromImage(probe)) {
            var fmt = new StringFormat(StringFormat.GenericTypographic);
            fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
            pg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
            int w = (int)Math.Ceiling(pg.MeasureString(text, font, 99999, fmt).Width) + 2;
            if (w * textPx > room) {
                text += "    ***    ";
                w = (int)Math.Ceiling(pg.MeasureString(text, font, 99999, fmt).Width);
            }
            var bmp = new Bitmap(Math.Min(w, 8192), 13, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) {
                g.TextRenderingHint = pg.TextRenderingHint;
                g.DrawString(text, font, Brushes.White, 0, 0, fmt);
            }
            SetTexture(textTex, bmp);
        }
    }

    // Splits text into rows that fit. Breaks at spaces, or anywhere if one word is too long.
    static void Wrap(Graphics g, Font font, StringFormat fmt, string text, int room, System.Collections.Generic.List<string> rows) {
        while (g.MeasureString(text, font, 99999, fmt).Width > room && text.Length > 1) {
            int cut = 1, over = text.Length;                               // cut always fits, over never does
            while (over - cut > 1) {
                int mid = (cut + over) / 2;
                if (g.MeasureString(text.Substring(0, mid), font, 99999, fmt).Width <= room) cut = mid; else over = mid;
            }
            int space = text.LastIndexOf(' ', cut);
            if (space > 0) cut = space;
            rows.Add(text.Substring(0, cut).TrimEnd());
            text = text.Substring(cut).TrimStart();
        }
        rows.Add(text);
    }

    void MoveTile() {
        var info = Now;
        if (info.Text != tileSong) { tileSong = info.Text; tileAt = last + 10 + dice.NextDouble() * 10; }
        string playing = cap.Own && player.Index >= 0 ? player.Files[player.Index] : info.Text;   // a file's title changes once its tags are read
        if (playing != dialSong) { if (!string.IsNullOrEmpty(dialSong)) channel++; dialSong = playing; }
        dial += (channel * Math.PI / 6 - dial) * Math.Min(1, delta * 14);   // one click per song
        double here = last % 3600 * GridSpeed;                             // how far the grid has scrolled
        if (tileOut && (horizon == 0 || tileY + TileSize < here + GridDepth || tileY > here + GridDepth * 12)) tileOut = false;   // gone past, or the hourly clock wrapped
        if (tileOut || last < tileAt || horizon == 0 || info.Art == null) return;
        tileAt = last + 30 + dice.NextDouble() * 30;
        const int Size = 256;
        try {
            var bmp = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) CoverPopup.DrawArt(g, info.Art, new Rectangle(0, 0, Size, Size));
            SetTexture(floorTex, bmp);
            GL.GenerateMipmap(0x0DE1);
        } catch (ArgumentException) { return; }                            // not a picture Windows can read
        tileX = dice.Next(-4, 2);                                          // lines up with the squares, and stays on screen until it's close
        tileY = Math.Ceiling(here + GridDepth * 8);
        tileOut = true;
    }

    // Once in a long while an old CRT degausses itself or picks up some static.
    double Static { get { double t = last - glitchFrom; return degauss || t < 0 || t > .9 ? 0 : Math.Min(1, Math.Min(t / .05, (.9 - t) / .25)); } }
    double Degauss { get { double t = last - glitchFrom; return degauss && t >= 0 && t < 2.2 ? t : -1; } }
    void Glitch() {
        if (!set.Crt) { glitchAt = -1; glitchFrom = -100; return; }
        if (glitchAt < 0) glitchAt = last + (ForceGlitch > 0 ? 3 : 600 + dice.NextDouble() * 2100);   // 10 to 45 minutes
        if (last < glitchAt) return;
        glitchFrom = last;
        degauss = ForceGlitch > 0 ? ForceGlitch == 2 : dice.Next(2) == 0;
        glitchAt = last + (ForceGlitch > 0 ? 5 : 600 + dice.NextDouble() * 2100);
    }

    static readonly int[] Rainbow = { 0xF0383C, 0xFA8420, 0xFFD02A, 0x5CC848, 0x18A8F0, 0xB45CE0 };

    // A bevelled nameplate for the lower left of the TV, in the rainbow stripes of an 80s home computer.
    void DrawPlate() {
        int room = Chin + Bezel * 5 / 8, h = Math.Max(10, room * 7 / 10), px = Math.Max(7, h * 6 / 10);
        plate.X = Bezel + 2;
        plate.Y = ClientSize.Height - Bezel / 5 - room / 2 - h / 2;
        listKey = new Rectangle(Bezel + Inner.Width - 2 - h * 2, plate.Y, h * 2, h);
        bool lit = playlist.Visible, down = lit || keyPressed;
        int look = h * 4 + (lit ? 1 : 0) + (keyPressed ? 2 : 0) + (SpotifyOn ? 1 << 20 : 0);
        modeKey = new Rectangle(listKey.X - h / 2 - h * 5, plate.Y, h * 5, h);
        if (plate.Width > 0 && modeKey.X < plate.X + plate.Width + h / 2) modeKey = Rectangle.Empty;   // no room on a small TV
        if (plateFor == look) return;
        plateFor = look;
        const string Name = "SPOTIFY VIZ";
        using (var font = CreditFont(px))
        using (var probe = new Bitmap(1, 1))
        using (var pg = Graphics.FromImage(probe)) {
            var fmt = new StringFormat(StringFormat.GenericTypographic);
            fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
            float gap = px * .14f, wide = -gap;                            // letters set a little apart
            foreach (char c in Name) wide += pg.MeasureString(c.ToString(), font, 999, fmt).Width + gap;
            int w = (int)Math.Ceiling(wide) + h * 5 / 2;
            var bmp = new Bitmap(Math.Max(w, h * 5), h * 3, PixelFormat.Format32bppArgb);   // nameplate, then the button, then the switch
            using (var g = Graphics.FromImage(bmp))
            using (var gloss = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, -1, w, h + 2), Color.FromArgb(62, 62, 68), Color.FromArgb(10, 10, 12), 90f))
            using (var light = new Pen(Color.FromArgb(235, 236, 240)))
            using (var shade = new Pen(Color.FromArgb(105, 107, 112))) {
                g.FillRectangle(gloss, 0, 0, w, h);
                float slant = h * .35f, stripe = h * 1.25f / Rainbow.Length, from = w - h * 1.95f;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                for (int n = 0; n < Rainbow.Length; n++)
                    using (var ink = new SolidBrush(Color.FromArgb(255, Color.FromArgb(Rainbow[n])))) {
                        float a = from + n * stripe;
                        g.FillPolygon(ink, new[] { new PointF(a + slant, 0), new PointF(a + slant + stripe, 0), new PointF(a + stripe, h), new PointF(a, h) });
                    }
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
                for (int n = 0; n < Math.Max(1, h / 14); n++) {            // the bevel: bright on top and left, dark below and right
                    g.DrawLine(light, n, n, w - 1 - n, n); g.DrawLine(light, n, n, n, h - 1 - n);
                    g.DrawLine(shade, n, h - 1 - n, w - 1 - n, h - 1 - n); g.DrawLine(shade, w - 1 - n, n, w - 1 - n, h - 1 - n);
                }
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                float x = h / 2f, y = (h - font.GetHeight(g)) / 2;
                int spot = 0;
                foreach (char c in Name) {
                    using (var ink = new SolidBrush(Color.FromArgb(255, Color.FromArgb(Rainbow[spot++ * Rainbow.Length / Name.Length])))) g.DrawString(c.ToString(), font, ink, x, y, fmt);
                    x += pg.MeasureString(c.ToString(), font, 999, fmt).Width + gap;
                }
                // The playlist button: a push key that stays in, and lights up, while the playlist shows.
                int kw = listKey.Width, rim = Math.Max(1, h / 14), nudge = down ? rim : 0;
                g.TranslateTransform(0, h);
                using (var face = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, -1, kw, h + 2), down ? Color.FromArgb(18, 18, 20) : Color.FromArgb(78, 78, 84), down ? Color.FromArgb(44, 44, 48) : Color.FromArgb(24, 24, 27), 90f))
                    g.FillRectangle(face, 0, 0, kw, h);
                for (int n = 0; n < rim; n++) {
                    var a = down ? shade : light; var b = down ? light : shade;
                    g.DrawLine(a, n, n, kw - 1 - n, n); g.DrawLine(a, n, n, n, h - 1 - n);
                    g.DrawLine(b, n, h - 1 - n, kw - 1 - n, h - 1 - n); g.DrawLine(b, kw - 1 - n, n, kw - 1 - n, h - 1 - n);
                }
                using (var ink = new SolidBrush(lit ? Color.FromArgb(255, 150, 40) : Color.FromArgb(205, 206, 210))) {   // three lines of a list
                    int step = Math.Max(2, h / 5), thick = Math.Max(1, h / 11), left = kw / 4 + nudge, first = (h - step * 2 - thick) / 2 + nudge;
                    for (int n = 0; n < 3; n++) {
                        g.FillRectangle(ink, left, first + n * step, thick, thick);
                        g.FillRectangle(ink, left + thick * 2, first + n * step, kw / 2 - thick * 2, thick);
                    }
                }
                // The Expert / Novice switch: a lever that points up for Expert, next to the word.
                g.TranslateTransform(0, h);
                int mw = h * 5;
                using (var face = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, -1, mw, h + 2), Color.FromArgb(62, 62, 68), Color.FromArgb(10, 10, 12), 90f)) g.FillRectangle(face, 0, 0, mw, h);
                for (int n = 0; n < rim; n++) {
                    g.DrawLine(light, n, n, mw - 1 - n, n); g.DrawLine(light, n, n, n, h - 1 - n);
                    g.DrawLine(shade, n, h - 1 - n, mw - 1 - n, h - 1 - n); g.DrawLine(shade, mw - 1 - n, n, mw - 1 - n, h - 1 - n);
                }
                float slot = h * .4f, tall = h - rim * 2 - 2, sx = h * .45f, sy = rim + 1, half = tall * .58f;
                using (var hole = new SolidBrush(Color.FromArgb(3, 3, 3))) g.FillRectangle(hole, sx, sy, slot, tall);
                using (var metal = new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(sx - 1, 0, slot + 2, h), Color.FromArgb(245, 246, 248), Color.FromArgb(110, 112, 116), 0f))
                    g.FillRectangle(metal, sx + 1, SpotifyOn ? sy : sy + tall - half, slot - 2, half);
                using (var ink = new SolidBrush(SpotifyOn ? Color.FromArgb(255, 150, 40) : Color.FromArgb(160, 161, 166)))
                using (var mid = new StringFormat(fmt) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(SpotifyOn ? "EXPERT" : "NOVICE", font, ink, new RectangleF(sx + slot, 0, mw - sx - slot, h + 1), mid);
            }
            plate.Width = w; plate.Height = h;
            SetTexture(badgeTex, bmp);
        }
    }

    static Font CreditFont(int px) {
        // MTV used Kabel. These are the closest that a Windows PC might have, best first.
        foreach (var name in new[] { "ITC Kabel", "Kabel", "Tw Cen MT", "Century Gothic", "Trebuchet MS" })
            try {
                using (var family = new FontFamily(name))
                    if (family.IsStyleAvailable(FontStyle.Bold)) return new Font(family, px, FontStyle.Bold, GraphicsUnit.Pixel);
            } catch (ArgumentException) { }                                // not installed
        return new Font("Tahoma", px, FontStyle.Bold, GraphicsUnit.Pixel);
    }

    // Artist, song, album and label in the lower left for the first few seconds, like a music video on MTV.
    void DrawCredits() {
        // Asked for as soon as the song starts, so the label is there in time for the credits.
        if (set.Mtv && Now.Title != "" && Now.Label == "") labels.Want(Now.Artist, Now.Album); else labels.Stop();
        const double From = 1, To = 8, Fade = .4;
        var info = Now;
        double at = cap.Own ? player.Position : track.Time.Now;
        creditShow = !set.Mtv || info.Title == "" ? 0 : Math.Max(0, Math.Min(1, Math.Min(at - From, To - at) / Fade));
        if (creditShow <= 0) return;
        int px = Math.Max(12, Math.Min(64, (int)(vizH * .06))), rowH = px * 6 / 5, left = px / 2, width = Inner.Width - left * 2;
        var rows = new System.Collections.Generic.List<string>();
        foreach (var s in new[] { info.Artist, "\"" + info.Title + "\"", info.Album, info.Label != "" ? info.Label : labels.Found }) if (s != "") rows.Add(s);
        int below = px / 3, fit = Math.Max(1, (vizH - below) / rowH);
        if (rows.Count > fit) rows.RemoveRange(fit, rows.Count - fit);
        string key = string.Join("\n", rows.ToArray()) + "|" + width + "|" + vizH;
        if (key == drawnCredits || width < 1) return;
        drawnCredits = key;
        var bmp = new Bitmap(width, rows.Count * rowH + px / 4, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        using (var font = CreditFont(px))
        using (var dark = new SolidBrush(Color.FromArgb(200, 0, 0, 0)))
        using (var fmt = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter }) {
            fmt.FormatFlags = StringFormatFlags.NoWrap;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            int drop = Math.Max(1, px / 12);
            for (int pass = 0; pass < 2; pass++)                           // drop shadow, then white
                for (int i = 0; i < rows.Count; i++)
                    g.DrawString(rows[i], font, pass == 0 ? dark : Brushes.White, new RectangleF(pass == 0 ? drop : 0, i * rowH + (pass == 0 ? drop : 0), width - drop, rowH), fmt);
        }
        credits = new Rectangle(left, Math.Max(0, vizH - below - rows.Count * rowH), width, bmp.Height);
        SetTexture(creditTex, bmp);
    }

    // Whether this is on lyrics that need clicking to move along.
    bool OnWords(Point p) { return wordRows > 0 && words.Contains(p.X - Bezel, p.Y - Bezel); }
    int TopRow(int row) { return Math.Max(0, Math.Min(wordRows - LyricRows, row)); }

    // Timed lyrics show the current line with the next one dimmer below. Untimed ones wait for a click, with an arrow to say so.
    void DrawLyrics() {
        var info = Now;
        if (set.Lyrics && info.Text != "") finder.Want(info.Artist, info.Title, info.Album, cap.Own ? player.Length : track.Time.Length);
        else finder.Stop();
        var found = finder.Found;
        bool gone = !set.Lyrics || found == null;
        wordsShow = Math.Max(0, Math.Min(1, wordsShow + (gone ? -1 : 1) * delta / .4));
        if (gone && set.Lyrics && wordsShow > 0) return;                   // the last song's words are still fading out
        if (gone) { words = Rectangle.Empty; wordRows = 0; drawnWords = null; wrapped = null; return; }

        int width = Inner.Width, px = LyricPx(width), rowH = LyricRowH(width), room = Math.Max(20, width - px * 2), y = vizH + strip;
        var show = new System.Collections.Generic.List<string>();
        int bright;                                                        // how many of the rows are the current line
        string key;
        using (var font = new Font("Tahoma", px, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var fmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, Trimming = StringTrimming.None })
        using (var probe = new Bitmap(1, 1))
        using (var pg = Graphics.FromImage(probe)) {
            fmt.FormatFlags = StringFormatFlags.NoWrap;
            pg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            if (found.Times != null) {
                wordRows = 0;
                double sec = (cap.Own ? player.Position : track.Time.Now) + 0.1;
                int at = found.At(sec), next = at + 1;
                double from = at < 0 ? double.MinValue : found.Times[at], to = next < found.Times.Length ? found.Times[next] : double.MaxValue;
                double fade = Math.Min(.25, (to - from) / 4);              // quick lines get quick fades
                lineShow = fade <= 0 ? 1 : Math.Max(0, Math.Min(1, Math.Min(sec - from, to - sec) / fade));
                key = at + "|" + width + "|" + vizH + "|" + y + "|" + theme.Accent + "|" + found.GetHashCode();
                if (key == drawnWords) return;
                while (next < found.Lines.Length && found.Lines[next] == "") next++;
                Wrap(pg, font, fmt, at < 0 ? "" : found.Lines[at], room, show);
                bright = show.Count;
                if (next < found.Lines.Length) Wrap(pg, font, fmt, found.Lines[next], room, show);
            } else {
                room = Math.Max(20, width - px * 4);                       // leaves space for the arrow
                if (wrapped != found || wrappedFor != room * 100 + px) {
                    if (wrapped != found) wordsTop = wordsGoal = 0;
                    wrapped = found; wrappedFor = room * 100 + px;
                    rowsOfWords.Clear();
                    foreach (var line in found.Lines) Wrap(pg, font, fmt, line, room, rowsOfWords);
                }
                wordRows = rowsOfWords.Count;
                wordsGoal = TopRow(wordsGoal);
                lineShow = Math.Max(0, Math.Min(1, lineShow + (wordsGoal != wordsTop ? -1 : 1) * delta / .15));
                if (lineShow <= 0) wordsTop = wordsGoal;
                wordsTop = TopRow(wordsTop);
                key = "u" + wordsTop + "|" + width + "|" + vizH + "|" + y + "|" + theme.Accent + "|" + found.GetHashCode();
                if (key == drawnWords) return;
                show = rowsOfWords.GetRange(wordsTop, Math.Min(LyricRows, wordRows - wordsTop));
                bright = show.Count;
            }
            drawnWords = key;
            if (show.Count > LyricRows) show.RemoveRange(LyricRows, show.Count - LyricRows);
            var bmp = new Bitmap(width, show.Count * rowH + px / 3, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            using (var dark = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) {
                g.TextRenderingHint = pg.TextRenderingHint;
                int rim = Math.Max(1, px / 14);
                for (int i = 0; i < show.Count; i++) {
                    int c = i < bright ? Theme.Mix(theme.Accent, 0xFFFFFF, .4) : Theme.Mix(theme.Accent, 0x000000, .3);
                    for (int n = 0; n < 9; n++)
                        if (n != 4) g.DrawString(show[i], font, dark, new RectangleF((n % 3 - 1) * rim, i * rowH + (n / 3) * rim, width, rowH), fmt);
                    if (i == LyricRows - 1 && found.Times == null && wordsTop < TopRow(wordRows))
                        using (var ink = new SolidBrush(Color.FromArgb(255, c >> 16 & 255, c >> 8 & 255, c & 255))) {
                            float ax = width - px * 1.2f, ay = i * rowH + rim + px * .4f, half = px * .4f;
                            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                            g.FillPolygon(ink, new[] { new PointF(ax - half, ay), new PointF(ax + half, ay), new PointF(ax, ay + half * 1.3f) });
                        }
                    using (var ink = new SolidBrush(Color.FromArgb(255, c >> 16 & 255, c >> 8 & 255, c & 255)))
                        g.DrawString(show[i], font, ink, new RectangleF(0, i * rowH + rim, width, rowH), fmt);
                }
            }
            words = new Rectangle(0, y, width, bmp.Height);
            SetTexture(lyricTex, bmp);
        }
    }

    // The background fades faster than the bars: it's gone at the slider's end, where the bars are still just visible.
    double Back { get { return set.See ? 1 - set.Clear / 90.0 : 1; } }

    void Render(int target) {
        int fullW = ClientSize.Width, fullH = ClientSize.Height, w = Inner.Width, h = Inner.Height;
        if (fullW < 1 || fullH < 1) return;
        if (sceneTex.W != w || sceneTex.H != h) {
            sceneTex.Set(w, h, null);
            for (int i = 0; i < 2; i++) {
                emit[i].Set(w, h, null);
                GL.BindFramebuffer(0x8D40, fbo[i]);
                GL.FramebufferTexture2D(0x8D40, 0x8CE0, 0x0DE1, sceneTex.Id, 0);
                GL.FramebufferTexture2D(0x8D40, 0x8CE1, 0x0DE1, emit[i].Id, 0);
                GL.DrawBuffers(2, new[] { 0x8CE0, 0x8CE1 });
                if (GL.CheckFramebufferStatus(0x8D40) != 0x8CD5) throw new Exception("Couldn't set up the drawing surface.");
                GL.glClear(0x4000);
            }
        }
        GL.ActiveTexture(0x84C0);
        canvasTex.Set(gridW, gridH, pixels);
        if (set.Title) { DrawTimer(); DrawCover(); DrawTitle(); }
        MoveTile();
        Glitch();
        DrawCredits();
        DrawLyrics();
        if (buttonShow > 0) DrawButtons();

        turn = 1 - turn;
        GL.glViewport(0, 0, w, h);
        GL.BindFramebuffer(0x8D40, fbo[turn]);
        scene.Use();
        scene.Tex("uCanvas", 0, canvasTex.Id); scene.Tex("uText", 1, textTex.Id);
        scene.Tex("uGlyph", 2, glyphTex.Id); scene.Tex("uPrev", 3, emit[1 - turn].Id);
        scene.Tex("uLed", 4, ledTex.Id); scene.Set("uLedW", (double)(set.Title ? ledW : 0));
        scene.Tex("uCover", 5, coverTex.Id); scene.Set("uArt", set.Title ? artW : 0, textPx, ArtFrame, textPx);
        scene.Tex("uFloorArt", 8, floorTex.Id); scene.Set("uTile", tileX, tileY, TileSize, tileOut ? TileSize : 0);
        scene.Tex("uCredits", 7, creditTex.Id); scene.Set("uCard", credits.X, credits.Y, credits.Width, credits.Height); scene.Set("uCardShow", creditShow);
        scene.Set("uStrip", (double)strip); scene.Set("uWordsShow", wordsShow * lineShow);
        scene.Tex("uLyric", 6, lyricTex.Id); scene.Set("uWords", words.X, words.Y, words.Width, words.Height);
        scene.Set("uRes", w, h);
        scene.Set("uTextSize", textTex.W, textTex.H);
        scene.Set("uBars", barsX, barsY, gridW * block, gridH * block);
        scene.Set("uBlock", (double)block); scene.Set("uHorizon", (double)horizon); scene.Set("uVizH", (double)vizH);
        scene.Set("uTextPx", (double)textPx); scene.Set("uTextY", (double)((StripRows - 13) / 2)); scene.Set("uScroll", Math.Floor(scroll));
        scene.Set("uTime", last % 3600); scene.Set("uRainT", rainTime);
        scene.Set("uDecay", set.Crt ? Math.Exp(-delta / 0.13) : 0.0);
        scene.Set("uRainPx", vizH >= 400 ? 2.0 : 1.0);
        scene.Set("uSolid", set.See ? 1 - set.Clear / 100.0 : 1.0);
        scene.Set("uBack", Back); scene.Set("uRain", set.Rain ? 1 : 0);
        scene.Color("uBg", theme.Back); scene.Color("uAccent", theme.Accent); scene.Color("uAccent2", theme.Accent2);
        GL.glDrawArrays(4, 0, 3);

        double glow = set.Crt ? Math.Max(theme.Glow, 0.45) : theme.Glow;
        if (glow > 0) { GL.glBindTexture(0x0DE1, emit[turn].Id); GL.GenerateMipmap(0x0DE1); }
        GL.BindFramebuffer(0x8D40, target);
        GL.glViewport(0, 0, fullW, fullH);
        finish.Use();
        finish.Set("uOuter", fullW, fullH); finish.Set("uBezel", (double)Bezel);
        finish.Set("uBack", Back);
        finish.Set("uDegauss", Degauss); finish.Set("uStatic", Static); finish.Set("uSeed", (double)dice.Next(1000));
        if (Panel > 0) DrawPlate();
        finish.Tex("uBadge", 3, badgeTex.Id); finish.Set("uPlate", plate.X, plate.Y, plate.Width, plate.Height); finish.Set("uKey", listKey.X, listKey.Y, listKey.Width, listKey.Height); finish.Set("uSwitch", modeKey.X, modeKey.Y, modeKey.Width, modeKey.Height); finish.Set("uChin", (double)Chin);
        finish.Set("uPanel", (double)Panel); finish.Set("uDial", dial);
        bool framed = !fullScreen;
        finish.Set("uRound", !framed ? 0.0 : set.Crt ? Bezel * 1.1 : Math.Min(12.0, 3 + block * 1.5));
        finish.Set("uEdge", framed ? Math.Max(1.0, Math.Min(3.0, block / 2.0)) : 0.0);
        finish.Tex("uScene", 0, sceneTex.Id); finish.Tex("uEmit", 1, emit[turn].Id);
        var box = ButtonBox;
        finish.Tex("uButtons", 2, buttonTex.Id);
        finish.Set("uBtn", box.X, box.Y, box.Width, box.Height);
        finish.Set("uBtnPx", (double)ButtonPx); finish.Set("uBtnShow", buttonShow);
        finish.Set("uRes", w, h);
        finish.Set("uGlow", glow); finish.Set("uTime", last % 3600);
        finish.Set("uLine", (double)Math.Max(2, block / 2));
        finish.Set("uCrt", set.Crt ? 1 : 0); finish.Set("uSee", set.See ? 1 : 0);
        GL.glDrawArrays(4, 0, 3);
    }

    void Frame() {
        if (IsDisposed || WindowState == FormWindowState.Minimized) return;
        Step();
        if (pauseAt >= 0 && last >= pauseAt) { pauseAt = -1; pausedAt = last; PlayPause(); }
        TrackMouse();
        Render(0);
        GL.SwapBuffers(dc);
        playlist.Tick(theme, Back);
    }

    protected override void OnPaint(PaintEventArgs e) { }

    // Runs a few seconds without showing a window, then saves the last frame and a log.
    public void SelfTest(string png, Size size, int frames) {
        if (!size.IsEmpty) { ClientSize = size; fullScreen = true; }
        int w = ClientSize.Width, h = ClientSize.Height, target;
        var shot = new Texture(false, false);
        shot.Set(w, h, null);
        GL.GenFramebuffers(1, out target);
        GL.BindFramebuffer(0x8D40, target);
        GL.FramebufferTexture2D(0x8D40, 0x8CE0, 0x0DE1, shot.Id, 0);
        double max = 0, ms = 0, heard = -1;
        for (int i = 0; i < frames; i++) {
            var t = Stopwatch.StartNew();
            Step(); TrackMouse(); Render(target); GL.glFinish();
            ms += t.Elapsed.TotalMilliseconds / frames;
            foreach (var b in bars) max = Math.Max(max, b);
            if (heard < 0 && max > 0.2) heard = clock.Elapsed.TotalSeconds;
            Application.DoEvents();
            Thread.Sleep(12);
        }
        var data = new int[w * h];
        GL.glReadPixels(0, 0, w, h, 0x80E1, 0x1401, data);
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb)) {
            var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            for (int y = 0; y < h; y++) Marshal.Copy(data, (h - 1 - y) * w, d.Scan0 + y * d.Stride, w);
            bmp.UnlockBits(d);
            bmp.Save(png, ImageFormat.Png);
        }
        System.IO.File.WriteAllText(png + ".txt", string.Format(
            "{0} tallest={1:0.00} bars={2} grid={3}x{4} block={5} frame={6:0.0}ms glerror={7} title={8} art={9} heard={11:0.0}s timer=[{12}] cover={13} lyrics={14} rows={15} top={26} static={27:0.00} degauss={28:0.00} key={29} mode={30} panel={24} dial={25:0.00} fade={23:0.00} words={16} drawn={17} credits={18} label=[{22}] show={19:0.00} tile={20},{21:0.000} {10}\r\n",
            cap.Status, max, bars.Length, gridW, gridH, block, ms, GL.glGetError(), Now.Text.Length,
            Now.ArtColors == null ? "none" : string.Join(",", Array.ConvertAll(Now.ArtColors, c => c.ToString("X6"))), track.Error, heard, timer, artW > 0 ? coverPx : 0,
            finder.State, wordRows, words, (drawnWords ?? "").GetHashCode(), credits, creditShow, tileX, tileOut ? tileY - last % 3600 * GridSpeed : -1, labels.Found, wordsShow * lineShow, Panel, dial, wordsTop, Static, Degauss, listKey, modeKey));
    }

    protected override void OnHandleDestroyed(EventArgs e) {
        if (rc != IntPtr.Zero) { GL.Stop(rc); rc = IntPtr.Zero; }
        base.OnHandleDestroyed(e);
    }
}

static class Start {
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    // Options: --pid N (listen to another process), --settings file, --open file or folder, --volume 0-100,
    // --glitch static or degauss (for testing: a CRT glitch every few seconds),
    // --hover 0-3 (for testing: pretend the mouse is on a window button, or 3 = the album art), --selftest out.png, --frames N (selftest length), --size 1920x1080 (selftest only, as full screen)
    [STAThread]
    static void Main(string[] args) {
        SetProcessDPIAware();
        int pid = 0; string test = null; int hover = -1; int frames = 250; string open = null; int glitch = 0; double volume = 1; var size = Size.Empty;
        var set = new Settings { Path = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpotifyViz", "settings.txt") };
        for (int i = 0; i + 1 < args.Length; i += 2) {
            if (args[i] == "--pid") pid = int.Parse(args[i + 1]);
            if (args[i] == "--frames") frames = int.Parse(args[i + 1]);
            if (args[i] == "--open") open = args[i + 1];
            if (args[i] == "--volume") volume = int.Parse(args[i + 1]) / 100.0;
            if (args[i] == "--hover") hover = int.Parse(args[i + 1]);
            if (args[i] == "--glitch") glitch = args[i + 1] == "degauss" ? 2 : 1;
            if (args[i] == "--settings") set.Path = args[i + 1];
            if (args[i] == "--selftest") test = args[i + 1];
            if (args[i] == "--size") { var d = args[i + 1].Split('x'); size = new Size(int.Parse(d[0]), int.Parse(d[1])); }
        }
        set.Load();
        try {
            var form = new VizForm(new SpotifyCapture(pid), set, volume) { ForceHover = hover, ForceGlitch = glitch };
            if (open != null) form.Open(new[] { open }, false);
            if (test != null) form.SelfTest(test, size, frames);
            else form.RunLoop();
        } catch (Exception e) {
            if (test != null) System.IO.File.WriteAllText(test + ".txt", e.ToString());
            else MessageBox.Show(e.Message, "Spotify Viz");
        }
    }
}
