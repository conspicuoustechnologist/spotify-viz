// Now-playing info and album art, from the same Windows media controls the volume popup uses.
using System;
using System.Drawing;
using System.IO;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;

class TrackInfo {
    public string Text = "", Artist = "", Title = "", Album = "", Label = "";    // Label = record label, which only files have
    public void Name(string artist, string title, string album) { Artist = (artist ?? "").Trim(); Title = (title ?? "").Trim(); Album = (album ?? "").Trim(); }
    public int[] ArtColors;      // the main colour, a second one, then the bar colours from top to bottom; null when there's no artwork
    public byte[] Art;           // the cover itself, as an image file
    public void SetArt(byte[] image) { ArtColors = TrackWatcher.Palette(image); Art = image; }
}

// Where Spotify was in the song when it last told Windows.
class Timing {
    public double At, Length;    // seconds
    public DateTimeOffset When;
    public bool Playing;
    public double Now { get { return Math.Max(0, Math.Min(Length, At + (Playing ? (DateTimeOffset.UtcNow - When).TotalSeconds : 0))); } }
}

class TrackWatcher {
    public volatile Timing Time = new Timing();
    public volatile TrackInfo Current = new TrackInfo();
    public volatile string Error = "";
    public volatile bool Found;                // Spotify is open and has shown up in the Windows media controls

    public TrackWatcher() {
        var t = new Thread(Loop);
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
    }

    public static T Wait<T>(IAsyncOperation<T> op, int seconds = 5) {
        for (int i = 0; op.Status == AsyncStatus.Started; i++) {
            if (i > seconds * 100) throw new TimeoutException("Windows didn't answer");
            Thread.Sleep(10);
        }
        return op.GetResults();
    }

    void Loop() {
        while (true) {
            try { Watch(); } catch (Exception e) { Error = e.Message; }
            Thread.Sleep(5000);
        }
    }

    readonly AutoResetEvent wake = new AutoResetEvent(false);

    static GlobalSystemMediaTransportControlsSession Spotify(GlobalSystemMediaTransportControlsSessionManager manager) {
        GlobalSystemMediaTransportControlsSession spotify = null;
        foreach (var s in manager.GetSessions())
            if (s.SourceAppUserModelId.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0) spotify = s;
        return spotify;
    }

    // These control Spotify the same way the media keys on a keyboard do.
    public void Toggle() { Ask(s => s.TryTogglePlayPauseAsync()); }
    public void Skip(int by) { Ask(s => by < 0 ? s.TrySkipPreviousAsync() : s.TrySkipNextAsync()); }
    public void Seek(double seconds) {
        var t = Time;
        Time = new Timing { At = seconds, Length = t.Length, When = DateTimeOffset.UtcNow, Playing = t.Playing };   // show it before Spotify answers
        Ask(s => {
            soughtStamp = s.GetTimelineProperties().LastUpdatedTime;
            sought = new Timing { At = seconds, Length = t.Length, When = DateTimeOffset.UtcNow, Playing = t.Playing };
            return s.TryChangePlaybackPositionAsync((long)(seconds * TimeSpan.TicksPerSecond));
        });
    }

    // Turns Spotify's playback on or off, whatever it was doing.
    public void Play(bool on) {
        var t = Time;
        Time = new Timing { At = t.Now, Length = t.Length, When = DateTimeOffset.UtcNow, Playing = on };
        Ask(s => on ? s.TryPlayAsync() : s.TryPauseAsync());
    }

    // Where we last moved the song to. Spotify can take a while to report it, so this counts until its next report.
    volatile Timing sought;
    DateTimeOffset soughtStamp;

