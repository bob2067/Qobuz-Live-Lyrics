using System;
using System.Collections.Generic;
using System.IO;
using QobuzLyrics;

static class Tests
{
    static int pass, fail;

    static void Check(bool ok, string name, string detail = "")
    {
        if (ok) pass++; else fail++;
        Console.WriteLine((ok ? "  PASS " : "  FAIL ") + name + (ok || detail == "" ? "" : "  -> " + detail));
    }

    static int Main()
    {
        Console.WriteLine("JSON");
        object j = Json.Parse("{\"a\":[1,2.5,-3e2],\"b\":{\"c\":\"x\\u00e9\\n\\\"q\\\"\"},\"t\":true,\"n\":null}");
        Check(Json.Num(Json.Get(j, "b"), "zz", 7) == 7, "missing number -> fallback");
        Check(Json.Str(Json.Get(j, "b"), "c") == "x\u00e9\n\"q\"", "string escapes");
        Check(((List<object>)Json.Get(j, "a")).Count == 3 && (double)((List<object>)Json.Get(j, "a"))[2] == -300, "array + exponent");
        Check(Json.Bool(j, "t") && Json.Get(j, "n") == null, "bool/null");
        bool threw = false;
        try { Json.Parse("{\"a\":[1,2"); } catch (FormatException) { threw = true; }
        Check(threw, "truncated file throws (so a half-written player-0.json is skipped)");

        Console.WriteLine("LRC");
        string lrc = "[ar:Someone]\n[offset:+500]\n[00:12.00][01:30.50]Chorus line\n[00:20.123]<00:20.12>Word <00:21.00>timed\n[00:25.00]\n[00:26.00]\n[00:28.5]Last\n[00:40.00]\n";
        List<LyricLine> L = Lrc.Parse(lrc);
        Check(L.Count == 7, "line count (intro marker + consecutive breaks collapsed)", L.Count.ToString());
        Check(L[0].Text == "" && L[0].Time == 0, "intro marker inserted for late first line");
        Check(Math.Abs(L[1].Time - 11.5) < 1e-6 && L[1].Text == "Chorus line", "offset tag applied", L[1].Time.ToString());
        Check(L[2].Text == "Word timed", "word-level tags stripped", L[2].Text);
        Check(Math.Abs(L[2].Time - 19.623) < 1e-6, "3-digit fraction", L[2].Time.ToString());
        Check(L[3].Text == "" && Math.Abs(L[3].Time - 24.5) < 1e-6, "single break kept");
        Check(L[4].Text == "Last" && L[5].Text == "" && L[6].Text == "Chorus line" && Math.Abs(L[6].Time - 90.0) < 1e-6, "repeated timestamp sorted to end", L[6].Time.ToString());
        Check(Lrc.Parse("[00:01.00]a\n[00:02.00]\n").Count == 1, "trailing break dropped");
        LyricsDoc doc = new LyricsDoc(); doc.Kind = LyricsKind.Synced; doc.Lines = L;
        Check(doc.IndexAt(-1) == -1 && doc.IndexAt(0) == 0 && doc.IndexAt(11.5) == 1 && doc.IndexAt(19.0) == 1 && doc.IndexAt(500) == 6, "IndexAt binary search");
        Check(LyricsDoc.FromSynced("just text\nno tags").Kind == LyricsKind.Plain, "untimed 'synced' text falls back to plain");

        Console.WriteLine("Window title parsing");
        TrackInfo t = QobuzAppSource.ParseTitle("Bohemian Rhapsody - Queen");
        Check(t != null && t.Title == "Bohemian Rhapsody" && t.Artist == "Queen" && t.AltTitle == null, "simple title");
        t = QobuzAppSource.ParseTitle("Song Name - Remastered 2011 - The Band");
        Check(t != null && t.Title == "Song Name - Remastered 2011" && t.Artist == "The Band" && t.AltTitle == "Song Name", "dash inside title keeps alternate reading");
        Check(QobuzAppSource.ParseTitle("Qobuz") == null && QobuzAppSource.ParseTitle("") == null && QobuzAppSource.ParseTitle(null) == null, "idle titles ignored");
        Check(QobuzAppSource.ParseTitle("Jay-Z") == null, "hyphen without spaces is not a separator");
        t = QobuzAppSource.ParseTitle("\u25B6 Song - Artist - Qobuz");
        Check(t != null && t.Title == "Song" && t.Artist == "Artist", "play symbol and ' - Qobuz' suffix stripped");
        t = QobuzAppSource.ParseTitle("#1 Crush - Garbage");
        Check(t != null && t.Title == "#1 Crush", "title starting with a symbol kept");

        Console.WriteLine("Text matching");
        Check(TextMatch.CleanTitle("Song (Remastered 2011)") == "Song", "strip (Remastered)");
        Check(TextMatch.CleanTitle("Song - Remastered 2011") == "Song", "strip - Remastered suffix");
        Check(TextMatch.CleanTitle("Song (feat. X) [Explicit]") == "Song", "strip feat + explicit");
        Check(TextMatch.CleanTitle("(Untitled)") == "(Untitled)", "title that is all brackets kept");
        Check(TextMatch.PrimaryArtist("Daft Punk, Pharrell Williams & Nile Rodgers") == "Daft Punk", "primary artist");
        Check(TextMatch.PrimaryArtist("Simon and Garfunkel") == "Simon and Garfunkel", "'and' bands not split");
        Check(TextMatch.Similarity("Beyoncé", "Beyonce") == 1.0, "diacritics ignored");
        Check(TextMatch.Similarity("The Beatles", "Beatles") == 1.0, "leading 'the' ignored");
        Check(TextMatch.Similarity("Hey Jude", "Yesterday") < 0.3, "different titles low");

        Console.WriteLine("LRCLIB ranking (stubbed HTTP)");
        List<string> requested = new List<string>();
        LyricsService svc = new LyricsService();
        svc.HttpGet = delegate(string url)
        {
            requested.Add(url);
            if (url.Contains("search?track_name=Get%20Lucky&artist_name=Daft%20Punk%2C%20Pharrell"))
                return "[{\"id\":1,\"trackName\":\"Get Lucky (Radio Edit)\",\"artistName\":\"Daft Punk\",\"albumName\":\"x\",\"duration\":248,\"instrumental\":false,\"plainLyrics\":\"a\",\"syncedLyrics\":null}," +
                       "{\"id\":2,\"trackName\":\"Get Lucky\",\"artistName\":\"Daft Punk feat. Pharrell Williams\",\"albumName\":\"RAM\",\"duration\":369,\"instrumental\":false,\"plainLyrics\":\"a\",\"syncedLyrics\":\"[00:01.00]hi\"}," +
                       "{\"id\":3,\"trackName\":\"Lucky\",\"artistName\":\"Someone Else\",\"albumName\":\"y\",\"duration\":200,\"instrumental\":false,\"plainLyrics\":\"a\",\"syncedLyrics\":\"[00:01.00]x\"}," +
                       "{\"id\":4,\"trackName\":\"Get Lucky\",\"artistName\":\"Daft Punk\",\"albumName\":\"z\",\"duration\":369,\"instrumental\":false,\"plainLyrics\":null,\"syncedLyrics\":null}]";
            return "[]";
        };
        TrackInfo gl = new TrackInfo(); gl.Title = "Get Lucky (feat. Pharrell Williams & Nile Rodgers)"; gl.Artist = "Daft Punk, Pharrell Williams";
        List<Candidate> r = svc.Find(gl);
        Check(r.Count == 3, "entries without lyrics dropped", r.Count.ToString());
        Check(r[0].Id == 2 && r[0].GoodMatch, "synced exact match ranked first", r.Count > 0 ? r[0].Id + " " + r[0].Score : "");
        Check(!r[r.Count - 1].GoodMatch && r[r.Count - 1].Id == 3, "wrong artist ranked last and not 'good'");
        Check(requested.Count == 1, "stops searching once a good synced match is found", requested.Count.ToString());
        Check(requested[0].StartsWith("https://lrclib.net/api/search?track_name=Get%20Lucky&artist_name="), "query uses cleaned title, URL-encoded", requested[0]);

        requested.Clear();
        svc.HttpGet = delegate(string url) { requested.Add(url); return url.Contains("/get?") ? null : "[]"; };
        TrackInfo sm = new TrackInfo(); sm.Title = "X - Live - Y"; sm.Artist = "Z"; sm.AltTitle = "X"; sm.AltArtist = "Live - Y"; sm.Album = "Alb"; sm.Duration = 200;
        r = svc.Find(sm);
        Check(r.Count == 0, "nothing found -> empty list");
        Check(requested[0].Contains("/api/get?") && requested[0].Contains("duration=200"), "exact /get used when album+duration known");
        Check(requested.Exists(delegate(string u) { return u.Contains("q=Y%20X") || u.Contains("q=Live"); }), "alternate title reading also searched");

        svc.HttpGet = delegate(string url) { throw new System.Net.WebException("offline"); };
        threw = false;
        try { svc.Find(gl); } catch (System.Net.WebException) { threw = true; }
        Check(threw, "network failure surfaces as an error (app retries)");

        Console.WriteLine("Cache");
        string dir = Path.Combine(Path.GetTempPath(), "ql-cache-test-" + Guid.NewGuid().ToString("N"));
        LyricsCache cache = new LyricsCache(dir);
        Candidate c = new Candidate(); c.Id = 42; c.TrackName = "T\nX"; c.ArtistName = "A"; c.Synced = "[00:01.00]one\n[00:02.00]two";
        cache.Save("key1", CacheEntry.From(c, -0.75));
        CacheEntry ce = cache.Load("key1");
        Check(ce != null && ce.Id == 42 && ce.Kind == "synced" && Math.Abs(ce.Offset + 0.75) < 1e-9 && ce.TrackName == "T X", "round trip");
        Check(ce != null && ce.ToDoc().Lines.Count == 2, "cached lyrics re-parse");
        Check(cache.Load("other") == null, "miss returns null");
        Directory.Delete(dir, true);

        Console.WriteLine("Diagnostics redaction");
        string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string raw = "player-0.json not found at " + Path.Combine(prof, "AppData") + " user=" + Environment.UserName + " pc=" + Environment.MachineName + " crashed";
        string red = NowPlayingService.Redact(raw);
        Check((prof.Length <= 3 || !red.Contains(prof)) && (Environment.MachineName.Length < 3 || red.Contains("<computer>")) && red.EndsWith("crashed"), "profile path and computer name removed", red);
        Check(Environment.UserName.Length < 3 || !System.Text.RegularExpressions.Regex.IsMatch(red, @"\b" + System.Text.RegularExpressions.Regex.Escape(Environment.UserName) + @"\b"), "user name removed", red);

        Console.WriteLine("Position estimator (simulated Qobuz)");
        SimulateEstimator();

        Console.WriteLine();
        Console.WriteLine(pass + " passed, " + fail + " failed");
        return fail == 0 ? 0 : 1;
    }

