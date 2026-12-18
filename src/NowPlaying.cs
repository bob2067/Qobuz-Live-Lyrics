using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QobuzLyrics
{
    public class TrackInfo
    {
        public string Title = "";
        public string Artist = "";
        public string Album = "";
        public double Duration;          // seconds, 0 = unknown
        public string AltTitle;          // second way to read an ambiguous window title
        public string AltArtist;

        public string Key { get { return (Title + "\u0001" + Artist).ToLowerInvariant(); } }
    }

    public class Snapshot
    {
        public const int NoPlayer = 0, Idle = 1, HasTrack = 2;
        public int State;
        public TrackInfo Track;
        public bool Playing;
        public double Position;    // seconds, measured at StampMs
        public double StampMs;
        public bool Timed;         // position came from real player data (not only our own clock)
        public string Source = "";

        public double PositionAt(double nowMs)
        {
            return Playing ? Position + (nowMs - StampMs) / 1000.0 : Position;
        }

        public static Snapshot Make(int state, string source)
        {
            Snapshot s = new Snapshot();
            s.State = state;
            s.Source = source;
            s.StampMs = Clock.NowMs();
            return s;
        }
    }

    public static class Clock
    {
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public static double NowMs() { return (DateTime.UtcNow - Epoch).TotalMilliseconds; }
    }

    // ---------------------------------------------------------------------------------
    // Qobuz desktop app: window title ("Track - Artist") + %APPDATA%\Qobuz\player-0.json
    // ---------------------------------------------------------------------------------
    public class FileSample
    {
        public double Value;   // ms into the track
        public double Ts;      // epoch ms when Qobuz wrote it
    }

    public class QobuzAppSource
    {
        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);

        readonly PositionEstimator estimator = new PositionEstimator();
        DateTime lastFileWrite = DateTime.MinValue;
        FileSample lastSample;
        public string LastFileInfo = "(not read yet)";
        public List<string> LastTitles = new List<string>();
        public int LastPidCount;

        public static string PlayerFilePath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                    Path.Combine("Qobuz", "player-0.json"));
            }
        }

        public Snapshot Read()
        {
            HashSet<uint> pids = new HashSet<uint>();
            foreach (Process p in Process.GetProcessesByName("Qobuz"))
            {
                pids.Add((uint)p.Id);
                p.Dispose();
            }
            LastPidCount = pids.Count;
            if (pids.Count == 0)
            {
                estimator.Reset();
                LastTitles = new List<string>();
                return Snapshot.Make(Snapshot.NoPlayer, "Qobuz app");
            }

            List<string> titles = WindowTitles(pids);
            LastTitles = titles;
            string chosen = null;
            foreach (string t in titles)
                if (ParseTitle(t) != null) { chosen = t; break; }

            return estimator.Update(chosen, ReadPlayerFile(), Clock.NowMs());
        }

        List<string> WindowTitles(HashSet<uint> pids)
        {
            List<string> visible = new List<string>();
            List<string> hidden = new List<string>();
            EnumWindowsProc cb = delegate(IntPtr h, IntPtr l)
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (!pids.Contains(pid)) return true;
                int len = GetWindowTextLength(h);
                if (len <= 0) return true;
                StringBuilder sb = new StringBuilder(len + 2);
                GetWindowText(h, sb, sb.Capacity);
                string t = sb.ToString();
                if (t.Length == 0) return true;
                if (IsWindowVisible(h)) visible.Add(t); else hidden.Add(t);
                return true;
            };
            EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            visible.AddRange(hidden);
            return visible;
        }

        // Qobuz shows "Track - Artist" while a song is loaded and "Qobuz" otherwise.
        public static TrackInfo ParseTitle(string raw)
        {
            if (raw == null) return null;
            string t = raw.Trim();
            // Defensive: strip a leading play symbol and a trailing " - Qobuz" if a future version adds them.
            while (t.Length > 0 && "\u25B6\u25BA\u25B7\u23F5\u23F8\u266A\u266B\u2022".IndexOf(t[0]) >= 0) t = t.Substring(1).TrimStart();
            if (t.EndsWith(" - Qobuz", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - 8).TrimEnd();
            if (t.Length == 0 || string.Equals(t, "Qobuz", StringComparison.OrdinalIgnoreCase)) return null;

            int last = t.LastIndexOf(" - ", StringComparison.Ordinal);
            if (last <= 0) return null;
            TrackInfo info = new TrackInfo();
            info.Title = t.Substring(0, last).Trim();
            info.Artist = t.Substring(last + 3).Trim();
            if (info.Title.Length == 0 || info.Artist.Length == 0) return null;

            int first = t.IndexOf(" - ", StringComparison.Ordinal);
            if (first != last)
            {
                info.AltTitle = t.Substring(0, first).Trim();
                info.AltArtist = t.Substring(first + 3).Trim();
            }
            return info;
        }

        FileSample ReadPlayerFile()
        {
            try
            {
                string path = PlayerFilePath;
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists) { LastFileInfo = "player-0.json not found at " + path; return null; }
                if (fi.LastWriteTimeUtc == lastFileWrite && lastSample != null) return lastSample;
                if (fi.Length > 50L * 1024 * 1024) { LastFileInfo = "player-0.json too large"; return null; }

                string text;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                    text = sr.ReadToEnd();

                object root = Json.Parse(text);   // throws on a half-written file; we simply retry next poll
                object pos = Json.Get(root, "player", "data", "position");
                double value = Json.Num(pos, "value", double.NaN);
                double ts = Json.Num(pos, "timestamp", double.NaN);
                lastFileWrite = fi.LastWriteTimeUtc;

                Dictionary<string, object> rd = root as Dictionary<string, object>;
                object pdata = Json.Get(root, "player", "data");
                Dictionary<string, object> pd = pdata as Dictionary<string, object>;
                LastFileInfo = "player-0.json keys: " + (rd != null ? string.Join(",", new List<string>(rd.Keys).ToArray()) : "?")
                    + "; player.data keys: " + (pd != null ? string.Join(",", new List<string>(pd.Keys).ToArray()) : "?")
                    + "; position.value=" + value + " timestamp=" + ts;

                if (double.IsNaN(value) || double.IsNaN(ts)) { lastSample = null; return null; }
                FileSample s = new FileSample();
                s.Value = value;
                s.Ts = ts;
                lastSample = s;
                return s;
            }
            catch (Exception ex)
            {
                LastFileInfo = "player-0.json read error: " + ex.Message;
                return lastSample;
            }
        }
    }

    // Turns "title changed" events plus Qobuz's occasional position writes (~every 10 s)
    // into a smooth playback clock.
    public class PositionEstimator
    {
        string key;
        TrackInfo track;
        double anchorPos, anchorMs;
        bool playing, pausedByTitle, sawFile, haveVal, first = true;
        double trackStartMs, lastTs = double.NaN, lastVal = double.NaN, lastFileSeenMs;

        public void Reset()
        {
            key = null; track = null; playing = false; pausedByTitle = false;
            sawFile = false; haveVal = false; first = true;
            lastTs = double.NaN; lastVal = double.NaN;
        }

        double PosAt(double now) { return playing ? anchorPos + (now - anchorMs) / 1000.0 : anchorPos; }

        public Snapshot Update(string windowTitle, FileSample f, double now)
        {
            TrackInfo parsed = QobuzAppSource.ParseTitle(windowTitle);
            if (parsed == null)
            {
                if (track == null) return Snapshot.Make(Snapshot.Idle, "Qobuz app");
                // Title went back to "Qobuz": treat as paused, keep the song on screen.
                if (playing) { anchorPos = PosAt(now); anchorMs = now; playing = false; }
                pausedByTitle = true;
                return Make(now);
            }

            if (parsed.Key != key)
            {
                key = parsed.Key;
                track = parsed;
                trackStartMs = now;
                playing = true;
                pausedByTitle = false;
                anchorPos = 0;
                anchorMs = now;
                sawFile = false;
                haveVal = false;
                lastVal = double.NaN;
                if (f != null)
                {
                    double age = now - f.Ts;
                    if (first && age < 30000 && age > -5000)
                    {
                        // We started up mid-song: the saved position is the best we have.
                        anchorPos = (f.Value + Math.Max(0, age)) / 1000.0;
                        sawFile = true;
                        haveVal = true;
                        lastVal = f.Value;
                        lastFileSeenMs = now;
                    }
                    else if (first && age >= 30000 && f.Value >= 0 && f.Value < 4 * 3600 * 1000)
                    {
                        // Qobuz hasn't saved for a while: it is paused at the saved position.
                        anchorPos = f.Value / 1000.0;
                        playing = false;
                        sawFile = true;
                        haveVal = true;
                        lastVal = f.Value;
                        lastFileSeenMs = now;
                    }
                    lastTs = f.Ts;
                }
                first = false;
                return Make(now);
            }

            if (pausedByTitle)
            {
                pausedByTitle = false;
                if (!playing) { playing = true; anchorMs = now; }
            }

            if (f != null && f.Ts != lastTs)
            {
                double prevTs = lastTs;
                lastTs = f.Ts;
                double sinceStart = (f.Ts - trackStartMs) / 1000.0;
                bool afterChange = f.Ts >= trackStartMs - 250;
                // Right after a track change Qobuz can still write the old song's position; ignore that.
                bool plausible = afterChange && (sawFile || f.Value / 1000.0 <= sinceStart + 4 || sinceStart > 2.5);
                if (plausible)
                {
                    bool frozen = haveVal && Math.Abs(f.Value - lastVal) < 1 && !double.IsNaN(prevTs) && f.Ts - prevTs > 1500;
                    lastVal = f.Value;
                    haveVal = true;
                    sawFile = true;
                    lastFileSeenMs = now;
                    if (frozen)
                    {
                        playing = false;
                        anchorPos = f.Value / 1000.0;
                        anchorMs = now;
                    }
                    else
                    {
                        double est = (f.Value + Math.Max(0, now - f.Ts)) / 1000.0;
                        if (!playing) { playing = true; anchorPos = est; anchorMs = now; }
                        else if (Math.Abs(est - PosAt(now)) > 0.4) { anchorPos = est; anchorMs = now; }
                    }
                }
            }

            // Qobuz stops saving the position while paused: no write for 25 s means paused.
            // The last saved value is the best guess for where it stopped.
            if (playing && sawFile && now - lastFileSeenMs > 25000 && now - trackStartMs > 25000)
            {
                anchorPos = haveVal ? lastVal / 1000.0 : PosAt(now);
                anchorMs = now;
                playing = false;
            }
            return Make(now);
        }

        Snapshot Make(double now)
        {
            Snapshot s = Snapshot.Make(Snapshot.HasTrack, "Qobuz app");
            s.Track = track;
            s.Playing = playing;
            s.Position = PosAt(now);
            s.StampMs = now;
            s.Timed = sawFile;
            return s;
        }
    }

    // ---------------------------------------------------------------------------------
    // Windows media session (SMTC), read through reflection so the app needs no SDK.
    // Used when Qobuz reports there (if a future version restores it) and, optionally,
    // for other players such as the Qobuz web player in a browser.
    // ---------------------------------------------------------------------------------
    public class SmtcSource
    {
        const string Ns = "Windows.Media.Control.";
        const string Asm = ", Windows.Media.Control, ContentType=WindowsRuntime";
        Type tMgr, tSess, tProps, tInfo, tTimeline;
        MethodInfo asTask;
        object manager;
        bool unavailable;
        DateTime retryAt = DateTime.MinValue;
        public string LastInfo = "(not checked)";

        bool Init()
        {
            if (unavailable) return false;
            if (manager != null) return true;
            if (DateTime.UtcNow < retryAt) return false;
            try
            {
                if (Environment.OSVersion.Platform != PlatformID.Win32NT) { unavailable = true; LastInfo = "not Windows"; return false; }
                tMgr = Type.GetType(Ns + "GlobalSystemMediaTransportControlsSessionManager" + Asm);
                tSess = Type.GetType(Ns + "GlobalSystemMediaTransportControlsSession" + Asm);
                tProps = Type.GetType(Ns + "GlobalSystemMediaTransportControlsSessionMediaProperties" + Asm);
                tInfo = Type.GetType(Ns + "GlobalSystemMediaTransportControlsSessionPlaybackInfo" + Asm);
                tTimeline = Type.GetType(Ns + "GlobalSystemMediaTransportControlsSessionTimelineProperties" + Asm);
                if (tMgr == null || tSess == null || tProps == null) { unavailable = true; LastInfo = "media session API not found"; return false; }

                Type ext = Type.GetType("System.WindowsRuntimeSystemExtensions, System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
                if (ext == null) { unavailable = true; LastInfo = "WindowsRuntime extensions not found"; return false; }
                foreach (MethodInfo m in ext.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.Name != "AsTask" || !m.IsGenericMethodDefinition) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType.Name == "IAsyncOperation`1") { asTask = m; break; }
                }
                if (asTask == null) { unavailable = true; LastInfo = "AsTask not found"; return false; }

                manager = Await(tMgr.GetMethod("RequestAsync").Invoke(null, null), tMgr);
                LastInfo = manager != null ? "ok" : "manager null";
                return manager != null;
            }
            catch (Exception ex)
            {
                LastInfo = "init error: " + Unwrap(ex).Message;
                manager = null;
                retryAt = DateTime.UtcNow.AddSeconds(30);
                return false;
            }
        }

        static Exception Unwrap(Exception ex)
        {
            while ((ex is TargetInvocationException || ex is AggregateException) && ex.InnerException != null) ex = ex.InnerException;
            return ex;
        }

        object Await(object op, Type resultType)
        {
            Task task = (Task)asTask.MakeGenericMethod(resultType).Invoke(null, new object[] { op });
            if (!task.Wait(3000)) throw new TimeoutException("media session timed out");
            return task.GetType().GetProperty("Result").GetValue(task, null);
        }

        static object Prop(Type t, object o, string name)
        {
            PropertyInfo p = t.GetProperty(name);
            if (p == null) p = o.GetType().GetProperty(name);
            return p == null ? null : p.GetValue(o, null);
        }

        static object Call(Type t, object o, string name)
        {
            MethodInfo m = t.GetMethod(name, Type.EmptyTypes);
            if (m == null) m = o.GetType().GetMethod(name, Type.EmptyTypes);
            return m == null ? null : m.Invoke(o, null);
        }

        // Returns the Qobuz session if there is one; when followOthers is set and Qobuz
        // has none, returns the session that is currently playing.
        public Snapshot Read(bool followOthers, out Snapshot other)
        {
            other = null;
            if (!Init()) return null;
            try
            {
                IEnumerable sessions = Call(tMgr, manager, "GetSessions") as IEnumerable;
                if (sessions == null) return null;
                object qobuz = null, playingOther = null;
                List<string> ids = new List<string>();
                foreach (object s in sessions)
                {
                    string id = (Prop(tSess, s, "SourceAppUserModelId") as string) ?? "";
                    ids.Add(id);
                    if (id.IndexOf("qobuz", StringComparison.OrdinalIgnoreCase) >= 0) { if (qobuz == null) qobuz = s; continue; }
                    if (followOthers && playingOther == null && StatusOf(s) == 4) playingOther = s;
                }
                LastInfo = "sessions: " + (ids.Count == 0 ? "(none)" : string.Join(" | ", ids.ToArray()));
                Snapshot q = qobuz != null ? ToSnapshot(qobuz, "Qobuz (media session)") : null;
                if (playingOther != null) other = ToSnapshot(playingOther, "Media session");
                return q;
            }
            catch (Exception ex)
            {
                LastInfo = "read error: " + Unwrap(ex).Message;
                manager = null;
                retryAt = DateTime.UtcNow.AddSeconds(5);
                return null;
            }
        }

        int StatusOf(object s)
        {
            object info = Call(tSess, s, "GetPlaybackInfo");
            if (info == null) return 0;
            object st = Prop(tInfo ?? info.GetType(), info, "PlaybackStatus");
            return st == null ? 0 : Convert.ToInt32(st);   // 4 = playing, 5 = paused
        }

        Snapshot ToSnapshot(object s, string source)
        {
            int status = StatusOf(s);
            object props = Await(Call(tSess, s, "TryGetMediaPropertiesAsync"), tProps);
            string title = props == null ? "" : ((Prop(tProps, props, "Title") as string) ?? "").Trim();
            if (title.Length == 0) return Snapshot.Make(Snapshot.Idle, source);

            TrackInfo t = new TrackInfo();
            t.Title = title;
            t.Artist = ((Prop(tProps, props, "Artist") as string) ?? "").Trim();
            t.Album = ((Prop(tProps, props, "AlbumTitle") as string) ?? "").Trim();

            Snapshot snap = Snapshot.Make(Snapshot.HasTrack, source);
            snap.Track = t;
            snap.Playing = status == 4;
            object tl = Call(tSess, s, "GetTimelineProperties");
            if (tl != null)
            {
                Type tt = tTimeline ?? tl.GetType();
                TimeSpan start = (TimeSpan)Prop(tt, tl, "StartTime");
                TimeSpan end = (TimeSpan)Prop(tt, tl, "EndTime");
                TimeSpan pos = (TimeSpan)Prop(tt, tl, "Position");
                DateTimeOffset updated = (DateTimeOffset)Prop(tt, tl, "LastUpdatedTime");
                if (end > start)
                {
                    t.Duration = (end - start).TotalSeconds;
                    double p = (pos - start).TotalSeconds;
                    if (snap.Playing && updated.Year > 2000)
                        p += Math.Max(0, (DateTimeOffset.UtcNow - updated).TotalSeconds);
                    snap.Position = Math.Max(0, Math.Min(p, t.Duration));
                    snap.Timed = true;
                }
            }
            return snap;
        }
    }

    // Fake player for --demo (UI testing without Qobuz).
    public class DemoSource
    {
        // Original placeholder lyrics, used only by --demo.
        public const string Lrc =
            "[00:05.00]Streetlights hum a quiet tune\n[00:09.20]Painting silver on the avenue\n" +
            "[00:13.40]Every window holds a little moon\n[00:17.60]And I keep walking back to you\n[00:22.00]\n" +
            "[00:25.00]Turn the radio a little higher\n[00:29.20]Let the static sing along\n" +
            "[00:33.40]We were sparks before the fire\n[00:37.60]We were humming half a song\n" +
            "[00:42.00]Hold on, hold on\n[00:46.00]The night is young and so are we\n" +
            "[00:50.50]Hold on, hold on\n[00:54.50]Till the morning sets us free\n";
        readonly double startMs = Clock.NowMs();
        public Snapshot Read()
        {
            Snapshot s = Snapshot.Make(Snapshot.HasTrack, "Demo");
            TrackInfo t = new TrackInfo();
            t.Title = "Demo Song (Remastered 2024)";
            t.Artist = "The Placeholders";
            t.Duration = 60;
            s.Track = t;
            s.Playing = true;
            s.Timed = true;
            s.Position = ((Clock.NowMs() - startMs) / 1000.0 + 3.5) % 60;
            return s;
        }
    }

    public class NowPlayingService
    {
        readonly SmtcSource smtc = new SmtcSource();
        readonly QobuzAppSource app = new QobuzAppSource();
        readonly DemoSource demo;
        Thread thread;
        volatile bool stop;
        volatile Snapshot current = Snapshot.Make(Snapshot.NoPlayer, "");
        public volatile bool FollowOthers;

        public NowPlayingService(bool demoMode)
        {
            if (demoMode) demo = new DemoSource();
        }

        public Snapshot Current { get { return current; } }
        public bool IsDemo { get { return demo != null; } }

        public void Start()
        {
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Name = "NowPlaying";
            thread.Start();
        }

        public void Stop() { stop = true; }

        void Loop()
        {
            while (!stop)
            {
                try { current = Poll(); }
                catch (Exception) { }
                Thread.Sleep(400);
            }
        }

        Snapshot Poll()
        {
            if (demo != null) return demo.Read();
            Snapshot other = null, q = null;
            try { q = smtc.Read(FollowOthers, out other); } catch (Exception) { }
            if (q != null && q.State == Snapshot.HasTrack) return q;

            Snapshot a = null;
            try { a = app.Read(); }
            catch (Exception ex) { app.LastFileInfo = "window read error: " + ex.Message; }
            if (a != null && a.State == Snapshot.HasTrack) return a;
            if (other != null && other.State == Snapshot.HasTrack) return other;
            if (q != null && (a == null || q.State > a.State)) return q;
            return a ?? Snapshot.Make(Snapshot.NoPlayer, "");
        }

        // Removes the Windows user name, profile path and computer name so diagnostics are safe to post publicly.
        public static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            try
            {
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(profile) && profile.Length > 3)
                    text = System.Text.RegularExpressions.Regex.Replace(text, System.Text.RegularExpressions.Regex.Escape(profile), "%USERPROFILE%",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                string[] names = { Environment.UserName, Environment.MachineName };
                string[] marks = { "<user>", "<computer>" };
                for (int i = 0; i < names.Length; i++)
                {
                    if (string.IsNullOrEmpty(names[i]) || names[i].Length < 3) continue;
                    text = System.Text.RegularExpressions.Regex.Replace(text, @"(?<![\p{L}\p{Nd}])" + System.Text.RegularExpressions.Regex.Escape(names[i]) + @"(?![\p{L}\p{Nd}])",
                        marks[i], System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                }
            }
            catch (Exception) { }
            return text;
        }

        public string Diagnostics()
        {
            StringBuilder sb = new StringBuilder();
            Snapshot s = current;
            sb.AppendLine("Qobuz Lyrics " + Assembly.GetExecutingAssembly().GetName().Version);
            sb.AppendLine("Windows: " + Environment.OSVersion + "  .NET: " + Environment.Version);
            sb.AppendLine("State: " + s.State + "  source: " + s.Source + "  playing: " + s.Playing
                + "  pos: " + s.PositionAt(Clock.NowMs()).ToString("0.0") + "s  timed: " + s.Timed);
            if (s.Track != null) sb.AppendLine("Track: '" + s.Track.Title + "' by '" + s.Track.Artist + "' album '" + s.Track.Album + "' dur " + s.Track.Duration);
            sb.AppendLine("Qobuz processes: " + app.LastPidCount);
            sb.AppendLine("Qobuz window titles: " + (app.LastTitles.Count == 0 ? "(none)" : "\"" + string.Join("\" | \"", app.LastTitles.ToArray()) + "\""));
            sb.AppendLine(app.LastFileInfo);
            sb.AppendLine("Media session: " + smtc.LastInfo);
            sb.AppendLine("Follow other players: " + FollowOthers);
            return sb.ToString();
        }
    }
}
