// Plays music files with the player built into Windows. The playlist window is in Playlist.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

class Player {
    static readonly string[] Types = { ".mp3", ".wma", ".m4a", ".aac", ".flac", ".wav", ".ogg" };
    public static string Filter { get { return "Music|*" + string.Join(";*", Types) + "|All files|*.*"; } }

    readonly MediaPlayer media = new MediaPlayer();
    readonly Control ui;
    readonly object gate = new object();
    public readonly List<string> Files = new List<string>();
    public int Index = -1, Version, Loads;     // Version goes up whenever the list changes, Loads when a new one replaces it
    public volatile TrackInfo Info = new TrackInfo();
    public event Action Changed;
    volatile bool playing;
    volatile int turn, loaded;         // which song was asked for, and which one the player holds
    int failures;
    bool restored;                     // the list came from last time and nothing has played yet

    public Player(Control ui, double volume) {
        this.ui = ui;
        media.Volume = volume;
        media.CommandManager.IsEnabled = false;
        media.MediaOpened += delegate { int n = loaded; Post(delegate { if (n == turn) failures = 0; }); };
        media.MediaEnded += delegate { int n = loaded; Post(delegate { if (n == turn) Advance(); }); };
        media.MediaFailed += delegate { int n = loaded; Post(delegate { Failed(n); }); };
    }