    // Simulates Qobuz: title changes at track start, position written every ~10 s while playing,
    // no writes while paused. Checks the estimator's error against the true position.
    static void SimulateEstimator()
    {
        RunSim(false);
        RunSim(true);
        TitleCases();
    }

    static void RunSim(bool writesOnPause)
    {
        Console.WriteLine("  [Qobuz " + (writesOnPause ? "saves" : "does not save") + " the position when pausing]");
        PositionEstimator est = new PositionEstimator();
        double t0 = 1700000000000;   // epoch ms
        double truePos = 47.3;       // app starts mid-song
        bool playing = true;
        string title = "Song A - Artist";
        FileSample file = new FileSample(); file.Value = (truePos - 6.0) * 1000; file.Ts = t0 - 6000;  // last write 6 s ago
        double nextWrite = t0 + 4000;
        double maxErr = 0, maxErrAfterSeek = 0;
        string events = "";
        double seekAt = t0 + 70000, pauseAt = t0 + 100000, resumeAt = t0 + 130000, nextTrackAt = t0 + 160000;
        bool staleWritten = false;
        double now = t0;
        int pausedChecks = 0, pausedOk = 0; double maxPausedErr = 0;
        for (int step = 0; step <= 2400; step++)
        {
            now = t0 + step * 100;
            // events
            if (Math.Abs(now - seekAt) < 1) { truePos = 150; events += "seek "; }
            if (Math.Abs(now - pauseAt) < 1) { playing = false; events += "pause "; if (writesOnPause) { file = new FileSample(); file.Value = truePos * 1000; file.Ts = now; } }
            if (Math.Abs(now - resumeAt) < 1) { playing = true; nextWrite = now + 10000; events += "resume "; }
            if (Math.Abs(now - nextTrackAt) < 1)
            {
                title = "Song B - Artist"; truePos = 0; events += "next ";
                // Qobuz writes the old song's position right around the change: must be ignored
                file = new FileSample(); file.Value = 239000; file.Ts = now + 50; staleWritten = true;
                nextWrite = now + 9000;
            }
            if (playing && now >= nextWrite)
            {
                file = new FileSample(); file.Value = truePos * 1000; file.Ts = now;
                nextWrite = now + 10000;
            }

            Snapshot s = est.Update(title, file, now);
            double err = Math.Abs(s.PositionAt(now) - truePos);
            bool inSeekWindow = now >= seekAt && now < seekAt + 10500;
            bool inPauseWindow = now >= pauseAt && now < resumeAt + 10500;   // measured separately below
            if (!inSeekWindow && !inPauseWindow) maxErr = Math.Max(maxErr, err);
            if (now >= seekAt + 10500 && now < seekAt + 20000) maxErrAfterSeek = Math.Max(maxErrAfterSeek, err);
            if (now >= pauseAt + 26000 && now < resumeAt) { pausedChecks++; if (!s.Playing) pausedOk++; maxPausedErr = Math.Max(maxPausedErr, err); }
            if (now >= nextTrackAt && now < nextTrackAt + 2000 && s.PositionAt(now) > 5)
                Check(false, "stale old-song position ignored after track change", s.PositionAt(now).ToString());

            if (playing) truePos += 0.1;
        }
        Check(maxErr < 0.45, "error stays under 0.45 s outside seek/pause catch-up windows", maxErr.ToString("0.000"));
        Check(maxErrAfterSeek < 0.45, "re-syncs within one save interval after a seek", maxErrAfterSeek.ToString("0.000"));
        Check(pausedChecks > 0 && pausedOk == pausedChecks, "pause detected once Qobuz stops saving (" + pausedOk + "/" + pausedChecks + ")");
        Check(maxPausedErr < (writesOnPause ? 0.05 : 10.05), "paused position error " + maxPausedErr.ToString("0.00") + " s");
        Check(staleWritten, "simulation exercised: " + events.Trim());
    }

