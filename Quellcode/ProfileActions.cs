// Monitor Dimmer – Profil-Aktionen (Programme, Dienste, Energiesparplan, Audiogerät, Aufgaben)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace MonitorDimmer
{
    /// <summary>Eine Aktion beim Aktivieren/Deaktivieren eines Profils (ersetzt die .bat-Skripte).</summary>
    internal sealed class ActionDef
    {
        public string Type = "";
        public string Value = "";
        public string Arguments = "";

        public ActionDef Clone()
        {
            return new ActionDef { Type = Type, Value = Value, Arguments = Arguments };
        }
    }

    /// <summary>Die verfügbaren Aktionsarten mit Namen und Symbol.</summary>
    internal static class ActionTypes
    {
        internal sealed class Info
        {
            public string Id;
            public string TitleId, ValueId, HintId;
            public char Glyph;
            public bool HasArguments;
            public bool NoValue;
            /// <summary>Name, Feldbezeichnung und Hinweis in der eingestellten Sprache; GermanTitle für das Protokoll.</summary>
            public string Title { get { return L.T(TitleId); } }
            public string GermanTitle { get { return (TitleId); } }
            public string ValueLabel { get { return ValueId == null ? "" : L.T(ValueId); } }
            public string Hint { get { return L.T(HintId); } }
            public override string ToString() { return Title; }
        }

        public static readonly Info[] All =
        {
            new Info { Id = "KillProcess", TitleId = "Programm beenden", ValueId = "Programm (exe)", HintId = "Beendet das Programm mit genau diesem Pfad in Ihrer Sitzung. Nur mit Namen (z. B. gsyncit.exe) alle gleichnamigen Programme Ihrer Sitzung.", Glyph = '\uE711' },
            new Info { Id = "StartProgram", TitleId = "Programm starten", ValueId = "Programm", HintId = "Startet das Programm, sofern es nicht schon läuft.", Glyph = '\uE768', HasArguments = true },
            new Info { Id = "StopService", TitleId = "Dienst beenden", ValueId = "Dienst", HintId = "Beendet den Windows-Dienst und wartet höchstens 60 Sekunden. Braucht Adminrechte.", Glyph = '\uE71A' },
            new Info { Id = "StartService", TitleId = "Dienst starten", ValueId = "Dienst", HintId = "Startet den Windows-Dienst. Braucht Adminrechte.", Glyph = '\uE768' },
            new Info { Id = "PowerPlan", TitleId = "Energiesparplan wählen", ValueId = "Energiesparplan", HintId = "Schaltet den Energiesparplan um (wie powercfg /setactive).", Glyph = '\uE83F' },
            new Info { Id = "AudioDevice", TitleId = "Audiogerät als Standard", ValueId = "Wiedergabegerät", HintId = "Macht das Gerät zum Standard-Wiedergabegerät (ohne NirCmd).", Glyph = '\uE767' },
            new Info { Id = "TaskRun", TitleId = "Aufgabe ausführen", ValueId = "Aufgabe", HintId = "Startet eine Aufgabe der Aufgabenplanung.", Glyph = '\uE768' },
            new Info { Id = "TaskEnable", TitleId = "Aufgabe aktivieren", ValueId = "Aufgabe", HintId = "Aktiviert eine Aufgabe der Aufgabenplanung.", Glyph = '\uE73E' },
            new Info { Id = "TaskDisable", TitleId = "Aufgabe deaktivieren", ValueId = "Aufgabe", HintId = "Deaktiviert eine Aufgabe der Aufgabenplanung.", Glyph = '\uE711' },
            new Info { Id = "Wait", TitleId = "Warten", ValueId = "Sekunden", HintId = "Wartet die angegebene Zeit (höchstens 60 Sekunden).", Glyph = '\uE916' },
            new Info { Id = "RestoreStopped", TitleId = "Beendete wieder starten", ValueId = null, HintId = "Startet die Programme und Dienste wieder, die „Beim Aktivieren“ dieses Profils beendet wurden - nur die, die vorher wirklich liefen, mit ihren ursprünglichen Startparametern.", Glyph = '\uE72C', NoValue = true },
            new Info { Id = "Command", TitleId = "Befehl ausführen", ValueId = "Befehl", HintId = "Führt eine Befehlszeile unsichtbar über cmd.exe aus (wartet höchstens 2 Minuten).", Glyph = '\uE756' },
        };

        public static Info Find(string id)
        {
            return All.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Lesbarer Text für die Liste, z. B. "Energiesparplan: Höchstleistung".</summary>
        public static string Describe(ActionDef a)
        {
            return Describe(a, false);
        }

        /// <summary>german: immer Deutsch (Protokoll), sonst in der eingestellten Sprache.</summary>
        private static string Describe(ActionDef a, bool german)
        {
            var info = Find(a.Type);
            string title = info != null ? (german ? info.GermanTitle : info.Title) : a.Type;
            string value = a.Value ?? "";
            if (a.Type == "PowerPlan") value = SystemLists.PowerPlanName(value);
            else if (a.Type == "Wait") value = value + " s";
            else if (a.Type == "StartProgram") value = Path.GetFileName(value) + (string.IsNullOrEmpty(a.Arguments) ? "" : " " + a.Arguments);
            else if (a.Type == "RestoreStopped") value = german ? "Programme und Dienste aus „Beim Aktivieren“" : L.T("Programme und Dienste aus „Beim Aktivieren“");
            return title + ":  " + value;
        }

        /// <summary>
        /// Für das Protokoll: ohne Argumente und ohne freien Befehlstext (können Kennwörter oder Tokens enthalten) –
        /// nur Aktionsart und Ziel.
        /// </summary>
        public static string DescribeForLog(ActionDef a)
        {
            var info = Find(a.Type);
            string title = info != null ? info.GermanTitle : a.Type;
            if (a.Type == "Command") return title;
            if (a.Type == "StartProgram") return title + ":  " + Path.GetFileName(a.Value ?? "") + (string.IsNullOrEmpty(a.Arguments) ? "" : " (mit Argumenten)");
            return Describe(a, true);
        }
    }

    /// <summary>Führt Aktionen aus. Wird im Hintergrund-Thread des EventRunner aufgerufen.</summary>
    internal static class ActionExecutor
    {
        /// <summary>
        /// Ist die Meldung von Execute ein Fehlschlag, bei dem eine Wiederholung helfen kann? Fehler beginnen mit
        /// „Fehler“, „Beendete wieder starten“ meldet Teilfehler als „… gestartet, n Fehler (…)“. Nicht als Fehlschlag
        /// zählen: „übersprungen: …“ (Schutzprüfung, eine Wiederholung ändert nichts), „nicht vorhanden“, „läuft bereits“
        /// „Start unklar …“ (Wartezeit abgelaufen, ein zweiter Start liefe doppelt) und der Exitcode eigener Befehle (keine feste Bedeutung).
        /// </summary>
        public static bool Failed(string result)
        {
            if (string.IsNullOrEmpty(result)) return false;
            return result.StartsWith("Fehler", StringComparison.Ordinal) || result.IndexOf(" Fehler (", StringComparison.Ordinal) >= 0;
        }

        /// <summary>Führt eine Aktion aus und liefert eine kurze Meldung (für Protokoll und Test).</summary>
        public static string Execute(ActionDef a)
        {
            return Execute(a, null);
        }

        /// <summary>profile: Name des Profils, für das sich "Beendete wieder starten" merkt, was beendet wurde.</summary>
        public static string Execute(ActionDef a, string profile)
        {
            return Execute(a, profile, false);
        }

        /// <summary>
        /// trusted: von Hand im Fenster ausgelöst („Jetzt testen“) – dann ohne Prüfwert. Beim Profilwechsel laufen Aktionen,
        /// die Adminrechte nutzen können, mit Administratorrechten nur mit gültigem Prüfwert (siehe ActionSeal).
        /// </summary>
        public static string Execute(ActionDef a, string profile, bool trusted)
        {
            string v = Environment.ExpandEnvironmentVariables((a.Value ?? "").Trim());
            // auch im Test („trusted“) gelten die Schutzprüfungen; dort entfällt nur der Prüfwert (Einzelbestätigung im Fenster)
            string blocked = ActionSeal.Blocked(a, !trusted);
            if (blocked != null) return L.De("übersprungen: {0}", blocked);
            try
            {
                switch (a.Type)
                {
                    case "KillProcess": return KillProcess(v, profile);
                    case "StartProgram": return StartProgram(v, Environment.ExpandEnvironmentVariables(a.Arguments ?? ""));
                    case "StopService": return StopService(v, profile);
                    case "RestoreStopped": return RestoreStopped(profile);
                    case "StartService": return StartService(v);
                    case "PowerPlan": return PowerPlan(v);
                    case "AudioDevice": return AudioSwitcher.SetDefaultWaiting(v, 60);
                    case "TaskRun": return SchTasks("/Run /TN \"" + v + "\"", "gestartet");
                    case "TaskEnable": return SchTasks("/Change /TN \"" + v + "\" /ENABLE", "aktiviert");
                    case "TaskDisable": return SchTasks("/Change /TN \"" + v + "\" /DISABLE", "deaktiviert");
                    case "Wait":
                        int s;
                        if (!int.TryParse(v, out s)) s = 1;
                        s = Math.Max(0, Math.Min(60, s));
                        Thread.Sleep(s * 1000);
                        return L.De("{0} s gewartet", s);
                    case "Command": return Command(v);
                    default: return L.De("unbekannte Aktion \"{0}\"", a.Type);
                }
            }
            catch (Exception ex)
            {
                return L.De("Fehler: {0}", ex.Message);
            }
        }

        /// <summary>
        /// Wie die Batch: erst normal beenden (Fenster schließen), nach 5 s hart beenden. Beendet werden nur eindeutig
        /// bestimmte Prozesse (ProcessTargets): gleicher Pfad (bzw. Name, wenn nur ein Name eingetragen ist), eigene
        /// Sitzung, eigenes Benutzerkonto. Jeder Prozess bleibt über ein offenes Handle gebunden, damit seine Prozess-ID
        /// bis zum Beenden nicht an ein anderes Programm vergeben werden kann.
        /// </summary>
        private static string KillProcess(string v, string profile)
        {
            var targets = ProcessTargets.Find(v);
            try
            {
                if (targets.Count == 0) return "läuft nicht";
                // Nur ein Name eingetragen und Treffer aus verschiedenen Ordnern: nicht raten, welche Installation gemeint ist
                if (!ProcessTargets.IsFullPath(v))
                {
                    int paths = targets.Select(t => t.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                    if (paths > 1)
                        return L.De("übersprungen: {0}", L.De("{0} Programme mit diesem Namen aus verschiedenen Ordnern - bitte in der Aktion den vollen Pfad auswählen", paths));
                }
                // „Beendete wieder starten“ merkt sich genau diese Prozesse (Pfad und Startparameter)
                if (profile != null) StoppedRegistry.RememberProgram(profile, targets);
                foreach (var t in targets) ProcessTargets.CloseWindows(t);
                for (int i = 0; i < 10; i++)
                {
                    if (targets.All(t => t.HasExited)) return "beendet";
                    Thread.Sleep(500);
                }
                string error = null;
                foreach (var t in targets.Where(x => !x.HasExited))
                {
                    string e = ProcessTargets.Terminate(t);
                    if (e != null) error = e;
                }
                if (targets.All(t => t.HasExited)) return "reagierte nicht - hart beendet";
                return error != null ? L.De("Fehler: läuft noch ({0})", error) : "Fehler: läuft noch";
            }
            finally
            {
                foreach (var t in targets) t.Dispose();
            }
        }

        internal static string StartProgram(string path, string args)
        {
            path = path.Trim('"');
            // Pfad unmittelbar vor dem Start prüfen (globale Vorgabe „Programmstarts“): nur eine lokale .exe, kein
            // Netzwerkpfad und keine Verknüpfung (Reparse Point) im Pfad – deren Ziel kann sich unbemerkt ändern
            string why = CheckStartPath(path);
            if (why != null) return L.De("übersprungen: {0}", why);
            if (ProcessTargets.IsRunning(path)) return "läuft bereits";
            // Der Monitor Dimmer läuft mit Adminrechten - Programme aber normal (wie aus dem Startmenü) starten. Mit
            // Adminrechten nie erhöht starten: Pfad und Argumente kommen aus Dateien, die jedes Programm ändern kann.
            var outcome = UserStarter.Start(path, args, Path.GetDirectoryName(path));
            if (outcome == UserStarter.StartOutcome.Started) return "gestartet";
            // nur die Wartezeit ist abgelaufen: kein Fehler, sonst würde der Schritt wiederholt und das Programm liefe doppelt
            if (outcome == UserStarter.StartOutcome.Unclear) return "Start unklar - Windows hat noch nicht geantwortet";
            if (outcome != null) return "Fehler: Start ohne Adminrechte nicht möglich";
            // die EXE direkt starten; die Shell nur, wenn Windows Adminrechte verlangt (ERROR_ELEVATION_REQUIRED, 740)
            try
            {
                using (Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path) })) { }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode != 740) throw;
                using (Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) })) { }
            }
            return "gestartet";
        }

        /// <summary>null = Start erlaubt, sonst der Grund (nur .exe, lokal, ohne Reparse Point im Pfad).</summary>
        internal static string CheckStartPath(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) return "kein vollständiger Pfad";
                if (!string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)) return "nur .exe-Dateien werden gestartet";
                if (ActionSeal.IsNetworkPath(path)) return "Programme auf Netzwerkpfaden werden nicht gestartet";
                // erst ohne Zugriff auf das Ziel prüfen, ob eine Verknüpfung im Pfad liegt (Ordner, die ins Netz umleiten)
                bool missing;
                if (!ActionSeal.SafeToTouch(path, out missing)) return "im Pfad liegt eine Verknüpfung (Reparse Point), z. B. OneDrive";
                if (missing || !File.Exists(path)) return "Datei nicht gefunden";
                var fi = new FileInfo(path);
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) return "die Datei ist eine Verknüpfung (Reparse Point)";
                for (var d = fi.Directory; d != null; d = d.Parent)
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return L.De("im Pfad liegt eine Verknüpfung (Reparse Point): {0}", d.FullName);
                return null;
            }
            catch (Exception ex) { return L.De("Pfad nicht prüfbar ({0})", ex.Message); }
        }

        /// <summary>Startet die Dienste und Programme wieder, die "Beim Aktivieren" dieses Profils beendet wurden.</summary>
        private static string RestoreStopped(string profile)
        {
            if (profile == null) return "kein Profil";
            var list = StoppedRegistry.Take(profile);
            if (list.Count == 0) return "nichts zu starten";
            int ok = 0, failed = 0;
            var errors = new List<string>();
            foreach (var e in list.Where(x => x.Kind == "S"))
            {
                // mit Adminrechten nur Dienste, die eine bestätigte Aktion „Dienst beenden“ dieses Profils nennt
                // auch im Test: die Liste stammt aus einer Datei, die jedes Programm ändern kann
                if (!ActionSeal.ServiceAllowed(profile, e.Path))
                {
                    Log.Warn("  Dienst {0} -> übersprungen: steht in keiner bestätigten Aktion \"Dienst beenden\"", e.Path);
                    failed++;
                    errors.Add(e.Path);
                    continue;
                }
                string r = StartService(e.Path);
                Log.Info("  Dienst {0} -> {1}", e.Path, r);
                if (r.StartsWith("Fehler")) { failed++; errors.Add(e.Path); } else ok++;
            }
            foreach (var e in list.Where(x => x.Kind == "P"))
            {
                string r;
                try { r = StartProgram(e.Path, e.Args); }
                catch (Exception ex) { r = L.De("Fehler: {0}", ex.Message); }
                // Startparameter nicht ins Protokoll (können Zugangsdaten enthalten)
                Log.Info("  Programm {0}{1} -> {2}", e.Path, string.IsNullOrEmpty(e.Args) ? "" : " (mit Startparametern)", r);
                if (r.StartsWith("Fehler")) { failed++; errors.Add(Path.GetFileName(e.Path)); } else ok++;
            }
            return failed > 0 ? L.De("{0} gestartet, {1} Fehler ({2})", ok, failed, string.Join(", ", errors)) : L.De("{0} gestartet", ok);
        }

        private static string StopService(string name, string profile)
        {
            if (!ServiceExists(name)) return "nicht vorhanden - übersprungen";
            using (var sc = new ServiceController(name))
            {
                if (sc.Status == ServiceControllerStatus.Stopped) return "war schon beendet";
                if (profile != null) StoppedRegistry.RememberService(profile, name);
                if (sc.Status != ServiceControllerStatus.StopPending) sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
                return "beendet";
            }
        }

        internal static string StartService(string name)
        {
            if (!ServiceExists(name)) return "nicht vorhanden - übersprungen";
            using (var sc = new ServiceController(name))
            {
                if (sc.Status == ServiceControllerStatus.Running) return "läuft bereits";
                if (sc.Status != ServiceControllerStatus.StartPending) sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                return "gestartet";
            }
        }

        private static bool ServiceExists(string name)
        {
            try
            {
                using (var sc = new ServiceController(name)) { var st = sc.Status; return true; }
            }
            catch (InvalidOperationException) { return false; }
        }

        /// <summary>Kurznamen wie bei powercfg: SCHEME_MIN = Höchstleistung, SCHEME_MAX = Energiesparmodus, SCHEME_BALANCED = Ausbalanciert.</summary>
        internal static string PlanAlias(string v)
        {
            switch ((v ?? "").Trim().ToUpperInvariant())
            {
                case "SCHEME_MIN": return "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
                case "SCHEME_MAX": return "a1841308-3541-4fab-bc81-f71556f20b4a";
                case "SCHEME_BALANCED": return "381b4222-f694-41f0-9685-ff5bb260df2e";
                default: return v;
            }
        }

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);

        private static string PowerPlan(string v)
        {
            v = PlanAlias(v);
            Guid g;
            if (!Guid.TryParse(v, out g)) return "Fehler: keine gültige GUID";
            uint r = PowerSetActiveScheme(IntPtr.Zero, ref g);
            return r == 0 ? L.De("aktiv: {0}", SystemLists.PowerPlanName(v)) : L.De("Fehler {0}", r);
        }

        private static string SchTasks(string args, string ok)
        {
            int code = RunHidden(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args, 15000);
            return code == 0 ? ok : L.De("Fehler (Exitcode {0})", code);
        }

        private static string Command(string cmd)
        {
            int pid = 0;
            long started = 0;
            int code = RunHidden(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c " + cmd, 120000, ActionSeal.CommandDir, // /d: ohne AutoRun aus der Registry
                p =>
                {
                    pid = p.Id;
                    started = StartTicks(p);
                    var h = ProcessStarted;
                    if (h != null) h(pid, started);
                });
            if (code != int.MinValue) return L.De("beendet (Exitcode {0})", code);
            TimedOutPid = pid; // Abschluss offen: EventRunner merkt sich den Prozess statt den Schritt als erledigt zu werten
            TimedOutStart = started;
            return "läuft nach 2 Minuten noch";
        }

        /// <summary>Für EventRunner: meldet den gestarteten Prozess eines Befehls (Kennung und Startzeit).</summary>
        [ThreadStatic] internal static Action<int, long> ProcessStarted;
        /// <summary>Für EventRunner: Befehl lief nach der Wartezeit noch (0 = nein); vor jeder Aktion zurücksetzen.</summary>
        [ThreadStatic] internal static int TimedOutPid;
        [ThreadStatic] internal static long TimedOutStart;

        /// <summary>Startzeit eines Prozesses (UTC-Ticks) zum Wiedererkennen; 0 = nicht lesbar.</summary>
        internal static long StartTicks(Process p)
        {
            try { return p.StartTime.ToUniversalTime().Ticks; }
            catch { return 0; }
        }

        /// <summary>Startet unsichtbar und wartet; int.MinValue = Zeit abgelaufen.</summary>
        internal static int RunHidden(string exe, string args, int timeoutMs)
        {
            return RunHidden(exe, args, timeoutMs, null);
        }

        /// <summary>workDir: fester Arbeitsordner (null = aktueller Ordner).</summary>
        internal static int RunHidden(string exe, string args, int timeoutMs, string workDir)
        {
            return RunHidden(exe, args, timeoutMs, workDir, null);
        }

        /// <summary>started: wird direkt nach dem Start mit dem Prozess aufgerufen.</summary>
        internal static int RunHidden(string exe, string args, int timeoutMs, string workDir, Action<Process> started)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = workDir ?? "",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                if (started != null)
                {
                    try { started(p); }
                    catch (Exception ex) { Log.Warn("Prozessstart melden: {0}", ex.Message); }
                }
                p.OutputDataReceived += (s, e) => { };
                p.ErrorDataReceived += (s, e) => { };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs)) return int.MinValue;
                return p.ExitCode;
            }
        }
    }

    /// <summary>Auswahllisten für das Bearbeiten-Fenster.</summary>
    internal static class SystemLists
    {
        internal sealed class Item
        {
            public string Value, Text;
            public override string ToString() { return Text; }
        }

        [DllImport("powrprof.dll")]
        private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr subGroup, uint accessFlags, uint index, byte[] buffer, ref uint size);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr subGroup, IntPtr setting, byte[] buffer, ref uint size);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr mem);

        private static Dictionary<string, string> _planNames;

        public static List<Item> PowerPlans()
        {
            var list = new List<Item>();
            try
            {
                for (uint i = 0; ; i++)
                {
                    var buf = new byte[16];
                    uint size = 16;
                    if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16 /* ACCESS_SCHEME */, i, buf, ref size) != 0) break;
                    var g = new Guid(buf);
                    list.Add(new Item { Value = g.ToString(), Text = ReadPlanName(g) });
                }
            }
            catch { }
            _planNames = list.ToDictionary(x => x.Value, x => x.Text, StringComparer.OrdinalIgnoreCase);
            return list;
        }

        private static string ReadPlanName(Guid g)
        {
            uint size = 0;
            PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, null, ref size);
            if (size == 0) return g.ToString();
            var buf = new byte[size];
            if (PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, buf, ref size) != 0) return g.ToString();
            return Encoding.Unicode.GetString(buf).TrimEnd('\0');
        }

        /// <summary>Name eines Energiesparplans (oder die GUID, wenn unbekannt).</summary>
        public static string PowerPlanName(string guid)
        {
            if (_planNames == null) PowerPlans();
            string n;
            return _planNames != null && guid != null && _planNames.TryGetValue(guid.Trim(), out n) ? n : guid;
        }

        /// <summary>Laufende Programme der eigenen Sitzung mit vollständigem Pfad (eindeutig beim Beenden).</summary>
        public static List<Item> Processes()
        {
            var paths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in ProcessTargets.All())
            {
                paths.Add(t.Path);
                t.Dispose();
            }
            return paths.OrderBy(x => Path.GetFileName(x), StringComparer.OrdinalIgnoreCase).ThenBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Select(x => new Item { Value = x, Text = x }).ToList();
        }

        public static List<Item> Services()
        {
            var list = new List<Item>();
            try
            {
                foreach (var s in ServiceController.GetServices().OrderBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase))
                {
                    list.Add(new Item { Value = s.ServiceName, Text = s.ServiceName + "  -  " + s.DisplayName });
                    s.Dispose();
                }
            }
            catch { }
            return list;
        }

        /// <summary>Aufgaben im obersten Ordner der Aufgabenplanung (eigene Aufgaben, ohne \Microsoft\...).</summary>
        public static List<Item> Tasks()
        {
            var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Query /FO CSV /NH")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.GetEncoding(850)
                };
                using (var p = Process.Start(psi))
                {
                    string all = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(10000);
                    foreach (var line in all.Split('\n'))
                    {
                        var m = Regex.Match(line, "^\"\\\\([^\"\\\\]+)\"");
                        if (m.Success) names.Add(m.Groups[1].Value);
                    }
                }
            }
            catch { }
            return names.Select(n => new Item { Value = n, Text = n }).ToList();
        }

        public static List<Item> AudioDevices()
        {
            return AudioSwitcher.List().Select(n => new Item { Value = n, Text = n }).ToList();
        }
    }

    /// <summary>Standard-Wiedergabegerät setzen (Core Audio + IPolicyConfig, wie das Sound-Fenster von Windows).</summary>
    internal static class AudioSwitcher
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            public Guid Fmt;
            public int Pid;
            public PropertyKey(string g, int pid) { Fmt = new Guid(g); Pid = pid; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariant
        {
            public ushort Vt;
            public ushort R1, R2, R3;
            public IntPtr P;
            public IntPtr P2;
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
            [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
            [PreserveSig] int ResetDeviceFormat(IntPtr a);
            [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
            [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
            [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
            [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
            [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
            [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
            [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
            [PreserveSig] int SetEndpointVisibility(IntPtr a, int b);
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorCom { }

        [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
        private class PolicyConfigCom { }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant pv);

        private static readonly PropertyKey KeyFriendlyName = new PropertyKey("a45c254e-df1c-4efd-8020-67d146a850e0", 14); // "Headset (Logitech ...)"
        private static readonly PropertyKey KeyDeviceDesc = new PropertyKey("a45c254e-df1c-4efd-8020-67d146a850e0", 2);    // "Headset" bzw. eigener Name
        private static readonly PropertyKey KeyInterfaceName = new PropertyKey("026e516e-b814-414b-83cd-856d6fef4822", 2); // "Logitech PRO X 2 LIGHTSPEED"

        private sealed class Device
        {
            public string Id, FriendlyName, Desc, Interface;
        }

        private static List<Device> Devices()
        {
            var list = new List<Device>();
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            IMMDeviceCollection col;
            if (en.EnumAudioEndpoints(0 /* eRender */, 1 /* ACTIVE */, out col) != 0) return list;
            int count;
            col.GetCount(out count);
            for (int i = 0; i < count; i++)
            {
                IMMDevice dev;
                if (col.Item(i, out dev) != 0) continue;
                var d = new Device();
                dev.GetId(out d.Id);
                IPropertyStore store;
                if (dev.OpenPropertyStore(0, out store) == 0)
                {
                    d.FriendlyName = ReadString(store, KeyFriendlyName);
                    d.Desc = ReadString(store, KeyDeviceDesc);
                    d.Interface = ReadString(store, KeyInterfaceName);
                }
                list.Add(d);
            }
            return list;
        }

        private static string ReadString(IPropertyStore store, PropertyKey key)
        {
            PropVariant pv;
            if (store.GetValue(ref key, out pv) != 0) return null;
            try { return pv.Vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(pv.P) : null; }
            finally { PropVariantClear(ref pv); }
        }

        /// <summary>Namen der aktiven Wiedergabegeräte (wie im Sound-Fenster).</summary>
        /// <summary>Ist das Gerät gerade vorhanden (gleiche Namenssuche wie beim Umschalten)?</summary>
        public static bool Exists(string name)
        {
            try
            {
                return Devices().Any(d => Eq(d.FriendlyName, name) || Eq(d.Desc, name) || Eq(d.Interface, name)
                    || Has(d.FriendlyName, name) || Has(d.Interface, name));
            }
            catch { return true; }
        }

        public static List<string> List()
        {
            try { return Devices().Select(d => d.FriendlyName ?? d.Desc ?? d.Id).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList(); }
            catch { return new List<string>(); }
        }

        /// <summary>Wartet höchstens maxSeconds, bis das Gerät da ist (z. B. VR-Headset wird gerade eingeschaltet).</summary>
        public static string SetDefaultWaiting(string name, int maxSeconds)
        {
            var sw = Stopwatch.StartNew();
            string r = SetDefault(name);
            while (r.StartsWith("Fehler: Gerät") && sw.Elapsed.TotalSeconds < maxSeconds)
            {
                Thread.Sleep(2000);
                r = SetDefault(name);
            }
            if (sw.Elapsed.TotalSeconds >= 2 && !r.StartsWith("Fehler")) r = L.De("{0} (nach {1} s)", r, (int)sw.Elapsed.TotalSeconds);
            return r;
        }

        /// <summary>Gerät per Name suchen (voller Name, Gerätename oder Schnittstellenname wie bei NirCmd) und als Standard setzen.</summary>
        public static string SetDefault(string name)
        {
            var devices = Devices();
            Func<Device, bool> exact = d => Eq(d.FriendlyName, name) || Eq(d.Desc, name) || Eq(d.Interface, name);
            var dev = devices.FirstOrDefault(exact)
                ?? devices.FirstOrDefault(d => Has(d.FriendlyName, name) || Has(d.Interface, name));
            if (dev == null) return L.De("Fehler: Gerät \"{0}\" nicht gefunden (nicht angeschlossen?)", name);
            var pc = (IPolicyConfig)new PolicyConfigCom();
            int r1 = pc.SetDefaultEndpoint(dev.Id, 0); // Konsole
            int r2 = pc.SetDefaultEndpoint(dev.Id, 1); // Multimedia
            return r1 == 0 && r2 == 0 ? L.De("Standard: {0}", dev.FriendlyName ?? name) : L.De("Fehler {0}", "0x" + (r1 != 0 ? r1 : r2).ToString("X8"));
        }

        private static bool Eq(string a, string b) { return a != null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase); }
        private static bool Has(string a, string b) { return a != null && a.IndexOf(b.Trim(), StringComparison.OrdinalIgnoreCase) >= 0; }
    }

    /// <summary>Übersetzt die alten .bat-Skripte in Aktionen.</summary>
    internal static class ScriptImporter
    {
        /// <summary>Zeitlimit für Regex-Abgleiche auf den alten Skripten (fremde Daten).</summary>
        private static readonly TimeSpan RxLimit = TimeSpan.FromMilliseconds(250);

        /// <summary>Höchstgröße eines alten Skripts für den Import (1 MiB).</summary>
        private const int ScriptLimit = 1024 * 1024;

        /// <summary>Liefert die Aktionen aus allen Skripten dieses Typs; unbekannte Zeilen werden "Befehl ausführen".</summary>
        public static List<ActionDef> Import(DimmingProfile p, string type, string resourcesFolder, List<string> notes)
        {
            var result = new List<ActionDef>();
            foreach (var h in p.Handlers.Where(x => string.Equals(x.Type, type, StringComparison.OrdinalIgnoreCase)))
            {
                string args = (h.Arguments ?? "").Replace("{ResourcesFolderPath}", resourcesFolder);
                Match m;
                // Zeitlimit (fremde Daten): Zeitüberschreitung = nicht eindeutig prüfbar, Skript nicht übernehmen
                try { m = Regex.Match(args, "\"([^\"]+\\.(bat|cmd))\"|(\\S+\\.(bat|cmd))", RegexOptions.IgnoreCase, RxLimit); }
                catch (RegexMatchTimeoutException) { notes.Add(L.T("Aufruf nicht übernommen (nicht eindeutig prüfbar)")); continue; }
                string bat = m.Success ? Environment.ExpandEnvironmentVariables(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[3].Value) : null;
                if (bat == null || !File.Exists(bat))
                {
                    // Kein Skript: Aufruf als Befehl übernehmen
                    result.Add(new ActionDef { Type = "Command", Value = "\"" + Environment.ExpandEnvironmentVariables(h.Executable) + "\" " + args });
                    continue;
                }
                var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int lineNo = 0;
                // einmal öffnen, Grenze (1 MiB) beim Lesen; größer = nicht übernehmen
                string[] batLines = SafeIo.ReadLines(bat, ScriptLimit, Encoding.GetEncoding(850));
                if (batLines == null)
                {
                    notes.Add(L.F("{0} nicht übernommen (größer als 1 MiB)", Path.GetFileName(bat)));
                    continue;
                }
                foreach (var raw in batLines)
                {
                    lineNo++;
                    string line = raw.Trim();
                    try
                    {
                        // SET "NAME=Wert" merken und %NAME% in den folgenden Zeilen ersetzen
                        var sv = Regex.Match(line, "^set\\s+\"?([A-Za-z0-9_]+)=([^\"]*)\"?$", RegexOptions.IgnoreCase, RxLimit);
                        if (sv.Success) { vars[sv.Groups[1].Value] = sv.Groups[2].Value; continue; }
                        foreach (var kv in vars) line = Regex.Replace(line, "%" + Regex.Escape(kv.Key) + "%", kv.Value.Replace("$", "$$"), RegexOptions.IgnoreCase, RxLimit);
                        foreach (var a in ParseLines(line).ToList()) result.Add(a);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        // nicht eindeutig prüfbar: Zeile nicht übernehmen (auch nicht als „Befehl ausführen“)
                        notes.Add(L.F("{0}, Zeile {1} nicht übernommen (nicht eindeutig prüfbar)", Path.GetFileName(bat), lineNo));
                    }
                }
                notes.Add(Path.GetFileName(bat));
            }
            return result;
        }

        /// <summary>Eine Zeile kann mehrere Aktionen ergeben (FOR %%D IN (a b c) DO CALL :DienstStoppen %%D).</summary>
        private static IEnumerable<ActionDef> ParseLines(string l)
        {
            var f = Regex.Match(l, "^for\\s+%%\\w\\s+in\\s+\\(([^)]*)\\)\\s+do\\s+call\\s+:(\\w+)", RegexOptions.IgnoreCase, RxLimit);
            if (f.Success)
            {
                string sub = f.Groups[2].Value.ToLowerInvariant();
                string type = sub.Contains("dienst") && sub.Contains("stopp") ? "StopService"
                    : sub.Contains("dienst") && sub.Contains("start") ? "StartService"
                    : sub.Contains("beenden") || sub.Contains("kill") ? "KillProcess" : null;
                if (type != null)
                {
                    foreach (var item in f.Groups[1].Value.Split(new[] { ' ', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                        yield return new ActionDef { Type = type, Value = item.Trim('"') };
                    yield break;
                }
            }
            var a = ParseLine(l);
            if (a != null && (a.Value ?? "").IndexOf('%') < 0) yield return a;
        }

        private static ActionDef ParseLine(string l)
        {
            if (l.Length == 0) return null;
            string low = l.ToLowerInvariant();
            Match m;

            // Unterprogramm-Aufrufe der Batch: CALL :Beenden x.exe "Name"
            m = Regex.Match(l, "^call\\s+:(\\w+)\\s+\"?([^\"\\s]+)\"?", RegexOptions.IgnoreCase, RxLimit);
            if (m.Success)
            {
                string sub = m.Groups[1].Value.ToLowerInvariant();
                if (sub.Contains("dienst") && sub.Contains("stopp")) return new ActionDef { Type = "StopService", Value = m.Groups[2].Value };
                if (sub.Contains("dienst") && sub.Contains("start")) return new ActionDef { Type = "StartService", Value = m.Groups[2].Value };
                if (sub.Contains("beenden") || sub.Contains("kill")) return new ActionDef { Type = "KillProcess", Value = m.Groups[2].Value };
                return null;
            }
            if (low.StartsWith("call ")) return null;

            // NirCmd direkt aufgerufen: "...\nircmd.exe" setdefaultsounddevice "Gerät"
            m = Regex.Match(l, "nircmd\\.exe\"?\\s+setdefaultsounddevice\\s+\"?([^\"]+?)\"?(\\s+\\d)?\\s*$", RegexOptions.IgnoreCase, RxLimit);
            if (m.Success && !low.StartsWith("start ")) return new ActionDef { Type = "AudioDevice", Value = m.Groups[1].Value.Trim() };

            // Prozess-Schleife: for /f ... tasklist /FI "IMAGENAME eq x.exe"
            m = Regex.Match(l, "IMAGENAME\\s+eq\\s+([^\"']+?)\\s*[\"']", RegexOptions.IgnoreCase, RxLimit);
            if (m.Success) return new ActionDef { Type = "KillProcess", Value = m.Groups[1].Value.Trim() };
            m = Regex.Match(l, "^taskkill\\b.*?/IM\\s+\"?([^\"\\s]+)", RegexOptions.IgnoreCase, RxLimit);
            if (m.Success) return new ActionDef { Type = "KillProcess", Value = m.Groups[1].Value };

            string[] ignore = { "@echo", "echo", "rem", "::", "mode ", "set ", "goto", ":", "ping", "sc query", "if ", ")", "taskkill", "for ", "timeout", "cls", "exit", "pause", "setlocal", "endlocal", "color", "title", "net session", "chcp" };
            if (ignore.Any(x => low.StartsWith(x))) return null;

            m = Regex.Match(l, "^powercfg(\\.exe)?\\s+/setactive\\s+([0-9a-f-]{36}|scheme_\\w+)", RegexOptions.IgnoreCase, RxLimit);
            if (m.Success) return new ActionDef { Type = "PowerPlan", Value = ActionExecutor.PlanAlias(m.Groups[2].Value).ToLowerInvariant() };

            m = Regex.Match(l, "^schtasks(\\.exe)?\\s+/run\\s+/tn\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase, RxLimit);
            if (m.Success) return new ActionDef { Type = "TaskRun", Value = m.Groups[2].Value };
            m = Regex.Match(l, "^schtasks(\\.exe)?\\s+/change\\s+/tn\\s+\"([^\"]+)\"\\s+/(enable|disable)", RegexOptions.IgnoreCase, RxLimit);
            if (m.Success) return new ActionDef { Type = m.Groups[3].Value.ToLowerInvariant() == "enable" ? "TaskEnable" : "TaskDisable", Value = m.Groups[2].Value };

            m = Regex.Match(l, "^net\\s+(stop|start)\\s+\"?([^\">]+?)\"?\\s*(/y)?\\s*(>.*)?$", RegexOptions.IgnoreCase, RxLimit);
            if (m.Success) return new ActionDef { Type = m.Groups[1].Value.ToLowerInvariant() == "stop" ? "StopService" : "StartService", Value = m.Groups[2].Value.Trim() };

            m = Regex.Match(l, "^start\\s+\"[^\"]*\"\\s+\"([^\"]+)\"\\s*(.*)$", RegexOptions.IgnoreCase, RxLimit);
            if (m.Success)
            {
                string exe = m.Groups[1].Value, rest = m.Groups[2].Value.Trim();
                var sd = Regex.Match(rest, "^setdefaultsounddevice\\s+\"?([^\"]+?)\"?(\\s+\\d)?$", RegexOptions.IgnoreCase, RxLimit);
                if (Path.GetFileName(exe).Equals("nircmd.exe", StringComparison.OrdinalIgnoreCase) && sd.Success)
                    return new ActionDef { Type = "AudioDevice", Value = sd.Groups[1].Value.Trim() };
                return new ActionDef { Type = "StartProgram", Value = exe, Arguments = rest };
            }
            return new ActionDef { Type = "Command", Value = l };
        }
    }

    /// <summary>
    /// Merkt sich je Profil, welche Programme (Pfad + Startparameter) und Dienste beim Aktivieren beendet wurden.
    /// Wird in Configurations\Beendete Programme.txt gespeichert, damit es auch einen Neustart des Monitor Dimmers übersteht.
    /// </summary>
    internal static class StoppedRegistry
    {
        internal sealed class Entry
        {
            public string Profile, Kind, Path, Args;
            /// <summary>Wann gemerkt (UTC). Einträge älter als MaxAge werden verworfen (Startparameter nicht unbegrenzt aufheben).</summary>
            public DateTime Saved = DateTime.UtcNow;
        }

        /// <summary>So lange bleiben gemerkte Programme (samt Startparametern) höchstens in der Datei.</summary>
        private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

        /// <summary>Größer gilt die Datei als beschädigt (sie enthält nur wenige Zeilen).</summary>
        private const int MaxFileSize = 1024 * 1024;

        private static readonly object Sync = new object();
        private static string _config = "Default";

        /// <summary>
        /// Eine Datei je Konfiguration („Beendete Programme - &lt;Konfiguration&gt;.txt“): parallel laufende Instanzen mit
        /// verschiedenen Konfigurationen kommen sich so nicht in die Quere. Lesen, Ändern und Speichern laufen zusätzlich
        /// unter einer prozessübergreifenden Sperre (gleiche Konfiguration in zwei Sitzungen desselben Benutzers) und
        /// ohne Zwischenspeicher im Prozess; geschrieben wird atomar (Hilfsdatei, dann ersetzen).
        /// </summary>
        public static void Init(string configName)
        {
            lock (Sync) _config = configName;
        }

        private static string FilePath
        {
            get { return Program.InFolder(AppData.Configurations, "Beendete Programme - " + _config + ".txt"); }
        }

        /// <summary>Gemeinsame Datei bis 2.75 (alle Konfigurationen).</summary>
        private static string OldFilePath
        {
            get { return System.IO.Path.Combine(AppData.Configurations, "Beendete Programme.txt"); }
        }

        private static string MutexName(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToUpperInvariant()));
                return "Global\\MonitorDimmer-Beendete-" + BitConverter.ToString(hash, 0, 12).Replace("-", "");
            }
        }

        /// <summary>Liest die Liste, lässt sie ändern (true = geändert) und speichert sie – alles unter der Sperre.</summary>
        private static void Update(Func<List<Entry>, bool> change)
        {
            lock (Sync)
            {
                string path;
                try { path = FilePath; }
                catch (Exception ex) { Log.Warn("Beendete Programme: {0}", ex.Message); return; }
                Mutex mutex = null;
                bool owned = false;
                try
                {
                    bool createdNew;
                    mutex = Program.UserMutex(MutexName(path), false, true, out createdNew);
                    if (mutex == null) { Log.Warn("Beendete Programme: Sperre nicht zugänglich, nichts geändert"); return; }
                    try { owned = mutex.WaitOne(10000); }
                    catch (AbandonedMutexException) { owned = true; }
                    if (!owned) { Log.Warn("Beendete Programme: Datei gerade gesperrt, nichts geändert"); return; }
                    Migrate(path);
                    bool dirty;
                    var list = Load(path, out dirty);
                    if (DataFile.Problem(path) != null) return; // vorhandene Einträge nicht überschreiben
                    if (change(list) || dirty) Save(path, list);
                }
                catch (Exception ex) { Log.Warn("Beendete Programme: {0}", ex.Message); }
                finally
                {
                    if (owned) try { mutex.ReleaseMutex(); } catch { }
                    if (mutex != null) mutex.Dispose();
                }
            }
        }

        /// <summary>
        /// Übergang von der gemeinsamen Datei bis 2.75: Die Konfiguration „Default“ übernimmt sie (die Einträge nennen nur
        /// Profilnamen). Ist sie älter als MaxAge, wird sie von jeder Instanz gelöscht.
        /// </summary>
        private static void Migrate(string path)
        {
            try
            {
                string old = OldFilePath;
                if (!File.Exists(old)) return;
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(old) > MaxAge) { SafeFile.DeleteFile(old); return; }
                if (_config == "Default" && !File.Exists(path)) DataFile.MoveOld(old, path);
            }
            catch (Exception ex) { Log.Warn("Beendete Programme: alte Datei nicht übernommen: {0}", ex.Message); }
        }

        private static List<Entry> Load(string path, out bool dirty)
        {
            dirty = false;
            var list = new List<Entry>();
            string[] lines = DataFile.ReadLines(path, MaxFileSize); // nicht lesbar oder zu groß: gesperrt und gemeldet
            if (lines == null) return list;
            foreach (var line in lines)
            {
                var f = line.Split('\t');
                if (f.Length < 3) { dirty = true; continue; }
                DateTime saved;
                // ohne Zeitpunkt (ältere Versionen): ab jetzt zählen
                if (f.Length < 5 || !DateTime.TryParse(f[4], System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out saved)) { saved = DateTime.UtcNow; dirty = true; }
                if (DateTime.UtcNow - saved.ToUniversalTime() > MaxAge)
                {
                    Log.Info("Beendete Programme: alter Eintrag verworfen ({0})", Clean(f[2]));
                    dirty = true;
                    continue;
                }
                if (f.Length > 3 && f[3].Length > 0 && !f[3].StartsWith("dpapi:")) dirty = true; // Klartext älterer Versionen verschlüsseln
                list.Add(new Entry { Profile = f[0], Kind = f[1], Path = f[2], Args = f.Length > 3 ? Unprotect(f[3]) : "", Saved = saved.ToUniversalTime() });
            }
            return list;
        }

        private static void Save(string path, List<Entry> list)
        {
            if (list.Count == 0) { if (File.Exists(path)) SafeFile.DeleteFile(path); return; }
            // Startparameter nur verschlüsselt (DPAPI, nur dieses Benutzerkonto): sie können Zugangsdaten enthalten
            string text = string.Join("\r\n", list.Select(e => Clean(e.Profile) + "\t" + Clean(e.Kind) + "\t" + Clean(e.Path) + "\t" +
                Protect(e.Args ?? "") + "\t" + e.Saved.ToString("o", System.Globalization.CultureInfo.InvariantCulture))) + "\r\n";
            var bytes = new UTF8Encoding(false).GetBytes(text);
            SafeFile.WriteBytes(path, bytes, check: true);
        }

        /// <summary>Tabulatoren und Zeilenumbrüche trennen Felder und Einträge – in Werten durch Leerzeichen ersetzen.</summary>
        private static string Clean(string v)
        {
            return (v ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Monitor Dimmer - Beendete Programme");

        private static string Protect(string args)
        {
            if (string.IsNullOrEmpty(args)) return "";
            try
            {
                return "dpapi:" + Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(args), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
            }
            catch { return ""; } // lieber ohne Startparameter als im Klartext
        }

        private static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            if (!stored.StartsWith("dpapi:")) return stored; // ältere Versionen (Klartext): wird beim nächsten Speichern verschlüsselt
            try
            {
                return Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(
                    Convert.FromBase64String(stored.Substring(6)), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
            }
            catch { return ""; }
        }

        /// <summary>
        /// Alte Einträge (älter als 7 Tage) entfernen und Klartext älterer Versionen verschlüsseln – unabhängig davon, ob die
        /// Liste gerade gebraucht wird (beim Start und regelmäßig im Betrieb).
        /// </summary>
        public static void Cleanup()
        {
            Update(list => false); // Load verwirft alte Einträge und meldet „geändert“
        }

        private static void Add(Entry e)
        {
            Update(list =>
            {
                if (list.Any(x => x.Profile == e.Profile && x.Kind == e.Kind && string.Equals(x.Path, e.Path, StringComparison.OrdinalIgnoreCase))) return false;
                list.Add(e);
                return true;
            });
        }

        public static void RememberService(string profile, string name)
        {
            Add(new Entry { Profile = profile, Kind = "S", Path = name, Args = "" });
        }

        /// <summary>
        /// Merkt sich Pfad und Startparameter genau der Prozesse, die gleich beendet werden – nur die Hauptprozesse (ohne
        /// Unterprozesse wie bei Firefox/Discord). Die Prozess-IDs sind über die offenen Handles gebunden.
        /// </summary>
        public static void RememberProgram(string profile, List<TargetProcess> targets)
        {
            try
            {
                var ids = new HashSet<int>(targets.Select(t => t.Id));
                var parents = new Dictionary<int, int>();
                var commandLines = new Dictionary<int, string>();
                string where = string.Join(" OR ", ids.Select(i => "ProcessId = " + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                using (var searcher = new System.Management.ManagementObjectSearcher("SELECT ProcessId, ParentProcessId, CommandLine FROM Win32_Process WHERE " + where))
                using (var results = searcher.Get())
                {
                    foreach (System.Management.ManagementObject o in results)
                    {
                        int id = Convert.ToInt32(o["ProcessId"]);
                        parents[id] = Convert.ToInt32(o["ParentProcessId"]);
                        commandLines[id] = o["CommandLine"] as string;
                        o.Dispose();
                    }
                }
                foreach (var t in targets)
                {
                    int parent;
                    if (parents.TryGetValue(t.Id, out parent) && ids.Contains(parent)) continue; // Unterprozess
                    // Store-Apps (WindowsApps) startet Windows selbst wieder, direkt starten geht nicht
                    if (t.Path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    string cmd;
                    commandLines.TryGetValue(t.Id, out cmd);
                    Add(new Entry { Profile = profile, Kind = "P", Path = t.Path, Args = ArgsOf(cmd, t.Path) });
                }
            }
            catch (Exception ex) { Log.Warn("Startparameter von {0} nicht lesbar: {1}", targets.Count > 0 ? System.IO.Path.GetFileName(targets[0].Path) : "?", ex.Message); }
        }

        /// <summary>Kommandozeile ohne den Programmpfad am Anfang.</summary>
        private static string ArgsOf(string cmd, string path)
        {
            if (string.IsNullOrEmpty(cmd)) return "";
            cmd = cmd.Trim();
            if (cmd.StartsWith("\""))
            {
                int end = cmd.IndexOf('"', 1);
                return end < 0 ? "" : cmd.Substring(end + 1).Trim();
            }
            if (cmd.StartsWith(path, StringComparison.OrdinalIgnoreCase)) return cmd.Substring(path.Length).Trim();
            int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe < 0 ? "" : cmd.Substring(exe + 4).Trim();
        }

        /// <summary>Holt die gemerkten Einträge des Profils (und löscht sie aus der Liste).</summary>
        public static List<Entry> Take(string profile)
        {
            var result = new List<Entry>();
            Update(list =>
            {
                result = list.Where(e => e.Profile == profile).ToList();
                return list.RemoveAll(e => e.Profile == profile) > 0;
            });
            return result;
        }
    }

    /// <summary>
    /// Startet Programme mit den Rechten des angemeldeten Benutzers (ohne Adminrechte), auch wenn der Monitor Dimmer erhöht
    /// läuft: Der Explorer der Windows-Oberfläche startet sie wie bei einem Doppelklick (IShellDispatch2.ShellExecute über
    /// das Desktop-Fenster, Vorbild Wake on LAN ab 1.84). Kein Kopieren und Verwenden fremder Token mehr (vorher
    /// DuplicateTokenEx/CreateProcessWithTokenW – dieses Muster lösten Virenscanner als Fehlalarm aus, globale Vorgabe vom
    /// 29.11.2026). Das Token der Oberfläche wird nur gelesen (TOKEN_QUERY): gestartet wird nur, wenn sie mit normalen
    /// Rechten und im eigenen Benutzerkonto läuft.
    /// </summary>
    internal static class UserStarter
    {
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);

        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);

        /// <summary>Ausgang eines Starts über die Windows-Oberfläche. Unclear: Nur die Wartezeit ist abgelaufen, das Ziel kann sich
        /// noch öffnen – kein Fehler und nie ein Grund, noch einmal zu starten.</summary>
        internal enum StartOutcome { Started, Unclear, Refused }

        /// <summary>Internetseite im Standardbrowser öffnen; mit Adminrechten wie OpenPath nur mit normalen Rechten.</summary>
        public static void OpenUrl(string url)
        {
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
            if (Autostart.IsElevated) { OpenElevated(url, "", url); return; }
            try { using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { } }
            catch (Exception ex) { Log.Warn("Seite konnte nicht geöffnet werden: {0}", ex.Message); }
        }

        /// <summary>
        /// Datei, Ordner oder Internetseite mit dem Standardprogramm öffnen. Läuft Monitor Dimmer mit Adminrechten, übernimmt das
        /// die Windows-Oberfläche: Editor, Explorer oder Browser bekommen nur deren normale Rechte. Geht dieser Weg nicht, wird
        /// nichts geöffnet und der Grund gemeldet (Regel vom 26.12.2026, ab 2.114, Vorlage WindowGrid 1.120, Updater.OpenNormal;
        /// in 2.113 ersatzweise explorer.exe mit Adminrechten). folder gibt der Aufrufer vor: Mit Adminrechten wird das Ziel nicht
        /// abgefragt. Eine Datei ohne Standardprogramm öffnet ohne Adminrechte der Editor.
        /// </summary>
        public static void OpenPath(string path, bool folder)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { OpenUrl(path); return; }
            if (Autostart.IsElevated)
            {
                // Ordner mit \ am Ende: sonst könnte Windows eine gleichnamige EXE daneben starten
                string file = path;
                if (folder && !file.EndsWith("\\", StringComparison.Ordinal)) file += "\\";
                OpenElevated(file, "", path);
                return;
            }
            try
            {
                try { using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { } }
                catch (Exception)
                {
                    if (folder) throw;
                    using (Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe"), "\"" + path + "\"")) { } // fester Pfad
                }
            }
            catch (Exception ex) { Log.Warn("Konnte nicht geöffnet werden: {0} - {1}", path, ex.Message); }
        }

        /// <summary>Datei im Explorer markiert zeigen; mit Adminrechten ebenfalls nur über die Windows-Oberfläche.</summary>
        public static void ShowInFolder(string path)
        {
            // fester Pfad, nie über den Suchpfad
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            string args = "/select,\"" + path + "\"";
            if (Autostart.IsElevated) { OpenElevated(explorer, args, path); return; }
            try { using (Process.Start(explorer, args)) { } }
            catch (Exception ex) { Log.Warn("Konnte nicht geöffnet werden: {0} - {1}", path, ex.Message); }
        }

        /// <summary>Mit Adminrechten: über die Windows-Oberfläche öffnen, sonst melden (target = Anzeige). Ohne Ersatzweg.</summary>
        private static void OpenElevated(string file, string args, string target)
        {
            string reason;
            switch (ShellStart(file, args, Environment.GetFolderPath(Environment.SpecialFolder.Windows), out reason))
            {
                case StartOutcome.Started: return;
                case StartOutcome.Unclear:
                    MessageBox.Show(L.F("Windows hat noch nicht geantwortet. Vielleicht öffnet sich Folgendes noch:\n{0}\n\nBitte kurz warten, bevor es erneut versucht wird.", target),
                        "Monitor Dimmer", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
                    return;
            }
            MessageBox.Show(L.F("Monitor Dimmer läuft mit Administratorrechten und hat Folgendes nicht geöffnet:\n{0}\n\nGrund: {1}\n\nBitte selbst öffnen oder Monitor Dimmer normal starten.", target, reason),
                "Monitor Dimmer", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
        }

        /// <summary>
        /// Programm mit den Rechten der Windows-Oberfläche starten. null = nicht zuständig (Monitor Dimmer läuft ohne Adminrechte,
        /// dann normal starten), sonst der Ausgang.
        /// </summary>
        public static StartOutcome? Start(string path, string args, string workDir)
        {
            if (!Autostart.IsElevated) return null;
            string reason;
            return ShellStart(path, args, workDir, out reason);
        }

        /// <summary>
        /// Über die Windows-Oberfläche starten, nur auf dem geprüften Weg: Der Explorer muss nachweislich mit normalen Rechten im
        /// eigenen Konto laufen. Ein Explorer mit Adminrechten zählt nur, wenn das System keine normalen Rechte kennt.
        /// reason = anzeigbarer Grund bei Refused.
        /// </summary>
        private static StartOutcome ShellStart(string file, string args, string dir, out string reason)
        {
            reason = null;
            ShellState shell = ReadShell();
            // Elevated gibt es nur bei nachgewiesen gleichem Konto
            if (shell != ShellState.Normal && !(shell == ShellState.Elevated && NoUnelevatedRights()))
            {
                bool otherUser = shell == ShellState.OtherUser;
                Log.Warn(otherUser
                    ? "Nicht geöffnet bzw. gestartet: die Windows-Oberfläche gehört einem anderen Benutzerkonto - {0}"
                    : "Nicht geöffnet bzw. gestartet: die Windows-Oberfläche läuft nicht nachweislich mit normalen Rechten - {0}", file);
                reason = otherUser
                    ? L.T("Monitor Dimmer läuft unter einem anderen Benutzerkonto als die Windows-Oberfläche.")
                    : L.T("Die Windows-Oberfläche läuft nicht nachweislich mit normalen Rechten.");
                return StartOutcome.Refused;
            }
            AllowSetForegroundWindow(-1); // das neue Fenster darf nach vorne
            Exception error = null;
            // Die Shell-Objekte brauchen einen STA-Thread; Aktionen laufen auch in Hintergrund-Threads
            var thread = new Thread(() =>
            {
                try { ShellExecuteAsDesktop(file, args ?? "", dir ?? ""); }
                catch (Exception ex) { error = ex; }
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(15000))
            {
                Log.Warn("Ausgang unklar, die Windows-Oberfläche hat noch nicht geantwortet (kein zweiter Versuch) - {0}", file);
                return StartOutcome.Unclear;
            }
            if (error != null)
            {
                reason = error.GetBaseException().Message;
                Log.Warn("Nicht geöffnet bzw. gestartet ({0}) - {1}", reason, file);
                return StartOutcome.Refused;
            }
            return StartOutcome.Started;
        }

        /// <summary>
        /// Gibt es auf diesem System nachweislich keine normalen Rechte für das eigene Konto (Benutzerkontensteuerung aus oder
        /// eingebautes Konto „Administrator“ ohne Filter, z. B. Windows Server)? Im Zweifel false. Aus WindowGrid 1.120.
        /// </summary>
        private static bool NoUnelevatedRights()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"))
                {
                    if (key == null) return false;
                    object lua = key.GetValue("EnableLUA");
                    if (!(lua is int)) return false;   // unklar
                    if ((int)lua == 0) return true;    // Benutzerkontensteuerung aus
                    using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    {
                        var sid = id.User;
                        // eingebautes Konto „Administrator“: Konto-SID (S-1-5-21-…) mit RID 500
                        if (sid == null || !sid.IsAccountSid() || !sid.Value.EndsWith("-500", StringComparison.Ordinal)) return false;
                        object filter = key.GetValue("FilterAdministratorToken");
                        return filter == null || (filter is int && (int)filter == 0); // Standard: kein Filter
                    }
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// Programm über den Explorer der Windows-Oberfläche starten (läuft dann mit dessen Rechten, also normal):
        /// ShellWindows → Desktop-Fenster → IShellBrowser → aktive Ansicht → Hintergrund-Objekt → Application
        /// (IShellDispatch2) → ShellExecute. Ohne „dynamic“ über InvokeMember (kein zusätzlicher Verweis nötig).
        /// Muss auf einem STA-Thread aufgerufen werden.
        /// </summary>
        private static void ShellExecuteAsDesktop(string file, string args, string dir)
        {
            object windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))); // ShellWindows
            try
            {
                object loc = 0x0000; // CSIDL_DESKTOP
                object root = null; // VT_EMPTY
                int hwnd;
                object desktop = ((IShellWindows)windows).FindWindowSW(ref loc, ref root, 8 /* SWC_DESKTOP */, out hwnd, 1 /* SWFO_NEEDDISPATCH */);
                if (desktop == null) throw new InvalidOperationException("Desktop der Windows-Oberfläche nicht gefunden.");
                Guid sidBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");   // SID_STopLevelBrowser
                Guid iidBrowser = typeof(IShellBrowser).GUID;
                object browserObj = ((IServiceProvider)desktop).QueryService(ref sidBrowser, ref iidBrowser);
                IShellView view;
                ((IShellBrowser)browserObj).QueryActiveShellView(out view);
                Guid iidDispatch = new Guid("00020400-0000-0000-C000-000000000046");
                object background;
                view.GetItemObject(0 /* SVGIO_BACKGROUND */, ref iidDispatch, out background);
                // IShellFolderViewDual.Application = IShellDispatch2
                object shell = background.GetType().InvokeMember("Application", System.Reflection.BindingFlags.GetProperty, null, background, null);
                if (shell == null) throw new InvalidOperationException("Shell-Objekt der Windows-Oberfläche nicht verfügbar.");
                shell.GetType().InvokeMember("ShellExecute", System.Reflection.BindingFlags.InvokeMethod, null, shell,
                    new object[] { file, args, dir, "open", 1 /* SW_SHOWNORMAL */ });
            }
            finally { Marshal.FinalReleaseComObject(windows); }
        }

        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        private interface IShellWindows
        {
            [DispId(0x60020008)]
            [return: MarshalAs(UnmanagedType.IDispatch)]
            object FindWindowSW(ref object pvarLoc, ref object pvarLocRoot, int swClass, out int phwnd, int swfwOptions);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            [return: MarshalAs(UnmanagedType.IUnknown)]
            object QueryService(ref Guid guidService, ref Guid riid);
        }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowser
        {
            void GetWindow(out IntPtr hwnd);                          // IOleWindow
            void ContextSensitiveHelp(bool enter);
            void InsertMenusSB(IntPtr a, IntPtr b);
            void SetMenuSB(IntPtr a, IntPtr b, IntPtr c);
            void RemoveMenusSB(IntPtr a);
            void SetStatusTextSB(IntPtr a);
            void EnableModelessSB(bool a);
            void TranslateAcceleratorSB(IntPtr a, short b);
            void BrowseObject(IntPtr a, uint b);
            void GetViewStateStream(uint a, out IntPtr b);
            void GetControlWindow(uint a, out IntPtr b);
            void SendControlMsg(uint a, uint b, IntPtr c, IntPtr d, out IntPtr e);
            void QueryActiveShellView(out IShellView view);
        }

        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellView
        {
            void GetWindow(out IntPtr hwnd);                          // IOleWindow
            void ContextSensitiveHelp(bool enter);
            void TranslateAccelerator(IntPtr a);
            void EnableModeless(bool a);
            void UIActivate(uint a);
            void Refresh();
            void CreateViewWindow(IntPtr a, IntPtr b, IntPtr c, IntPtr d, out IntPtr e);
            void DestroyViewWindow();
            void GetCurrentInfo(IntPtr a);
            void AddPropertySheetPages(uint a, IntPtr b, IntPtr c);
            void SaveViewState();
            void SelectItem(IntPtr a, uint b);
            void GetItemObject(uint uItem, ref Guid riid, [MarshalAs(UnmanagedType.IDispatch)] out object ppv);
        }

        private enum ShellState
        {
            /// <summary>Keine Oberfläche oder etwas nicht lesbar: nie öffnen.</summary>
            Unknown,
            /// <summary>Gehört zu einem anderen Benutzerkonto: nie öffnen, auch nicht auf Systemen ohne normale Rechte.</summary>
            OtherUser,
            /// <summary>Eigenes Konto, normale Rechte.</summary>
            Normal,
            /// <summary>Eigenes Konto, Administratorrechte.</summary>
            Elevated
        }

        /// <summary>
        /// Zu welchem Konto gehört die Windows-Oberfläche (Explorer), und mit welchen Rechten läuft sie? Zuerst das Konto, dann
        /// die Rechte: Normal und Elevated gibt es nur bei nachgewiesen gleichem Konto. Das Token wird nur gelesen
        /// (TOKEN_QUERY: Benutzer-SID und Erhöhung), nicht kopiert oder verwendet.
        /// </summary>
        private static ShellState ReadShell()
        {
            IntPtr proc = IntPtr.Zero, token = IntPtr.Zero, buffer = IntPtr.Zero;
            try
            {
                IntPtr shell = GetShellWindow();
                if (shell == IntPtr.Zero) return ShellState.Unknown;
                uint pid;
                GetWindowThreadProcessId(shell, out pid);
                if (pid == 0) return ShellState.Unknown;
                proc = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
                if (proc == IntPtr.Zero) return ShellState.Unknown;
                if (!OpenProcessToken(proc, 0x0008, out token)) { token = IntPtr.Zero; return ShellState.Unknown; } // TOKEN_QUERY

                // 1. Konto: Benutzer-SID der Oberfläche (TokenUser) mit dem eigenen Konto vergleichen
                int len;
                GetTokenInformation(token, 1, IntPtr.Zero, 0, out len);
                if (len <= 0 || len >= 4096) return ShellState.Unknown;
                buffer = Marshal.AllocHGlobal(len);
                if (!GetTokenInformation(token, 1, buffer, len, out len)) return ShellState.Unknown;
                System.Security.Principal.SecurityIdentifier shellSid = new System.Security.Principal.SecurityIdentifier(Marshal.ReadIntPtr(buffer));
                using (System.Security.Principal.WindowsIdentity me = System.Security.Principal.WindowsIdentity.GetCurrent())
                {
                    if (me.User == null) return ShellState.Unknown;
                    if (!shellSid.Equals(me.User)) return ShellState.OtherUser;
                }

                // 2. Rechte (TokenElevation)
                int elevated;
                if (!GetTokenInformation(token, 20, out elevated, 4, out len)) return ShellState.Unknown;
                return elevated == 0 ? ShellState.Normal : ShellState.Elevated;
            }
            catch { return ShellState.Unknown; }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                if (token != IntPtr.Zero) CloseHandle(token);
                if (proc != IntPtr.Zero) CloseHandle(proc);
            }
        }
    }

    /// <summary>Prüft Aktionen für die Anzeige: fehlt die exe, der Dienst, die Aufgabe ...?</summary>
    internal sealed class ActionChecker
    {
        /// <summary>0 = in Ordnung, 1 = Hinweis (gelb), 2 = Fehler (rot).</summary>
        internal sealed class Result
        {
            public int Level;
            public string Text;
        }

        private HashSet<string> _services, _tasks, _plans;

        private HashSet<string> Services
        {
            get
            {
                if (_services == null)
                    _services = new HashSet<string>(SystemLists.Services().Select(i => i.Value), StringComparer.OrdinalIgnoreCase);
                return _services;
            }
        }

        private HashSet<string> Tasks
        {
            get
            {
                if (_tasks == null)
                    _tasks = new HashSet<string>(SystemLists.Tasks().Select(i => i.Value), StringComparer.OrdinalIgnoreCase);
                return _tasks;
            }
        }

        private HashSet<string> Plans
        {
            get
            {
                if (_plans == null)
                    _plans = new HashSet<string>(SystemLists.PowerPlans().Select(i => i.Value), StringComparer.OrdinalIgnoreCase);
                return _plans;
            }
        }

        public Result Check(ActionDef a)
        {
            if (Demo.Active) return Ok(); // Beispieldaten für die Screenshots

            string v = Environment.ExpandEnvironmentVariables((a.Value ?? "").Trim()).Trim('"');
            try
            {
                switch (a.Type)
                {
                    case "StartProgram":
                        return File.Exists(v) ? Ok() : Err(2, L.T("Datei fehlt"));
                    case "StopService":
                    case "StartService":
                        return Services.Contains(v) ? Ok() : Err(1, L.T("Dienst nicht vorhanden - wird übersprungen"));
                    case "TaskRun":
                    case "TaskEnable":
                    case "TaskDisable":
                        if (Tasks.Count == 0) return Ok(); // Liste nicht lesbar - nicht als Fehler zeigen
                        return Tasks.Contains(v) ? Ok() : Err(2, L.T("Aufgabe nicht vorhanden"));
                    case "PowerPlan":
                        string g = ActionExecutor.PlanAlias(v);
                        if (Plans.Count == 0) return Ok();
                        return Plans.Contains(g) ? Ok() : Err(2, L.T("Energiesparplan nicht vorhanden"));
                    case "AudioDevice":
                        return AudioSwitcher.Exists(v) ? Ok() : Err(1, L.T("Gerät gerade nicht angeschlossen"));
                    case "KillProcess":
                        return v.Length > 0 ? Ok() : Err(2, L.T("kein Programm angegeben"));
                    default:
                        return ActionTypes.Find(a.Type) == null ? Err(2, L.T("unbekannte Aktion")) : Ok();
                }
            }
            catch { return Ok(); }
        }

        private static Result Ok() { return new Result { Level = 0, Text = "" }; }
        private static Result Err(int level, string text) { return new Result { Level = level, Text = text }; }
    }
}
