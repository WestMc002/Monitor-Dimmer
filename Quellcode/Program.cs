// Monitor Dimmer – Programmstart
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Monitor Dimmer")]
[assembly: System.Reflection.AssemblyProduct("Monitor Dimmer")]
// Version (Haupt.Neben.Jahr.MonatTag) erzeugt Erstellen.bat in VersionInfo.cs (AppInfo.Version)
[assembly: System.Reflection.AssemblyDescription("Monitor Dimmer")]
[assembly: System.Reflection.AssemblyCopyright("© 2026 Günther Schoder")]

namespace MonitorDimmer
{
    internal static class Program
    {
        private static TrayApp _app;
        private static string _baseDir;

        [STAThread]
        private static void Main(string[] args)
        {
            // Zeitlimit für alle Regex-Abgleiche ohne eigenes Limit (fremde Daten: Dateien, Skripte, Befehle, Journal,
            // Manifest). Muss vor der ersten Regex-Verwendung stehen. Zeitüberschreitung = nicht eindeutig prüfbar.
            AppDomain.CurrentDomain.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromMilliseconds(250));
            _baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

            // Screenshots mit Beispieldaten (hell und dunkel) für GitHub, z. B. aus der Erstellen.bat
            if (args.Length > 0 && string.Equals(args[0], "--screenshots", StringComparison.OrdinalIgnoreCase))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string outDir = args.Length > 1 ? args[1] : Path.Combine(_baseDir, "Screenshots");
                Environment.ExitCode = Demo.RunScreenshots(outDir) ? 0 : 1;
                return;
            }
            string configName = "Default";
            string badConfig = null;
            foreach (var a in args)
            {
                if (a.StartsWith("/config:", StringComparison.OrdinalIgnoreCase))
                {
                    // nur ein kurzer Name (Buchstaben, Ziffern, Leerzeichen, _ - .), kein Pfad: Konfiguration und
                    // Protokoll bleiben in ihren Ordnern
                    string name = a.Substring(8).Trim();
                    if (IsValidConfigName(name)) configName = name; else badConfig = name;
                }
                if (string.Equals(a, "--nach-update", StringComparison.OrdinalIgnoreCase)) TrayApp.AfterUpdate = true;
                // Versuchskennung hinter --nach-update (ab 2.81): Ergebnis genau dieses Versuchs lesen
                if (Updater.IsAttemptId(a)) TrayApp.AfterUpdateAttempt = a;
                if (string.Equals(a, "/tray", StringComparison.OrdinalIgnoreCase)) TrayApp.AfterUpdateTray = true; // nach dem Update nur im Infobereich
            }

