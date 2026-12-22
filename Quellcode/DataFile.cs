// Monitor Dimmer – eigene Einstellungs- und Datendateien geprüft laden
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Xml.Linq;

namespace MonitorDimmer
{
    /// <summary>Eine eigene Datei ist nicht lesbar oder passt nicht zu dieser Programmversion; Message ist anzeigbar.</summary>
    internal sealed class DataFileException : IOException
    {
        public DataFileException(string message) : base(message) { }
    }

    /// <summary>
    /// Regel „Eigene Einstellungs- und Datendateien laden“ (22.12.2026, Vorbild Sync Pilot 1.168): Ist eine vorhandene Datei
    /// nicht lesbar, zu groß oder von anderer Art, wird sie bis zum Neustart nicht geschrieben (auch nicht nebenbei) und der
    /// Grund gemeldet, statt mit leeren oder Standardwerten weiterzuspeichern.
    /// </summary>
    internal static class DataFile
    {
        /// <summary>Wurzelelement der Konfiguration.</summary>
        public const string ConfigRoot = "Configuration";

        /// <summary>
        /// Bekannte Version der Konfiguration (Attribut Version am Wurzelelement). Nur erhöhen, wenn ältere Programmversionen
        /// die Datei nicht mehr richtig lesen können. Ohne Angabe (alle bisherigen Dateien) wird normal gelesen.
        /// </summary>
        public const int ConfigVersion = 1;

        private static readonly object Sync = new object();
        private static readonly Dictionary<string, string> Problems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> Waiting = new List<string>();
        private static Action<string> s_notify;

        /// <summary>Grund, warum die Datei gerade nicht geschrieben wird; null = alles in Ordnung.</summary>
        public static string Problem(string path)
        {
            lock (Sync)
            {
                string p;
                return Problems.TryGetValue(path, out p) ? p : null;
            }
        }

        /// <summary>Empfänger der Meldungen (Pfad und Grund); was vorher schon aufgefallen ist, wird sofort nachgereicht.</summary>
        public static void SetNotify(Action<string> notify)
        {
            string early;
            lock (Sync)
            {
                s_notify = notify;
                early = string.Join("\r\n", Waiting);
                Waiting.Clear();
            }
            if (early.Length > 0) notify(early);
        }

        /// <summary>Datei bis zum Neustart (bzw. bis StartOver) sperren; tell = auch als Hinweis zeigen.</summary>
        public static void Block(string path, string reason, bool tell)
        {
            Action<string> notify = null;
            string text = path + ": " + reason;
            lock (Sync)
            {
                if (Problems.ContainsKey(path)) return;
                Problems[path] = reason;
                if (tell)
                {
                    notify = s_notify;
                    if (notify == null) Waiting.Add(text);
                }
            }
            Log.Error("Datei nicht lesbar, wird bis zum Neustart nicht geschrieben: {0}", text);
            if (notify != null) notify(text);
        }

        /// <summary>Vor jedem Schreiben: gesperrte Datei = Ausnahme mit anzeigbarem Text.</summary>
        public static void ThrowIfBlocked(string path)
        {
            string p = Problem(path);
            if (p != null) throw new DataFileException(L.F("„{0}“ wird bis zum Neustart nicht geschrieben. {1}", Path.GetFileName(path), p));
        }

