using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace QobuzLyrics
{
    // Lets the user search LRCLIB and pick the right lyrics by hand.
    public class SearchDialog : Form
    {
        readonly LyricsService service;
        readonly TrackInfo track;
        readonly TextBox query = new TextBox();
        readonly Button go = new Button();
        readonly ListBox results = new ListBox();
        readonly Label info = new Label();
        readonly Button ok = new Button();
        readonly Button cancel = new Button();
        List<Candidate> found = new List<Candidate>();
        int searchGen;
        public Candidate Chosen;

        public SearchDialog(LyricsService service, TrackInfo track)
        {
            this.service = service;
            this.track = track;
            Text = "Search lyrics";
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.Font;
            Font = SystemFonts.MessageBoxFont;
            ClientSize = new Size(620, 400);
            MinimumSize = new Size(420, 300);
            Padding = new Padding(12);

            TableLayoutPanel grid = new TableLayoutPanel();
            grid.Dock = DockStyle.Fill;
            grid.ColumnCount = 2;
            grid.RowCount = 4;
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            query.Dock = DockStyle.Fill;
            query.Text = TextMatch.PrimaryArtist(track.Artist) + " " + TextMatch.CleanTitle(track.Title);
            go.Text = "Search";
            go.AutoSize = true;
            go.Click += delegate { RunSearch(); };
            results.Dock = DockStyle.Fill;
            results.IntegralHeight = false;
            results.HorizontalScrollbar = true;
            results.DoubleClick += delegate { Accept(); };
            results.SelectedIndexChanged += delegate { ok.Enabled = results.SelectedIndex >= 0 && results.SelectedIndex < found.Count; };
            info.AutoSize = true;
            info.ForeColor = SystemColors.GrayText;
            info.Text = "Type an artist and song title, then press Enter.";
            info.Margin = new Padding(3, 6, 3, 6);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Dock = DockStyle.Fill;
            buttons.AutoSize = true;
            ok.Text = "Use these lyrics";
            ok.AutoSize = true;
            ok.Enabled = false;
            ok.Click += delegate { Accept(); };
            cancel.Text = "Cancel";
            cancel.AutoSize = true;
            cancel.DialogResult = DialogResult.Cancel;
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);

            grid.Controls.Add(query, 0, 0);
            grid.Controls.Add(go, 1, 0);
            grid.Controls.Add(results, 0, 1);
            grid.SetColumnSpan(results, 2);
            grid.Controls.Add(info, 0, 2);
            grid.SetColumnSpan(info, 2);
            grid.Controls.Add(buttons, 0, 3);
            grid.SetColumnSpan(buttons, 2);
            Controls.Add(grid);

            AcceptButton = go;
            CancelButton = cancel;
            Shown += delegate { RunSearch(); };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            float k = 1f;
            try { using (Graphics g = CreateGraphics()) k = Math.Max(1f, g.DpiX / 96f); } catch (Exception) { }
            ClientSize = new Size((int)(620 * k), (int)(400 * k));
            MinimumSize = new Size((int)(420 * k), (int)(300 * k));
            // Centre on the lyrics window, but keep the whole dialog on that screen.
            Rectangle wa = Owner != null ? Screen.FromControl(Owner).WorkingArea : Screen.PrimaryScreen.WorkingArea;
            int x = Owner != null ? Owner.Left + (Owner.Width - Width) / 2 : wa.Left + (wa.Width - Width) / 2;
            int y = Owner != null ? Owner.Top + (Owner.Height - Height) / 2 : wa.Top + (wa.Height - Height) / 2;
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - Width));
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - Height));
            Location = new Point(x, y);
        }

        void RunSearch()
        {
            string q = query.Text.Trim();
            if (q.Length == 0) return;
            int myGen = ++searchGen;
            info.Text = "Searching\u2026";
            results.Items.Clear();
            found = new List<Candidate>();
            ok.Enabled = false;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Candidate> list = null;
                string error = null;
                try { list = service.Search(q, track); }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (myGen != searchGen || IsDisposed) return;
                        if (error != null) { info.Text = "Search failed: " + error; return; }
                        found = list;
                        foreach (Candidate c in list) results.Items.Add(c.Describe());
                        info.Text = list.Count == 0 ? "No results. Try fewer words, or just the song title."
                                                    : list.Count + " result" + (list.Count == 1 ? "" : "s") + ". Synced lyrics follow the song; plain text doesn't.";
                        if (list.Count > 0) results.SelectedIndex = 0;
                    });
                }
                catch (Exception) { }
            });
        }

        void Accept()
        {
            int i = results.SelectedIndex;
            if (i < 0 || i >= found.Count) return;
            Chosen = found[i];
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
