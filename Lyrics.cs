// Finds lyrics on lrclib.net, a free lyrics site, and keeps a copy so each song is only looked up once.
// Nothing is sent while lyrics are turned off.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

class Lyrics {
    public string[] Lines;
    public double[] Times;             // seconds, one per line; null when the lyrics aren't timed

    // "[01:23.45]words". A line can have several times when it repeats.
    public static Lyrics Timed(string text) {
        var all = new List<KeyValuePair<double, string>>();
        foreach (var line in text.Split('\n')) {
            var m = Regex.Match(line, @"^\s*(?:\[(\d+):(\d+(?:\.\d+)?)\]\s*)+");
            if (!m.Success) continue;
            string words = Regex.Replace(line.Substring(m.Length), @"<\d+:\d+(\.\d+)?>", "").Trim();
            for (int i = 0; i < m.Groups[1].Captures.Count; i++)
                all.Add(new KeyValuePair<double, string>(double.Parse(m.Groups[1].Captures[i].Value, CultureInfo.InvariantCulture) * 60
                    + double.Parse(m.Groups[2].Captures[i].Value, CultureInfo.InvariantCulture), words));
        }
        if (all.Count == 0) return null;
        var order = new int[all.Count];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        Array.Sort(order, (a, b) => all[a].Key != all[b].Key ? all[a].Key.CompareTo(all[b].Key) : a - b);
        return new Lyrics { Lines = Array.ConvertAll(order, i => all[i].Value), Times = Array.ConvertAll(order, i => all[i].Key) };
    }

    public static Lyrics Plain(string text) {
        return new Lyrics { Lines = Array.ConvertAll(text.Trim().Split('\n'), s => s.Trim()) };
    }

    // The line being sung at this moment, or -1 before the first one.
    public int At(double seconds) {
        int i = Array.BinarySearch(Times, seconds);
        if (i < 0) return ~i - 1;
        while (i + 1 < Times.Length && Times[i + 1] <= seconds) i++;
        return i;
    }
}

class LyricFinder {
    public static string Site = "https://lrclib.net";
    readonly string folder;
    public volatile Lyrics Found;
    public volatile string State = "";   // searching, timed, plain, none or offline
    string song;
    double length;
    int since = Environment.TickCount;
    bool started;
    volatile int ticket;                 // goes up when the song changes, so late answers are ignored

    public LyricFinder(string folder) { this.folder = folder; }

    public void Stop() {
        if (song == null) return;
        song = null; ticket++; Found = null; State = "";
    }

    // Called every frame with whatever is playing.
    public void Want(string artist, string title, string album, double seconds) {
        string now = artist + "\n" + title + "\n" + album;
        // Spotify can report the new song a moment before its new length, so a changed length starts over.
        if (now != song || started && seconds > 0 && Math.Abs(seconds - length) > 2) {
            song = now; since = Environment.TickCount; started = false; ticket++; Found = null;
            State = artist == "" || title == "" ? "none" : "searching";
        }
        if (started || State == "none" || seconds <= 0 || Environment.TickCount - since < 300) return;
        started = true;
        length = seconds;
        int mine = ticket;
        ThreadPool.QueueUserWorkItem(delegate { Look(mine, now, artist, title, seconds); });
    }

