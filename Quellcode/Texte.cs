// Monitor Dimmer – Texte der Oberfläche: deutsch erzeugte Meldungen anzeigen (L.Shown)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later
//
// Ergebnisse von Aktionen und Gründe der Skriptprüfung werden deutsch erzeugt (Protokoll, L.De) und erst für die
// Anzeige übersetzt (globale Vorgabe „Sprachen“, empfohlener Weg). Die Muster entstehen aus den deutschen Texten unten;
// ändert sich ein solcher Text im Code, hier denselben Text ändern (sonst bleibt die Meldung in der Anzeige deutsch).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MonitorDimmer
{
    internal static partial class L
    {
        /// <summary>Deutsche Texte, die Monitor Dimmer als Ergebnis bzw. Grund erzeugt (früher die Texte „Res…“).</summary>
        private static readonly string[] ResultTexts =
        {
            "übersprungen: {0}",
            "gestartet",
            "aktiviert",
            "deaktiviert",
            "{0} s gewartet",
            "unbekannte Aktion \"{0}\"",
            "Fehler: {0}",
            "läuft nicht",
            "{0} Programme mit diesem Namen aus verschiedenen Ordnern - bitte in der Aktion den vollen Pfad auswählen",
            "beendet",
            "reagierte nicht - hart beendet",
            "Fehler: läuft noch",
            "Fehler: läuft noch ({0})",
            "läuft bereits",
            "Fehler: Start ohne Adminrechte nicht möglich",
            "Start unklar - Windows hat noch nicht geantwortet",
            "kein vollständiger Pfad",
            "nur .exe-Dateien werden gestartet",
            "Programme auf Netzwerkpfaden werden nicht gestartet",
            "im Pfad liegt eine Verknüpfung (Reparse Point), z. B. OneDrive",
            "Datei nicht gefunden",
            "die Datei ist eine Verknüpfung (Reparse Point)",
            "im Pfad liegt eine Verknüpfung (Reparse Point): {0}",
            "Pfad nicht prüfbar ({0})",
            "kein Profil",
            "nichts zu starten",
            "{0} gestartet",
            "{0} gestartet, {1} Fehler ({2})",
            "nicht vorhanden - übersprungen",
            "war schon beendet",
            "Fehler: keine gültige GUID",
            "aktiv: {0}",
            "Fehler {0}",
            "Fehler (Exitcode {0})",
            "läuft nach 2 Minuten noch",
            "beendet (Exitcode {0})",
            "{0} (nach {1} s)",
            "Fehler: Gerät \"{0}\" nicht gefunden (nicht angeschlossen?)",
            "Standard: {0}",
            "mit Adminrechten nicht bestätigt (Aktionen öffnen, prüfen und speichern)",
            "Der Prüfwert wurde nicht gespeichert: Ein Befehl oder Skript ist nicht eindeutig prüfbar (die Prüfung hat das Zeitlimit überschritten). Bitte den Befehl vereinfachen.",
            "Der Prüfwert konnte nicht berechnet werden: {0}",
            "Der Prüfwert konnte nicht gespeichert werden: {0}",
            "Die Bestätigung von Windows (Administratorrechte) fehlt.",
            "Der Prüfwert konnte nicht gespeichert werden (Fehler {0}).",
            "Monitor Dimmer liegt in einem Ordner, in den auch Programme ohne Administratorrechte schreiben dürfen ({0}). Mit Adminrechten startet Windows nur eine EXE aus einem geschützten Ordner, z. B. unter „Programme“. Bitte Monitor Dimmer dorthin verschieben und den Autostart dann einrichten.",
            "keine Berechtigung",
            "Aufruf nicht eindeutig prüfbar (die Prüfung hat das Zeitlimit überschritten) – läuft deshalb nicht mit Adminrechten",
            "„for /f … in ({0})“ startet den Befehl in einer weiteren Eingabeaufforderung ohne /d (mit AutoRun) und läuft deshalb nicht mit Adminrechten. Bitte die Ausgabe vorher in eine Datei schreiben und diese mit „for /f … in (datei)“ lesen",
            "PowerShell läuft mit Adminrechten nur mit -NoProfile bei jedem Aufruf (sonst lädt es Profilskripte, die jedes Programm ändern kann)",
            "FORFILES ohne /C startet intern „cmd /c“ ohne /d (mit AutoRun) und läuft deshalb nicht mit Adminrechten. Bitte /C \"cmd /d /c …\" angeben",
            "Eine weitere Eingabeaufforderung (cmd) läuft mit Adminrechten nur mit /d vor /c (sonst führt sie den AutoRun-Eintrag aus, den jedes Programm ändern kann)",
            "FORFILES /C enthält Zeichen als 0xHH-Code – der Befehl ist nicht eindeutig prüfbar und läuft deshalb nicht mit Adminrechten",
            "FORFILES /C: {0}",
            "Verschachtelter Aufruf von {0} in „for /f … in ('…')“ ist nicht eindeutig prüfbar und läuft deshalb nicht mit Adminrechten (auch mit {1}). Bitte das Ergebnis über eine eigene Zeile bzw. eine Datei weitergeben",
            "Aufruf von {0} an einer Stelle, die die Prüfung nicht eindeutig zuordnen kann (z. B. verschachtelt in Anführungszeichen) – nicht eindeutig prüfbar und deshalb nicht mit Adminrechten (auch mit {1})",
            "Skript {0} liegt im Netzwerk oder hinter einer Verknüpfung und wird nicht geprüft",
            "Skript {0} ist zu groß für die Prüfung (höchstens 1 MB)",
            "Skript {0}, {1}",
            "Skript {0}, Zeile {1}: {2}",
            "Skript {0}: {1}",
            "Skript {0} nicht prüfbar ({1})",
            "nennt eine Shell in einer Variablen – ein späterer Aufruf darüber ist nicht eindeutig prüfbar (Aufruf bitte direkt mit -NoProfile bzw. cmd /d schreiben)",
            "nicht prüfbar: PowerShell-Parser nicht verfügbar ({0})",
            "Skript ist fehlerhaft und deshalb nicht eindeutig prüfbar ({0})",
            "{0}-Aufruf nicht in Ordnung – {1}",
            "Start-Process – {0}",
            "nennt eine Shell („{0}“), ohne dass ein prüfbarer Aufruf erkennbar ist (z. B. Variable, Invoke-Expression, [Diagnostics.Process] oder Inhalt eines Shell-Befehls) – nicht eindeutig prüfbar. Aufruf bitte direkt bzw. mit Start-Process und festen Argumenten schreiben.",
            "Startoptionen werden zur Laufzeit berechnet – -NoProfile muss davor fest im Skript stehen",
            "-NoProfile fehlt vor dem Skriptargument (\"{0}\")",
            "-NoProfile fehlt (interaktive PowerShell)",
            "Optionen werden zur Laufzeit berechnet – /d muss davor fest im Skript stehen",
            "/d fehlt vor {0}",
            "/d fehlt",
            "Die Datei „{0}“ ist zu groß für die Prüfung (höchstens {1}) und damit nicht prüfbar.",
            "Die Datei „{0}“ lässt sich nicht lesen ({1}) und ist damit nicht prüfbar.",
            "„{0}“ liegt im Netzwerk oder hinter einer Verknüpfung (z. B. OneDrive). Mit Administratorrechten startet Monitor Dimmer nur Skripte und Programme aus geschützten lokalen Ordnern (z. B. unter „Programme“) und liest Dateien im Netzwerk oder hinter Verknüpfungen nicht von selbst.",
            "„{0}“ liegt in einem Ordner, in den auch Programme ohne Administratorrechte schreiben dürfen. Mit Administratorrechten startet Monitor Dimmer nur Skripte und Programme aus geschützten Ordnern (z. B. unter „Programme“). Ordner schützen (Eingabeaufforderung als Administrator): icacls \"{1}\" /setowner *S-1-5-32-544 /T  und  icacls \"{1}\" /inheritance:r /grant:r *S-1-5-32-544:(OI)(CI)F *S-1-5-18:(OI)(CI)F *S-1-5-11:(OI)(CI)RX",
            "Zeile {0}: {1}",
            "Die Aktionen wurden nicht für Adminrechte bestätigt.",
            "Während der Bestätigung hat sich eine aufgerufene Datei geändert. Bitte die Aktionen erneut speichern.",
            "die Einstellungen der Aktionen (Profile, Aktionen oder alte Skripte)",
            "die Datei „{0}“ (neu aufgerufen)",
            "die Datei „{0}“",
        };

        private sealed class ResultPattern
        {
            internal string Start;   // fester Text am Anfang (bis zum ersten Leerzeichen bzw. Platzhalter)
            internal int Literal;    // Länge des festen Texts insgesamt
            internal Regex Rx;
            internal string De;
        }

        private static List<ResultPattern> _results;

        /// <summary>
        /// Übersetzt eine deutsch erzeugte Meldung (z. B. „übersprungen: läuft nicht“) für die Anzeige in die eingestellte
        /// Sprache; eingesetzte Werte werden ebenso übersetzt. Protokoll und gespeicherte Daten bleiben deutsch.
        /// Unbekannter Text (z. B. Windows-Fehlermeldungen) bleibt, wie er ist.
        /// </summary>
        internal static string Shown(string text)
        {
            if (string.IsNullOrEmpty(text) || German) return text;
            try { return Shown(text, 0); }
            catch (RegexMatchTimeoutException) { return text; }
        }

        private static string Shown(string text, int depth)
        {
            foreach (var r in Results())
            {
                // nur Muster mit demselben Anfang prüfen (schnell, auch bei vielen Mustern)
                if (r.Start.Length > 0 && !text.StartsWith(r.Start, StringComparison.Ordinal)) continue;
                var m = r.Rx.Match(text);
                if (!m.Success) continue;
                var args = new List<object>();
                for (int i = 0; m.Groups["a" + i].Success; i++)
                {
                    string v = m.Groups["a" + i].Value;
                    args.Add(depth < 3 ? Shown(v, depth + 1) : v);
                }
                return args.Count == 0 ? T(r.De) : F(r.De, args.ToArray());
            }
            return text;
        }

        private static List<ResultPattern> Results()
        {
            var list = _results;
            if (list != null) return list;
            var parts = new List<ResultPattern>();
            foreach (string de in ResultTexts.Distinct())
            {
                var sb = new StringBuilder("^");
                var seen = new HashSet<char>();
                int literal = 0;
                foreach (string piece in Regex.Split(de, @"(\{[0-9]\})"))
                {
                    if (piece.Length == 3 && piece[0] == '{' && piece[2] == '}')
                    {
                        // derselbe Platzhalter mehrfach: ab dem zweiten Mal muss derselbe Wert stehen
                        if (seen.Add(piece[1])) sb.Append("(?<a").Append(piece[1]).Append(">.*?)");
                        else sb.Append(@"\k<a").Append(piece[1]).Append(">");
                    }
                    else { sb.Append(Regex.Escape(piece)); literal += piece.Length; }
                }
                sb.Append("$");
                if (literal == 0) continue;
                int end = de.IndexOfAny(new[] { ' ', '{' });
                parts.Add(new ResultPattern
                {
                    Start = end < 0 ? de : de.Substring(0, end),
                    Literal = literal,
                    Rx = new Regex(sb.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)),
                    De = de
                });
            }
            // genauere Muster zuerst (mehr fester Text), z. B. „Fehler: läuft noch“ vor „Fehler: {0}“
            list = parts.OrderByDescending(p => p.Literal).ToList();
            _results = list;
            return list;
        }
    }
}