    void Ask(Func<GlobalSystemMediaTransportControlsSession, IAsyncOperation<bool>> what) {
        ThreadPool.QueueUserWorkItem(delegate {
            try {
                var spotify = Spotify(Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync()));
                if (spotify == null) return;
                Wait(what(spotify));
                Thread.Sleep(200);
                wake.Set();                                                // so the timer and lyrics catch up right away
            } catch (Exception e) { Error = e.Message; }
        });
    }

    void Watch() {
        var manager = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
        string shown = null;
        int artTries = 0;
        while (true) {
            var spotify = Spotify(manager);
            Found = spotify != null;
            if (spotify == null) { Current = new TrackInfo(); Time = new Timing(); shown = null; }
            else {
                var line = spotify.GetTimelineProperties();
                Time = new Timing { At = line.Position.TotalSeconds, Length = line.EndTime.TotalSeconds, When = line.LastUpdatedTime,
                    Playing = spotify.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing };
                var mine = sought;
                if (mine != null && line.LastUpdatedTime == soughtStamp) {
                    var kept = new Timing { At = mine.Now, Length = Time.Length, When = DateTimeOffset.UtcNow, Playing = Time.Playing };
                    Time = kept;
                    if (sought == mine) sought = kept;
                } else if (mine != null) sought = null;
                var m = Wait(spotify.TryGetMediaPropertiesAsync());
                string text = Join(m.Artist, m.Title, m.AlbumTitle);
                // Artwork often arrives a moment after the title, so look again a few times.
                if (text != shown) { shown = text; artTries = 4; }
                if (artTries > 0) {
                    artTries--;
                    var info = new TrackInfo { Text = text };
                    info.Name(m.Artist, m.Title, m.AlbumTitle);
                    try { if (m.Thumbnail != null) using (var art = Wait(m.Thumbnail.OpenReadAsync())) info.SetArt(Read(art)); }
                    catch (Exception e) { Error = e.Message; }
                    Current = info;
                }
            }
            wake.WaitOne(1000);
        }
    }

    static string Join(params string[] all) {
        var parts = new System.Collections.Generic.List<string>();
        foreach (var part in all)
            if (!string.IsNullOrWhiteSpace(part)) parts.Add(part.Trim());
        string text = string.Join("  -  ", parts.ToArray());
        return text.Length > 300 ? text.Substring(0, 300) : text;
    }

    // Tags and cover colours for a music file.
    public static TrackInfo FromFile(Windows.Storage.StorageFile file, string fallback) {
        var tags = Wait(file.Properties.GetMusicPropertiesAsync(), 20);
        var info = new TrackInfo { Text = string.IsNullOrWhiteSpace(tags.Title) ? fallback : Join(tags.Artist, tags.Title, tags.Album) };
        info.Name(tags.Artist, tags.Title, tags.Album);
        info.Label = (tags.Publisher ?? "").Trim();
        try {
            using (var art = Wait(file.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.MusicView, 512), 20))
                if (art != null && art.Type == Windows.Storage.FileProperties.ThumbnailType.Image) info.SetArt(Read(art));
        } catch (Exception) { }
        return info;
    }

    static byte[] Read(Windows.Storage.Streams.IRandomAccessStream stream) {
        using (var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0))) {
            var load = reader.LoadAsync((uint)stream.Size);
            for (int i = 0; load.Status == AsyncStatus.Started && i < 500; i++) Thread.Sleep(10);
            var bytes = new byte[load.GetResults()];
            reader.ReadBytes(bytes);
            return bytes;
        }
    }

    // Every hue on the cover, brightened enough to work as lights, each getting as much of the bars as it has of the cover.
    public static int[] Palette(byte[] image) {
        const int Size = 48, Hues = 24, Steps = 32;
        var weight = new double[Hues];
        double total = 0;
        using (var ms = new MemoryStream(image))
        using (var full = new Bitmap(ms))
        using (var small = new Bitmap(full, Size, Size))
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++) {
                    Color c = small.GetPixel(x, y);
                    double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
                    if (max - min < 0.12) continue;
                    double w = Math.Sqrt((max - min) * max);                // dull colours count for less, but still count
                    weight[(int)(c.GetHue() / 360 * Hues) % Hues] += w; total += w;
                }
        if (total < Size * Size * 0.03) return new[] { 0xA8B0C4, 0x5A6072, 0xFFFFFF, 0xA8B0C4, 0x5A6072 };   // black and white cover
        double kept = 0;
        for (int i = 0; i < Hues; i++) { if (weight[i] < total * 0.02) weight[i] = 0; kept += weight[i]; }

        // The main colour is the strongest group of neighbouring hues. The second is the strongest one that looks different.
        Func<int, double> group = i => weight[i] * 1.01 + weight[(i + 1) % Hues] + weight[(i + Hues - 1) % Hues];
        int first = 0, second = -1;
        for (int i = 1; i < Hues; i++) if (weight[i] > 0 && group(i) > group(first)) first = i;
        for (int i = 0; i < Hues; i++) {
            int apart = Math.Abs(i - first);
            if (weight[i] > 0 && Math.Min(apart, Hues - apart) >= 3 && (second < 0 || group(i) > group(second))) second = i;
        }

        // Go around the colour wheel, starting after the widest gap, so neighbouring colours blend.
        int start = 0, widest = -1;
        for (int i = 0; i < Hues; i++) {
            if (weight[i] == 0) continue;
            int gap = 0;
            while (gap < Hues - 1 && weight[(i + Hues - 1 - gap) % Hues] == 0) gap++;
            if (gap > widest) { widest = gap; start = i; }
        }
        double before = 0;
        for (int i = start; i != first; i = (i + 1) % Hues) before += weight[i];
        bool flip = before + weight[first] / 2 > kept / 2;                  // the main colour goes toward the bottom

        var colors = new int[Steps + 2];
        colors[0] = Lamp(first);
        colors[1] = second < 0 ? Hsv(first * 15 + 7.5, 0.95, 0.7) : Lamp(second);
        for (int n = 0; n < Steps; n++) {
            // The top of a bar is lit less often than the bottom, so colours up there get more height
            // to make up for it. The cube comes from measuring how high the bars go in real songs.
            double up = (n + 0.5) / Steps, share = 1 - Math.Pow(1 - up, 3), sum = 0;
            if (flip) share = 1 - share;
            int hue = start;
            for (int k = 0; k < Hues; k++) {
                int i = (start + k) % Hues;
                if (weight[i] == 0) continue;
                hue = i;
                sum += weight[i] / kept;
                if (sum >= share) break;
            }
            colors[Steps + 1 - n] = Lamp(hue);
        }
        return colors;
    }
    static int Lamp(int hue) { return Hsv(hue * 15 + 7.5, 0.88, 1); }

    static int Hsv(double h, double s, double v) {
        int rgb = 0;
        foreach (int n in new[] { 5, 3, 1 }) {
            double k = (n + h / 60) % 6;
            rgb = rgb << 8 | (int)Math.Round(255 * (v - v * s * Math.Max(0, Math.Min(1, Math.Min(k, 4 - k)))));
        }
        return rgb;
    }
}
