// The playlist window: song list, play buttons and position slider, drawn in the visualizer's theme.
// It paints itself with per-pixel transparency so the background can fade while the text stays readable.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

class PlaylistForm : Form {
    enum Zone { None, Previous, Play, Next, Open, Spotify, Close, Seek, Scroll, List }
    static readonly string[] Tips = { "", "Previous", "Play / pause", "Next", "Open files", "Expert: Spotify on. Novice: Spotify off", "Hide playlist", "", "", "" };
    const int Snap = 18;

    readonly Player player;
    readonly Settings set;
    readonly VizForm viz;
    readonly Action<int> play;
    readonly Func<Keys, bool> command;
    readonly SongLengths lengths = new SongLengths();
    readonly ToolTip tip = new ToolTip();
    readonly int row, pad, button;

    const int Orange = 0xE0762B;
    bool console;                      // CRT mode: dressed up like an old game console
    Bitmap wood;
    Theme theme;
    double back = 1;                   // background opacity
    bool dirty = true, above;          // above = attached to the visualizer's top edge
    int top, current = -1, version = -1, loads = -1;
    readonly HashSet<int> picked = new HashSet<int>();
    int selected = -1, anchor = -1;    // the row the keyboard is on, and the row a Shift selection starts from
    int pressRow = -1, dropAt = -1, mouseY, scrolled = Environment.TickCount;   // dropAt = row that dragged songs would land in front of
    bool pickOnRelease;
    Zone hover, held;
    bool moving;
    Point grab;
    int grabTop, grabY, polled = Environment.TickCount;
    bool wasOn;
    double position, length, wanted;   // wanted = where the slider is being dragged to, 0..1

    public PlaylistForm(VizForm viz, Player player, Settings set, Action<string[]> add, Action<int> play, Func<Keys, bool> command) {
        this.viz = viz; this.player = player; this.set = set; this.play = play; this.command = command;
        Text = "Playlist";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Font = new Font("Tahoma", 9);
        row = Font.Height + 4; pad = row / 3; button = row * 5 / 4;
        Dress();
        AllowDrop = true;
        DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        DragDrop += delegate(object s, DragEventArgs e) { add((string[])e.Data.GetData(DataFormats.FileDrop)); };
        FormClosing += delegate(object s, FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        player.Changed += Sync;
    }

    protected override CreateParams CreateParams {
        get { var p = base.CreateParams; p.ExStyle |= 0x80080; return p; }   // layered, and left out of Alt+Tab
    }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }

    void Dress() {
        console = set.Crt;
        MinimumSize = new Size(120 + Rim * 2, ListTop + row * 2 + pad + Front);
        if (theme != null) { Follow(); ScrollTo(top); }
    }

    // ---- Where the window goes ----

    public bool Attached { get { return set.Attach != 0; } }

    public void Open() {
        if (!Attached) {
            var spot = new Rectangle(set.ListX, set.ListY, set.ListW, set.ListH);
            bool seen = false;
            foreach (var s in Screen.AllScreens) { var r = Rectangle.Intersect(s.WorkingArea, spot); seen |= r.Width >= 60 && r.Height >= 30; }
            if (seen) Bounds = spot; else set.Attach = 1;
        }
        Follow();
        Show(viz);
    }

    // Keeps an attached playlist against the visualizer. It has its own size.
    public void Follow() {
        if (!Attached || viz.WindowState == FormWindowState.Minimized) return;
        var v = viz.Bounds;
        int h = Math.Max(set.ListH, MinimumSize.Height), w = Math.Max(set.ListW, MinimumSize.Width);
        if (viz.FullScreen) {
            w = Math.Min(w, v.Width);
            h = Math.Min(h, v.Height / 2);
            above = false;
            Bounds = new Rectangle(v.Left + (v.Width - w) / 2, Screen.FromControl(viz).Bounds.Bottom - h, w, h);
            return;
        }
        var area = Screen.FromControl(viz).WorkingArea;
        bool roomBelow = v.Bottom + h <= area.Bottom, roomAbove = v.Top - h >= area.Top;
        above = set.Attach == 2 ? roomAbove || !roomBelow : roomAbove && !roomBelow;
        // Always leave some of it touching, however small the visualizer gets.
        int off = Math.Max(40 - w, Math.Min(v.Width - 40, set.ListOff));
        Bounds = new Rectangle(v.Left + off, above ? v.Top - h : v.Bottom, w, h);
    }

