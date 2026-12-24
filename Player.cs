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
    public int Index = -1, Version;     // Version goes up whenever the list changes
    public volatile TrackInfo Info = new TrackInfo();
    public event Action Changed;
    volatile bool playing;
    volatile int turn, loaded;         // which song was asked for, and which one the player holds
    int failures;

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
        if (!add) Files.Clear();
        int first = Files.Count;
        Files.AddRange(files);
        Version++;
        if (!add || Index < 0) PlayAt(first);
        else Raise();
    }

    public void PlayAt(int i) { failures = 0; Go(i); }

    void Go(int i) {
        if (i < 0 || i >= Files.Count) return;
        Index = i;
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
        if (!playing && loaded < 0) { PlayAt(Index + 1 < Files.Count ? Index : 0); return; }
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

    public void Remove(int i) {
        if (i < 0 || i >= Files.Count || i == Index) return;               // the current song stays
        Files.RemoveAt(i);
        Version++;
        if (i < Index) Index--;
        Raise();
    }

    void Raise() { if (Changed != null) Changed(); }
    public void Close() { lock (gate) { turn++; media.Pause(); media.Dispose(); } }
}