            bool created;
            string mutexName = "Local\\MonitorDimmer_" + configName;
            Mutex mutex = UserMutex(mutexName, true, false, out created);
            try
            {
                if (!created && TrayApp.AfterUpdate)
                {
                    // Neustart nach dem Update: warten, bis die alte Version ihren Mutex freigegeben hat (höchstens
                    // 30 s; lässt er sich nicht öffnen, alle 200 ms erneut versuchen)
                    DateTime until = DateTime.UtcNow.AddSeconds(30);
                    while (!created && DateTime.UtcNow < until)
                    {
                        if (mutex != null)
                        {
                            try { created = mutex.WaitOne(200); }
                            catch (AbandonedMutexException) { created = true; }
                        }
                        else
                        {
                            Thread.Sleep(200);
                            mutex = UserMutex(mutexName, true, false, out created);
                        }
                    }
                }
                if (!created)
                {
                    MessageBox.Show(L.T("Der Monitor Dimmer läuft bereits (Symbol im Infobereich der Taskleiste)."),
                        "Monitor Dimmer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                var migrated = MigrateLayout(_baseDir);
                migrated.AddRange(AppData.MoveFromProgramFolder(_baseDir));
                Log.Init(InFolder(AppData.TraceLogs, configName + ".log"));
                foreach (var m in migrated) Log.Info(m);
                if (badConfig != null) Log.Warn("/config: ungültiger Name \"{0}\" - es gilt \"Default\"", badConfig);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => HandleCrash(e.Exception, false);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => HandleCrash(e.ExceptionObject as Exception, true);

                try
                {
                    _app = new TrayApp(_baseDir, AppData.Dir, configName);
                }
                catch (TrayApp.StartCancelledException)
                {
                    Log.Info("Start abgebrochen: Konfiguration nicht lesbar, „Beenden“ gewählt");
                    return;
                }
                catch (Exception ex)
                {
                    Log.Error("Start fehlgeschlagen: {0}", ex);
                    WriteCrashFile(ex);
                    MessageBox.Show(L.T("Der Monitor Dimmer konnte nicht starten:") + "\r\n\r\n" + ex.Message,
                        "Monitor Dimmer", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                Application.Run(_app);
            }
            finally
            {
                if (mutex != null) mutex.Dispose();
            }
        }

        /// <summary>
        /// Mutex mit Zugriffsrecht für das eigene Benutzerkonto: Läuft Monitor Dimmer mit Adminrechten (Autostart-Aufgabe),
        /// darf ein normaler Start ihn trotzdem öffnen, statt mit UnauthorizedAccessException abzustürzen (Vorbild
        /// Sync Pilot, Ipc.Mutex). Gehört er einem Prozess mit Adminrechten oder einer älteren Version ohne Freigabe,
        /// wird er nur zum Warten und Freigeben geöffnet (created = false); mustRelease = false: notfalls nur zum Warten.
        /// Geht auch das nicht, null.
        /// </summary>
        internal static Mutex UserMutex(string name, bool initiallyOwned, bool mustRelease, out bool created)
        {
            created = false;
            try
            {
                var security = new System.Security.AccessControl.MutexSecurity();
                var user = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                if (user != null)
                    security.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(user,
                        System.Security.AccessControl.MutexRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
                return new Mutex(initiallyOwned, name, out created, security);
            }
            catch (UnauthorizedAccessException)
            {
                created = false;
                try { return Mutex.OpenExisting(name, System.Security.AccessControl.MutexRights.Synchronize | System.Security.AccessControl.MutexRights.Modify); }
                catch (Exception) { }
                if (mustRelease) return null;
                try { return Mutex.OpenExisting(name, System.Security.AccessControl.MutexRights.Synchronize); }
                catch (Exception) { return null; }
            }
        }

        /// <summary>
        /// Zieht die Dateien aus der alten Ordnerstruktur (z. B. Configurations\MonitorDimmer) eine Ebene höher
        /// und entfernt die leeren Unterordner. Vorhandene Dateien am neuen Ort werden nie überschrieben.
        /// </summary>
        private static List<string> MigrateLayout(string baseDir)
        {
            var messages = new List<string>();
            foreach (var top in new[] { "Configurations", "Resources", "TraceLogs", "UnhandledExceptions" })
            {
                string oldDir = Path.Combine(baseDir, top, "MonitorDimmer");
                if (!Directory.Exists(oldDir)) continue;
                string newDir = Path.Combine(baseDir, top);
                int moved = 0, skipped = 0;
                foreach (var file in Directory.GetFiles(oldDir))
                {
                    string target = Path.Combine(newDir, Path.GetFileName(file));
                    try
                    {
                        if (File.Exists(target)) { skipped++; continue; }
                        DataFile.MoveOld(file, target);
                        moved++;
                    }
                    catch (Exception ex)
                    {
                        skipped++;
                        messages.Add("Umzug fehlgeschlagen: " + file + " (" + ex.Message + ")");
                    }
                }
                try
                {
                    if (Directory.GetFileSystemEntries(oldDir).Length == 0) Directory.Delete(oldDir);
                }
                catch { }
                messages.Add(string.Format("Ordnerstruktur: {0} Dateien von {1}\\MonitorDimmer nach {1} verschoben{2}",
                    moved, top, skipped > 0 ? ", " + skipped + " bleiben dort (Datei existiert schon am neuen Ort)" : ""));
            }
            return messages;
        }

        private static void HandleCrash(Exception ex, bool fatal)
        {
            Log.Error("Unerwarteter Fehler{0}: {1}", fatal ? " (Programm wird beendet)" : "", ex);
            WriteCrashFile(ex);
            if (fatal && _app != null) _app.EmergencyRestore();
        }

        private static void WriteCrashFile(Exception ex)
        {
            try
            {
                string dir = AppData.UnhandledExceptions;
                SafeFile.WriteText(Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".txt"),
                    ex == null ? "Unbekannter Fehler" : ex.ToString(), new System.Text.UTF8Encoding(false), check: true);
            }
            catch { }
        }

        /// <summary>Name für /config: Buchstaben, Ziffern, Leerzeichen, _ - . (höchstens 64 Zeichen, kein „..“, kein Pfad).</summary>
        internal static bool IsValidConfigName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 64 || name.Contains("..")) return false;
            try { return System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9 _.\-]*$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(250)); }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return false; }
        }

        /// <summary>Datei im Ordner: vollständigen Pfad bilden und prüfen, dass er wirklich in diesem Ordner liegt.</summary>
        internal static string InFolder(string folder, string file)
        {
            string dir = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            string full = Path.GetFullPath(Path.Combine(dir, file));
            if (!full.StartsWith(dir, StringComparison.OrdinalIgnoreCase) || full.IndexOf('\\', dir.Length) >= 0)
                throw new ArgumentException("Ungültiger Dateiname: " + file);
            return full;
        }
    }

    /// <summary>
    /// Ablage der Laufzeitdaten unter %LOCALAPPDATA%\Monitor Dimmer (wie Wake on LAN): Configurations (Konfiguration,
    /// Sicherungen, Update.ini, Fenster.ini, Beendete Programme - &lt;Konfiguration&gt;.txt), TraceLogs und UnhandledExceptions.
    /// Bis Version 2.59 lagen diese Ordner neben der EXE; sie werden beim ersten Start einmalig hierher verschoben.
    /// </summary>
    internal static class AppData
    {
        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Monitor Dimmer"); }
        }

        public static string Configurations { get { return Path.Combine(Dir, "Configurations"); } }
        public static string TraceLogs { get { return Path.Combine(Dir, "TraceLogs"); } }
        public static string UnhandledExceptions { get { return Path.Combine(Dir, "UnhandledExceptions"); } }

        /// <summary>
        /// Ordner Configurations, TraceLogs und UnhandledExceptions aus dem Programmordner hierher verschieben.
        /// Vorhandene Dateien am neuen Ort werden nie überschrieben; was nicht verschoben werden kann, bleibt liegen.
        /// </summary>
        public static List<string> MoveFromProgramFolder(string baseDir)
        {
            var messages = new List<string>();
            foreach (var top in new[] { "Configurations", "TraceLogs", "UnhandledExceptions" })
            {
                string oldDir = Path.Combine(baseDir, top);
                if (!Directory.Exists(oldDir)) continue;
                string newDir = Path.Combine(Dir, top);
                int moved = 0, skipped = 0;
                MoveTree(oldDir, newDir, ref moved, ref skipped, messages);
                messages.Add(string.Format("Datenordner: {0} Dateien von {1}\\{2} nach {3} verschoben{4}",
                    moved, baseDir, top, newDir, skipped > 0 ? ", " + skipped + " bleiben dort (Datei existiert schon am neuen Ort oder ist gesperrt)" : ""));
            }
            return messages;
        }

        private static void MoveTree(string from, string to, ref int moved, ref int skipped, List<string> messages)
        {
            try { SafeFile.CreateFolder(to); }
            catch (Exception ex) { messages.Add("Datenordner nicht anlegbar: " + to + " (" + ex.Message + ")"); return; }
            foreach (var file in Directory.GetFiles(from))
            {
                string target = Path.Combine(to, Path.GetFileName(file));
                try
                {
                    if (File.Exists(target)) { skipped++; continue; }
                    DataFile.MoveOld(file, target);
                    moved++;
                }
                catch (Exception ex)
                {
                    skipped++;
                    messages.Add("Umzug fehlgeschlagen: " + file + " (" + ex.Message + ")");
                }
            }
            foreach (var dir in Directory.GetDirectories(from))
                MoveTree(dir, Path.Combine(to, Path.GetFileName(dir)), ref moved, ref skipped, messages);
            try { if (Directory.GetFileSystemEntries(from).Length == 0) Directory.Delete(from); } catch { }
        }
    }

    /// <summary>Einfaches Fenster zur Anzeige von Text (Monitorinfo, Spieleliste).</summary>
    internal static class TextWindow
    {
        public static void Show(string title, string text)
        {
            var form = new Form
            {
                Text = "Monitor Dimmer - " + title,
                Width = 900,
                Height = 600,
                StartPosition = FormStartPosition.CenterScreen,
                ShowIcon = false
            };
            var box = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 10f),
                Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n")
            };
            form.Controls.Add(box);
            Theme.Apply(form);
            form.Shown += (s, e) => { box.SelectionStart = 0; box.SelectionLength = 0; form.Activate(); };
            form.Show();
        }
    }
}