    void MoveTo(Point at) {
        var v = viz.Bounds;
        bool beside = at.X < v.Right && at.X + Width > v.Left;
        if (beside && Math.Abs(at.Y - v.Bottom) < Snap) set.Attach = 1;
        else if (beside && Math.Abs(at.Y + Height - v.Top) < Snap) set.Attach = 2;
        else set.Attach = 0;
        int off = at.X - v.Left;
        if (Attached) { set.ListOff = Math.Abs(off) < Snap ? 0 : Math.Abs(off + Width - v.Width) < Snap ? v.Width - Width : off; Follow(); }   // line up with either side
        else Location = at;
        dirty = true;
    }

    void Remember() {
        if (viz.FullScreen && Attached) return;
        set.ListH = Height;
        set.ListW = Width;
        if (Attached) set.ListOff = Left - viz.Left; else { set.ListX = Left; set.ListY = Top; }
        set.Save();
    }

    protected override void WndProc(ref Message m) {
        base.WndProc(ref m);
        if (m.Msg == 0x232) { Remember(); Follow(); }       // finished resizing
        if (m.Msg != 0x84 || viz.FullScreen && Attached) return;
        int xy = unchecked((int)m.LParam.ToInt64());
        var p = PointToClient(new Point((short)xy, (short)(xy >> 16)));
        // Every edge resizes, except the one touching the visualizer.
        int col = p.X < Grip ? 0 : p.X >= Width - Grip ? 2 : 1;
        int line = p.Y < Grip && (!Attached || above) ? 0 : p.Y >= Height - Grip && (!Attached || !above) ? 2 : 1;
        if (line != 1 || col != 1) m.Result = (IntPtr)new[] { 13, 12, 14, 10, 1, 11, 16, 15, 17 }[line * 3 + col];
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); ScrollTo(top); if (Visible && theme != null) Draw(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); dirty = true; }

    // ---- Layout ----

    int Rim { get { return console ? row * 5 / 8 : 0; } }                 // the console's frame, wide enough to grab
    int Grip { get { return console ? Rim : 6; } }                       // how close to an edge resizes
    Rectangle SeekBox { get { return new Rectangle(Rim + pad * 2, Rim + pad, Width - Rim * 2 - pad * 4, row); } }
    int ButtonTop { get { return Rim + pad + row; } }
    int ButtonHeight { get { return console ? button * 2 : button; } }   // the console has a switch above each label
    int Front { get { return console ? row * 3 / 2 : 0; } }              // its wooden front
    int ListTop { get { return ButtonTop + ButtonHeight + pad; } }
    Rectangle ButtonBox(Zone z) {
        int x = z == Zone.Close ? Width - Rim - pad - button : Rim + pad + (z - Zone.Previous) * button;
        return new Rectangle(x, ButtonTop, z == Zone.Spotify ? button * 2 : button, ButtonHeight);
    }
    // The Expert / Novice switch is only on the console, and only when there's room for it.
    bool HasSwitch { get { return console && ButtonBox(Zone.Spotify).Right <= ButtonBox(Zone.Close).X; } }
    int BarWidth { get { return row / 2; } }
    Rectangle ListBox { get { return new Rectangle(Rim + pad, ListTop, Width - Rim * 2 - pad * 3 - BarWidth, Height - ListTop - pad - Front); } }
    Rectangle ScrollBox { get { return new Rectangle(Width - Rim - pad - BarWidth, ListTop, BarWidth, Height - ListTop - pad - Front); } }
    int Rows { get { return Math.Max(1, ListBox.Height / row); } }
    int MaxTop { get { return Math.Max(0, player.Files.Count - Rows); } }
    Rectangle Thumb {
        get {
            var b = ScrollBox;
            int h = Math.Min(b.Height, Math.Max(row, (int)((long)b.Height * Rows / Math.Max(1, player.Files.Count))));
            return new Rectangle(b.X, b.Y + (MaxTop == 0 ? 0 : (int)((long)(b.Height - h) * top / MaxTop)), b.Width, h);
        }
    }

    Zone At(Point p) {
        for (var z = Zone.Previous; z <= Zone.Close; z++) if ((z != Zone.Spotify || HasSwitch) && ButtonBox(z).Contains(p)) return z;
        return SeekBox.Contains(p) ? Zone.Seek : ScrollBox.Contains(p) && MaxTop > 0 ? Zone.Scroll : ListBox.Contains(p) ? Zone.List : Zone.None;
    }

    void ScrollTo(int t) { top = Math.Max(0, Math.Min(MaxTop, t)); dirty = true; }
    // extend = Shift: everything from the anchor to here. toggle = Ctrl: add or remove just this row.
    void Select(int i, bool extend = false, bool toggle = false) {
        if (player.Files.Count == 0) return;
        selected = Math.Max(0, Math.Min(player.Files.Count - 1, i));
        if (extend && anchor >= 0) {
            if (!toggle) picked.Clear();
            for (int n = Math.Min(anchor, selected); n <= Math.Max(anchor, selected); n++) picked.Add(n);
        } else {
            if (!toggle) picked.Clear();
            if (!picked.Add(selected)) picked.Remove(selected);
            anchor = selected;
        }
        ScrollTo(selected < top ? selected : selected >= top + Rows ? selected - Rows + 1 : top);
    }

    // ---- Mouse and keys ----

    double SeekAt(int x) { var b = SeekBox; return Math.Max(0, Math.Min(1, (x - b.X) / (double)b.Width)); }

    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        held = At(e.Location);
        if (held == Zone.Seek) { if (length > 0) wanted = SeekAt(e.X); else held = Zone.None; }
        else if (held == Zone.Scroll) {
            if (!Thumb.Contains(e.Location)) ScrollTo((int)((long)MaxTop * (e.Y - ScrollBox.Y - Thumb.Height / 2) / Math.Max(1, ScrollBox.Height - Thumb.Height)));
            grabTop = top; grabY = e.Y;
        } else if (held == Zone.List) {
            int i = top + (e.Y - ListTop) / row;
            pressRow = -1;
            if (i < player.Files.Count) {
                bool shift = (ModifierKeys & Keys.Shift) != 0, ctrl = (ModifierKeys & Keys.Control) != 0;
                // Pressing on a selected song might be the start of dragging the whole selection, so wait and see.
                pickOnRelease = picked.Contains(i) && !shift && !ctrl;
                if (!pickOnRelease) Select(i, shift, ctrl);
                if (!shift && !ctrl) { pressRow = i; mouseY = grabY = e.Y; }   // a wobbly Ctrl-click must not move anything
                if (e.Clicks == 2 && !shift && !ctrl) { pressRow = -1; Select(i); play(i); }
            } else picked.Clear();
        } else if (held == Zone.None && !(viz.FullScreen && Attached)) { moving = true; grab = e.Location; }
        dirty = true;
    }

    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if (moving) { var p = PointToScreen(e.Location); MoveTo(new Point(p.X - grab.X, p.Y - grab.Y)); return; }
        if (held == Zone.Seek) { wanted = SeekAt(e.X); dirty = true; return; }
        if (held == Zone.Scroll) { ScrollTo(grabTop + (int)((long)MaxTop * (e.Y - grabY) / Math.Max(1, ScrollBox.Height - Thumb.Height))); return; }
        if (held == Zone.List) {
            mouseY = e.Y;
            if (pressRow >= 0 && (dropAt >= 0 || Math.Abs(e.Y - grabY) > row / 3)) AimDrop();
            return;
        }
        SetHover(At(e.Location));
    }
    void AimDrop() {
        int line = Math.Max(0, Math.Min(Rows, (int)Math.Round((mouseY - ListTop) / (double)row)));
        dropAt = Math.Min(player.Files.Count, top + line);
        dirty = true;
    }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(Zone.None); }
    void SetHover(Zone z) {
        if (z == hover) return;
        hover = z;
        dirty = true;
        tip.SetToolTip(this, Tips[(int)z]);
    }

    protected override void OnMouseUp(MouseEventArgs e) {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var was = held;
        held = Zone.None;
        dirty = true;
        if (moving) { moving = false; Remember(); return; }
        if (was == Zone.List) {
            int row = pressRow, to = dropAt;
            pressRow = dropAt = -1;
            if (row >= 0 && to >= 0) MovePicked(to);
            else if (row >= 0 && pickOnRelease) Select(row);
            return;
        }
        if (was == Zone.Seek) { viz.SeekSong(wanted * length); position = wanted * length; polled = Environment.TickCount + 200; return; }
        if (was != At(e.Location)) return;
        switch (was) {
            case Zone.Previous: command(Keys.Left); break;
            case Zone.Play: command(Keys.Play); break;
            case Zone.Next: command(Keys.Right); break;
            case Zone.Open: command(Keys.O); break;
            case Zone.Spotify: viz.SwitchSpotify(); break;
            case Zone.Close: Hide(); break;
        }
    }

    void MovePicked(int to) {
        int count = picked.Count, start = player.Move(picked, to);
        picked.Clear();
        for (int i = 0; i < count; i++) picked.Add(start + i);
        selected = anchor = start;
        dirty = true;
    }

    void RemovePicked() {
        if (picked.Count == 0) return;
        int first = player.Files.Count;
        foreach (int i in picked) first = Math.Min(first, i);
        player.Remove(new HashSet<int>(picked));
        picked.Clear();
        selected = anchor = -1;
        Select(first);
    }

    protected override void OnMouseWheel(MouseEventArgs e) { ScrollTo(top - Math.Sign(e.Delta) * 3); }

    // Anything the list doesn't use goes to the visualizer, so its shortcuts work from here too.
    protected override bool ProcessCmdKey(ref Message msg, Keys key) {
        switch (key) {
            case Keys.Up: case Keys.Up | Keys.Shift: Select(selected - 1, key != Keys.Up); return true;
            case Keys.Down: case Keys.Down | Keys.Shift: Select(selected + 1, key != Keys.Down); return true;
            case Keys.A | Keys.Control: for (int i = 0; i < player.Files.Count; i++) picked.Add(i); dirty = true; return true;
            case Keys.PageUp: Select(selected - Rows); return true;
            case Keys.PageDown: Select(selected + Rows); return true;
            case Keys.Home: Select(0); return true;
            case Keys.End: Select(player.Files.Count - 1); return true;
            case Keys.Enter: if (selected >= 0) play(selected); return true;
            case Keys.Delete: RemovePicked(); return true;
        }
        return command(key) || base.ProcessCmdKey(ref msg, key);
    }

    void Sync() {
        if (version != player.Version) { 
            version = player.Version;
            lengths.Retry();
            pressRow = dropAt = -1;                         // the rows changed, so drop any drag in progress
            int count = player.Files.Count;
            if (loads != player.Loads) { loads = player.Loads; picked.Clear(); anchor = -1; }
            picked.RemoveWhere(i => i >= count);
            selected = Math.Min(selected, count - 1); anchor = Math.Min(anchor, count - 1);
            ScrollTo(top);
        }
        // Follow the song that's playing, unless that would lose a selection someone is working on.
        if (current != player.Index) { current = player.Index; lengths.Retry(); if (picked.Count <= 1 && pressRow < 0 && current >= 0) Select(current); }
        dirty = true;
    }

    // ---- Drawing ----

    // Called every frame by the visualizer; only redraws when something changed.
    public void Tick(Theme t, double opacity) {
        if (!Visible) return;
        if (console != set.Crt) Dress();
        if (t != theme || opacity != back) { theme = t; back = opacity; dirty = true; }
        if (Environment.TickCount - polled >= 100) {
            polled = Environment.TickCount;
            double p = viz.SongAt, n = viz.SongLength, own = player.Length;
            if ((int)p != (int)position || n != length || Fill(p, n) != Fill(position, length)) dirty = true;
            position = p; length = n;
            if (wasOn != viz.SpotifyOn) { wasOn = !wasOn; dirty = true; }
            if (own > 0 && player.Index >= 0 && lengths.Learn(player.Files[player.Index], own)) dirty = true;   // the player knows best
            if (lengths.Fresh) { lengths.Fresh = false; dirty = true; }
            string text = "Playlist: song " + (player.Index + 1) + " of " + player.Files.Count + (picked.Count > 1 ? " (" + picked.Count + " selected)" : "") + ", " + (player.Playing ? "playing " : "stopped ") + Clock(position) + " of " + Clock(length);
            if (Text != text) Text = text;
        }
        if (dropAt >= 0 && Environment.TickCount - scrolled >= 60 && (mouseY < ListTop || mouseY > ListBox.Bottom)) {
            scrolled = Environment.TickCount;               // dragging past the end scrolls the list
            ScrollTo(top + (mouseY < ListTop ? -1 : 1));
            AimDrop();
        }
        if (dirty) Draw();
    }

    int Fill(double p, double n) { return n > 0 ? (int)(SeekBox.Width * Math.Min(1, p / n)) : 0; }
    static string Clock(double s) {
        var t = TimeSpan.FromSeconds(s);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
    static Color Rgb(int c, double alpha) { return Color.FromArgb((int)Math.Round(255 * alpha), c >> 16 & 255, c >> 8 & 255, c & 255); }

    static GraphicsPath Round(RectangleF r, float d) {
        var p = new GraphicsPath();
        d = Math.Max(1, Math.Min(d, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
    static void FillRound(Graphics g, Color c, RectangleF r, float d) {
        using (var path = Round(r, d)) using (var brush = new SolidBrush(c)) g.FillPath(brush, path);
    }

    void Write(Graphics g, string text, RectangleF r, int color, StringFormat f) {
        if (back < 1)                                       // dark outline, so it reads over the desktop
            using (var dark = new SolidBrush(Rgb(0, .6 * (1 - back))))
                for (int i = 0; i < 4; i++) g.DrawString(text, Font, dark, new RectangleF(r.X + (i % 2 * 2 - 1), r.Y + (i / 2 * 2 - 1), r.Width, r.Height), f);
        using (var brush = new SolidBrush(Rgb(color, 1))) g.DrawString(text, Font, brush, r, f);
    }

    void DrawIcon(Graphics g, Zone z) {
        var b = ButtonBox(z);
        if (console) { DrawSwitch(g, z, new RectangleF(b.X + (b.Width - button) / 2, b.Y, button, button)); b.Y += button; b.Height = button; }
        if (hover == z) FillRound(g, Rgb(Theme.Mix(theme.Back, theme.Accent2, .5), Math.Max(back, .5)), b, pad);
        if (z == Zone.Spotify) {
            using (var small = new Font("Tahoma", row * .5f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var mid = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (var ink = new SolidBrush(Rgb(hover == z ? theme.Peak : viz.SpotifyOn ? Orange : 0x9A9A9E, 1)))
                g.DrawString(viz.SpotifyOn ? "EXPERT" : "NOVICE", small, ink, b, mid);
            return;
        }
        float x = b.X + b.Width / 2f, y = b.Y + b.Height / 2f, s = button * .22f;
        for (int pass = back < 1 ? 0 : 1; pass < 2; pass++) {
            var c = pass == 0 ? Rgb(0, .7 * (1 - back)) : Rgb(hover == z ? theme.Peak : console ? Orange : theme.Accent, 1);
            float w = Math.Max(2, button * .09f) + (pass == 0 ? 2 : 0);
            using (var pen = new Pen(c, w) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var brush = new SolidBrush(c))
                switch (z) {
                    case Zone.Previous: g.DrawLines(pen, new[] { new PointF(x + s / 2, y - s), new PointF(x - s / 2, y), new PointF(x + s / 2, y + s) }); break;
                    case Zone.Next: g.DrawLines(pen, new[] { new PointF(x - s / 2, y - s), new PointF(x + s / 2, y), new PointF(x - s / 2, y + s) }); break;
                    case Zone.Play:
                        if (player.Playing) { g.DrawLine(pen, x - s * .6f, y - s, x - s * .6f, y + s); g.DrawLine(pen, x + s * .6f, y - s, x + s * .6f, y + s); }
                        else { var t = new[] { new PointF(x - s * .7f, y - s), new PointF(x + s, y), new PointF(x - s * .7f, y + s) }; g.FillPolygon(brush, t); if (pass == 0) g.DrawPolygon(pen, t); }
                        break;
                    case Zone.Open: {                       // the eject symbol
                        var t = new[] { new PointF(x - s, y + s * .2f), new PointF(x, y - s), new PointF(x + s, y + s * .2f) };
                        g.FillPolygon(brush, t); if (pass == 0) g.DrawPolygon(pen, t);
                        g.DrawLine(pen, x - s * .9f, y + s, x + s * .9f, y + s);
                        break;
                    }
                    case Zone.Close: float q = s * .75f; g.DrawLine(pen, x - q, y - q, x + q, y + q); g.DrawLine(pen, x - q, y + q, x + q, y - q); break;
                }
        }
    }

    // A metal flip switch in a dark slot. Play stays down while music plays, the others only while they're pressed.
    void DrawSwitch(Graphics g, Zone z, RectangleF b) {
        bool down = z == Zone.Spotify ? !viz.SpotifyOn : z == Zone.Play && player.Playing || held == z;
        double solid = Math.Max(back, .6);                                 // still easy to find when see-through
        float w = b.Width * .34f, h = b.Height * .92f, x = b.X + (b.Width - w) / 2, y = b.Y + (b.Height - h) / 2;
        FillRound(g, Rgb(0x050505, solid), new RectangleF(x, y, w, h), w);
        var lever = new RectangleF(x + 1, down ? y + h * .42f : y, w - 2, h * .58f);
        using (var path = Round(lever, w * .7f))
        using (var metal = new LinearGradientBrush(new RectangleF(lever.X - 1, lever.Y, lever.Width + 2, lever.Height), Color.Black, Color.White, 0f)) {
            metal.InterpolationColors = new ColorBlend(4) { Positions = new[] { 0, .35f, .6f, 1 },
                Colors = new[] { Rgb(0x6E7074, solid), Rgb(0xF4F5F7, solid), Rgb(0xB4B7BC, solid), Rgb(0x55575B, solid) } };
            g.FillPath(metal, path);
        }
        using (var shade = new Pen(Rgb(0x303236, solid))) { float ly = down ? lever.Bottom - 2.5f : lever.Y + 2.5f; g.DrawLine(shade, lever.X + 2, ly, lever.Right - 2, ly); }   // the lip at its end
    }

    // Ribbed black plastic, an orange line around the switches, and woodgrain along the front.
    void DrawConsole(Graphics g, GraphicsPath shape) {
        g.SetClip(shape);
        g.SmoothingMode = SmoothingMode.None;
        using (var dark = new SolidBrush(Rgb(0x070707, back)))
        using (var light = new SolidBrush(Rgb(0x2B2B2B, back)))
            for (int y = Rim + 2; y < ListTop - pad / 2; y += 4) { g.FillRectangle(dark, Rim, y, Width - Rim * 2, 1); g.FillRectangle(light, Rim, y + 1, Width - Rim * 2, 1); }
        int h = Front - pad / 2;
        // The raised frame: lit from the top left, with a groove where it meets the inside.
        int floor = Height - h - 2, inside = Width - Rim * 2;
        using (var face = new SolidBrush(Rgb(0x2C2C2E, Math.Max(back, .35)))) {
            g.FillRectangle(face, 0, 0, Width, Rim); g.FillRectangle(face, 0, Rim, Rim, floor - Rim); g.FillRectangle(face, Width - Rim, Rim, Rim, floor - Rim);
        }
        using (var lit = new Pen(Rgb(0x6A6A6E, Math.Max(back, .35))))
        using (var shade = new Pen(Rgb(0x050505, Math.Max(back, .35)))) {
            g.DrawLine(lit, 0, 1, Width, 1); g.DrawLine(lit, 1, 0, 1, floor);
            g.DrawLine(shade, Width - 2, 0, Width - 2, floor);
            g.DrawRectangle(shade, Rim - 1, Rim - 1, inside + 1, floor - Rim);
            g.DrawLine(lit, Width - Rim + 1, Rim, Width - Rim + 1, floor);
        }
        if (wood == null || wood.Width != Width || wood.Height != h) {
            if (wood != null) wood.Dispose();
            wood = Grain(Width, h);
        }
        using (var fade = new ImageAttributes()) {
            fade.SetColorMatrix(new ColorMatrix { Matrix33 = (float)back });
            g.DrawImage(wood, new Rectangle(0, Height - h, Width, h), 0, 0, Width, h, GraphicsUnit.Pixel, fade);
        }
        using (var gap = new SolidBrush(Rgb(0x000000, back))) g.FillRectangle(gap, 0, Height - h - 2, Width, 2);
        g.ResetClip();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var line = Round(new RectangleF(Rim + pad / 2f, ButtonTop - 1.5f, inside - pad, ButtonHeight + 3), pad))
        using (var pen = new Pen(Rgb(Orange, Math.Max(back, .5)))) g.DrawPath(pen, line);
    }

    static Bitmap Grain(int w, int h) {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = new int[w * h];
        var dice = new Random(2600);
        var streak = new double[h * 3 + 8];
        for (int i = 0; i < streak.Length; i++) streak[i] = dice.NextDouble();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) {
                double at = y + 4 + 2.2 * Math.Sin(x * .011) + 1.1 * Math.Sin(x * .037 + 1), f = at - Math.Floor(at);
                int i = (int)at;
                double t = (streak[i] * (1 - f) + streak[i + 1] * f) * (1 - .35 * y / h) + (y < 2 ? .35 : 0);   // lit along the top edge
                data[y * w + x] = unchecked((int)0xFF000000) | Theme.Mix(0x3A1C0B, 0x9C5A2A, Math.Min(1, t));
            }
        var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(data, 0, d.Scan0, data.Length);
        bmp.UnlockBits(d);
        return bmp;
    }

    void Draw() {
        dirty = false;
        int w = Width, h = Height;
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb)) {
            using (var g = Graphics.FromImage(bmp))
            using (var left = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center }) {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                // Windows ignores clicks on fully clear pixels, so the background never quite reaches zero.
                using (var shape = Round(new RectangleF(.5f, .5f, w - 1, h - 1), pad * 2))
                using (var fill = new SolidBrush(Rgb(console ? 0x141414 : theme.Back, Math.Max(back, 1 / 255.0))))
                using (var edge = new Pen(Rgb(Theme.Mix(theme.Back, 0xFFFFFF, .25), back))) { g.FillPath(fill, shape); if (console) DrawConsole(g, shape); g.DrawPath(edge, shape); }

                // Position slider, in the bar colours.
                var box = SeekBox;
                double at = held == Zone.Seek ? wanted : length > 0 ? Math.Min(1, position / length) : 0;
                float thick = Math.Max(4, row / 4), y = box.Y + (box.Height - thick) / 2;
                var track = new RectangleF(box.X, y, box.Width, thick);
                FillRound(g, Rgb(Theme.Mix(theme.Back, theme.Accent2, .4), Math.Max(back, .45)), track, thick);
                if (length > 0) {
                    float x = (float)(box.X + box.Width * at);
                    using (var path = Round(track, thick))
                    using (var paint = new LinearGradientBrush(new RectangleF(track.X - 1, track.Y, track.Width + 2, track.Height), Color.Black, Color.White, 0f)) {
                        var mix = new ColorBlend(9);
                        for (int i = 0; i < 9; i++) { mix.Positions[i] = i / 8f; mix.Colors[i] = Rgb(theme.Bar(1 - i / 8.0), 1); }
                        paint.InterpolationColors = mix;
                        g.SetClip(new RectangleF(track.X, track.Y - 1, x - track.X, track.Height + 2));
                        g.FillPath(paint, path);
                        g.ResetClip();
                    }
                    float kw = Math.Max(6, row / 3), kh = row * .7f;
                    FillRound(g, Rgb(theme.Peak, 1), new RectangleF(x - kw / 2, box.Y + (box.Height - kh) / 2, kw, kh), kw / 2);
                }

                for (var z = Zone.Previous; z <= Zone.Close; z++) if (z != Zone.Spotify || HasSwitch) DrawIcon(g, z);
                int used = ButtonBox(HasSwitch ? Zone.Spotify : Zone.Open).Right;
                string time = Clock(at * length) + " / " + Clock(length);
                float room = ButtonBox(Zone.Close).X - used - pad;
                if (length > 0 && g.MeasureString(time, Font).Width <= room)
                    using (var right = new StringFormat(left) { Alignment = StringAlignment.Far })
                        Write(g, time, new RectangleF(used, ButtonTop, room, ButtonHeight), theme.Accent, right);

                var list = ListBox;
                if (player.Files.Count == 0) Write(g, "Drop music here", new RectangleF(list.X, list.Y, list.Width, row), theme.Accent, left);
                var unknown = new List<string>();
                using (var right = new StringFormat(left) { Alignment = StringAlignment.Far })
                for (int n = 0; n < Rows && top + n < player.Files.Count; n++) {
                    int i = top + n;
                    var r = new RectangleF(list.X, list.Y + n * row, list.Width, row);
                    if (picked.Contains(i)) FillRound(g, Rgb(Theme.Mix(theme.Back, theme.Accent2, .45), Math.Max(back, .35)), r, pad);
                    int color = i == player.Index ? Theme.Mix(theme.Peak, 0xFFFFFF, .5) : theme.Accent;
                    double seconds;
                    if (!lengths.Get(player.Files[i], out seconds)) unknown.Add(player.Files[i]);
                    if (seconds > 0) {
                        string lasts = Clock(seconds);
                        float wide = g.MeasureString(lasts, Font).Width;
                        if (wide * 3 < r.Width) { Write(g, lasts, r, color, right); r.Width -= wide; }   // no room in a very narrow list
                    }
                    Write(g, (i + 1) + ". " + Path.GetFileNameWithoutExtension(player.Files[i]), r, color, left);
                }
                lengths.Find(unknown);
                if (dropAt >= 0)
                    using (var pen = new Pen(Rgb(theme.Peak, 1), Math.Max(2, row / 9))) { float ly = list.Y + (dropAt - top) * row; g.DrawLine(pen, list.X, ly, list.Right, ly); }
                if (MaxTop > 0) {
                    FillRound(g, Rgb(theme.Dots, back), ScrollBox, BarWidth);
                    FillRound(g, Rgb(hover == Zone.Scroll || held == Zone.Scroll ? theme.Accent : theme.Accent2, Math.Max(back, .5)), Thumb, BarWidth);
                }
            }
            Layered.Paint(this, bmp);
        }
    }
}