    void Look(int mine, string key, string artist, string title, double seconds) {
        string file = Path.Combine(folder, Name(key + "\n" + (int)Math.Round(seconds)) + ".txt"), answer = null;
        try {
            if (File.Exists(file)) answer = File.ReadAllText(file);
            if (answer == "none" && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(30)) answer = null;   // someone may have added them
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
        if (answer == null) {
            Thread.Sleep(1200);          // don't look up songs that are only being skipped past
            if (mine != ticket) return;
            try { answer = Search(artist, title, seconds, () => mine == ticket); }
            catch (Exception) {
                if (mine == ticket) { State = "offline"; since = Environment.TickCount + 60000; started = false; }   // try again in a minute
                return;
            }
            if (answer == null) return;
            try { Directory.CreateDirectory(folder); File.WriteAllText(file, answer); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        var found = answer.StartsWith("timed\n") ? Lyrics.Timed(answer.Substring(6)) : answer.StartsWith("plain\n") ? Lyrics.Plain(answer.Substring(6)) : null;
        if (mine != ticket) return;
        Found = found;
        State = found == null ? "none" : found.Times != null ? "timed" : "plain";
    }

    public static string Name(string key) {
        using (var sha = System.Security.Cryptography.SHA1.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "").ToLowerInvariant();
    }

    // "timed" or "plain" with the lyrics on the lines below, or "none". Null if the song changed meanwhile.
    static string Search(string artist, string title, double seconds, Func<bool> wanted) {
        string found = Pick(Get(artist, title), artist, title, seconds);
        if (found != null) return found;
        // Try again without "(2011 Remaster)", "feat. Someone" or the second artist.
        string shortTitle = Clean(title), shortArtist = FirstArtist(artist);
        if (shortTitle == "") shortTitle = title;
        if (shortTitle == title && shortArtist == artist) return "none";
        Thread.Sleep(500);
        if (!wanted()) return null;
        return Pick(Get(shortArtist, shortTitle), shortArtist, shortTitle, seconds) ?? "none";
    }

    public static string FirstArtist(string artist) {
        string first = Regex.Split(artist, @"[;,]|\s+(?:feat|ft)\b", RegexOptions.IgnoreCase)[0].Trim();
        return first == "" ? artist : first;
    }

    public static string Clean(string title) {
        return Regex.Replace(title, @"\s*[\(\[][^\)\]]*[\)\]]|\s+-\s+.*\b(remaster(ed)?|deluxe|version|edit|mix|live|mono|stereo)\b.*$|\s+(feat|ft)\b.*$", "", RegexOptions.IgnoreCase).Trim();
    }

    static string Get(string artist, string title) {
        return Fetch(Site + "/api/search?artist_name=" + Uri.EscapeDataString(artist) + "&track_name=" + Uri.EscapeDataString(title));
    }

    public static string Fetch(string address) {
        ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2, which .NET 4 doesn't turn on by itself
        var ask = (HttpWebRequest)WebRequest.Create(address);
        ask.UserAgent = "SpotifyViz/1.3.1";
        ask.Timeout = ask.ReadWriteTimeout = 15000;
        ask.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
        using (var reply = ask.GetResponse())
        using (var reader = new StreamReader(reply.GetResponseStream(), Encoding.UTF8)) return reader.ReadToEnd();
    }

    // Picks the version closest in length. Times only fit if it's the same recording, so otherwise they're dropped.
    public static string Pick(string json, string artist, string title, double seconds) {
        string best = null;
        double bestScore = double.MaxValue;
        foreach (var item in (object[])new JavaScriptSerializer { MaxJsonLength = 20000000 }.DeserializeObject(json)) {
            var r = (Dictionary<string, object>)item;
            if (!SameBand(artist, Field(r, "artistName")) || !Same(title, Field(r, "trackName"))) continue;
            object d; r.TryGetValue("duration", out d);
            double off = d == null ? 9999 : Math.Abs(Convert.ToDouble(d, CultureInfo.InvariantCulture) - seconds);
            string timed = Field(r, "syncedLyrics"), plain = Field(r, "plainLyrics");
            var lines = timed == "" ? null : Lyrics.Timed(timed);
            string text;
            if (lines != null && off <= 3) text = "timed\n" + timed;
            else if (plain.Trim() != "") text = "plain\n" + plain;
            else if (lines != null) text = "plain\n" + string.Join("\n", lines.Lines);
            else continue;
            double score = off + (text[0] == 't' ? 0 : 10000) + (Plainly(title) == Plainly(Field(r, "trackName")) ? 0 : 5000);
            if (score < bestScore) { bestScore = score; best = text; }
        }
        return best;
    }

    public static string Field(Dictionary<string, object> r, string name) { object v; return r.TryGetValue(name, out v) && v is string ? (string)v : ""; }

    // Letters and digits only, without accents, so "Kätilöt" matches "Katilot".
    public static string Plainly(string s) {
        var b = new StringBuilder();
        foreach (char c in s.Normalize(NormalizationForm.FormD)) if (char.IsLetterOrDigit(c)) b.Append(char.ToLowerInvariant(c));
        return b.ToString();
    }
    // "The BoDeans" and "BoDeans, The" are the same band.
    static string NoThe(string band) { return Regex.Replace(band.Trim(), @"^the\s+(?=\S)|,\s*the$", "", RegexOptions.IgnoreCase); }
    public static bool SameBand(string a, string b) { return Same(NoThe(a), NoThe(b)); }
    public static bool Same(string a, string b) {
        string x = Plainly(a), y = Plainly(b);
        if (x == "" || y == "") return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        return x == y || Math.Min(x.Length, y.Length) >= 3 && (x.Contains(y) || y.Contains(x));
    }
}
