// Monitor Dimmer – Aktionen beim Wechsel des Profils nacheinander ausführen
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace MonitorDimmer
{
    /// <summary>Ergebnis eines Schritts: erledigt, fehlgeschlagen (Wiederholung sinnvoll) oder läuft noch (Abschluss offen).</summary>
    internal enum StepStatus { Ok, Failed, Running }

    internal sealed class StepResult
    {
        public StepStatus Status;
        public int Pid;          // bei Running: noch laufender Prozess
        public long StartTicks;  // seine Startzeit (UTC-Ticks), zum Wiedererkennen nach einem Neustart

        public static readonly StepResult Ok = new StepResult { Status = StepStatus.Ok };
        public static readonly StepResult Failed = new StepResult { Status = StepStatus.Failed };
        public static StepResult Running(int pid, long startTicks) { return new StepResult { Status = StepStatus.Running, Pid = pid, StartTicks = startTicks }; }
    }

    /// <summary>Verfolgt die Schritte eines Rücksetzauftrags (siehe PendingResets), damit nach einem Abbruch klar ist,
    /// welche Schritte fertig, fehlgeschlagen, noch offen oder noch laufend sind.</summary>
    internal interface IStepTracker
    {
        void Begin(string key);
        void Started(string key, int pid, long startTicks);
        void End(string key, StepResult result);
    }

    /// <summary>
    /// Führt die Aktionen und Ereignis-Skripte nacheinander aus, damit sich "Applied" und "Unapplied"
    /// nicht überschneiden (z. B. TeamViewer beenden und gleichzeitig wieder starten).
    /// Ab 2.109 mit begrenzter Warteschlange: Ein Profilwechsel fasst überholte Wechsel zusammen. Hat das Anwenden
    /// eines Profils noch nicht begonnen, wenn schon wieder gewechselt wird, entfallen sein Anwenden und sein
    /// Rücksetzen (es wurde nichts geändert). Rücksetz- und Aufräumaufträge für Profile, deren Anwenden schon
    /// begonnen hat, bleiben immer erhalten. So stehen höchstens wenige Aufträge an, auch bei sehr häufigen Wechseln,
    /// und es laufen keine Aktionen mehr für längst verlassene Profile.
    /// Jeder Schritt meldet sein Ergebnis (StepResult): Ein Skript oder Befehl, der nach der Wartezeit noch läuft, gilt
    /// nicht als erledigt, sondern als „läuft noch“ mit Prozesskennung; Rücksetzaufträge melden jeden Schritt an einen
    /// IStepTracker.
    /// </summary>
    internal sealed class EventRunner : IDisposable
    {
        private const int MaxWaitMs = 120000;
        /// <summary>Warnschwelle: Durch das Zusammenfassen stehen normalerweise höchstens drei Aufträge an.</summary>
        private const int WarnPending = 16;

        private enum JobKind { Applied, Unapplied, Other }

        private sealed class Step
        {
            public string Key;              // null: interner Schritt (Warten)
            public Func<StepResult> Run;
        }

        /// <summary>Alle Aktionen und Skripte eines Profils für ein Ereignis; beginnt als Ganzes.</summary>
        private sealed class Job
        {
            public JobKind Kind;
            public string Profile;
            public readonly List<Step> Steps = new List<Step>();
            public IStepTracker Tracker;    // nur Rücksetzaufträge mit Merkdatei
            public Action Done;             // nach dem letzten Schritt
        }

        private readonly LinkedList<Job> _pending = new LinkedList<Job>();
        private readonly object _lock = new object();
        private bool _completed, _warned, _running;
        private readonly Thread _thread;
        private readonly string _resourcesFolder;

        public EventRunner(string resourcesFolder)
        {
            _resourcesFolder = resourcesFolder;
            _thread = new Thread(Worker) { IsBackground = true, Name = "Ereignisse" };
            _thread.Start();
        }

        private void Worker()
        {
            while (true)
            {
                Job job;
                lock (_lock)
                {
                    while (_pending.Count == 0 && !_completed) Monitor.Wait(_lock);
                    if (_pending.Count == 0) return; // beendet und alles abgearbeitet
                    job = _pending.First.Value;
                    _pending.RemoveFirst(); // ab hier „begonnen“: wird nicht mehr zusammengefasst
                    _running = true;
                }
                try
                {
                    foreach (var step in job.Steps)
                    {
                        var tracker = step.Key != null ? job.Tracker : null;
                        string key = step.Key;
                        if (tracker != null) Safe(() => tracker.Begin(key));
                        ActionExecutor.ProcessStarted = tracker == null ? null : (Action<int, long>)((pid, ticks) => Safe(() => tracker.Started(key, pid, ticks)));
                        StepResult r;
                        try { r = step.Run() ?? StepResult.Ok; }
                        catch (Exception ex) { Log.Error("Ereignis-Skript: {0}", ex.Message); r = StepResult.Failed; }
                        finally { ActionExecutor.ProcessStarted = null; }
                        if (tracker != null) Safe(() => tracker.End(key, r));
                    }
                    if (job.Done != null) Safe(job.Done);
                }
                finally
                {
                    lock (_lock) _running = false;
                    Work.Leave();
                }
            }
        }

        private static void Safe(Action a)
        {
            try { a(); }
            catch (Exception ex) { Log.Error("Aktionen verfolgen: {0}", ex.Message); }
        }

        /// <summary>Anstehende und laufende Aufträge (für das Protokoll beim Beenden).</summary>
        public int Pending
        {
            get { lock (_lock) return _pending.Count + (_running ? 1 : 0); }
        }

        /// <summary>Aktionen eines Profils für ein Ereignis einreihen.</summary>
        public void Run(DimmingProfile profile, string type)
        {
            lock (_lock) Enqueue(Build(profile, type, null, null, null));
        }

        /// <summary>
        /// Zurücksetzen nachholen: nur die Schritte mit diesen Schlüsseln, verfolgt über tracker; done nach dem letzten
        /// Schritt. false = schon beendet, nichts eingereiht.
        /// </summary>
        public bool RunUnapplied(DimmingProfile profile, ICollection<string> onlyKeys, IStepTracker tracker, Action done)
        {
            lock (_lock)
            {
                if (_completed) return false;
                Enqueue(Build(profile, "OnAfterDimmingProfileUnapplied", onlyKeys, tracker, done));
                return true;
            }
        }

        /// <summary>
        /// Profilwechsel: „Unapplied“ von previous, dann „Applied“ von target. Steht das Anwenden von previous noch
        /// ungestartet in der Warteschlange, entfällt es zusammen mit seinem Rücksetzen.
        /// </summary>
        public void Switch(DimmingProfile previous, DimmingProfile target)
        {
            lock (_lock)
            {
                if (_completed) return;
                if (!CancelPendingApply(previous.Name, "gewechselt"))
                    Enqueue(Build(previous, "OnAfterDimmingProfileUnapplied", null, null, null));
                Enqueue(Build(target, "OnAfterDimmingProfileApplied", null, null, null));
            }
        }

        /// <summary>Ergebnis von Unapply.</summary>
        internal enum UnapplyResult { NotQueued, Cancelled, Queued }

        /// <summary>
        /// Profil verlassen ohne neues Profil (Beenden): Steht sein Anwenden noch ungestartet an, entfällt es und es gibt
        /// nichts zurückzusetzen (Cancelled); sonst wird „Unapplied“ verfolgt über tracker eingereiht (Queued).
        /// </summary>
        public UnapplyResult Unapply(DimmingProfile profile, IStepTracker tracker, Action done)
        {
            lock (_lock)
            {
                if (_completed) return UnapplyResult.NotQueued;
                if (CancelPendingApply(profile.Name, "verlassen")) return UnapplyResult.Cancelled;
                Enqueue(Build(profile, "OnAfterDimmingProfileUnapplied", null, tracker, done));
                return UnapplyResult.Queued;
            }
        }

        /// <summary>Letztes ungestartetes „Applied“ entfernen, wenn es zu diesem Profil gehört. Nur unter _lock.</summary>
        private bool CancelPendingApply(string profileName, string why)
        {
            for (var n = _pending.Last; n != null; n = n.Previous)
            {
                if (n.Value.Kind != JobKind.Applied) continue;
                if (n.Value.Profile != profileName) return false;
                _pending.Remove(n);
                Work.Leave();
                Log.Info("Aktionen für \"{0}\" übersprungen - das Profil wurde {1}, bevor sie begonnen haben", profileName, why);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Schlüssel eines Schritts: Art, Stelle im Profil und Inhalt (Aktion: Typ und Wert; Skript: nur die Datei, die
        /// Argumente können Kennwörter enthalten). Passt der Inhalt an der Stelle nicht mehr (Profil inzwischen
        /// geändert), wird der Schritt nicht wiederholt.
        /// </summary>
        internal static string StepKey(ActionDef a, int index)
        {
            return "A\t" + index + "\t" + Clean(a.Type) + "\t" + Clean(a.Value);
        }

        internal static string StepKey(EventHandlerDef h, int index)
        {
            return "H\t" + index + "\t" + Clean(h.Executable);
        }

        /// <summary>
        /// Darf ein begonnener Schritt, dessen Ende unbekannt ist, einfach noch einmal laufen? Ja für die eingebauten
        /// Aktionen (Dienst starten, Energiesparplan, Audiogerät, Aufgabe, Programm starten prüft „läuft bereits“);
        /// nein für Skripte und eigene Befehle (eine doppelte Ausführung ist nicht sicher).
        /// </summary>
        internal static bool Repeatable(string key)
        {
            if (key == null || !key.StartsWith("A\t", StringComparison.Ordinal)) return false;
            var parts = key.Split('\t');
            return parts.Length >= 3 && parts[2] != "Command";
        }

        /// <summary>
        /// Exitcode-Regel eines Rücksetzschritts nach seinem Schlüssel (nur Skripte mit SuccessExitCodes). known = false:
        /// Schritt im Profil nicht mehr zu finden (Profil geändert) – die Regel ist dann unbekannt.
        /// </summary>
        internal static HashSet<int> SuccessCodesFor(DimmingProfile profile, string key, out bool known)
        {
            known = false;
            if (profile == null || key == null) return null;
            if (key.StartsWith("A\t", StringComparison.Ordinal))
            {
                known = UnappliedKeys(profile).Contains(key);
                return null; // eigene Befehle: der Exitcode hat keine feste Bedeutung
            }
            int hi = 0;
            foreach (var h in profile.Handlers)
            {
                if (!string.Equals(h.Type, "OnAfterDimmingProfileUnapplied", StringComparison.OrdinalIgnoreCase)) continue;
                if (StepKey(h, hi++) == key) { known = true; return h.SuccessExitCodes; }
            }
            return null;
        }

        private static string Clean(string s)
        {
            return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        /// <summary>Schlüssel aller Rücksetzschritte eines Profils (für die Merkdatei vor dem Beenden).</summary>
        internal static List<string> UnappliedKeys(DimmingProfile profile)
        {
            var keys = new List<string>();
            var list = profile.OnUnapplied.ToList();
            for (int i = 0; i < list.Count; i++) keys.Add(StepKey(list[i], i));
            int hi = 0;
            foreach (var h in profile.Handlers)
                if (string.Equals(h.Type, "OnAfterDimmingProfileUnapplied", StringComparison.OrdinalIgnoreCase))
                    keys.Add(StepKey(h, hi++));
            return keys;
        }

        private Job Build(DimmingProfile profile, string type, ICollection<string> onlyKeys, IStepTracker tracker, Action done)
        {
            bool applied = string.Equals(type, "OnAfterDimmingProfileApplied", StringComparison.OrdinalIgnoreCase);
            bool unapplied = string.Equals(type, "OnAfterDimmingProfileUnapplied", StringComparison.OrdinalIgnoreCase);
            var job = new Job
            {
                Kind = applied ? JobKind.Applied : unapplied ? JobKind.Unapplied : JobKind.Other,
                Profile = profile.Name,
                Tracker = tracker,
                Done = done
            };
            string pn = profile.Name;
            // Aktionen (GUI) zuerst, danach evtl. noch vorhandene Skripte
            var actions = applied ? profile.OnApplied : unapplied ? profile.OnUnapplied : null;
            if (actions != null)
            {
                var list = actions.ToList();
                for (int i = 0; i < list.Count; i++)
                {
                    var act = list[i];
                    string key = StepKey(act, i);
                    if (onlyKeys != null && !onlyKeys.Contains(key)) continue;
                    job.Steps.Add(new Step
                    {
                        Key = key,
                        Run = () =>
                        {
                            ActionExecutor.TimedOutPid = 0;
                            string r = ActionExecutor.Execute(act, pn);
                            Log.Info("Aktion ({0}): {1} -> {2}", pn, ActionTypes.DescribeForLog(act), r);
                            if (ActionExecutor.TimedOutPid != 0) return StepResult.Running(ActionExecutor.TimedOutPid, ActionExecutor.TimedOutStart);
                            return ActionExecutor.Failed(r) ? StepResult.Failed : StepResult.Ok;
                        }
                    });
                }
            }
            int hi = 0;
            foreach (var h in profile.Handlers)
            {
                if (!string.Equals(h.Type, type, StringComparison.OrdinalIgnoreCase)) continue;
                var handler = h;
                string key = StepKey(h, hi++);
                if (onlyKeys != null && !onlyKeys.Contains(key)) continue;
                job.Steps.Add(new Step { Key = key, Run = () => Execute(pn, handler) });
            }
            return job;
        }

        /// <summary>Auftrag einreihen und als laufende Hintergrundarbeit zählen (siehe Work), bis er erledigt oder
        /// zusammengefasst ist. Nur unter _lock aufrufen.</summary>
        private void Enqueue(Job job)
        {
            if (_completed) return;
            Work.Enter();
            _pending.AddLast(job);
            if (_pending.Count >= WarnPending && !_warned)
            {
                _warned = true;
                Log.Warn("{0} Aufträge für Aktionen stehen an", _pending.Count);
            }
            else if (_pending.Count < WarnPending) _warned = false;
            Monitor.Pulse(_lock);
        }

        /// <summary>Skript starten: Ok = beendet (oder bewusst übersprungen), Failed = Start fehlgeschlagen (Wiederholung
        /// sicher, es lief ja nicht) oder Exitcode außerhalb der vereinbarten Erfolgscodes (SuccessExitCodes; ohne Regel
        /// zählt jeder Exitcode als Erfolg), Running = läuft nach der Wartezeit noch (Abschluss offen, nicht wiederholen).</summary>
        private StepResult Execute(string profileName, EventHandlerDef h)
        {
            string exe = Environment.ExpandEnvironmentVariables(h.Executable.Replace("{ResourcesFolderPath}", _resourcesFolder));
            string args = Environment.ExpandEnvironmentVariables(h.Arguments.Replace("{ResourcesFolderPath}", _resourcesFolder));
            // ohne Argumente ins Protokoll (können Kennwörter oder Tokens enthalten)
            Log.Info("Skript ({0}, {1}): \"{2}\"{3}", profileName, h.Type, exe, string.IsNullOrEmpty(args) ? "" : " (mit Argumenten)");
            // mit Adminrechten nur bestätigte Skripte aus geschützten Ordnern (siehe ActionSeal)
            string blocked = ActionSeal.BlockedHandler(exe, args);
            if (blocked != null)
            {
                Log.Warn("Skript übersprungen: {0}", blocked);
                return StepResult.Ok; // eine Wiederholung hilft nicht
            }

            // .bat/.cmd über cmd.exe mit /d starten: Windows startet sie sonst mit „cmd /c“ ohne /d (AutoRun aus der Registry)
            string ext = Path.GetExtension(exe).ToLowerInvariant();
            bool batch = ext == ".bat" || ext == ".cmd";
            var psi = batch
                ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c \"\"" + exe + "\"" + (string.IsNullOrEmpty(args) ? "" : " " + args) + "\"")
                : new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = h.Invisible;
            psi.WindowStyle = h.Invisible ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal;
            psi.WorkingDirectory = _resourcesFolder;
            var sw = Stopwatch.StartNew();
            Process p;
            try { p = Process.Start(psi); }
            catch (Exception ex)
            {
                Log.Error("Skript ({0}) nicht gestartet: {1}", profileName, ex.Message);
                return StepResult.Failed;
            }
            using (p)
            {
                if (p == null) return StepResult.Ok; // an einen laufenden Prozess übergeben
                long started = ActionExecutor.StartTicks(p);
                var report = ActionExecutor.ProcessStarted;
                if (report != null) report(p.Id, started);
                if (p.WaitForExit(MaxWaitMs))
                {
                    int code = p.ExitCode;
                    if (h.SuccessExitCodes != null && !h.SuccessExitCodes.Contains(code))
                    {
                        Log.Warn("Skript beendet nach {0:0.0} s mit Exitcode {1} - laut SuccessExitCodes ({2}) fehlgeschlagen",
                            sw.Elapsed.TotalSeconds, code, string.Join(",", h.SuccessExitCodes.OrderBy(x => x)));
                        return StepResult.Failed; // das Skript meldet über die vereinbarte Regel einen Fehler
                    }
                    Log.Info("Skript beendet nach {0:0.0} s (Exitcode {1})", sw.Elapsed.TotalSeconds, code);
                    return StepResult.Ok; // ohne Regel hat der Exitcode keine feste Bedeutung (bisheriges Verhalten)
                }
                Log.Warn("Skript läuft nach {0} s noch - Abschluss offen, wird weiter beobachtet", MaxWaitMs / 1000);
                return StepResult.Running(p.Id, started);
            }
        }

        /// <summary>Wartet, bis alle anstehenden Aufträge erledigt sind (höchstens timeoutMs). true = erledigt,
        /// false = Frist abgelaufen (oder schon beendet); der Aufrufer muss das auswerten.</summary>
        public bool Flush(int timeoutMs)
        {
            using (var done = new ManualResetEvent(false))
            {
                var job = new Job { Kind = JobKind.Other };
                job.Steps.Add(new Step { Run = () => { try { done.Set(); } catch (ObjectDisposedException) { } return StepResult.Ok; } });
                lock (_lock)
                {
                    if (_completed) return false;
                    Enqueue(job);
                }
                return done.WaitOne(timeoutMs);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _completed = true; // keine neuen Aufträge; anstehende werden noch abgearbeitet
                Monitor.PulseAll(_lock);
            }
        }
    }
}