// Reads how long songs are, off the window's thread. Only the rows on screen are asked for.
class SongLengths {
    readonly Dictionary<string, double> known = new Dictionary<string, double>();   // 0 = couldn't read it
    List<string> wanted = new List<string>();
    bool working;
    public volatile bool Fresh;        // something new to draw

    // False means it hasn't been looked at yet.
    public bool Get(string path, out double seconds) { lock (known) return known.TryGetValue(path, out seconds); }

    // Returns true if that changes what the list shows.
    public bool Learn(string path, double seconds) {
        lock (known) {
            double old;
            known.TryGetValue(path, out old);
            known[path] = seconds;
            return (int)old != (int)seconds;
        }
    }

    // Gives songs that couldn't be read another chance, in case the drive is back.
    public void Retry() {
        lock (known) {
            var failed = new List<string>();
            foreach (var k in known) if (k.Value <= 0) failed.Add(k.Key);
            foreach (var path in failed) known.Remove(path);
        }
    }

    public void Find(List<string> paths) {
        lock (known) {
            wanted = paths;                                 // forget rows that were scrolled past
            if (working || paths.Count == 0) return;
            working = true;
        }
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            while (true) {
                string path = null;
                lock (known) {
                    foreach (var p in wanted) if (!known.ContainsKey(p)) { path = p; break; }
                    if (path == null) { working = false; return; }
                }
                double seconds = 0;
                try {
                    var file = TrackWatcher.Wait(Windows.Storage.StorageFile.GetFileFromPathAsync(path), 20);
                    seconds = TrackWatcher.Wait(file.Properties.GetMusicPropertiesAsync(), 20).Duration.TotalSeconds;
                } catch (Exception) { }
                lock (known) if (!known.ContainsKey(path)) known[path] = seconds;
                Fresh = true;
            }
        });
    }
}

