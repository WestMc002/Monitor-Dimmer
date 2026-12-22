// Monitor Dimmer – Symbol im Infobereich, Menü und Profilsteuerung
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MonitorDimmer
{
    internal sealed class TrayApp : ApplicationContext
    {
        private readonly string _baseDir;
        private readonly string _configPath;
        private readonly string _resourcesDir;
        private readonly string _dataDir = ""; // Laufzeitdaten (%LOCALAPPDATA%\Monitor Dimmer)

        private AppConfig _config;
        private readonly MonitorManager _monitors;
        private readonly EventRunner _events;
        private readonly PendingResets _resets; // Zurücksetzen, das nachgeholt werden muss (siehe PendingResets)
        private readonly ForegroundWatcher _watcher;
        private readonly MessageWindow _window;
        private readonly NotifyIcon _tray;
        private readonly FileSystemWatcher _configWatcher;
        private readonly Timer _undimTimer = new Timer();
        private readonly Timer _reloadTimer = new Timer { Interval = 1000 };
        private readonly Timer _reapplyTimer = new Timer();
        private readonly Timer _gameExitTimer = new Timer { Interval = 2000 };
        /// <summary>Update-Prüfung: erstes Mal 1 Minute nach dem Start, danach stündlich nachsehen (geprüft wird höchstens alle 20 h).</summary>
        private readonly Timer _updateTimer = new Timer { Interval = 15 * 1000 }; // erste Prüfung ca. 15 s nach dem Start
        private readonly Timer _autoUpdateTimer = new Timer { Interval = 5 * 60 * 1000 }; // beschäftigt: alle 5 Minuten erneut versuchen
        private ReleaseInfo _available;      // neuere Version auf GitHub, sonst null
        private string _notifiedVersion;     // für diese Version wurde schon ein Hinweis gezeigt
        private bool _installing;
        /// <summary>Neustart nach dem Update mit /tray: Fenster war vorher zu, nicht öffnen.</summary>
        public static bool AfterUpdateTray;
        /// <summary>Gesetzt beim Neustart nach einem Update (--nach-update).</summary>
        public static bool AfterUpdate;
        /// <summary>Versuchskennung aus --nach-update (32 Hex-Zeichen) oder null (ältere Skripte).</summary>
        public static string AfterUpdateAttempt;

        private DimmingProfile _current;          // gerade angewendetes Profil (Monitore)
        private DimmingProfile _scriptProfile;    // Profil, dessen "Applied"-Skripte zuletzt gelaufen sind
        private Process _game;                    // Spiel, das die Skripte ausgelöst hat (läuft es noch?)
        private DimmingProfile _enforced;         // per Menü/Hotkey erzwungenes Profil (null = Automatik)
        private ForegroundInfo _foreground;       // aktuelles Vordergrundprogramm
        private ForegroundInfo _lastCandidate;    // zuletzt aktives "fremdes" Programm (für "zur Liste hinzufügen")
        private string _matchedBy;                // Programm, das die Dimmung ausgelöst hat
        private bool _exiting;
        private bool _quitByUser; // „Beenden“ gewählt (nicht Update-Neustart): Meldungen beim Beenden sind möglich
        private Icon _icon;
        private readonly Dictionary<string, string> _hotkeyStatus = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool _hotkeysSuspended;
        private System.Threading.SynchronizationContext _sync;

        private static readonly HashSet<string> ShellProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe",
            "SearchUI.exe", "LockApp.exe", "ApplicationFrameHost.exe", "TextInputHost.exe", "dwm.exe", "Taskmgr.exe",
            "ShellHost.exe", "SystemSettings.exe", "MonitorDimmer.exe", "Monitor Dimmer.exe"
        };

        /// <summary>Nur für die Screenshots: Menü mit Beispieldaten, ohne Monitore, Tastenkürzel und Überwachung.</summary>
        private TrayApp(AppConfig demo, DimmingProfile current, string matchedBy, ForegroundInfo candidate)
        {
            _baseDir = "";
            _configPath = "";
            _resourcesDir = "";
            _config = demo;
            _current = current;
            _matchedBy = matchedBy;
            _lastCandidate = candidate;
            _tray = new NotifyIcon { ContextMenuStrip = new ContextMenuStrip() };
        }

        /// <summary>Tray-Menü mit Beispieldaten (für die Screenshots).</summary>
        internal static ContextMenuStrip CreateDemoMenu(AppConfig demo, DimmingProfile current, string matchedBy, ForegroundInfo candidate)
        {
            var app = new TrayApp(demo, current, matchedBy, candidate);
            app.BuildMenu();
            var menu = app._tray.ContextMenuStrip;
            menu.Opened += (s, e) => MenuHelper.RoundCorners(menu);
            return menu;
        }

        /// <summary>Beim Start in der Meldung „Konfiguration nicht lesbar“ „Beenden“ gewählt.</summary>
        internal sealed class StartCancelledException : Exception { }

        /// <summary>
        /// Konfiguration beim Start laden. Ist sie vorhanden, aber nicht lesbar (beschädigt, falsche Datei, neuere Version):
        /// Meldung mit Pfad und Grund und drei Möglichkeiten (Regel „Eigene Einstellungs- und Datendateien laden“). Ohne
        /// Speichern läuft Monitor Dimmer mit der Startkonfiguration, die Datei bleibt bis zum Neustart unverändert.
        /// </summary>
        private AppConfig LoadConfigAtStart()
        {
            try { return AppConfig.Load(_configPath); }
            catch (DataFileException ex)
            {
                DataFile.Block(_configPath, ex.Message, false); // steht damit auch im Protokoll
                string text = L.T("Die Konfiguration kann nicht geladen werden:") + "\r\n" + _configPath + "\r\n\r\n" + ex.Message + "\r\n\r\n" +
                    L.T("„Neu beginnen“ legt eine neue Konfiguration an, die alte Datei bleibt als Kopie im selben Ordner. „Ohne Speichern weiter“ verwendet bis zum nächsten Start die Startkonfiguration und ändert die Datei nicht.");
                DialogResult r;
                using (var dlg = new MsgDialog(text, "Monitor Dimmer", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, false, null,
                    new[] { L.T("Neu beginnen"), L.T("Ohne Speichern weiter"), L.T("Beenden") }))
                    r = dlg.ShowDialog();
                if (r == DialogResult.Yes)
                {
                    string copy = DataFile.StartOver(_configPath);
                    Log.Warn("Konfiguration neu begonnen, alte Datei: {0}", copy);
                    AppConfig.EnsureExists(_configPath);
                    return AppConfig.Load(_configPath);
                }
                if (r != DialogResult.No) throw new StartCancelledException();
                Log.Warn("Weiter mit der Startkonfiguration, ohne zu speichern");
                return AppConfig.LoadBuiltIn(_configPath);
            }
        }

        public TrayApp(string baseDir, string dataDir, string configName)
        {
            _baseDir = baseDir;
            _dataDir = dataDir;
            _configPath = Program.InFolder(Path.Combine(dataDir, "Configurations"), configName + ".xml"); // %LOCALAPPDATA%\Monitor Dimmer
            _resourcesDir = Path.Combine(baseDir, "Resources");

            Log.Info("==== Start Monitor Dimmer {0} (Benutzer {1}\\{2}, {3}) ====",
                typeof(TrayApp).Assembly.GetName().Version, Environment.UserDomainName, Environment.UserName,
                Autostart.IsElevated ? "mit Adminrechten" : "ohne Adminrechte");
            Log.Info("Konfiguration: {0}", _configPath);

            if (!File.Exists(_configPath))
            {
                AppConfig.EnsureExists(_configPath);
                Log.Info("Erster Start: Startkonfiguration angelegt");
            }
            _config = LoadConfigAtStart();
            L.Set(L.ParseSetting(_config.Language));
            ActionSeal.SetConfig(_config, _configPath, _resourcesDir); // Prüfwert für Aktionen mit Adminrechten
            StoppedRegistry.Init(configName); // eigene Datei je Konfiguration
            StoppedRegistry.Cleanup(); // alte Einträge samt Startparametern entfernen
            Accent.Enabled = _config.UseWindowsAccentColor;
            Log.SetMaxSize(_config.TraceLogFileMaxSize);
            LogConfigSummary();
            ConfigBackup.Create(_configPath); // auch Änderungen von Hand landen so in den Sicherungen

            // Handle-Nummern hängen fest am Monitor (Configurations\Monitore.ini), nicht an der Reihenfolge von Windows
            _monitors = new MonitorManager(Path.Combine(dataDir, "Configurations", "Monitore.ini"));
            _monitors.Smooth = _config.SmoothTransition;
            _monitors.Refresh();
            _events = new EventRunner(_resourcesDir);
            _resets = new PendingResets(_configPath + ".zuruecksetzen");

            _tray = new NotifyIcon();
            _tray.Icon = LoadIcon();
            _tray.ContextMenuStrip = new ContextMenuStrip();
            _sync = System.Threading.SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            // mit der Startkonfiguration („Ohne Speichern weiter“) fehlen die Profile: Merkdatei für den nächsten Start liegen lassen
            if (DataFile.Problem(_configPath) == null) ResumePendingReset(); // vor dem ersten Profilwechsel: beim letzten Beenden nicht (ganz) geklapptes Zurücksetzen
            // Monitor nimmt die Werte nicht an: kommt aus dem DDC-Thread, Hinweis im Infobereich
            _monitors.Problem += text => _sync.Post(_ => { if (!_exiting) ShowBalloon(text, ToolTipIcon.Warning); }, null);
            _tray.ContextMenuStrip.Opening += (s, e) => BuildMenu();
            _tray.ContextMenuStrip.Opened += (s, e) =>
            {
                MenuHelper.KeepOnScreen(_tray.ContextMenuStrip); // nicht auf den Nachbarbildschirm ragen
                MenuHelper.RoundCorners(_tray.ContextMenuStrip);
            };
            // Klick und Doppelklick auf das Symbol im Infobereich = „Einstellungen …“ (ist das Fenster offen: nach vorn holen),
            // Rechtsklick = Menü; Schalter lassen das Menü offen (globale Vorgabe Tray-Menüs)
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowMainWindow(); };
            _tray.MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowMainWindow(); };
            ModernMenuBuilder.KeepOpenForToggles(_tray.ContextMenuStrip);
            BuildMenu();
            _tray.Visible = true;
            // eigene Dateien, die nicht lesbar sind (Monitore.ini, Update.ini, Fenster.ini, Merkdatei): Hinweis mit Pfad und Grund
            DataFile.SetNotify(text => _sync.Post(_ =>
            {
                if (!_exiting) ShowBalloon(L.T("Datei nicht lesbar, sie wird bis zum Neustart nicht geschrieben:") + "\r\n" + text, ToolTipIcon.Warning);
            }, null));

            _undimTimer.Tick += (s, e) => { _undimTimer.Stop(); Evaluate(true); };
            _reloadTimer.Tick += (s, e) => { _reloadTimer.Stop(); ReloadConfig(false); };
            _reapplyTimer.Tick += (s, e) => { _reapplyTimer.Stop(); Reapply("Bildschirm geändert / Monitor eingeschaltet"); };

            _window = new MessageWindow();
            _window.DisplayChanged += () => ScheduleReapply(true);
            _window.DisplayTurnedOn += () => ScheduleReapply(false);
            _window.Resumed += () => ScheduleReapply(true);
            RegisterHotkeys();

            _current = _config.Undimmed;
            _scriptProfile = _current;
            ApplyMonitors(_current, "Programmstart");
            _gameExitTimer.Tick += (s, e) => CheckGameExit();
            _scheduleTimer.Tick += (s, e) => CheckSchedule();
            _scheduleTimer.Start();
            // unmittelbar vor dem Start des Update-Skripts: laufende Aktionen und Skripte höchstens 45 s abwarten
            Updater.BeforeStart = () => Work.WaitIdle(45000);

            _watcher = new ForegroundWatcher();
            _watcher.Changed += OnForegroundChanged;
            _watcher.Check(true);

            _configWatcher = new FileSystemWatcher(Path.GetDirectoryName(_configPath), Path.GetFileName(_configPath));
            _configWatcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
            _configWatcher.Changed += (s, e) => OnConfigFileChanged();
            _configWatcher.Created += (s, e) => OnConfigFileChanged();
            _configWatcher.Renamed += (s, e) => OnConfigFileChanged();
            _configWatcher.EnableRaisingEvents = true;

            SystemEvents.SessionEnding += OnSessionEnding;
            UpdateTrayText();
            CheckAutostartPath();

            // ---------- Update-Prüfung (wie Fensterpositionen wiederherstellen) ----------
            if (AfterUpdate)
            {
                string result = Updater.LastResult(AfterUpdateAttempt);
                if (result != null && result.StartsWith("OK"))
                {
                    Log.Info("Update auf Version {0} installiert.", result.Substring(2).Trim());
                    ShowBalloon(L.F("Update auf Version {0} installiert.", Ui.ShortVersion(result.Substring(2).Trim())));
                }
                else if (result != null && result.StartsWith("ZURUECK"))
                {
                    Log.Info("Vorherige Version wiederhergestellt.");
                    ShowBalloon(L.T("Vorherige Version wiederhergestellt – das Update kann jetzt erneut installiert werden."));
                }
                else if (result != null)
                {
                    // kurze Meldung ohne Pfade und Technik; der Originaltext steht im Protokoll (globale Vorgabe)
                    Updater.ErrorLog("Update nicht installiert: " + result);
                    ShowBalloon(L.T("Update nicht installiert – die bisherige Version läuft weiter. Einzelheiten stehen im Protokoll."), ToolTipIcon.Warning);
                }
                // war das Fenster vor dem Update offen, wieder öffnen (mit /tray nur im Infobereich)
                if (!AfterUpdateTray) _sync.Post(_ => { if (!_exiting) ShowMainWindow(); }, null);
            }
            AboutDialog.Updates = new UpdateHooks
            {
                Status = UpdateStatusNow,
                Auto = () => Updater.Auto,
                SetAuto = on => Updater.Auto = on,
                CheckNow = () => CheckForUpdates(true),
                CanInstall = () => Updater.CanInstall(_available) || (_available != null && Updater.RepairPending),
                Install = InstallUpdate,
                OpenPage = OpenReleasePage,
                AutoInstall = () => Updater.AutoInstall,
                SetAutoInstall = on =>
                {
                    Updater.AutoInstall = on;
                    Log.Info("Automatisch aktualisieren: {0}", on ? "an" : "aus");
                    if (on) TryAutoUpdate(); // schon eine neue Version bekannt: gleich versuchen
                }
            };
            _tray.BalloonTipClicked += (s, e) =>
            {
                if (_balloonOpensActions) ShowActions();
                else if (_available != null && _balloonIsUpdate) InstallUpdate();
            };
            // mit Adminrechten: nicht bestätigte Aktionen laufen nicht (Hinweis kurz nach dem Start)
            if (ActionSeal.Active && !ActionSeal.Valid && ActionSeal.HasAdminActions(_config))
                _sync.Post(_ => { if (!_exiting) WarnUnconfirmedActions(); }, null);
            CheckProtectedExe();
            // erste Prüfung ca. 15 s nach jedem Start (ohne 20-Stunden-Sperre), danach alle 6 Stunden nachsehen,
            // ob sie fällig ist (höchstens alle 20 Stunden)
            bool firstCheck = true;
            _updateTimer.Tick += (s, e) =>
            {
                _updateTimer.Interval = 6 * 60 * 60 * 1000;
                StoppedRegistry.Cleanup(); // auch bei tagelangem Betrieb
                CheckForUpdates(false, firstCheck);
                firstCheck = false;
            };
            _updateTimer.Start();
            _autoUpdateTimer.Tick += (s, e) => TryAutoUpdate();
        }

        // ================================================================== Kernlogik

        private void OnForegroundChanged(ForegroundInfo info)
        {
            _foreground = info;
            if (info.FileName != null && !ShellProcesses.Contains(info.FileName) && info.ProcessId != (uint)Process.GetCurrentProcess().Id
                && !IsWindowsProgram(info.FullPath))
                _lastCandidate = info;
            Evaluate(false);
        }

        private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

        /// <summary>Programme aus dem Windows-Ordner (mmc.exe, notepad.exe ...) sind nie Spiele.</summary>
        private static bool IsWindowsProgram(string path)
        {
            return path != null && path.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase);
        }

        private DimmingProfile FindAutomaticProfile(ForegroundInfo fg, out ProcessPattern pattern)
        {
            pattern = null;
            if (fg == null || fg.FileName == null) return null;
            foreach (var p in _config.Profiles.Where(x => x.IsAutomatic))
            {
                pattern = p.FindMatch(fg.FullPath, fg.FileName, fg.FullPath == null);
                if (pattern != null) return p;
            }
            return null;
        }

        /// <summary>Entscheidet, welches Profil gelten soll. immediate = Verzögerung beim Entdimmen überspringen.</summary>
        private void Evaluate(bool immediate)
        {
            if (_exiting) return;
            DimmingProfile target;
            ProcessPattern pattern = null;
            if (_enforced != null)
                target = _enforced;
            else
                target = FindAutomaticProfile(_foreground, out pattern) ?? _config.Undimmed;

            if (target == _current)
            {
                _undimTimer.Stop();
                return;
            }

            // Kurzes Wegklicken aus dem Spiel (Alt+Tab, Overlay) soll nicht sofort alles umschalten.
            if (_enforced == null && target.IsUndimmed && !immediate && _config.UndimDelaySeconds > 0)
            {
                if (!_undimTimer.Enabled)
                {
                    _undimTimer.Interval = _config.UndimDelaySeconds * 1000;
                    _undimTimer.Start();
                }
                return;
            }
            _undimTimer.Stop();

            string reason;
            if (_enforced != null) reason = "manuell gewählt";
            else if (pattern != null) reason = "Vordergrund: " + _foreground.Display;
            else reason = "kein Spiel im Vordergrund";
            _matchedBy = pattern != null && _foreground != null ? _foreground.FileName : null;
            SwitchTo(target, reason);
        }

        private void SwitchTo(DimmingProfile target, string reason)
        {
            var previous = _current;
            _current = target;
            Log.Info("Wechsel \"{0}\" -> \"{1}\" ({2})", previous.Name, target.Name, reason);
            ApplyMonitors(target, reason);

            bool automatic = _enforced == null;
            if (automatic && _config.UndimScriptsOnGameExit && target == _scriptProfile && !target.IsUndimmed)
            {
                // Zurück ins laufende Spiel: nur die Monitore dimmen, Skripte sind schon gelaufen
                RememberGame();
                Log.Info("Zurück im Spiel - Skripte laufen nicht erneut");
            }
            else if (automatic && _config.UndimScriptsOnGameExit && target.IsUndimmed && GameRunning())
            {
                // Spiel nur verlassen (Alt+Tab, Fenstermodus, minimiert): Monitore entdimmen, Skripte warten
                Log.Info("Spiel \"{0}\" läuft noch - Skripte erst nach dem Beenden", SafeName(_game));
                _gameExitTimer.Start();
            }
            else
            {
                RunScripts(target);
            }
            UpdateTrayText();
        }

        /// <summary>Aktionen beim Profilwechsel wurden wegen eines Updates zurückgestellt (siehe Work).</summary>
        private bool _scriptsDeferred;

        /// <summary>Führt die Skripte für den Wechsel vom zuletzt "geskripteten" Profil zu target aus.</summary>
        private void RunScripts(DimmingProfile target)
        {
            if (Work.GateClosed && !_exiting)
            {
                // ein Update wird vorbereitet: keine neuen Aktionen; scheitert es, holt ReopenUpdateGate sie nach
                if (!_scriptsDeferred) Log.Info("Aktionen für \"{0}\" zurückgestellt - ein Update wird vorbereitet", target.Name);
                _scriptsDeferred = true;
                return;
            }
            _gameExitTimer.Stop();
            var previous = _scriptProfile ?? _config.Undimmed;
            if (previous != target)
            {
                _events.Switch(previous, target); // fasst überholte Wechsel zusammen (begrenzte Warteschlange)
            }
            _scriptProfile = target;
            if (target.IsUndimmed) ForgetGame();
            else RememberGame();
        }

        private void RememberGame()
        {
            ForgetGame();
            if (_enforced != null || _foreground == null || _foreground.ProcessId == 0) return;
            try { _game = Process.GetProcessById((int)_foreground.ProcessId); }
            catch { _game = null; }
        }

        private void ForgetGame()
        {
            if (_game != null) { try { _game.Dispose(); } catch { } }
            _game = null;
        }

        private bool GameRunning()
        {
            if (_game == null) return false;
            try { return !_game.HasExited; }
            catch { return false; }
        }

        private static string SafeName(Process p)
        {
            try { return p.ProcessName + ".exe"; } catch { return "?"; }
        }

        /// <summary>Alle 2 s, solange Skripte auf das Spielende warten.</summary>
        private void CheckGameExit()
        {
            if (_exiting) { _gameExitTimer.Stop(); return; }
            if (_current != _config.Undimmed || _scriptProfile == _current) { _gameExitTimer.Stop(); return; }
            if (GameRunning()) return;
            Log.Info("Spiel beendet - Skripte für \"{0}\" werden ausgeführt", _current.Name);
            RunScripts(_current);
            UpdateTrayText();
        }

        private void Reapply(string reason)
        {
            if (_current != null && !_exiting) ApplyMonitors(_current, reason);
        }

        // ================================================================== Zeitplan

        private readonly Timer _scheduleTimer = new Timer { Interval = 30 * 1000 };
        /// <summary>Profil, dessen Monitorwerte zuletzt gesetzt wurden (im Zeitraum des Zeitplans nicht _current).</summary>
        private DimmingProfile _applied;

        /// <summary>
        /// Im Leerlauf (Automatik, kein Spiel) gelten im Zeitraum des Zeitplans die Monitorwerte seines Profils statt
        /// "Ungedimmt". Nur die Monitorwerte: Aktionen und Skripte des Profils laufen nicht, der Zustand bleibt "Ungedimmt".
        /// </summary>
        private DimmingProfile Effective(DimmingProfile profile)
        {
            if (profile == null || !profile.IsUndimmed || _enforced != null) return profile;
            var plan = _config.Schedule;
            if (!plan.Enabled || !plan.Contains(DateTime.Now.TimeOfDay)) return profile;
            var p = _config.Find(plan.Profile);
            return p == null || p.IsUndimmed ? profile : p;
        }

        private void ApplyMonitors(DimmingProfile profile, string reason)
        {
            var effective = Effective(profile);
            _applied = effective;
            _monitors.Apply(effective, effective == profile ? reason : reason + ", Zeitplan");
        }

        /// <summary>Alle 30 s und nach dem Umschalten des Modus: Beginnt oder endet der Zeitraum, die Monitore neu setzen.</summary>
        private void CheckSchedule()
        {
            if (_exiting || _current == null || Effective(_current) == _applied) return;
            Log.Info("Zeitplan: Zeitraum {0}", _current.IsUndimmed && Effective(_current) != _current ? "beginnt" : "endet");
            ApplyMonitors(_current, "Zeitplan");
            UpdateTrayText();
        }

        /// <summary>Die Monitore sind gerade über den Zeitplan gedimmt.</summary>
        private bool ScheduleDimmed
        {
            get { return _applied != null && !_applied.IsUndimmed && _current != null && _current.IsUndimmed; }
        }

        private void ScheduleReapply(bool refreshMonitors)
        {
            if (_exiting) return;
            if (refreshMonitors)
            {
                Log.Info("Bildschirmkonfiguration geändert - Monitore werden neu erkannt");
                _reapplyTimer.Stop();
                _reapplyTimer.Interval = Math.Max(1, _config.ReapplyDelaySeconds) * 1000;
                _monitors.Refresh(); // läuft im DDC-Thread vor dem erneuten Anwenden
            }
            else
            {
                _reapplyTimer.Interval = Math.Max(1, _config.ReapplyDelaySeconds) * 1000;
            }
            _reapplyTimer.Stop();
            _reapplyTimer.Start();
        }

        private void Enforce(DimmingProfile profile)
        {
            _enforced = profile;
            Log.Info(profile == null ? "Automatik aktiviert" : "Profil \"{0}\" erzwungen", profile == null ? null : profile.Name);
            Evaluate(true);
            CheckSchedule(); // erzwungenes "Ungedimmt" hebt den Zeitplan auf, Automatik schaltet ihn wieder ein
            UpdateTrayText();
        }

        private void TogglePause()
        {
            if (_enforced != null && _enforced.IsUndimmed)
            {
                Enforce(null);
                ShowBalloon(L.T("Automatik ist wieder aktiv."));
            }
            else
            {
                Enforce(_config.Undimmed);
                ShowBalloon(L.T("Pausiert – Monitore bleiben ungedimmt."));
            }
        }

        // ================================================================== Spieleliste

        private DimmingProfile DefaultListProfile()
        {
            return _config.Profiles.FirstOrDefault(p => p.IsAutomatic && p.Patterns.Count > 0)
                ?? _config.Profiles.FirstOrDefault(p => p.IsAutomatic);
        }

        private void AddCandidateTo(DimmingProfile profile)
        {
            var c = _lastCandidate;
            if (c == null || c.FullPath == null)
            {
                ShowBalloon(L.T("Kein Programm erkannt. Erst das Spiel in den Vordergrund holen."), ToolTipIcon.Warning);
                return;
            }
            if (profile == null)
            {
                ShowBalloon(L.T("Es gibt kein Profil mit Automatik."), ToolTipIcon.Warning);
                return;
            }
            ProcessPattern existing;
            var owner = FindAutomaticProfile(c, out existing);
            if (owner != null)
            {
                ShowBalloon(L.F("{0} ist schon in „{1}“ enthalten.", c.FileName, owner.Title));
                return;
            }
            try
            {
                _configWatcher.EnableRaisingEvents = false;
                AppConfig.AddProcessPath(_configPath, profile.Name, c.FullPath);
                Log.Info("\"{0}\" zu Profil \"{1}\" hinzugefügt", c.FullPath, profile.Name);
                ReloadConfig(true);
                ShowBalloon(L.F("{0} wurde zu „{1}“ hinzugefügt.", c.FileName, profile.Title));
            }
            catch (Exception ex)
            {
                Log.Error("Hinzufügen fehlgeschlagen: {0}", ex);
                ShowBalloon(L.T("Hinzufügen fehlgeschlagen:") + " " + ex.Message, ToolTipIcon.Error);
            }
            finally
            {
                _configWatcher.EnableRaisingEvents = true;
            }
        }

        /// <summary>Merkt Spielordner, die nicht mehr vorgeschlagen werden sollen.</summary>
        private void SaveIgnoredFolders(List<string> folders)
        {
            _configWatcher.EnableRaisingEvents = false;
            try
            {
                AppConfig.AddIgnoredFolders(_configPath, folders);
                Log.Info("{0} Spielordner werden nicht mehr vorgeschlagen", folders.Count);
                ReloadConfig(true);
            }
            finally
            {
                _configWatcher.EnableRaisingEvents = true;
            }
        }

        /// <summary>Speichert die Programmliste eines Profils (aus dem Fenster "Spieleliste").</summary>
        private void SaveProcessList(string profileName, List<string> paths)
        {
            _configWatcher.EnableRaisingEvents = false;
            try
            {
                AppConfig.SetProcessPaths(_configPath, profileName, paths);
                Log.Info("Spieleliste von \"{0}\" gespeichert ({1} Einträge)", profileName, paths.Count);
                ReloadConfig(true);
            }
            finally
            {
                _configWatcher.EnableRaisingEvents = true;
            }
        }

        private static bool SafeExists(string path)
        {
            bool missing;
            try { return ActionSeal.SafeToTouch(path, out missing) && !missing && File.Exists(path); } catch { return false; }
        }

        // ================================================================== Konfiguration

        private void OnConfigFileChanged()
        {
            // Kommt aus einem anderen Thread -> auf den UI-Thread holen
            _sync.Post(_ => { if (!_exiting) { _reloadTimer.Stop(); _reloadTimer.Start(); } }, null);
        }

        private void ReloadConfig(bool quiet)
        {
            // beim Start nicht lesbar („Ohne Speichern weiter“): bis zum Neustart gilt die Startkonfiguration
            if (DataFile.Problem(_configPath) != null)
            {
                Log.Info("Konfiguration geändert - wird erst nach einem Neustart gelesen");
                return;
            }
            AppConfig cfg;
            try
            {
                cfg = AppConfig.Load(_configPath);
            }
            catch (Exception ex)
            {
                Log.Error("Konfiguration fehlerhaft, alte Einstellungen bleiben aktiv: {0}", ex.Message);
                ShowBalloon(L.T("Konfiguration fehlerhaft – alte Einstellungen bleiben aktiv.") + "\r\n" + ex.Message, ToolTipIcon.Error);
                return;
            }
            _config = cfg;
            L.Set(L.ParseSetting(cfg.Language));
            bool sealWasValid = ActionSeal.Valid;
            if (!ActionSeal.SetConfig(cfg, _configPath, _resourcesDir) && sealWasValid && ActionSeal.Active && ActionSeal.HasAdminActions(cfg) && !quiet)
                _sync.Post(_ => { if (!_exiting) WarnUnconfirmedActions(); }, null);
            Accent.Enabled = cfg.UseWindowsAccentColor;
            Accent.Refresh();
            Log.SetMaxSize(cfg.TraceLogFileMaxSize);
            Log.Info("Konfiguration neu geladen");
            ConfigBackup.Create(_configPath);
            LogConfigSummary();

            _current = cfg.Find(_current.Name) ?? cfg.Undimmed;
            if (_scriptProfile != null) _scriptProfile = cfg.Find(_scriptProfile.Name) ?? cfg.Undimmed;
            if (_enforced != null) _enforced = cfg.Find(_enforced.Name);
            _monitors.Smooth = cfg.SmoothTransition;
            ApplyMonitors(_current, "Konfiguration neu geladen");
            if (!_hotkeysSuspended)
            {
                _window.UnregisterAllHotkeys();
                RegisterHotkeys();
            }
            var ico = LoadIcon();
            _tray.Icon = ico;
            Evaluate(false);
            UpdateTrayText();
            GameListForm.RefreshIfOpen();
            if (!quiet) ShowBalloon(L.T("Konfiguration neu geladen."));
        }

        private void LogConfigSummary()
        {
            foreach (var p in _config.Profiles)
            {
                Log.Info("  Profil \"{0}\" ({1}){2}{3}: {4} Programme, {5} Skripte", p.Name, p.Title,
                    p.IsUndimmed ? " [ungedimmt]" : "", p.IsAutomatic ? " [Automatik]" : "", p.Patterns.Count, p.Handlers.Count);
            }
        }

        private void RegisterHotkeys()
        {
            if (_hotkeysSuspended) return;
            _hotkeyStatus.Clear();
            foreach (var hk in _config.Hotkeys)
            {
                var def = hk;
                Action action = null;
                string act = (def.Action ?? "").Trim();
                if (act.Equals("AddForegroundProcess", StringComparison.OrdinalIgnoreCase))
                    action = () => AddCandidateTo(def.Profile != null ? _config.Find(def.Profile) : DefaultListProfile());
                else if (act.Equals("EnforceProfile", StringComparison.OrdinalIgnoreCase))
                    action = () =>
                    {
                        var p = _config.Find(def.Profile ?? "");
                        if (p == null) return;
                        Enforce(_enforced == p ? null : p);
                        ShowBalloon(_enforced == null ? L.T("Automatik ist wieder aktiv.") : L.F("Erzwungen: {0}", p.Title));
                    };
                else if (act.Equals("SetProfile", StringComparison.OrdinalIgnoreCase))
                    action = () =>
                    {
                        var p = _config.Find(def.Profile ?? "");
                        if (p == null) return;
                        if (_enforced != p) Enforce(p);
                        ShowBalloon(L.F("Fest eingestellt: {0}", p.Title));
                    };
                else if (act.Equals("Automatic", StringComparison.OrdinalIgnoreCase))
                    action = () => { Enforce(null); ShowBalloon(L.T("Automatik ist wieder aktiv.")); };
                else if (act.Equals("TogglePause", StringComparison.OrdinalIgnoreCase))
                    action = TogglePause;
                else if (act.Equals("Reapply", StringComparison.OrdinalIgnoreCase))
                    action = () => Reapply("Hotkey");
                else if (act.Equals("ShowMonitors", StringComparison.OrdinalIgnoreCase))
                    action = ShowMonitors;
                else if (act.Equals("ShowGameList", StringComparison.OrdinalIgnoreCase))
                    action = ShowGameList;

                if (action == null)
                {
                    Log.Warn("Hotkey {0}: unbekannte Aktion \"{1}\"", def.Keys, def.Action);
                    continue;
                }
                string err = _window.RegisterHotkey(def.Keys, action);
                _hotkeyStatus[HotkeyActions.Normalize(def.Keys)] = err ?? "";
                if (err != null)
                {
                    Log.Warn("Hotkey {0} ({1}) nicht registriert: {2}", def.Keys, def.Action, err);
                    ShowBalloon(L.F("Tastenkürzel {0} nicht verfügbar: {1}", def.Keys, err), ToolTipIcon.Warning);
                }
                else
                {
                    Log.Info("Hotkey {0} -> {1}{2}", def.Keys, def.Action, def.Profile != null ? " (" + def.Profile + ")" : "");
                }
            }
        }

        // ================================================================== Oberfläche

        private Icon LoadIcon()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(_config.TrayIconFile))
                {
                    string p = _config.TrayIconFile;
                    if (!Path.IsPathRooted(p)) p = Path.Combine(_resourcesDir, p);
                    bool missing; // beim Start nur lokale Pfade ohne Umleitung lesen
                    if (ActionSeal.SafeToTouch(p, out missing) && !missing && File.Exists(p))
                    {
                        var ico = new Icon(p, SystemInformation.SmallIconSize);
                        if (_icon != null) _icon.Dispose();
                        _icon = ico;
                        return ico;
                    }
                    Log.Warn("Tray-Icon nicht gefunden: {0}", p);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Tray-Icon konnte nicht geladen werden: {0}", ex.Message);
            }
            return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }

        private string StatusText()
        {
            string s;
            if (_current == null || _current.IsUndimmed) s = ScheduleDimmed ? L.F("Zeitplan: {0}", _applied.Title) : L.T("Ungedimmt");
            else s = _current.Title;
            if (_enforced != null) s += " " + (_enforced.IsUndimmed ? L.T("(pausiert)") : L.T("(erzwungen)"));
            else if (_matchedBy != null && _current != null && !_current.IsUndimmed) s += " - " + _matchedBy;
            if (_gameExitTimer.Enabled && _game != null) s += " " + L.T("(Spiel läuft noch)");
            return s;
        }

        private void UpdateTrayText()
        {
            string t = _config.ProductName + "\n" + StatusText();
            _tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
        }

        private MenuTheme _theme;
        private ModernRenderer _renderer;
        private float _menuScale = 1f;

        private void BuildMenu()
        {
            Theme.Refresh();
            var menu = _tray.ContextMenuStrip;
            var oldItems = menu.Items.Cast<ToolStripItem>().ToList();
            menu.Items.Clear();
            foreach (var old in oldItems) old.Dispose();

            using (var g = menu.CreateGraphics()) _menuScale = g.DpiX / 96f;
            _theme = MenuTheme.Current();
            _renderer = new ModernRenderer(_theme, _menuScale);
            menu.Renderer = _renderer;
            menu.Font = new Font("Segoe UI", 9.5f);
            menu.ShowCheckMargin = false;
            menu.ShowItemToolTips = false; // Hinweisfenster würden unter dem Mauszeiger Klicks abfangen
            menu.ShowImageMargin = true;
            // Breite der Symbolspalte; Symbole, Haken und Punkte werden darin mittig gezeichnet
            menu.ImageScalingSize = new Size(IconWidth, (int)(16 * _menuScale));
            menu.Padding = new Padding(0, (int)(4 * _menuScale), 0, 0); // unten über MenuSpacer (Padding.Bottom wird ignoriert)
            MenuHelper.NoLegacyShadow(menu);

            // Aufbau für alle Programme gleich (globale Vorgabe „Tray-Menüs › Einheitlicher Aufbau“, Referenz Wake on LAN):
            // Kopf | Einstellungen … | Funktionen (Modus, Spiel, erneut anwenden) | Mit Windows starten | Update, Info, Beenden

            // ---------- Kopf ----------
            Image appIcon = null;
            try { using (var ico = new Icon(Icon.ExtractAssociatedIcon(Application.ExecutablePath), 64, 64)) appIcon = ico.ToBitmap(); } catch { }
            bool newVersion = _available != null && !_installing && !Demo.Active;
            string version = "v" + Ui.DisplayVersion;
            var header = new MenuHeader(_theme, _menuScale, appIcon)
            {
                Title = _config.ProductName,
                Badge = Autostart.IsElevated && !Demo.Active ? "ADMIN" : null,
                Status = StatusText(),
                // neue Version auch im Kopf: "v2.93 → 2.94" in Akzentfarbe
                Version = newVersion ? version + " \u2192 " + Ui.ShortVersion(_available.Version) : version,
                VersionHighlight = newVersion
            };
            // Statusfarben (für alle Programme gleich): grün = Automatik läuft, grau = Profil fest bzw. pausiert,
            // orange = nicht bestätigte Aktionen mit Adminrechten (laufen nicht)
            bool attention = !Demo.Active && ActionSeal.Active && !ActionSeal.Valid && ActionSeal.HasAdminActions(_config);
            header.StatusColor = attention ? MenuHeader.StatusAttention
                : _enforced != null ? MenuHeader.StatusOff
                : MenuHeader.StatusActive;
            header.Size = header.GetPreferredSize(Size.Empty);
            menu.Items.Add(header);
            menu.Items.Add(new ToolStripSeparator());

            // ---------- Einstellungen (Programm ohne eigenes Hauptfenster: das Fenster ist das Einstellungsfenster) ----------
            var settings = Item(L.T("Einstellungen …"), MenuHelper.Settings, ShowMainWindow);
            settings.Font = new Font(menu.Font, FontStyle.Bold);
            menu.Items.Add(settings);
            menu.Items.Add(new ToolStripSeparator());

            // ---------- Funktionen: Modus ----------
            menu.Items.Add(Section(L.T("Modus")));
            var auto = Item(L.T("Automatik (Spiele erkennen)"), MenuHelper.Auto, () => Enforce(null));
            auto.Checked = _enforced == null;
            auto.Radio = true;
            auto.ShortcutKeyDisplayString = HotkeyText("Automatic", null);
            menu.Items.Add(auto);
            foreach (var p in _config.Profiles)
            {
                var prof = p;
                var item = Item(prof.Title, '\0', () => Enforce(prof));
                item.Checked = _enforced == prof;
                item.Radio = true;
                item.ToolTipText = L.T("Dieses Profil fest verwenden, bis wieder Automatik gewählt wird");
                item.ShortcutKeyDisplayString = HotkeyText("SetProfile", prof.Name)
                    ?? (prof.IsUndimmed ? HotkeyText("TogglePause", null) : HotkeyText("EnforceProfile", prof.Name));
                menu.Items.Add(item);
            }
            menu.Items.Add(new ToolStripSeparator());

            // ---------- Funktionen: Spiel ----------
            var c = _lastCandidate;
            if (c != null && c.FullPath != null)
            {
                ProcessPattern dummy;
                var owner = FindAutomaticProfile(c, out dummy);
                if (owner != null)
                {
                    var known = Item(L.F("{0} ist in der Spieleliste", c.FileName), MenuHelper.Game, null);
                    known.Enabled = false;
                    menu.Items.Add(known);
                }
                else
                {
                    var add = Item(L.F("{0} zur Spieleliste hinzufügen", c.FileName), MenuHelper.Add, null);
                    add.ToolTipText = c.FullPath;
                    add.ShortcutKeyDisplayString = HotkeyText("AddForegroundProcess", null);
                    foreach (var p in _config.Profiles.Where(x => x.IsAutomatic))
                    {
                        var prof = p;
                        add.DropDownItems.Add(Item(prof.Title, '\0', () => AddCandidateTo(prof)));
                    }
                    StyleDropDown(add);
                    menu.Items.Add(add);
                }
            }
            var reapply = Item(L.T("Profil erneut anwenden"), MenuHelper.Refresh, () => Reapply("manuell"));
            reapply.ShortcutKeyDisplayString = HotkeyText("Reapply", null);
            menu.Items.Add(reapply);
            menu.Items.Add(new ToolStripSeparator());

            // ---------- Programm-Schalter (Menü bleibt beim Umschalten offen) ----------
            bool autoOn = Demo.Active || Autostart.IsEnabled(); // Screenshots: an
            GlyphMenuItem autostart = null;
            autostart = Item(L.T("Mit Windows starten"), MenuHelper.Startup, () => ToggleAutostart(autoOn, on =>
            {
                autoOn = on;
                if (autostart.IsDisposed) return;
                autostart.ToggleOn = on; // Menü ist noch offen: Schalter sofort neu zeichnen
                autostart.ToolTipText = on ? L.T("An: startet bei der Anmeldung mit Adminrechten") : L.T("Aus: klicken, um den Autostart (mit Adminrechten) einzurichten");
                autostart.Invalidate();
            }));
            autostart.IsToggle = true;
            autostart.ToggleOn = autoOn;
            autostart.ToolTipText = autoOn ? L.T("An: startet bei der Anmeldung mit Adminrechten") : L.T("Aus: klicken, um den Autostart (mit Adminrechten) einzurichten");
            // Platz rechts für den Schalter: Windows reserviert die Breite des "Tastenkürzel"-Texts
            autostart.ShortcutKeyDisplayString = "\u2007\u2007\u2007\u2007\u2007\u2007";
            menu.Items.Add(autostart);
            menu.Items.Add(new ToolStripSeparator());

            // ---------- Update (fett, nur bei neuer Version), Info, Beenden ----------
            if (_available != null)
            {
                // im Projektordner bzw. ohne ZIP öffnet der Eintrag die Release-Seite
                bool canInstall = Updater.CanInstall(_available) || Updater.RepairPending;
                var install = Item(_installing ? L.T("Update wird geladen …") : L.F("Update auf {0} installieren …", Ui.ShortVersion(_available.Version)), MenuHelper.Download,
                    canInstall ? (Action)InstallUpdate : OpenReleasePage);
                install.Font = new Font(menu.Font, FontStyle.Bold);
                install.Enabled = !_installing;
                menu.Items.Add(install);
            }
            menu.Items.Add(Item(L.T("Info über Monitor Dimmer"), MenuHelper.Info, ShowInfo));
            menu.Items.Add(Item(L.T("Beenden"), MenuHelper.Power, Quit));
            MenuHelper.AddBottomSpacer(menu, _menuScale, true); // Tray-Menü mit Kopf: 6, Untermenüs 3
        }

        private GlyphMenuItem Item(string text, char glyph, Action action)
        {
            var item = new GlyphMenuItem(text);
            int pad = (int)(5 * _menuScale);
            item.Padding = new Padding(0, pad, (int)(8 * _menuScale), pad);
            item.ShowShortcutKeys = true;
            item.FixedHeight = RowHeight;
            if (glyph != '\0') item.Glyph = MenuHelper.Glyph(glyph, _theme.Text, (int)(16 * _menuScale));
            // Unsichtbarer Platzhalter: Windows reserviert damit die volle Breite der Symbolspalte
            item.Image = MenuHelper.Blank(IconWidth, (int)(16 * _menuScale));
            item.ImageScaling = ToolStripItemImageScaling.None;
            if (action != null) item.Click += (s, e) => action();
            return item;
        }

        private int IconWidth { get { return (int)(36 * _menuScale); } }

        /// <summary>Einheitliche Zeilenhöhe wie im Hauptmenü: Schrifthöhe + je 4 Einheiten oben und unten.</summary>
        private int RowHeight
        {
            get
            {
                var f = _tray.ContextMenuStrip.Font;
                return TextRenderer.MeasureText("Ag", f).Height + (int)(8 * _menuScale);
            }
        }

        /// <summary>Autostart umschalten, im Hintergrund (die Adminabfrage von Windows blockiert sonst das Programm).</summary>
        private void ToggleAutostart(bool currentlyOn) { ToggleAutostart(currentlyOn, null); }

        /// <param name="done">nach dem Umschalten mit dem neuen Zustand (z. B. Schalter im offenen Menü neu zeichnen)</param>
        private void ToggleAutostart(bool currentlyOn, Action<bool> done)
        {
            string exe = Application.ExecutablePath;
            if (!currentlyOn)
            {
                // Abweichung „Autostart mit Adminrechten“: nur aus einem geschützten Ordner und mit kurzer Erklärung
                string blocker = Autostart.ExeBlocker(exe);
                if (blocker != null)
                {
                    Log.Warn("Autostart nicht eingerichtet: {0}", blocker);
                    MessageBox.Show(L.Shown(blocker), "Monitor Dimmer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (MessageBox.Show(L.T("Monitor Dimmer startet dann bei jeder Anmeldung mit Administratorrechten, damit Aktionen wie „Dienst beenden“ ohne Rückfrage laufen.\r\n\r\nMit Adminrechten laufen solche Aktionen nur, wenn sie unter „Aktionen“ gespeichert (bestätigt) sind. Programme startet Monitor Dimmer immer ohne Adminrechte.\r\n\r\nAutostart mit Adminrechten einrichten?"), "Monitor Dimmer",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            }
            Log.Info("Autostart wird {0}", currentlyOn ? "entfernt" : "eingerichtet");
            var ui = System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext();
            System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                bool ok = currentlyOn ? Autostart.Disable() : Autostart.Enable(exe);
                return ok ? (Autostart.IsEnabled() ? 1 : 0) : -1;
            }).ContinueWith(t =>
            {
                int r = t.Exception != null ? -1 : t.Result;
                if (r < 0) ShowBalloon(L.T("Autostart konnte nicht geändert werden (Adminrechte abgelehnt?)."), ToolTipIcon.Warning);
                else ShowBalloon(r == 1 ? L.T("Autostart ist eingerichtet.") : L.T("Autostart ist entfernt."));
                if (done != null) done(r < 0 ? currentlyOn : r == 1);
            }, ui);
        }

        private MenuSection Section(string text)
        {
            var sec = new MenuSection(text, _theme, _menuScale);
            sec.Size = sec.GetPreferredSize(Size.Empty);
            return sec;
        }

        private void StyleDropDown(ToolStripMenuItem parent)
        {
            var dd = parent.DropDown;
            dd.Renderer = _renderer;
            dd.ShowItemToolTips = false;
            dd.Font = _tray.ContextMenuStrip.Font;
            var ddm = dd as ToolStripDropDownMenu;
            if (ddm != null)
            {
                ddm.ShowCheckMargin = false;
                ddm.ShowImageMargin = true;
                ddm.ImageScalingSize = _tray.ContextMenuStrip.ImageScalingSize;
            }
            // Windows berücksichtigt den oberen Innenabstand bei Untermenüs nicht zuverlässig:
            // oben eine feste, unsichtbare Leerzeile, unten der normale Rand
            dd.Padding = Padding.Empty; // Rand oben 4 über AddEdgeSpacers, unten MenuSpacer (3)
            MenuHelper.NoLegacyShadow(dd);
            MenuHelper.AddEdgeSpacers(dd, (int)(4 * _menuScale));
            MenuHelper.AddBottomSpacer(dd, _menuScale);
            dd.Opened += (s, e) => MenuHelper.RoundCorners(dd);
        }

        /// <summary>Tastenkürzel für eine Aktion als Anzeigetext (oder null).</summary>
        private string HotkeyText(string action, string profile)
        {
            var hk = _config.Hotkeys.FirstOrDefault(h => string.Equals(h.Action, action, StringComparison.OrdinalIgnoreCase) &&
                (profile == null || string.Equals(h.Profile, profile, StringComparison.OrdinalIgnoreCase)));
            return hk == null ? null : HotkeyActions.Display(hk.Keys).Replace(" + ", "+");
        }

        // ================================================================== Hauptfenster mit Navigation

        private MainWindow _main;
        private PageDef _pageMonitors, _pageGames, _pageHotkeys, _pageActions, _pageSchedule, _pageGeneral;

        /// <summary>Seiten des Hauptfensters (ein Fenster statt einzelner Fenster, wie Wake on LAN).</summary>
        private void CreatePages()
        {
            Func<Icon> icon = () => Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            BufferedListView.SetUserRowUnits(MainWindow.ReadRowUnits()); // Einstellung „Zeilenhöhe“ (lokal, ab 2.97)
            _pageMonitors = new PageDef
            {
                Text = L.T("Monitore"), Glyph = MenuHelper.Monitor,
                Create = () => new MonitorForm(_monitors, () => _config, () => ScheduleDimmed ? _applied : _current, icon())
            };
            _pageGames = new PageDef
            {
                Text = L.T("Spieleliste"), Glyph = MenuHelper.Game,
                Create = () => new GameListForm(() => _config, SaveProcessList, SaveIgnoredFolders, icon()),
                Save = f => ((GameListForm)f).SaveAll()
            };
            _pageHotkeys = new PageDef
            {
                Text = L.T("Tastenkürzel"), Glyph = MenuHelper.Keyboard,
                Create = () => new HotkeyForm(_config, keys =>
                {
                    string st;
                    return _hotkeyStatus.TryGetValue(keys, out st) ? st : null;
                }, icon()),
                // solange die Seite zu sehen ist, sind die Tastenkürzel abgeschaltet
                Opened = () =>
                {
                    _hotkeysSuspended = true;
                    _window.UnregisterAllHotkeys();
                },
                Save = f => SaveHotkeys(((HotkeyForm)f).Result),
                Closed = () =>
                {
                    _hotkeysSuspended = false;
                    _window.UnregisterAllHotkeys();
                    RegisterHotkeys();
                }
            };
            _pageActions = new PageDef
            {
                Text = L.T("Aktionen"), Glyph = MenuHelper.Actions,
                Create = () =>
                {
                    var def = DefaultListProfile();
                    string select = _current != null && !_current.IsUndimmed ? _current.Name : (def != null ? def.Name : null);
                    return new ActionsForm(_config, _resourcesDir, select, icon(),
                        ActionSeal.NeedsConfirmation(_config, _configPath, _resourcesDir));
                },
                Save = f => SaveActions((ActionsForm)f)
            };
            _pageSchedule = new PageDef
            {
                Text = L.T("Zeitplan"), Glyph = MenuHelper.Clock,
                Create = () => new ScheduleForm(_config, icon()),
                Save = f => SaveSchedule(((ScheduleForm)f).Result)
            };
            // Einstellungen des Programms (Sprache, Start, Dimmen, Fenster, Updates, Sichern); Schalter erst mit „Speichern“
            _pageGeneral = new PageDef
            {
                Text = L.T("Allgemein"), Glyph = MenuHelper.Settings,
                Create = () => new SettingsForm(new SettingsValues
                {
                    Language = L.ParseSetting(_config.Language),
                    Autostart = Demo.Active || Autostart.IsEnabled(),
                    Smooth = _config.SmoothTransition,
                    RowUnits = BufferedListView.UserRowUnits,
                    UpdateCheck = Updater.Auto,
                    UpdateAutoInstall = Updater.AutoInstall
                }, icon())
                {
                    OpenBackups = OpenBackups,
                    OpenDataFolder = () => OpenFile(_dataDir, false),
                    ResetSize = () => { if (_main != null && !_main.IsDisposed) _main.ResetSize(); }
                },
                Save = f => SaveGeneral((SettingsForm)f)
            };
        }

        /// <summary>Alle Seiten in der Reihenfolge der Navigation.</summary>
        private List<PageDef> AllPages()
        {
            if (_pageMonitors == null) CreatePages();
            return new List<PageDef> { _pageMonitors, _pageGames, _pageActions, _pageSchedule, _pageHotkeys, _pageGeneral };
        }

        /// <summary>Beenden über das Menü bzw. die Navigation: bei ungespeicherten Änderungen im Fenster erst nachfragen.</summary>
        private void Quit()
        {
            if (_main != null && !_main.IsDisposed && !_main.ConfirmDiscard()) return;
            _quitByUser = true;
            ExitThread();
        }

        private void OpenPage(PageDef page)
        {
            if (_pageMonitors == null) CreatePages();
            if (_main == null || _main.IsDisposed)
            {
                _main = new MainWindow(AllPages(),
                    Icon.ExtractAssociatedIcon(Application.ExecutablePath),
                    ShowSettingsMenu,
                    () => _sync.Post(_ => Quit(), null)); // "Beenden" erst nach dem Klick ausführen
                _main.FormClosed += (s, e) => _main = null;
                RefreshUpdateBar();
            }
            _main.Open(page);
        }

        private void ShowMonitors() { OpenPage(Pages().Item1); }
        private void ShowGameList() { OpenPage(Pages().Item2); }
        private void ShowHotkeys() { OpenPage(Pages().Item3); }
        private void ShowActions() { OpenPage(Pages().Item4); }
        private void ShowSchedule() { Pages(); OpenPage(_pageSchedule); }
        /// <summary>
        /// "Extras" unten in der Navigation des Fensters (reines Einstellungsfenster, globale Vorgabe „Navigation links“):
        /// Info, Anleitung, Protokoll, Sicherungen, dazu Konfiguration und Ordner; Menü rechts über dem Knopf. Die Schalter
        /// (Mit Windows starten, Sanft überblenden, Sprache, Updates) stehen seit 2.93 auf der Seite „Allgemein“.
        /// </summary>
        private void ShowSettingsMenu(Control anchor)
        {
            var mb = new ModernMenuBuilder(anchor);
            var menu = mb.CreateMenu();
            menu.Items.Add(mb.Item(L.T("Info über Monitor Dimmer"), MenuHelper.Info, ShowInfo));
            menu.Items.Add(mb.Item(L.T("Anleitung"), MenuHelper.Document, () => OpenFile(L.ManualPath(_baseDir), true)));
            menu.Items.Add(mb.Item(L.T("Protokoll öffnen"), MenuHelper.Log, () => OpenFile(Log.FilePath, true)));
            menu.Items.Add(mb.Item(L.T("Sicherungen öffnen"), MenuHelper.History, OpenBackups));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(mb.Item(L.T("Konfiguration bearbeiten"), MenuHelper.Document, () => OpenFile(_configPath, true)));
            menu.Items.Add(mb.Item(L.T("Konfiguration neu laden"), MenuHelper.Sync, () => ReloadConfig(false)));
            menu.Items.Add(mb.Item(L.T("Programmordner öffnen"), MenuHelper.Folder, () => OpenFile(_baseDir, false)));
            menu.Items.Add(mb.Item(L.T("Datenordner öffnen"), MenuHelper.Folder, () => OpenFile(_dataDir, false)));
            menu.Closed += (s, e) =>
            {
                var w = anchor.FindForm() as MainWindow;
                if (w != null) w.SettingsMenuClosed();
                anchor.BeginInvoke(new Action(menu.Dispose));
            };
            // rechts über dem Knopf, auf den Bildschirm des Fensters begrenzt
            MenuHelper.ShowOnScreen(menu, anchor, new Point(anchor.Width + (int)(4 * _menuScale), anchor.Height), true);
        }

        /// <summary>Info-Fenster als kleines Pop-up (über dem Hauptfenster, falls es offen ist).</summary>
        private void ShowInfo() { AboutDialog.ShowFor(_main != null && !_main.IsDisposed && _main.Visible ? _main : null); }

        private bool _updateLater; // "Später" in der Hinweisleiste: bis zum nächsten Programmstart nicht mehr zeigen

        /// <summary>Hinweisleiste im Fenster an den Update-Stand anpassen (nur bei neuer Version sichtbar).</summary>
        private void RefreshUpdateBar()
        {
            if (_main == null || _main.IsDisposed) return;
            if (_available == null || _updateLater || Demo.Active) { _main.HideUpdateBar(); return; }
            string blocker = Updater.InstallBlocker();
            if (blocker == null && _available.Problem != null)
                blocker = L.F("Monitor Dimmer installiert dieses Update nicht: {0}", _available.Problem) + " " + (_available.ProblemDetail ?? "") + " " + L.T("Die Release-Seite ist trotzdem erreichbar.");
            // nicht abgeschlossenes Update: „Jetzt aktualisieren“ bietet die Wiederherstellung an
            bool repair = blocker == Updater.PendingText;
            if (repair) blocker += " " + L.T("Ein Klick stellt die vorherige Version wieder her.");
            _main.ShowUpdateBar(_available.Version, (Updater.CanInstall(_available) || repair) && !_installing, blocker, InstallUpdate, OpenReleasePage, () => _updateLater = true);
        }

        private void ShowMainWindow()
        {
            if (_main != null && !_main.IsDisposed && _main.Current != null) { _main.Open(_main.Current); return; }
            OpenPage(Pages().Item2); // Spieleliste
        }

        private Tuple<PageDef, PageDef, PageDef, PageDef> Pages()
        {
            if (_pageMonitors == null) CreatePages();
            return Tuple.Create(_pageMonitors, _pageGames, _pageHotkeys, _pageActions);
        }

        // Speichern der Seiten: Rückgabe null = gespeichert, sonst die Fehlermeldung (steht dann rot im Fenster)

        private string SaveHotkeys(List<HotkeyDef> hotkeys)
        {
            _configWatcher.EnableRaisingEvents = false;
            try
            {
                AppConfig.SetHotkeys(_configPath, hotkeys);
                Log.Info("Tastenkürzel gespeichert ({0})", hotkeys.Count);
                ReloadConfig(true);
                return null;
            }
            catch (Exception ex)
            {
                Log.Error("Tastenkürzel speichern: {0}", ex.Message);
                return L.T("Tastenkürzel konnten nicht gespeichert werden:") + " " + ex.Message;
            }
            finally
            {
                _configWatcher.EnableRaisingEvents = true;
            }
        }

        private string SaveSchedule(ScheduleDef schedule)
        {
            _configWatcher.EnableRaisingEvents = false;
            try
            {
                AppConfig.SetSchedule(_configPath, schedule);
                Log.Info("Zeitplan gespeichert ({0})", schedule.Enabled
                    ? ScheduleDef.Format(schedule.From) + " bis " + ScheduleDef.Format(schedule.To) + ", Profil " + schedule.Profile : "aus");
                ReloadConfig(true);
                return null;
            }
            catch (Exception ex)
            {
                Log.Error("Zeitplan speichern: {0}", ex.Message);
                return L.T("Zeitplan konnte nicht gespeichert werden:") + " " + ex.Message;
            }
            finally
            {
                _configWatcher.EnableRaisingEvents = true;
            }
        }

        /// <summary>
        /// Seite „Allgemein“ speichern (Speichern im Fenster, globale Vorgabe „Einstellungsseiten“): Sprache, Sanft überblenden,
        /// Update-Schalter; „Mit Windows starten“ nur, wenn es auf der Seite umgeschaltet wurde (das Tray-Menü schaltet es sofort,
        /// ein späteres Speichern darf das nicht überschreiben). Rückgabe null = gespeichert, sonst die Fehlermeldung.
        /// </summary>
        private string SaveGeneral(SettingsForm f)
        {
            var v = f.Result;
            bool languageChanged = L.ParseSetting(_config.Language) != L.ParseSetting(v.Language);
            _configWatcher.EnableRaisingEvents = false;
            try
            {
                if (languageChanged)
                {
                    AppConfig.SetRootValue(_configPath, "Language", L.ParseSetting(v.Language)); // Code oder „Auto“
                    Log.Info("Sprache: {0}", v.Language);
                }
                if (_config.SmoothTransition != v.Smooth)
                {
                    AppConfig.SetRootValue(_configPath, "SmoothTransition", v.Smooth ? "true" : "false");
                    Log.Info("Sanft überblenden: {0}", v.Smooth ? "an" : "aus");
                }
                ReloadConfig(true);
            }
            catch (Exception ex)
            {
                Log.Error("Einstellung speichern: {0}", ex.Message);
                return L.T("Einstellung konnte nicht gespeichert werden:") + " " + ex.Message;
            }
            finally
            {
                _configWatcher.EnableRaisingEvents = true;
            }
            // Update-Schalter sind PC-bezogen (nicht in der Konfiguration, nicht in Sicherungen)
            string localError = null; // Schreibfehler der beiden INI-Dateien: übrige Einstellungen trotzdem übernehmen, am Ende melden
            if (Updater.Auto != v.UpdateCheck || Updater.AutoInstall != v.UpdateAutoInstall)
            {
                Updater.Auto = v.UpdateCheck;
                if (Updater.SettingsError == null) Updater.AutoInstall = v.UpdateCheck && v.UpdateAutoInstall;
                localError = Updater.SettingsError;
                Log.Info("Automatisch prüfen: {0}, automatisch aktualisieren: {1}", Updater.Auto ? "an" : "aus", Updater.AutoInstall ? "an" : "aus");
                if (Updater.AutoInstall) TryAutoUpdate(); // schon eine neue Version bekannt: gleich versuchen
            }
            if (v.AutostartChanged) ToggleAutostart(!v.Autostart);
            // Zeilenhöhe der Hauptlisten: lokal (Fenster.ini), gilt gleich für die offenen Seiten
            if (v.RowUnits != BufferedListView.UserRowUnits)
            {
                string rowError = MainWindow.SaveRowUnits(v.RowUnits);
                if (rowError == null)
                {
                    BufferedListView.SetUserRowUnits(v.RowUnits);
                    Log.Info("Zeilenhöhe: {0}", v.RowUnits);
                }
                else localError = localError ?? rowError;
            }
            if (languageChanged)
            {
                UpdateTrayText();
                // Fenster und Seiten in der neuen Sprache neu anlegen und die Seite „Allgemein“ wieder öffnen
                // (erst nach dem Speichern aller Seiten, das Fenster schließt sonst mitten in SaveAll)
                _sync.Post(_ =>
                {
                    if (_exiting) return;
                    if (_main != null && !_main.IsDisposed) { _main.ForceClose(); _main = null; }
                    _pageMonitors = null;
                    CreatePages();
                    OpenPage(_pageGeneral);
                }, null);
            }
            return localError == null ? null : L.T("Einstellung konnte nicht gespeichert werden:") + " " + localError;
        }

        private string SaveActions(ActionsForm f)
        {
            _configWatcher.EnableRaisingEvents = false;
            try
            {
                AppConfig.SetActions(_configPath, f.Result, f.RemoveHandlers);
                Log.Info("Aktionen gespeichert");
                ReloadConfig(true);
                // Prüfwert für Aktionen mit Adminrechten (nötig, wenn Monitor Dimmer so läuft bzw. startet oder die Aktionen
                // schon einmal bestätigt wurden); vorher die vollständige Liste zeigen und bestätigen lassen
                var changes = ActionSeal.Changes(_config, _configPath, _resourcesDir);
                string sealError = ActionSeal.Save(_config, _configPath, _resourcesDir, lines => ConfirmAdminActions(lines, changes));
                if (sealError != null)
                {
                    Log.Warn("Prüfwert der Aktionen: {0}", sealError);
                    ShowBalloon(L.F("Aktionen gespeichert, aber nicht für Adminrechte bestätigt: {0}\r\nAktionen wie „Dienst beenden“ laufen mit Adminrechten erst nach der Bestätigung.", L.Shown(sealError)), ToolTipIcon.Warning);
                }
                ActionSeal.SetConfig(_config, _configPath, _resourcesDir);
                return null;
            }
            catch (Exception ex)
            {
                Log.Error("Aktionen speichern: {0}", ex.Message);
                return L.T("Aktionen konnten nicht gespeichert werden:") + " " + ex.Message;
            }
            finally
            {
                _configWatcher.EnableRaisingEvents = true;
            }
        }

        private static void AddItem(ContextMenuStrip menu, string text, Action action)
        {
            var item = new ToolStripMenuItem(text);
            item.Click += (s, e) => action();
            menu.Items.Add(item);
        }

        private void OpenBackups()
        {
            ConfigBackup.Create(_configPath);
            string dir = ConfigBackup.Folder(_configPath);
            try { SafeFile.CreateFolder(dir); } catch { }
            OpenFile(dir, false);
        }

        private void OpenFile(string path, bool withNotepadFallback)
        {
            if (path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { UserStarter.OpenUrl(path); return; }
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception)
            {
                if (withNotepadFallback) Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe"), "\"" + path + "\""); // fester Pfad
            }
        }

        public void ShowBalloon(string text)
        {
            ShowBalloon(text, ToolTipIcon.Info);
        }

        public void ShowBalloon(string text, ToolTipIcon icon)
        {
            _balloonIsUpdate = false;
            _balloonOpensActions = false;
            try { _tray.ShowBalloonTip(3000, _config.ProductName, text, icon); }
            catch { }
        }

        private bool _balloonIsUpdate; // Klick auf den Hinweis startet das Update
        private bool _balloonOpensActions; // Klick auf den Hinweis öffnet die Aktionen

        /// <summary>Mit Adminrechten: Aktionen ohne gültigen Prüfwert werden übersprungen – Hinweis mit Klick auf „Aktionen“.</summary>
        private void WarnUnconfirmedActions()
        {
            Log.Warn("Aktionen mit Adminrechten sind nicht bestätigt (Prüfwert fehlt oder passt nicht) - sie werden übersprungen.");
            // nennen, was sich seit der letzten Bestätigung geändert hat (Teil-Prüfwerte, ab 2.102)
            var changes = ActionSeal.Changes(_config, _configPath, _resourcesDir);
            if (changes.Count > 0) Log.Warn("Seit der letzten Bestätigung geändert: {0}", string.Join("; ", changes));
            string text = L.T("Aktionen wie „Dienst beenden“ sind für Adminrechte nicht bestätigt und werden übersprungen.\r\nKlicken, um die Aktionen zu prüfen und zu speichern.");
            if (changes.Count > 0)
                text = L.F("Geändert: {0}", string.Join("; ", changes.Take(2).Select(c => L.Shown(c))) + (changes.Count > 2 ? " …" : "")) + "\r\n" + text;
            ShowBalloon(text, ToolTipIcon.Warning);
            _balloonOpensActions = true;
        }

        /// <summary>
        /// Rückfrage vor dem Bestätigen für Adminrechte: zeigt alle betroffenen Aktionen und alten Skripte vollständig,
        /// lange Listen in Teilen zu je 12 nacheinander (globale Vorgabe „Bestätigung über einen Prüfwert“, Punkt 2).
        /// Vorauswahl „Nein“. true = alle Teile bestätigt.
        /// </summary>
        private bool ConfirmAdminActions(List<string> lines, List<string> changes)
        {
            const int part = 12;
            int parts = Math.Max(1, (lines.Count + part - 1) / part);
            IWin32Window owner = _main != null && !_main.IsDisposed && _main.Visible ? _main : null;
            string head = L.T("Mit Administratorrechten laufen diese Aktionen nur, wenn Sie sie hier bestätigen:");
            if (changes != null && changes.Count > 0)
                head = L.F("Geändert: {0}", string.Join("; ", changes.Select(c => L.Shown(c)))) + "\r\n\r\n" + head;
            for (int i = 0; i < parts; i++)
            {
                var chunk = lines.Skip(i * part).Take(part).Select(l => "• " + l);
                string text = head + (parts > 1 ? " " + L.F("(Teil {0} von {1})", i + 1, parts) : "") + "\r\n\r\n" +
                              string.Join("\r\n", chunk) + "\r\n\r\n" + L.T("Diese Aktionen für Adminrechte bestätigen?");
                if (MessageBox.Show(owner, text, "Monitor Dimmer", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Autostart mit Adminrechten startet die EXE ohne Rückfrage erhöht: Liegt sie in einem Ordner, in den auch Programme
        /// ohne Adminrechte schreiben dürfen, könnte ein solches Programm sie austauschen. Dann warnen (nicht im Projektordner).
        /// </summary>
        private void CheckProtectedExe()
        {
            if (Demo.Active) return;
            string exe = Application.ExecutablePath;
            if (File.Exists(Path.Combine(Path.GetDirectoryName(exe), "Erstellen.bat"))) return;
            var ui = System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext();
            System.Threading.Tasks.Task.Factory.StartNew(() => Autostart.IsEnabled() && !ActionSeal.Protected(exe))
                .ContinueWith(t =>
                {
                    if (t.Exception != null || !t.Result || _exiting) return;
                    Log.Warn("Autostart mit Adminrechten, aber {0} liegt in einem ungeschützten Ordner.", exe);
                    ShowBalloon(L.T("Monitor Dimmer startet mit Adminrechten aus einem Ordner, in den auch andere Programme schreiben dürfen.\r\nBitte nach „Programme“ verschieben und den Autostart neu einrichten."), ToolTipIcon.Warning);
                }, ui);
        }

        // ================================================================== Update-Prüfung

        private UpdateStatus _updateError;   // letzte Prüfung von Hand ohne Ergebnis bzw. „Nur Vorabversionen“ (nur für das Info-Fenster)
        private Exception _installError;     // automatisches Aktualisieren gescheitert (Kurzmeldung, Originaltext für „Details“)

        private UpdateStatus UpdateStatusNow()
        {
            DateTime last = Updater.LastCheck;
            string when = last == DateTime.MinValue ? "" : L.F("Zuletzt geprüft {0}", L.Date(last.ToLocalTime()));
            if (_available != null)
            {
                var a = new UpdateStatus(UpdateKind.Available, L.F("Version {0} verfügbar", Ui.ShortVersion(_available.Version)), when);
                if (_available.Problem != null)
                {
                    // nicht signiert bzw. Signatur ungültig: Kurzmeldung mit „Details“, installiert wird nicht
                    a = new UpdateStatus(UpdateKind.Available, a.Title, _available.Problem) { More = _available.ProblemDetail ?? "" };
                }
                else if (_installError != null)
                {
                    // automatisches Aktualisieren gescheitert: Kurzmeldung mit „Details“ statt der letzten Prüfung
                    a = new UpdateStatus(UpdateKind.Available, a.Title, L.T("Update fehlgeschlagen.")) { More = _installError.Message };
                }
                return a;
            }
            if (_updateError != null) return _updateError;
            if (last == DateTime.MinValue) return new UpdateStatus(UpdateKind.Unknown, L.T("Noch nicht geprüft"), "");
            return new UpdateStatus(UpdateKind.Current, L.T("Aktuell"), when);
        }

        private System.Threading.Tasks.Task<UpdateStatus> CheckForUpdates(bool manual)
        {
            return CheckForUpdates(manual, false);
        }

        /// <summary>
        /// Neueste Version auf GitHub abfragen (im Hintergrund). Automatisch (manual = false) still; Fehler stehen dann
        /// nur im Protokoll. Beim Start (atStart) ohne 20-Stunden-Sperre, die Nachprüfung alle 6 Stunden mit Sperre.
        /// Das Ergebnis einer Prüfung von Hand zeigt nur das Info-Fenster.
        /// </summary>
        private System.Threading.Tasks.Task<UpdateStatus> CheckForUpdates(bool manual, bool atStart)
        {
            if (Demo.Active || _exiting || (!manual && (!Updater.Auto || (!atStart && (DateTime.UtcNow - Updater.LastCheck).TotalHours < 20))))
                return System.Threading.Tasks.Task.FromResult(UpdateStatusNow());
            var ui = System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext();
            return System.Threading.Tasks.Task.Factory.StartNew(() => Updater.GetLatest())
                .ContinueWith(t =>
                {
                    if (_exiting) return UpdateStatusNow();
                    if (t.Exception != null)
                    {
                        var ex = t.Exception.GetBaseException();
                        var st = UpdateStatus.FromError(ex);
                        if (st.Kind == UpdateKind.Failed)
                            Log.Info("Update-Prüfung{0} nicht möglich: {1}", manual ? "" : " (automatisch)",
                                (ex.Message + (st.More.Length > 0 && st.More != ex.Message ? " - " + st.More : "")).Replace("\r\n", " "));
                        if (manual || st.Kind != UpdateKind.Failed) _updateError = st; // „Nur Vorabversionen“ ist kein Fehler
                        if (manual) return st;
                        return UpdateStatusNow();
                    }
                    var release = t.Result;
                    _updateError = null;
                    Updater.LastCheck = DateTime.UtcNow;
                    if (Updater.IsNewer(release.Version))
                    {
                        if (_available == null || _available.Version != release.Version) _installError = null;
                        _available = release;
                        RefreshUpdateBar();
                        Log.Info("Neue Version {0} auf GitHub verfügbar (installiert: {1}).", release.Version, AppInfo.Version);
                        if (!manual && Updater.AutoInstall && TryAutoUpdate())
                        {
                            // wird gleich installiert (bzw. wartet, bis nichts zu tun ist) – kein Hinweis nötig
                        }
                        else if (release.Version != _notifiedVersion && !manual)
                        {
                            // Hinweis im Infobereich einmal je Version und Programmstart
                            _notifiedVersion = release.Version;
                            bool canInstall = Updater.CanInstall(release);
                            ShowBalloon(L.F("Neue Version {0} verfügbar – installiert ist {1}.", Ui.ShortVersion(release.Version), Ui.DisplayVersion) + "\r\n" +
                                (canInstall ? L.T("Klicken zum Aktualisieren.") : L.T("Download über die Release-Seite (Menü).")), ToolTipIcon.Info);
                            _balloonIsUpdate = canInstall;
                        }
                    }
                    else
                    {
                        _available = null;
                        _installError = null;
                        RefreshUpdateBar();
                        if (manual) Log.Info("Update-Prüfung: Version {0} ist aktuell.", AppInfo.Version);
                    }
                    return UpdateStatusNow();
                }, ui);
        }

        /// <summary>
        /// Monitor Dimmer ist beschäftigt: Update verschieben statt stören. Beschäftigt = Spiel läuft bzw. Monitore sind
        /// gedimmt, ungespeicherte Änderungen im Fenster, ein Dialog (z. B. Meldung, Bearbeiten, Info) oder das Tray-Menü offen.
        /// </summary>
        private bool BusyForUpdate()
        {
            if (_installing) return true;
            if (Work.Running > 0) return true; // Aktionen oder Skripte laufen noch
            if ((_current != null && !_current.IsUndimmed) || ScheduleDimmed) return true;
            if (_main != null && !_main.IsDisposed && _main.HasChanges) return true;
            if (_tray.ContextMenuStrip != null && _tray.ContextMenuStrip.Visible) return true;
            foreach (Form f in Application.OpenForms)
                if (f.Modal && f.Visible) return true;
            return false;
        }

        /// <summary>
        /// Automatisch aktualisieren: neue Version ohne Rückfrage installieren (nur mit ZIP, nicht im Projektordner).
        /// Ist Monitor Dimmer beschäftigt, alle 5 Minuten erneut versuchen. Rückgabe true = wird installiert bzw. wartet.
        /// </summary>
        private bool TryAutoUpdate()
        {
            _autoUpdateTimer.Stop();
            if (_exiting || Demo.Active || !Updater.Auto || !Updater.AutoInstall || _available == null || _installError != null) return false;
            if (!Updater.CanInstall(_available) || Updater.Busy) return false;
            if (BusyForUpdate())
            {
                Log.Info("Automatisch aktualisieren: Monitor Dimmer ist beschäftigt - neuer Versuch in 5 Minuten.");
                _autoUpdateTimer.Start();
                return true;
            }
            var release = _available;
            bool tray = _main == null || _main.IsDisposed || !_main.Visible; // Fenster zu: danach nur im Infobereich starten
            _installing = true;
            RefreshUpdateBar();
            Log.Info("Automatisch aktualisieren: lade Version {0} ...", release.Version);
            Work.CloseGate(); // ab jetzt keine neuen Aktionen
            var ui = System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext();
            System.Threading.Tasks.Task.Factory.StartNew(() => InstallWhenIdle(release, tray))
                .ContinueWith(t =>
                {
                    _installing = false;
                    if (t.Exception != null)
                    {
                        ReopenUpdateGate();
                        if (t.Exception.GetBaseException() is UpdatePostponedException)
                        {
                            Log.Info("Automatisch aktualisieren: Aktionen laufen noch - neuer Versuch in 5 Minuten.");
                            _autoUpdateTimer.Start();
                            RefreshUpdateBar();
                            return;
                        }
                        // ohne Meldung: Hinweisleiste bleibt, Kurzmeldung mit „Details“ im Info-Fenster
                        _installError = t.Exception.GetBaseException();
                        Updater.ErrorLog("Automatisch aktualisieren fehlgeschlagen: " + _installError.Message +
                            (_installError.Data.Contains("Detail") ? " - " + _installError.Data["Detail"] : ""));
                        RefreshUpdateBar();
                        return;
                    }
                    Log.Info("Update wird installiert - Monitor Dimmer startet gleich neu.");
                    ExitThread();
                }, ui);
            return true;
        }

        private void OpenReleasePage()
        {
            OpenFile(_available != null && !string.IsNullOrEmpty(_available.PageUrl) ? _available.PageUrl : Updater.ReleasesPage, false);
        }

        /// <summary>ZIP laden, Hilfsskript starten und beenden; das Skript ersetzt EXE und Liesmich und startet neu.</summary>
        private void InstallUpdate()
        {
            if (_available == null || _installing) return;
            var release = _available;
            if (Updater.Busy)
            {
                MessageBox.Show(Updater.Running, "Update", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Updater.QuietCleanup(); // unter der Sperre still aufräumen, was nichts verändert hat
            if (Updater.RepairPending)
            {
                // ein früheres Update wurde nicht abgeschlossen: erst die vorherige Version wiederherstellen
                bool hidden = _main == null || _main.IsDisposed || !_main.Visible;
                if (Updater.OfferRepair(_main != null && !_main.IsDisposed && _main.Visible ? _main : null, hidden))
                {
                    Log.Info("Vorherige Version wird wiederhergestellt - Monitor Dimmer startet gleich neu.");
                    ExitThread();
                }
                return;
            }
            if (!Updater.CanInstall(release))
            {
                // Projektordner, nicht signiert oder ohne passendes ZIP: nie ersetzen, Release-Seite anbieten
                string why = Updater.InstallBlocker() ?? (release.Problem != null ? L.F("Monitor Dimmer installiert dieses Update nicht: {0}", release.Problem) +
                    (string.IsNullOrEmpty(release.ProblemDetail) ? "" : "\r\n\r\n" + release.ProblemDetail) : Updater.NoZip);
                if (MessageBox.Show(why + "\r\n\r\n" + L.T("Release-Seite auf GitHub öffnen?"), "Update", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    OpenReleasePage();
                return;
            }
            if (MessageBox.Show(L.F("Monitor Dimmer wird beendet, auf Version {0} aktualisiert und neu gestartet. Einstellungen bleiben erhalten.\r\n\r\nJetzt aktualisieren?", Ui.ShortVersion(release.Version)),
                    "Update", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _installing = true;
            Work.CloseGate(); // ab der Bestätigung keine neuen Aktionen
            Log.Info("Lade Version {0} ...", release.Version);
            ShowBalloon(L.F("Lade Version {0} …", Ui.ShortVersion(release.Version)));
            var ui = System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext();
            bool tray = _main == null || _main.IsDisposed || !_main.Visible; // Fenster zu: danach nur im Infobereich starten
            System.Threading.Tasks.Task.Factory.StartNew(() => InstallWhenIdle(release, tray))
                .ContinueWith(t =>
                {
                    _installing = false;
                    if (t.Exception != null)
                    {
                        ReopenUpdateGate();
                        var err = t.Exception.GetBaseException();
                        Updater.ErrorLog("Update fehlgeschlagen: " + err.Message + (err.Data.Contains("Detail") ? " - " + err.Data["Detail"] : ""));
                        MessageBox.Show(err.Message, "Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    Log.Info("Update wird installiert - Monitor Dimmer startet gleich neu.");
                    ExitThread();
                }, ui);
        }

        /// <summary>
        /// Im Hintergrund: laufende Aktionen und Skripte höchstens 2 Minuten abwarten, erst dann laden und das Update-Skript
        /// starten (unmittelbar davor prüft Updater.BeforeStart noch einmal). Laufen sie dann noch: verschieben.
        /// </summary>
        private static void InstallWhenIdle(ReleaseInfo release, bool tray)
        {
            if (!Work.WaitIdle(120000)) throw new UpdatePostponedException(Updater.PostponedText);
            Updater.Install(release, tray);
        }

        /// <summary>Update gescheitert oder verschoben: Sperre öffnen und zurückgestellte Aktionen nachholen.</summary>
        private void ReopenUpdateGate()
        {
            Work.OpenGate();
            if (!_scriptsDeferred || _exiting) return;
            _scriptsDeferred = false;
            if (_current == null || _scriptProfile == _current) return;
            if (_enforced == null && _config.UndimScriptsOnGameExit && _current.IsUndimmed && GameRunning())
            {
                _gameExitTimer.Start(); // Spiel läuft noch: Skripte erst nach dem Beenden
                return;
            }
            Log.Info("Zurückgestellte Aktionen für \"{0}\" werden ausgeführt", _current.Name);
            RunScripts(_current);
            UpdateTrayText();
        }

        /// <summary>Autostart-Aufgabe nach dem Verschieben des Programmordners im Hintergrund auf die neue exe umstellen.</summary>
        private void CheckAutostartPath()
        {
            string exe = Application.ExecutablePath;
            var ui = System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext();
            System.Threading.Tasks.Task.Factory.StartNew(() => Autostart.FixTaskPath(exe))
                .ContinueWith(t =>
                {
                    if (t.Exception == null && t.Result != null) ShowBalloon(t.Result);
                }, ui);
        }

        // ================================================================== Beenden

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            // Beim Abmelden/Herunterfahren nur die Monitore zurücksetzen, keine Skripte starten.
            Log.Info("Windows wird abgemeldet/heruntergefahren");
            _exiting = true;
            if ((_current != null && !_current.IsUndimmed) || ScheduleDimmed)
            {
                string r = _monitors.ApplySync(_config.Undimmed, "Windows wird beendet", 3000);
                if (r != null) Log.Warn("Monitore beim Abmelden eventuell noch gedimmt: {0}", r);
            }
        }

        protected override void ExitThreadCore()
        {
            if (!_exiting)
            {
                _exiting = true;
                Log.Info("Programm wird beendet");
                _gameExitTimer.Stop();
                if ((_current != null && !_current.IsUndimmed) || ScheduleDimmed)
                {
                    _current = _config.Undimmed;
                    _applied = _current;
                    string r = _monitors.ApplySync(_config.Undimmed, "Programmende", 5000);
                    // hing der DDC-Thread noch an einem älteren Befehl, einmal nachfassen (der neue Auftrag kommt als Nächstes dran)
                    if (r != null) r = _monitors.ApplySync(_config.Undimmed, "Programmende, zweiter Versuch", 5000);
                    if (r != null) Log.Error("Monitore beim Beenden eventuell noch gedimmt: {0}", r);
                }
                if (_scriptProfile != null && !_scriptProfile.IsUndimmed)
                {
                    string name = _scriptProfile.Name;
                    // Merkdatei vorher: endet das Programm während des Wartens (z. B. Windows fährt herunter), holt der
                    // nächste Start das Zurücksetzen nach
                    if (!_resets.Begin(name, EventRunner.UnappliedKeys(_scriptProfile)))
                    {
                        // trotzdem zurücksetzen; der Hinweis kommt sofort, falls das Programm vorher endet
                        Log.Error("Zurücksetzen von \"{0}\" nicht vorgemerkt - endet das Programm vorher, wird es beim nächsten Start nicht sicher nachgeholt: {1}",
                            name, _resets.SaveError);
                        ShowBalloon(L.F("Das Zurücksetzen von „{0}“ konnte nicht vorgemerkt werden. Bitte den PC erst ausschalten, wenn es fertig ist.", name), ToolTipIcon.Warning);
                    }
                    bool finished = false;
                    // noch nicht begonnenes Anwenden entfällt samt Zurücksetzen; sonst wird jeder Schritt verfolgt
                    var queued = _events.Unapply(_scriptProfile, _resets.Tracker(name), () => finished = true);
                    if (queued == EventRunner.UnapplyResult.Cancelled) { _resets.DropOpen(name); finished = true; }
                    bool done = _events.Flush(3000);
                    if (!done)
                    {
                        Log.Warn("Aktionen zum Zurücksetzen von \"{0}\" laufen nach 3 s noch - bis zu 30 s weiter warten", name);
                        try { _tray.Visible = false; } catch { } // Programm ist für den Nutzer schon beendet
                        done = _events.Flush(27000);
                    }
                    bool complete = done && finished && ReportReset(name, false);
                    string unsaved = _resets.RetrySave();
                    if (!(done && finished))
                        Log.Error("Aktionen zum Zurücksetzen von \"{0}\" beim Beenden nicht fertig ({1} Aufträge offen) - {2}",
                            name, _events.Pending, unsaved == null ? "sie werden beim nächsten Start nachgeholt" : "Nachholen beim nächsten Start nicht gesichert");
                    if (unsaved != null)
                    {
                        string text = ResetNotSaved(name, complete, unsaved);
                        if (_quitByUser)
                        {
                            // Kurzmeldungen verschwinden mit dem Symbol, deshalb ein Fenster. Beim Update-Neustart nicht: Er wartet
                            // auf das Programmende, dort bleibt es beim Protokoll.
                            try { _tray.Visible = false; } catch { }
                            MessageBox.Show(text, "Monitor Dimmer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }
                    _scriptProfile = _config.Undimmed;
                }
            }
            Cleanup();
            base.ExitThreadCore();
        }

        /// <summary>
        /// Beim Start: Zurücksetzen vom letzten Beenden, das nicht nachweislich abgeschlossen ist, fortsetzen (siehe
        /// PendingResets): offene und fehlgeschlagene Schritte ausführen, noch laufende Prozesse beobachten, begonnene
        /// Schritte ohne Ergebnis nur wiederholen, wenn das sicher ist.
        /// </summary>
        private void ResumePendingReset()
        {
            foreach (var e in _resets.Snapshot())
            {
                string name = e.Profile;
                var profile = _config.Find(name);
                if (profile == null || profile.IsUndimmed)
                {
                    Log.Warn("Zurücksetzen vom letzten Beenden nicht nachholbar: Profil \"{0}\" gibt es nicht mehr", name);
                    _resets.Remove(name);
                    continue;
                }
                var run = new List<string>();
                foreach (var st in e.Steps)
                {
                    switch (st.State)
                    {
                        case PendingResets.State.Open:
                        case PendingResets.State.Failed:
                            run.Add(st.Key);
                            break;
                        case PendingResets.State.Running:
                            WatchResetProcess(name, st);
                            break;
                        default: // begonnen, Ende unbekannt
                            if (st.Pid > 0) WatchResetProcess(name, st); // Prozess war gestartet: nur beobachten
                            else if (EventRunner.Repeatable(st.Key)) run.Add(st.Key);
                            else
                            {
                                Log.Warn("Zurücksetzen von \"{0}\": Schritt begonnen, Ergebnis unbekannt - wird nicht wiederholt (doppelte Ausführung nicht sicher): {1}",
                                    name, st.Key.Replace('\t', ' '));
                                _resets.Done(name, st.Key);
                            }
                            break;
                    }
                }
                if (run.Count == 0) continue;
                Log.Warn("Zurücksetzen von \"{0}\" wird fortgesetzt: {1} Schritte (Versuch {2} von {3})",
                    name, run.Count, e.Attempts + 1, PendingResets.MaxAttempts);
                if (!_events.RunUnapplied(profile, run, _resets.Tracker(name), () => ReportReset(name, true))) return;
            }
        }

        /// <summary>
        /// Noch laufenden Prozess eines Rücksetzschritts beobachten und bei seinem Ende auswerten wie ein normal
        /// beendetes Skript: Mit Exitcode-Regel (SuccessExitCodes) zählt ein anderer Exitcode als Fehlschlag (Wiederholung
        /// beim nächsten Start); ohne Regel genügt das Ende. Ist der Exitcode nicht mehr ermittelbar (Prozess schon
        /// beendet, nicht eindeutig oder kein Zugriff), gilt der Abschluss bei einer Regel als unbekannt: Hinweis im
        /// Protokoll, keine automatische Wiederholung (eine doppelte Ausführung wäre nicht sicher).
        /// </summary>
        private void WatchResetProcess(string profile, PendingResets.StepState st)
        {
            string key = st.Key;
            int pid = st.Pid;
            bool known;
            var rule = EventRunner.SuccessCodesFor(_config.Find(profile), key, out known);
            Process p;
            var check = PendingResets.FindRunning(st, out p);
            if (check != PendingResets.ProcessCheck.Running)
            {
                ResetProcessEnded(profile, key, pid, rule, known, check == PendingResets.ProcessCheck.Ended, null);
                return;
            }
            Log.Info("Zurücksetzen von \"{0}\": Prozess {1} läuft noch - es wird auf sein Ende gewartet", profile, pid);
            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    using (p)
                    {
                        p.WaitForExit();
                        int? code = null;
                        try { code = p.ExitCode; }
                        catch (Exception ex) { Log.Warn("Exitcode von Prozess {0} nicht lesbar: {1}", pid, ex.Message); }
                        ResetProcessEnded(profile, key, pid, rule, known, true, code);
                    }
                }
                catch (Exception ex) { Log.Warn("Prozess {0} beobachten: {1}", pid, ex.Message); }
            }) { IsBackground = true, Name = "Zurücksetzen beobachten" };
            t.Start();
        }

        /// <summary>Ende eines beobachteten Rücksetzschritts verbuchen (siehe WatchResetProcess).</summary>
        private void ResetProcessEnded(string profile, string key, int pid, HashSet<int> rule, bool known, bool ended, int? code)
        {
            string what = key.Replace('\t', ' ');
            if (code.HasValue && known && rule != null && !rule.Contains(code.Value))
            {
                Log.Warn("Zurücksetzen von \"{0}\": Prozess {1} endete mit Exitcode {2} - laut SuccessExitCodes fehlgeschlagen, wird beim nächsten Start wiederholt: {3}",
                    profile, pid, code.Value, what);
                _resets.Fail(profile, key);
                WarnResetNotSaved(profile, false);
                return;
            }
            if (code.HasValue && known)
            {
                Log.Info("Zurücksetzen von \"{0}\": Prozess {1} beendet (Exitcode {2}) - Schritt abgeschlossen", profile, pid, code.Value);
                _resets.Done(profile, key);
                WarnResetNotSaved(profile, true);
                return;
            }
            if (ended && known && rule == null)
            {
                // ohne Regel zählt nur das Ende, und das ist sicher
                Log.Info("Zurücksetzen von \"{0}\": Prozess {1} ist beendet - Schritt abgeschlossen", profile, pid);
                _resets.Done(profile, key);
                WarnResetNotSaved(profile, true);
                return;
            }
            Log.Warn("Zurücksetzen von \"{0}\": Abschluss unbekannt ({1}) - wird nicht automatisch wiederholt, bitte von Hand prüfen: {2}",
                profile, !known ? "Schritt im Profil nicht mehr vorhanden" : ended ? "Exitcode nicht mehr ermittelbar" : "Prozess nicht eindeutig", what);
            _resets.Done(profile, key);
            _sync.Post(_ =>
            {
                if (!_exiting)
                    ShowBalloon(L.F("Ob das Zurücksetzen von „{0}“ geklappt hat, ist unbekannt. Details im Protokoll.", profile), ToolTipIcon.Warning);
            }, null);
        }

        /// <summary>Merkdatei nicht gespeichert: protokollieren und Text für die Anzeige liefern (complete = alles zurückgesetzt).</summary>
        private string ResetNotSaved(string name, bool complete, string reason)
        {
            Log.Error("Zurücksetzen von \"{0}\": Merkdatei nicht auf dem aktuellen Stand ({1}) - {2}", name, reason,
                complete ? "erledigte Schritte laufen beim nächsten Start eventuell noch einmal" : "Nachholen beim nächsten Start nicht gesichert");
            return (complete
                ? L.F("Das Zurücksetzen von „{0}“ ist erledigt, konnte aber nicht vermerkt werden. Beim nächsten Start laufen Schritte eventuell noch einmal.", name)
                : L.F("Das Zurücksetzen von „{0}“ ist nicht abgeschlossen und konnte nicht vorgemerkt werden. Es wird beim nächsten Start nicht sicher nachgeholt, bitte von Hand prüfen.", name)) +
                "\r\n\r\n" + _configPath + ".zuruecksetzen\r\n" + reason;
        }

        /// <summary>Im Betrieb (Nachholen beim Start, beobachtete Prozesse): Merkdatei nicht gespeichert = Kurzmeldung.</summary>
        private void WarnResetNotSaved(string name, bool complete)
        {
            string reason = _resets.RetrySave();
            if (reason == null) return;
            string text = ResetNotSaved(name, complete, reason);
            _sync.Post(_ => { if (!_exiting) ShowBalloon(text, ToolTipIcon.Warning); }, null);
        }

        /// <summary>Ergebnis eines Rücksetzauftrags auswerten (Merkdatei, Protokoll, Hinweis, Beobachtung); true = alles erledigt.</summary>
        private bool ReportReset(string name, bool atStart)
        {
            var sum = _resets.Finish(name);
            if (atStart) WarnResetNotSaved(name, sum.Complete); // beim Beenden meldet ExitThreadCore
            if (sum.Complete)
            {
                Log.Info("Aktionen zum Zurücksetzen von \"{0}\" {1}", name, atStart ? "nachgeholt" : "beim Beenden erledigt");
                return true;
            }
            if (sum.Failed.Count > 0)
                Log.Warn("{0} Schritte beim Zurücksetzen von \"{1}\" fehlgeschlagen - {4} (Versuch {2} von {3})",
                    sum.Failed.Count, name, sum.Attempts + 1, PendingResets.MaxAttempts,
                    _resets.SaveError == null ? "werden beim nächsten Start wiederholt" : "Wiederholung beim nächsten Start nicht gesichert");
            if (sum.GaveUp.Count > 0)
            {
                Log.Error("Zurücksetzen von \"{0}\" nach {1} Versuchen aufgegeben, nicht geklappt: {2}",
                    name, sum.Attempts, string.Join("; ", sum.GaveUp.Select(k => k.Replace('\t', ' '))));
                if (atStart)
                    _sync.Post(_ =>
                    {
                        if (!_exiting)
                            ShowBalloon(L.F("Aktionen zum Zurücksetzen von „{0}“ sind mehrmals fehlgeschlagen. Details im Protokoll.", name), ToolTipIcon.Warning);
                    }, null);
            }
            foreach (var st in sum.Running)
            {
                Log.Warn("Zurücksetzen von \"{0}\": Prozess {1} läuft noch - Abschluss offen", name, st.Pid);
                if (atStart && !_exiting) WatchResetProcess(name, st); // beim Beenden prüft der nächste Start
            }
            return false;
        }

        /// <summary>Notfall-Zurücksetzen nach einem Absturz.</summary>
        public void EmergencyRestore()
        {
            try
            {
                if (_monitors != null && _config != null) _monitors.ApplySync(_config.Undimmed, "Notfall nach Fehler", 5000);
            }
            catch { }
        }

        private void Cleanup()
        {
            try { if (_main != null && !_main.IsDisposed) _main.ForceClose(); } catch { } // ohne Rückfrage (Programmende)
            SystemEvents.SessionEnding -= OnSessionEnding;
            try { _configWatcher.EnableRaisingEvents = false; _configWatcher.Dispose(); } catch { }
            _undimTimer.Stop();
            _reapplyTimer.Stop();
            _reloadTimer.Stop();
            _gameExitTimer.Stop();
            _scheduleTimer.Stop();
            _updateTimer.Stop();
            _autoUpdateTimer.Stop();
            ForgetGame();
            if (_watcher != null) _watcher.Dispose();
            if (_window != null) _window.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _events.Dispose();
            _monitors.Dispose();
            Log.Info("==== Ende ====");
        }
    }
}
