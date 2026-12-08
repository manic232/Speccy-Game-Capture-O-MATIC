using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SpeccyCapture
{
    // Pick the parts of a clip to keep: trim the start and end, and cut sections out of the
    // middle. Shown after recording stops (save or discard), or for a GIF that was already
    // saved (save a trimmed copy, replace the original, or cancel).
    sealed class TrimForm : Form
    {
        readonly Recording rec;
        readonly bool savedGif;
        readonly Bitmap frameBitmap;
        readonly PreviewPanel view;
        readonly TrimBar bar;
        readonly Label timesLabel;
        readonly Button playButton, restoreButton;
        readonly List<Button> saveButtons = new List<Button>();
        readonly Timer playTimer = new Timer();
        readonly Stopwatch playClock = new Stopwatch();
        long playFrom; // playback start, in kept time (cut parts don't count)
        int shownIndex = -1;
        bool discardConfirmed;

        // The parts to save, each { start, end } in emulator frames, in order.
        public List<long[]> KeptRanges { get { return bar.KeptRanges(); } }

        // For a saved GIF: true = replace the original file, false = save a trimmed copy.
        public bool ReplaceOriginal { get; private set; }

        public TrimForm(Recording recording, string title, bool editingSavedGif)
        {
            rec = recording;
            savedGif = editingSavedGif;
            frameBitmap = MainForm.MakeIndexedBitmap(rec.Width, rec.Height, rec.Palette);

            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9F);
            Text = (savedGif ? "Trim GIF – " : "Trim recording – ") + title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            KeyPreview = true;

            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12), Location = new Point(0, 0) };

            root.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(Math.Max(rec.Width * 2, 560), 0),
                Margin = new Padding(0, 0, 0, 8),
                Text = "Drag the blue handles to set the start and end. Click the bar to look at any frame.\n" +
                       "To cut out a part in the middle, press I at its first frame and O at its last.\n" +
                       "To fine-tune, click a handle or cut edge (or press Tab) and use ← → (Shift: 1 second).\n" +
                       "Space play/pause · [ ] set start/end at the playhead · Delete restore a cut",
            });

            view = new PreviewPanel { Size = new Size(rec.Width * 2, rec.Height * 2), Image = frameBitmap, HasFrame = true, ShowImage = true, Margin = new Padding(0, 0, 0, 8), Anchor = AnchorStyles.Top };
            root.Controls.Add(view);

            bar = new TrimBar { Width = Math.Max(rec.Width * 2, 560), Height = 46, Margin = new Padding(0) };
            bar.SetTotal(rec.TotalFrames);
            bar.SetJoins(rec.Joins);
            bar.Changed += delegate { StopPlaying(); ShowFrame(); UpdateTimes(); };
            root.Controls.Add(bar);

            // Two lines: the times, then what the arrow keys move. Fixed size, so the window
            // doesn't change size as the text changes.
            timesLabel = new Label { AutoSize = false, Size = new Size(bar.Width, 36), Margin = new Padding(0, 6, 0, 6) };
            root.Controls.Add(timesLabel);

            var controls = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
            playButton = MakeButton("▶  Play", delegate { TogglePlay(); });
            playButton.Width = 90;
            controls.Controls.Add(playButton);
            controls.Controls.Add(MakeButton("Set start  [", delegate { SetStartHere(); }));
            controls.Controls.Add(MakeButton("Set end  ]", delegate { SetEndHere(); }));
            controls.Controls.Add(MakeButton("Keep everything", delegate
            {
                StopPlaying();
                bar.ClearCuts();
                bar.Start = 0;
                bar.End = rec.TotalFrames;
                bar.Select(TrimPart.Playhead, 0);
                ShowFrame();
                UpdateTimes();
            }));
            root.Controls.Add(controls);

            var cutControls = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 10) };
            cutControls.Controls.Add(MakeButton("Cut from here  I", delegate { MarkCutStart(); }));
            cutControls.Controls.Add(MakeButton("Cut to here  O", delegate { MarkCutEnd(); }));
            restoreButton = MakeButton("Restore cut  Del", delegate { RestoreCut(); });
            cutControls.Controls.Add(restoreButton);
            root.Controls.Add(cutControls);

            var bottom = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.Controls.Add(new Label { AutoSize = true }, 0, 0);
            Button save;
            if (savedGif)
            {
                var cancel = MakeBottomButton("Cancel", false);
                cancel.Click += delegate { StopPlaying(); DialogResult = DialogResult.Cancel; Close(); };
                var copy = MakeBottomButton("Save as new GIF", false);
                copy.Click += delegate { Finish(false); };
                save = MakeBottomButton("Replace original", true);
                save.Click += delegate { Finish(true); };
                bottom.Controls.Add(cancel, 1, 0);
                bottom.Controls.Add(copy, 2, 0);
                bottom.Controls.Add(save, 3, 0);
                saveButtons.Add(copy);
                CancelButton = cancel;
            }
            else
            {
                var discard = MakeBottomButton("Discard recording", false);
                discard.Click += delegate { Discard(); };
                save = MakeBottomButton("Save GIF", true);
                save.Click += delegate { Finish(false); };
                bottom.Controls.Add(discard, 2, 0);
                bottom.Controls.Add(save, 3, 0);
            }
            saveButtons.Add(save);
            root.Controls.Add(bottom);

            Controls.Add(root);
            AcceptButton = save;
            ResumeLayout(true);

            Theme.Apply(this);

            playTimer.Interval = 10;
            playTimer.Tick += delegate { PlayTick(); };

            ShowFrame();
            UpdateTimes();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyTitleBar(this);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // Recording is usually stopped from inside the emulator, so pull focus over here
            // so the trim keys work straight away.
            Activate();
            bar.Focus();
        }

        static Button MakeButton(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 30, Padding = new Padding(6, 0, 6, 0), Margin = new Padding(0, 0, 6, 0) };
            b.Click += click;
            return b;
        }

        static Button MakeBottomButton(string text, bool main)
        {
            return main
                ? new Button { Text = text, AutoSize = true, Height = 34, Padding = new Padding(16, 0, 16, 0), Font = new Font("Segoe UI", 9.5F, FontStyle.Bold), Margin = new Padding(0) }
                : new Button { Text = text, AutoSize = true, Height = 34, Padding = new Padding(8, 0, 8, 0), Margin = new Padding(0, 0, 8, 0) };
        }

        void Finish(bool replace)
        {
            if (bar.KeptLength == 0) return;
            StopPlaying();
            ReplaceOriginal = replace;
            DialogResult = DialogResult.OK;
            Close();
        }

        void SetStartHere()
        {
            StopPlaying();
            bar.Start = bar.Position;
            bar.Select(TrimPart.Start, 0);
            ShowFrame();
            UpdateTimes();
        }

        void SetEndHere()
        {
            StopPlaying();
            bar.End = bar.Position + 1;
            bar.Select(TrimPart.End, 0);
            ShowFrame();
            UpdateTimes();
        }

        void MarkCutStart()
        {
            StopPlaying();
            bar.MarkCutStart();
            UpdateTimes();
        }

        void MarkCutEnd()
        {
            StopPlaying();
            if (!bar.HasMark)
            {
                System.Media.SystemSounds.Beep.Play(); // press I first
                return;
            }
            bar.MarkCutEnd();
            ShowFrame();
            UpdateTimes();
        }

        void RestoreCut()
        {
            StopPlaying();
            if (!bar.RestoreSelectedCut()) System.Media.SystemSounds.Beep.Play();
            ShowFrame();
            UpdateTimes();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // A saved GIF is still on disk, so closing just cancels. A new recording would be lost.
            if (!savedGif && DialogResult != DialogResult.OK && !discardConfirmed)
            {
                // Closing the window is treated as discarding, so double-check.
                if (!ThemedDialog.Confirm(this, "Discard recording", "Throw this recording away without saving it?", "Discard", "Keep"))
                {
                    e.Cancel = true;
                    return;
                }
            }
            StopPlaying();
            base.OnFormClosing(e);
        }

        void Discard()
        {
            StopPlaying();
            if (!ThemedDialog.Confirm(this, "Discard recording", "Throw this recording away without saving it?", "Discard", "Keep")) return;
            discardConfirmed = true;
            DialogResult = DialogResult.Cancel;
            Close();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            long second = 50;
            switch (keyData)
            {
                case Keys.Space: TogglePlay(); return true;
                case Keys.Left: Step(-1); return true;
                case Keys.Right: Step(1); return true;
                case Keys.Shift | Keys.Left: Step(-second); return true;
                case Keys.Shift | Keys.Right: Step(second); return true;
                case Keys.Tab: StopPlaying(); bar.SelectNext(1); ShowFrame(); UpdateTimes(); return true;
                case Keys.Shift | Keys.Tab: StopPlaying(); bar.SelectNext(-1); ShowFrame(); UpdateTimes(); return true;
                case Keys.Escape:
                    if (bar.HasMark) { bar.CancelMark(); UpdateTimes(); return true; }
                    if (bar.Selected == TrimPart.Playhead) break; // closes, for a saved GIF
                    StopPlaying();
                    bar.Select(TrimPart.Playhead, 0);
                    ShowFrame();
                    UpdateTimes();
                    return true;
                case Keys.Home: StopPlaying(); bar.Selected = TrimPart.Playhead; bar.Position = bar.Start; ShowFrame(); UpdateTimes(); return true;
                case Keys.End: StopPlaying(); bar.Selected = TrimPart.Playhead; bar.Position = bar.End - 1; ShowFrame(); UpdateTimes(); return true;
                case Keys.OemOpenBrackets: SetStartHere(); return true;
                case Keys.OemCloseBrackets: SetEndHere(); return true;
                case Keys.I: MarkCutStart(); return true;
                case Keys.O: MarkCutEnd(); return true;
                case Keys.Delete:
                case Keys.Back: RestoreCut(); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // Moves the playhead, or the selected handle or cut edge.
        void Step(long frames)
        {
            StopPlaying();
            bar.Nudge(frames);
            ShowFrame();
            UpdateTimes();
        }

        // Playback runs in "kept time", skipping the cut parts, just as the GIF will.
        void TogglePlay()
        {
            if (playTimer.Enabled) { StopPlaying(); return; }
            long kept = bar.KeptLength;
            if (kept == 0) return;
            playFrom = bar.KeptOffset(bar.Position);
            if (playFrom >= kept - 1) playFrom = 0;
            playClock.Restart();
            playTimer.Start();
            playButton.Text = "❚❚  Pause";
        }

        void StopPlaying()
        {
            if (!playTimer.Enabled) return;
            playTimer.Stop();
            playButton.Text = "▶  Play";
        }

        void PlayTick()
        {
            long kept = bar.KeptLength;
            if (kept == 0) { StopPlaying(); return; }
            long offset = playFrom + (long)(playClock.Elapsed.TotalMilliseconds / Speccy.FrameMs);
            if (offset >= kept)
            {
                // Loop the kept parts, like the finished GIF will.
                playFrom = 0;
                playClock.Restart();
                offset = 0;
            }
            bar.Position = bar.PositionAtKeptOffset(offset);
            ShowFrame();
            UpdateTimes();
        }

        void ShowFrame()
        {
            int index = rec.IndexAt(bar.Position);
            if (index == shownIndex) return;
            shownIndex = index;
            byte[] pixels = rec.Decode(index);
            BitmapData data = frameBitmap.LockBits(new Rectangle(0, 0, rec.Width, rec.Height), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
            for (int y = 0; y < rec.Height; y++)
                Marshal.Copy(pixels, y * rec.Width, data.Scan0 + y * data.Stride, rec.Width);
            frameBitmap.UnlockBits(data);
            view.Invalidate();
        }

        void UpdateTimes()
        {
            long kept = bar.KeptLength;
            int cuts = bar.CutCount;
            string cutText = cuts == 0 ? "" : cuts == 1 ? ", 1 cut" : ", " + cuts + " cuts";

            string second;
            int n = bar.SelectedCut + 1;
            if (bar.HasMark)
                second = "Cut starts at " + Time(bar.Mark) + ". Go to its last frame and press O   (Esc cancels)";
            else if (bar.Selected == TrimPart.Start) second = "← → move the start handle   (Esc: back to the playhead)";
            else if (bar.Selected == TrimPart.End) second = "← → move the end handle   (Esc: back to the playhead)";
            else if (bar.Selected == TrimPart.CutStart) second = "← → move the start of cut " + n + "   (showing the last frame kept before it)";
            else if (bar.Selected == TrimPart.CutEnd) second = "← → move the end of cut " + n + "   (showing the first frame kept after it)";
            else if (bar.CutAt(bar.Position) >= 0) second = "← → move the playhead   (this frame is cut out: Delete restores the cut)";
            else second = "← → move the playhead";

            timesLabel.Text = string.Format("Start {0}   End {1}   Keeping {2:F2} s of {3:F2} s{4}   ·   Playhead {5}\n{6}",
                Time(bar.Start), Time(bar.End), kept / 50.0, rec.TotalFrames / 50.0, cutText, Time(bar.Position), second);

            restoreButton.Enabled = bar.Selected == TrimPart.CutStart || bar.Selected == TrimPart.CutEnd || bar.CutAt(bar.Position) >= 0;
            foreach (Button b in saveButtons) b.Enabled = kept > 0;
        }

        static string Time(long frames)
        {
            double seconds = frames / 50.0;
            int m = (int)(seconds / 60);
            return string.Format("{0:00}:{1:00.00}", m, seconds - m * 60);
        }
    }

    // Which part of the timeline the arrow keys move. CutStart/CutEnd go with TrimBar.SelectedCut.
    enum TrimPart { Playhead, Start, End, CutStart, CutEnd }

    // Timeline in emulator frames: a start handle, an end handle, a playhead, and any number
    // of cuts (parts removed from the middle), each with two draggable edges.
    // What's kept is [Start, End) minus the cuts.
    sealed class TrimBar : Control
    {
        enum DragMode { None, Start, End, Playhead, CutStart, CutEnd }

        long total = 1, start, end = 1, position;
        readonly List<long[]> cuts = new List<long[]>(); // { first cut frame, first frame after }, in order, not overlapping
        long mark = -1;                                   // first frame of a cut being marked, or -1
        IList<long> joins = new long[0];                  // where a paused recording was resumed
        DragMode drag;
        int dragCut;
        float grabOffset; // pixels between the mouse and the handle being dragged
        TrimPart selected = TrimPart.Playhead;
        int selectedCut;
        float dpi = 1f;

        public event EventHandler Changed;

        public TrimBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        // ------------------------------------------------------------ state

        public void SetTotal(long frames)
        {
            total = Math.Max(1, frames);
            start = 0;
            end = total;
            position = 0;
            cuts.Clear();
            mark = -1;
            Invalidate();
        }

        public void SetJoins(IList<long> at)
        {
            joins = at ?? new long[0];
            Invalidate();
        }

        public long Start
        {
            get { return start; }
            set { start = Clamp(value, 0, end - 1); position = start; Invalidate(); }
        }

        public long End
        {
            get { return end; }
            set { end = Clamp(value, start + 1, total); position = end - 1; Invalidate(); }
        }

        public long Position
        {
            get { return position; }
            set { position = Clamp(value, 0, total - 1); Invalidate(); }
        }

        public TrimPart Selected
        {
            get { return selected; }
            set { selected = value; Invalidate(); }
        }

        public int SelectedCut { get { return selected == TrimPart.CutStart || selected == TrimPart.CutEnd ? selectedCut : -1; } }

        public int CutCount { get { return cuts.Count; } }

        public bool HasMark { get { return mark >= 0; } }

        public long Mark { get { return mark; } }

        static long Clamp(long v, long lo, long hi)
        {
            return v < lo ? lo : v > hi ? hi : v;
        }

        // Chooses what the arrow keys move, and puts the playhead on the frame that shows it best:
        // the first/last kept frame for the start/end handles, and for a cut edge the kept frame
        // right next to the cut, so you see the two frames that will end up side by side.
        public void Select(TrimPart part, int cut)
        {
            if ((part == TrimPart.CutStart || part == TrimPart.CutEnd) && (cut < 0 || cut >= cuts.Count)) part = TrimPart.Playhead;
            selected = part;
            selectedCut = cut;
            if (part == TrimPart.Start) position = start;
            else if (part == TrimPart.End) position = end - 1;
            else if (part == TrimPart.CutStart) position = Math.Max(0, cuts[cut][0] - 1);
            else if (part == TrimPart.CutEnd) position = Math.Min(total - 1, cuts[cut][1]);
            Invalidate();
        }

        // Tab order: playhead, start handle, each cut's two edges in time order, end handle.
        public void SelectNext(int direction)
        {
            var order = new List<KeyValuePair<TrimPart, int>> { new KeyValuePair<TrimPart, int>(TrimPart.Playhead, 0), new KeyValuePair<TrimPart, int>(TrimPart.Start, 0) };
            for (int i = 0; i < cuts.Count; i++)
            {
                order.Add(new KeyValuePair<TrimPart, int>(TrimPart.CutStart, i));
                order.Add(new KeyValuePair<TrimPart, int>(TrimPart.CutEnd, i));
            }
            order.Add(new KeyValuePair<TrimPart, int>(TrimPart.End, 0));
            int now = 0;
            for (int i = 0; i < order.Count; i++)
            {
                bool isCut = order[i].Key == TrimPart.CutStart || order[i].Key == TrimPart.CutEnd;
                if (order[i].Key == selected && (!isCut || order[i].Value == selectedCut)) { now = i; break; }
            }
            var next = order[(now + direction + order.Count) % order.Count];
            Select(next.Key, next.Value);
        }

        // Moves whichever part is selected by this many frames.
        public void Nudge(long frames)
        {
            if (selected == TrimPart.Start) Start = start + frames;
            else if (selected == TrimPart.End) End = end + frames;
            else if (selected == TrimPart.CutStart) SetCutStart(selectedCut, cuts[selectedCut][0] + frames);
            else if (selected == TrimPart.CutEnd) SetCutEnd(selectedCut, cuts[selectedCut][1] + frames);
            else Position = position + frames;
        }

        // A cut's edges stay inside the gap between its neighbours and never cross each other.
        void SetCutStart(int i, long value)
        {
            long lo = i > 0 ? cuts[i - 1][1] : 0;
            cuts[i][0] = Clamp(value, lo, cuts[i][1] - 1);
            position = Math.Max(0, cuts[i][0] - 1);
            Invalidate();
        }

        void SetCutEnd(int i, long value)
        {
            long hi = i < cuts.Count - 1 ? cuts[i + 1][0] : total;
            cuts[i][1] = Clamp(value, cuts[i][0] + 1, hi);
            position = Math.Min(total - 1, cuts[i][1]);
            Invalidate();
        }

        // ------------------------------------------------------------ cuts

        public void MarkCutStart()
        {
            mark = position;
            Invalidate();
        }

        public void CancelMark()
        {
            mark = -1;
            Invalidate();
        }

        // Cuts from the marked frame to the playhead, both included (either way round), merging
        // with any cut it touches, and selects the new cut's end edge for fine-tuning.
        public void MarkCutEnd()
        {
            if (mark < 0) return;
            long a = Math.Min(mark, position), b = Math.Max(mark, position) + 1;
            mark = -1;
            int i = AddCut(a, b);
            Select(TrimPart.CutEnd, i);
        }

        int AddCut(long a, long b)
        {
            // Absorb every cut that overlaps or touches [a, b).
            for (int i = cuts.Count - 1; i >= 0; i--)
            {
                if (cuts[i][1] >= a && cuts[i][0] <= b)
                {
                    a = Math.Min(a, cuts[i][0]);
                    b = Math.Max(b, cuts[i][1]);
                    cuts.RemoveAt(i);
                }
            }
            int at = 0;
            while (at < cuts.Count && cuts[at][0] < a) at++;
            cuts.Insert(at, new[] { a, b });
            Invalidate();
            return at;
        }

        // The cut containing frame t, or -1.
        public int CutAt(long t)
        {
            for (int i = 0; i < cuts.Count; i++) if (t >= cuts[i][0] && t < cuts[i][1]) return i;
            return -1;
        }

        // Restores the selected cut, or else the one under the playhead. False if there's none.
        public bool RestoreSelectedCut()
        {
            int i = SelectedCut >= 0 ? SelectedCut : CutAt(position);
            if (i < 0) return false;
            cuts.RemoveAt(i);
            selected = TrimPart.Playhead;
            Invalidate();
            return true;
        }

        public void ClearCuts()
        {
            cuts.Clear();
            mark = -1;
            if (selected == TrimPart.CutStart || selected == TrimPart.CutEnd) selected = TrimPart.Playhead;
            Invalidate();
        }

        // ------------------------------------------------------------ kept time

        public List<long[]> KeptRanges()
        {
            var kept = new List<long[]>();
            long at = start;
            foreach (long[] c in cuts)
            {
                if (c[1] <= at) continue;
                if (c[0] >= end) break;
                if (c[0] > at) kept.Add(new[] { at, c[0] });
                at = Math.Max(at, c[1]);
            }
            if (at < end) kept.Add(new[] { at, end });
            return kept;
        }

        public long KeptLength
        {
            get
            {
                long n = 0;
                foreach (long[] r in KeptRanges()) n += r[1] - r[0];
                return n;
            }
        }

        // How far into the kept frames frame t is (a cut-out frame counts as the next kept one).
        public long KeptOffset(long t)
        {
            long offset = 0;
            foreach (long[] r in KeptRanges())
            {
                if (t < r[0]) return offset;
                if (t < r[1]) return offset + t - r[0];
                offset += r[1] - r[0];
            }
            return offset;
        }

        public long PositionAtKeptOffset(long offset)
        {
            List<long[]> kept = KeptRanges();
            foreach (long[] r in kept)
            {
                if (offset < r[1] - r[0]) return r[0] + offset;
                offset -= r[1] - r[0];
            }
            return kept.Count > 0 ? kept[kept.Count - 1][1] - 1 : start;
        }

        // ------------------------------------------------------------ drawing

        Rectangle Track
        {
            get
            {
                int pad = (int)(12 * dpi); // room for a handle and its selection outline at either end
                int top = (int)(10 * dpi);
                return new Rectangle(pad, top, Width - 2 * pad, Height - top - (int)(14 * dpi));
            }
        }

        float X(long t)
        {
            Rectangle r = Track;
            return r.Left + (float)t * r.Width / total;
        }

        long FrameAt(int x)
        {
            Rectangle r = Track;
            return (long)Math.Round((double)(x - r.Left) * total / r.Width);
        }

        float CutEdgeWidth { get { return 5 * dpi; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            dpi = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : SystemColors.Control);
            Rectangle r = Track;
            Theme t = Theme.Current;

            // Grey = left out, blue = kept. Cuts are also hatched so they stand out from the trimmed ends.
            using (var trackBrush = new SolidBrush(t.TrackBack)) g.FillRectangle(trackBrush, r);
            using (var keepBrush = new SolidBrush(t.TrackKept))
                foreach (long[] k in KeptRanges()) g.FillRectangle(keepBrush, X(k[0]), r.Top, X(k[1]) - X(k[0]), r.Height);
            using (var hatch = new HatchBrush(HatchStyle.WideDownwardDiagonal, Color.FromArgb(90, t.TrackTicks), Color.Transparent))
                foreach (long[] c in cuts) g.FillRectangle(hatch, X(c[0]), r.Top, X(c[1]) - X(c[0]), r.Height);

            // A cut being marked: from the mark to the playhead.
            if (mark >= 0)
            {
                long a = Math.Min(mark, position), b = Math.Max(mark, position) + 1;
                using (var pending = new SolidBrush(Color.FromArgb(80, t.Playhead))) g.FillRectangle(pending, X(a), r.Top, Math.Max(2 * dpi, X(b) - X(a)), r.Height);
                using (var pen = new Pen(t.Playhead, 1.5f * dpi) { DashStyle = DashStyle.Dash }) g.DrawLine(pen, X(mark), r.Top - 3 * dpi, X(mark), r.Bottom + 3 * dpi);
            }

            // Where a paused recording carried on: a dotted line across the track.
            using (var joinPen = new Pen(Color.FromArgb(170, t.Text), 1f * dpi) { DashStyle = DashStyle.Dot })
                foreach (long j in joins) g.DrawLine(joinPen, X(j), r.Top, X(j), r.Bottom);

            // Second ticks along the bottom, spaced so they don't crowd.
            double seconds = total / 50.0;
            int stepSec = seconds <= 10 ? 1 : seconds <= 30 ? 2 : seconds <= 60 ? 5 : seconds <= 180 ? 10 : seconds <= 600 ? 30 : 60;
            using (var tickPen = new Pen(t.TrackTicks))
            using (var tickFont = new Font("Segoe UI", 7F))
            using (var tickBrush = new SolidBrush(t.TrackTicks))
            {
                for (int s = 0; s <= seconds; s += stepSec)
                {
                    float x = X(s * 50L);
                    g.DrawLine(tickPen, x, r.Bottom, x, r.Bottom + 3 * dpi);
                    g.DrawString(s + "s", tickFont, tickBrush, x - 6 * dpi, r.Bottom + 2 * dpi);
                }
            }

            for (int i = 0; i < cuts.Count; i++)
            {
                DrawCutEdge(g, X(cuts[i][0]), r, true, selected == TrimPart.CutStart && selectedCut == i);
                DrawCutEdge(g, X(cuts[i][1]), r, false, selected == TrimPart.CutEnd && selectedCut == i);
            }
            DrawHandle(g, X(start), r, true, selected == TrimPart.Start);
            DrawHandle(g, X(end), r, false, selected == TrimPart.End);

            // Playhead
            float xp = X(position) + Math.Max(1f, (X(position + 1) - X(position)) / 2);
            using (var pen = new Pen(t.Playhead, 2 * dpi)) g.DrawLine(pen, xp, r.Top - 6 * dpi, xp, r.Bottom);
            using (var brush = new SolidBrush(t.Playhead))
                g.FillPolygon(brush, new[] { new PointF(xp - 5 * dpi, 0), new PointF(xp + 5 * dpi, 0), new PointF(xp, 7 * dpi) });
        }

        void DrawHandle(Graphics g, float x, Rectangle r, bool isStart, bool isSelected)
        {
            float w = 7 * dpi;
            var rect = new RectangleF(isStart ? x - w : x, r.Top - 3 * dpi, w, r.Height + 6 * dpi);
            using (var brush = new SolidBrush(Theme.Current.Handle)) g.FillRectangle(brush, rect);
            using (var pen = new Pen(Theme.Current.HandleGrip))
            {
                float cx = rect.X + rect.Width / 2;
                g.DrawLine(pen, cx, rect.Top + rect.Height * 0.3f, cx, rect.Bottom - rect.Height * 0.3f);
            }
            if (isSelected) DrawSelection(g, rect);
        }

        // Cut edges sit just inside the cut, a little thinner than the start/end handles.
        void DrawCutEdge(Graphics g, float x, Rectangle r, bool isCutStart, bool isSelected)
        {
            float w = CutEdgeWidth;
            var rect = new RectangleF(isCutStart ? x : x - w, r.Top - 1 * dpi, w, r.Height + 2 * dpi);
            using (var brush = new SolidBrush(Color.FromArgb(220, Theme.Current.Handle))) g.FillRectangle(brush, rect);
            if (isSelected) DrawSelection(g, rect);
        }

        void DrawSelection(Graphics g, RectangleF rect)
        {
            // Outline to show that the arrow keys move this.
            using (var pen = new Pen(Theme.Current.Text, 2 * dpi))
                g.DrawRectangle(pen, rect.X - 2.5f * dpi, rect.Y - 2.5f * dpi, rect.Width + 5 * dpi, rect.Height + 5 * dpi);
        }

        // ------------------------------------------------------------ mouse

        DragMode HitTest(int x, out int cut)
        {
            cut = -1;
            float xs = X(start), xe = X(end);
            float grab = 9 * dpi;
            bool nearStart = Math.Abs(x - (xs - 3 * dpi)) <= grab;
            bool nearEnd = Math.Abs(x - (xe + 3 * dpi)) <= grab;
            if (nearStart && nearEnd) return x < (xs + xe) / 2 ? DragMode.Start : DragMode.End;
            if (nearStart) return DragMode.Start;
            if (nearEnd) return DragMode.End;

            float edgeGrab = 6 * dpi, half = CutEdgeWidth / 2;
            for (int i = 0; i < cuts.Count; i++)
            {
                float xa = X(cuts[i][0]) + half, xb = X(cuts[i][1]) - half;
                bool nearA = Math.Abs(x - xa) <= edgeGrab, nearB = Math.Abs(x - xb) <= edgeGrab;
                if (nearA || nearB)
                {
                    cut = i;
                    if (nearA && nearB) return x < (xa + xb) / 2 ? DragMode.CutStart : DragMode.CutEnd;
                    return nearA ? DragMode.CutStart : DragMode.CutEnd;
                }
            }
            return DragMode.Playhead;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            drag = HitTest(e.X, out dragCut);
            // Grabbing a handle or cut edge selects it for the arrow keys. It only moves once the
            // mouse does, so a plain click doesn't nudge it off the frame you chose.
            if (drag == DragMode.Start) { Select(TrimPart.Start, 0); grabOffset = X(start) - e.X; }
            else if (drag == DragMode.End) { Select(TrimPart.End, 0); grabOffset = X(end) - e.X; }
            else if (drag == DragMode.CutStart) { Select(TrimPart.CutStart, dragCut); grabOffset = X(cuts[dragCut][0]) - e.X; }
            else if (drag == DragMode.CutEnd) { Select(TrimPart.CutEnd, dragCut); grabOffset = X(cuts[dragCut][1]) - e.X; }
            else { selected = TrimPart.Playhead; grabOffset = 0; ApplyDrag(e.X); }
            Invalidate();
            if (drag != DragMode.Playhead && Changed != null) Changed(this, EventArgs.Empty);
        }

        // Double-clicking a cut restores it.
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int ignored;
            if (e.Button != MouseButtons.Left || HitTest(e.X, out ignored) != DragMode.Playhead) return;
            int i = CutAt(FrameAt(e.X));
            if (i < 0) return;
            cuts.RemoveAt(i);
            selected = TrimPart.Playhead;
            Invalidate();
            if (Changed != null) Changed(this, EventArgs.Empty);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int ignored;
            if (drag != DragMode.None) ApplyDrag(e.X);
            else Cursor = HitTest(e.X, out ignored) == DragMode.Playhead ? Cursors.Hand : Cursors.SizeWE;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            drag = DragMode.None;
        }

        void ApplyDrag(int x)
        {
            long f = FrameAt((int)Math.Round(x + grabOffset));
            if (drag == DragMode.Start) Start = f;
            else if (drag == DragMode.End) End = f;
            else if (drag == DragMode.CutStart) SetCutStart(dragCut, f);
            else if (drag == DragMode.CutEnd) SetCutEnd(dragCut, f);
            else if (drag == DragMode.Playhead) Position = f;
            if (Changed != null) Changed(this, EventArgs.Empty);
        }
    }
}