// Puts a bitmap on a window with per-pixel transparency. The window needs the layered style (0x80000).
static class Layered {
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr at, ref Size size, IntPtr src, ref Point from, int key, ref Blend blend, int flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

    public static void Paint(Form form, Bitmap bmp) {
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero), image = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(dc, image);
        var size = bmp.Size; var from = Point.Empty;
        var blend = new Blend { Alpha = 255, Format = 1 };
        UpdateLayeredWindow(form.Handle, IntPtr.Zero, IntPtr.Zero, ref size, dc, ref from, 0, ref blend, 2);
        SelectObject(dc, old); DeleteObject(image); DeleteDC(dc);
    }
}

// The big album art that shows while the mouse is on the small one. Clicks go straight through it.
class CoverPopup : Form {
    const int Border = 3;
    byte[] drawn;
    int drawnColor;

    public CoverPopup() {
        Text = "Album art";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams {
        get { var p = base.CreateParams; p.ExStyle |= 0x080800A0; return p; }   // layered, tool window, click-through, never takes focus
    }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }

    // small = where the little cover is on the screen. Sits above it, or below if there's no room.
    public void ShowFor(Form owner, Rectangle small, byte[] art, int color) {
        var screen = Screen.FromControl(owner).Bounds;
        int size = screen.Height * 3 / 10;
        int x = Math.Max(screen.Left, Math.Min(screen.Right - size, small.Left + small.Width / 2 - size / 2));
        int y = small.Top - size - 4 >= screen.Top ? small.Top - size - 4 : Math.Min(small.Bottom + 4, screen.Bottom - size);
        var spot = new Rectangle(x, y, size, size);
        if (Visible && Bounds == spot && drawn == art && drawnColor == color) return;
        Bounds = spot;
        if (!Visible) Show(owner);
        drawn = art; drawnColor = color;
        using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb)) {
            using (var g = Graphics.FromImage(bmp)) {
                g.Clear(Color.FromArgb(255, color >> 16 & 255, color >> 8 & 255, color & 255));
                DrawArt(g, art, new Rectangle(Border, Border, size - Border * 2, size - Border * 2));
            }
            Layered.Paint(this, bmp);
        }
    }

    // Draws a cover cropped to a square.
    public static void DrawArt(Graphics g, byte[] art, Rectangle to) {
        using (var ms = new MemoryStream(art))
        using (var full = new Bitmap(ms))
        using (var wrap = new ImageAttributes()) {
            int side = Math.Min(full.Width, full.Height);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            wrap.SetWrapMode(WrapMode.TileFlipXY);          // no dark fringe at the edges
            g.DrawImage(full, to, (full.Width - side) / 2, (full.Height - side) / 2, side, side, GraphicsUnit.Pixel, wrap);
        }
    }
}