    void Post(Action a) {
        try { ui.BeginInvoke(a); } catch (InvalidOperationException) { }   // window already closed
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrCmpLogicalW(string a, string b);

    // Turns dropped files and folders into a list of songs, in Explorer's order. Unreadable folders are skipped.
    public static List<string> Find(string[] paths) {
        var found = new List<string>();
        foreach (var path in paths) {
            if (!Directory.Exists(path)) { if (IsMusic(path)) found.Add(path); continue; }
            var inside = new List<string>();
            var todo = new Stack<string>();
            todo.Push(path);
            while (todo.Count > 0) {
                string dir = todo.Pop();
                try {
                    foreach (var f in Directory.GetFiles(dir)) if (IsMusic(f)) inside.Add(f);
                    foreach (var d in Directory.GetDirectories(dir)) todo.Push(d);
                } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            inside.Sort(StrCmpLogicalW);
            found.AddRange(inside);
        }
        return found;
    }
    static bool IsMusic(string path) { return Array.IndexOf(Types, Path.GetExtension(path).ToLowerInvariant()) >= 0; }

    public void Load(List<string> files, bool add) {
        if (!add) { Files.Clear(); Loads++; }
        int first = Files.Count;
        Files.AddRange(files);
        Version++;
        if (!add || Index < 0) PlayAt(first);
        else Raise();
    }

    public void PlayAt(int i) { failures = 0; Go(i); }

    // The list is kept between runs: the current song's number, then one path per line.
    public void Save(string file) {
        var lines = new List<string>(Files);
        lines.Insert(0, Index.ToString());
        try { File.WriteAllLines(file, lines); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    // Brings the list back without playing it. Play picks up at the same song.
    public void Restore(string file) {
        string[] lines;
        try { lines = File.ReadAllLines(file); } catch (IOException) { return; } catch (UnauthorizedAccessException) { return; }
        int i;
        if (lines.Length < 2 || !int.TryParse(lines[0], out i)) return;
        Files.AddRange(new ArraySegment<string>(lines, 1, lines.Length - 1));
        Index = Math.Max(0, Math.Min(Files.Count - 1, i));
        loaded = -1;
        restored = true;
        Version++;
        Raise();
    }

    void Go(int i) {
        if (i < 0 || i >= Files.Count) return;
        Index = i;
        restored = false;
        playing = true;
        string path = Files[i];
        int mine;
        lock (gate) { mine = ++turn; media.Pause(); }
        Info = new TrackInfo { Text = Path.GetFileNameWithoutExtension(path) };
        Raise();
        // Off the window's thread, because an external drive can take seconds to wake up.
        ThreadPool.QueueUserWorkItem(delegate {
            StorageFile file;
            try {
                file = TrackWatcher.Wait(StorageFile.GetFileFromPathAsync(path), 20);
                lock (gate) {
                    if (mine != turn) return;
                    loaded = mine;
                    media.Source = MediaSource.CreateFromStorageFile(file);
                    if (playing) media.Play();
                }
            } catch (Exception) { Post(delegate { Failed(mine); }); return; }
            try {
                var info = TrackWatcher.FromFile(file, Info.Text);
                Post(delegate { if (mine == turn && loaded == mine) Info = info; });   // not over a "can't play" message
            } catch (Exception) { }                                        // no tags: keep the file name
        });
    }

    void Advance() {
        if (Index + 1 < Files.Count) Go(Index + 1);
        else { playing = false; loaded = -1; Raise(); }                    // end of the list
    }

    void Failed(int which) {
        if (which != turn) return;
        if (++failures < Math.Min(10, Files.Count) && Index + 1 < Files.Count) { Go(Index + 1); return; }
        playing = false;
        loaded = -1;
        Info = new TrackInfo { Text = File.Exists(Files[Index]) ? "Can't play " + Path.GetFileName(Files[Index]) : "Can't find the music. Is the drive plugged in?" };
        Raise();
    }

    public void Toggle() {
        if (Files.Count == 0) return;
        if (!playing && loaded < 0) { PlayAt(restored || Index + 1 < Files.Count ? Index : 0); return; }
        lock (gate) { playing = !playing; if (playing) media.Play(); else media.Pause(); }
        Raise();
    }
    public bool Playing { get { return playing; } }
    // Seconds. Both are 0 while a song is still loading.
    public double Position { get { return loaded == turn ? media.PlaybackSession.Position.TotalSeconds : 0; } }
    public double Length { get { return loaded == turn ? media.PlaybackSession.NaturalDuration.TotalSeconds : 0; } }
    public void Seek(double seconds) { if (loaded == turn) media.PlaybackSession.Position = TimeSpan.FromSeconds(seconds); }
    public void Pause() { if (playing) Toggle(); }
    public void Resume() { if (!playing) Toggle(); }
    public void Skip(int by) { if (Files.Count > 0) PlayAt(Math.Max(0, Math.Min(Files.Count - 1, Index + by))); }

    // Takes songs off the list (never off the disk). If the current one goes, the next one left takes over.
    public void Remove(ICollection<int> rows) {
        if (rows.Count == 0) return;
        bool lost = rows.Contains(Index), was = playing;
        int next = 0;
        var kept = new List<string>();
        for (int i = 0; i < Files.Count; i++) {
            if (i == Index) next = kept.Count;
            if (!rows.Contains(i)) kept.Add(Files[i]);
        }
        Files.Clear();
        Files.AddRange(kept);
        Version++;
        if (!lost) Index = next;
        else if (was && next < Files.Count) { PlayAt(next); return; }
        else {
            lock (gate) { turn++; loaded = -1; playing = false; media.Pause(); }
            Index = Math.Min(next, Files.Count - 1);
            restored = Index >= 0;
            Info = new TrackInfo { Text = Index < 0 ? "" : Path.GetFileNameWithoutExtension(Files[Index]) };
        }
        Raise();
    }

    // Moves songs so they sit together, in order, in front of the row "before". Returns where they start.
    public int Move(ICollection<int> rows, int before) {
        var order = new List<int>();
        var moved = new List<int>(rows);
        moved.Sort();
        for (int i = 0; i < before; i++) if (!rows.Contains(i)) order.Add(i);
        int start = order.Count;
        order.AddRange(moved);
        for (int i = before; i < Files.Count; i++) if (!rows.Contains(i)) order.Add(i);
        var files = order.ConvertAll(i => Files[i]);
        Index = order.IndexOf(Index);
        Files.Clear();
        Files.AddRange(files);
        Version++;
        Raise();
        return start;
    }

    void Raise() { if (Changed != null) Changed(); }
    public void Close() { lock (gate) { turn++; media.Pause(); media.Dispose(); } }
}
