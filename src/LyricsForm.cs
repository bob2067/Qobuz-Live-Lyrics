using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace QobuzLyrics
{
    public class LyricsForm : Form
    {
        // ---- services ----
        readonly Settings st = new Settings();
        readonly NowPlayingService svc;
        readonly LyricsService lyrics = new LyricsService();
        readonly LyricsCache cache = new LyricsCache(Settings.CacheDir);
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        ContextMenuStrip menu;

        // ---- current song ----
        Snapshot snap = Snapshot.Make(Snapshot.NoPlayer, "");
        string shownKey;
        TrackInfo shownTrack;
        LyricsDoc doc;
        string status = "";            // searching | none | error | ok
        string errorText = "";
        double retryAtMs;
        List<Candidate> ranked;
        CacheEntry entry;
        int gen;
        bool advancePending;
        double trackOffset;
        double nonTrackSinceMs = -1;

        // ---- view ----
        float scale = 1f;
        bool mini, pinned;
        Font fTitle, fArtist, fLyric, fPlain, fSmall, fMsg, fHint, fBtn;
        readonly List<RectangleF> rects = new List<RectangleF>();   // line boxes, y relative to content top
        bool layoutValid, snapScroll;
        float layoutWidth;
        float scrollY, manualScroll, plainScroll;
        double lastWheelMs;
        float[] glow = new float[0];
        int curIndex = -1;
        double lastTickMs, lastPaintMs;
        Point mouse = new Point(-1, -1);
        bool hover;
        readonly List<Btn> buttons = new List<Btn>();
        string toast = "";
        double toastUntilMs;
        RectangleF lyricRegion;

        class Btn { public RectangleF R; public string Id; public string Label; public bool On; }

        static readonly Color BgTop = Color.FromArgb(24, 26, 32);
        static readonly Color BgBottom = Color.FromArgb(12, 13, 16);
        static readonly Color Accent = Color.FromArgb(92, 196, 255);
        static readonly Color Dim = Color.FromArgb(150, 156, 168);
        static readonly Color Faint = Color.FromArgb(105, 110, 122);

        public LyricsForm(bool demo)
        {
            svc = new NowPlayingService(demo);
            svc.FollowOthers = st.GetBool("FollowOthers", false);

            Text = "Qobuz Lyrics";
            BackColor = BgBottom;
            ForeColor = Color.White;
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(260, 120);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            pinned = st.GetBool("TopMost", false);
            mini = st.GetBool("Mini", false);
            double op = st.GetDouble("Opacity", 1.0);
            if (op >= 0.3 && op <= 1.0) Opacity = op;

            BuildMenu();
            timer.Interval = 16;
            timer.Tick += delegate { Tick(); };
        }

        // =================================================================== lifecycle

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { using (Graphics g = CreateGraphics()) scale = Math.Max(1f, g.DpiX / 96f); } catch (Exception) { }
            Native.DarkTitleBar(Handle);
            MakeFonts();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplyMode(false);
            svc.Start();
            lastTickMs = Clock.NowMs();
            timer.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveBounds();
            st.SetBool("Mini", mini);
            st.SetBool("TopMost", pinned);
            st.Save();
            timer.Stop();
            svc.Stop();
            base.OnFormClosing(e);
        }

        void SaveBounds()
        {
            if (WindowState != FormWindowState.Normal) return;
            string p = mini ? "Mini" : "Win";
            st.SetInt(p + "X", Left); st.SetInt(p + "Y", Top);
            st.SetInt(p + "W", Width); st.SetInt(p + "H", Height);
        }

        void ApplyMode(bool saveFirst)
        {
            string p = mini ? "Mini" : "Win";
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int dw = (int)((mini ? 560 : 440) * scale), dh = (int)((mini ? 150 : 620) * scale);
            Rectangle r = new Rectangle(st.GetInt(p + "X", wa.Right - dw - (int)(24 * scale)),
                                        st.GetInt(p + "Y", mini ? wa.Bottom - dh - (int)(24 * scale) : wa.Top + (wa.Height - dh) / 2),
                                        st.GetInt(p + "W", dw), st.GetInt(p + "H", dh));
            bool onScreen = false;
            foreach (Screen s in Screen.AllScreens)
                if (s.WorkingArea.IntersectsWith(new Rectangle(r.X + 40, r.Y + 10, Math.Max(1, r.Width - 80), 30))) onScreen = true;
            if (!onScreen) r = new Rectangle(wa.Right - dw - 24, wa.Top + (wa.Height - dh) / 2, dw, dh);

            FormBorderStyle = mini ? FormBorderStyle.None : FormBorderStyle.Sizable;
            TopMost = mini || pinned;
            Bounds = r;
            layoutValid = false;
            snapScroll = true;
            Invalidate();
        }

        void ToggleMini()
        {
            SaveBounds();
            mini = !mini;
            st.SetBool("Mini", mini);
            ApplyMode(true);
            UpdateMenuChecks();
        }

        void TogglePin()
        {
            pinned = !pinned;
            st.SetBool("TopMost", pinned);
            TopMost = mini || pinned;
            ShowToast(pinned ? "Always on top" : "Not on top");
            UpdateMenuChecks();
        }

        // =================================================================== fonts

        static FontFamily Family(params string[] names)
        {
            foreach (string n in names)
            {
                try { return new FontFamily(n); } catch (Exception) { }
            }
            return FontFamily.GenericSansSerif;
        }

        void MakeFonts()
        {
            double fs = st.GetDouble("FontScale", 1.0);
            if (fs < 0.6 || fs > 2.5) fs = 1.0;
            FontFamily semi = Family("Segoe UI Semibold", "Segoe UI", "DejaVu Sans");
            bool semiOk = semi.Name == "Segoe UI Semibold";
            FontFamily reg = Family("Segoe UI", "DejaVu Sans");
            FontStyle strong = semiOk ? FontStyle.Regular : FontStyle.Bold;
            float s = scale;
            DisposeFonts();
            fLyric = new Font(semi, (float)(25 * s * fs), strong, GraphicsUnit.Pixel);
            fPlain = new Font(reg, (float)(18 * s * fs), FontStyle.Regular, GraphicsUnit.Pixel);
            fTitle = new Font(semi, 17 * s, strong, GraphicsUnit.Pixel);
            fArtist = new Font(reg, 13.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fSmall = new Font(reg, 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fMsg = new Font(semi, 19 * s, strong, GraphicsUnit.Pixel);
            fHint = new Font(reg, 13 * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fBtn = new Font(reg, 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            layoutValid = false;
        }

        void DisposeFonts()
        {
            Font[] all = { fTitle, fArtist, fLyric, fPlain, fSmall, fMsg, fHint, fBtn };
            foreach (Font f in all) if (f != null) f.Dispose();
        }

        void ChangeFontSize(double factor)
        {
            double fs = factor == 0 ? 1.0 : st.GetDouble("FontScale", 1.0) * factor;
            fs = Math.Max(0.6, Math.Min(2.5, fs));
            st.SetDouble("FontScale", fs);
            MakeFonts();
            snapScroll = true;
            Invalidate();
        }

        // =================================================================== song tracking

        void Tick()
        {
            double now = Clock.NowMs();
            float dt = (float)Math.Min(0.1, Math.Max(0.001, (now - lastTickMs) / 1000.0));
            lastTickMs = now;

            Snapshot s = svc.Current;
            if (s != null)
            {
                if (s.State == Snapshot.HasTrack && s.Track != null)
                {
                    nonTrackSinceMs = -1;
                    if (s.Track.Key != shownKey) StartTrack(s.Track);
                }
                else if (shownKey != null)
                {
                    if (nonTrackSinceMs < 0) nonTrackSinceMs = now;
                    else if (now - nonTrackSinceMs > 2000) ClearTrack();
                }
                snap = s;
            }

            if (status == "error" && shownTrack != null && now > retryAtMs) Fetch(shownTrack, false);
            if (hover && !ClientRectangle.Contains(PointToClient(Cursor.Position)) && !menu.Visible)
            {
                hover = false;
                Invalidate();
            }

            bool changed = Animate(now, dt);
            if (changed || now - lastPaintMs > 250) { Invalidate(); }
        }

        void StartTrack(TrackInfo t)
        {
            shownKey = t.Key;
            shownTrack = t;
            gen++;
            ranked = null;
            entry = null;
            trackOffset = 0;
            advancePending = false;
            SetDoc(null);
            status = "searching";

            if (svc.IsDemo) { SetDoc(LyricsDoc.FromSynced(DemoSource.Lrc)); status = "ok"; UpdateMenuChecks(); return; }
            CacheEntry e = cache.Load(t.Key);
            if (e != null && (e.Kind != "none" || (DateTime.UtcNow - e.Saved).TotalDays < 2))
            {
                entry = e;
                trackOffset = e.Offset;
                if (e.Kind == "none") { status = "none"; }
                else { SetDoc(e.ToDoc()); status = "ok"; }
                UpdateMenuChecks();
                return;
            }
            Fetch(t, false);
            UpdateMenuChecks();
        }

        void ClearTrack()
        {
            shownKey = null;
            shownTrack = null;
            gen++;
            ranked = null;
            entry = null;
            SetDoc(null);
            status = "";
            UpdateMenuChecks();
        }

        void Fetch(TrackInfo t, bool advance)
        {
            int myGen = ++gen;
            advancePending = advance;
            if (!advance) status = "searching";
            retryAtMs = double.MaxValue;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Candidate> list = null;
                Exception err = null;
                try { list = lyrics.Find(t); }
                catch (Exception ex) { err = ex; }
                try { BeginInvoke((MethodInvoker)delegate { OnFetched(myGen, list, err); }); }
                catch (Exception) { }
            });
            Invalidate();
        }

        void OnFetched(int myGen, List<Candidate> list, Exception err)
        {
            if (myGen != gen || shownKey == null) return;
            if (err != null)
            {
                if (advancePending) { ShowToast("Couldn't reach the lyrics service"); advancePending = false; return; }
                status = "error";
                errorText = err.Message;
                retryAtMs = Clock.NowMs() + 20000;
                return;
            }
            ranked = list;
            if (advancePending)
            {
                advancePending = false;
                Advance();
                return;
            }
            Candidate pick = list.Count > 0 && list[0].GoodMatch ? list[0] : null;
            entry = CacheEntry.From(pick, trackOffset);
            cache.Save(shownKey, entry);
            if (pick == null) { SetDoc(null); status = "none"; }
            else { SetDoc(pick.ToDoc()); status = "ok"; }
            UpdateMenuChecks();
        }

        void NextMatch()
        {
            if (shownTrack == null) return;
            if (ranked == null) { ShowToast("Looking for other matches\u2026"); Fetch(shownTrack, true); return; }
            Advance();
        }

        void Advance()
        {
            if (ranked == null || ranked.Count == 0) { ShowToast("No other lyrics found \u2014 try Search lyrics\u2026"); return; }
            int curId = doc != null ? doc.LrclibId : (entry != null ? entry.Id : 0);
            int idx = ranked.FindIndex(delegate(Candidate c) { return c.Id == curId; });
            int next = (idx + 1) % ranked.Count;
            if (ranked[next].Id == curId) { ShowToast("No other matches found \u2014 try Search lyrics\u2026"); return; }
            UseCandidate(ranked[next]);
            ShowToast("Match " + (next + 1) + " of " + ranked.Count + ": " + ranked[next].TrackName + " \u2014 " + ranked[next].ArtistName);
        }

        void UseCandidate(Candidate c)
        {
            if (shownKey == null || c == null) return;
            gen++;                 // a manual pick wins over any search still running
            advancePending = false;
            entry = CacheEntry.From(c, trackOffset);
            cache.Save(shownKey, entry);
            SetDoc(c.ToDoc());
            status = "ok";
        }

        void Reload()
        {
            if (shownTrack == null) return;
            entry = null;
            SetDoc(null);
            Fetch(shownTrack, false);
        }

        void SetDoc(LyricsDoc d)
        {
            doc = d;
            int n = d == null ? 0 : (d.Kind == LyricsKind.Synced ? d.Lines.Count : d.PlainLines.Count);
            glow = new float[n];
            curIndex = -1;
            manualScroll = 0;
            plainScroll = 0;
            layoutValid = false;
            snapScroll = true;
            Invalidate();
        }

        double DisplayPos(double now)
        {
            return snap.PositionAt(now) + st.GetDouble("GlobalOffset", 0) + trackOffset;
        }

        void NudgeOffset(double delta, bool global)
        {
            if (global)
            {
                double g = Math.Round(st.GetDouble("GlobalOffset", 0) + delta, 2);
                if (delta == 0) g = 0;
                st.SetDouble("GlobalOffset", g);
                st.Save();
                ShowToast(g == 0 ? "All songs: timing reset" : "All songs: lyrics " + Math.Abs(g).ToString("0.00") + "s " + (g > 0 ? "earlier" : "later"));
                return;
            }
            if (shownKey == null) return;
            trackOffset = delta == 0 ? 0 : Math.Round(trackOffset + delta, 2);
            SaveOffset();
            ShowToast(trackOffset == 0 ? "Timing reset" : "Lyrics " + Math.Abs(trackOffset).ToString("0.00") + "s " + (trackOffset > 0 ? "earlier" : "later"));
        }

        void SaveOffset()
        {
            // Before lyrics are settled the nudge stays in memory and is saved with them.
            if (entry == null || shownKey == null) return;
            entry.Offset = trackOffset;
            cache.Save(shownKey, entry);
        }

        void ShowToast(string text)
        {
            toast = text;
            toastUntilMs = Clock.NowMs() + 2600;
            Invalidate();
        }

        // =================================================================== animation & layout

        bool Animate(double now, float dt)
        {
            if (doc == null || !layoutValid) return snapScroll;
            bool changed = false;
            if (doc.Kind == LyricsKind.Synced && doc.Lines.Count > 0)
            {
                double pos = DisplayPos(now);
                int idx = doc.IndexAt(pos);
                if (idx != curIndex) { curIndex = idx; changed = true; }
                if (now - lastWheelMs > 3500 && manualScroll != 0)
                {
                    manualScroll *= (float)Math.Exp(-dt * 6);
                    if (Math.Abs(manualScroll) < 0.5f) manualScroll = 0;
                    changed = true;
                }
                float target = ScrollTarget();
                if (snapScroll) { scrollY = target; snapScroll = false; changed = true; }
                float d = target - scrollY;
                if (Math.Abs(d) > 0.3f) { scrollY += d * (float)(1 - Math.Exp(-dt * 9)); changed = true; }
                else if (d != 0) { scrollY = target; changed = true; }
                for (int i = 0; i < glow.Length; i++)
                {
                    float gt = i == curIndex ? 1f : 0f;
                    float gd = gt - glow[i];
                    if (Math.Abs(gd) > 0.004f) { glow[i] += gd * (float)(1 - Math.Exp(-dt * 10)); changed = true; }
                    else glow[i] = gt;
                }
            }
            return changed;
        }

        float ScrollTarget()
        {
            if (rects.Count == 0) return 0;
            float anchor = lyricRegion.Height * (mini ? 0.5f : 0.36f);
            int i = Math.Max(0, curIndex);
            RectangleF r = rects[i];
            return r.Y + r.Height / 2 - anchor + manualScroll;
        }

        void DoLayout(Graphics g, float width)
        {
            rects.Clear();
            layoutWidth = width;
            if (doc == null) { layoutValid = true; return; }
            bool synced = doc.Kind == LyricsKind.Synced;
            Font f = synced ? fLyric : fPlain;
            float gap = synced ? f.Size * (mini ? 0.35f : 0.55f) : f.Size * 0.28f;
            float y = 0;
            using (StringFormat sf = MakeFormat())
            {
                int n = synced ? doc.Lines.Count : doc.PlainLines.Count;
                for (int i = 0; i < n; i++)
                {
                    string text = synced ? doc.Lines[i].Text : doc.PlainLines[i];
                    if (synced && text.Length == 0) text = Lrc.BreakMark;
                    float h;
                    if (text.Length == 0) h = f.Size * 0.6f;
                    else h = g.MeasureString(text, f, new SizeF(width, 10000), sf).Height;
                    rects.Add(new RectangleF(0, y, width, h));
                    y += h + gap;
                }
            }
            layoutValid = true;
        }

        StringFormat MakeFormat()
        {
            StringFormat sf = new StringFormat();
            sf.Alignment = mini ? StringAlignment.Center : StringAlignment.Near;
            sf.LineAlignment = StringAlignment.Near;
            sf.Trimming = StringTrimming.None;
            return sf;
        }

        // =================================================================== painting

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            lastPaintMs = Clock.NowMs();
            Graphics g = e.Graphics;
            Rectangle cr = ClientRectangle;
            if (cr.Width < 20 || cr.Height < 20 || fLyric == null) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;

            using (LinearGradientBrush bg = new LinearGradientBrush(cr, BgTop, BgBottom, 90f))
                g.FillRectangle(bg, cr);

            float pad = (mini ? 16 : 22) * scale;
            float headerH = mini ? 0 : 66 * scale;
            float footerH = mini ? 0 : 30 * scale;
            lyricRegion = new RectangleF(pad, headerH, cr.Width - 2 * pad, Math.Max(10, cr.Height - headerH - footerH));

            if (!layoutValid || Math.Abs(layoutWidth - lyricRegion.Width) > 0.5f) { DoLayout(g, lyricRegion.Width); snapScroll = true; }
            if (snapScroll && doc != null && doc.Kind == LyricsKind.Synced)
            {
                curIndex = doc.IndexAt(DisplayPos(Clock.NowMs()));
                scrollY = ScrollTarget();
                for (int i = 0; i < glow.Length; i++) glow[i] = i == curIndex ? 1f : 0f;
                snapScroll = false;
            }

            if (doc != null && doc.Kind == LyricsKind.Synced && rects.Count > 0) DrawSynced(g);
            else if (doc != null && doc.Kind == LyricsKind.Plain && rects.Count > 0) DrawPlain(g);
            else DrawMessage(g);

            DrawEdgeFades(g, cr);
            if (!mini) { DrawHeader(g, cr, pad); DrawFooter(g, cr, pad, footerH); }
            DrawToolbar(g, cr, footerH);
            DrawToast(g, cr, footerH);
        }

        void DrawSynced(Graphics g)
        {
            GraphicsState gs = g.Save();
            g.SetClip(new RectangleF(0, lyricRegion.Y, ClientSize.Width, lyricRegion.Height));
            using (StringFormat sf = MakeFormat())
            {
                for (int i = 0; i < rects.Count; i++)
                {
                    RectangleF r = rects[i];
                    float y = lyricRegion.Y + r.Y - scrollY;
                    if (y + r.Height < lyricRegion.Y - 4 || y > lyricRegion.Bottom + 4) continue;
                    int dist = curIndex < 0 ? i + 1 : Math.Abs(i - curIndex);
                    float baseA;
                    if (mini) baseA = dist <= 1 ? 120 : 55;
                    else if (curIndex >= 0 && i < curIndex) baseA = Math.Max(55, 105 - 12 * (dist - 1));
                    else baseA = Math.Max(60, 150 - 22 * (dist - 1));
                    float gl = i < glow.Length ? glow[i] : 0;
                    int a = (int)Math.Max(0, Math.Min(255, baseA + (255 - baseA) * gl));
                    string text = doc.Lines[i].Text.Length == 0 ? Lrc.BreakMark : doc.Lines[i].Text;
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(a, 255, 255, 255)))
                        g.DrawString(text, fLyric, b, new RectangleF(lyricRegion.X, y, lyricRegion.Width, r.Height + 4), sf);
                }
            }
            g.Restore(gs);
        }

        void DrawPlain(Graphics g)
        {
            float contentH = rects.Count > 0 ? rects[rects.Count - 1].Bottom : 0;
            float maxScroll = Math.Max(0, contentH - lyricRegion.Height + 20 * scale);
            plainScroll = Math.Max(0, Math.Min(plainScroll, maxScroll));
            GraphicsState gs = g.Save();
            g.SetClip(new RectangleF(0, lyricRegion.Y, ClientSize.Width, lyricRegion.Height));
            using (StringFormat sf = MakeFormat())
            using (SolidBrush b = new SolidBrush(Color.FromArgb(215, 255, 255, 255)))
            {
                for (int i = 0; i < rects.Count; i++)
                {
                    RectangleF r = rects[i];
                    float y = lyricRegion.Y + 12 * scale + r.Y - plainScroll;
                    if (y + r.Height < lyricRegion.Y || y > lyricRegion.Bottom) continue;
                    g.DrawString(doc.PlainLines[i], fPlain, b, new RectangleF(lyricRegion.X, y, lyricRegion.Width, r.Height + 4), sf);
                }
            }
            g.Restore(gs);
        }

        void DrawMessage(Graphics g)
        {
            string msg, hint = "";
            if (snap.State == Snapshot.NoPlayer && shownKey == null) { msg = "Open Qobuz and play a song"; hint = "Lyrics will show up here automatically."; }
            else if (shownKey == null) { msg = "Nothing playing in Qobuz"; hint = "Press play and the lyrics will follow along."; }
            else if (status == "searching") { msg = "Looking for lyrics\u2026"; }
            else if (status == "error") { msg = "Couldn't reach the lyrics service"; hint = "Check your internet connection. Retrying in a moment.\n" + errorText; }
            else if (doc != null && doc.Kind == LyricsKind.Instrumental) { msg = "\u266A  Instrumental"; }
            else { msg = "No lyrics found for this song"; hint = mini ? "" : "Right-click \u2192 Search lyrics\u2026 to look it up yourself."; }

            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Near;
                RectangleF area = lyricRegion;
                SizeF ms = g.MeasureString(msg, fMsg, new SizeF(area.Width, 1000), sf);
                SizeF hs = hint.Length > 0 ? g.MeasureString(hint, fHint, new SizeF(area.Width, 1000), sf) : SizeF.Empty;
                float total = ms.Height + (hint.Length > 0 ? 8 * scale + hs.Height : 0);
                float y = area.Y + Math.Max(0, (area.Height - total) / 2 - (mini ? 0 : 20 * scale));
                using (SolidBrush b = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
                    g.DrawString(msg, fMsg, b, new RectangleF(area.X, y, area.Width, ms.Height + 4), sf);
                if (hint.Length > 0)
                    using (SolidBrush b = new SolidBrush(Dim))
                        g.DrawString(hint, fHint, b, new RectangleF(area.X, y + ms.Height + 8 * scale, area.Width, hs.Height + 4), sf);
            }
        }

        Color BgAt(float y, Rectangle cr)
        {
            float t = Math.Max(0, Math.Min(1, y / Math.Max(1, cr.Height)));
            return Color.FromArgb((int)(BgTop.R + (BgBottom.R - BgTop.R) * t),
                                  (int)(BgTop.G + (BgBottom.G - BgTop.G) * t),
                                  (int)(BgTop.B + (BgBottom.B - BgTop.B) * t));
        }

        void DrawEdgeFades(Graphics g, Rectangle cr)
        {
            float fh = Math.Min(lyricRegion.Height / 4, (mini ? 26 : 46) * scale);
            if (fh < 2) return;
            RectangleF top = new RectangleF(0, lyricRegion.Y - 1, cr.Width, fh);
            RectangleF bot = new RectangleF(0, lyricRegion.Bottom - fh + 1, cr.Width, fh);
            Color ct = BgAt(top.Y, cr), cb = BgAt(bot.Bottom, cr);
            using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(top.X, top.Y - 1, top.Width, top.Height + 2), ct, Color.FromArgb(0, ct), 90f))
                g.FillRectangle(b, top);
            using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(bot.X, bot.Y - 1, bot.Width, bot.Height + 2), Color.FromArgb(0, cb), cb, 90f))
                g.FillRectangle(b, bot);
        }

        void DrawHeader(Graphics g, Rectangle cr, float pad)
        {
            using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, 0, cr.Width, (int)lyricRegion.Y + 1), BgTop, BgAt(lyricRegion.Y, cr), 90f))
                g.FillRectangle(b, 0, 0, cr.Width, lyricRegion.Y);
            float right = cr.Width - pad;
            float w = Math.Max(10, right - pad);
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            {
                sf.Trimming = StringTrimming.EllipsisCharacter;
                string title = shownTrack != null ? shownTrack.Title : "Qobuz Lyrics";
                string artist = shownTrack != null ? shownTrack.Artist : (snap.State == Snapshot.NoPlayer ? "Waiting for Qobuz" : "Ready");
                using (SolidBrush b = new SolidBrush(Color.White))
                    g.DrawString(title, fTitle, b, new RectangleF(pad, 14 * scale, w, fTitle.Height + 2), sf);
                using (SolidBrush b = new SolidBrush(Dim))
                    g.DrawString(artist, fArtist, b, new RectangleF(pad, 14 * scale + fTitle.Height + 1 * scale, w, fArtist.Height + 2), sf);
            }
        }

        void DrawFooter(Graphics g, Rectangle cr, float pad, float footerH)
        {
            float y = cr.Height - footerH;
            using (SolidBrush b = new SolidBrush(BgBottom)) g.FillRectangle(b, 0, y, cr.Width, footerH);
            if (hover) return;   // the hover toolbar uses this strip
            string left = "", right = "";
            if (shownKey != null)
            {
                if (doc != null && doc.Kind == LyricsKind.Synced) left = "Synced lyrics";
                else if (doc != null && doc.Kind == LyricsKind.Plain) left = "Lyrics not synced \u00B7 scroll to read";
                else if (doc != null && doc.Kind == LyricsKind.Instrumental) left = "Instrumental";
                if (!snap.Playing && snap.State == Snapshot.HasTrack) left += (left.Length > 0 ? " \u00B7 " : "") + "paused";
                double total = trackOffset + st.GetDouble("GlobalOffset", 0);
                if (Math.Abs(total) >= 0.01) right = "timing " + (total > 0 ? "+" : "\u2212") + Math.Abs(total).ToString("0.00") + "s";
            }
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            {
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.LineAlignment = StringAlignment.Center;
                float ty = y + 1 * scale;
                using (SolidBrush b = new SolidBrush(Faint))
                    g.DrawString(left, fSmall, b, new RectangleF(pad, ty, cr.Width * 0.62f - pad, footerH - 6 * scale), sf);
                sf.Alignment = StringAlignment.Far;
                using (SolidBrush b = new SolidBrush(Faint))
                    g.DrawString(right, fSmall, b, new RectangleF(cr.Width * 0.45f, ty, cr.Width * 0.55f - pad, footerH - 6 * scale), sf);
            }
        }

        void DrawToast(Graphics g, Rectangle cr, float footerH)
        {
            if (Clock.NowMs() >= toastUntilMs) return;
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            {
                sf.Alignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                SizeF sz = g.MeasureString(toast, fSmall);
                float w = Math.Min(cr.Width - 20 * scale, sz.Width + 20 * scale), h = sz.Height + 8 * scale;
                RectangleF r = new RectangleF((cr.Width - w) / 2, cr.Height - footerH - h - (mini ? 8 : 6) * scale, w, h);
                using (GraphicsPath p = Rounded(r, h / 2))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(230, 32, 36, 44))) g.FillPath(b, p);
                using (SolidBrush b = new SolidBrush(Accent))
                    g.DrawString(toast, fSmall, b, new RectangleF(r.X + 6 * scale, r.Y + 4 * scale, r.Width - 12 * scale, sz.Height + 2), sf);
            }
        }

        void DrawToolbar(Graphics g, Rectangle cr, float footerH)
        {
            buttons.Clear();
            if (!hover) return;
            List<string[]> spec = new List<string[]>();
            if (shownKey != null && doc != null && doc.Kind == LyricsKind.Synced)
            {
                spec.Add(new string[] { "earlier", "Earlier" });
                spec.Add(new string[] { "later", "Later" });
            }
            if (shownKey != null && !mini) spec.Add(new string[] { "next", "Other lyrics" });
            spec.Add(new string[] { "pin", "Pin" });
            spec.Add(new string[] { "mini", mini ? "Expand" : "Mini" });

            float h = fBtn.Height + 8 * scale, gap = 5 * scale, x = cr.Width - (mini ? 10 : 14) * scale;
            float y = mini ? 8 * scale : cr.Height - footerH + (footerH - h) / 2 - 1 * scale;
            for (int i = spec.Count - 1; i >= 0; i--)
            {
                float w = g.MeasureString(spec[i][1], fBtn).Width + 16 * scale;
                x -= w;
                Btn b = new Btn();
                b.R = new RectangleF(x, y, w, h);
                b.Id = spec[i][0];
                b.Label = spec[i][1];
                b.On = b.Id == "pin" && (pinned || mini);
                buttons.Insert(0, b);
                x -= gap;
            }
            if (mini)
            {
                RectangleF bar = new RectangleF(buttons[0].R.Left - 6 * scale, y - 5 * scale, cr.Width - buttons[0].R.Left + 6 * scale, h + 10 * scale);
                using (GraphicsPath p = Rounded(bar, 10 * scale))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(215, 20, 22, 27))) g.FillPath(b, p);
            }
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                foreach (Btn b in buttons)
                {
                    bool over = b.R.Contains(mouse);
                    Color fill = b.On ? Color.FromArgb(over ? 120 : 85, Accent) : Color.FromArgb(over ? 70 : 34, 255, 255, 255);
                    using (GraphicsPath p = Rounded(b.R, b.R.Height / 2))
                    using (SolidBrush br = new SolidBrush(fill)) g.FillPath(br, p);
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(over ? 255 : 225, 255, 255, 255)))
                        g.DrawString(b.Label, fBtn, br, b.R, sf);
                }
            }
        }

        static GraphicsPath Rounded(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d < 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // =================================================================== input

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            layoutValid = false;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            mouse = e.Location;
            if (!hover) { hover = true; }
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (ClientRectangle.Contains(PointToClient(Cursor.Position))) return;
            hover = false;
            mouse = new Point(-1, -1);
            Invalidate();
        }

        Btn ButtonAt(Point p)
        {
            foreach (Btn b in buttons) if (b.R.Contains(p)) return b;
            return null;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && mini && ButtonAt(e.Location) == null && e.Clicks == 1)
                Native.DragWindow(Handle);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Right) { UpdateMenuChecks(); menu.Show(this, e.Location); return; }
            Btn b = ButtonAt(e.Location);
            if (b == null) return;
            switch (b.Id)
            {
                case "earlier": NudgeOffset(+0.25, false); break;
                case "later": NudgeOffset(-0.25, false); break;
                case "next": NextMatch(); break;
                case "pin": if (mini) ShowToast("Mini mode always stays on top"); else TogglePin(); break;
                case "mini": ToggleMini(); break;
            }
            Invalidate();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || ButtonAt(e.Location) != null) return;
            if (doc == null || doc.Kind != LyricsKind.Synced || shownKey == null) return;
            for (int i = 0; i < rects.Count; i++)
            {
                float y = lyricRegion.Y + rects[i].Y - scrollY;
                if (e.Y >= y && e.Y <= y + rects[i].Height && lyricRegion.Contains(e.Location))
                {
                    double now = Clock.NowMs();
                    double raw = snap.PositionAt(now) + st.GetDouble("GlobalOffset", 0);
                    trackOffset = Math.Round(doc.Lines[i].Time + 0.15 - raw, 2);
                    manualScroll = 0;
                    SaveOffset();
                    ShowToast("Synced to that line (timing " + (trackOffset >= 0 ? "+" : "\u2212") + Math.Abs(trackOffset).ToString("0.00") + "s)");
                    return;
                }
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            float step = e.Delta / 120f * 56 * scale;
            if (doc != null && doc.Kind == LyricsKind.Plain) plainScroll -= step;
            else if (doc != null && doc.Kind == LyricsKind.Synced)
            {
                manualScroll -= step;
                lastWheelMs = Clock.NowMs();
            }
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.KeyCode)
            {
                case Keys.OemCloseBrackets: NudgeOffset(+0.25, e.Shift); break;
                case Keys.OemOpenBrackets: NudgeOffset(-0.25, e.Shift); break;
                case Keys.Oemplus: case Keys.Add: ChangeFontSize(1.1); break;
                case Keys.OemMinus: case Keys.Subtract: ChangeFontSize(1 / 1.1); break;
                case Keys.D0: case Keys.NumPad0: ChangeFontSize(0); break;
                case Keys.T: if (!mini) TogglePin(); break;
                case Keys.M: ToggleMini(); break;
                case Keys.N: NextMatch(); break;
                case Keys.F5: Reload(); break;
                case Keys.Escape: if (mini) ToggleMini(); break;
                default: return;
            }
            e.Handled = true;
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84;
            base.WndProc(ref m);
            if (m.Msg == WM_NCHITTEST && mini && (int)m.Result == 1)
            {
                Point p = PointToClient(new Point((short)((long)m.LParam & 0xFFFF), (short)(((long)m.LParam >> 16) & 0xFFFF)));
                int edge = (int)(7 * scale);
                bool l = p.X < edge, r = p.X >= ClientSize.Width - edge, t = p.Y < edge, b = p.Y >= ClientSize.Height - edge;
                int hit = 0;
                if (t && l) hit = 13; else if (t && r) hit = 14; else if (b && l) hit = 16; else if (b && r) hit = 17;
                else if (l) hit = 10; else if (r) hit = 11; else if (t) hit = 12; else if (b) hit = 15;
                if (hit != 0) m.Result = (IntPtr)hit;
            }
        }

        // =================================================================== menu

        ToolStripMenuItem miHeader, miTop, miMini, miFollow, miStartup, miNext, miSearch, miReload;

        void BuildMenu()
        {
            DarkRenderer r = new DarkRenderer();
            menu = new ContextMenuStrip();
            menu.Renderer = r;
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = true;

            miHeader = new ToolStripMenuItem("");
            miHeader.Enabled = false;
            menu.Items.Add(miHeader);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem timing = Sub("Lyrics timing", r);
            timing.DropDownItems.Add(Item("Show lyrics earlier\t]", delegate { NudgeOffset(+0.25, false); }));
            timing.DropDownItems.Add(Item("Show lyrics later\t[", delegate { NudgeOffset(-0.25, false); }));
            timing.DropDownItems.Add(Item("Reset this song", delegate { NudgeOffset(0, false); }));
            timing.DropDownItems.Add(new ToolStripSeparator());
            timing.DropDownItems.Add(Item("All songs: earlier\tShift+]", delegate { NudgeOffset(+0.25, true); }));
            timing.DropDownItems.Add(Item("All songs: later\tShift+[", delegate { NudgeOffset(-0.25, true); }));
            timing.DropDownItems.Add(Item("All songs: reset", delegate { NudgeOffset(0, true); }));
            timing.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem tip = new ToolStripMenuItem("Tip: double-click a line as it's sung");
            tip.Enabled = false;
            timing.DropDownItems.Add(tip);
            menu.Items.Add(timing);

            miNext = Item("Try other lyrics\tN", delegate { NextMatch(); });
            miSearch = Item("Search lyrics\u2026", delegate { SearchManually(); });
            miReload = Item("Reload lyrics\tF5", delegate { Reload(); });
            menu.Items.Add(miNext);
            menu.Items.Add(miSearch);
            menu.Items.Add(miReload);
            menu.Items.Add(new ToolStripSeparator());

            miTop = Item("Always on top\tT", delegate { TogglePin(); });
            miMini = Item("Mini mode\tM", delegate { ToggleMini(); });
            menu.Items.Add(miTop);
            menu.Items.Add(miMini);

            ToolStripMenuItem size = Sub("Text size", r);
            size.DropDownItems.Add(Item("Larger\t+", delegate { ChangeFontSize(1.1); }));
            size.DropDownItems.Add(Item("Smaller\t\u2212", delegate { ChangeFontSize(1 / 1.1); }));
            size.DropDownItems.Add(Item("Default\t0", delegate { ChangeFontSize(0); }));
            menu.Items.Add(size);

            ToolStripMenuItem opacity = Sub("Opacity", r);
            foreach (int pct in new int[] { 100, 90, 80, 70, 60 })
            {
                int p = pct;
                opacity.DropDownItems.Add(Item(pct + "%", delegate { Opacity = p / 100.0; st.SetDouble("Opacity", p / 100.0); st.Save(); }));
            }
            menu.Items.Add(opacity);
            menu.Items.Add(new ToolStripSeparator());

            miFollow = Item("Also follow other players (browser, etc.)", delegate
            {
                svc.FollowOthers = !svc.FollowOthers;
                st.SetBool("FollowOthers", svc.FollowOthers);
                st.Save();
                UpdateMenuChecks();
            });
            miStartup = Item("Start with Windows", delegate { Native.SetStartup(!Native.IsStartup()); UpdateMenuChecks(); });
            menu.Items.Add(miFollow);
            menu.Items.Add(miStartup);
            menu.Items.Add(Item("Copy diagnostic info", delegate
            {
                try
                {
                    string extra = "Shown: " + (shownTrack == null ? "(none)" : shownTrack.Title + " / " + shownTrack.Artist)
                        + "  status=" + status + "  lyrics=" + (doc == null ? "none" : doc.Kind + " #" + doc.LrclibId + " '" + doc.MatchTitle + "' / '" + doc.MatchArtist + "'")
                        + "  offset=" + trackOffset + " global=" + st.GetDouble("GlobalOffset", 0) + "\r\n";
                    Clipboard.SetText(NowPlayingService.Redact(svc.Diagnostics() + extra));
                    ShowToast("Diagnostic info copied (user name removed)");
                }
                catch (Exception ex) { ShowToast("Couldn't copy: " + ex.Message); }
            }));
            menu.Items.Add(Item("How it works", delegate { ShowHelp(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("Exit", delegate { Close(); }));
        }

        static ToolStripMenuItem Item(string text, EventHandler onClick)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text);
            int tab = text.IndexOf('\t');
            if (tab >= 0) { mi.Text = text.Substring(0, tab); mi.ShortcutKeyDisplayString = text.Substring(tab + 1); }
            mi.Click += onClick;
            return mi;
        }

        static ToolStripMenuItem Sub(string text, ToolStripRenderer r)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text);
            mi.DropDown.Renderer = r;
            ToolStripDropDownMenu dd = mi.DropDown as ToolStripDropDownMenu;
            if (dd != null) dd.ShowImageMargin = false;
            return mi;
        }

        void UpdateMenuChecks()
        {
            if (menu == null) return;
            string h = shownTrack != null ? shownTrack.Title + " \u2014 " + shownTrack.Artist : "Nothing playing";
            if (h.Length > 60) h = h.Substring(0, 57) + "\u2026";
            miHeader.Text = h;
            miTop.Checked = pinned;
            miTop.Enabled = !mini;
            miMini.Checked = mini;
            miFollow.Checked = svc.FollowOthers;
            miStartup.Checked = Native.IsStartup();
            miNext.Enabled = miSearch.Enabled = miReload.Enabled = shownTrack != null;
        }

        void SearchManually()
        {
            if (shownTrack == null) return;
            using (SearchDialog dlg = new SearchDialog(lyrics, shownTrack))
            {
                dlg.TopMost = TopMost;
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Chosen != null)
                {
                    UseCandidate(dlg.Chosen);
                    ShowToast("Using: " + dlg.Chosen.TrackName + " \u2014 " + dlg.Chosen.ArtistName);
                }
            }
        }

        void ShowHelp()
        {
            MessageBox.Show(this,
                "Qobuz Lyrics follows the song playing in the Qobuz desktop app and shows synced lyrics from LRCLIB (lrclib.net), a free, open lyrics database.\r\n\r\n" +
                "How it knows what's playing: Qobuz puts \"Song - Artist\" in its window title, and saves the playback position about every 10 seconds. " +
                "Between saves the app counts time itself, so after you seek or pause it can take a few seconds to catch up.\r\n\r\n" +
                "Shortcuts\r\n" +
                "  ]  /  [      show lyrics earlier / later (this song)\r\n" +
                "  Shift+] / [   same, for all songs\r\n" +
                "  Double-click a line   sync to that line right now\r\n" +
                "  N    try other lyrics      F5   reload\r\n" +
                "  M    mini mode             T    always on top\r\n" +
                "  + / \u2212 / 0   text size\r\n\r\n" +
                "Right-click anywhere for all options.",
                "How Qobuz Lyrics works", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(235, 237, 240) : Color.FromArgb(125, 130, 140);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Color.FromArgb(32, 34, 40))) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Color.FromArgb(200, 204, 210);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = e.ImageRectangle;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen p = new Pen(Color.FromArgb(92, 196, 255), 2f))
            {
                float x = r.X + 2, y = r.Y + r.Height / 2f, s = Math.Min(r.Width, r.Height) - 4;
                e.Graphics.DrawLines(p, new PointF[] { new PointF(x, y), new PointF(x + s * 0.35f, y + s * 0.32f), new PointF(x + s, y - s * 0.4f) });
            }
        }
    }

    class DarkColors : ProfessionalColorTable
    {
        static readonly Color Bg = Color.FromArgb(32, 34, 40), Hi = Color.FromArgb(50, 54, 63), Line = Color.FromArgb(58, 62, 70);
        public override Color ToolStripDropDownBackground { get { return Bg; } }
        public override Color ImageMarginGradientBegin { get { return Bg; } }
        public override Color ImageMarginGradientMiddle { get { return Bg; } }
        public override Color ImageMarginGradientEnd { get { return Bg; } }
        public override Color MenuBorder { get { return Line; } }
        public override Color MenuItemBorder { get { return Hi; } }
        public override Color MenuItemSelected { get { return Hi; } }
        public override Color MenuItemSelectedGradientBegin { get { return Hi; } }
        public override Color MenuItemSelectedGradientEnd { get { return Hi; } }
        public override Color MenuItemPressedGradientBegin { get { return Hi; } }
        public override Color MenuItemPressedGradientEnd { get { return Hi; } }
        public override Color SeparatorDark { get { return Line; } }
        public override Color SeparatorLight { get { return Bg; } }
        public override Color CheckBackground { get { return Bg; } }
        public override Color CheckSelectedBackground { get { return Hi; } }
        public override Color CheckPressedBackground { get { return Hi; } }
    }

    static class Native
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public static void DarkTitleBar(IntPtr h)
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) DwmSetWindowAttribute(h, 19, ref on, 4);
            }
            catch (Exception) { }
        }

        public static void DragWindow(IntPtr h)
        {
            try { ReleaseCapture(); SendMessage(h, 0xA1, (IntPtr)2, IntPtr.Zero); } catch (Exception) { }
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool IsStartup()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue("QobuzLyrics") != null;
            }
            catch (Exception) { return false; }
        }

        public static void SetStartup(bool on)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue("QobuzLyrics", "\"" + Application.ExecutablePath + "\"");
                    else if (k.GetValue("QobuzLyrics") != null) k.DeleteValue("QobuzLyrics");
                }
            }
            catch (Exception) { }
        }
    }
}
