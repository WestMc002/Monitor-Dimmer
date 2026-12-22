// Monitor Dimmer – Zurücksetzen merken, bis es nachweislich abgeschlossen ist
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace MonitorDimmer
{
    /// <summary>
    /// Merkdatei neben der Konfiguration („&lt;Konfiguration&gt;.xml.zuruecksetzen“, ab 2.109) für das Zurücksetzen eines
    /// Profils beim Beenden. Vor dem Zurücksetzen stehen alle Schritte als „offen“ darin; während der Ausführung wird
    /// jeder Schritt nachgeführt (IStepTracker): erledigt (fällt heraus), fehlgeschlagen, begonnen oder „läuft noch“ mit
    /// Prozesskennung und Startzeit. Ein Eintrag verschwindet erst, wenn alle seine Schritte nachweislich abgeschlossen
    /// sind. Beim nächsten Start (siehe TrayApp.ResumePendingReset):
    ///   offen und fehlgeschlagen – werden ausgeführt (sie liefen nicht bzw. ließen sich nicht starten);
    ///   läuft noch (mit Prozess) – wird beobachtet, bis der Prozess endet, nie ein zweites Mal gestartet;
    ///   begonnen ohne Ergebnis – nur eingebaute Aktionen laufen noch einmal (EventRunner.Repeatable), Skripte und
    ///   eigene Befehle nicht (eine doppelte Ausführung ist nicht sicher; Hinweis im Protokoll).
    /// Nach MaxAttempts Versuchen mit Fehlschlägen gibt Monitor Dimmer diese Schritte auf (Protokoll und Hinweis).
    /// Dateiformat (UTF-8): je Profil „P&lt;Tab&gt;Versuche&lt;Tab&gt;Profil“, darunter je Schritt
    /// „S&lt;Tab&gt;Zustand&lt;Tab&gt;Prozess&lt;Tab&gt;Startzeit&lt;Tab&gt;Schlüssel“.
    /// </summary>
    internal sealed class PendingResets
    {
        public const int MaxAttempts = 3;

        internal enum State { Open, Begun, Running, Failed }

        internal sealed class StepState
        {
            public string Key;
            public State State;
            public int Pid;
            public long StartTicks;
        }

        internal sealed class Entry
        {
            public string Profile;
            public int Attempts;
            public List<StepState> Steps = new List<StepState>();
        }

        /// <summary>Auswertung nach einem Rücksetzauftrag.</summary>
        internal sealed class Summary
        {
            public bool Complete;                                   // alles nachweislich erledigt, Eintrag entfernt
            public int Attempts;
            public List<string> Failed = new List<string>();         // für den nächsten Start vorgemerkt
            public List<string> GaveUp = new List<string>();         // nach MaxAttempts aufgegeben
            public List<StepState> Running = new List<StepState>();  // Abschluss offen, wird beobachtet
        }

        private readonly string _path;
        private readonly object _lock = new object();
        private readonly List<Entry> _entries;

        public PendingResets(string path)
        {
            _path = path;
            _entries = Load(path);
        }

        /// <summary>Kopie der Einträge.</summary>
        public List<Entry> Snapshot()
        {
            lock (_lock)
                return _entries.Select(e => new Entry
                {
                    Profile = e.Profile,
                    Attempts = e.Attempts,
                    Steps = e.Steps.Select(x => new StepState { Key = x.Key, State = x.State, Pid = x.Pid, StartTicks = x.StartTicks }).ToList()
                }).ToList();
        }

        /// <summary>Vor dem Zurücksetzen beim Beenden: alle Schritte als offen merken. Schritte, die vom letzten Mal noch
        /// laufen, bleiben so (nicht noch einmal starten). Versuche bleiben erhalten.</summary>
        public void Begin(string profile, IEnumerable<string> keys)
        {
            lock (_lock)
            {
                var e = Find(profile);
                if (e == null) _entries.Add(e = new Entry { Profile = profile });
                foreach (var k in keys)
                {
                    var s = e.Steps.FirstOrDefault(x => x.Key == k);
                    if (s == null) e.Steps.Add(new StepState { Key = k, State = State.Open });
                    else if (s.State != State.Running) { s.State = State.Open; s.Pid = 0; s.StartTicks = 0; }
                }
                if (e.Steps.Count == 0) _entries.Remove(e);
                Save();
            }
        }

        /// <summary>Verfolgung der Schritte eines Rücksetzauftrags für dieses Profil.</summary>
        public IStepTracker Tracker(string profile)
        {
            return new StepTracker(this, profile);
        }

        private sealed class StepTracker : IStepTracker
        {
            private readonly PendingResets _owner;
            private readonly string _profile;

            public StepTracker(PendingResets owner, string profile) { _owner = owner; _profile = profile; }

            public void Begin(string key)
            {
                _owner.Update(_profile, key, s => { s.State = State.Begun; s.Pid = 0; s.StartTicks = 0; });
            }

            public void Started(string key, int pid, long startTicks)
            {
                _owner.Update(_profile, key, s => { s.Pid = pid; s.StartTicks = startTicks; });
            }

            public void End(string key, StepResult r)
            {
                if (r.Status == StepStatus.Ok) _owner.Done(_profile, key);
                else if (r.Status == StepStatus.Failed) _owner.Update(_profile, key, s => s.State = State.Failed);
                else _owner.Update(_profile, key, s => { s.State = State.Running; s.Pid = r.Pid; s.StartTicks = r.StartTicks; });
            }
        }

        private void Update(string profile, string key, Action<StepState> change)
        {
            lock (_lock)
            {
                var e = Find(profile);
                if (e == null) _entries.Add(e = new Entry { Profile = profile });
                var s = e.Steps.FirstOrDefault(x => x.Key == key);
                if (s == null) e.Steps.Add(s = new StepState { Key = key });
                change(s);
                Save();
            }
        }

        /// <summary>Schritt nachweislich abgeschlossen (auch: beobachteter Prozess ist beendet).</summary>
        public void Done(string profile, string key)
        {
            lock (_lock)
            {
                var e = Find(profile);
                if (e == null) return;
                e.Steps.RemoveAll(x => x.Key == key);
                if (e.Steps.Count == 0) _entries.Remove(e);
                Save();
            }
        }

        /// <summary>Noch offene Schritte streichen (es gab nichts zurückzusetzen); noch laufende bleiben.</summary>
        public void DropOpen(string profile)
        {
            lock (_lock)
            {
                var e = Find(profile);
                if (e == null) return;
                e.Steps.RemoveAll(x => x.State == State.Open);
                if (e.Steps.Count == 0) _entries.Remove(e);
                Save();
            }
        }

        /// <summary>Eintrag ganz entfernen (Profil gibt es nicht mehr).</summary>
        public void Remove(string profile)
        {
            lock (_lock)
            {
                var e = Find(profile);
                if (e == null) return;
                _entries.Remove(e);
                Save();
            }
        }

        /// <summary>
        /// Nach einem Rücksetzauftrag: Fehlschläge zählen als Versuch; nach MaxAttempts werden sie aufgegeben (aus der
        /// Datei genommen). Laufende Schritte bleiben, bis ihr Prozess endet.
        /// </summary>
        public Summary Finish(string profile)
        {
            lock (_lock)
            {
                var sum = new Summary();
                var e = Find(profile);
                if (e == null) { sum.Complete = true; return sum; }
                var failed = e.Steps.Where(x => x.State == State.Failed).ToList();
                if (failed.Count > 0)
                {
                    e.Attempts++;
                    if (e.Attempts >= MaxAttempts)
                    {
                        sum.GaveUp.AddRange(failed.Select(x => x.Key));
                        e.Steps.RemoveAll(x => x.State == State.Failed);
                    }
                    else sum.Failed.AddRange(failed.Select(x => x.Key));
                }
                sum.Attempts = e.Attempts;
                sum.Running.AddRange(e.Steps.Where(x => x.State == State.Running));
                if (e.Steps.Count == 0) _entries.Remove(e);
                sum.Complete = Find(profile) == null;
                Save();
                return sum;
            }
        }

        internal enum ProcessCheck { Running, Ended, Unknown }

        /// <summary>
        /// Läuft der gemerkte Prozess noch? Running: gleiche Kennung und Startzeit (process ist gesetzt, der Aufrufer
        /// gibt ihn frei). Ended: kein Prozess mit der Kennung mehr da oder eine andere Startzeit – der gemerkte ist
        /// sicher beendet, sein Exitcode aber nicht mehr ermittelbar. Unknown: nicht eindeutig (Startzeit nicht lesbar).
        /// </summary>
        internal static ProcessCheck FindRunning(StepState s, out Process process)
        {
            process = null;
            if (s.Pid <= 0) return ProcessCheck.Unknown;
            Process p;
            try { p = Process.GetProcessById(s.Pid); }
            catch (ArgumentException) { return ProcessCheck.Ended; } // kein Prozess mit dieser Kennung
            catch { return ProcessCheck.Unknown; }
            try
            {
                long ticks = ActionExecutor.StartTicks(p);
                if (s.StartTicks == 0 || ticks == 0) { p.Dispose(); return ProcessCheck.Unknown; }
                if (ticks != s.StartTicks) { p.Dispose(); return ProcessCheck.Ended; } // Kennung neu vergeben
                if (p.HasExited) { p.Dispose(); return ProcessCheck.Ended; }
                process = p;
                return ProcessCheck.Running;
            }
            catch
            {
                p.Dispose();
                return ProcessCheck.Unknown;
            }
        }

        /// <summary>Schritt als fehlgeschlagen merken (Wiederholung beim nächsten Start, zählt dann als Versuch).</summary>
        public void Fail(string profile, string key)
        {
            Update(profile, key, s => { s.State = State.Failed; s.Pid = 0; s.StartTicks = 0; });
        }

        private Entry Find(string profile)
        {
            return _entries.FirstOrDefault(x => x.Profile == profile);
        }

        private static List<Entry> Load(string path)
        {
            var list = new List<Entry>();
            try
            {
                if (!File.Exists(path)) return list;
                Entry cur = null;
                foreach (var raw in (SafeIo.ReadText(path, 65536, Encoding.UTF8) ?? "").Split('\n'))
                {
                    string line = raw.TrimEnd('\r');
                    if (line.StartsWith("P\t", StringComparison.Ordinal))
                    {
                        var parts = line.Split(new[] { '\t' }, 3);
                        cur = null;
                        if (parts.Length < 3 || parts[2].Trim().Length == 0) continue;
                        int n;
                        int.TryParse(parts[1], out n);
                        cur = new Entry { Profile = parts[2].Trim(), Attempts = Math.Max(0, n) };
                        list.Add(cur);
                    }
                    else if (cur != null && line.StartsWith("S\t", StringComparison.Ordinal))
                    {
                        var parts = line.Split(new[] { '\t' }, 5);
                        if (parts.Length < 5 || parts[4].Length == 0) continue;
                        State st;
                        if (!Enum.TryParse(parts[1], out st)) st = State.Begun; // unbekannt: vorsichtig behandeln
                        int pid;
                        long ticks;
                        int.TryParse(parts[2], out pid);
                        long.TryParse(parts[3], out ticks);
                        cur.Steps.Add(new StepState { Key = parts[4], State = st, Pid = pid, StartTicks = ticks });
                    }
                }
                list.RemoveAll(e => e.Steps.Count == 0);
            }
            catch (Exception ex) { Log.Warn("Merkdatei zum Zurücksetzen nicht lesbar: {0}", ex.Message); }
            return list;
        }

        /// <summary>Schreiben (nur unter _lock); ohne Einträge wird die Datei gelöscht.</summary>
        private void Save()
        {
            try
            {
                if (_entries.Count == 0)
                {
                    if (File.Exists(_path)) File.Delete(_path);
                    return;
                }
                var sb = new StringBuilder();
                foreach (var e in _entries)
                {
                    sb.Append("P\t").Append(e.Attempts).Append('\t').Append(e.Profile).Append('\n');
                    foreach (var s in e.Steps)
                        sb.Append("S\t").Append(s.State).Append('\t').Append(s.Pid).Append('\t').Append(s.StartTicks).Append('\t').Append(s.Key).Append('\n');
                }
                File.WriteAllText(_path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Warn("Merkdatei zum Zurücksetzen nicht gespeichert: {0}", ex.Message); }
        }
    }
}
