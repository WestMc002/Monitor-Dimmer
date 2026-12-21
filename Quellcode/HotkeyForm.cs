// Monitor Dimmer – Fenster „Tastenkürzel“
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MonitorDimmer
{
    /// <summary>Beschreibung der verfügbaren Hotkey-Aktionen.</summary>
    internal static class HotkeyActions
    {
        public sealed class Info
        {
            public string Id;
            public string TitleId, HelpId;
            public bool NeedsProfile;
            /// <summary>Titel und Erklärung in der eingestellten Sprache.</summary>
            public string Title { get { return L.T(TitleId); } }
            public string Help { get { return L.T(HelpId); } }
            public override string ToString() { return Title; }
        }

        public static readonly List<Info> All = new List<Info>
        {
            new Info { Id = "TogglePause", TitleId = "Umschalten: Deaktiviert ↔ Automatik", HelpId = "1. Druck: Monitore ungedimmt, die Spielerkennung pausiert.\r\n2. Druck: zurück zur Automatik." },
            new Info { Id = "EnforceProfile", TitleId = "Umschalten: Profil ↔ Automatik", HelpId = "1. Druck: das gewählte Profil wird eingeschaltet, die Spielerkennung pausiert.\r\n2. Druck: zurück zur Automatik.", NeedsProfile = true },
            new Info { Id = "SetProfile", TitleId = "Profil erzwingen", HelpId = "Schaltet das gewählte Profil ein. Weitere Drücke ändern nichts.\r\nZurück über „Automatik einschalten“ oder das Menü.", NeedsProfile = true },
            new Info { Id = "Automatic", TitleId = "Automatik einschalten", HelpId = "Schaltet die Automatik ein: Das Profil richtet sich nach dem Spiel im Vordergrund." },
            new Info { Id = "AddForegroundProcess", TitleId = "Aktives Spiel zur Liste hinzufügen", HelpId = "Nimmt das zuletzt aktive Programm (z. B. das laufende Spiel) in die Spieleliste des gewählten Profils auf.", NeedsProfile = true },
            new Info { Id = "Reapply", TitleId = "Profil erneut anwenden", HelpId = "Sendet Helligkeit und Kontrast des aktuellen Profils noch einmal an die Monitore,\r\nz. B. wenn ein Monitor seine Werte verloren hat." },
            new Info { Id = "ShowMonitors", TitleId = "Monitore anzeigen", HelpId = "Öffnet die Monitor-Übersicht und blendet auf jedem Monitor seine Nummer ein." },
            new Info { Id = "ShowGameList", TitleId = "Spieleliste öffnen", HelpId = "Öffnet das Fenster „Spieleliste“." }
        };

        public static Info Find(string id)
        {
            return All.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        // ---------- Tasten: Speicherform "Ctrl+Alt+F10", Anzeige "Strg+Alt+F10" ----------

        public static string Display(string keys)
        {
            if (string.IsNullOrWhiteSpace(keys)) return "";
            var parts = keys.Split('+').Select(p => p.Trim()).Where(p => p.Length > 0).Select(p =>
            {
                string l = p.ToLowerInvariant();
                if (l == "ctrl" || l == "control" || l == "strg") return De ? "Strg" : "Ctrl";
                if (l == "shift" || l == "umschalt") return De ? "Umschalt" : "Shift";
                if (l == "alt") return "Alt";
                if (l == "win") return "Win";
                return KeyName(p);
            });
            return string.Join(" + ", parts);
        }

        /// <summary>Tastennamen wie auf deutschen bzw. englischen Tastaturen (nur Anzeige, gespeichert wird "Ctrl+Alt+F10").</summary>
        public static bool De { get { return L.German; } }

        public static string KeyName(string key)
        {
            if (key.Length == 2 && key[0] == 'D' && char.IsDigit(key[1])) return key.Substring(1);
            switch (key.ToLowerInvariant())
            {
                case "next": return De ? "Bild ab" : "Page Down";
                case "pagedown": return De ? "Bild ab" : "Page Down";
                case "prior": return De ? "Bild auf" : "Page Up";
                case "pageup": return De ? "Bild auf" : "Page Up";
                case "insert": return De ? "Einfg" : "Ins";
                case "delete": return De ? "Entf" : "Del";
                case "home": return De ? "Pos1" : "Home";
                case "end": return De ? "Ende" : "End";
                case "pause": return "Pause";
                case "scroll": return De ? "Rollen" : "Scroll Lock";
                case "space": return De ? "Leertaste" : "Space";
            }
            if (key.StartsWith("NumPad", StringComparison.OrdinalIgnoreCase)) return "Num " + key.Substring(6);
            return key;
        }

        /// <summary>Normalisiert für den Vergleich (Reihenfolge der Modifikatoren egal).</summary>
        public static string Normalize(string keys)
        {
            if (string.IsNullOrWhiteSpace(keys)) return "";
            var parts = keys.Split('+').Select(p => p.Trim().ToLowerInvariant()).Where(p => p.Length > 0).Select(p =>
                p == "strg" || p == "control" ? "ctrl" : p == "umschalt" ? "shift" : p).ToList();
            var mods = new[] { "ctrl", "alt", "shift", "win" }.Where(parts.Contains);
            var rest = parts.Where(p => p != "ctrl" && p != "alt" && p != "shift" && p != "win");
            return string.Join("+", mods.Concat(rest));
        }

        public static bool HasModifier(string keys)
        {
            string n = Normalize(keys);
            return n.Contains("ctrl+") || n.Contains("alt+") || n.Contains("win+") || n.StartsWith("ctrl") || n.StartsWith("alt") || n.StartsWith("win");
        }
    }

    /// <summary>Fenster zum Anzeigen und Ändern der Tastenkürzel.</summary>
    internal sealed class HotkeyForm : Form, ISettingsPage
    {
        private static Color CBack { get { return Theme.Map(Color.FromArgb(243, 243, 243)); } }
        private static Color CText { get { return Theme.Map(Color.FromArgb(27, 27, 27)); } }
        private static Color CMuted { get { return Theme.Map(Color.FromArgb(97, 97, 97)); } }
        private static Color COk { get { return Theme.Map(Color.FromArgb(15, 123, 15)); } }
        private static Color CBad { get { return Theme.Map(Color.FromArgb(196, 43, 28)); } }

        private readonly BufferedListView _list;
        private readonly List<HotkeyDef> _items;
        private readonly AppConfig _config;
        private readonly Func<string, string> _status;
        private readonly ModernButton _edit, _remove, _up, _down;
        private readonly Label _count;
        private readonly string _initial; // Stand beim Öffnen, für HasChanges
        private int _sortColumn = -1;
        private bool _sortDescending;
        private float k = 1f;

        public List<HotkeyDef> Result { get { return _items; } }

        public HotkeyForm(AppConfig config, Func<string, string> status, Icon icon)
        {
            _config = config;
            _status = status;
            _items = config.Hotkeys.Select(h => new HotkeyDef { Keys = h.Keys, Action = h.Action, Profile = h.Profile }).ToList();
            _initial = State();

            Text = "Monitor Dimmer - " + L.T("Tastenkürzel");
            if (icon != null) Icon = icon;
            StartPosition = FormStartPosition.Manual;
            BackColor = CBack;
            Font = new Font("Segoe UI", 9f);
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            ClientSize = new Size(S(980), S(680));
            MinimumSize = new Size(S(640), S(320));

            var head = new HeaderPanel(L.T("Tastenkürzel"), L.T("Gelten systemweit, auch im Spiel"), k);

            _list = new BufferedListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                HideSelection = false,
                BorderStyle = BorderStyle.None,
                BackColor = Ui.Card,
                Font = new Font("Segoe UI", 9.5f),
                Sortable = true,
                FollowsRowSetting = true, // Hauptliste: Einstellung „Zeilenhöhe“ (ab 2.97)
                AllowReorder = true       // Reihenfolge per Ziehen, Sortieren per Klick auf den Spaltenkopf (ab 2.97)
            };
            _list.Reordered += (from, to) =>
            {
                if (from < 0 || from >= _items.Count || to < 0 || to >= _items.Count) return;
                var h = _items[from];
                _items.RemoveAt(from);
                _items.Insert(to, h);
                // Reihenfolge entspricht keiner Sortierung mehr: Pfeil im Spaltenkopf ausblenden
                _sortColumn = -1;
                _list.SortColumn = -1;
                FillList();
                Select(h);
            };
            _list.Columns.Add(L.T("Tastenkürzel"), S(190));
            _list.Columns.Add(L.T("Aktion"), S(300));
            _list.Columns.Add(L.T("Profil"), S(200));
            _list.Columns.Add(L.T("Status"), S(130));
            _list.DoubleClick += (s, e) => EditSelected();
            _list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
            ModernToolTip.AttachItems(_list); // Hinweise im Programmdesign statt des Windows-Hinweises
            _list.SelectedIndexChanged += (s, e) => UpdateButtons();
            _list.ColumnClick += (s, e) => SortBy(e.Column);
            _list.Resize += (s, e) => StretchLastColumn();

            var body = new Panel { Dock = DockStyle.Fill, BackColor = CBack, Padding = new Padding(S(28), 0, S(28), 0) };
            // ab 2.96 „Listen in Karten“: Überschrift über der Karte, die Liste mit Spaltenkopf ist die Karte
            var card = new Panel { Dock = DockStyle.Fill, BackColor = CBack };
            var cardHead = new Panel { Dock = DockStyle.Top, Height = S(40), BackColor = CBack };
            var cardTitle = new Label { Text = L.T("Kürzel"), Font = new Font("Segoe UI Semibold", 11f), ForeColor = CText, AutoSize = true, Location = new Point(0, S(4)), BackColor = Color.Transparent };
            _count = new Label { ForeColor = CMuted, AutoSize = true, Font = new Font("Segoe UI", 10f), Location = new Point(S(80), S(6)), BackColor = Color.Transparent };
            cardHead.Controls.Add(cardTitle);
            cardHead.Controls.Add(_count);
            cardHead.Layout += (s, e) => _count.Left = cardTitle.Right + S(16);
            card.Controls.Add(new ListCard(_list, k, true) { Dock = DockStyle.Fill });
            card.Controls.Add(cardHead);

            var actions = new Panel { Dock = DockStyle.Bottom, Height = S(72), BackColor = CBack };
            var left = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = CBack, Padding = new Padding(0, S(16), 0, 0) };
            var add = new ModernButton(L.T("Hinzufügen"), '\uE710', true, k) { Kind = ButtonKind.Bar }; // Hauptaktion blau
            add.Click += (s, e) => AddNew();
            _edit = new ModernButton(L.T("Bearbeiten"), '\uE70F', false, k) { Kind = ButtonKind.Bar };
            _edit.Click += (s, e) => EditSelected();
            _remove = new ModernButton(L.T("Entfernen"), '\uE74D', false, k) { Kind = ButtonKind.Bar };
            _remove.Click += (s, e) => RemoveSelected();
            _up = new ModernButton("", '\uE70E', false, k) { Kind = ButtonKind.Bar };
            _up.Click += (s, e) => MoveSelected(-1);
            _down = new ModernButton("", '\uE70D', false, k) { Kind = ButtonKind.Bar };
            _down.Click += (s, e) => MoveSelected(1);
            var tip = new ModernToolTip();
            tip.SetToolTip(_up, L.T("Nach oben schieben"));
            tip.SetToolTip(_down, L.T("Nach unten schieben"));
            left.Controls.AddRange(new Control[] { add, _edit, _remove, _up, _down });

            actions.Controls.Add(left);
            ButtonRow.Fit(actions, left, null); // schmal: Knöpfe nur mit Symbol („Speichern“ und „Abbrechen“ hat das Hauptfenster)

            var info = new InfoBanner(L.T("Solange diese Seite zu sehen ist, sind die Tastenkürzel abgeschaltet.\nKlick auf eine Spaltenüberschrift sortiert; verschieben mit der Maus oder den Pfeilen."), k) { Dock = DockStyle.Bottom };

            body.Controls.Add(card);
            body.Controls.Add(actions);
            body.Controls.Add(info);

            Controls.Add(body);
            Controls.Add(head);
            Controls.Add(new SignatureFooter(k));
            FillList();
            Load += (s, e) => WindowPlacement.Center(this);
            Theme.Apply(this);
        }

        private int S(float v) { return (int)Math.Round(v * k); }

        private void FillList()
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            var dupes = _items.GroupBy(h => HotkeyActions.Normalize(h.Keys)).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            foreach (var h in _items)
            {
                var info = HotkeyActions.Find(h.Action);
                var item = new ListViewItem(HotkeyActions.Display(h.Keys)) { Tag = h, UseItemStyleForSubItems = false };
                if (info != null) item.ToolTipText = info.Title + "\r\n\r\n" + info.Help;
                item.Font = new Font(_list.Font, FontStyle.Bold);
                item.SubItems.Add(info != null ? info.Title : L.F("Unbekannt: {0}", h.Action));
                var prof = info != null && info.NeedsProfile ? _config.Find(h.Profile ?? "") : null;
                item.SubItems.Add(info != null && info.NeedsProfile ? (prof != null ? prof.Title : (h.Profile ?? L.T("(Standard)"))) : "");

                string st; Color c;
                if (dupes.Contains(HotkeyActions.Normalize(h.Keys))) { st = "✗ " + L.T("doppelt"); c = CBad; }
                else
                {
                    string err = _status(HotkeyActions.Normalize(h.Keys));
                    if (err == null) { st = L.T("neu / geändert"); c = CMuted; }
                    else if (err.Length == 0) { st = "✓ " + L.T("aktiv"); c = COk; }
                    else { st = "✗ " + L.T("belegt"); c = CBad; }
                }
                var sub = item.SubItems.Add(st);
                sub.ForeColor = c;
                _list.Items.Add(item);
            }
            _list.EndUpdate();
            FitColumns();
            if (_count != null) _count.Text = L.F(_items.Count == 1 ? "1 Eintrag" : "{0} Einträge", _items.Count);
            UpdateButtons();
        }

        // ================================================================== Sortieren / Spalten

        private string SortKey(HotkeyDef h, int column)
        {
            var info = HotkeyActions.Find(h.Action);
            switch (column)
            {
                case 0:
                    // Erst nach Haupttaste (F8 vor F9 vor F10), dann nach Modifikatoren
                    string n = HotkeyActions.Normalize(h.Keys);
                    string key = n.Contains("+") ? n.Substring(n.LastIndexOf('+') + 1) : n;
                    int num;
                    if (key.StartsWith("f") && int.TryParse(key.Substring(1), out num)) key = "f" + num.ToString("D2");
                    return key + "|" + n;
                case 1: return info != null ? info.Title : h.Action;
                case 2:
                    var p = _config.Find(h.Profile ?? "");
                    return p != null ? p.Title : (h.Profile ?? "");
                default:
                    string st = _status(HotkeyActions.Normalize(h.Keys));
                    return st == null ? "1" : st.Length == 0 ? "0" : "2";
            }
        }

        private void SortBy(int column)
        {
            if (_sortColumn == column) _sortDescending = !_sortDescending;
            else { _sortColumn = column; _sortDescending = false; }
            _list.SortColumn = _sortColumn; // Sortierpfeil im Spaltenkopf
            _list.SortDescending = _sortDescending;
            var sel = Selected;
            var sorted = _sortDescending
                ? _items.OrderByDescending(h => SortKey(h, column), StringComparer.CurrentCultureIgnoreCase).ToList()
                : _items.OrderBy(h => SortKey(h, column), StringComparer.CurrentCultureIgnoreCase).ToList();
            _items.Clear();
            _items.AddRange(sorted);
            FillList();
            if (sel != null) Select(sel);
        }

        private void MoveSelected(int delta)
        {
            var h = Selected;
            if (h == null) return;
            int i = _items.IndexOf(h), j = i + delta;
            if (j < 0 || j >= _items.Count) return;
            _items.RemoveAt(i);
            _items.Insert(j, h);
            _sortColumn = -1;
            _list.SortColumn = -1;
            FillList();
            Select(h);
        }

        private void FitColumns()
        {
            ListViewHelper.Fit(_list, S(24), 2); // Profil bekommt den restlichen Platz, Status bleibt schmal
        }

        private void StretchLastColumn()
        {
            ListViewHelper.Stretch(_list);
        }

        private void UpdateButtons()
        {
            bool sel = _list.SelectedItems.Count > 0;
            _edit.Enabled = sel;
            _remove.Enabled = sel;
            int idx = sel ? _items.IndexOf(Selected) : -1;
            _up.Enabled = idx > 0;
            _down.Enabled = idx >= 0 && idx < _items.Count - 1;
            // Grund als Tooltip, solange ein Knopf nicht verfügbar ist („Knopfgröße und Aussehen“)
            string none = sel ? null : L.T("Erst ein Tastenkürzel markieren");
            _edit.DisabledReason = _remove.DisabledReason = none;
            _up.DisabledReason = none ?? L.T("Steht schon ganz oben");
            _down.DisabledReason = none ?? L.T("Steht schon ganz unten");
        }

        private HotkeyDef Selected
        {
            get { return _list.SelectedItems.Count == 0 ? null : (HotkeyDef)_list.SelectedItems[0].Tag; }
        }

        private void AddNew()
        {
            var h = new HotkeyDef { Keys = "", Action = "TogglePause" };
            using (var dlg = new HotkeyEditDialog(h, _config, Icon))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _items.Add(h);
                FillList();
                Select(h);
            }
        }

        private void EditSelected()
        {
            var h = Selected;
            if (h == null) return;
            using (var dlg = new HotkeyEditDialog(h, _config, Icon))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                FillList();
                Select(h);
            }
        }

        private void RemoveSelected()
        {
            var h = Selected;
            if (h == null) return;
            _items.Remove(h);
            FillList();
        }

        private void Select(HotkeyDef h)
        {
            foreach (ListViewItem i in _list.Items)
                if (i.Tag == h) { i.Selected = true; i.EnsureVisible(); }
            _list.Focus();
        }

        // ---------- ISettingsPage: das Hauptfenster speichert alle Seiten gemeinsam ----------

        /// <summary>Alle Einträge als Text (Reihenfolge zählt mit), zum Vergleich mit dem Stand beim Öffnen.</summary>
        private string State()
        {
            return string.Join("\n", _items.Select(h => h.Keys + "\t" + h.Action + "\t" + h.Profile));
        }

        public bool HasChanges { get { return State() != _initial; } }

        public string CheckInput()
        {
            var dupes = _items.GroupBy(h => HotkeyActions.Normalize(h.Keys)).Where(g => g.Count() > 1).ToList();
            if (dupes.Count > 0)
                return L.T("Mehrfach vergeben:") + " " + string.Join(", ", dupes.Select(g => HotkeyActions.Display(g.First().Keys)));
            return null;
        }
    }

    /// <summary>Ein Tastenkürzel bearbeiten: Kombination aufnehmen, Aktion und Profil wählen.</summary>
    internal sealed class HotkeyEditDialog : Form
    {
        private readonly HotkeyDef _def;
        private readonly HotkeyBox _box;
        private readonly ComboBox _action, _profile;
        private readonly Label _help, _desc;
        // Eingabehinweis („Design › Info- und Statuszeilen“, Ausnahme Eingabehinweise): über die Inhaltsbreite direkt über
        // den Knöpfen, bis zwei Zeilen, gleiches Aussehen wie die Statuszeile; das Fenster wird dadurch nicht höher
        private readonly StatusLine _hint;
        private readonly ToolTip _tip;
        private float k = 1f;

        public HotkeyEditDialog(HotkeyDef def, AppConfig cfg, Icon icon)
        {
            _def = def;
            Text = L.T(string.IsNullOrEmpty(def.Keys) ? "Tastenkürzel hinzufügen" : "Tastenkürzel bearbeiten");
            if (icon != null) Icon = icon;
            StartPosition = FormStartPosition.CenterParent;
            // Normaler Rahmen wie bei den Hauptfenstern (Icon mit gleichem Abstand), Größe bleibt fest
            FormBorderStyle = FormBorderStyle.Sizable;
            SizeGripStyle = SizeGripStyle.Hide;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(243, 243, 243);
            Font = new Font("Segoe UI", 9.5f);
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            ClientSize = new Size(S(520), S(334));

            int x = S(20), w = S(480), y = S(16);
            Controls.Add(new Label { Text = L.T("Tastenkombination (ins Feld klicken und drücken):"), AutoSize = true, Location = new Point(x, y) });
            y += S(24);
            _box = new HotkeyBox { Location = new Point(x, y), Width = w, Font = new Font("Segoe UI Semibold", 12f), Keys = def.Keys };
            Controls.Add(_box);
            y += _box.Height + S(14);

            Controls.Add(new Label { Text = L.T("Aktion") + ":", AutoSize = true, Location = new Point(x, y + S(7)) }); // mittig zur Auswahlliste (32 hoch)
            _action = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(x + S(70), y), Width = w - S(70) - S(28) };
            foreach (var a in HotkeyActions.All) _action.Items.Add(a);
            var cur = HotkeyActions.Find(def.Action);
            _action.SelectedItem = cur ?? HotkeyActions.All[0];
            Controls.Add(_action);

            // Kleines, dezentes "?" (grauer Kreis); beim Darüberfahren blau
            int hs = S(18);
            _help = new Label
            {
                Text = "",
                Size = new Size(hs, hs),
                Location = new Point(x + w - S(22), y + (_action.Height - hs + 1) / 2 + 1),
                Cursor = Cursors.Help,
                BackColor = Color.Transparent
            };
            bool hover = false;
            _help.MouseEnter += (s, e) => { hover = true; _help.Invalidate(); };
            _help.MouseLeave += (s, e) => { hover = false; _help.Invalidate(); };
            _help.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var blue = Ui.AccentText;
                float pw = Math.Max(1.2f, 1.2f * k);
                var r = new RectangleF(pw / 2, pw / 2, _help.Width - pw, _help.Height - pw);
                if (hover)
                    using (var fill = new SolidBrush(blue)) g.FillEllipse(fill, r);
                using (var pen = new Pen(blue, pw))
                    g.DrawEllipse(pen, r);
                using (var f = new Font("Segoe UI Semibold", 7.5f))
                    TextRenderer.DrawText(g, "?", f, new Rectangle(0, 0, _help.Width, _help.Height), hover ? (Accent.Luminance(blue) > 0.5 ? Color.FromArgb(20, 20, 20) : Color.White) : blue,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            };
            _tip = new ModernToolTip { AutoPopDelay = 30000, InitialDelay = 150, ReshowDelay = 100, ToolTipTitle = L.T("Was passiert?") };
            Controls.Add(_help);
            // mittig zur Auswahlliste: ComboStyle macht sie erst später höher (Windows-11-Höhe), daher bei jeder
            // Größenänderung neu ausrichten (vorher saß das „?“ zu weit oben)
            _action.SizeChanged += (s, e) => PlaceHelp();
            y += S(32);

            _desc = new Label { AutoSize = false, Location = new Point(x + S(70), y), Size = new Size(w - S(70), S(40)), ForeColor = Color.FromArgb(97, 97, 97), Font = new Font("Segoe UI", 8.5f) };
            Controls.Add(_desc);
            y += S(46);

            Controls.Add(new Label { Text = L.T("Profil") + ":", AutoSize = true, Location = new Point(x, y + S(7)) });
            _profile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(x + S(70), y), Width = w - S(70) };
            foreach (var p in cfg.Profiles) _profile.Items.Add(new ProfileChoice { Profile = p });
            var sel = _profile.Items.Cast<ProfileChoice>().FirstOrDefault(c => string.Equals(c.Profile.Name, def.Profile, StringComparison.OrdinalIgnoreCase))
                ?? _profile.Items.Cast<ProfileChoice>().FirstOrDefault(c => c.Profile.IsAutomatic && c.Profile.Patterns.Count > 0)
                ?? _profile.Items.Cast<ProfileChoice>().FirstOrDefault();
            _profile.SelectedItem = sel;
            Controls.Add(_profile);
            y += S(40);

            _hint = new StatusLine(k) { TwoLines = true, Size = new Size(w, S(44)) };
            Controls.Add(_hint);

            var cancel = new ModernButton(L.T("Abbrechen"), '\0', false, k) { DialogResult = DialogResult.Cancel };
            var ok = new ModernButton(L.T("Übernehmen"), '\uE73E', true, k); // Unterdialog speichert nichts selbst; Primärknopf mit Haken
            ModernButton.SameWidth(cancel, ok); // Knopfpaar gleich breit
            int by = ClientSize.Height - S(16) - cancel.Height;
            ok.Location = new Point(x + w - ok.Width, by);
            cancel.Location = new Point(ok.Left - S(10) - cancel.Width, by);
            _hint.Location = new Point(x, by - S(10) - _hint.Height); // direkt über den Knöpfen (Ausnahme „Eingabehinweise“)
            ok.Click += (s, e) => Accept();
            Controls.Add(ok);
            Controls.Add(cancel);
            CancelButton = cancel;

            _action.SelectedIndexChanged += (s, e) => UpdateState();
            _box.KeysChanged += UpdateState;
            UpdateState();
            Shown += (s, e) => _box.Focus();
            Theme.Apply(this);
            PlaceHelp();
        }

        /// <summary>„?“ senkrecht mittig neben die Auswahlliste „Aktion“, mit gleichem Abstand wie zur rechten Kante.</summary>
        private void PlaceHelp()
        {
            if (_help == null || _profile == null) return; // noch im Aufbau
            int hs = _help.Width;
            _help.Location = new Point(_action.Right + (_profile.Right - _action.Right - hs) / 2, _action.Top + (_action.Height - hs) / 2);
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

        private sealed class ProfileChoice
        {
            public DimmingProfile Profile;
            public override string ToString() { return Profile.Title; }
        }

        private void UpdateState()
        {
            var a = _action.SelectedItem as HotkeyActions.Info;
            _profile.Enabled = a != null && a.NeedsProfile;
            string help = a != null ? a.Help : "";
            _desc.Text = (help ?? "").Replace("\r\n", " ");
            _tip.SetToolTip(_help, help);
            _tip.SetToolTip(_action, help);
            string keys = _box.Keys;
            if (string.IsNullOrEmpty(keys)) _hint.SetMessage("", StatusKind.Info);
            else if (!HotkeyActions.HasModifier(keys) && !IsSafeAlone(keys))
                _hint.SetMessage(L.T("Ohne Strg, Alt oder Win würde die Taste in Spielen abgefangen. Bitte eine Kombination wählen."), StatusKind.Error);
            else _hint.SetMessage("", StatusKind.Info);
        }

        private static bool IsSafeAlone(string keys)
        {
            // F13-F24, Pause und Rollen sind auf normalen Tastaturen unbelegt bzw. ungefährlich
            string n = HotkeyActions.Normalize(keys);
            if (n == "pause" || n == "scroll") return true;
            int f;
            return n.StartsWith("f") && int.TryParse(n.Substring(1), out f) && f >= 13;
        }

        private void Accept()
        {
            string keys = _box.Keys;
            if (string.IsNullOrEmpty(keys))
            {
                _hint.SetMessage(L.T("Bitte eine Tastenkombination drücken."), StatusKind.Error);
                _box.Focus();
                return;
            }
            if (!HotkeyActions.HasModifier(keys) && !IsSafeAlone(keys))
            {
                _box.Focus();
                return;
            }
            var a = (HotkeyActions.Info)_action.SelectedItem;
            _def.Keys = keys;
            _def.Action = a.Id;
            var p = _profile.SelectedItem as ProfileChoice;
            _def.Profile = a.NeedsProfile && p != null ? p.Profile.Name : null;
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    /// <summary>Eingabefeld, das eine gedrückte Tastenkombination aufnimmt statt Text.</summary>
    internal sealed class HotkeyBox : TextBox
    {
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vk);

        private string _keys = "";
        public event Action KeysChanged;

        public HotkeyBox()
        {
            ReadOnly = true;
            BackColor = Color.White;
            TextAlign = HorizontalAlignment.Center;
            Cursor = Cursors.Hand;
            ShortcutsEnabled = false;
        }

        /// <summary>Speicherform, z. B. "Ctrl+Alt+F10".</summary>
        public string Keys
        {
            get { return _keys; }
            set
            {
                _keys = value ?? "";
                Text = _keys.Length == 0 ? L.T("(keine)") : HotkeyActions.Display(_keys);
                var h = KeysChanged;
                if (h != null) h();
            }
        }

        protected override bool IsInputKey(System.Windows.Forms.Keys keyData) { return true; }

        protected override bool ProcessCmdKey(ref Message msg, System.Windows.Forms.Keys keyData)
        {
            if (!Focused) return base.ProcessCmdKey(ref msg, keyData);
            TakeKeys(keyData);
            return true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            e.SuppressKeyPress = true;
            e.Handled = true;
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            e.Handled = true;
        }

        private void TakeKeys(System.Windows.Forms.Keys keyData)
        {
            var key = keyData & System.Windows.Forms.Keys.KeyCode;
            var mods = keyData & System.Windows.Forms.Keys.Modifiers;
            bool win = (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0;

            if (key == System.Windows.Forms.Keys.ControlKey || key == System.Windows.Forms.Keys.ShiftKey ||
                key == System.Windows.Forms.Keys.Menu || key == System.Windows.Forms.Keys.LWin || key == System.Windows.Forms.Keys.RWin)
            {
                // Nur Modifikator gedrückt: Vorschau anzeigen
                Text = ModText(mods, win) + "...";
                return;
            }
            if (mods == System.Windows.Forms.Keys.None && !win &&
                (key == System.Windows.Forms.Keys.Back || key == System.Windows.Forms.Keys.Delete))
            {
                Keys = "";
                return;
            }
            if (mods == System.Windows.Forms.Keys.None && !win && (key == System.Windows.Forms.Keys.Escape || key == System.Windows.Forms.Keys.Tab))
            {
                // Esc/Tab ohne Modifikator: Dialog bedienen statt aufnehmen
                if (key == System.Windows.Forms.Keys.Escape) { var f = FindForm(); if (f != null) f.Close(); }
                else { var f = FindForm(); if (f != null) f.SelectNextControl(this, true, true, true, true); }
                return;
            }

            var parts = new List<string>();
            if ((mods & System.Windows.Forms.Keys.Control) != 0) parts.Add("Ctrl");
            if ((mods & System.Windows.Forms.Keys.Alt) != 0) parts.Add("Alt");
            if ((mods & System.Windows.Forms.Keys.Shift) != 0) parts.Add("Shift");
            if (win) parts.Add("Win");
            parts.Add(key.ToString());
            Keys = string.Join("+", parts);
        }

        private static string ModText(System.Windows.Forms.Keys mods, bool win)
        {
            var p = new List<string>();
            if ((mods & System.Windows.Forms.Keys.Control) != 0) p.Add(HotkeyActions.De ? "Strg" : "Ctrl");
            if ((mods & System.Windows.Forms.Keys.Alt) != 0) p.Add("Alt");
            if ((mods & System.Windows.Forms.Keys.Shift) != 0) p.Add(HotkeyActions.De ? "Umschalt" : "Shift");
            if (win) p.Add("Win");
            return string.Join(" + ", p) + (p.Count > 0 ? " + " : "");
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Keys = _keys; // halbe Eingabe ("Strg + ...") zurücksetzen
        }
    }
}
