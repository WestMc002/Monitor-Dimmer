// Monitor Dimmer – Bausteine der Oberfläche im Windows-11-Stil (Kopf, Karten, Footer, Info-Fenster)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MonitorDimmer
{
    /// <summary>Gemeinsame Farben und Hilfen für das moderne Fensterdesign (Stil wie "Fensterpositionen").</summary>
    internal static class Ui
    {
        public static Color Back { get { return Theme.Map(Color.FromArgb(243, 243, 243)); } }
        public static Color Card { get { return Theme.Map(Color.White); } }
        public static Color Border { get { return Theme.Map(Color.FromArgb(229, 229, 229)); } }
        public static Color Text { get { return Theme.Map(Color.FromArgb(27, 27, 27)); } }
        public static Color Muted { get { return Theme.Map(Color.FromArgb(97, 97, 97)); } }
        // Akzentfarbe: Windows-Akzentfarbe (Einstellungen > Personalisierung > Farben) oder festes Blau
        public static Color Primary { get { var p = Accent.Palette; return p != null ? (Theme.Dark ? p[1] : p[4]) : Color.FromArgb(37, 99, 235); } }
        public static Color PrimaryHover { get { var p = Accent.Palette; return p != null ? (Theme.Dark ? p[2] : p[5]) : Color.FromArgb(29, 78, 216); } }
        public static Color PrimaryDown { get { var p = Accent.Palette; return p != null ? (Theme.Dark ? p[3] : p[6]) : Color.FromArgb(30, 64, 175); } }
        /// <summary>Schrift auf dem Akzent-Knopf: weiß, bei hellen Akzentfarben dunkel.</summary>
        public static Color PrimaryText { get { return Accent.Luminance(Primary) > 0.5 ? Color.FromArgb(20, 20, 20) : Color.White; } }
        /// <summary>Akzentfarbe für Schrift und Symbole (Versionsnummer, Link, "i", "?").</summary>
        public static Color AccentText
        {
            get
            {
                var p = Accent.Palette;
                if (p == null) return Theme.Map(Color.FromArgb(29, 78, 216));
                return Theme.Dark ? p[1] : p[5];
            }
        }
        public static Color NavSelected { get { return Theme.Map(Color.FromArgb(234, 234, 234)); } }
        public static Color Hover { get { return Theme.Map(Color.FromArgb(246, 246, 246)); } }
        public static Color Down { get { return Theme.Map(Color.FromArgb(236, 236, 236)); } }
        public static Color Disabled { get { return Theme.Map(Color.FromArgb(157, 157, 157)); } }
        public static Color InfoBack
        {
            get
            {
                var p = Accent.Palette;
                return p != null ? Accent.Mix(p[3], Back, Theme.Dark ? 0.20 : 0.10) : Theme.Map(Color.FromArgb(231, 240, 252));
            }
        }
        public static Color InfoBorder
        {
            get
            {
                var p = Accent.Palette;
                return p != null ? Accent.Mix(p[3], Back, Theme.Dark ? 0.42 : 0.30) : Theme.Map(Color.FromArgb(190, 210, 240));
            }
        }
        public static Color PillText { get { return AccentText; } }
        // Windows-11-Statusfarben (Erfolg, Fehler) für hell und dunkel
        public static Color Green { get { return Theme.Dark ? Color.FromArgb(108, 203, 95) : Color.FromArgb(15, 123, 15); } }
        public static Color Red { get { return Theme.Dark ? Color.FromArgb(255, 153, 164) : Color.FromArgb(196, 43, 28); } }
        /// <summary>Warnfarbe (orange) wie in den anderen Programmen (WindowGrid 1.105).</summary>
        public static Color Orange { get { return Theme.Dark ? Color.FromArgb(252, 140, 50) : Color.FromArgb(202, 80, 16); } }

        public static float Scale(Control c)
        {
            using (var g = c.CreateGraphics()) return g.DpiX / 96f;
        }

        public static string Version
        {
            get { return AppInfo.Version; }
        }

        /// <summary>Angezeigte Version: nur Haupt.Neben (z. B. 2.93); die volle Nummer bleibt in der Dateiversion und im Tooltip des Info-Fensters.</summary>
        public static string DisplayVersion
        {
            get { return ShortVersion(AppInfo.Version); }
        }

        /// <summary>"2.93.2026.1206" → "2.93"; kurze Nummern bleiben unverändert (Referenz Wake on LAN 1.114).</summary>
        public static string ShortVersion(string version)
        {
            var parts = (version ?? "").Split('.');
            return parts.Length > 2 ? parts[0] + "." + parts[1] : version ?? "";
        }

        /// <summary>Großes Programm-Icon (aus Resources\MonitorDimmer.ico, sonst aus der exe).</summary>
        public static Image AppIcon(int size)
        {
            try
            {
                string p = Path.Combine(Application.StartupPath, "Resources", "MonitorDimmer.ico");
                bool missing; // Programmordner im Netzwerk oder hinter einer Verknüpfung: nicht von selbst lesen
                if (ActionSeal.SafeToTouch(p, out missing) && !missing && File.Exists(p))
                    using (var ico = new Icon(p, size, size)) return ico.ToBitmap();
                using (var ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
                    return new Bitmap(ico.ToBitmap(), size, size);
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>Kopfbereich: Programm-Icon, Titel, Versions-Plakette, Unterzeile; rechts optional ein Knopf.</summary>
    internal sealed class HeaderPanel : Panel
    {
        private readonly float k;
        private readonly Image _icon;
        public string Title;
        public string Subtitle;
        private RectangleF _pill;
        private bool _pillHover;

        public HeaderPanel(string title, string subtitle, float scale)
        {
            Title = title;
            Subtitle = subtitle;
            k = scale;
            _icon = Ui.AppIcon(64);
            Dock = DockStyle.Top;
            Height = (int)(108 * k);
            BackColor = Ui.Back;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        /// <summary>Knopf rechts oben (z. B. "Ordner öffnen").</summary>
        public void SetRight(Control c)
        {
            c.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            Controls.Add(c);
            Layout += (s, e) => c.Location = new Point(Width - c.Width - (int)(28 * k), (int)(32 * k));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Ui.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            // Einheitlicher Kopf (globale Vorgabe, Referenz Wake on LAN): Icon links, daneben Name und Untertitel als Block
            // mittig zum Icon; Name mit denselben Flags gemessen und gezeichnet (NoPadding), damit der Abstand zur Plakette stimmt
            int x = (int)(28 * k), iconTop = (int)(28 * k), icon = (int)(52 * k);
            if (_icon != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(_icon, x, iconTop, icon, icon);
            }
            int tx = x + icon + (int)(18 * k);
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            using (var fTitle = new Font("Segoe UI Semibold", 17f))
            using (var fSub = new Font("Segoe UI", 10f))
            using (var fPill = new Font("Segoe UI", 10.5f * k, GraphicsUnit.Pixel))
            {
                var ts = TextRenderer.MeasureText(g, Title, fTitle, Size.Empty, flags);
                var ss = string.IsNullOrEmpty(Subtitle) ? Size.Empty : TextRenderer.MeasureText(g, Subtitle, fSub, Size.Empty, flags);
                int gap = ss.Height > 0 ? (int)(4 * k) : 0;
                int top = iconTop + (icon - ts.Height - gap - ss.Height) / 2;
                TextRenderer.DrawText(g, Title, fTitle, new Point(tx, top), Ui.Text, flags);
                if (ss.Height > 0) TextRenderer.DrawText(g, Subtitle, fSub, new Point(tx + (int)(1 * k), top + ts.Height + gap), Ui.Muted, flags);

                // Versions-Plakette: 12 neben dem Namen, Höhe 21, Schrift 10,5 px, Innenabstand je 8,
                // senkrecht mittig zum Namen, Text mittig; Klick öffnet das Info-Fenster
                string v = "Version " + Ui.DisplayVersion;
                var vs = TextRenderer.MeasureText(g, v, fPill, Size.Empty, flags);
                int ph = (int)Math.Round(21 * k), pw = vs.Width + (int)Math.Round(16 * k);
                var r = new Rectangle(tx + ts.Width + (int)Math.Round(12 * k), top + (ts.Height - ph) / 2, pw, ph);
                _pill = r;
                using (var p = MonitorForm.Rounded(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), (r.Height - 1) / 2f))
                {
                    using (var b = new SolidBrush(_pillHover ? Ui.InfoBorder : Ui.InfoBack)) g.FillPath(b, p);
                    using (var pen = new Pen(Ui.InfoBorder)) g.DrawPath(pen, p);
                }
                TextRenderer.DrawText(g, v, fPill, r, Ui.PillText, flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = _pill.Contains(e.Location);
            if (h != _pillHover) { _pillHover = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_pillHover) { _pillHover = false; Cursor = Cursors.Default; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _pill.Contains(e.Location)) { if (!MainWindow.ShowInfoFrom(this)) AboutDialog.ShowFor(FindForm()); }
            base.OnMouseClick(e);
        }
    }

    /// <summary>Weiße Karte mit abgerundeten Ecken und feinem Rahmen.</summary>
    internal sealed class CardPanel : Panel
    {
        private readonly float k;

        public CardPanel(float scale)
        {
            k = scale;
            BackColor = Ui.Card;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Padding = new Padding((int)(24 * k), (int)(18 * k), (int)(24 * k), (int)(18 * k));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var p = MonitorForm.Rounded(r, 8 * k))
            {
                using (var b = new SolidBrush(Ui.Card)) g.FillPath(b, p);
                using (var pen = new Pen(Ui.Border)) g.DrawPath(pen, p);
            }
        }
    }

    /// <summary>Hellblauer Hinweisbalken mit "i"-Symbol.</summary>
    internal sealed class InfoBanner : Panel
    {
        private readonly float k;
        private readonly Label _label;

        public InfoBanner(string text, float scale)
        {
            k = scale;
            BackColor = Ui.InfoBack;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Padding = new Padding((int)(56 * k), (int)(12 * k), (int)(20 * k), (int)(12 * k));
            _label = new Label { Dock = DockStyle.Fill, Text = text, ForeColor = Ui.Text, BackColor = Color.Transparent, Font = new Font("Segoe UI", 9.5f) };
            Controls.Add(_label);
            int lines = text.Split('\n').Length;
            Height = (int)((24 + lines * 22) * k);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var p = MonitorForm.Rounded(r, 8 * k))
            {
                using (var b = new SolidBrush(Ui.InfoBack)) g.FillPath(b, p);
                using (var pen = new Pen(Ui.InfoBorder)) g.DrawPath(pen, p);
            }
            float d = 18 * k, cx = 24 * k, cy = Height / 2f;
            var blue = Ui.AccentText;
            using (var pen = new Pen(blue, 1.4f * k)) g.DrawEllipse(pen, cx - d / 2, cy - d / 2, d, d);
            using (var f = new Font("Segoe UI Semibold", 8f))
                TextRenderer.DrawText(g, "i", f, new Rectangle((int)(cx - d / 2), (int)(cy - d / 2), (int)d, (int)d), blue,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>Art einer Meldung in der Statuszeile („Design › Info- und Statuszeilen“).</summary>
    internal enum StatusKind { Info, Success, Warning, Error }

    /// <summary>
    /// Info- und Statuszeile (ab 2.103, Regel „Info- und Statuszeilen“ vom 21.12.2026, Referenz RDP Pilot 1.79, InfoBar):
    /// runde Ecken 4 × Skalierung, Fläche 8 % und Rand 28 % der Statusfarbe auf der Fensterfarbe, links das Symbol aus
    /// Segoe Fluent Icons (Erfolg Haken grün, Hinweis Info in Akzentfarbe, Warnung orange, Fehler rot), Text in der
    /// Oberflächenschrift (Segoe UI Variable Text 10,5 pt), senkrecht mittig. Die Zeile bleibt einzeilig, langer Text wird
    /// mit „…“ gekürzt und steht dann ganz im Tooltip. Nur Eingabehinweise in kleinen Dialogen (TwoLines) dürfen
    /// zweizeilig sein (Ausnahme „Eingabehinweise“, 21.12.2026). Ohne Text bleibt die Fläche leer. Das Ausblenden von
    /// Erfolgsmeldungen nach 5 s regelt das Fenster.
    /// </summary>
    internal sealed class StatusLine : Control
    {
        private readonly float k;
        private StatusKind _kind = StatusKind.Info;
        private readonly ModernToolTip _tip = new ModernToolTip();
        private string _tipText;
        private static Font s_font;

        public StatusLine(float scale)
        {
            k = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            Text = "";
        }

        public StatusKind Kind { get { return _kind; } }

        /// <summary>Darf zweizeilig umbrechen (nur Eingabehinweise in kleinen Dialogen, Höhe dafür vorsehen).</summary>
        public bool TwoLines { get; set; }

        /// <summary>Oberflächenschrift: Segoe UI Variable Text 10,5 pt (Windows 11), sonst Segoe UI.</summary>
        internal static Font UiFont
        {
            get
            {
                if (s_font != null) return s_font;
                var f = new Font("Segoe UI Variable Text", 10.5f);
                if (f.Name != "Segoe UI Variable Text") { f.Dispose(); f = new Font("Segoe UI", 10.5f); }
                return s_font = f;
            }
        }

        public void SetMessage(string text, StatusKind kind)
        {
            _kind = kind;
            Text = text ?? "";
            UpdateTip();
            Invalidate();
        }

        internal static Color KindColor(StatusKind kind)
        {
            switch (kind)
            {
                case StatusKind.Success: return Ui.Green;
                case StatusKind.Warning: return Ui.Orange;
                case StatusKind.Error: return Ui.Red;
                default: return Ui.AccentText;
            }
        }

        private static char Glyph(StatusKind kind)
        {
            switch (kind)
            {
                case StatusKind.Success: return MenuHelper.Completed; // Haken im Kreis
                case StatusKind.Warning: return MenuHelper.Warning;   // Warndreieck
                case StatusKind.Error: return '\uEA39';               // Kreuz im Kreis
                default: return MenuHelper.Info;
            }
        }

        private int Pad { get { return (int)Math.Round(10 * k); } }
        private int IconSize { get { return (int)Math.Round(11f * 96f / 72f * k); } } // 11 pt wie die übrigen Statussymbole

        private Rectangle TextArea
        {
            get
            {
                int x = Pad + IconSize + (int)Math.Round(8 * k);
                return new Rectangle(x, 0, Math.Max(0, Width - x - Pad), Height);
            }
        }

        private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Left;

        /// <summary>Passt der Text ganz hinein? Einzeilig bzw. (TwoLines) umbrochen in höchstens zwei Zeilen und in die
        /// Fläche abzüglich Rand; sonst wird einzeilig mit „…“ gekürzt.</summary>
        private bool Fits(Graphics g, out int height)
        {
            var area = TextArea;
            height = 0;
            if (area.Width <= 0) return false;
            if (!TwoLines)
            {
                var one = TextRenderer.MeasureText(g, Text, UiFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                height = one.Height;
                return one.Width <= area.Width;
            }
            int line = TextRenderer.MeasureText(g, "Ag", UiFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height;
            height = TextRenderer.MeasureText(g, Text, UiFont, new Size(area.Width, int.MaxValue), Wrap).Height;
            return height <= 2 * line && height <= Height - (int)Math.Round(4 * k);
        }

        private void UpdateTip()
        {
            string tip = null;
            if (Text.Length > 0 && IsHandleCreated)
            {
                int h;
                using (var g = CreateGraphics())
                    if (!Fits(g, out h)) tip = Text;
            }
            if (tip == _tipText) return;
            _tipText = tip;
            _tip.SetToolTip(this, tip);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateTip();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UpdateTip();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color back = Parent != null ? Parent.BackColor : Ui.Back;
            g.Clear(back);
            if (string.IsNullOrEmpty(Text)) return;
            Color c = KindColor(_kind);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = MonitorForm.Rounded(r, 4 * k))
            using (var fill = new SolidBrush(MonitorForm.Lerp(back, c, 0.08f)))
            using (var pen = new Pen(MonitorForm.Lerp(back, c, 0.28f)))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            int gs = IconSize;
            using (var img = MenuHelper.Glyph(Glyph(_kind), c, gs))
                if (img != null) g.DrawImage(img, Pad, (Height - gs) / 2, gs, gs);
            var area = TextArea;
            int h;
            if (Fits(g, out h))
            {
                area.Y = (Height - h) / 2;
                area.Height = h + 1;
                TextRenderer.DrawText(g, Text, UiFont, area, Ui.Text, Wrap);
            }
            else
            {
                TextRenderer.DrawText(g, Text, UiFont, area, Ui.Text, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Left);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Knopfarten nach „Design › Einstellungsseiten › Knopfgröße und Aussehen“ (21.12.2026, ab 2.106).</summary>
    internal enum ButtonKind
    {
        /// <summary>Knopfpaare unten und in Dialogen („Abbrechen“/„Speichern“, Rückfragen): 120 × 36, Segoe UI Variable Text
        /// 10,5 pt halbfett, Symbol 16 × 16 mit 8 Abstand, Symbol und Text zusammen mittig.</summary>
        Footer,
        /// <summary>Knopfleiste unter einer Liste: Höhe 36, Breite nach Text mit 16 Rand je Seite, mindestens 120, Symbol links;
        /// ohne Text quadratisch 36 × 36.</summary>
        Bar,
        /// <summary>Knopf in einer Kartenzeile (z. B. „Jetzt prüfen“): Höhe 32, mindestens 96 breit, 12 Rand je Seite, Text 10 pt;
        /// ohne Text 32 × 32 (Symbolknopf in Listenzeilen).</summary>
        Row
    }

    /// <summary>Runder Knopf mit Symbol. Primary = Akzentfarbe mit weißem Text, sonst weiß (Dunkelmodus Kartenfarbe) mit
    /// dünnem Rand, Ecken 4. Nicht verfügbar: Text und Symbol grau, Rand und Größe bleiben. Ohne Text ein quadratischer
    /// Symbolknopf (Symbol 12 pt).</summary>
    internal sealed class ModernButton : Button
    {
        private readonly float k;
        private bool _hover, _down;
        public bool Primary;
        public char Glyph;
        private ButtonKind _kind = ButtonKind.Footer;
        private int _heightUnits, _minWidthUnits = -1;
        private bool _chevron, _menuArrow;
        private static Font s_footerFont, s_rowFont;

        /// <summary>Knopfart (Größe, Schrift und Ränder); Standard Footer.</summary>
        public ButtonKind Kind { get { return _kind; } set { _kind = value; ApplyFont(); UpdateSize(); } }
        /// <summary>Feste Höhe in Einheiten (0 = nach der Knopfart: 36 bzw. 32; am 21.12.2026 von 42 über 40 auf 36 geändert);
        /// z. B. so hoch wie ein Eingabefeld daneben.</summary>
        public int HeightUnits { get { return _heightUnits > 0 ? _heightUnits : _kind == ButtonKind.Row ? 32 : 36; } set { _heightUnits = value; UpdateSize(); } }
        /// <summary>Mindestbreite in Einheiten (Standard nach der Knopfart: 120 bzw. 96).</summary>
        public int MinWidthUnits { get { return _minWidthUnits >= 0 ? _minWidthUnits : _kind == ButtonKind.Row ? 96 : 120; } set { _minWidthUnits = value; UpdateSize(); } }
        /// <summary>Auswahlfeld im Windows-11-Stil: Text links, Chevron (E70D) rechts (Referenz Wake on LAN, ModernButton.DropDown).</summary>
        public bool Chevron { get { return _chevron; } set { _chevron = value; UpdateSize(); } }
        /// <summary>Grund, warum der Knopf nicht verfügbar ist (Tooltip über der Knopfleiste, siehe ButtonRow.Fit).</summary>
        public string DisabledReason;
        /// <summary>Knopf mit Menü in einer Knopfleiste: kleiner Pfeil (E70D) rechts vom Text.</summary>
        public bool MenuArrow { get { return _menuArrow; } set { _menuArrow = value; UpdateSize(); } }

        public ModernButton(string text, char glyph, bool primary, float scale)
        {
            k = scale;
            Text = text;
            Glyph = glyph;
            Primary = primary;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            ApplyFont();
            Cursor = Cursors.Hand;
            Margin = new Padding(0, 0, (int)(10 * k), 0);
            AutoSize = false;
            UpdateSize();
        }

        private static Font Make(string family, string fallback, float size)
        {
            var f = new Font(family, size);
            if (f.Name == family) return f;
            f.Dispose();
            return new Font(fallback, size);
        }

        /// <summary>Segoe UI Variable Text 10,5 pt halbfett (Footer, Leiste) bzw. 10 pt (Kartenzeile); ohne die Schrift Segoe UI.</summary>
        private void ApplyFont()
        {
            if (_kind == ButtonKind.Row) Font = s_rowFont ?? (s_rowFont = Make("Segoe UI Variable Text", "Segoe UI", 10f));
            else Font = s_footerFont ?? (s_footerFont = Make("Segoe UI Variable Text Semibold", "Segoe UI Semibold", 10.5f));
        }

        private int U(float units) { return (int)Math.Round(units * k); }
        private bool IconOnly { get { return string.IsNullOrEmpty(Text); } }
        // Symbol in allen Knöpfen 16 × 16 („Symbolgröße und Lage“, 21.12.2026)
        private int GlyphSize { get { return U(16); } }
        private int Pad { get { return _kind == ButtonKind.Row ? U(12) : U(16); } }
        private int ArrowSize { get { return U(10); } }

        /// <summary>Breite von Symbol, Text und Pfeil zusammen (ohne Rand). Immer mit Graphics messen: Ohne wird NoPadding nicht
        /// beachtet, die Breite ist zu groß und der Inhalt sitzt links der Mitte (Regel „Symbolgröße und Lage“, 22.12.2026).</summary>
        private int ContentWidth(Graphics g, out int tw)
        {
            tw = IconOnly ? 0 : TextRenderer.MeasureText(g, Text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            int w = tw;
            if (Glyph != '\0') w += GlyphSize + (IconOnly ? 0 : U(8));
            if (_menuArrow && !IconOnly) w += U(8) + ArrowSize;
            return w;
        }

        public void UpdateSize()
        {
            if (k <= 0) return;
            int h = U(HeightUnits);
            if (IconOnly && !_chevron) { Size = new Size(h, h); return; } // Symbolknopf: quadratisch, so hoch wie die Leiste bzw. das Feld
            int tw, cw;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) cw = ContentWidth(g, out tw); // Bildschirm: der Knopf hat noch kein Handle
            int w = cw + 2 * Pad + (_chevron ? U(12) + U(12) : 0);
            Size = new Size(Math.Max(w, U(MinWidthUnits)), h);
        }

        /// <summary>
        /// Symbol aus Segoe Fluent Icons in 12 pt (16 Einheiten) in das Feld zeichnen, nach dem sichtbaren Bild mittig
        /// (nicht auf die Grundlinie des Textes), damit es genau auf der Knopfmitte sitzt („Symbolgröße und Lage“).
        /// MenuHelper.Glyph zeichnet die Schrift mit 78 % der Bildgröße; daher ein größeres Bild, mittig über dem Feld.
        /// </summary>
        private static void DrawGlyph(Graphics g, char c, Color color, Rectangle box)
        {
            int size = (int)Math.Ceiling(box.Height / 0.78f);
            using (var img = MenuHelper.Glyph(c, color, size))
                if (img != null)
                    g.DrawImage(img, box.Left + (box.Width - size) / 2, box.Top + (box.Height - size) / 2, size, size);
        }

        /// <summary>Knopfpaar gleich breit (bei längerem Text werden beide breiter).</summary>
        public static void SameWidth(params ModernButton[] buttons)
        {
            int w = 0;
            foreach (var b in buttons) { b.UpdateSize(); w = Math.Max(w, b.Width); }
            foreach (var b in buttons) b.Width = w;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            UpdateSize();
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fill, text, border;
            if (Primary && Enabled)
            {
                fill = _down ? Ui.PrimaryDown : _hover ? Ui.PrimaryHover : Ui.Primary;
                text = Ui.PrimaryText;
                border = fill;
            }
            else
            {
                fill = !Enabled ? Ui.Card : _down ? Ui.Down : _hover ? Ui.Hover : Ui.Card;
                text = Enabled ? Ui.Text : Ui.Disabled;
                border = Ui.Border;
            }
            using (var p = MonitorForm.Rounded(r, 4 * k))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                using (var pen = new Pen(border)) g.DrawPath(pen, p);
            }

            int tw, cw = ContentWidth(g, out tw);
            int x = _chevron ? U(12) : (Width - cw) / 2;
            if (_chevron)
            {
                int cs = U(12);
                using (var chev = MenuHelper.Glyph('\uE70D', Enabled ? Ui.Muted : Ui.Disabled, cs))
                    if (chev != null) g.DrawImage(chev, Width - U(12) - cs, (Height - cs) / 2, cs, cs);
            }
            if (Glyph != '\0')
            {
                int gs = GlyphSize;
                DrawGlyph(g, Glyph, text, new Rectangle(x, (Height - gs) / 2, gs, gs));
                x += gs + (IconOnly ? 0 : U(8));
            }
            if (!IconOnly)
            {
                TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, tw + 2, Height), text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                x += tw;
            }
            if (_menuArrow && !IconOnly)
            {
                int a = ArrowSize;
                using (var arrow = MenuHelper.Glyph('\uE70D', text, a))
                    if (arrow != null) g.DrawImage(arrow, x + U(8), (Height - a) / 2, a, a);
            }
        }
    }

    /// <summary>Fußzeile unten im Fenster: links Copyright, rechts GS-Logo mit Name und Website (anklickbar).</summary>
    internal sealed class SignatureFooter : Panel
    {
        public const string Url = "https://www.westmc002.de";
        private const string Name1 = "Günther Schoder";
        private const string Name2 = "www.westmc002.de";
        private static Image _logo;
        private static bool _logoLoaded;
        private readonly float k;
        private Rectangle _link;
        private bool _hover;

        public SignatureFooter(float scale)
        {
            k = scale;
            Dock = DockStyle.Bottom;
            Height = (int)(64 * k);
            BackColor = Ui.Back;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        /// <summary>Resources\GS-Logo.png (fehlt die Datei, steht nur der Text da).</summary>
        public static Image Logo
        {
            get
            {
                if (_logoLoaded) return _logo;
                _logoLoaded = true;
                try
                {
                    string p = Path.Combine(Application.StartupPath, "Resources", "GS-Logo.png");
                    bool missing;
                    if (ActionSeal.SafeToTouch(p, out missing) && !missing && File.Exists(p))
                        using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var img = Image.FromStream(fs))
                            _logo = new Bitmap(img);
                    else
                        // Fallback: von Erstellen.bat in die EXE eingebettetes Logo
                        using (var rs = typeof(Ui).Assembly.GetManifestResourceStream("GS-Logo.png"))
                            if (rs != null) using (var img = Image.FromStream(rs)) _logo = new Bitmap(img);
                }
                catch { _logo = null; }
                return _logo;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            int pad = (int)(28 * k);
            int right = Width - pad;
            using (var f1 = new Font("Segoe UI Semibold", 9.5f))
            using (var f2 = new Font("Segoe UI", 9f, _hover ? FontStyle.Underline : FontStyle.Regular))
            using (var f3 = new Font("Segoe UI", 9f))
            {
                var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
                var s1 = TextRenderer.MeasureText(g, Name1, f1, Size.Empty, flags);
                var s2 = TextRenderer.MeasureText(g, Name2, f2, Size.Empty, flags);
                int tw = Math.Max(s1.Width, s2.Width);
                // Zeilen überlappen: die NoPadding-Höhe enthält Leerraum für Ober- und Unterlängen, sonst wirkt der
                // Textblock höher als das Logo. Abgestuft (globale Vorgabe Footer): 100 % 1 px, 125 % 2 px, ab 150 % 3 × Skalierung
                int gap = k >= 1.5 ? -(int)Math.Round(3 * k) : (k >= 1.25 ? -2 : -1);
                int th = s1.Height + gap + s2.Height;
                int top = (Height - th) / 2;
                int tx = right - tw;
                TextRenderer.DrawText(g, Name1, f1, new Point(tx, top), Ui.Text, flags);
                int y2 = top + s1.Height + gap;
                TextRenderer.DrawText(g, Name2, f2, new Point(tx, y2), _hover ? Ui.AccentText : Ui.Muted, flags);
                _link = new Rectangle(tx, top, tw, th);

                var logo = Logo;
                if (logo != null)
                {
                    int lh = (int)(26 * k);
                    int lw = logo.Width * lh / Math.Max(1, logo.Height);
                    var r = new Rectangle(tx - (int)(10 * k) - lw, (Height - lh) / 2, lw, lh);
                    g.DrawImage(logo, r);
                    _link = Rectangle.Union(_link, r);
                }

                string left = "© " + DateTime.Now.Year + " · Monitor Dimmer";
                var s3 = TextRenderer.MeasureText(g, left, f3, Size.Empty, flags);
                TextRenderer.DrawText(g, left, f3, new Point(pad, (Height - s3.Height) / 2), Ui.Muted, flags);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = _link.Contains(e.Location);
            if (h != _hover) { _hover = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hover) { _hover = false; Cursor = Cursors.Default; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _link.Contains(e.Location))
            {
                UserStarter.OpenUrl(Url); // mit Adminrechten den Browser trotzdem normal starten
            }
            base.OnMouseClick(e);
        }
    }

    /// <summary>"Info über Monitor Dimmer": großes GS-Logo, Version, Eckdaten, Anleitung/Sicherungen.</summary>
    /// <summary>Schalter wie in den Windows-11-Einstellungen (Referenz Wake on LAN).</summary>
    internal sealed class ModernCheck : Control
    {
        private readonly float k;
        private bool _checked, _hover;
        public event EventHandler CheckedChanged;

        public ModernCheck(string text, float scale)
        {
            k = scale;
            Text = text;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            Font = new Font("Segoe UI", 9.5f);
            Cursor = Cursors.Hand;
            TabStop = true;
            UpdateSize();
        }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        private void UpdateSize()
        {
            int tw = TextRenderer.MeasureText(Text, Font).Width;
            Size = new Size(tw + (int)(60 * k), (int)(32 * k));
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if (k > 0) UpdateSize(); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { Focus(); Checked = !Checked; }
            base.OnMouseClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) { Checked = !Checked; e.Handled = true; }
            base.OnKeyDown(e);
        }

        /// <summary>Schalter wie in den Windows-11-Einstellungen (und in Sync Pilot): Text links, Schalter rechts.</summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float tw = 40 * k, th = 20 * k;
            var track = new RectangleF(Width - tw - 2 * k, (Height - th) / 2f, tw, th);
            using (var p = MonitorForm.Rounded(track, th / 2f))
            {
                if (_checked)
                {
                    using (var b = new SolidBrush(!Enabled ? Ui.Disabled : _hover ? Ui.PrimaryHover : Ui.Primary)) g.FillPath(b, p);
                }
                else
                {
                    using (var b = new SolidBrush(_hover && Enabled ? Ui.Hover : Ui.Card)) g.FillPath(b, p);
                    using (var pen = new Pen(Enabled ? Ui.Muted : Ui.Disabled, 1f * k)) g.DrawPath(pen, p);
                }
            }
            float d = (_hover && Enabled ? 14 : 12) * k;
            float kx = _checked ? track.Right - 4 * k - d : track.X + 4 * k, ky = track.Y + (th - d) / 2f;
            using (var b = new SolidBrush(_checked ? (Enabled ? Ui.PrimaryText : Ui.Card) : (Enabled ? Ui.Muted : Ui.Disabled)))
                g.FillEllipse(b, kx, ky, d, d);
            if (Focused && ShowKeyboardCues)
                using (var pen = new Pen(Ui.Text, 1f) { DashStyle = DashStyle.Dot })
                    g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(g, Text, Font, new Rectangle((int)(2 * k), 0, (int)(track.X - 12 * k), Height), Enabled ? Ui.Text : Ui.Disabled,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>Eintrag der Navigation links (Referenz Wake on LAN).</summary>
    internal sealed class NavButton : Button
    {
        private readonly float k;
        private bool _hover, _down, _selected;
        public char Glyph;
        /// <summary>Nur Symbol, kleiner und ohne Auswahl-Markierung (Stecknadel).</summary>
        public bool IconOnly;

        public NavButton(string text, char glyph, float scale)
        {
            k = scale;
            Text = text;
            Glyph = glyph;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Font = new Font("Segoe UI", 9.5f);
            Cursor = Cursors.Hand;
            Height = (int)(40 * k);
            if (text.Length > 0) AccessibleName = text;
        }

        public bool Selected
        {
            get { return _selected; }
            set { if (_selected != value) { _selected = value; Invalidate(); } }
        }

        protected override bool ShowFocusCues { get { return false; } }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color back = Parent != null ? Parent.BackColor : Ui.Back;
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = _selected && !IconOnly ? Ui.NavSelected : _down ? Ui.Down : _hover ? Ui.Hover : back;
            Color text = Enabled ? Ui.Text : Ui.Disabled;
            if (fill != back)
                using (var p = MonitorForm.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 5 * k))
                using (var b = new SolidBrush(fill)) g.FillPath(b, p);

            // Symbolgrößen wie bei Sync Pilot und Wake on LAN: Einträge und ☰ 14 pt, Stecknadel 12 pt
            int gs = (int)Math.Round((IconOnly ? 12f : 14f) * 96f / 72f * k);
            if (IconOnly)
            {
                DrawGlyph(g, (Width - gs) / 2, gs, text);
                return;
            }
            if (_selected)
                using (var p = MonitorForm.Rounded(new RectangleF(0, Height / 2f - 8 * k, 3 * k, 16 * k), 1.5f * k))
                using (var b = new SolidBrush(Ui.Primary)) g.FillPath(b, p);
            int x = (int)(14 * k);
            if (Glyph != '\0')
            {
                DrawGlyph(g, x + ((int)(20 * k) - gs) / 2, gs, text);
                x += (int)(32 * k);
            }
            // eingeklappt: nur das Symbol
            if (Text.Length > 0 && Width - x - (int)(8 * k) > (int)(20 * k))
                using (var f = _selected ? new Font("Segoe UI Semibold", 9.5f) : null)
                    TextRenderer.DrawText(g, Text, f ?? Font, new Rectangle(x, 0, Width - x - (int)(8 * k), Height), text,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        private void DrawGlyph(Graphics g, int x, int gs, Color color)
        {
            var img = MenuHelper.Glyph(Glyph, color, gs);
            if (img == null) return;
            g.DrawImage(img, x, (Height - gs) / 2, gs, gs);
            img.Dispose();
        }
    }

    internal sealed class AboutDialog : Form
    {
        private static AboutDialog _open;
        private readonly float k;
        private CardPanel _card; // Karte mit den Eckdaten (wächst mit aufgeklappten „Details“)
        /// <summary>Bereich „Updates“ (vom Tray-Programm gesetzt; in den Screenshots nicht vorhanden).</summary>
        public static UpdateHooks Updates;

        public static void ShowFor(Form owner)
        {
            if (_open != null) { _open.Activate(); return; }
            using (var d = new AboutDialog(owner))
            {
                _open = d;
                try { if (owner != null && owner.Visible) d.ShowDialog(owner); else d.ShowDialog(); }
                finally { _open = null; }
            }
        }

        internal AboutDialog(Form owner)
        {
            Theme.Refresh();
            Text = L.T("Info über Monitor Dimmer");
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            // Normaler Rahmen wie bei den Hauptfenstern (Icon mit gleichem Abstand), Größe bleibt fest
            FormBorderStyle = FormBorderStyle.Sizable;
            SizeGripStyle = SizeGripStyle.Hide;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = owner == null;
            StartPosition = owner != null && owner.Visible ? FormStartPosition.CenterParent : FormStartPosition.Manual;
            BackColor = Ui.Back;
            Font = new Font("Segoe UI", 9.5f);
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            int W = S(540);

            int y = S(24);
            var logo = new PictureBox
            {
                Image = SignatureFooter.Logo,
                SizeMode = PictureBoxSizeMode.Zoom,
                Location = new Point(0, y),
                Size = new Size(W, S(130)),
                BackColor = Color.Transparent
            };
            if (logo.Image == null) logo.Image = Ui.AppIcon(128);
            Controls.Add(logo);
            y += S(146);

            Controls.Add(new Label
            {
                Text = "Monitor Dimmer",
                Font = new Font("Segoe UI Semibold", 15f),
                ForeColor = Ui.Text,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(0, y),
                Size = new Size(W, S(36))
            });
            y += S(38);
            // angezeigt wird nur Haupt.Neben, die volle Nummer mit Datum steht im Tooltip (globale Vorgabe „Kurze Versionsnummer“)
            var versionLabel = new Label
            {
                Text = "Version " + Ui.DisplayVersion,
                Font = new Font("Segoe UI", 10.5f),
                ForeColor = Ui.PillText,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(0, y),
                Size = new Size(W, S(26))
            };
            Controls.Add(versionLabel);
            new ModernToolTip().SetToolTip(versionLabel, L.F("Vollständige Versionsnummer: {0}", Ui.Version));
            y += S(40);

            // ---------- Karte mit Eckdaten ----------
            // Screenshots: keine Prüfung, Stand fest "Aktuell" (globale Vorgabe)
            string today = L.F("Zuletzt geprüft {0}", L.Date(DateTime.Now));
            var updates = Demo.Active ? new UpdateHooks
            {
                Status = () => new UpdateStatus(UpdateKind.Current, L.T("Aktuell"), today),
                Auto = () => true,
                CheckNow = () => System.Threading.Tasks.Task.FromResult(new UpdateStatus(UpdateKind.Current, L.T("Aktuell"), today)),
                CanInstall = () => false
            } : Updates;
            // Karte: vier Zeilen à 26 + Rand, dazu „Updates“ (49); „Automatisch prüfen“ und „Automatisch aktualisieren“ stehen
            // seit 2.93 nur noch in den Einstellungen (Seite „Allgemein“, Karte „Updates“; globale Vorgabe vom 03.12.2026)
            var card = new CardPanel(k) { Location = new Point(S(24), y), Size = new Size(W - S(48), S(140) + (updates != null ? S(49) : 0)) };
            _card = card;
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Ui.Card };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(118)));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var tip = new ModernToolTip();
            string built;
            try { built = L.Date(File.GetLastWriteTime(Application.ExecutablePath)); }
            catch { built = "-"; }
            AddRow(table, tip, L.T("Entwickler"), "Günther Schoder");
            AddRow(table, tip, L.T("Erstellt"), built);
            AddRow(table, tip, L.T("Farbschema"), L.T(Theme.Dark ? "dunkel (folgt Windows)" : "hell (folgt Windows)"));
            AddRow(table, tip, L.T("Programm"), Demo.Active ? @"C:\Tools\Monitor Dimmer" : Application.StartupPath); // Screenshots: kein privater Pfad
            if (updates != null) AddUpdateRows(table, updates);
            card.Controls.Add(table);
            Controls.Add(card);
            y += card.Height + S(24);

            // ---------- Knöpfe ----------
            var manual = new ModernButton(L.T("Anleitung"), MenuHelper.Document, false, k);
            manual.Click += (s, e) => Open(L.ManualPath(Application.StartupPath), true);
            var backups = new ModernButton(L.T("Sicherungen"), MenuHelper.Folder, false, k);
            backups.Click += (s, e) =>
            {
                string dir = Path.Combine(AppData.Configurations, "Sicherungen");
                try { SafeFile.CreateFolder(dir); } catch { }
                Open(dir, false);
            };
            var close = new ModernButton(L.T("Schließen"), '\0', true, k) { DialogResult = DialogResult.Cancel };
            int gap = S(10);
            int total = manual.Width + backups.Width + close.Width + 2 * gap;
            int bx = (W - total) / 2;
            manual.Location = new Point(bx, y);
            backups.Location = new Point(manual.Right + gap, y);
            close.Location = new Point(backups.Right + gap, y);
            Controls.Add(manual);
            Controls.Add(backups);
            Controls.Add(close);
            CancelButton = close;
            AcceptButton = close;
            y += close.Height + S(22);

            Controls.Add(new Label
            {
                Text = "© " + DateTime.Now.Year + " Günther Schoder",
                ForeColor = Ui.Muted,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(0, y),
                Size = new Size(W, S(24))
            });
            y += S(24) + S(20);

            ClientSize = new Size(W, y);
            if (StartPosition == FormStartPosition.Manual) Load += (s, e) => WindowPlacement.Center(this);
            Shown += (s, e) => close.Focus();
            Theme.Apply(this);
        }

        private int S(float v) { return (int)Math.Round(v * k); }

        /// <summary>Feste Größe mit normalem Rahmen (globale Vorgabe Fensterrahmen).</summary>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            MinimumSize = Size;
            MaximumSize = Size;
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // WM_NCHITTEST: Rand und Ecken wie festen Rahmen behandeln -> Größe bleibt fest
            if (m.Msg == 0x0084)
            {
                int hit = m.Result.ToInt32();
                if (hit >= 10 && hit <= 17) m.Result = (IntPtr)1; // HTCLIENT: keine Größenänderung (wie in allen Programmen)
            }
        }

        /// <summary>
        /// Karte um d Pixel höher oder niedriger (aufgeklappte „Details“): alles darunter und das Fenster rücken mit.
        /// Die feste Fenstergröße (MinimumSize = MaximumSize) vorher lösen und danach neu setzen.
        /// </summary>
        private void GrowCard(int d)
        {
            if (_card == null || d == 0) return;
            bool locked = MinimumSize == MaximumSize && MinimumSize != Size.Empty;
            MinimumSize = Size.Empty;
            MaximumSize = Size.Empty;
            int bottom = _card.Bottom;
            foreach (Control c in Controls) if (c != _card && c.Top >= bottom) c.Top += d;
            _card.Height += d;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + d);
            if (locked) { MinimumSize = Size; MaximumSize = Size; }
        }

        /// <summary>
        /// Zeile „Updates“ nach globaler Vorgabe (Referenz: Dock Pilot): Raster wie die Zeilen darüber, Symbol und Überschrift,
        /// darunter eine kurze zweite Zeile (bei Fehlern mit aufklappbaren „Details“), Knopf rechts neben beiden Zeilen;
        /// die Karte endet nach dieser Zeile (die beiden Schalter stehen in den Einstellungen).
        /// </summary>
        private void AddUpdateRows(TableLayoutPanel t, UpdateHooks updates)
        {
            int row = t.RowCount;
            t.RowCount = row + 1;
            var rowStyle = new RowStyle(SizeType.Absolute, S(49)); // uy … uy + S(49): Überschrift, zweite Zeile, ggf. Details
            t.RowStyles.Add(rowStyle);
            t.Controls.Add(new Label
            {
                Text = L.T("Updates"),
                ForeColor = Ui.Muted,
                BackColor = Ui.Card,
                AutoSize = false,
                Size = new Size(S(110), S(22)),
                Anchor = AnchorStyles.Top | AnchorStyles.Left,
                Margin = new Padding(3, S(2), 3, 0),
                TextAlign = ContentAlignment.MiddleLeft
            }, 0, row);

            var small = new Font("Segoe UI", 8.75f);
            var cell = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Card, Margin = new Padding(3, 0, 3, 0) };
            var glyph = new StatusGlyph(k) { BackColor = Ui.Card, Size = new Size(S(20), S(22)), Location = new Point(0, S(2)) };
            var title = new Label { ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = false, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
            var detail = new Label { ForeColor = Ui.Muted, BackColor = Ui.Card, AutoSize = false, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.TopLeft, Font = small };
            var more = new Label { Text = L.T("Details"), ForeColor = Ui.AccentText, BackColor = Ui.Card, AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.TopLeft, Font = small, Cursor = Cursors.Hand, Visible = false };
            // aufgeklapptes Feld mit dem technischen Originaltext (markier- und kopierbar)
            var box = new Panel { BackColor = Ui.Back, Visible = false, Padding = new Padding(S(8), S(6), S(8), S(6)) };
            var boxText = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                WordWrap = true,
                BorderStyle = BorderStyle.None,
                BackColor = Ui.Back,
                ForeColor = Ui.Text,
                Font = small,
                Dock = DockStyle.Fill,
                TabStop = false
            };
            box.Controls.Add(boxText);
            var check = new ModernButton(L.T("Jetzt prüfen"), MenuHelper.Refresh, false, k) { Margin = Padding.Empty };
            var install = new ModernButton(L.T("Aktualisieren"), MenuHelper.Download, true, k) { Margin = Padding.Empty };
            var page = new ModernButton(L.T("Release-Seite"), MenuHelper.Globe, false, k) { Margin = Padding.Empty };
            var tip = new ModernToolTip();
            tip.SetToolTip(install, L.T("Programm beenden, auf die neue Version aktualisieren und neu starten"));
            foreach (var b in new[] { check, install, page })
            {
                b.Kind = ButtonKind.Row; // Knopf in einer Kartenzeile (32 hoch)
                cell.Controls.Add(b);
            }
            cell.Controls.Add(glyph);
            cell.Controls.Add(title);
            cell.Controls.Add(more);
            cell.Controls.Add(detail);
            cell.Controls.Add(box);

            string moreText = "";
            bool open = false;
            int boxHeight = 0; // derzeit aufgeklappte Höhe (Feld + S(8)), um die Karte und Fenster gewachsen sind
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

            Action layout = () =>
            {
                // Knopf rechtsbündig (Schalter darunter endet 2 px vor dem Rand), Oberkante uy + S(8), neben beiden Zeilen
                int right = cell.Width - S(2);
                foreach (var b in new[] { check, install, page }) b.Location = new Point(right - b.Width, S(8));
                var shown = install.Visible ? install : page.Visible ? page : check;
                int tx = S(23);
                int limit = Math.Max(S(40), shown.Left - S(6) - tx); // zweite Zeile endet vor dem Knopf
                title.SetBounds(tx, S(2), limit, S(22));
                int linkW = more.Visible ? TextRenderer.MeasureText(more.Text, small, Size.Empty, flags).Width + S(2) : 0;
                // Label zeichnet mit kleinem Innenabstand: Breite = Text (NoPadding) + Reserve
                int textW = detail.Text.Length == 0 ? 0 : TextRenderer.MeasureText(detail.Text, small, Size.Empty, flags).Width;
                int room = (more.Visible ? limit - linkW - S(3) : limit) - S(8);
                if (textW > room) textW = Math.Max(0, room); // zu lang: mit „…“ kürzen, ganzer Text im Tooltip
                detail.SetBounds(tx, S(23), Math.Max(1, textW + S(8)), S(20));
                // „Details“ etwa ein Leerzeichen hinter dem Text, ohne Text bündig unter der Überschrift
                int mx = detail.Text.Length == 0 ? tx : tx + textW + S(3);
                more.SetBounds(mx, S(23), linkW, S(20));
                box.SetBounds(0, S(46), cell.Width, Math.Max(0, boxHeight - S(8)));
            };
            cell.Resize += (s, e) => layout();

            Action<bool> setOpen = on =>
            {
                int want = 0;
                if (on && moreText.Length > 0)
                {
                    int w = Math.Max(S(40), cell.Width - S(16));
                    int line = TextRenderer.MeasureText("Ag", small).Height;
                    int h = TextRenderer.MeasureText(moreText, small, new Size(w, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                    bool scroll = h > line * 6;
                    h = Math.Min(h, line * 6); // höchstens sechs Zeilen, sonst Bildlauf im Feld
                    boxText.ScrollBars = scroll ? ScrollBars.Vertical : ScrollBars.None;
                    want = h + S(12) + S(8);
                }
                else on = false;
                open = on;
                boxText.Text = moreText;
                more.Text = L.T(open ? "Weniger" : "Details");
                box.Visible = open;
                int d = want - boxHeight;
                boxHeight = want;
                rowStyle.Height = S(49) + boxHeight; // die Karte wächst mit
                GrowCard(d);
                layout();
            };
            more.Click += (s, e) => setOpen(!open);

            Action<UpdateStatus> show = st =>
            {
                switch (st.Kind)
                {
                    case UpdateKind.Current: glyph.Set(MenuHelper.Completed, Ui.Green); break;
                    case UpdateKind.Available: glyph.Set(MenuHelper.Download, Ui.AccentText); break;
                    case UpdateKind.Failed: glyph.Set(MenuHelper.Warning, Ui.Red); break;
                    case UpdateKind.Checking: glyph.Set(MenuHelper.Sync, Ui.Muted); break;
                    default: glyph.Set(MenuHelper.Info, Ui.Muted); break;
                }
                title.Text = st.Title;
                title.ForeColor = st.Kind == UpdateKind.Available ? Ui.AccentText : st.Kind == UpdateKind.Checking ? Ui.Muted : Ui.Text;
                tip.SetToolTip(title, st.Title);
                // automatische Prüfung aus: statt „Zuletzt geprüft …“ der Hinweis, warum nichts gefunden wird (Datum im Tooltip)
                bool autoOff = updates.Auto != null && !updates.Auto()
                    && (st.Kind == UpdateKind.Current || st.Kind == UpdateKind.Unknown && string.IsNullOrEmpty(st.Detail));
                detail.Text = autoOff ? L.T("Automatische Prüfung aus") : st.Detail;
                tip.SetToolTip(detail, autoOff && !string.IsNullOrEmpty(st.Detail) ? st.Detail : detail.Text);
                moreText = st.More ?? "";
                more.Visible = moreText.Length > 0;
                bool available = st.Kind == UpdateKind.Available;
                bool canInstall = available && updates.CanInstall != null && updates.CanInstall();
                install.Visible = canInstall;
                page.Visible = available && !canInstall;
                check.Visible = !available;
                check.Enabled = st.Kind != UpdateKind.Checking;
                // neuer Stand: Feld schließen (auch wenn er keinen Detailtext hat)
                setOpen(false);
            };

            check.Click += async (s, e) =>
            {
                show(new UpdateStatus(UpdateKind.Checking, L.T("Prüfe auf GitHub …"), ""));
                UpdateStatus st;
                try { st = await updates.CheckNow(); }
                catch (Exception ex) { st = UpdateStatus.FromError(ex); }
                if (!IsDisposed) show(st);
            };
            install.Click += (s, e) =>
            {
                Close();
                if (updates.Install != null) updates.Install();
            };
            page.Click += (s, e) => { if (updates.OpenPage != null) updates.OpenPage(); };
            t.Controls.Add(cell, 1, row);
            show(updates.Status());
        }

        private void AddRow(TableLayoutPanel t, ToolTip tip, string name, string value)
        {
            int row = t.RowCount;
            t.RowCount = row + 1;
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, S(26)));
            t.Controls.Add(new Label { Text = name, ForeColor = Ui.Muted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, BackColor = Ui.Card }, 0, row);
            var v = new Label { Text = value, ForeColor = Ui.Text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, BackColor = Ui.Card };
            tip.SetToolTip(v, value);
            t.Controls.Add(v, 1, row);
        }

        private static void Open(string path, bool notepadFallback)
        {
            if (path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { UserStarter.OpenUrl(path); return; }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
            catch
            {
                if (notepadFallback)
                    try { System.Diagnostics.Process.Start(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe"), "\"" + path + "\""); } catch { } // fester Pfad
            }
        }
    }

    /// <summary>
    /// Windows-Akzentfarbe. Palette wie in Windows 11 (7 Abstufungen):
    /// 0 Hell3, 1 Hell2, 2 Hell1, 3 Basis, 4 Dunkel1, 5 Dunkel2, 6 Dunkel3.
    /// Helles Design: Knöpfe in Dunkel1, dunkles Design: Knöpfe in Hell2 (wie Windows 11).
    /// null = Akzentfarbe aus (Konfiguration) oder nicht lesbar -> festes Blau.
    /// </summary>
    internal static class Accent
    {
        public static bool Enabled = true;
        private static Color[] _palette;
        private static bool _loaded;

        public static void Refresh()
        {
            _loaded = false;
        }

        public static Color[] Palette
        {
            get
            {
                if (!_loaded)
                {
                    _loaded = true;
                    _palette = Enabled ? Read() : null;
                }
                return _palette;
            }
        }

        private static Color[] Read()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    var b = key == null ? null : key.GetValue("AccentPalette") as byte[];
                    if (b != null && b.Length >= 28)
                    {
                        var p = new Color[7];
                        for (int i = 0; i < 7; i++) p[i] = Color.FromArgb(b[i * 4], b[i * 4 + 1], b[i * 4 + 2]);
                        return p;
                    }
                }
            }
            catch { }
            try
            {
                // Ältere Windows-Versionen: nur die Grundfarbe (DWORD als ABGR)
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    object v = key == null ? null : key.GetValue("AccentColor");
                    if (v is int)
                    {
                        int c = (int)v;
                        var baseColor = Color.FromArgb(c & 0xFF, (c >> 8) & 0xFF, (c >> 16) & 0xFF);
                        return new[]
                        {
                            Mix(Color.White, baseColor, 0.75), Mix(Color.White, baseColor, 0.50), Mix(Color.White, baseColor, 0.25),
                            baseColor,
                            Mix(Color.Black, baseColor, 0.20), Mix(Color.Black, baseColor, 0.40), Mix(Color.Black, baseColor, 0.60)
                        };
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>Mischt a in b: t = 0 ergibt b, t = 1 ergibt a.</summary>
        public static Color Mix(Color a, Color b, double t)
        {
            return Color.FromArgb(
                (int)Math.Round(b.R + (a.R - b.R) * t),
                (int)Math.Round(b.G + (a.G - b.G) * t),
                (int)Math.Round(b.B + (a.B - b.B) * t));
        }

        /// <summary>Relative Helligkeit 0..1 (sRGB).</summary>
        public static double Luminance(Color c)
        {
            Func<double, double> lin = v => { v /= 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); };
            return 0.2126 * lin(c.R) + 0.7152 * lin(c.G) + 0.0722 * lin(c.B);
        }
    }
}
