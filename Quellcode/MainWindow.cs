// Monitor Dimmer – Hauptfenster mit Navigation (Monitore, Spieleliste, Aktionen, Zeitplan, Tastenkürzel)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace MonitorDimmer
{
    /// <summary>Eine Seite des Hauptfensters. Die Seite ist ein bisheriges Fenster, das eingebettet angezeigt wird.</summary>
    internal sealed class PageDef
    {
        public string Text;
        public char Glyph;
        public Func<Form> Create;
        /// <summary>Änderungen der Seite speichern; Rückgabe null = gespeichert, sonst die Fehlermeldung.</summary>
        public Func<Form, string> Save;
        /// <summary>Seite wird angezeigt bzw. verlassen (z. B. Tastenkürzel abschalten, solange die Seite zu sehen ist).</summary>
        public Action Opened, Closed;
        /// <summary>Optional (ab 2.114): offene Seite nach „Speichern“ bzw. „Abbrechen“ auf den gespeicherten Stand setzen, statt sie
        /// neu aufzubauen (kein Flackern, Bildlauf bleibt).</summary>
        public Action<Form> Reload;
    }

    /// <summary>Seite mit Einstellungen: Das Hauptfenster speichert alle geänderten Seiten gemeinsam.</summary>
    internal interface ISettingsPage
    {
        /// <summary>Gibt es Änderungen, die noch nicht gespeichert sind?</summary>
        bool HasChanges { get; }
        /// <summary>Eingaben prüfen (vor dem Speichern): null = in Ordnung, sonst die Fehlermeldung.</summary>
        string CheckInput();
    }

    /// <summary>
    /// Ein Fenster für alle Ansichten (wie Wake on LAN): Navigation links, die Seite rechts, Footer unten.
    /// Reines Einstellungsfenster (globale Vorgabe „Einstellungsseiten“): Ein Seitenwechsel verwirft nichts, die
    /// Änderungen werden über alle Seiten gesammelt; „Speichern“ und „Abbrechen“ unten gelten für alle Seiten.
    /// Schließen mit ungespeicherten Änderungen fragt nach.
    /// </summary>
    internal sealed class MainWindow : Form
    {
        private readonly float k;
        private readonly List<PageDef> _pages;
        private readonly Dictionary<PageDef, NavButton> _buttons = new Dictionary<PageDef, NavButton>();
        private readonly Panel _nav, _navSpacer, _content;
        private readonly NavButton _navMenu, _navPin, _navSettings, _navQuit;
        private readonly Timer _navTimer = new Timer { Interval = 400 };
        private readonly Timer _navHover = new Timer { Interval = 400 }; // nicht angepinnt: nach 400 ms über der Navigation ausklappen
        private bool _menuOpen; // Menü „Extras“ offen: Navigation nicht einklappen
        private readonly SignatureFooter _footer;
        private readonly Panel _updateHost;  // Hinweisleiste oben, nur sichtbar bei neuer Version
        private readonly UpdateBar _updateBar;
        private Action _updateInstall, _updatePage, _updateLater;
        private bool _navOpen; // eingeklappt, aber vorübergehend ausgeklappt (liegt über dem Inhalt)
        // Statuszeile links neben den Knöpfen (ab 2.103 nach „Design › Info- und Statuszeilen“): Erfolgsmeldungen
        // verschwinden nach 5 s, danach steht wieder die Meldung davor; Hinweise, Warnungen und Fehler bleiben stehen
        private readonly StatusLine _message;
        private readonly Timer _messageTimer = new Timer { Interval = 5000 };
        private string _prevText = "";
        private StatusKind _prevKind = StatusKind.Info;
        private bool _fading; // die Zeile zeigt gerade eine Meldung, die nach 5 s verschwindet
        private readonly Panel _bar;          // unten: Meldung, „Abbrechen“, „Speichern“ für alle Seiten
        private readonly ModernButton _save, _cancel;
        private PageDef _current;
        private Form _view;
        /// <summary>Geöffnete Seiten bleiben beim Wechsel erhalten (mit ihren ungespeicherten Änderungen).</summary>
        private readonly Dictionary<PageDef, Form> _views = new Dictionary<PageDef, Form>();
        private bool _force;  // Schließen ohne Rückfrage (Programmende bzw. schon bestätigt)

        /// <param name="settings">"Extras" unten in der Navigation: zeigt das Menü am Knopf (null = ausblenden)</param>
        /// <param name="quit">"Beenden" unten in der Navigation: Programm ganz beenden (null = ausblenden)</param>
        public MainWindow(List<PageDef> pages, Icon icon, Action<Control> settings, Action quit)
        {
            _pages = pages;
            Theme.Refresh();
            Text = "Monitor Dimmer";
            if (icon != null) Icon = icon;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.Sizable;
            BackColor = Ui.Back;
            Font = new Font("Segoe UI", 9f);
            using (var g = CreateGraphics()) k = g.DpiX / 96f;

            // ---------- Navigation (wie Wake on LAN): ☰ klappt aus und ein, Stecknadel pinnt an ----------
            // angepinnt = immer offen und schiebt den Inhalt; eingeklappt = nur Symbole, ausgeklappt liegt sie über dem Inhalt
            _navSpacer = new Panel { Dock = DockStyle.Left, BackColor = Ui.Back };
            _nav = new Panel { BackColor = Ui.Back };
            _nav.Paint += (s, e) =>
            {
                if (_navOpen && !NavPinned)
                    using (var pen = new Pen(Ui.Border)) e.Graphics.DrawLine(pen, _nav.Width - 1, 0, _nav.Width - 1, _nav.Height);
            };
            _navMenu = new NavButton("", MenuHelper.Menu, k) { AccessibleName = L.T("Navigation aus- bzw. einklappen") };
            _navMenu.Click += (s, e) =>
            {
                if (NavPinned) SetNavPinned(false);
                else { _navOpen = !_navOpen; ApplyNav(); }
            };
            _navPin = new NavButton("", MenuHelper.Pin, k) { IconOnly = true };
            _navPin.Click += (s, e) => SetNavPinned(!NavPinned);
            _nav.Controls.Add(_navMenu);
            _nav.Controls.Add(_navPin);
            var tip = new ModernToolTip();
            tip.SetToolTip(_navMenu, L.T("Navigation aus- bzw. einklappen"));
            _navTip = tip;
            foreach (var p in pages)
            {
                var page = p;
                var b = new NavButton(p.Text, p.Glyph, k);
                b.Click += (s, e) => { CloseNav(); ShowPage(page); };
                _nav.Controls.Add(b);
                _buttons[p] = b;
            }
            // unten: Extras (Schraubenschlüssel; reines Einstellungsfenster, darum nicht „Einstellungen“, und das Zahnrad
            // gehört seit 2.93 der Seite „Allgemein“), darunter Beenden (Ein/Aus)
            _navSettings = new NavButton(L.T("Extras"), MenuHelper.Tools, k) { Visible = settings != null };
            _navSettings.Click += (s, e) =>
            {
                if (settings == null) return;
                _navSettings.Selected = true; // ausgewählt, solange das Menü offen ist
                _menuOpen = true;
                settings(_navSettings);
            };
            _nav.Controls.Add(_navSettings);
            // komplett beenden (das X schließt nur das Fenster, das Programm läuft im Infobereich weiter)
            _navQuit = new NavButton(L.T("Beenden"), MenuHelper.Power, k) { AccessibleName = L.T("Beenden (auch im Infobereich)"), Visible = quit != null };
            _navQuit.Click += (s, e) => { CloseNav(); if (quit != null) quit(); }; // die Rückfrage bei Änderungen stellt der Aufrufer (ConfirmDiscard)
            _nav.Controls.Add(_navQuit);
            _nav.Resize += (s, e) => LayoutNav();
            // nicht angepinnt: verweilt die Maus 400 ms auf der eingeklappten Navigation, klappt sie aus (Referenz Dock Pilot)
            EventHandler hoverStart = (s, e) => { if (!NavPinned && !_navOpen) { _navHover.Stop(); _navHover.Start(); } };
            _nav.MouseEnter += hoverStart;
            foreach (Control c in _nav.Controls) c.MouseEnter += hoverStart;
            _nav.MouseLeave += (s, e) => { if (!_nav.RectangleToScreen(_nav.ClientRectangle).Contains(Cursor.Position)) _navHover.Stop(); };
            _navHover.Tick += (s, e) =>
            {
                _navHover.Stop();
                if (NavPinned || _navOpen || !Visible) return;
                if (!_nav.RectangleToScreen(_nav.ClientRectangle).Contains(Cursor.Position)) return;
                _navOpen = true;
                ApplyNav();
            };
            _navTimer.Tick += (s, e) =>
            {
                // ausgeklappt, nicht angepinnt: wieder einklappen, sobald die Maus die Navigation verlässt (nicht, solange das Menü offen ist)
                if (!_navOpen || NavPinned || _nav.Capture || !Visible || _menuOpen) return;
                if (!_nav.RectangleToScreen(_nav.ClientRectangle).Contains(Cursor.Position)) { _navOpen = false; ApplyNav(); }
            };
            _navTimer.Start();

            // ---------- Inhalt und Meldungszeile ----------
            _content = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Back };
            // ---------- unten: „Abbrechen“ und „Speichern“ rechts, links davon bis zum Knopf die Statuszeile ----------
            // Abstand nach oben 16 wie bisher auf den Seiten (Knopfzeile unter dem Hinweis), unten 8 bis zum Footer
            _bar = new Panel { Dock = DockStyle.Bottom, BackColor = Ui.Back, Padding = new Padding(S(28), S(16), S(28), S(8)) };
            var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.RightToLeft, BackColor = Ui.Back };
            _cancel = new ModernButton(L.T("Abbrechen"), '\0', false, k);
            _save = new ModernButton(L.T("Speichern"), '\uE74E', true, k) { Margin = new Padding(0) };
            ModernButton.SameWidth(_cancel, _save); // 120 × 36, „Speichern“ mit Diskette („Knopfgröße und Aussehen“)
            _cancel.Click += (s, e) => DiscardAll();
            _save.Click += (s, e) => SaveAll();
            right.Controls.Add(_save);
            right.Controls.Add(_cancel);
            _message = new StatusLine(k) { Dock = DockStyle.Fill };
            var gap = new Panel { Dock = DockStyle.Right, Width = S(12), BackColor = Ui.Back }; // Abstand zum Knopf
            _bar.Controls.Add(_message);
            _bar.Controls.Add(gap);
            _bar.Controls.Add(right);
            _bar.Height = _bar.Padding.Vertical + _save.Height;
            _messageTimer.Tick += (s, e) =>
            {
                _messageTimer.Stop();
                if (!_fading) return;
                _fading = false;
                _message.SetMessage(_prevText, _prevKind); // wieder die Meldung davor (oder leer)
                _prevText = "";
            };
            CancelButton = _cancel;
            AcceptButton = _save;

            // Andockreihenfolge: Footer über die volle Breite, dann Platzhalter der Navigation, dann Inhalt;
            // die Navigation selbst ist nicht angedockt (liegt ausgeklappt über dem Inhalt)
            _footer = new SignatureFooter(k);

            // ---------- Hinweisleiste bei neuer Version (globale Vorgabe Updates) ----------
            _updateBar = new UpdateBar(k) { Dock = DockStyle.Fill };
            _updateBar.Install.Click += (s, e) => { if (_updateInstall != null) _updateInstall(); };
            _updateBar.Page.Click += (s, e) => { if (_updatePage != null) _updatePage(); };
            _updateBar.Later.Click += (s, e) => { HideUpdateBar(); if (_updateLater != null) _updateLater(); };
            _updateHost = new Panel { Dock = DockStyle.Top, Height = S(64), BackColor = Ui.Back, Padding = new Padding(S(28), S(14), S(28), S(2)), Visible = false };
            _updateHost.Controls.Add(_updateBar);

            Controls.Add(_content);
            Controls.Add(_bar);
            Controls.Add(_updateHost);
            Controls.Add(_navSpacer);
            Controls.Add(_footer);
            Controls.Add(_nav);
            _nav.BringToFront();
            Resize += (s, e) => ApplyNav();
            _footer.LocationChanged += (s, e) => ApplyNav();

            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(S(230 + 1120), area.Width - S(24)), Math.Min(S(820), area.Height - S(24)));
            MinimumSize = new Size(Math.Min(S(230 + 860), area.Width), Math.Min(S(600), area.Height));
            _defaultSize = Size;
            RestorePlacement();
            Theme.Apply(this);
            ApplyNav();

            // Fenstergröße 1 s nach dem Ende einer Größenänderung oder Verschiebung merken
            _placeTimer.Tick += (s, e) => { _placeTimer.Stop(); SavePlacement(); };
            Resize += (s, e) => SchedulePlacement();
            Move += (s, e) => SchedulePlacement();
        }

        // ---------- Fenstergröße und Bildschirm (globale Vorgabe „Fenstergröße und -position“, Referenz Wake on LAN 1.113) ----------
        // Start immer mittig auf dem Bildschirm vom letzten Schließen (nur der Gerätename wird gespeichert), sonst auf dem
        // Bildschirm mit dem Mauszeiger. Größe (ohne Hinweisleiste, skalierungsunabhängig) und „maximiert“ werden gemerkt.
        // Nur lokal in Fenster.ini (nicht in der Konfiguration, nicht in Sicherungen); der Screenshot-Modus ignoriert sie.

        /// <summary>Höhere Layout-Version verwirft eine gespeicherte Größe einmal (bei größeren Umbauten erhöhen).</summary>
        private const int LayoutVersion = 1;
        private readonly Size _defaultSize;
        private readonly Timer _placeTimer = new Timer { Interval = 1000 };
        private bool _placementReady; // erst nach dem Anzeigen speichern (nicht schon die Startwerte)
        private int _barGrow;          // um so viel ist das Fenster für die Hinweisleiste gewachsen

        private void RestorePlacement()
        {
            var ini = Demo.Active ? new Dictionary<string, string>() : ReadIni();
            string v;
            Screen screen = null;
            if (ini.TryGetValue("screen", out v))
                foreach (var sc in Screen.AllScreens)
                    if (string.Equals(sc.DeviceName, v, StringComparison.OrdinalIgnoreCase)) screen = sc;
            if (screen == null) screen = Screen.FromPoint(Cursor.Position);
            var area = screen.WorkingArea;
            int layout, w, h;
            var size = _defaultSize;
            if (ini.TryGetValue("layout", out v) && int.TryParse(v, out layout) && layout == LayoutVersion
                && ini.TryGetValue("width", out v) && int.TryParse(v, out w) && ini.TryGetValue("height", out v) && int.TryParse(v, out h))
                size = new Size(S(w), S(h));
            // immer auf Arbeitsbereich und Mindestgröße begrenzen
            size = new Size(Math.Max(MinimumSize.Width, Math.Min(size.Width, area.Width)), Math.Max(MinimumSize.Height, Math.Min(size.Height, area.Height)));
            Size = size;
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            if (ini.TryGetValue("maximized", out v) && v.Equals("true", StringComparison.OrdinalIgnoreCase)) WindowState = FormWindowState.Maximized;
        }

        private void SchedulePlacement()
        {
            if (!_placementReady || !Visible || WindowState == FormWindowState.Minimized) return;
            _placeTimer.Stop();
            _placeTimer.Start();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _placementReady = true;
        }

        /// <summary>Größe, „maximiert“ und Bildschirm speichern (nicht im Screenshot-Modus, nicht minimiert).</summary>
        public void SavePlacement()
        {
            _placeTimer.Stop();
            if (Demo.Active || !_placementReady || !IsHandleCreated || WindowState == FormWindowState.Minimized) return;
            bool max = WindowState == FormWindowState.Maximized;
            var size = max ? RestoreBounds.Size : Size;
            if (!max && _barGrow > 0) size.Height -= _barGrow; // ohne Hinweisleiste
            var ini = ReadIni();
            ini["layout"] = LayoutVersion.ToString();
            ini["width"] = ((int)Math.Round(size.Width / k)).ToString();
            ini["height"] = ((int)Math.Round(size.Height / k)).ToString();
            ini["maximized"] = max ? "true" : "false";
            ini["screen"] = Screen.FromControl(this).DeviceName;
            WriteIni(ini);
        }

        /// <summary>Einstellungen › Fenster › „Standardgröße wiederherstellen“: Standardgröße, mittig auf dem aktuellen Bildschirm.</summary>
        public void ResetSize()
        {
            var area = Screen.FromControl(this).WorkingArea;
            WindowState = FormWindowState.Normal;
            int grow = _updateHost.Visible ? _updateHost.Height : 0;
            var size = new Size(Math.Min(_defaultSize.Width, area.Width), Math.Min(_defaultSize.Height + grow, area.Height));
            _barGrow = Math.Max(0, size.Height - _defaultSize.Height);
            Size = size;
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            SavePlacement();
            ShowMessage(L.T("Fenster auf Standardgröße gesetzt."), StatusKind.Success);
        }

        /// <summary>
        /// Einstellung „Zeilenhöhe“ der Hauptlisten in Einheiten (24, 40, 44 oder 48; ab 2.97). Nur lokal in Fenster.ini (Schlüssel
        /// „zeilenhoehe“), nicht in der Konfiguration und nicht in Sicherungen; der Screenshot-Modus nimmt immer 44.
        /// </summary>
        internal static int ReadRowUnits()
        {
            if (Demo.Active) return 44;
            string v;
            int u;
            if (ReadIni().TryGetValue("zeilenhoehe", out v) && int.TryParse(v, out u) && (u == 24 || u == 40 || u == 44 || u == 48)) return u;
            return 44;
        }

        internal static string SaveRowUnits(int units)
        {
            if (Demo.Active) return null;
            var ini = ReadIni();
            ini["zeilenhoehe"] = units.ToString();
            return WriteIni(ini);
        }

        private static Dictionary<string, string> ReadIni()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = DataFile.ReadLines(WindowSettings, SafeIo.SmallFile); // nicht lesbar: gesperrt und gemeldet
            if (lines != null)
                foreach (var line in lines)
                {
                    string t = line.Trim();
                    int eq = t.IndexOf('=');
                    if (t.StartsWith(";") || eq <= 0) continue;
                    d[t.Substring(0, eq).Trim()] = t.Substring(eq + 1).Trim();
                }
            return d;
        }

        /// <summary>Fehler beim Schreiben: Text für die Anzeige, sonst null.</summary>
        private static string WriteIni(Dictionary<string, string> values)
        {
            try
            {
                DataFile.ThrowIfBlocked(WindowSettings);
                var lines = new List<string> { "; Monitor Dimmer - Fenster" };
                foreach (var kv in values) lines.Add(kv.Key + "=" + kv.Value);
                DataFile.WriteLines(WindowSettings, lines, new System.Text.UTF8Encoding(false));
                return null;
            }
            catch (Exception ex)
            {
                Log.Warn("Fenster.ini nicht gespeichert: {0}", ex.Message);
                return ex.Message;
            }
        }

        private readonly ToolTip _navTip;

        // ---------- Navigation angepinnt (Datenordner\Configurations\Fenster.ini, Standard: an) ----------

        private static string WindowSettings { get { return System.IO.Path.Combine(AppData.Configurations, "Fenster.ini"); } }

        private bool? _pinned;

        /// <summary>Navigation angepinnt (einmal aus Fenster.ini gelesen).</summary>
        private bool NavPinned
        {
            get
            {
                if (_pinned == null) _pinned = ReadPinned();
                return _pinned.Value;
            }
        }

        private static bool ReadPinned()
        {
            if (Demo.Active) return true; // Screenshots: immer ausgeklappt
            string v;
            return !(ReadIni().TryGetValue("navpinned", out v) && v.Equals("false", StringComparison.OrdinalIgnoreCase));
        }

        private void SetNavPinned(bool pinned)
        {
            if (!Demo.Active)
            {
                var ini = ReadIni();
                ini["navpinned"] = pinned ? "true" : "false";
                WriteIni(ini);
            }
            _pinned = pinned;
            _navOpen = pinned;
            ApplyNav();
        }

        /// <summary>Ausgeklappte (nicht angepinnte) Navigation nach einer Auswahl wieder einklappen.</summary>
        private void CloseNav()
        {
            if (!NavPinned && _navOpen) { _navOpen = false; ApplyNav(); }
        }

        private void ApplyNav()
        {
            if (_nav == null || _footer == null || _navPin == null) return;
            bool pinned = NavPinned, open = pinned || _navOpen;
            int full = S(230), compact = S(68);
            _navSpacer.Width = pinned ? full : compact;
            _nav.SetBounds(0, 0, open ? full : compact, Math.Max(0, _footer.Top));
            _nav.BringToFront();
            _navPin.Visible = open;
            _navPin.Glyph = pinned ? MenuHelper.Unpin : MenuHelper.Pin;
            string pinText = pinned ? L.T("Navigation lösen (einklappbar)") : L.T("Navigation anpinnen");
            _navPin.AccessibleName = pinText;
            _navTip.SetToolTip(_navPin, pinText);
            _nav.Invalidate();
            _navPin.Invalidate();
            LayoutNav();
        }

        private int S(float v) { return (int)Math.Round(v * k); }

        /// <summary>Klick auf die Versions-Plakette einer Seite: Info-Fenster (kleines Pop-up) über dem Hauptfenster öffnen.</summary>
        public static bool ShowInfoFrom(Control c)
        {
            while (c != null && !(c is MainWindow)) c = c.Parent;
            var w = c as MainWindow;
            if (w == null) return false;
            AboutDialog.ShowFor(w);
            return true;
        }

        /// <summary>Fenster zeigen (auch aus dem Infobereich) und die Seite öffnen.</summary>
        public void Open(PageDef page)
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            ShowPage(page);
            Activate();
        }

        public PageDef Current { get { return _current; } }

        /// <summary>Hinweisleiste "Neue Version x verfügbar – installiert ist y." mit Jetzt aktualisieren, Release-Seite, Später.</summary>
        public void ShowUpdateBar(string version, bool canInstall, string blocker, Action install, Action page, Action later)
        {
            _updateInstall = install;
            _updatePage = page;
            _updateLater = later;
            version = Ui.ShortVersion(version); // Anzeige nur Haupt.Neben
            _updateBar.Text = L.F("Neue Version {0} verfügbar – installiert ist {1}.", version, Ui.DisplayVersion);
            _updateBar.Headline = L.F("Neue Version {0}", version);
            _updateBar.Detail = L.F("Installiert ist {0}", Ui.DisplayVersion);
            _updateBar.Install.Enabled = canInstall;
            if (_navTip != null) _navTip.SetToolTip(_updateBar.Install, canInstall ? L.T("Programm beenden, auf die neue Version aktualisieren und neu starten") : blocker);
            if (!_updateHost.Visible)
            {
                _updateHost.Visible = true;
                // Fenster um die Leiste vergrößern, soweit der Bildschirm reicht
                // (gemerkt in _barGrow: beim Ausblenden wird das Fenster um genau diesen Betrag wieder kleiner, gespeichert
                // wird immer ohne Leiste; sonst wüchse das Fenster mit jedem Update)
                var area = Screen.FromControl(this).WorkingArea;
                if (WindowState == FormWindowState.Normal && Bottom + _updateHost.Height <= area.Bottom)
                {
                    Height += _updateHost.Height;
                    _barGrow = _updateHost.Height;
                }
            }
        }

        public void HideUpdateBar()
        {
            if (!_updateHost.Visible) return;
            _updateHost.Visible = false;
            if (_barGrow > 0 && WindowState == FormWindowState.Normal) Height = Math.Max(MinimumSize.Height, Height - _barGrow);
            _barGrow = 0; // maximiert: nur zurücksetzen
        }

        /// <summary>Text der Leiste während des Downloads.</summary>
        public void SetUpdateBarText(string text) { _updateBar.Text = text; }

        /// <summary>Nach dem Schließen des Menüs: Markierung von "Extras" entfernen.</summary>
        public void SettingsMenuClosed()
        {
            _menuOpen = false;
            if (!_navSettings.IsDisposed) _navSettings.Selected = false;
            CloseNav();
        }

        private void LayoutNav()
        {
            if (_navQuit == null) return;
            int x = S(10), w = _nav.Width - S(20), h = S(40), y = S(12);
            _navMenu.SetBounds(x, y, S(48), h);
            _navPin.SetBounds(_nav.Width - S(10) - S(36), y + (h - S(36)) / 2, S(36), S(36));
            y += h + S(10);
            foreach (var p in _pages)
            {
                _buttons[p].SetBounds(x, y, w, h);
                y += h + S(4);
            }
            int bottom = _nav.Height - S(14);
            _navQuit.SetBounds(x, bottom - h, w, h);
            bottom -= h + S(4);
            _navSettings.SetBounds(x, bottom - h, w, h);
        }

        // ---------- Seitenwechsel ohne leeres Zwischenbild (ab 2.114) ----------
        private const int WM_SETREDRAW = 0x000B;
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);
        private int _frozen;

        /// <summary>
        /// Inhaltsbereich während action nicht zeichnen: Das bisherige Bild bleibt stehen, bis die neue Seite aufgebaut ist, dann
        /// wird sie in einem Zug gezeichnet. Nur bei sichtbarem Fenster (WM_SETREDRAW schaltet das Fenster sonst sichtbar).
        /// </summary>
        private void WithoutRedraw(Action action)
        {
            if (_frozen > 0 || !_content.IsHandleCreated || !_content.Visible) { action(); return; }
            IntPtr h = _content.Handle;
            _frozen++;
            SendMessage(h, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            try { action(); }
            finally
            {
                _frozen--;
                if (!_content.IsDisposed && _content.IsHandleCreated)
                {
                    SendMessage(_content.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                    // INVALIDATE | ERASE | ALLCHILDREN | UPDATENOW | FRAME: gleich zeichnen, nicht erst nach weiteren Nachrichten
                    RedrawWindow(_content.Handle, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0100 | 0x0400);
                }
            }
        }

        /// <summary>Seite zeigen. Die bisherige Seite bleibt mit ihren Änderungen erhalten (nichts wird verworfen).</summary>
        public void ShowPage(PageDef page)
        {
            if (_view != null && _current == page) { _view.Focus(); return; }
            WithoutRedraw(() => SwitchPage(page));
        }

        private void SwitchPage(PageDef page)
        {
            HideView();
            if (_message.Kind != StatusKind.Error && _message.Kind != StatusKind.Warning) ShowMessage("", StatusKind.Info); // Fehler und Warnungen bleiben stehen
            Form f;
            if (!_views.TryGetValue(page, out f) || f.IsDisposed) f = CreateView(page);
            _current = page;
            _view = f;
            foreach (var kv in _buttons) kv.Value.Selected = kv.Key == page;
            Text = "Monitor Dimmer - " + page.Text;
            if (page.Opened != null) page.Opened();
            f.Visible = true;
            f.BringToFront();
            _content.PerformLayout(); // Seiten, die ihre Größe selbst setzen (Monitore), wieder einpassen
            f.Focus();
        }

        private Form CreateView(PageDef page)
        {
            var f = page.Create();
            _views[page] = f;
            f.TopLevel = false;
            f.FormBorderStyle = FormBorderStyle.None;
            f.ShowInTaskbar = false;
            f.MinimumSize = Size.Empty;
            f.MaximumSize = Size.Empty;
            // Footer hat das Hauptfenster; "Schließen" entfällt (Fenster schließt über das X)
            foreach (var footer in f.Controls.OfType<SignatureFooter>().ToList()) f.Controls.Remove(footer);
            foreach (var b in AllButtons(f))
                if (b.Text == L.T("Schließen")) b.Visible = false;
            f.Dock = DockStyle.Fill; // jede Seite füllt den Inhaltsbereich
            f.Visible = false;
            _content.Controls.Add(f);
            return f;
        }

        private static IEnumerable<Button> AllButtons(Control c)
        {
            foreach (Control child in c.Controls)
            {
                var b = child as Button;
                if (b != null) yield return b;
                foreach (var inner in AllButtons(child)) yield return inner;
            }
        }

        /// <summary>Sichtbare Seite ausblenden (sie bleibt erhalten).</summary>
        private void HideView()
        {
            var f = _view;
            if (f == null) return;
            var page = _current;
            _view = null;
            if (!f.IsDisposed) f.Visible = false;
            if (page != null && page.Closed != null) page.Closed();
        }

        /// <summary>
        /// Nach „Speichern“ bzw. „Abbrechen“: alle Seiten auf den gespeicherten Stand bringen. Kann die offene Seite ihre Werte
        /// selbst neu laden, bleibt sie stehen; sonst wird sie neu aufgebaut, ohne dass der Inhalt dazwischen leer ist.
        /// </summary>
        private void RefreshViews()
        {
            var page = _current;
            var view = _view;
            if (page == null || page.Reload == null || view == null || view.IsDisposed)
            {
                WithoutRedraw(() => ResetViews(true));
                return;
            }
            foreach (var kv in _views.Where(x => x.Value != view).ToList())
            {
                _views.Remove(kv.Key);
                _content.Controls.Remove(kv.Value);
                if (!kv.Value.IsDisposed) kv.Value.Dispose();
            }
            page.Reload(view);
        }

        /// <summary>Alle Seiten verwerfen; die aktuelle Seite wird auf Wunsch frisch geöffnet.</summary>
        private void ResetViews(bool reopen)
        {
            var page = _current;
            HideView();
            foreach (var f in _views.Values.ToList())
            {
                _content.Controls.Remove(f);
                if (!f.IsDisposed) f.Dispose();
            }
            _views.Clear();
            _current = null;
            if (reopen && page != null && !IsDisposed) ShowPage(page);
        }

        /// <summary>Seiten mit ungespeicherten Änderungen, in der Reihenfolge der Navigation.</summary>
        private List<PageDef> ChangedPages()
        {
            var list = new List<PageDef>();
            foreach (var p in _pages)
            {
                Form f;
                if (!_views.TryGetValue(p, out f) || f.IsDisposed) continue;
                var page = f as ISettingsPage;
                if (page != null && page.HasChanges) list.Add(p);
            }
            return list;
        }

        public bool HasChanges { get { return ChangedPages().Count > 0; } }

        /// <summary>„Speichern“: erst alle geänderten Seiten prüfen, dann alle speichern. Bei einem Fehler die Seite zeigen.</summary>
        private void SaveAll()
        {
            var changed = ChangedPages();
            if (changed.Count == 0) { ShowMessage(L.T("Es gibt keine Änderungen."), StatusKind.Info, true); return; }
            foreach (var p in changed)
            {
                string error = ((ISettingsPage)_views[p]).CheckInput();
                if (error == null) continue;
                ShowPage(p);
                ShowMessage(changed.Count > 1 ? p.Text + ": " + error : error, StatusKind.Error);
                return;
            }
            foreach (var p in changed)
            {
                string error = p.Save != null ? p.Save(_views[p]) : null;
                if (error == null) continue;
                ShowPage(p);
                ShowMessage(error, StatusKind.Error);
                return;
            }
            RefreshViews(); // Seiten frisch aus der gespeicherten Konfiguration
            ShowMessage(changed.Count == 1 ? L.F("{0} gespeichert.", changed[0].Text) : L.F("Gespeichert: {0}.", string.Join(", ", changed.Select(x => x.Text))), StatusKind.Success);
        }

        /// <summary>„Abbrechen“: verwirft die Änderungen aller Seiten ohne Rückfrage.</summary>
        private void DiscardAll()
        {
            bool changed = HasChanges;
            RefreshViews();
            if (changed) ShowMessage(L.T("Änderungen verworfen."), StatusKind.Success);
            else ShowMessage("", StatusKind.Info);
        }

        /// <summary>
        /// Rückfrage bei ungespeicherten Änderungen (globale Vorgabe): „Nein“ ist vorausgewählt und bleibt auf der Seite.
        /// Ohne Änderungen keine Rückfrage. Rückgabe true = verwerfen bzw. nichts zu verwerfen.
        /// </summary>
        public bool ConfirmDiscard()
        {
            var changed = ChangedPages();
            if (changed.Count == 0) return true;
            // reines Einstellungsfenster: der Text nennt keine Seite (die Änderungen können auf mehreren Seiten liegen)
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            if (MessageBox.Show(this, L.T("Die Änderungen sind noch nicht gespeichert.\r\n\r\nÄnderungen verwerfen?"), "Monitor Dimmer",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                _force = true; // bestätigt: das anschließende Schließen fragt nicht noch einmal
                return true;
            }
            return false; // auf der aktuellen Seite bleiben
        }

        /// <summary>Schließen ohne Rückfrage (Programmende).</summary>
        public void ForceClose()
        {
            _force = true;
            Close();
        }

        /// <summary>„Abbrechen“/„Speichern“ unten ein- oder ausblenden: aus, solange eine Seite eine Unteransicht mit eigenem
        /// Knopfpaar zeigt (z. B. „Neue und fehlende Spiele“), damit nicht zwei Knopfpaare übereinander stehen.</summary>
        internal void ShowSaveBar(bool visible)
        {
            if (_bar.Visible != visible) _bar.Visible = visible;
        }

        /// <summary>Statuszeile (Regel „Info- und Statuszeilen“): Erfolgsmeldungen verschwinden nach 5 s, danach steht wieder
        /// die Meldung davor; kommt vorher eine neue Meldung, bleibt diese. Hinweise, Warnungen und Fehler bleiben stehen.
        /// Leerer Text leert die Zeile. „fade“ blendet auch einen Hinweis nach 5 s aus (z. B. „Es gibt keine Änderungen.“).</summary>
        public void ShowMessage(string text, StatusKind kind, bool fade = false)
        {
            text = text ?? "";
            _messageTimer.Stop();
            if ((kind == StatusKind.Success || fade) && text.Length > 0)
            {
                if (!_fading) { _prevText = _message.Text; _prevKind = _message.Kind; }
                _fading = true;
                _messageTimer.Start();
            }
            else { _prevText = ""; _fading = false; }
            _message.SetMessage(text, kind);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            // Schließen über das X: bei ungespeicherten Änderungen erst nachfragen; das Programm läuft im Infobereich weiter
            if (!_force && e.CloseReason == CloseReason.UserClosing && !ConfirmDiscard()) { e.Cancel = true; return; }
            SavePlacement(); // beim Schließen, Wechsel in den Infobereich und vor dem Update-Neustart (ForceClose)
            ResetViews(false);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _messageTimer.Stop();
            _messageTimer.Dispose();
            _navTimer.Stop();
            _navTimer.Dispose();
            _navHover.Stop();
            _navHover.Dispose();
            _placeTimer.Stop();
            _placeTimer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
