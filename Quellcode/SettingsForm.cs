// Monitor Dimmer – Seite „Allgemein“ (Einstellungen des Programms)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace MonitorDimmer
{
    /// <summary>Werte der Seite „Allgemein“ (beim Öffnen bzw. zum Speichern).</summary>
    internal sealed class SettingsValues
    {
        /// <summary>Sprache: Code (z. B. „de“, „en“) oder L.AutoSetting.</summary>
        public string Language;
        public bool Autostart;
        /// <summary>„Mit Windows starten“ wurde auf der Seite umgeschaltet (nur dann beim Speichern übernehmen).</summary>
        public bool AutostartChanged;
        public bool Smooth;
        /// <summary>Zeilenhöhe der Hauptlisten in Einheiten (24, 40, 44, 48; lokal, ab 2.97).</summary>
        public int RowUnits = 44;
        public bool UpdateCheck;
        public bool UpdateAutoInstall;
    }

    /// <summary>
    /// Einstellungen des Programms als Seite im Fenster (globale Vorgabe „Einstellungsseiten › Einheitliche Anordnung“,
    /// Referenz Wake on LAN ab 1.113.2026.1204, SettingsForm.cs). Feste Reihenfolge der Karten: Allgemein, Start und
    /// Hintergrund, Dimmen und Darstellung (Fachkarten), Fenster, Updates, Sichern und Wiederherstellen. Jede Einstellung und Aktion ist
    /// eine Zeile mit Titel, grauer Erklärung und Bedienelement rechts; schmal eine Spalte, ab 900 × Skalierung zwei.
    /// Übernommen wird erst mit „Speichern“ im Hauptfenster; Aktionen (Ordner öffnen, Standardgröße) wirken sofort.
    /// </summary>
    internal sealed class SettingsForm : Form, ISettingsPage
    {
        private readonly float k;
        private readonly Panel _body;
        private readonly List<CardPanel> _cards = new List<CardPanel>();
        private readonly Dictionary<CardPanel, Label> _titles = new Dictionary<CardPanel, Label>();
        private readonly List<RowRef> _rows = new List<RowRef>();
        private readonly ModernButton _language, _rowHeight;
        private int _rowUnits;
        private readonly ModernCheck _autostart, _smooth, _check, _auto;
        private bool _autostartWas;
        private string _selected;
        private string _initial;
        private bool _arranging;

        // Aktionen (sofort, ohne Speichern)
        public Action OpenBackups, OpenDataFolder, ResetSize;

        /// <summary>Ergebnis nach CheckInput (für das Speichern).</summary>
        public SettingsValues Result { get; private set; }

        private sealed class RowRef
        {
            public CardPanel Card;
            public Label Title, Desc;
            public Control Right; // Schalter, Auswahl oder Knopf
        }

        public SettingsForm(SettingsValues values, Icon icon)
        {
            Text = "Monitor Dimmer - " + L.T("Allgemein");
            if (icon != null) Icon = icon;
            StartPosition = FormStartPosition.Manual;
            BackColor = Ui.Back;
            Font = new Font("Segoe UI", 9.5f);
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            ClientSize = new Size(S(980), S(680));

            var head = new HeaderPanel(L.T("Allgemein"), L.T("Sprache, Start, Dimmen, Darstellung, Fenster und Updates"), k);
            _body = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Back, AutoScroll = true };
            _body.AutoScrollMargin = new Size(0, S(16)); // Abstand unter der letzten Karte

            // ---------- Allgemein ----------
            var general = NewCard(L.T("Allgemein"));
            _selected = L.ParseSetting(values.Language);
            _language = new ModernButton(LanguageName(_selected), '\0', false, k)
            {
                Chevron = true,
                Kind = ButtonKind.Row,
                MinWidthUnits = 180,
                Font = new Font("Segoe UI", 9.5f),
                Margin = Padding.Empty
            };
            _language.UpdateSize();
            _language.AccessibleName = L.T("Sprache wählen");
            _language.Click += (s, e) => ShowLanguageMenu();
            AddRow(general, L.T("Sprache"), L.T("„Automatisch“ richtet sich nach der Anzeigesprache von Windows."), _language);

            // ---------- Start und Hintergrund ----------
            var start = NewCard(L.T("Start und Hintergrund"));
            _autostart = Switch(start, L.T("Mit Windows starten"), L.T("Startet bei der Anmeldung mit Administratorrechten über die Aufgabenplanung (nur aus einem geschützten Ordner, z. B. unter „Programme“)."), values.Autostart);
            _autostartWas = values.Autostart;

            // ---------- Dimmen (Fachkarte) ----------
            var dimming = NewCard(L.T("Dimmen"));
            _smooth = Switch(dimming, L.T("Sanft überblenden"), L.T("Ändert die Helligkeit beim Profilwechsel in mehreren Schritten, statt zu springen."), values.Smooth);

            // ---------- Darstellung (Fachkarte, ab 2.97): Zeilenhöhe der Hauptlisten ----------
            var display = NewCard(L.T("Darstellung"));
            _rowUnits = values.RowUnits == 24 || values.RowUnits == 40 || values.RowUnits == 48 ? values.RowUnits : 44;
            _rowHeight = new ModernButton(RowName(_rowUnits), '\0', false, k)
            {
                Chevron = true,
                Kind = ButtonKind.Row,
                MinWidthUnits = 180,
                Font = new Font("Segoe UI", 9.5f),
                Margin = Padding.Empty
            };
            _rowHeight.UpdateSize();
            _rowHeight.AccessibleName = L.T("Zeilenhöhe");
            _rowHeight.Click += (s, e) => ShowRowHeightMenu();
            AddRow(display, L.T("Zeilenhöhe"), L.T("Höhe der Zeilen in den Listen Aktionen, Spieleliste und Tastenkürzel."), _rowHeight);

            // ---------- Fenster ----------
            var window = NewCard(L.T("Fenster"));
            ActionRow(window, L.T("Standardgröße wiederherstellen"), L.T("Setzt Größe und Bildschirm des Fensters auf den Ausgangszustand zurück."), L.T("Wiederherstellen"), MenuHelper.Restore, () => ResetSize); // Wiederherstellen E7A7

            // ---------- Updates ----------
            var updates = NewCard(L.T("Updates"));
            _check = Switch(updates, L.T("Automatisch prüfen"), L.T("Kurz nach jedem Start und alle 6 Stunden auf GitHub nach einer neuen Version sehen."), values.UpdateCheck);
            _auto = Switch(updates, L.T("Automatisch aktualisieren"), L.T("Eine neue Version ohne Rückfrage installieren, sobald Monitor Dimmer nicht beschäftigt ist. Monitor Dimmer startet danach von selbst neu (im Infobereich, wenn das Fenster vorher zu war)."), values.UpdateCheck && values.UpdateAutoInstall);
            // abhängiger Schalter: sofort sichtbar, übernommen erst beim Speichern
            _check.CheckedChanged += (s, e) => { _auto.Enabled = _check.Checked; if (!_check.Checked) _auto.Checked = false; };
            _auto.Enabled = _check.Checked;

            // ---------- Sichern und Wiederherstellen ----------
            var backup = NewCard(L.T("Sichern und Wiederherstellen"));
            ActionRow(backup, L.T("Sicherungen"), L.T("Vor jedem Speichern wird die Konfiguration mit Versionen gesichert."), L.T("Öffnen"), MenuHelper.Folder, () => OpenBackups); // „Öffnen“ immer mit Ordner E838
            ActionRow(backup, L.T("Datenordner"), L.T("Konfiguration, Sicherungen und Protokoll unter %LOCALAPPDATA%\\Monitor Dimmer."), L.T("Öffnen"), MenuHelper.Folder, () => OpenDataFolder);

            foreach (var c in _cards) _body.Controls.Add(c);
            Controls.Add(_body);
            Controls.Add(head);
            // Footer hat das Hauptfenster
            _initial = State();

            // selbst angeordnete Bildlauf-Seite: erst anordnen, wenn die Seite im Fenster sitzt (globale Vorgabe)
            _body.HandleCreated += (s, e) => { Arrange(); _body.PerformLayout(); };
            _body.Resize += (s, e) => Arrange();
            Theme.Apply(this);
        }

        /// <summary>
        /// Gespeicherten Stand auf der offenen Seite zeigen (nach „Speichern“ bzw. „Abbrechen“, ab 2.114): nur die Werte setzen,
        /// die Seite wird nicht neu aufgebaut. Es zeichnen sich nur die Bedienelemente neu, die sich ändern.
        /// </summary>
        public void Reload(SettingsValues values)
        {
            _selected = L.ParseSetting(values.Language);
            _rowUnits = values.RowUnits == 24 || values.RowUnits == 40 || values.RowUnits == 48 ? values.RowUnits : 44;
            string language = LanguageName(_selected), row = RowName(_rowUnits);
            if (_language.Text != language || _rowHeight.Text != row)
            {
                _language.Text = language;
                _rowHeight.Text = row;
                Arrange(); // Breite der Auswahlfelder kann sich ändern
            }
            _autostart.Checked = values.Autostart;
            _autostartWas = values.Autostart;
            _smooth.Checked = values.Smooth;
            _check.Checked = values.UpdateCheck; // schaltet „Automatisch aktualisieren“ mit frei bzw. aus
            _auto.Checked = values.UpdateCheck && values.UpdateAutoInstall;
            _initial = State();
        }

        private int S(float v) { return (int)Math.Round(v * k); }

        // ================================================================== Karten und Zeilen

        private CardPanel NewCard(string title)
        {
            var card = new CardPanel(k);
            var t = new Label
            {
                Text = title,
                Font = new Font("Segoe UI Semibold", 11.5f),
                ForeColor = Ui.Text,
                BackColor = Ui.Card,
                AutoSize = true,
                UseMnemonic = false,
                Location = new Point(S(20), S(16))
            };
            card.Controls.Add(t);
            _titles[card] = t;
            _cards.Add(card);
            return card;
        }

        private void AddRow(CardPanel card, string title, string desc, Control right)
        {
            var t = new Label { Text = title, ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = true, UseMnemonic = false };
            var d = new Label { Text = desc, ForeColor = Ui.Muted, BackColor = Ui.Card, AutoSize = false, UseMnemonic = false, Font = new Font("Segoe UI", 8.75f) };
            right.EnabledChanged += (s, e) => { t.ForeColor = right.Enabled ? Ui.Text : Ui.Disabled; };
            card.Controls.Add(t);
            card.Controls.Add(d);
            card.Controls.Add(right);
            _rows.Add(new RowRef { Card = card, Title = t, Desc = d, Right = right });
        }

        /// <summary>Einstellungszeile: Titel, darunter grau die Erklärung, rechts der Schalter (Klick auf den Titel schaltet um).</summary>
        private ModernCheck Switch(CardPanel card, string title, string desc, bool value)
        {
            var sw = new ModernCheck("", k) { Checked = value, Width = S(46), BackColor = Ui.Card, AccessibleName = title };
            AddRow(card, title, desc, sw);
            var t = _rows[_rows.Count - 1].Title;
            t.Cursor = Cursors.Hand;
            t.Click += (s, e) => { if (sw.Enabled) sw.Checked = !sw.Checked; };
            return sw;
        }

        /// <summary>Aktionszeile: Titel, grau die Erklärung, rechts ein Knopf (wirkt sofort).</summary>
        private void ActionRow(CardPanel card, string title, string desc, string button, char glyph, Func<Action> action)
        {
            var b = new ModernButton(button, glyph, false, k) { Kind = ButtonKind.Row, Margin = Padding.Empty, AccessibleName = title };
            b.UpdateSize();
            b.Click += (s, e) => { var a = action(); if (a != null) a(); };
            AddRow(card, title, desc, b);
        }

        // ================================================================== Sprache (Auswahlfeld mit Menü)

        private void ShowLanguageMenu()
        {
            var mb = new ModernMenuBuilder(_language);
            var menu = mb.CreateMenu();
            // „Automatisch (…)“ oben, darunter die vorhandenen Sprachen in fester Reihenfolge mit eigenem Namen
            var options = new List<string> { L.AutoSetting };
            foreach (var lang in L.Languages) options.Add(lang.Code);
            foreach (var option in options)
            {
                var o = option;
                var it = mb.Item(LanguageName(o), '\0', () =>
                {
                    _selected = o;
                    _language.Text = LanguageName(o);
                    Arrange(); // Breite des Auswahlfelds kann sich ändern
                });
                it.Checked = o == _selected;
                it.Radio = true;
                menu.Items.Add(it);
            }
            menu.Closed += (s, e) => _language.BeginInvoke(new Action(menu.Dispose));
            // unter dem Auswahlfeld, reicht der Platz nicht: darüber (das Feld bleibt sichtbar)
            MenuHelper.ShowOnScreen(menu, _language, new Point(0, _language.Height + S(2)), false);
        }

        // ================================================================== Zeilenhöhe (Auswahlfeld mit Menü)

        private static string RowName(int units)
        {
            return units == 24 ? L.T("Sehr kompakt") : units == 40 ? L.T("Kompakt")
                : units == 48 ? L.T("Groß") : L.T("Normal");
        }

        private void ShowRowHeightMenu()
        {
            var mb = new ModernMenuBuilder(_rowHeight);
            var menu = mb.CreateMenu();
            // „Sehr kompakt“ (24) zusätzlich zu den Stufen der Vorgabe, wie KeePass Fluent Theme (Wunsch des Nutzers)
            foreach (int option in new[] { 24, 40, 44, 48 })
            {
                int o = option;
                var it = mb.Item(RowName(o), '\0', () =>
                {
                    _rowUnits = o;
                    _rowHeight.Text = RowName(o);
                    Arrange(); // Breite des Auswahlfelds kann sich ändern
                });
                it.Checked = o == _rowUnits;
                it.Radio = true;
                menu.Items.Add(it);
            }
            menu.Closed += (s, e) => _rowHeight.BeginInvoke(new Action(menu.Dispose));
            MenuHelper.ShowOnScreen(menu, _rowHeight, new Point(0, _rowHeight.Height + S(2)), false);
        }

        // ================================================================== Anordnung

        private int TextHeight(Label l, int width)
        {
            if (string.IsNullOrEmpty(l.Text)) return 0;
            return TextRenderer.MeasureText(l.Text, l.Font, new Size(Math.Max(10, width), 0),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height + S(2);
        }

        /// <summary>Zeilen einer Karte bei Breite W anordnen; Rückgabe: Höhe der Karte.</summary>
        private int LayoutCard(CardPanel card, int W)
        {
            int y = S(52);
            foreach (var r in _rows)
            {
                if (r.Card != card) continue;
                int dw = Math.Max(S(10), W - S(20) - r.Right.Width - S(32));
                int dh = Math.Max(S(20), TextHeight(r.Desc, dw));
                int h = Math.Max(S(64), S(31) + dh + S(10));
                r.Right.SetBounds(W - S(20) - r.Right.Width, y + (h - r.Right.Height) / 2, r.Right.Width, r.Right.Height);
                r.Title.Location = new Point(S(20), y + S(10));
                r.Desc.SetBounds(S(20), y + S(31), dw, dh);
                y += h;
            }
            return y + S(8);
        }

        /// <summary>Name im Sprachmenü: Name der Sprache in ihr selbst, „Automatisch (…)“ mit der erkannten Sprache.</summary>
        private static string LanguageName(string setting)
        {
            string s = L.ParseSetting(setting);
            return s == L.AutoSetting ? L.F("Automatisch ({0})", L.AutoLanguage.NativeName) : L.Find(s).NativeName;
        }

        /// <summary>
        /// Karten anordnen: schmal eine Spalte, ab 900 × Skalierung zwei Spalten (jede Karte der Reihe nach in die kürzere),
        /// keine Höchstbreite (ab 2.103, die Karten wachsen mit der Fensterbreite). Nicht, solange die Seite noch nicht im Fenster sitzt oder minimiert ist.
        /// </summary>
        private void Arrange()
        {
            if (_arranging || !_body.IsHandleCreated) return;
            var form = _body.FindForm();
            var top = form != null ? form.TopLevelControl as Form : null;
            if (top != null && top.WindowState == FormWindowState.Minimized) return;
            int width = _body.ClientSize.Width;
            if (width < S(400)) return;
            _arranging = true;
            try
            {
                int scrollY = -_body.AutoScrollPosition.Y;
                _body.SuspendLayout();
                int pad = S(28), gap = S(16);
                int W = width - 2 * pad;
                bool two = W >= S(900);
                int y = S(4) - scrollY;
                if (two)
                {
                    int cw = (W - gap) / 2, cw2 = W - gap - cw, rx = pad + cw + gap;
                    int ly = y, ry = y;
                    foreach (var c in _cards)
                    {
                        bool left = ly <= ry;
                        int w = left ? cw : cw2;
                        int h = LayoutCard(c, w);
                        if (left) { c.SetBounds(pad, ly, w, h); ly += h + gap; }
                        else { c.SetBounds(rx, ry, w, h); ry += h + gap; }
                    }
                }
                else
                {
                    int ly = y;
                    foreach (var c in _cards)
                    {
                        int h = LayoutCard(c, W);
                        c.SetBounds(pad, ly, W, h);
                        ly += h + gap;
                    }
                }
                _body.ResumeLayout(true);
            }
            finally
            {
                _arranging = false;
            }
        }

        // ================================================================== ISettingsPage

        private string State()
        {
            return _selected + "|" + _autostart.Checked + "|" + _smooth.Checked + "|" + _rowUnits + "|" + _check.Checked + "|" + _auto.Checked;
        }

        public bool HasChanges { get { return State() != _initial; } }

        public string CheckInput()
        {
            Result = new SettingsValues
            {
                Language = _selected,
                Autostart = _autostart.Checked,
                AutostartChanged = _autostart.Checked != _autostartWas,
                Smooth = _smooth.Checked,
                RowUnits = _rowUnits,
                UpdateCheck = _check.Checked,
                UpdateAutoInstall = _check.Checked && _auto.Checked
            };
            return null;
        }
    }
}