        /// <summary>
        /// Zeilen einer kleinen Einstellungsdatei. Fehlt die Datei: null. Nicht lesbar (nach kurzer Wiederholung) oder zu groß:
        /// Datei sperren, melden und null.
        /// </summary>
        public static string[] ReadLines(string path, int max)
        {
            if (Problem(path) != null) return null;
            string reason;
            try
            {
                byte[] data = ReadRetry(path, max, 5);
                if (data != null)
                {
                    var lines = new List<string>();
                    using (var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, true))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null) lines.Add(line);
                    }
                    return lines.ToArray();
                }
                reason = L.T("Die Datei ist zu groß.");
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception ex) { reason = L.F("Die Datei kann nicht gelesen werden: {0}", ex.Message); }
            Block(path, reason, true);
            return null;
        }

        /// <summary>
        /// Konfiguration laden: Größe, XML-Aufbau, Wurzelelement und Version prüfen. Fehlt sie: FileNotFoundException, sonst bei
        /// jedem Fehler DataFileException. Gesperrt wird hier nichts (im Betrieb bleiben die alten Einstellungen aktiv, und
        /// jedes Speichern liest die Datei vorher über diesen Weg neu ein).
        /// </summary>
        public static XDocument LoadConfig(string path, LoadOptions options)
        {
            ThrowIfBlocked(path);
            byte[] data;
            try { data = ReadRetry(path, SafeIo.ConfigFile, 10); }
            catch (FileNotFoundException) { throw; }
            catch (DirectoryNotFoundException) { throw; }
            catch (Exception ex) { throw new DataFileException(L.F("Die Datei kann nicht gelesen werden: {0}", ex.Message)); }
            if (data == null) throw new DataFileException(L.T("Die Datei ist zu groß."));
            XDocument doc;
            try
            {
                using (var ms = new MemoryStream(data)) doc = XDocument.Load(ms, options);
            }
            catch (Exception ex) { throw new DataFileException(L.F("Die Datei ist beschädigt: {0}", ex.Message)); }
            CheckConfig(doc.Root);
            return doc;
        }

        private static void CheckConfig(XElement root)
        {
            // Der Namensraum bleibt außen vor: Konfigurationen aus älteren Versionen haben einen anderen
            if (root.Name.LocalName != ConfigRoot)
                throw new DataFileException(L.F("Die Datei hat einen anderen Inhalt als erwartet („{0}“ statt „{1}“).", root.Name.LocalName, ConfigRoot));
            var v = root.Attribute("Version");
            if (v == null) return; // ältere Datei
            int n;
            if (!int.TryParse(v.Value, NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 1)
                throw new DataFileException(L.T("Die Versionsangabe der Datei ist ungültig."));
            if (n > ConfigVersion)
                throw new DataFileException(L.T("Die Datei stammt von einer neueren Version von Monitor Dimmer. Bitte Monitor Dimmer aktualisieren."));
        }

        /// <summary>Lesen mit kurzer Wiederholung, falls die Datei gerade von einem anderen Programm geöffnet ist.</summary>
        private static byte[] ReadRetry(string path, int max, int tries)
        {
            for (int i = 1; ; i++)
            {
                try { return SafeIo.ReadBytes(path, max); }
                catch (FileNotFoundException) { throw; }
                catch (DirectoryNotFoundException) { throw; }
                catch (Exception ex)
                {
                    if (i >= tries || !(ex is IOException || ex is UnauthorizedAccessException)) throw;
                }
                Thread.Sleep(100);
            }
        }

        /// <summary>
        /// Neu beginnen (nur nach ausdrücklicher Bestätigung): Die alte Datei wird umbenannt und bleibt als
        /// &lt;Name&gt;-alt-&lt;Datum&gt; im selben Ordner, danach darf wieder geschrieben werden. Liefert den Namen der Kopie.
        /// </summary>
        public static string StartOver(string path)
        {
            string copy = null;
            if (File.Exists(path))
            {
                string stem = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + "-alt-" +
                    DateTime.Now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture));
                string ext = Path.GetExtension(path);
                copy = stem + ext;
                for (int i = 2; File.Exists(copy); i++) copy = stem + "-" + i.ToString(CultureInfo.InvariantCulture) + ext;
                SafeFile.RenameFile(path, Path.GetFileName(copy)); // schlägt fehl, wenn es den Namen doch schon gibt
            }
            lock (Sync) Problems.Remove(path);
            return copy == null ? null : Path.GetFileName(copy);
        }

        /// <summary>Zeilen einer kleinen Einstellungsdatei schreiben (Zeilenende CR LF wie File.WriteAllLines).</summary>
        public static void WriteLines(string path, IEnumerable<string> lines, Encoding encoding)
        {
            var sb = new StringBuilder();
            foreach (string line in lines) sb.Append(line).Append("\r\n");
            SafeFile.WriteText(path, sb.ToString(), encoding, check: true);
        }

        /// <summary>
        /// Datei beim einmaligen Umzug aus einem älteren Ordner verschieben; eine vorhandene Zieldatei bleibt. Mit
        /// Administratorrechten nicht über den Pfad verschieben, sondern neu schreiben und die alte über ihren Handle löschen;
        /// liegt die alte hinter einer Umleitung, wird sie nicht übernommen.
        /// </summary>
        public static void MoveOld(string from, string to)
        {
            if (!Autostart.IsElevated) { File.Move(from, to); return; }
            bool missing;
            if (!ActionSeal.SafeToTouch(from, out missing) || missing) throw new IOException("Umleitung oder nicht prüfbar: " + from);
            byte[] data = SafeIo.ReadBytes(from, 64 * 1024 * 1024);
            if (data == null) throw new IOException("Datei zu groß: " + from);
            SafeFile.WriteBytes(to, data, false, true);
            SafeFile.DeleteFile(from);
        }
    }
}
