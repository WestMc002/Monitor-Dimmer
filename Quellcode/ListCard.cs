// Monitor Dimmer – Listen in Karten mit grauem Spaltenkopf und schmaler Bildlaufleiste
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MonitorDimmer
{
    /// <summary>
    /// Liste in einer Karte nach „Listen in Karten“ (globale Vorgabe vom 08.12.2026; Vorbild Sync Pilot 1.140 für Karte und
    /// Spaltenkopf, Wake on LAN 1.124 bzw. Fensterpositionen wiederherstellen 2.84 für die Bildlaufleiste), ab 2.96:
    /// - Karte mit Rahmen und runden Ecken (8 × Skalierung); der Spaltenkopf gehört mit in die Karte.
    /// - Spaltenkopf selbst gezeichnet (ListHeaderBar), grau (Mitte zwischen Karten- und Fensterfarbe), 34 × Skalierung hoch,
    ///   Spalten genau so breit wie die der Zeilen; Sortierpfeil E70E/E70D, Hervorhebung beim Zeigen.
    /// - Je 4 × Skalierung Luft unter dem Kopf und unter der letzten Zeile.
    /// - Schmale Bildlaufleiste wie in Windows 11 (SlimScrollBar); die Liste ist um die Breite der Windows-Leiste breiter als
    ///   ihr Ausschnitt, deren Leiste liegt also außerhalb des sichtbaren Bereichs.
    /// Für BufferedListView (Detailansicht) und ScrollGrid (DataGridView).
    /// </summary>
    internal sealed class ListCard : Panel
    {
        private readonly float k;
        private readonly Control _target;
        private readonly Panel _clip;
        private readonly ListHeaderBar _header;
        private readonly SlimScrollBar _bar;
        private Hook _hook; // Verweis halten, sonst könnte die Speicherbereinigung die Beobachtung einsammeln
        private bool _placing, _pending, _shown;
        private int _hscroll = -1;

        public ListCard(Control target, float scale, bool header)
        {
            k = scale;
            _target = target;
            BackColor = Ui.Card;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            var lv = target as ListView;
            if (lv != null) lv.HeaderStyle = ColumnHeaderStyle.None; // Kopf zeichnet die Karte selbst
            var grid = target as DataGridView;
            if (grid != null) grid.ColumnHeadersVisible = false;

            _clip = new Panel { BackColor = Ui.Card };
            target.Dock = DockStyle.None;
            target.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            target.Location = Point.Empty;
            _clip.Controls.Add(target);
            _bar = new SlimScrollBar(this, scale);
            if (header)
            {
                _header = new ListHeaderBar(this, scale);
                Controls.Add(_header);
            }
            Controls.Add(_clip);
            Controls.Add(_bar);

            _clip.Resize += (s, e) => Place();
            HandleCreated += (s, e) => Place();
            target.VisibleChanged += (s, e) => Place();
            target.HandleCreated += (s, e) => { _hook = new Hook(this, target.Handle); Place(); };
            if (target.IsHandleCreated) _hook = new Hook(this, target.Handle);
            if (lv != null) lv.ColumnWidthChanged += (s, e) => InvalidateHeader();
            if (grid != null)
            {
                grid.ColumnWidthChanged += (s, e) => InvalidateHeader();
                grid.Scroll += (s, e) => Changed();
            }
        }

        private int S(float v) { return (int)Math.Round(v * k); }

        public Control Target { get { return _target; } }

        /// <summary>Spaltenkopf (null ohne Kopf).</summary>
        public ListHeaderBar Header { get { return _header; } }

        /// <summary>Linker Rand der Liste in der Karte (für den Spaltenkopf).</summary>
        internal int ListLeft { get { return _clip.Left; } }

        internal int HeaderHeight { get { return _header != null ? S(34) : 0; } }

        /// <summary>Grau des Spaltenkopfs: Mitte zwischen Karten- und Fensterfarbe.</summary>
        internal static Color HeaderBack { get { return Mix(Ui.Card, Ui.Back, 0.5); } }

        /// <summary>Spaltenkopf beim Zeigen: etwas dunkler.</summary>
        internal static Color HeaderHover { get { return Mix(Ui.Back, Ui.Border, 0.5); } }

        internal static Color Mix(Color a, Color b, double t)
        {
            return Color.FromArgb((int)Math.Round(a.R + (b.R - a.R) * t), (int)Math.Round(a.G + (b.G - a.G) * t), (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        /// <summary>Rand der Karte (wie CardPanel).</summary>
        internal RectangleF Frame { get { return new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f); } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int top = _header != null ? HeaderHeight + S(4) : S(4) + 1;
            int left = S(8);
            int barW = S(12);
            int bottom = S(4) + 1;
            // seitlich und unten Abstand, damit Zeilen und Leiste die runden Ecken des Rahmens nicht überdecken
            int barX = Width - S(2) - 1 - barW;
            int h = Math.Max(0, Height - top - bottom);
            if (_header != null) _header.Bounds = new Rectangle(0, 0, Width, HeaderHeight);
            _bar.Bounds = new Rectangle(barX, top, barW, h);
            _clip.Bounds = new Rectangle(left, top, Math.Max(0, barX - left), h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = MonitorForm.Rounded(Frame, 8 * k))
            {
                using (var b = new SolidBrush(Ui.Card)) g.FillPath(b, p);
                using (var pen = new Pen(Ui.Border)) g.DrawPath(pen, p);
            }
        }

        /// <summary>Beobachtet die Liste: nach Bildlauf, Mausrad, Größenänderung und Neuzeichnen den Stand übernehmen.</summary>
        private sealed class Hook : NativeWindow
        {
            private readonly ListCard _card;
            public Hook(ListCard card, IntPtr handle) { _card = card; AssignHandle(handle); }
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                int msg = m.Msg;
                // WM_PAINT, WM_SIZE, WM_HSCROLL, WM_VSCROLL, WM_MOUSEWHEEL, WM_WINDOWPOSCHANGED, WM_STYLECHANGED, WM_NCCALCSIZE
                if (msg == 0x0F || msg == 0x05 || msg == 0x114 || msg == 0x115 || msg == 0x20A || msg == 0x47 || msg == 0x7D || msg == 0x83)
                    _card.Changed();
            }
        }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int GetScrollPos(IntPtr hwnd, int bar);
        [DllImport("user32.dll")] internal static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct SCROLLINFO { public uint cbSize, fMask; public int nMin, nMax; public uint nPage; public int nPos, nTrackPos; }
        [DllImport("user32.dll")] private static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref SCROLLINFO info);

        /// <summary>Zeigt Windows an der Liste gerade die senkrechte Leiste?</summary>
        private bool WindowsBar
        {
            get
            {
                if (!_target.IsHandleCreated) return false;
                var grid = _target as ScrollGrid;
                if (grid != null) return grid.VBarVisible;
                return (GetWindowLong(_target.Handle, -16) & 0x00200000) != 0; // WS_VSCROLL
            }
        }

        /// <summary>Waagrechter Bildlauf der Liste in Pixeln (für die Lage der Spalten im Kopf).</summary>
        internal int ListHScroll
        {
            get
            {
                if (!_target.IsHandleCreated) return 0;
                var grid = _target as DataGridView;
                if (grid != null) return grid.HorizontalScrollingOffset;
                return GetScrollPos(_target.Handle, 0); // SB_HORZ, in der Detailansicht in Pixeln
            }
        }

        private void InvalidateHeader() { if (_header != null) _header.Invalidate(); }

        private void Changed()
        {
            _bar.Sync();
            int h = ListHScroll;
            if (h != _hscroll) { _hscroll = h; InvalidateHeader(); }
            // Leiste von Windows ein- oder ausgeblendet: Breite der Liste anpassen, aber nicht mitten in ihrer Nachricht
            if (WindowsBar != _shown && !_pending && IsHandleCreated)
            {
                _pending = true;
                BeginInvoke((Action)(() => { _pending = false; Place(); }));
            }
        }

        /// <summary>
        /// Liste im Ausschnitt: so hoch wie er; mit Leiste von Windows um deren Breite breiter, damit sie außerhalb liegt und
        /// der sichtbare Bereich der Liste immer genau so breit ist wie der Ausschnitt.
        /// </summary>
        private void Place()
        {
            if (_placing || _target.IsDisposed) return;
            _placing = true;
            try
            {
                if (_target.Location != Point.Empty) _target.Location = Point.Empty;
                // die neue Größe kann die Leiste von Windows ein- oder ausblenden: dann noch einmal anpassen
                for (int i = 0; i < 3; i++)
                {
                    _shown = WindowsBar;
                    var size = new Size(_clip.ClientSize.Width + (_shown ? SystemInformation.VerticalScrollBarWidth : 0), _clip.ClientSize.Height);
                    if (_target.Size == size) break;
                    _target.Size = size;
                }
            }
            finally { _placing = false; }
            _bar.Sync();
            InvalidateHeader();
        }

        /// <summary>Stand der Liste: erster Eintrag, letzter, Seitengröße (ganz sichtbare Zeilen), oberster sichtbarer.</summary>
        internal bool State(out int min, out int max, out int page, out int pos)
        {
            min = max = page = pos = 0;
            if (!_target.IsHandleCreated || !WindowsBar) return false;
            var grid = _target as DataGridView;
            if (grid != null)
            {
                int count = grid.Rows.GetRowCount(DataGridViewElementStates.Visible);
                if (count == 0) return false;
                max = count - 1;
                page = Math.Max(1, grid.DisplayedRowCount(false));
                pos = Math.Max(0, grid.FirstDisplayedScrollingRowIndex);
                return true;
            }
            var si = new SCROLLINFO { cbSize = (uint)Marshal.SizeOf(typeof(SCROLLINFO)), fMask = 0x17 }; // SIF_ALL
            if (!GetScrollInfo(_target.Handle, 1, ref si)) return false;
            min = si.nMin; max = si.nMax; page = (int)si.nPage; pos = si.nPos;
            return true;
        }

        /// <summary>Bildlauf so, dass der Eintrag „value“ oben steht.</summary>
        internal void ScrollTo(int value, int pos)
        {
            if (!_target.IsHandleCreated || value == pos) return;
            var grid = _target as DataGridView;
            if (grid != null)
            {
                if (value >= 0 && value < grid.RowCount)
                {
                    try { grid.FirstDisplayedScrollingRowIndex = value; } catch { }
                }
                return;
            }
            var lv = _target as ListView;
            if (lv == null || lv.Items.Count == 0) return;
            int rowHeight = lv.Items[0].Bounds.Height;
            if (rowHeight <= 0) return;
            SendMessage(lv.Handle, 0x1014 /* LVM_SCROLL */, IntPtr.Zero, (IntPtr)((value - pos) * rowHeight));
        }

        /// <summary>Mausrad über Kopf oder Leiste: an die Liste weitergeben (dort gilt dieselbe Schrittweite).</summary>
        internal void ForwardWheel(ref Message m)
        {
            if (_target.IsHandleCreated) SendMessage(_target.Handle, m.Msg, m.WParam, m.LParam);
            m.Result = IntPtr.Zero;
        }
    }

    /// <summary>DataGridView, die zeigt, ob ihre senkrechte Leiste gerade sichtbar ist (für ListCard).</summary>
    internal sealed class ScrollGrid : DataGridView
    {
        public bool VBarVisible { get { return VerticalScrollBar != null && VerticalScrollBar.Visible; } }
    }

    /// <summary>
    /// Spaltenkopf der Karte: grau, oben mit den runden Ecken der Karte, Spaltennamen grau, aktive Sortierspalte dunkel mit
    /// Sortierpfeil (E70E aufsteigend, E70D absteigend); bei sortierbaren Listen beim Zeigen Hervorhebung mit grauem Pfeil.
    /// Ein Klick löst ColumnClick der Liste bzw. ColumnClicked aus.
    /// </summary>
    internal sealed class ListHeaderBar : Control
    {
        private readonly ListCard _card;
        private readonly float k;
        private int _hot = -1;
        private readonly ModernToolTip _tip = new ModernToolTip();
        private readonly Timer _tipTimer;
        private string _tipText;

        public ListHeaderBar(ListCard card, float scale)
        {
            _card = card;
            k = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            _tipTimer = new Timer { Interval = SystemInformation.MouseHoverTime + 100 };
            _tipTimer.Tick += (s, e) =>
            {
                _tipTimer.Stop();
                if (string.IsNullOrEmpty(_tipText) || IsDisposed) return;
                var p = PointToClient(Cursor.Position);
                _tip.ShowAt(_tipText, this, new Point(p.X, p.Y + Cursor.Current.Size.Height * 2 / 3));
            };
            Disposed += (s, e) => { _tipTimer.Dispose(); _tip.Dispose(); };
        }

        private int S(float v) { return (int)Math.Round(v * k); }

        private struct Col { public int X, Width; public string Text, Tip; public int Index; }

        private List<Col> Columns()
        {
            var list = new List<Col>();
            int x = _card.ListLeft - _card.ListHScroll;
            var lv = _card.Target as ListView;
            if (lv != null)
            {
                foreach (ColumnHeader c in lv.Columns)
                {
                    list.Add(new Col { X = x, Width = c.Width, Text = c.Text, Index = c.Index });
                    x += c.Width;
                }
                return list;
            }
            var grid = _card.Target as DataGridView;
            if (grid != null)
            {
                foreach (DataGridViewColumn c in grid.Columns)
                {
                    if (!c.Visible) continue;
                    list.Add(new Col { X = x, Width = c.Width, Text = c.HeaderText, Tip = c.ToolTipText, Index = c.Index });
                    x += c.Width;
                }
            }
            return list;
        }

        private bool Sortable { get { var lv = _card.Target as BufferedListView; return lv != null && lv.Sortable; } }

        private int SortColumn { get { var lv = _card.Target as BufferedListView; return lv != null && lv.Sortable ? lv.SortColumn : -1; } }

        private bool SortDescending { get { var lv = _card.Target as BufferedListView; return lv != null && lv.SortDescending; } }

        /// <summary>Spalten, die auf einen Klick reagieren, ohne dass die Liste sortierbar ist (z. B. „alle umschalten“).</summary>
        public Func<int, bool> CanClick;

        private bool IsClickable(int column) { return column >= 0 && (Sortable || (CanClick != null && CanClick(column))); }

        /// <summary>Klick auf eine anklickbare Spalte (Index der Spalte in der Liste); bei sortierbarer ListView zusätzlich ColumnClick.</summary>
        public event Action<int> ColumnClicked;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var cardParent = _card.Parent;
            g.Clear(cardParent != null ? cardParent.BackColor : Ui.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float r = 8 * k;
            var font = _card.Target.Font;
            using (var path = MonitorForm.Rounded(_card.Frame, r))
            {
                using (var b = new SolidBrush(Ui.Card)) g.FillPath(b, path);
                var oldClip = g.Clip;
                g.SetClip(path, CombineMode.Intersect);
                using (var b = new SolidBrush(ListCard.HeaderBack)) g.FillRectangle(b, 0, 0, Width, Height);
                g.SmoothingMode = SmoothingMode.Default;
                int left = 1, right = Width - 2;
                var cols = Columns();
                int sort = SortColumn;
                var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                string iconFont = MenuHelper.IconFont();
                using (var arrowFont = string.IsNullOrEmpty(iconFont) ? null : new Font(iconFont, 7.5f))
                {
                    for (int i = 0; i < cols.Count; i++)
                    {
                        var c = cols[i];
                        // letzte Spalte bis zum rechten Rand (wie die Zeilen)
                        int w = i == cols.Count - 1 ? Math.Max(c.Width, right - c.X) : c.Width;
                        var cell = Rectangle.FromLTRB(Math.Max(left, c.X), 0, Math.Min(right, c.X + w), Height - 1);
                        if (cell.Width <= 0) continue;
                        bool hot = c.Index == _hot && IsClickable(c.Index);
                        if (hot) using (var b = new SolidBrush(ListCard.HeaderHover)) g.FillRectangle(b, cell);
                        bool active = c.Index == sort;
                        // Titel linksbündig genau dort, wo der Inhalt der Spalte beginnt (globale Vorgabe vom 10.12.2026):
                        // Liste erste Spalte nach dem Akzent-Balken (6 + 4, Symbol bzw. Text), sonst 6; Tabelle wie der
                        // Innenabstand der Zellen (4). Dieselben Textflags wie in den Zeilen (mit dem Randzuschlag von Windows).
                        bool grid = _card.Target is DataGridView;
                        int tx = c.X + S(grid ? 4 : (c.Index == 0 ? 10 : 6));
                        int avail = c.X + w - S(6) - tx;
                        bool arrow = arrowFont != null && (active || (hot && Sortable));
                        int arrowW = arrow ? S(16) : 0;
                        var tr = new Rectangle(tx, 0, Math.Max(0, avail - arrowW), Height - 1);
                        g.SetClip(cell, CombineMode.Intersect);
                        TextRenderer.DrawText(g, c.Text, font, tr, active ? Ui.Text : Ui.Muted, flags);
                        if (arrow)
                        {
                            int textW = TextRenderer.MeasureText(g, c.Text, font, new Size(tr.Width, Height), flags | TextFormatFlags.NoPadding).Width;
                            var ar = new Rectangle(tx + Math.Min(textW, tr.Width) + S(4), 0, S(14), Height - 1);
                            char glyph = active && SortDescending ? '' : '';
                            TextRenderer.DrawText(g, glyph.ToString(), arrowFont, ar, active ? Ui.Text : Ui.Muted,
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                        }
                        g.SetClip(path, CombineMode.Replace);
                    }
                }
                using (var pen = new Pen(Ui.Border)) g.DrawLine(pen, 1, Height - 1, Width - 2, Height - 1);
                g.Clip = oldClip;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(Ui.Border)) g.DrawPath(pen, path);
            }
        }

        private int HitColumn(int x)
        {
            var cols = Columns();
            for (int i = 0; i < cols.Count; i++)
            {
                var c = cols[i];
                int w = i == cols.Count - 1 ? Math.Max(c.Width, Width - 2 - c.X) : c.Width;
                if (x >= c.X && x < c.X + w) return c.Index;
            }
            return -1;
        }

        private string TipOf(int index)
        {
            foreach (var c in Columns())
            {
                if (c.Index != index) continue;
                if (!string.IsNullOrEmpty(c.Tip)) return c.Tip;
                // sortierbare Liste mit eigener Reihenfolge: Hinweis auf Sortieren und Ziehen
                if (Sortable) return L.F("Nach „{0}“ sortieren (erneut klicken: umgekehrt). Die Reihenfolge lässt sich danach weiter per Ziehen ändern.", c.Text);
                return null;
            }
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hot = HitColumn(e.X);
            if (hot == _hot) return;
            _hot = hot;
            Cursor = IsClickable(hot) ? Cursors.Hand : Cursors.Default;
            Invalidate();
            _tip.Hide(this);
            _tipTimer.Stop();
            _tipText = hot >= 0 ? TipOf(hot) : null;
            if (!string.IsNullOrEmpty(_tipText)) _tipTimer.Start();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hot = -1;
            _tipTimer.Stop();
            _tip.Hide(this);
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            _tipTimer.Stop();
            _tip.Hide(this);
            if (e.Button != MouseButtons.Left) return;
            int col = HitColumn(e.X);
            if (!IsClickable(col)) return;
            var lv = _card.Target as BufferedListView;
            if (lv != null && lv.Sortable) lv.ClickColumn(col);
            var h = ColumnClicked;
            if (h != null) h(col);
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x20A) { _card.ForwardWheel(ref m); return; }
            base.WndProc(ref m);
        }
    }

    /// <summary>
    /// Schmale Bildlaufleiste wie in Windows 11: nur der abgerundete Schieber (3 × Skalierung, beim Überfahren 6), ohne Bahn
    /// und Pfeile. Stand und Seitengröße kommen von der Liste (ListCard.State); Ziehen, Klick neben den Schieber
    /// (seitenweise) und Mausrad. Sichtbar ist der Schieber nur, wenn es etwas zu scrollen gibt.
    /// </summary>
    internal sealed class SlimScrollBar : Control
    {
        private readonly ListCard _card;
        private readonly float k;
        private int _min, _max, _page, _pos;
        private bool _active, _hover, _drag;
        private int _dragY, _dragPos;

        public SlimScrollBar(ListCard card, float scale)
        {
            _card = card;
            k = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            BackColor = Ui.Card;
        }

        private int S(float v) { return (int)Math.Round(v * k); }

        private bool Active { get { return _active && _page > 0 && _max - _min + 1 > _page; } }

        /// <summary>Stand der Liste übernehmen; nur bei Änderung neu zeichnen.</summary>
        public void Sync()
        {
            int min, max, page, pos;
            bool active = _card.State(out min, out max, out page, out pos);
            if (active == _active && min == _min && max == _max && page == _page && pos == _pos) return;
            _active = active; _min = min; _max = max; _page = page; _pos = pos;
            Invalidate();
        }

        private Rectangle Track { get { return new Rectangle(0, S(2), Width, Math.Max(0, Height - S(4))); } }

        private Rectangle Thumb
        {
            get
            {
                var t = Track;
                int total = _max - _min + 1;
                int h = Math.Min(t.Height, Math.Max(S(24), (int)((long)t.Height * _page / Math.Max(1, total))));
                int range = Math.Max(1, total - _page);
                int y = t.Y + (int)((long)(t.Height - h) * Math.Max(0, Math.Min(range, _pos - _min)) / range);
                int w = _hover || _drag ? S(6) : S(3);
                return new Rectangle(Width - S(3) - w, y, w, h);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Ui.Card);
            if (!Active) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = Thumb;
            using (var path = MonitorForm.Rounded(new RectangleF(r.X, r.Y, r.Width, r.Height), r.Width / 2f))
            using (var b = new SolidBrush(_hover || _drag ? Ui.Muted : Color.FromArgb(160, Ui.Muted)))
                g.FillPath(b, path);
        }

        private void ScrollTo(int value)
        {
            if (!Active) return;
            value = Math.Max(_min, Math.Min(value, _max - _page + 1));
            if (value == _pos) return;
            _card.ScrollTo(value, _pos);
            Sync();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Active) return;
            var t = Thumb;
            if (e.Y >= t.Top && e.Y < t.Bottom) { _drag = true; _dragY = e.Y; _dragPos = _pos; Capture = true; Invalidate(); }
            else ScrollTo(_pos + (e.Y < t.Top ? -_page : _page));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_drag) return;
            int free = Track.Height - Thumb.Height;
            if (free <= 0) return;
            ScrollTo(_dragPos + (int)Math.Round((double)(e.Y - _dragY) * (_max - _min + 1 - _page) / free));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_drag) return;
            _drag = false;
            Capture = false;
            _hover = ClientRectangle.Contains(e.Location);
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (_drag && !Capture) { _drag = false; Invalidate(); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x20A) { _card.ForwardWheel(ref m); return; }
            base.WndProc(ref m);
        }
    }
}
