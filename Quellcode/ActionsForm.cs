// Monitor Dimmer – Fenster „Aktionen“ zum Bearbeiten der Profil-Aktionen
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace MonitorDimmer
{
    /// <summary>Fenster "Aktionen": was beim Aktivieren/Deaktivieren eines Profils passiert (statt .bat-Skripten).</summary>
    internal sealed class ActionsForm : Form, ISettingsPage
    {
        private sealed class ProfileData
        {
            public DimmingProfile Source;
            public List<ActionDef> Applied, Unapplied;
            public bool RemoveHandlers;
            public override string ToString() { return Source.Title; }
            public bool HasScripts { get { return Source.Handlers.Count > 0 && !RemoveHandlers; } }
        }

        private readonly List<ProfileData> _profiles;
        private readonly string _initial; // Stand beim Öffnen, für HasChanges
        private readonly string _resourcesFolder;
        private readonly ComboBox _profile;
        private readonly ListView _applied, _unapplied;
        private readonly Label _appliedTitle, _unappliedTitle, _appliedCount, _unappliedCount, _scriptHint;
        private readonly ModernButton _edit, _remove, _up, _down, _test, _import, _copy;
        private readonly ImageList _images;
        private ListView _active;
        private readonly ActionChecker _checker = new ActionChecker();
        private float k = 1f;

        // ---------- ISettingsPage: das Hauptfenster speichert alle Seiten gemeinsam ----------

        /// <summary>Alle Aktionen aller Profile als Text (Reihenfolge zählt mit), zum Vergleich mit dem Stand beim Öffnen.</summary>
        private string State()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var p in _profiles)
            {
                sb.Append(p.Source.Name).Append(p.RemoveHandlers ? "\t-\n" : "\n");
                foreach (var a in p.Applied) sb.Append("+\t").Append(a.Type).Append('\t').Append(a.Value).Append('\t').Append(a.Arguments).Append('\n');
                foreach (var a in p.Unapplied) sb.Append("-\t").Append(a.Type).Append('\t').Append(a.Value).Append('\t').Append(a.Arguments).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>
        /// Mit Adminrechten noch nicht bestätigt (Prüfwert fehlt oder passt nicht): Die Seite gilt als geändert, damit
        /// „Speichern“ den Stand bestätigt (globale Vorgabe: Wirkung nach außen erst beim Speichern).
        /// </summary>
        private readonly bool _confirm;

        public bool HasChanges { get { return _confirm || State() != _initial; } }

        public string CheckInput() { return null; }

        /// <summary>Profile mit den geänderten Aktionen (zum Speichern).</summary>
        public List<DimmingProfile> Result
        {
            get
            {
                return _profiles.Select(p => new DimmingProfile { Name = p.Source.Name, OnApplied = p.Applied, OnUnapplied = p.Unapplied }).ToList();
            }
        }

        /// <summary>Profile, deren alte Skripte (&lt;EventHandlers&gt;) entfernt werden sollen.</summary>
        public List<string> RemoveHandlers
        {
            get { return _profiles.Where(p => p.RemoveHandlers).Select(p => p.Source.Name).ToList(); }
        }

        public ActionsForm(AppConfig config, string resourcesFolder, string selectProfile, Icon icon, bool confirm)
        {
            _confirm = confirm;
            _resourcesFolder = resourcesFolder;
            _profiles = config.Profiles.Where(p => !p.IsUndimmed).Select(p => new ProfileData
            {
                Source = p,
                Applied = p.OnApplied.Select(a => a.Clone()).ToList(),
                Unapplied = p.OnUnapplied.Select(a => a.Clone()).ToList()
            }).ToList();
            _initial = State();

            Text = "Monitor Dimmer - " + L.T("Aktionen");
            if (icon != null) Icon = icon;
            StartPosition = FormStartPosition.Manual;
            BackColor = Ui.Back;
            Font = new Font("Segoe UI", 9f);
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            ClientSize = new Size(S(1180), S(760));
            MinimumSize = new Size(S(900), S(560));

            var head = new HeaderPanel(L.T("Aktionen"), L.T("Was beim Wechsel in ein Profil automatisch passiert"), k);

            // ---------- Bilder für die Aktionsarten ----------
            _images = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(S(22), S(22)) };
            foreach (var t in ActionTypes.All)
            {
                var img = MenuHelper.Glyph(t.Glyph, Ui.AccentText, S(16), S(22));
                if (img != null)
                {
                    var bmp = new Bitmap(S(22), S(22));
                    using (var g = Graphics.FromImage(bmp)) g.DrawImage(img, 0, (S(22) - img.Height) / 2);
                    img.Dispose();
                    _images.Images.Add(t.Id, bmp);
                }
            }

            var body = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Back, Padding = new Padding(S(28), 0, S(28), 0) };

            // ---------- Profil-Auswahl ----------
            var top = new Panel { Dock = DockStyle.Top, Height = S(58), BackColor = Ui.Back };
            var lbl = new Label { Text = L.T("Profil"), ForeColor = Ui.Muted, AutoSize = true, Font = new Font("Segoe UI", 10f), Location = new Point(0, S(12)) };
            _profile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 10f), Location = new Point(S(64), S(8)), Width = S(420) };
            foreach (var p in _profiles) _profile.Items.Add(p);
            _import = new ModernButton(L.T("Skripte übernehmen"), '\uE73E', false, k) { Kind = ButtonKind.Row, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            _import.Click += (s, e) => ImportScripts();
            _scriptHint = new Label { ForeColor = Ui.Muted, AutoSize = true, Font = new Font("Segoe UI", 9f), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            top.Controls.Add(lbl);
            top.Controls.Add(_profile);
            top.Controls.Add(_import);
            top.Controls.Add(_scriptHint);
            top.Layout += (s, e) =>
            {
                _import.Location = new Point(top.Width - _import.Width, S(8)); // 32 hoch, bündig mit der Profil-Auswahl
                _scriptHint.Location = new Point(_import.Left - S(14) - _scriptHint.Width, S(14));
            };

            // ---------- Zwei Listen nebeneinander ----------
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Ui.Back, Padding = new Padding(0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _applied = MakeList();
            _unapplied = MakeList();
            var leftCard = MakeCard(L.T("Beim Aktivieren (Spiel startet)"), _applied, out _appliedTitle, out _appliedCount);
            var rightCard = MakeCard(L.T("Beim Deaktivieren (Spiel beendet)"), _unapplied, out _unappliedTitle, out _unappliedCount);
            leftCard.Margin = new Padding(0, 0, S(8), 0);
            rightCard.Margin = new Padding(S(8), 0, 0, 0);
            grid.Controls.Add(leftCard, 0, 0);
            grid.Controls.Add(rightCard, 1, 0);

            // ---------- Knöpfe ----------
            var actions = new Panel { Dock = DockStyle.Bottom, Height = S(72), BackColor = Ui.Back };
            var left = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Ui.Back, Padding = new Padding(0, S(16), 0, 0) };
            var add = new ModernButton(L.T("Hinzufügen"), '', true, k) { Kind = ButtonKind.Bar };
            add.Click += (s, e) => AddNew();
            _edit = new ModernButton(L.T("Bearbeiten"), '', false, k) { Kind = ButtonKind.Bar };
            _edit.Click += (s, e) => EditSelected();
            _remove = new ModernButton(L.T("Entfernen"), '', false, k) { Kind = ButtonKind.Bar };
            _remove.Click += (s, e) => RemoveSelected();
            _up = new ModernButton("", '', false, k) { Kind = ButtonKind.Bar };
            _up.Click += (s, e) => MoveSelected(-1);
            _down = new ModernButton("", '', false, k) { Kind = ButtonKind.Bar };
            _down.Click += (s, e) => MoveSelected(1);
            _test = new ModernButton(L.T("Jetzt testen"), '', false, k) { Kind = ButtonKind.Bar };
            _test.Click += (s, e) => TestActive();
            var tip = new ModernToolTip();
            tip.SetToolTip(_up, L.T("Nach oben schieben"));
            tip.SetToolTip(_down, L.T("Nach unten schieben"));
            tip.SetToolTip(_test, L.T("Führt die markierte Liste sofort aus"));
            _copy = new ModernButton(L.T("Kopieren nach"), '\uE8C8', false, k) { Kind = ButtonKind.Bar, MenuArrow = true };
            _copy.Click += (s, e) => ShowCopyMenu(_copy, new Point(0, _copy.Height));
            tip.SetToolTip(_copy, L.T("Markierte Aktion oder ganze Liste in andere Profile kopieren"));
            left.Controls.AddRange(new Control[] { add, _edit, _remove, _up, _down, _copy, _test });

            actions.Controls.Add(left);
            ButtonRow.Fit(actions, left, null); // schmal: Knöpfe nur mit Symbol („Speichern“ und „Abbrechen“ hat das Hauptfenster)

            var info = new InfoBanner(L.T(confirm ? "Mit Adminrechten laufen Aktionen wie „Dienst beenden“ erst, wenn sie hier bestätigt sind. Bitte die Listen prüfen und\n„Speichern“ wählen. Befehle und Skripte laufen mit Adminrechten nur aus geschützten Ordnern (z. B. unter „Programme“)." : "Die Aktionen laufen nacheinander im Hintergrund. Dienste und Energiesparpläne brauchen Adminrechte.\nDoppelklick bearbeitet, Entf entfernt, Ziehen mit der Maus verschiebt. Ins Protokoll kommt jede Aktion mit Ergebnis."), k) { Dock = DockStyle.Bottom };

            body.Controls.Add(grid);
            body.Controls.Add(top);
            body.Controls.Add(actions);
            body.Controls.Add(info);

            Controls.Add(body);
            Controls.Add(head);
            Controls.Add(new SignatureFooter(k));
            _active = _applied;
            _profile.SelectedIndexChanged += (s, e) => ShowProfile();
            int sel = Math.Max(0, _profiles.FindIndex(p => string.Equals(p.Source.Name, selectProfile, StringComparison.OrdinalIgnoreCase)));
            if (_profiles.Count > 0) _profile.SelectedIndex = sel;
            Load += (s, e) => WindowPlacement.Center(this);
            Theme.Apply(this);
        }

        private int S(float v) { return (int)Math.Round(v * k); }

        private ProfileData Current { get { return _profile.SelectedItem as ProfileData; } }

        private List<ActionDef> ListOf(ListView lv)
        {
            var p = Current;
            if (p == null) return new List<ActionDef>();
            return lv == _applied ? p.Applied : p.Unapplied;
        }

        private BufferedListView MakeList()
        {
            var lv = new BufferedListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                HeaderStyle = ColumnHeaderStyle.None,
                FullRowSelect = true,
                MultiSelect = false,
                HideSelection = false,
                BorderStyle = BorderStyle.None,
                BackColor = Ui.Card,
                Font = new Font("Segoe UI", 9.5f),
                Icons = _images,
                ShowItemToolTips = true,
                FollowsRowSetting = true, // Hauptliste: Einstellung „Zeilenhöhe“ (ab 2.97)
                AllowReorder = true       // Reihenfolge per Ziehen wie mit den Pfeil-Knöpfen (ab 2.97)
            };
            lv.Reordered += (from, to) =>
            {
                SetActive(lv);
                var list = ListOf(lv);
                if (from < 0 || from >= list.Count || to < 0 || to >= list.Count) return;
                var a = list[from];
                list.RemoveAt(from);
                list.Insert(to, a);
                Fill(lv);
                Select(lv, to);
            };
            ModernToolTip.AttachItems(lv); // Hinweise im Programmdesign statt des Windows-Hinweises
            lv.Columns.Add(L.T("Aktion"), S(400));
            lv.Resize += (s, e) => { if (lv.Columns.Count > 0) lv.Columns[0].Width = Math.Max(S(100), lv.ClientSize.Width - 2); };
            lv.Enter += (s, e) => SetActive(lv);
            lv.MouseDown += (s, e) => SetActive(lv);
            lv.SelectedIndexChanged += (s, e) => UpdateButtons();
            lv.DoubleClick += (s, e) => EditSelected();
            lv.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
            lv.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                SetActive(lv);
                var hit = lv.HitTest(e.Location);
                if (hit.Item != null) hit.Item.Selected = true;
                ShowCopyMenu(lv, e.Location);
            };
            return lv;
        }

        /// <summary>
        /// Überschrift mit Anzahl über der Liste, darunter die Liste als Karte (ab 2.96 nach „Listen in Karten“: Rahmen mit
        /// runden Ecken, 4 × Skalierung Luft oben und unten, schmale Bildlaufleiste; ohne Spaltenkopf).
        /// </summary>
        private Panel MakeCard(string title, ListView lv, out Label titleLabel, out Label countLabel)
        {
            var column = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Back };
            var cardHead = new Panel { Dock = DockStyle.Top, Height = S(40), BackColor = Ui.Back };
            var t = new Label { Text = title, Font = new Font("Segoe UI Semibold", 11f), ForeColor = Ui.Text, AutoSize = true, Location = new Point(0, S(4)), BackColor = Color.Transparent };
            var c = new Label { ForeColor = Ui.Muted, AutoSize = true, Font = new Font("Segoe UI", 10f), Location = new Point(S(80), S(6)), BackColor = Color.Transparent };
            cardHead.Controls.Add(t);
            cardHead.Controls.Add(c);
            cardHead.Layout += (s, e) => c.Left = t.Right + S(14);
            cardHead.Click += (s, e) => { SetActive(lv); lv.Focus(); };
            t.Click += (s, e) => { SetActive(lv); lv.Focus(); };
            var card = new ListCard(lv, k, false) { Dock = DockStyle.Fill };
            card.Click += (s, e) => { SetActive(lv); lv.Focus(); };
            column.Controls.Add(card);
            column.Controls.Add(cardHead);
            titleLabel = t;
            countLabel = c;
            return column;
        }

        private void SetActive(ListView lv)
        {
            if (_active == lv) return;
            _active = lv;
            UpdateTitles();
            UpdateButtons();
        }

        private void UpdateTitles()
        {
            _appliedTitle.ForeColor = _active == _applied ? Ui.AccentText : Ui.Text;
            _unappliedTitle.ForeColor = _active == _unapplied ? Ui.AccentText : Ui.Text;
        }

        private void ShowProfile()
        {
            Fill(_applied);
            Fill(_unapplied);
            var p = Current;
            bool scripts = p != null && p.HasScripts;
            _import.Visible = _profiles.Any(x => x.HasScripts);
            _scriptHint.Text = scripts ? L.T("Dieses Profil startet noch .bat-Skripte") : (p != null && p.RemoveHandlers ? L.T("Skripte werden beim Speichern entfernt") : "");
            _scriptHint.Parent.PerformLayout();
            UpdateTitles();
            UpdateButtons();
        }

        private void Fill(ListView lv)
        {
            var list = ListOf(lv);
            lv.BeginUpdate();
            lv.Items.Clear();
            int errors = 0, warnings = 0;
            Cursor = Cursors.WaitCursor;
            foreach (var a in list)
            {
                var info = ActionTypes.Find(a.Type);
                var check = _checker.Check(a);
                string text = ActionTypes.Describe(a);
                if (check.Level > 0) text += "   ⚠ " + check.Text;
                else if (check.Unchecked) text += "   " + check.Text;
                var item = new ListViewItem(text) { Tag = a, ImageKey = a.Type };
                string reason = check.Unchecked ? L.T("Nicht geprüft: Der Pfad liegt im Netzwerk, hinter einer Verknüpfung (z. B. OneDrive) oder auf einem nicht verfügbaren Laufwerk.") : check.Text;
                item.ToolTipText = (check.Level > 0 || check.Unchecked ? reason + "\r\n\r\n" : "") + (info != null ? info.Hint : "");
                if (check.Level == 2) { item.ForeColor = Theme.Map(Color.FromArgb(196, 43, 28)); errors++; }
                else if (check.Level == 1) { item.ForeColor = Theme.Map(Color.FromArgb(157, 93, 0)); warnings++; }
                else if (check.Unchecked) item.ForeColor = Ui.Muted;
                lv.Items.Add(item);
            }
            Cursor = Cursors.Default;
            lv.EndUpdate();
            string n = L.F(list.Count == 1 ? "1 Aktion" : "{0} Aktionen", list.Count);
            if (errors > 0) n += "  ·  " + L.F(errors == 1 ? "1 Fehler" : "{0} Fehler", errors);
            if (warnings > 0) n += "  ·  " + L.F(warnings == 1 ? "1 Hinweis" : "{0} Hinweise", warnings);
            var countLabel = lv == _applied ? _appliedCount : _unappliedCount;
            countLabel.Text = n;
            countLabel.ForeColor = errors > 0 ? Theme.Map(Color.FromArgb(196, 43, 28)) : Ui.Muted;
        }

        private void UpdateButtons()
        {
            var lv = _active;
            int idx = lv.SelectedIndices.Count > 0 ? lv.SelectedIndices[0] : -1;
            _edit.Enabled = _remove.Enabled = idx >= 0;
            _up.Enabled = idx > 0;
            _down.Enabled = idx >= 0 && idx < lv.Items.Count - 1;
            _test.Enabled = lv.Items.Count > 0;
            // Grund als Tooltip, solange ein Knopf nicht verfügbar ist („Knopfgröße und Aussehen“)
            string none = idx < 0 ? L.T("Erst eine Aktion markieren") : null;
            _edit.DisabledReason = _remove.DisabledReason = none;
            _up.DisabledReason = none ?? L.T("Steht schon ganz oben");
            _down.DisabledReason = none ?? L.T("Steht schon ganz unten");
            _test.DisabledReason = L.T("Die Liste ist leer");
        }

        private void Select(ListView lv, int index)
        {
            if (index < 0 || index >= lv.Items.Count) return;
            lv.Items[index].Selected = true;
            lv.Items[index].Focused = true;
            lv.EnsureVisible(index);
            lv.Focus();
        }

        private void AddNew()
        {
            if (Current == null) return;
            var a = new ActionDef { Type = "KillProcess" };
            using (var dlg = new ActionEditDialog(a, Icon, true))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var list = ListOf(_active);
                int at = _active.SelectedIndices.Count > 0 ? _active.SelectedIndices[0] + 1 : list.Count;
                list.Insert(at, a);
                Fill(_active);
                Select(_active, at);
            }
        }

        private void EditSelected()
        {
            if (_active.SelectedIndices.Count == 0) return;
            int i = _active.SelectedIndices[0];
            var a = ListOf(_active)[i];
            using (var dlg = new ActionEditDialog(a, Icon, false))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                Fill(_active);
                Select(_active, i);
            }
        }

        private void RemoveSelected()
        {
            if (_active.SelectedIndices.Count == 0) return;
            int i = _active.SelectedIndices[0];
            ListOf(_active).RemoveAt(i);
            Fill(_active);
            Select(_active, Math.Min(i, _active.Items.Count - 1));
            UpdateButtons();
        }

        private void MoveSelected(int delta)
        {
            if (_active.SelectedIndices.Count == 0) return;
            var list = ListOf(_active);
            int i = _active.SelectedIndices[0], j = i + delta;
            if (j < 0 || j >= list.Count) return;
            var a = list[i];
            list.RemoveAt(i);
            list.Insert(j, a);
            Fill(_active);
            Select(_active, j);
        }

        // ---------------------------------------------------------------- Kopieren

        /// <summary>Menü "Kopieren nach": markierte Aktion oder ganze Liste in andere Profile (gleiche Seite: Aktivieren/Deaktivieren).</summary>
        private void ShowCopyMenu(Control owner, Point at)
        {
            var current = Current;
            if (current == null) return;
            var list = ListOf(_active);
            var others = _profiles.Where(p => p != current).ToList();
            var mb = new ModernMenuBuilder(this);
            var menu = mb.CreateMenu();
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            bool sideApplied = _active == _applied;

            if (owner is ListView && _active.SelectedIndices.Count > 0)
            {
                menu.Items.Add(mb.Item(L.T("Bearbeiten"), '\uE70F', EditSelected));
                menu.Items.Add(mb.Item(L.T("Entfernen"), '\uE74D', RemoveSelected));
                menu.Items.Add(new ToolStripSeparator());
            }
            if (others.Count == 0)
            {
                menu.Items.Add(mb.Info(L.T("Keine anderen Profile vorhanden")));
            }
            else
            {
                if (_active.SelectedIndices.Count > 0)
                {
                    var a = list[_active.SelectedIndices[0]];
                    menu.Items.Add(CopyItem(mb, L.T("Markierte Aktion kopieren nach"), '\uE8C8', new List<ActionDef> { a }, others));
                }
                if (list.Count > 0)
                    menu.Items.Add(CopyItem(mb, L.T(sideApplied ? "Ganze Liste „Beim Aktivieren“ kopieren nach" : "Ganze Liste „Beim Deaktivieren“ kopieren nach"), '\uE8B3', list, others));
                if (menu.Items.OfType<GlyphMenuItem>().Count() == 0)
                    menu.Items.Add(mb.Info(L.T("Liste ist leer")));
            }
            MenuHelper.ShowOnScreen(menu, owner, at, false);
        }

        private ToolStripMenuItem CopyItem(ModernMenuBuilder mb, string text, char glyph, List<ActionDef> actions, List<ProfileData> targets)
        {
            var root = mb.Item(text, glyph, null);
            foreach (var t in targets)
            {
                var target = t;
                root.DropDownItems.Add(mb.Item(target.ToString(), MenuHelper.Monitor, () => CopyTo(actions, new List<ProfileData> { target })));
            }
            if (targets.Count > 1)
            {
                root.DropDownItems.Add(new ToolStripSeparator());
                root.DropDownItems.Add(mb.Item(L.T("Alle anderen Profile"), '\uE8B3', () => CopyTo(actions, targets)));
            }
            mb.StyleDropDown(root);
            return root;
        }

        /// <summary>Hängt die Aktionen an die gleiche Liste der Zielprofile an; gleiche Aktionen werden nicht doppelt eingetragen.</summary>
        private void CopyTo(List<ActionDef> actions, List<ProfileData> targets)
        {
            bool applied = _active == _applied;
            int added = 0, skipped = 0;
            foreach (var t in targets)
            {
                var dest = applied ? t.Applied : t.Unapplied;
                foreach (var a in actions.ToList())
                {
                    bool exists = dest.Any(d => string.Equals(d.Type, a.Type, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(d.Value ?? "", a.Value ?? "", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(d.Arguments ?? "", a.Arguments ?? "", StringComparison.OrdinalIgnoreCase));
                    if (exists) { skipped++; continue; }
                    dest.Add(a.Clone());
                    added++;
                }
            }
            string where = targets.Count == 1 ? "„" + targets[0] + "“" : L.F("{0} Profile", targets.Count);
            MessageBox.Show(this, L.F("{0} nach {1} kopiert", L.F(added == 1 ? "1 Aktion" : "{0} Aktionen", added), where) +
                (skipped > 0 ? L.F(", {0} schon vorhanden und übersprungen", skipped) : "") + ".\n\n" + L.T("Wirksam nach „Speichern“."),
                L.T("Kopieren"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        /// <summary>Übernimmt die .bat-Skripte aller Profile als Aktionen.</summary>
        private void ImportScripts()
        {
            var targets = _profiles.Where(p => p.HasScripts).ToList();
            if (targets.Count == 0) return;
            string names = string.Join("\n", targets.Select(t => "  • " + t.Source.Title));
            bool overwrite = targets.Any(t => t.Applied.Count > 0 || t.Unapplied.Count > 0);
            string msg = L.T("Die .bat-Skripte dieser Profile werden in Aktionen übersetzt:") + "\n\n" + names + "\n\n" +
                         (overwrite ? L.T("Vorhandene Aktionen dieser Profile werden dabei ersetzt.") + "\n" : "") +
                         L.T("Beim Speichern werden die Skript-Einträge aus der Konfiguration entfernt (die .bat-Dateien selbst bleiben liegen).\n\nFortfahren?");
            if (MessageBox.Show(this, msg, L.T("Skripte übernehmen"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

            var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            int total = 0, commands = 0;
            foreach (var t in targets)
            {
                var notes = new List<string>();
                t.Applied = ScriptImporter.Import(t.Source, "OnAfterDimmingProfileApplied", _resourcesFolder, notes);
                t.Unapplied = ScriptImporter.Import(t.Source, "OnAfterDimmingProfileUnapplied", _resourcesFolder, notes);
                t.RemoveHandlers = true;
                foreach (var n in notes) files.Add(n);
                total += t.Applied.Count + t.Unapplied.Count;
                commands += t.Applied.Concat(t.Unapplied).Count(a => a.Type == "Command");
            }
            ShowProfile();
            MessageBox.Show(this, L.F("{0} Aktionen aus {1} übernommen.", total, string.Join(", ", files)) +
                (commands > 0 ? "\n\n" + L.F("{0} Zeilen ließen sich nicht zuordnen und stehen als „Befehl ausführen“ in der Liste.", commands) : "") +
                "\n\n" + L.T("Bitte kurz prüfen und dann speichern."), L.T("Skripte übernehmen"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        /// <summary>Führt die markierte Liste sofort aus (im Hintergrund) und zeigt das Ergebnis.</summary>
        private void TestActive()
        {
            var list = ListOf(_active).Select(a => a.Clone()).ToList();
            if (list.Count == 0) return;
            string profileName = Current != null ? Current.Source.Name : null;
            if (MessageBox.Show(this, L.T(_active == _applied ? "Die Liste „Beim Aktivieren“ jetzt ausführen?\n\nProgramme und Dienste werden dabei wirklich beendet bzw. gestartet." : "Die Liste „Beim Deaktivieren“ jetzt ausführen?\n\nProgramme und Dienste werden dabei wirklich beendet bzw. gestartet."),
                    L.T("Jetzt testen"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return; // riskant: Abbrechen vorausgewählt
            // mit Adminrechten: jede Aktion, die Adminrechte nutzen kann, einzeln bestätigen (der Test braucht keinen Prüfwert,
            // die übrigen Schutzprüfungen gelten trotzdem)
            if (ActionSeal.Active)
            {
                var privileged = list.Where(ActionSeal.IsAdminAction).ToList();
                foreach (var a in privileged)
                {
                    var r = MessageBox.Show(this, L.T("Diese Aktion läuft mit Administratorrechten:") + "\n\n" + ActionTypes.Describe(a) +
                            (string.IsNullOrEmpty(a.Arguments) ? "" : "\n" + L.F("Argumente: {0}", a.Arguments)) +
                            "\n\n" + L.T("Ausführen? „Nein“ überspringt sie."),
                            L.T("Jetzt testen"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (r == DialogResult.Cancel) return;
                    if (r != DialogResult.Yes) list.Remove(a);
                }
                if (list.Count == 0) return;
            }
            // ab der Bestätigung eines Updates keine neue Hintergrundarbeit (siehe Work)
            if (!Work.TryEnter())
            {
                MessageBox.Show(this, L.T("Gerade wird ein Update vorbereitet. Bitte danach noch einmal testen."), L.T("Jetzt testen"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _test.Enabled = false;
            Cursor = Cursors.AppStarting;
            var t = new Thread(() =>
            {
                var lines = new List<string>();
                try
                {
                    foreach (var a in list)
                    {
                        string r = ActionExecutor.Execute(a, profileName, true); // von Hand ausgelöst
                        Log.Info("Test-Aktion: {0} -> {1}", ActionTypes.DescribeForLog(a), r);
                        lines.Add(ActionTypes.Describe(a) + "\n      → " + L.Shown(r)); // Ergebnis kommt deutsch (Protokoll)
                    }
                }
                finally { Work.Leave(); }
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        Cursor = Cursors.Default;
                        UpdateButtons();
                        MessageBox.Show(this, string.Join("\n", lines), L.T("Ergebnis"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }));
                }
                catch (Exception) { }
            }) { IsBackground = true, Name = "Aktionen testen" };
            t.Start();
        }
    }

    /// <summary>Eine Aktion anlegen oder ändern.</summary>
    internal sealed class ActionEditDialog : Form
    {
        private readonly ActionDef _def;
        private readonly ComboBox _type, _value;
        private readonly TextBox _args;
        private readonly Label _valueLabel, _argsLabel, _hint;
        private readonly StatusLine _error; // Statuszeile links neben den Knöpfen („Design › Info- und Statuszeilen“)
        private readonly ModernButton _browse;
        private float k = 1f;

        public ActionEditDialog(ActionDef def, Icon icon, bool isNew)
        {
            _def = def;
            Text = L.T(isNew ? "Aktion hinzufügen" : "Aktion bearbeiten");
            if (icon != null) Icon = icon;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            SizeGripStyle = SizeGripStyle.Hide;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Ui.Back;
            Font = new Font("Segoe UI", 9.5f);
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            ClientSize = new Size(S(620), S(304)); // ab 2.103 ohne eigene Fehlerzeile (steht links neben den Knöpfen)

            int x = S(20), lw = S(130), w = S(580), y = S(20);
            Controls.Add(new Label { Text = L.T("Art"), AutoSize = true, ForeColor = Ui.Text, Location = new Point(x, y + S(7)) }); // mittig zur Auswahlliste (32 hoch)
            _type = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(x + lw, y), Width = w - lw };
            foreach (var t in ActionTypes.All) _type.Items.Add(t);
            Controls.Add(_type);
            y += S(42);

            _valueLabel = new Label { AutoSize = true, ForeColor = Ui.Text, Location = new Point(x, y + S(4)) };
            Controls.Add(_valueLabel);
            _browse = new ModernButton("", '', false, k) { Kind = ButtonKind.Row, HeightUnits = 32 }; // Symbolknopf neben dem Feld: quadratisch, so hoch wie das Feld
            _browse.Location = new Point(x + w - _browse.Width, y); // oben und unten bündig mit dem Feld
            _browse.Click += (s, e) => Browse();
            new ModernToolTip().SetToolTip(_browse, L.T("Durchsuchen …")); // Symbolknopf Durchsuchen (Ordner E838) mit Tooltip
            Controls.Add(_browse);
            _value = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Location = new Point(x + lw, y), Width = w - lw, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems, MaxDropDownItems = 20 };
            Controls.Add(_value);
            y += S(42);

            _argsLabel = new Label { Text = L.T("Parameter"), AutoSize = true, ForeColor = Ui.Text, Location = new Point(x, y + S(4)) };
            _args = new TextBox { Location = new Point(x + lw, y), Width = w - lw, Text = def.Arguments ?? "" };
            Controls.Add(_argsLabel);
            Controls.Add(_args);
            y += S(42);

            _hint = new Label { AutoSize = false, Location = new Point(x + lw, y), Size = new Size(w - lw, S(44)), ForeColor = Ui.Muted, Font = new Font("Segoe UI", 9f) };
            Controls.Add(_hint);

            var cancel = new ModernButton(L.T("Abbrechen"), '\0', false, k) { DialogResult = DialogResult.Cancel };
            var ok = new ModernButton(L.T("Übernehmen"), '\uE73E', true, k); // Unterdialog speichert nichts selbst; Primärknopf mit Haken
            ModernButton.SameWidth(cancel, ok); // Knopfpaar gleich breit
            int by = ClientSize.Height - S(18) - cancel.Height;
            ok.Location = new Point(x + w - ok.Width, by);
            cancel.Location = new Point(ok.Left - S(10) - cancel.Width, by);
            _error = new StatusLine(k) { Bounds = new Rectangle(x, by, cancel.Left - S(12) - x, cancel.Height) };
            Controls.Add(_error);
            ok.Click += (s, e) => Accept();
            Controls.Add(ok);
            Controls.Add(cancel);
            CancelButton = cancel;
            AcceptButton = ok;

            _type.SelectedIndexChanged += (s, e) => TypeChanged(true);
            var cur = ActionTypes.Find(def.Type) ?? ActionTypes.All[0];
            _type.SelectedItem = cur;
            TypeChanged(false);
            SetValue(def.Value ?? "");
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
            if (m.Msg == 0x0084)
            {
                int hit = m.Result.ToInt32();
                if (hit >= 10 && hit <= 17) m.Result = (IntPtr)1; // HTCLIENT: keine Größenänderung (wie in allen Programmen)
            }
        }

        private ActionTypes.Info Type { get { return (ActionTypes.Info)_type.SelectedItem; } }

        private void TypeChanged(bool clear)
        {
            var t = Type;
            _valueLabel.Text = t.ValueLabel;
            _hint.Text = t.Hint;
            _args.Visible = _argsLabel.Visible = t.HasArguments;
            _value.Visible = _valueLabel.Visible = !t.NoValue;
            bool browse = (t.Id == "StartProgram" || t.Id == "KillProcess") && !t.NoValue;
            _browse.Visible = browse;
            _value.Width = (S(580) - S(130)) - (browse ? _browse.Width + S(8) : 0);
            _error.SetMessage("", StatusKind.Info);

            Cursor = Cursors.WaitCursor;
            List<SystemLists.Item> items;
            try
            {
                switch (t.Id)
                {
                    case "KillProcess": items = SystemLists.Processes(); break;
                    case "StopService":
                    case "StartService": items = SystemLists.Services(); break;
                    case "PowerPlan": items = SystemLists.PowerPlans(); break;
                    case "AudioDevice": items = SystemLists.AudioDevices(); break;
                    case "TaskRun":
                    case "TaskEnable":
                    case "TaskDisable": items = SystemLists.Tasks(); break;
                    case "Wait": items = new[] { "1", "2", "3", "5", "10", "30" }.Select(v => new SystemLists.Item { Value = v, Text = v }).ToList(); break;
                    default: items = new List<SystemLists.Item>(); break;
                }
            }
            finally { Cursor = Cursors.Default; }
            string keep = _value.Text;
            _value.BeginUpdate();
            _value.Items.Clear();
            foreach (var i in items) _value.Items.Add(i);
            _value.EndUpdate();
            _value.Text = clear ? "" : keep;
        }

        private void SetValue(string v)
        {
            foreach (SystemLists.Item i in _value.Items)
                if (string.Equals(i.Value, v, StringComparison.OrdinalIgnoreCase)) { _value.SelectedItem = i; return; }
            _value.Text = v;
        }

        /// <summary>Gewählter Eintrag liefert seinen Wert (z. B. GUID, Dienstname), sonst der getippte Text.</summary>
        private string GetValue()
        {
            string text = _value.Text.Trim();
            foreach (SystemLists.Item i in _value.Items)
                if (string.Equals(i.Text, text, StringComparison.OrdinalIgnoreCase)) return i.Value;
            return text;
        }

        private void Browse()
        {
            using (var d = new OpenFileDialog { Filter = L.T("Programme (*.exe)|*.exe|Alle Dateien (*.*)|*.*"), Title = L.T("Programm auswählen") })
            {
                string cur = Environment.ExpandEnvironmentVariables(GetValue().Trim('"'));
                try
                {
                    // Startordner nur bei lokalem Pfad ohne Umleitung vorgeben, sonst wählt ihn Windows
                    string dir = cur.Length > 0 ? Path.GetDirectoryName(cur) : null;
                    bool missing;
                    if (!string.IsNullOrEmpty(dir) && ActionSeal.SafeToTouch(dir, out missing) && !missing && Directory.Exists(dir)) d.InitialDirectory = dir;
                }
                catch { }
                if (d.ShowDialog(this) != DialogResult.OK) return;
                _value.Text = d.FileName; // auch bei „Programm beenden“ der volle Pfad: beendet wird nur genau dieses Programm
            }
        }

        private void Accept()
        {
            var t = Type;
            string v = t.NoValue ? "" : GetValue();
            if (v.Length == 0 && !t.NoValue) { _error.SetMessage(L.F("Bitte „{0}“ angeben.", t.ValueLabel), StatusKind.Error); _value.Focus(); return; }
            if (t.Id == "PowerPlan") { Guid g; if (!Guid.TryParse(v, out g)) { _error.SetMessage(L.T("Bitte einen Energiesparplan aus der Liste wählen."), StatusKind.Error); return; } }
            if (t.Id == "Wait") { int s; if (!int.TryParse(v, out s) || s < 0 || s > 60) { _error.SetMessage(L.T("Bitte 0 bis 60 Sekunden angeben."), StatusKind.Error); return; } }
            _def.Type = t.Id;
            _def.Value = v;
            _def.Arguments = t.HasArguments ? _args.Text.Trim() : "";
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
