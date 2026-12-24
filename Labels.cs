// Finds an album's record label on musicbrainz.org for MTV mode, and keeps a copy so each album is only looked up once.
// Nothing is sent while MTV mode is off, or for files that already have the label in their tags.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;

class LabelFinder {
    public static string Site = "https://musicbrainz.org";
    public static int Pause = 1500;      // milliseconds between requests; the site allows one a second
    static readonly object line = new object();
    static int asked = Environment.TickCount - 60000;
    readonly string folder;
    public volatile string Found = "";
    string album;
    volatile int ticket;                 // goes up when the album changes, so late answers are ignored

    public LabelFinder(string folder) { this.folder = folder; }

    public void Stop() { if (album != null) { album = null; ticket++; Found = ""; } }

    // Called every frame with whatever is playing.
    public void Want(string artist, string title) {
        string now = artist + "\n" + title;
        if (now == album) return;
        album = now;
        int mine = ++ticket;
        Found = "";
        if (artist == "" || title == "") return;
        ThreadPool.QueueUserWorkItem(delegate { Look(mine, now, artist, title); });
    }

    void Look(int mine, string key, string artist, string title) {
        string file = Path.Combine(folder, LyricFinder.Name(key) + ".txt"), answer = null;
        try {
            if (File.Exists(file)) answer = File.ReadAllText(file);
            if (answer == "" && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(30)) answer = null;   // someone may have added it
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
        if (answer == null) {
            Thread.Sleep(500);           // don't look up songs that are only being skipped past
            // The site is often too busy to answer, so ask a few times.
            for (int tries = 0; answer == null; tries++) {
                if (mine != ticket || tries == 6) return;
                try { answer = Search(artist, title, () => mine == ticket); if (answer == null) return; }
                catch (Exception) { Thread.Sleep(Pause * (1 + tries)); }
            }
            try { Directory.CreateDirectory(folder); File.WriteAllText(file, answer); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        if (mine == ticket) Found = answer;
    }

    // The label, or "" if there isn't one. Null if the album changed meanwhile.
    static string Search(string artist, string title, Func<bool> wanted) {
        string json = Get(artist, title, wanted);
        if (json == null) return null;
        string found = Pick(json, artist, title);
        string shortTitle = LyricFinder.Clean(title), shortArtist = LyricFinder.FirstArtist(artist);
        if (shortTitle == "") shortTitle = title;
        if (found != "" || shortTitle == title && shortArtist == artist) return found;
        json = Get(shortArtist, shortTitle, wanted);         // without "(Deluxe Edition)" or the second artist
        return json == null ? null : Pick(json, shortArtist, shortTitle);
    }

    static string Get(string artist, string title, Func<bool> wanted) {
        lock (line) {
            int wait = Pause - (Environment.TickCount - asked);
            if (wait > 0) Thread.Sleep(wait);
            if (!wanted()) return null;
            try { return LyricFinder.Fetch(Site + "/ws/2/release/?fmt=json&limit=50&query=" + Uri.EscapeDataString("artist:" + Quote(artist) + " AND release:" + Quote(title))); }
            finally { asked = Environment.TickCount; }
        }
    }
    static string Quote(string s) { return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }

    // The label of the earliest release. Albums often came out on several labels in the same year. Then a US one wins,
    // and after that the one with the most releases that year.
    public static string Pick(string json, string artist, string title) {
        var reply = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = 20000000 }.DeserializeObject(json);
        var labels = new List<string>();
        var ranks = new List<string>();
        foreach (var item in (object[])reply["releases"]) {
            var r = (Dictionary<string, object>)item;
            bool mine = false;
            foreach (var who in List(r, "artist-credit")) mine |= LyricFinder.SameBand(artist, LyricFinder.Field(who, "name"));
            if (!mine || !LyricFinder.Same(title, LyricFinder.Field(r, "title")) || LyricFinder.Field(r, "status") == "Bootleg") continue;
            string label = "";
            foreach (var info in List(r, "label-info")) {
                object l;
                string name = info.TryGetValue("label", out l) && l is Dictionary<string, object> ? LyricFinder.Field((Dictionary<string, object>)l, "name") : "";
                if (label == "" && !name.StartsWith("[")) label = name;    // "[no label]"
            }
            if (label == "") continue;
            string date = LyricFinder.Field(r, "date");
            if (date.Length < 4) date = "9999";
            string rank = (LyricFinder.Plainly(title) == LyricFinder.Plainly(LyricFinder.Field(r, "title")) ? "0" : "1") + date.Substring(0, 4)
                + (LyricFinder.Field(r, "country") == "US" ? "0" : "1");
            labels.Add(label);
            ranks.Add(rank);
        }
        string best = "", bestRank = null;
        for (int i = 0; i < labels.Count; i++) {
            int same = 0;
            for (int n = 0; n < labels.Count; n++) if (labels[n] == labels[i] && ranks[n].Substring(0, 5) == ranks[i].Substring(0, 5)) same++;
            string rank = ranks[i] + (99 - same).ToString("00");
            if (bestRank == null || string.CompareOrdinal(rank, bestRank) < 0) { bestRank = rank; best = labels[i]; }
        }
        return best;
    }

    static IEnumerable<Dictionary<string, object>> List(Dictionary<string, object> r, string name) {
        object all;
        if (r.TryGetValue(name, out all) && all is object[])
            foreach (var one in (object[])all) if (one is Dictionary<string, object>) yield return (Dictionary<string, object>)one;
    }
}
