using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace QobuzLyrics
{
    public class Candidate
    {
        public int Id;
        public string TrackName = "", ArtistName = "", AlbumName = "";
        public double Duration;
        public bool Instrumental;
        public string Synced, Plain;
        public double Score;
        public bool GoodMatch;

        public LyricsKind Kind
        {
            get
            {
                if (!string.IsNullOrEmpty(Synced) && Synced.Trim().Length > 0) return LyricsKind.Synced;
                if (!string.IsNullOrEmpty(Plain) && Plain.Trim().Length > 0) return LyricsKind.Plain;
                if (Instrumental) return LyricsKind.Instrumental;
                return LyricsKind.None;
            }
        }

        public LyricsDoc ToDoc()
        {
            LyricsDoc d;
            LyricsKind k = Kind;
            if (k == LyricsKind.Synced) d = LyricsDoc.FromSynced(Synced);
            else if (k == LyricsKind.Plain) d = LyricsDoc.FromPlain(Plain);
            else { d = new LyricsDoc(); d.Kind = k; }
            d.MatchTitle = TrackName;
            d.MatchArtist = ArtistName;
            d.LrclibId = Id;
            return d;
        }

        public string Describe()
        {
            string kind = Kind == LyricsKind.Synced ? "synced" : Kind == LyricsKind.Plain ? "plain text" : Kind == LyricsKind.Instrumental ? "instrumental" : "no lyrics";
            string dur = Duration > 0 ? ((int)Duration / 60) + ":" + ((int)Duration % 60).ToString("00") : "?:??";
            return TrackName + " \u2014 " + ArtistName + (AlbumName.Length > 0 ? "  \u00B7  " + AlbumName : "") + "  \u00B7  " + dur + "  \u00B7  " + kind;
        }

        public static Candidate FromJson(object o)
        {
            if (!(o is Dictionary<string, object>)) return null;
            Candidate c = new Candidate();
            c.Id = (int)Json.Num(o, "id", 0);
            c.TrackName = Json.Str(o, "trackName") ?? Json.Str(o, "name") ?? "";
            c.ArtistName = Json.Str(o, "artistName") ?? "";
            c.AlbumName = Json.Str(o, "albumName") ?? "";
            c.Duration = Json.Num(o, "duration", 0);
            c.Instrumental = Json.Bool(o, "instrumental");
            c.Synced = Json.Str(o, "syncedLyrics");
            c.Plain = Json.Str(o, "plainLyrics");
            return c;
        }
    }

    // Looks songs up on LRCLIB (https://lrclib.net), a free, open database of synced lyrics.
    public class LyricsService
    {
        const string Base = "https://lrclib.net/api/";
        public delegate string HttpGetter(string url);
        public HttpGetter HttpGet = DefaultGet;

        public static string DefaultGet(string url)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "QobuzLyrics/1.0 (personal desktop lyrics viewer)";
            req.Accept = "application/json";
            req.Timeout = 12000;
            req.ReadWriteTimeout = 12000;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                HttpWebResponse r = ex.Response as HttpWebResponse;
                if (r != null && r.StatusCode == HttpStatusCode.NotFound) return null;
                throw;
            }
        }

        static string Q(string s) { return Uri.EscapeDataString(s ?? ""); }

        List<Candidate> Fetch(string url)
        {
            List<Candidate> list = new List<Candidate>();
            string body = HttpGet(url);
            if (body == null) return list;
            object root = Json.Parse(body);
            List<object> arr = root as List<object>;
            if (arr != null)
            {
                foreach (object o in arr) { Candidate c = Candidate.FromJson(o); if (c != null) list.Add(c); }
            }
            else
            {
                Candidate c = Candidate.FromJson(root);
                if (c != null && c.Id != 0) list.Add(c);
            }
            return list;
        }

        // Ranked candidates for the track: best first. Throws on network failure.
        public List<Candidate> Find(TrackInfo t)
        {
            Dictionary<int, Candidate> all = new Dictionary<int, Candidate>();
            List<KeyValuePair<string, string>> readings = new List<KeyValuePair<string, string>>();
            readings.Add(new KeyValuePair<string, string>(t.Title, t.Artist));
            if (!string.IsNullOrEmpty(t.AltTitle)) readings.Add(new KeyValuePair<string, string>(t.AltTitle, t.AltArtist));

            List<string> urls = new List<string>();
            if (t.Album.Length > 0 && t.Duration > 0)
                urls.Add(Base + "get?track_name=" + Q(t.Title) + "&artist_name=" + Q(t.Artist) + "&album_name=" + Q(t.Album)
                         + "&duration=" + ((int)Math.Round(t.Duration)).ToString(CultureInfo.InvariantCulture));
            foreach (KeyValuePair<string, string> r in readings)
            {
                string title = TextMatch.CleanTitle(r.Key);
                string primary = TextMatch.PrimaryArtist(r.Value);
                urls.Add(Base + "search?track_name=" + Q(title) + "&artist_name=" + Q(r.Value));
                if (primary != r.Value) urls.Add(Base + "search?track_name=" + Q(title) + "&artist_name=" + Q(primary));
                urls.Add(Base + "search?q=" + Q(primary + " " + title));
            }

            Exception lastError = null;
            int ok = 0;
            foreach (string url in urls)
            {
                try
                {
                    foreach (Candidate c in Fetch(url))
                        if (!all.ContainsKey(c.Id)) all[c.Id] = c;
                    ok++;
                }
                catch (Exception ex) { lastError = ex; }
                List<Candidate> ranked = Rank(all.Values, readings, t.Duration);
                if (ranked.Count > 0 && ranked[0].GoodMatch && ranked[0].Kind == LyricsKind.Synced) return ranked;
            }
            if (ok == 0 && lastError != null) throw lastError;
            return Rank(all.Values, readings, t.Duration);
        }

        public List<Candidate> Search(string query, TrackInfo t)
        {
            List<Candidate> found = Fetch(Base + "search?q=" + Q(query));
            List<KeyValuePair<string, string>> readings = new List<KeyValuePair<string, string>>();
            if (t != null) readings.Add(new KeyValuePair<string, string>(t.Title, t.Artist));
            return Rank(found, readings, t != null ? t.Duration : 0);
        }

        public static List<Candidate> Rank(IEnumerable<Candidate> cands, List<KeyValuePair<string, string>> readings, double duration)
        {
            List<Candidate> list = new List<Candidate>();
            foreach (Candidate c in cands)
            {
                if (c.Kind == LyricsKind.None) continue;
                Score(c, readings, duration);
                list.Add(c);
            }
            list.Sort(delegate(Candidate a, Candidate b) { return b.Score.CompareTo(a.Score); });
            return list;
        }

        public static void Score(Candidate c, List<KeyValuePair<string, string>> readings, double duration)
        {
            double best = double.MinValue;
            bool good = false;
            if (readings.Count == 0) readings = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(c.TrackName, c.ArtistName) };
            foreach (KeyValuePair<string, string> r in readings)
            {
                double ts = Math.Max(TextMatch.Similarity(c.TrackName, r.Key),
                                     TextMatch.Similarity(TextMatch.CleanTitle(c.TrackName), TextMatch.CleanTitle(r.Key)));
                double ars = Math.Max(TextMatch.Similarity(c.ArtistName, r.Value),
                                      TextMatch.Similarity(TextMatch.PrimaryArtist(c.ArtistName), TextMatch.PrimaryArtist(r.Value)));
                bool g = ts >= 0.6 && ars >= 0.5;
                double s = 2.0 * ts + 1.5 * ars + (g ? 0 : -2.0);
                if (s > best) { best = s; good = g; }
            }
            LyricsKind k = c.Kind;
            if (k == LyricsKind.Synced) best += 0.6;
            else if (k == LyricsKind.Plain) best += 0.15;
            else if (k == LyricsKind.Instrumental) best += 0.1;
            if (duration > 0 && c.Duration > 0)
            {
                double d = Math.Abs(duration - c.Duration);
                if (d <= 2) best += 0.4;
                else if (d <= 6) best += 0.2;
                else if (d > 20) best -= 0.5;
            }
            c.Score = best;
            c.GoodMatch = good;
        }
    }

    public class CacheEntry
    {
        public string Kind = "none";   // synced | plain | instrumental | none
        public int Id;
        public string TrackName = "", ArtistName = "";
        public double Offset;          // per-song timing nudge, seconds
        public DateTime Saved = DateTime.UtcNow;
        public string Lyrics = "";

        public LyricsDoc ToDoc()
        {
            LyricsDoc d;
            if (Kind == "synced") d = LyricsDoc.FromSynced(Lyrics);
            else if (Kind == "plain") d = LyricsDoc.FromPlain(Lyrics);
            else { d = new LyricsDoc(); d.Kind = Kind == "instrumental" ? LyricsKind.Instrumental : LyricsKind.None; }
            d.MatchTitle = TrackName;
            d.MatchArtist = ArtistName;
            d.LrclibId = Id;
            return d;
        }

        public static CacheEntry From(Candidate c, double offset)
        {
            CacheEntry e = new CacheEntry();
            e.Offset = offset;
            if (c == null) return e;
            e.Id = c.Id;
            e.TrackName = c.TrackName;
            e.ArtistName = c.ArtistName;
            LyricsKind k = c.Kind;
            e.Kind = k == LyricsKind.Synced ? "synced" : k == LyricsKind.Plain ? "plain" : k == LyricsKind.Instrumental ? "instrumental" : "none";
            e.Lyrics = k == LyricsKind.Synced ? c.Synced : k == LyricsKind.Plain ? c.Plain : "";
            return e;
        }
    }

    // Remembers the chosen lyrics and timing nudge for each song.
    public class LyricsCache
    {
        readonly string dir;

        public LyricsCache(string dir) { this.dir = dir; }

        string PathFor(string key)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < 12; i++) sb.Append(h[i].ToString("x2"));
                return System.IO.Path.Combine(dir, sb.ToString() + ".txt");
            }
        }

        public CacheEntry Load(string key)
        {
            try
            {
                string p = PathFor(key);
                if (!File.Exists(p)) return null;
                string text = File.ReadAllText(p, Encoding.UTF8);
                int sep = text.IndexOf("\n---\n", StringComparison.Ordinal);
                if (sep < 0) return null;
                CacheEntry e = new CacheEntry();
                foreach (string line in text.Substring(0, sep).Split('\n'))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq), v = line.Substring(eq + 1);
                    if (k == "kind") e.Kind = v;
                    else if (k == "id") int.TryParse(v, out e.Id);
                    else if (k == "track") e.TrackName = v;
                    else if (k == "artist") e.ArtistName = v;
                    else if (k == "offset") double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out e.Offset);
                    else if (k == "saved")
                    {
                        long ticks;
                        if (long.TryParse(v, out ticks)) e.Saved = new DateTime(ticks, DateTimeKind.Utc);
                    }
                }
                e.Lyrics = text.Substring(sep + 5);
                return e;
            }
            catch (Exception) { return null; }
        }

        public void Save(string key, CacheEntry e)
        {
            try
            {
                Directory.CreateDirectory(dir);
                StringBuilder sb = new StringBuilder();
                sb.Append("kind=").Append(e.Kind).Append('\n');
                sb.Append("id=").Append(e.Id).Append('\n');
                sb.Append("track=").Append(OneLine(e.TrackName)).Append('\n');
                sb.Append("artist=").Append(OneLine(e.ArtistName)).Append('\n');
                sb.Append("offset=").Append(e.Offset.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
                sb.Append("saved=").Append(e.Saved.Ticks).Append('\n');
                sb.Append("---\n");
                sb.Append((e.Lyrics ?? "").Replace("\r\n", "\n"));
                File.WriteAllText(PathFor(key), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }

        static string OneLine(string s) { return (s ?? "").Replace('\n', ' ').Replace('\r', ' '); }
    }
}
