using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace QobuzLyrics
{
    public class LyricLine
    {
        public double Time;     // seconds
        public string Text;     // "" means an instrumental break
        public LyricLine(double time, string text) { Time = time; Text = text; }
    }

    public enum LyricsKind { None, Synced, Plain, Instrumental }

    public class LyricsDoc
    {
        public LyricsKind Kind = LyricsKind.None;
        public List<LyricLine> Lines = new List<LyricLine>();   // synced
        public List<string> PlainLines = new List<string>();      // plain
        public string MatchTitle = "";
        public string MatchArtist = "";
        public int LrclibId;

        // Index of the line being sung at time t, or -1 before the first line.
        public int IndexAt(double t)
        {
            int lo = 0, hi = Lines.Count - 1, ans = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (Lines[mid].Time <= t) { ans = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return ans;
        }

        public static LyricsDoc FromSynced(string lrc)
        {
            LyricsDoc d = new LyricsDoc();
            d.Kind = LyricsKind.Synced;
            d.Lines = Lrc.Parse(lrc);
            if (d.Lines.Count == 0)
            {
                d.Kind = LyricsKind.Plain;
                d.PlainLines = Lrc.SplitPlain(lrc);
            }
            return d;
        }

        public static LyricsDoc FromPlain(string text)
        {
            LyricsDoc d = new LyricsDoc();
            d.Kind = LyricsKind.Plain;
            d.PlainLines = Lrc.SplitPlain(text);
            return d;
        }
    }

    public static class Lrc
    {
        static readonly Regex TimeTag = new Regex(@"^\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);
        static readonly Regex OffsetTag = new Regex(@"^\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex WordTag = new Regex(@"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>", RegexOptions.Compiled);

        public const string BreakMark = "\u266A";   // music note shown for instrumental breaks

        public static List<LyricLine> Parse(string lrc)
        {
            List<LyricLine> lines = new List<LyricLine>();
            if (string.IsNullOrEmpty(lrc)) return lines;
            double offset = 0;
            foreach (string raw in lrc.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = raw.Trim();
                Match om = OffsetTag.Match(line);
                if (om.Success)
                {
                    offset = double.Parse(om.Groups[1].Value, CultureInfo.InvariantCulture) / 1000.0;
                    continue;
                }
                List<double> times = new List<double>();
                Match m;
                while ((m = TimeTag.Match(line)).Success)
                {
                    double min = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    double sec = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    double frac = 0;
                    if (m.Groups[3].Success)
                    {
                        string f = m.Groups[3].Value;
                        frac = double.Parse(f, CultureInfo.InvariantCulture) / Math.Pow(10, f.Length);
                    }
                    times.Add(min * 60 + sec + frac);
                    line = line.Substring(m.Length);
                }
                if (times.Count == 0) continue; // metadata like [ar:...] or junk
                string text = WordTag.Replace(line, "").Trim();
                foreach (double t in times) lines.Add(new LyricLine(Math.Max(0, t - offset), text));
            }
            lines.Sort(delegate(LyricLine a, LyricLine b) { return a.Time.CompareTo(b.Time); });

            // Collapse consecutive breaks, drop a trailing break, and add an intro marker
            // so a long intro shows a note instead of a blank screen.
            List<LyricLine> clean = new List<LyricLine>();
            foreach (LyricLine l in lines)
            {
                bool isBreak = l.Text.Length == 0;
                if (isBreak && (clean.Count == 0 || clean[clean.Count - 1].Text.Length == 0)) continue;
                clean.Add(l);
            }
            while (clean.Count > 0 && clean[clean.Count - 1].Text.Length == 0) clean.RemoveAt(clean.Count - 1);
            if (clean.Count > 0 && clean[0].Time > 4.0) clean.Insert(0, new LyricLine(0, ""));
            return clean;
        }

        public static List<string> SplitPlain(string text)
        {
            List<string> outp = new List<string>();
            if (string.IsNullOrEmpty(text)) return outp;
            foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string l = TimeTag.Replace(raw.Trim(), "").Trim();
                outp.Add(l);
            }
            while (outp.Count > 0 && outp[outp.Count - 1].Length == 0) outp.RemoveAt(outp.Count - 1);
            while (outp.Count > 0 && outp[0].Length == 0) outp.RemoveAt(0);
            return outp;
        }
    }

    // Text normalisation used to match a Qobuz title against lyrics database entries.
    public static class TextMatch
    {
        static readonly Regex Brackets = new Regex(@"\s*[\(\[][^\)\]]*[\)\]]", RegexOptions.Compiled);
        static readonly Regex VersionSuffix = new Regex(
            @"\s+-\s+.*\b(remaster(ed)?|live|version|mix|edit|mono|stereo|acoustic|demo|single|radio|instrumental|bonus|deluxe|anniversary|take|session|from)\b.*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex Feat = new Regex(@"\s+(feat\.?|ft\.?|featuring|with)\s+.*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex ArtistSplit = new Regex(@"\s*(,|&|;|/|\bfeat\.?|\bft\.?|\bfeaturing\b|\sx\s)\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex NonWord = new Regex(@"[^\p{L}\p{Nd}]+", RegexOptions.Compiled);

        // "Song (Remastered 2011) - Live" -> "Song"
        public static string CleanTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return "";
            string t = Brackets.Replace(title, "");
            t = VersionSuffix.Replace(t, "");
            t = Feat.Replace(t, "");
            t = t.Trim();
            return t.Length > 0 ? t : title.Trim();
        }

        // "Artist A, Artist B feat. C" -> "Artist A"
        public static string PrimaryArtist(string artist)
        {
            if (string.IsNullOrEmpty(artist)) return "";
            string[] parts = ArtistSplit.Split(artist);
            foreach (string p in parts)
            {
                string q = p.Trim();
                if (q.Length > 0 && !ArtistSplit.IsMatch(" " + q + " ")) return q;
            }
            return artist.Trim();
        }

        public static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string d = s.Normalize(NormalizationForm.FormD);
            StringBuilder sb = new StringBuilder();
            foreach (char c in d)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            string t = sb.ToString().ToLowerInvariant().Replace("&", " and ");
            t = NonWord.Replace(t, " ").Trim();
            if (t.StartsWith("the ")) t = t.Substring(4);
            return t;
        }

        // 0..1 similarity between two names.
        public static double Similarity(string a, string b)
        {
            string x = Norm(a), y = Norm(b);
            if (x.Length == 0 || y.Length == 0) return 0;
            if (x == y) return 1.0;
            string xs = x.Replace(" ", ""), ys = y.Replace(" ", "");
            if (xs == ys) return 0.97;
            if (x.Contains(y) || y.Contains(x))
            {
                double ratio = (double)Math.Min(x.Length, y.Length) / Math.Max(x.Length, y.Length);
                return 0.6 + 0.3 * ratio;
            }
            HashSet<string> tx = new HashSet<string>(x.Split(' '));
            HashSet<string> ty = new HashSet<string>(y.Split(' '));
            int inter = 0;
            foreach (string w in tx) if (ty.Contains(w)) inter++;
            int union = tx.Count + ty.Count - inter;
            return union == 0 ? 0 : 0.85 * inter / union;
        }
    }
}