    static void TitleCases()
    {
        double t0 = 1700000000000;

        // Title changes to "Qobuz" when stopped: should freeze, keep song, resume where it was.
        PositionEstimator e2 = new PositionEstimator();
        double n = t0;
        e2.Update("Track - X", null, n);
        Snapshot a = e2.Update("Track - X", null, n + 5000);
        Snapshot b = e2.Update("Qobuz", null, n + 5000);
        Snapshot c = e2.Update("Qobuz", null, n + 9000);
        Snapshot d = e2.Update("Track - X", null, n + 9000);
        Check(!b.Playing && b.Track != null && Math.Abs(c.PositionAt(n + 9000) - 5) < 0.01, "title 'Qobuz' -> paused, song kept, position frozen");
        Check(d.Playing && Math.Abs(d.PositionAt(n + 10000) - 6) < 0.01, "resumes from frozen position");
        PositionEstimator e3 = new PositionEstimator();
        Check(e3.Update("Qobuz", null, n).State == Snapshot.Idle, "Qobuz open, nothing played yet -> Idle");

        // App opened while Qobuz sits paused on a song (last save 5 minutes ago at 1:23.4).
        PositionEstimator e4 = new PositionEstimator();
        FileSample old = new FileSample(); old.Value = 83400; old.Ts = n - 300000;
        Snapshot p1 = e4.Update("Paused Song - Artist", old, n);
        Snapshot p2 = e4.Update("Paused Song - Artist", old, n + 20000);
        Check(!p1.Playing && Math.Abs(p2.PositionAt(n + 20000) - 83.4) < 0.01, "opened while paused -> waits at saved position");
        FileSample resumed = new FileSample(); resumed.Value = 83400 + 9000; resumed.Ts = n + 30000;   // play pressed at n+21s
        Snapshot p3 = e4.Update("Paused Song - Artist", resumed, n + 30200);
        Check(p3.Playing && Math.Abs(p3.PositionAt(n + 30200) - 92.6) < 0.05, "starts moving at the first new save after play", p3.PositionAt(n + 30200).ToString("0.00"));
    }
}
