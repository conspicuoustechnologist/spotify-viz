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
    public int[] ArtColors;      // three colours, bottom to top; null when there's no artwork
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

    void Watch() {
        var manager = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
        string shown = null;
        int artTries = 0;
        while (true) {
            GlobalSystemMediaTransportControlsSession spotify = null;
            foreach (var s in manager.GetSessions())
                if (s.SourceAppUserModelId.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0) spotify = s;
            if (spotify == null) { Current = new TrackInfo(); Time = new Timing(); shown = null; }
            else {
                var line = spotify.GetTimelineProperties();
                Time = new Timing { At = line.Position.TotalSeconds, Length = line.EndTime.TotalSeconds, When = line.LastUpdatedTime,
                    Playing = spotify.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing };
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
            Thread.Sleep(1000);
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

    // The strongest hues on the cover, brightened enough to work as lights.
    public static int[] Palette(byte[] image) {
        const int Size = 48, Hues = 24;
        var weight = new double[Hues];
        var hue = new double[Hues];
        double total = 0;
        using (var ms = new MemoryStream(image))
        using (var full = new Bitmap(ms))
        using (var small = new Bitmap(full, Size, Size))
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++) {
                    Color c = small.GetPixel(x, y);
                    double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
                    double w = (max - min) * max;
                    if (max - min < 0.12) continue;
                    int bin = (int)(c.GetHue() / 360 * Hues) % Hues;
                    weight[bin] += w; hue[bin] += w * c.GetHue(); total += w;
                }
        if (total < Size * Size * 0.012) return new[] { 0x5A6072, 0xA8B0C4, 0xFFFFFF };   // black and white cover
        var picks = new System.Collections.Generic.List<double>();
        double first = 0;
        for (int n = 0; n < 3; n++) {
            int best = 0;
            for (int i = 1; i < Hues; i++) if (weight[i] > weight[best]) best = i;
            if (n == 0) first = weight[best];
            if (weight[best] <= 0 || weight[best] < first * 0.08) break;
            picks.Add(hue[best] / weight[best]);
            for (int d = -2; d <= 2; d++) weight[(best + d + Hues) % Hues] = 0;
        }
        if (picks.Count == 1) return new[] { Hsv(picks[0], 0.95, 0.75), Hsv(picks[0], 0.85, 1), Hsv(picks[0], 0.15, 1) };
        if (picks.Count == 2) return new[] { Hsv(picks[0], 0.9, 0.95), Hsv(picks[1], 0.85, 1), Hsv(picks[1], 0.3, 1) };
        return new[] { Hsv(picks[0], 0.9, 0.95), Hsv(picks[1], 0.85, 1), Hsv(picks[2], 0.75, 1) };
    }

    static int Hsv(double h, double s, double v) {
        int rgb = 0;
        foreach (int n in new[] { 5, 3, 1 }) {
            double k = (n + h / 60) % 6;
            rgb = rgb << 8 | (int)Math.Round(255 * (v - v * s * Math.Max(0, Math.Min(1, Math.Min(k, 4 - k)))));
        }
        return rgb;
    }
}
