// Monitor Dimmer – Update-Prüfung über die GitHub-Releases und Selbst-Update mit signierten Paketen
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MonitorDimmer
{
    /// <summary>Neueste Veröffentlichung auf GitHub.</summary>
    internal sealed class ReleaseInfo
    {
        /// <summary>ZipUrl ist nur gesetzt, wenn das Release gültig signiert ist (sonst nur die Release-Seite).</summary>
        public string Version, PageUrl, ZipUrl;
        /// <summary>SHA-256 des ZIP aus dem signierten Manifest (Großbuchstaben).</summary>
        public string Sha256;
        /// <summary>Kurzmeldung, warum das Update nicht installiert wird (z. B. „Nicht signiert.“), sonst null.</summary>
        public string Problem;
        /// <summary>Ausführlicher Text zu Problem (für „Details“).</summary>
        public string ProblemDetail;
        /// <summary>Das geprüfte Manifest (Bytes wie auf GitHub); das Update-Skript prüft es selbst noch einmal.</summary>
        public byte[] Manifest;
        /// <summary>Größe des ZIP laut GitHub („size“), 0 = unbekannt. Der Download darf nicht größer sein.</summary>
        public long ZipSize;
    }

    /// <summary>Update verschoben, weil noch Aktionen oder Skripte laufen; es wurde nichts verändert.</summary>
    internal sealed class UpdatePostponedException : Exception
    {
        public UpdatePostponedException(string message) : base(message) { }
    }

    /// <summary>
    /// Update-Prüfung und Selbst-Update mit signierten Paketen (Globale Richtlinien › Updates, Vorlage: Dock Pilot).
    /// Abgefragt wird nur die öffentliche GitHub-Schnittstelle ohne Anmeldung; übertragen wird nur die Programmversion im
    /// User-Agent. Installiert wird nur ein Paket, dessen Manifest mit dem Schlüssel des Herausgebers signiert ist.
    /// </summary>
    internal static class Updater
    {
        public static string PostponedText { get { return L.T("Es laufen noch Aktionen oder Skripte – das Update wurde verschoben. Es wurde nichts verändert."); } }
        public const string Repository = "WestMc002/Monitor-Dimmer";
        public const string ReleasesPage = "https://github.com/" + Repository + "/releases";
        /// <summary>Arbeitsordner (Temp des Benutzers) für Download und Ergebnis.</summary>
        public static string Folder { get { return Path.Combine(Path.GetTempPath(), "Monitor Dimmer-Update"); } }
        public static string LogFile { get { return Path.Combine(Folder, "Update.log"); } }

        /// <summary>Diese Dateien übernimmt das Update aus dem ZIP – sonst nichts.</summary>
        const string ExeName = "Monitor Dimmer.exe", ManualName = "Liesmich.txt", ManualEnName = "Readme.txt"; // Anleitung Deutsch und Englisch

        static void PrepareTls()
        {
            // .NET 4: TLS 1.2 (3072) für github.com einschalten
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
        }

        static string UserAgent { get { return "Monitor-Dimmer/" + AppInfo.Version; } }

        /// <summary>Kein Fehler: /releases/latest liefert 404 – es gibt nur Vorabversionen (oder noch gar nichts).</summary>
        public static string NoRelease { get { return L.T("Nur Vorabversionen"); } }

        /// <summary>Kein passendes ZIP im Release: dann nur die Release-Seite.</summary>
        public static string NoZip { get { return L.T("Im Release ist keine passende ZIP-Datei."); } }

        /// <summary>Kurzmeldung für das Info-Fenster, technischer Originaltext in Data["Detail"] (für „Details“).</summary>
        static Exception Brief(string brief, string detail)
        {
            Exception e = new Exception(brief);
            e.Data["Detail"] = detail ?? ""; // leer = ohne „Details“ (UpdateStatus.FromError)
            return e;
        }

        public static string AssetName(string version) { return "Monitor-Dimmer-" + version + ".zip"; }
        public static string ManifestName(string version) { return "Monitor-Dimmer-" + version + ".manifest"; }

        public static ReleaseInfo GetLatest()
        {
            PrepareTls();
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/" + Repository + "/releases/latest");
            request.UserAgent = UserAgent;
            request.Accept = "application/vnd.github+json";
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            string json;
            try
            {
                // Antwort auf 1 MB begrenzen (übliche Antworten haben wenige KB)
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream stream = response.GetResponseStream())
                    json = Encoding.UTF8.GetString(ReadLimited(stream, 1024 * 1024));
            }
            catch (WebException ex)
            {
                HttpWebResponse http = ex.Response as HttpWebResponse;
                if (http != null && http.StatusCode == HttpStatusCode.NotFound)
                {
                    // /releases/latest kennt nur fertige Versionen – kein Fehler
                    Exception pre = new Exception(NoRelease);
                    pre.Data["Prerelease"] = true;
                    throw pre;
                }
                // feste Kurzmeldung, technischer Originaltext für „Details“
                string original = ex.Message;
                if (ex.InnerException != null && ex.InnerException.Message != ex.Message) original += "\r\n" + ex.InnerException.Message;
                string brief = L.T("Nicht erreichbar.");
                if (http != null && (int)http.StatusCode == 403) brief = L.T("Zu viele Anfragen.");
                else if (ex.Status == WebExceptionStatus.NameResolutionFailure || ex.Status == WebExceptionStatus.ProxyNameResolutionFailure ||
                         ex.Status == WebExceptionStatus.ConnectFailure) brief = L.T("Keine Verbindung.");
                else if (ex.Status == WebExceptionStatus.Timeout) brief = L.T("Keine Antwort.");
                throw Brief(brief, original);
            }
            catch (IOException ex)
            {
                throw new Exception(ex.Message); // unbekannter Fehler: nur „Details“
            }
            // als JSON lesen (nicht per Suchmuster: der Release-Text könnte sonst Adressen vortäuschen); MiniJson begrenzt
            // die Verschachtelungstiefe
            Dictionary<string, object> data;
            try { data = MiniJson.Parse(json) as Dictionary<string, object>; }
            catch { data = null; }
            if (data == null) throw Brief(L.T("Antwort unlesbar."), null); // ohne „Details“
            ReleaseInfo info = new ReleaseInfo();
            info.PageUrl = ReleasesPage;
            object value;
            string tag = data.TryGetValue("tag_name", out value) && value != null ? Convert.ToString(value).Trim() : "";
            if (tag.StartsWith("v", StringComparison.OrdinalIgnoreCase)) tag = tag.Substring(1);
            Version parsed;
            if (tag.Length == 0 || !System.Version.TryParse(tag, out parsed)) throw Brief(L.T("Antwort unlesbar."), null);
            info.Version = tag;
            if (data.TryGetValue("html_url", out value) && value != null)
            {
                string page = Convert.ToString(value);
                if (page.StartsWith("https://github.com/" + Repository + "/releases/", StringComparison.OrdinalIgnoreCase)) info.PageUrl = page;
            }
            // ZIP und signiertes Manifest: nur mit genau diesen Namen und nur von der Download-Adresse dieses Repositorys
            string wanted = AssetName(info.Version), wantedManifest = ManifestName(info.Version);
            string prefix = "https://github.com/" + Repository + "/releases/download/";
            string zipUrl = null, manifestUrl = null;
            long zipSize = 0;
            // Listen kommen je nach Serializer als ArrayList oder object[] an
            if (data.TryGetValue("assets", out value) && value is System.Collections.IEnumerable && !(value is string))
            {
                foreach (object item in (System.Collections.IEnumerable)value)
                {
                    Dictionary<string, object> asset = item as Dictionary<string, object>;
                    if (asset == null || !asset.ContainsKey("name") || !asset.ContainsKey("browser_download_url")) continue;
                    string name = Convert.ToString(asset["name"]);
                    string url = Convert.ToString(asset["browser_download_url"]);
                    if (url == null || !url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(name, wanted, StringComparison.Ordinal))
                    {
                        zipUrl = url;
                        object size;
                        if (asset.TryGetValue("size", out size) && size != null)
                            try { zipSize = Convert.ToInt64(size, System.Globalization.CultureInfo.InvariantCulture); } catch { zipSize = 0; }
                    }
                    else if (string.Equals(name, wantedManifest, StringComparison.Ordinal)) manifestUrl = url;
                }
            }
            if (zipUrl == null)
            {
                info.Problem = NoZip;
                return info; // nur die Release-Seite
            }
            // Die Prüfsumme kommt nur aus dem signierten Manifest, nicht von GitHub: Wer das Release austauscht, kann ohne
            // den privaten Schlüssel keine passende Signatur erzeugen.
            if (manifestUrl == null)
            {
                info.Problem = L.T("Nicht signiert.");
                info.ProblemDetail = "Im Release fehlt die Signatur (" + wantedManifest + "). Monitor Dimmer installiert nur signierte Updates.";
                return info;
            }
            byte[] manifest;
            try { manifest = DownloadSmall(manifestUrl, 8192); }
            catch (Exception ex)
            {
                info.Problem = L.T("Signatur nicht lesbar.");
                info.ProblemDetail = "Die Signatur konnte nicht geladen werden: " + ex.Message;
                return info;
            }
            string sha, detail;
            string problem = CheckManifest(manifest, info.Version, out sha, out detail);
            if (problem != null)
            {
                info.Problem = problem;
                info.ProblemDetail = detail;
                return info;
            }
            info.ZipUrl = zipUrl;
            info.ZipSize = zipSize;
            info.Sha256 = sha;
            info.Manifest = manifest;
            return info;
        }

        /// <summary>true, wenn remote neuer ist als die laufende Version.</summary>
        public static bool IsNewer(string remote)
        {
            Version a, b;
            if (!System.Version.TryParse(remote, out a) || !System.Version.TryParse(AppInfo.Version, out b)) return false;
            return a > b;
        }

        // ------------------------------------------------------------------ Signatur

        // Öffentliche Schlüssel (RSA 3072) des Herausgebers: Haupt- und Reserveschlüssel (für alle eigenen Programme gleich).
        // Signiert wird mit dem Hauptschlüssel; der Reserveschlüssel ersetzt ihn, falls er verloren geht.
        const string MainKey = "<RSAKeyValue><Modulus>tLtylaHt5SgGCrTrEaM0H3Z/UqIQWSL2c3rCpuhZEYnCyJVDIYFCNuLbZ2OeapsJgCttOnwv5djvmpHTcGV6DeFM059O699xepTE0QWKYYM69sCFG4gunH2xh39bM20q9qWbui1Fyy+nN4cqzy26eR7tzXyClAJSS1zCKBuoF1uAtt2c1f1fcCHXdHsjWXZA6Z8OZeiIOizYSfiVHNIJFr8kSFQfnGRaygwp2ta27Hv0z0oKM6Zrvld/vXkgL2um7X1+GV24IzIVT7J8nxmar//yPoc6ugYhgcLjUMBgjwe/5m4REJQFWwntMF1uj5Jf+ehBFZS87kGtSvTykh7mea71JMdLpvAuhicMaP4T8Fr1uTYCPKR4cuiRI+6uogKVOZN23BuZS5iBj1zZkcmopNOXbQupsOkYp2QwejMHoEV7cEc71ZlRqqJed0vBqO8B5H21mrBGJm3kKHxa2QFzY5BZY7ZcC4EG2TZIkC8eZRNUXXmZOdAWGR+aPKeJg7DZ</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
        const string ReserveKey = "<RSAKeyValue><Modulus>zY/NkGbkd4IZHMMuGty2WLmQ0hm6lEZBql2v84BPf3NT+rpenfLK0kk7aKfRXgFS1G8tz+tHHd58GhioFFhnXN2syFTUus7u5csblitORGoNjTf9Rlicxw6Ut3hX7tkn2u+2PRKE5xOOL+epZV1YvBgr/W67WTt5RZEyfA0Vgn8llhrXaSD32iVNEzkeY5yy1bvQAmoxAk3KjNcD8Uuia9XP9qs/orDO0giIj/xsfY2D7qp/rkhSaIOnt/+gRWHbjhC/PGPga3dmcIMC1C3X0Z/meg6XgI+zWeXOOxFe8jCVRlaeGDoRJlJJGvg6uzIJlLCQeNxnSEufZCD10e+ex2xx75Gp3bqCvBvr49VXEC+pLxQteQMj2V5tuhq23MtIeSV0huaKZ1SPm1kxFjG5vj/11bo2VCkcx9dhfEBDdsucJqdUecbLJp58Y6smM2Ah4Qh7nILSNHHcpWey100qMN3WdwXsfzPVuRtD1c16KgC3TQIov2/2fGQGUxn1Awox</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        static readonly string[] ManifestKeys = { "Programm", "Version", "Datei", "SHA256", "Schluessel", "Erstellt" };

        /// <summary>
        /// Manifest prüfen (UTF-8, LF, feste Reihenfolge, letzte Zeile „Signatur=“ mit RSA-SHA256/PKCS#1 v1.5 über alle
        /// Bytes davor). Rückgabe: null = gültig (dann sha gesetzt), sonst Kurzmeldung; detail erklärt sie.
        /// </summary>
        public static string CheckManifest(byte[] data, string version, out string sha, out string detail)
        {
            sha = null;
            detail = null;
            string Invalid = L.T("Signatur ungültig.");
            byte[] marker = Encoding.ASCII.GetBytes("\nSignatur=");
            int at = IndexOf(data, marker);
            if (at < 0) { detail = "Im Manifest fehlt die Zeile „Signatur=“."; return Invalid; }
            byte[] signed = new byte[at + 1];
            Array.Copy(data, signed, signed.Length);
            byte[] signature;
            try
            {
                string text = Encoding.ASCII.GetString(data, at + marker.Length, data.Length - at - marker.Length).Trim();
                signature = Convert.FromBase64String(text);
            }
            catch { detail = "Die Signatur im Manifest ist nicht lesbar."; return Invalid; }
            string[] lines;
            try { lines = new UTF8Encoding(false, true).GetString(signed).Split('\n'); }
            catch { detail = "Das Manifest ist kein gültiger UTF-8-Text."; return Invalid; }
            if (lines.Length != ManifestKeys.Length + 1 || lines[ManifestKeys.Length].Length != 0)
            {
                detail = "Das Manifest hat nicht den erwarteten Aufbau.";
                return Invalid;
            }
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < ManifestKeys.Length; i++)
            {
                if (!lines[i].StartsWith(ManifestKeys[i] + "=", StringComparison.Ordinal))
                {
                    detail = "Im Manifest fehlt oder steht falsch: " + ManifestKeys[i] + ".";
                    return Invalid;
                }
                values[ManifestKeys[i]] = lines[i].Substring(ManifestKeys[i].Length + 1);
            }
            string keyName = values["Schluessel"];
            string keyXml = keyName == "Haupt" ? MainKey : keyName == "Reserve" ? ReserveKey : null;
            if (keyXml == null) { detail = "Unbekannter Schlüssel im Manifest: " + keyName; return Invalid; }
            bool ok;
            try
            {
                // PROV_RSA_AES (24): RSA mit SHA-256 auch unter .NET 4
                using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider(new CspParameters(24)))
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.FromXmlString(keyXml);
                    ok = rsa.VerifyData(signed, "SHA256", signature);
                }
            }
            catch (Exception ex) { detail = "Die Signatur konnte nicht geprüft werden: " + ex.Message; return Invalid; }
            if (!ok)
            {
                detail = "Die Signatur passt nicht zum " + (keyName == "Haupt" ? "Haupt" : "Reserve") +
                         "schlüssel. Das Release wurde nicht vom Herausgeber signiert oder nachträglich verändert.";
                return Invalid;
            }
            // gültig signiert: Inhalt muss genau zu diesem Programm und dieser Version passen
            if (values["Programm"] != "Monitor Dimmer") { detail = "Das Manifest gehört zu „" + values["Programm"] + "“, nicht zu Monitor Dimmer."; return Invalid; }
            if (values["Version"] != version) { detail = "Das Manifest nennt Version " + values["Version"] + ", das Release " + version + "."; return Invalid; }
            if (values["Datei"] != AssetName(version)) { detail = "Das Manifest nennt die Datei „" + values["Datei"] + "“."; return Invalid; }
            if (!Rx(values["SHA256"], "^[0-9a-f]{64}$")) { detail = "Die Prüfsumme im Manifest ist ungültig."; return Invalid; }
            sha = values["SHA256"].ToUpperInvariant();
            return null;
        }

        static int IndexOf(byte[] data, byte[] pattern)
        {
            for (int i = 0; i + pattern.Length <= data.Length; i++)
            {
                int j = 0;
                while (j < pattern.Length && data[i + j] == pattern[j]) j++;
                if (j == pattern.Length) return i;
            }
            return -1;
        }

        /// <summary>Höchstgröße des ZIP (auch wenn GitHub mehr angibt).</summary>
        const long MaxZip = 64L * 1024 * 1024;

        /// <summary>Stream lesen, höchstens max Bytes – sonst Abbruch.</summary>
        static byte[] ReadLimited(Stream stream, int max)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buffer = new byte[8192];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ms.Write(buffer, 0, n);
                    if (ms.Length > max) throw new Exception(L.T("Antwort zu groß."));
                }
                return ms.ToArray();
            }
        }

        /// <summary>Datei laden und beim Lesen auf max Bytes begrenzen (danach Abbruch, Datei weg).</summary>
        static void DownloadLimited(string url, string file, long max, Action<int> progress)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = UserAgent;
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            bool ok = false;
            try
            {
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.ContentLength > max) throw new Exception(L.T("Das Update ist größer als erwartet."));
                    long expected = response.ContentLength > 0 ? response.ContentLength : max;
                    using (Stream stream = response.GetResponseStream())
                    using (FileStream fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
                    {
                        byte[] buffer = new byte[81920];
                        long total = 0;
                        int n, last = -1;
                        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            total += n;
                            if (total > max) throw new Exception(L.T("Das Update ist größer als erwartet."));
                            fs.Write(buffer, 0, n);
                            int percent = (int)Math.Min(100, total * 100 / Math.Max(1, expected));
                            if (progress != null && percent != last) { last = percent; progress(percent); }
                        }
                    }
                }
                ok = true;
            }
            finally
            {
                if (!ok) try { File.Delete(file); } catch { }
            }
        }

        /// <summary>Kleine Datei laden (höchstens max Bytes).</summary>
        static byte[] DownloadSmall(string url, int max)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = UserAgent;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            using (Stream stream = response.GetResponseStream())
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buffer = new byte[4096];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ms.Write(buffer, 0, n);
                    if (ms.Length > max) throw new Exception(L.T("Die Datei ist zu groß."));
                }
                return ms.ToArray();
            }
        }

        // ------------------------------------------------------------------ Installation
        // Vorlage: Dock Pilot 1.73 (nach RDP Pilot 1.57: Journalformat 2, Ergebnis je Versuch, Ablauf mit Rechteerhöhung,
        // gemeinsame Sperre, Schutzprüfung). Abweichung Monitor Dimmer (Globale Richtlinien › Selbst-Update, Schritt 1): Läuft
        // Monitor Dimmer selbst mit Administratorrechten („Immer als Administrator starten“), wird trotzdem aktualisiert –
        // immer über den geschützten Arbeitsordner unter ProgramData, und Monitor Dimmer startet danach wieder als Administrator.
        // Skript und Neustarthelfer startet es dann direkt (ohne runas) und spricht mit dem Helfer über eine Pipe statt über
        // Dateien im Temp-Ordner, damit nichts mit Adminrechten in benutzerbeschreibbare Pfade schreibt.

        /// <summary>
        /// Warum gerade nicht installiert wird (null = möglich). Liest nur und löscht nichts:
        /// - im Projektordner (Erstellen.bat neben der EXE) entsteht die EXE beim Bauen
        /// - ein früheres Update wurde nicht abgeschlossen (PendingText): erst wiederherstellen (OfferRepair)
        /// </summary>
        public static string InstallBlocker()
        {
            if (InProjectFolder)
                return L.T("Im Projektordner (mit Erstellen.bat) wird nicht automatisch aktualisiert – dort entsteht die EXE beim Erstellen.");
            if (PendingRestore() != null) return PendingText;
            return null;
        }

        /// <summary>Kann dieses Release direkt installiert werden (gültig signiert, ZIP vorhanden, nichts blockiert)?</summary>
        public static bool CanInstall(ReleaseInfo r)
        {
            return r != null && r.Problem == null && !string.IsNullOrEmpty(r.ZipUrl) && !string.IsNullOrEmpty(r.Sha256) && r.Manifest != null && InstallBlocker() == null;
        }

        /// <summary>Ein früheres Update wurde nicht abgeschlossen – „Jetzt aktualisieren“ bietet dann die Wiederherstellung an.</summary>
        public static bool RepairPending { get { return !InProjectFolder && InstallBlocker() == PendingText; } }

        /// <summary>Läuft die EXE im Projektordner (Erstellen.bat daneben)? Dort entsteht sie beim Bauen.</summary>
        static bool InProjectFolder
        {
            get { return File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Erstellen.bat")); }
        }

        /// <summary>Schreibprobe mit Zufallsnamen, CreateNew und DeleteOnClose: berührt nie eine vorhandene Datei.</summary>
        static bool CanWrite(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".schreibprobe-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch { return false; }
        }

        // Ergebnis bis 2.75: eine gemeinsame Datei (nur noch, wenn ein altes Skript die neue EXE startet oder eine
        // Wiederherstellung eine ältere EXE zurückbringt). Ab 2.81 je Installationsziel und Versuch eine eigene Datei;
        // die Versuchskennung (32 Hex-Zeichen) gibt der Neustart mit --nach-update weiter. Mit Administratorrechten steht
        // das Ergebnis im geschützten Arbeitsordner, der die Versuchskennung im Namen trägt.
        static string LogFor(string attemptId) { return Path.Combine(Autostart.IsElevated ? PrepFolder(attemptId) : Folder, "Update-" + TargetId + "-" + attemptId + ".log"); }
        // Startbestätigung für den Neustarthelfer (Prozess-ID des erhöhten Skripts oder „ABBRUCH“), Bereitschaft des
        // Helfers, Empfangsbestätigung und Freigabe für das erhöhte Skript – je Versuch (nur ohne eigene Adminrechte)
        static string StartFileFor(string attemptId) { return Path.Combine(Folder, TargetId + "-" + attemptId + ".start"); }
        static string ReadyFileFor(string attemptId) { return Path.Combine(Folder, TargetId + "-" + attemptId + ".bereit"); }
        static string ReleaseFileFor(string attemptId) { return Path.Combine(Folder, TargetId + "-" + attemptId + ".freigabe"); }
        static string AckFileFor(string attemptId) { return Path.Combine(Folder, TargetId + "-" + attemptId + ".empfangen"); }
        /// <summary>Geschützter Arbeitsordner eines Versuchs unter ProgramData.</summary>
        static string WorkFor(string attemptId)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MonitorDimmer-Update-" + TargetId + "-" + attemptId);
        }

        // --- Vorbereitung mit Administratorrechten (Regel vom 22.12.2026, ab 2.111; Vorbild WindowGrid 1.112) ---
        // Läuft Monitor Dimmer selbst mit Administratorrechten (z. B. Autostart-Aufgabe), schreibt es fürs Update nichts in den
        // Temp-Ordner: Er gehört dem Benutzer und kann umgeleitet sein. Paket, Manifest und Skript liegen dann in einem eigenen
        // Ordner je Versuch direkt unter ProgramData, den nur Administratoren und SYSTEM öffnen können. Der Name darf nicht mit
        // „MonitorDimmer-Update-“ beginnen: Solche Ordner räumt das Update-Skript auf.
        static string PrepPrefix { get { return "MonitorDimmer-Vorbereitung-" + TargetId + "-"; } }

        static string PrepFolder(string attemptId)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), PrepPrefix + attemptId);
        }

        /// <summary>Geschützten Ordner dieses Versuchs anlegen, gleich mit den Rechten.</summary>
        static string CreatePrepFolder(string attemptId)
        {
            var admins = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null);
            var security = new System.Security.AccessControl.DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            security.SetOwner(admins);
            foreach (var sid in new[] { admins, system })
                security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(sid, System.Security.AccessControl.FileSystemRights.FullControl,
                    System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                    System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            string dir = PrepFolder(attemptId);
            if (Directory.Exists(dir) || File.Exists(dir)) throw new IOException(dir);
            Directory.CreateDirectory(dir, security);
            if (!IsProtectedFolder(dir)) throw new IOException(dir);
            return dir;
        }

        static void DeletePrepFolder(string dir)
        {
            try { if (Directory.Exists(dir) && IsProtectedFolder(dir)) Directory.Delete(dir, true); } catch { }
        }

        /// <summary>Mit Administratorrechten: Vorbereitungsordner abgebrochener Versuche nach einem Tag entfernen.</summary>
        static void CleanPrepFolders()
        {
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                foreach (string old in Directory.GetDirectories(root, PrepPrefix + "*"))
                    if (Directory.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) DeletePrepFolder(old);
            }
            catch { }
        }

        /// <summary>Startzeit dieser Instanz (UTC-Ticks): Die Skripte erkennen die alte Instanz an Prozess-ID und Startzeit.</summary>
        static long ProcessStartTicks
        {
            get
            {
                // ab 2.96 über GetProcessTimes wie in den Skripten (Get-PidStartTicks), damit beide Seiten denselben Wert bilden
                long creation, exit, kernel, user;
                try { if (GetProcessTimes(GetCurrentProcess(), out creation, out exit, out kernel, out user) && creation > 0) return DateTime.FromFileTimeUtc(creation).Ticks; }
                catch { }
                return 0;
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);

        /// <summary>Gültige Versuchskennung (32 Hex-Zeichen, klein)?</summary>
        public static bool IsAttemptId(string id)
        {
            return id != null && Rx(id, "^[0-9a-f]{32}$");
        }

        static int busy;
        public static string Running { get { return L.T("Ein Update läuft bereits."); } }

        /// <summary>
        /// Wird unmittelbar vor dem Start des Update-Skripts aufgerufen (im Hintergrund); false = es läuft noch
        /// Hintergrundarbeit, das Update wird verschoben (UpdatePostponedException), nichts wurde gestartet.
        /// </summary>
        public static Func<bool> BeforeStart;

        /// <summary>Läuft gerade ein Update (in diesem Programm oder als Skript nach einem früheren Start)?</summary>
        public static bool Busy { get { return busy != 0 || ScriptRunning(); } }

        static string ExeDirectory { get { return Path.GetDirectoryName(Application.ExecutablePath); } }

        /// <summary>Kennung des Installationsziels (24 Zeichen der SHA-256 des Programmordners) für Sperre und Arbeitsordner.</summary>
        static string TargetId
        {
            get
            {
                string dir = Path.GetFullPath(ExeDirectory).TrimEnd('\\').ToUpperInvariant();
                using (SHA256 sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(dir))).Replace("-", "").Substring(0, 24);
            }
        }

        /// <summary>
        /// Sperre, die Update- und Reparatur-Skript bis zum Ende des Dateiaustauschs bzw. der Rücksicherung halten:
        /// sitzungsübergreifend und je Installationsziel. Monitor Dimmer hält sie selbst nur kurz zum Aufräumen.
        /// </summary>
        static string LockName { get { return @"Global\MonitorDimmer-Update-" + TargetId; } }

        static bool ScriptRunning()
        {
            try
            {
                Mutex m;
                if (!Mutex.TryOpenExisting(LockName, out m)) return false;
                m.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; } // vom Skript mit Administratorrechten oder aus einem anderen Konto angelegt
            catch { return false; }
        }

        /// <summary>
        /// ZIP herunterladen, Prüfsumme aus dem signierten Manifest kontrollieren und das Update-Skript starten. Das Skript
        /// wartet, bis Monitor Dimmer beendet ist prüft Signatur und
        /// Prüfsumme selbst noch einmal, ersetzt EXE und Liesmich (atomar über Hilfsdateien, mit Journal) und startet
        /// Monitor Dimmer neu. Danach muss der Aufrufer das Programm beenden.
        /// </summary>
        /// <param name="tray">nach dem Update wieder unsichtbar im Infobereich starten (Fenster war zu)</param>
        public static void Install(ReleaseInfo release, bool tray)
        {
            // nur ein Update zur Zeit: von Hand und automatisch teilen sich diese Sperre; sie bleibt nach dem Start des
            // Skripts gesetzt, weil sich Monitor Dimmer danach beendet. Blockiert (im Hintergrund aufrufen).
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) throw new Exception(Running);
            bool started = false;
            try
            {
                InstallLocked(release, null, tray);
                started = true;
            }
            finally
            {
                if (!started) Interlocked.Exchange(ref busy, 0);
            }
        }

        static void InstallLocked(ReleaseInfo release, Action<int> progress, bool tray)
        {
            if (release.Problem != null) throw Brief(release.Problem, release.ProblemDetail);
            if (string.IsNullOrEmpty(release.ZipUrl) || string.IsNullOrEmpty(release.Sha256) || release.Manifest == null) throw new Exception(NoZip);
            string blocker = InstallBlocker();
            if (blocker != null) throw new Exception(blocker);
            if (ScriptRunning()) throw new Exception(Running);
            PrepareTls();
            bool admin = Autostart.IsElevated;
            if (!admin) Directory.CreateDirectory(Folder);
            // Aufräumen nur unter der Sperre des Installationsziels; ist sie belegt, läuft gerade ein Update
            if (!WithTargetLock(CleanupLocked)) throw new Exception(Running);
            if (PendingRestore() != null) throw new Exception(PendingText);
            // eigener Arbeitsordner je Versuch; der Name beginnt mit der Zielkennung, damit die Sperrprüfung nur Ordner
            // dieses Installationsziels betrachtet
            string attemptId = Guid.NewGuid().ToString("N");
            string attempt = admin ? CreatePrepFolder(attemptId) : Path.Combine(Folder, TargetId + "-" + attemptId);
            if (!admin) Directory.CreateDirectory(attempt);
            string zip = Path.Combine(attempt, AssetName(release.Version));
            // Download begrenzen: höchstens die von GitHub genannte Größe, in jedem Fall höchstens 64 MB
            long limit = MaxZip;
            if (release.ZipSize > 0)
            {
                if (release.ZipSize > MaxZip) throw new Exception(L.T("Das Update ist ungewöhnlich groß und wird nicht geladen."));
                limit = release.ZipSize;
            }
            DownloadLimited(release.ZipUrl, zip, limit, progress);
            long zipLength = new FileInfo(zip).Length;
            if (release.ZipSize > 0 && zipLength != release.ZipSize)
            {
                try { File.Delete(zip); } catch { }
                throw new Exception(L.T("Download unvollständig."));
            }
            string hash = Sha256Of(zip);
            if (!string.Equals(hash, release.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(zip); } catch { }
                throw Brief(L.T("Download beschädigt."), "Die Prüfsumme (SHA-256) der heruntergeladenen Datei stimmt nicht mit dem signierten Manifest überein.\r\n" +
                                                    "Erwartet: " + release.Sha256 + "\r\nErhalten: " + hash);
            }
            string logFile = LogFor(attemptId);
            string exe = Application.ExecutablePath;
            // Mit Administratorrechten (Programmordner ohne Schreibrechte oder Monitor Dimmer läuft selbst als Administrator):
            // eigener Arbeitsordner unter ProgramData, den das Skript nur für Administratoren beschreibbar anlegt.
            bool elevated = admin || !CanWrite(Path.GetDirectoryName(exe));
            string work = elevated ? WorkFor(attemptId) : attempt;
            int pid = Process.GetCurrentProcess().Id;
            // Manifest neben das ZIP legen: Das Skript prüft die Signatur selbst und nimmt die Prüfsumme nur daraus
            string manifestFile = Path.Combine(attempt, ManifestName(release.Version));
            SafeFile.WriteBytes(manifestFile, release.Manifest);
            StringBuilder vars = new StringBuilder();
            vars.Append("$ProcessId = ").Append(pid).Append("\n");
            Var(vars, "Zip", zip);
            vars.Append("$ZipSize = ").Append(zipLength).Append("\n");
            Var(vars, "Manifest", manifestFile);
            Var(vars, "Exe", exe);
            Var(vars, "Version", release.Version);
            Var(vars, "Sha256", release.Sha256.ToUpperInvariant());
            Var(vars, "AssetName", AssetName(release.Version));
            Var(vars, "MainKey", MainKey);
            Var(vars, "ReserveKey", ReserveKey);
            Var(vars, "LockName", LockName);
            Var(vars, "TargetId", TargetId);
            Var(vars, "TempRoot", Folder);
            Var(vars, "Log", logFile);
            vars.Append("$LegacyFallback = $false\n");
            Var(vars, "AttemptId", attemptId);
            Var(vars, "ReleaseId", attemptId);
            Var(vars, "ReleaseFile", elevated && !admin ? ReleaseFileFor(attemptId) : "");
            vars.Append("$ParentAdmin = $").Append(admin ? "true" : "false").Append("\n");
            vars.Append("$ProcessStart = ").Append(ProcessStartTicks).Append("\n");
            Var(vars, "Work", work);
            Var(vars, "ExeName", ExeName);
            Var(vars, "ManualName", ManualName);
            Var(vars, "ManualEnName", ManualEnName);
            vars.Append("$Elevated = $").Append(elevated ? "true" : "false").Append("\n");
            vars.Append("$Tray = $").Append(tray ? "true" : "false").Append("\n");
            // Skript als Datei im Arbeitsordner, auf der Befehlszeile nur Lader, Werte und SHA-256 des Skripts: Der Lader
            // liest die Datei einmal in den Speicher, prüft die Prüfsumme und führt genau diese Bytes aus.
            byte[] body = new UTF8Encoding(false).GetBytes(Compact(InstallScript));
            string scriptFile = Path.Combine(attempt, "Update-Skript.txt");
            SafeFile.WriteBytes(scriptFile, body);
            string scriptHash;
            using (SHA256 sha = SHA256.Create()) scriptHash = BitConverter.ToString(sha.ComputeHash(body)).Replace("-", "");
            Var(vars, "ScriptFile", scriptFile);
            Var(vars, "ScriptHash", scriptHash);
            StartTexts(vars);
            // laufende Hintergrundarbeit unmittelbar vor dem Start noch einmal prüfen (danach beendet sich Monitor Dimmer)
            if (BeforeStart != null && !BeforeStart())
            {
                if (admin) DeletePrepFolder(attempt);
                else try { Directory.Delete(attempt, true); } catch { }
                throw new UpdatePostponedException(PostponedText);
            }
            ProcessStartInfo start = PowerShell(vars + InstallLoader);
            if (!elevated)
            {
                Process.Start(start);
                return;
            }
            if (admin) StartAsAdmin(start, pid, attempt, exe, work, attemptId, "Update", tray);
            // Programmordner ohne Schreibrechte (z. B. unter Programme): Skript mit Administratorrechten starten.
            // Zuerst den Neustarthelfer (normale Rechte) – scheitert sein Start, wird nichts Erhöhtes gestartet.
            else StartElevated(start, pid, attempt, exe, work, attemptId, "Update", logFile, tray);
        }

        /// <summary>
        /// Ablauf mit Rechteerhöhung (Monitor Dimmer ohne eigene Adminrechte): 1. Neustarthelfer (normale Rechte) starten und
        /// auf seine Bereitschaft warten, 2. erhöhtes Skript starten, 3. dessen Prozess-ID als Startbestätigung schreiben,
        /// 4. auf die Empfangsbestätigung des Helfers warten (bis dahin bleibt der eigene Handle auf den Prozess offen),
        /// 5. Freigabe für genau diesen Versuch schreiben. Das erhöhte Skript ändert erst nach dem Programmende und nur mit
        /// Freigabe etwas; scheitert ein Schritt, fehlt die Freigabe und es bricht ohne Änderung ab.
        /// </summary>
        static void StartElevated(ProcessStartInfo start, int pid, string attempt, string exe, string work, string attemptId,
                                  string what, string helperLog, bool tray)
        {
            string startFile = StartFileFor(attemptId), readyFile = ReadyFileFor(attemptId);
            string releaseFile = ReleaseFileFor(attemptId), ackFile = AckFileFor(attemptId);
            foreach (string f in new string[] { startFile, readyFile, releaseFile, ackFile }) try { File.Delete(f); } catch { }
            string failed = L.T(what == "Update" ? "Update nicht gestartet: Der Neustart konnte nicht vorbereitet werden. Es wurde nichts verändert." : "Wiederherstellung nicht gestartet: Der Neustart konnte nicht vorbereitet werden. Es wurde nichts verändert.");
            Process helper = StartRestartHelper(pid, attempt, exe, work, attemptId, startFile, readyFile, ackFile, helperLog, tray, false);
            DateTime until = DateTime.UtcNow.AddSeconds(20);
            while (!File.Exists(readyFile))
            {
                bool exited = true;
                try { exited = helper == null || helper.HasExited; } catch { }
                if (exited || DateTime.UtcNow > until)
                {
                    try { if (!exited) helper.Kill(); } catch { }
                    throw new Exception(failed);
                }
                Thread.Sleep(100);
            }
            start.Verb = "runas";
            Process elevatedProcess;
            try { elevatedProcess = Process.Start(start); }
            catch (System.ComponentModel.Win32Exception ex)
            {
                WriteStartFile(startFile, "ABBRUCH");
                if (ex.NativeErrorCode == 1223) throw new Exception(L.T(what == "Update" ? "Update abgebrochen (Administratorrechte nicht erteilt)." : "Wiederherstellung abgebrochen (Administratorrechte nicht erteilt)."));
                throw;
            }
            catch { WriteStartFile(startFile, "ABBRUCH"); throw; }
            int id = 0;
            try { if (elevatedProcess != null) id = elevatedProcess.Id; } catch { }
            if (id <= 0 || !WriteStartFile(startFile, id.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            {
                WriteStartFile(startFile, "ABBRUCH");
                throw new Exception(failed);
            }
            // Zweite Bestätigung: Der Helfer hat die Prozess-ID empfangen und hält einen Handle darauf. Bis dahin bleibt
            // der Handle in elevatedProcess offen, die Prozess-ID kann also nicht neu vergeben werden.
            until = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                string ack = null;
                ack = ReadSmall(ackFile);
                if (ack == id.ToString(System.Globalization.CultureInfo.InvariantCulture)) break;
                bool exited = true;
                try { exited = helper.HasExited; } catch { }
                if (exited || DateTime.UtcNow > until) throw new Exception(failed); // ohne Freigabe: das Skript bricht ohne Änderung ab
                Thread.Sleep(100);
            }
            bool helperGone = true;
            try { helperGone = helper.HasExited; } catch { }
            if (helperGone) throw new Exception(failed);
            // Freigabe zuletzt: fehlt sie, bricht das erhöhte Skript nach dem Programmende ohne Änderung ab
            if (!WriteStartFile(releaseFile, attemptId)) throw new Exception(failed);
            GC.KeepAlive(elevatedProcess);
        }

        /// <summary>
        /// Ablauf, wenn Monitor Dimmer selbst mit Administratorrechten läuft: Neustarthelfer und Skript erben die Rechte (der
        /// Neustart mit Adminrechten ist gewollt). Monitor Dimmer spricht mit dem Helfer über eine Pipe (bereit, Prozess-ID,
        /// Empfang) und schreibt dafür nichts in den Temp-Ordner. Kommt keine Bestätigung, beendet Monitor Dimmer Skript und
        /// Helfer selbst – das Skript ändert ohnehin erst nach dem Programmende etwas.
        /// </summary>
        static void StartAsAdmin(ProcessStartInfo start, int pid, string attempt, string exe, string work, string attemptId,
                                 string what, bool tray)
        {
            string failed = L.T(what == "Update" ? "Update nicht gestartet: Der Neustart konnte nicht vorbereitet werden. Es wurde nichts verändert." : "Wiederherstellung nicht gestartet: Der Neustart konnte nicht vorbereitet werden. Es wurde nichts verändert.");
            Process helper = StartRestartHelper(pid, attempt, exe, work, attemptId, "", "", "", "", tray, true);
            Process script = null;
            bool ok = false;
            try
            {
                if (helper == null || !WaitForLine(helper, "bereit", 20000)) throw new Exception(failed);
                script = Process.Start(start);
                int id = 0;
                try { if (script != null) id = script.Id; } catch { }
                if (id <= 0) throw new Exception(failed);
                string idText = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                helper.StandardInput.WriteLine(idText);
                helper.StandardInput.Flush();
                if (!WaitForLine(helper, "empfangen " + idText, 30000)) throw new Exception(failed);
                try { helper.StandardInput.Close(); } catch { }
                ok = true;
            }
            finally
            {
                if (!ok)
                {
                    try { if (script != null && !script.HasExited) script.Kill(); } catch { }
                    try { if (helper != null && !helper.HasExited) helper.Kill(); } catch { }
                }
            }
            GC.KeepAlive(script);
        }

        /// <summary>
        /// Auf eine bestimmte Zeile vom Neustarthelfer warten, höchstens ms Millisekunden; andere Ausgaben werden
        /// übersprungen. true = Zeile gelesen.
        /// </summary>
        static bool WaitForLine(Process p, string expected, int ms)
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(ms);
            while (true)
            {
                int left = (int)(until - DateTime.UtcNow).TotalMilliseconds;
                if (left <= 0) return false;
                Task<string> read = p.StandardOutput.ReadLineAsync();
                if (!read.Wait(left)) return false;
                if (read.Result == null) return false; // Helfer beendet
                if (read.Result.Trim() == expected) return true;
            }
        }

        /// <summary>
        /// Steuerdatei aus dem Temp-Ordner einmal öffnen und aus demselben Stream höchstens 257 Bytes lesen; mehr als
        /// 256 Bytes oder nicht lesbar = ungültig (null). Nicht erst die Größe prüfen und dann erneut öffnen.
        /// </summary>
        static string ReadSmall(string file)
        {
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var buf = new byte[257];
                    int n = 0, k;
                    while (n < 257 && (k = fs.Read(buf, n, 257 - n)) > 0) n += k;
                    if (n > 256) return null;
                    return Encoding.ASCII.GetString(buf, 0, n).Trim();
                }
            }
            catch { return null; }
        }

        static bool WriteStartFile(string file, string text)
        {
            // Nicht über SafeFile: Dort ist die Datei unter ihrem endgültigen Namen noch einen Moment gesperrt, der Neustarthelfer
            // liest sie aber nur einmal, sobald sie erscheint. Deshalb erst schließen, dann umbenennen (nur ohne Adminrechte
            // genutzt); zufälliger Name, nur neu angelegt (Ausnahme „Startdatei“ der Regel „Eigene Dateien speichern“).
            string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] b = new UTF8Encoding(false).GetBytes(text);
                    fs.Write(b, 0, b.Length);
                }
                if (File.Exists(file)) File.Replace(tmp, file, null);
                else File.Move(tmp, file);
                return true;
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                return false;
            }
        }

        /// <summary>
        /// Neustarthelfer. Ohne eigene Adminrechte läuft er mit normalen Rechten – Monitor Dimmer läuft danach also nicht als
        /// Administrator. Läuft Monitor Dimmer selbst als Administrator (pipe = true), erbt er die Rechte (gewollt): Dann
        /// schreibt und löscht er nichts im Temp-Ordner des Benutzers, das Ergebnis bleibt im geschützten Arbeitsordner; er
        /// übersetzt auch keinen Quelltext (Add-Type), weil das über den Temp-Ordner liefe.
        /// </summary>
        static Process StartRestartHelper(int pid, string attempt, string exe, string work, string attemptId,
                                          string startFile, string readyFile, string ackFile, string log, bool tray, bool pipe)
        {
            StringBuilder r = new StringBuilder();
            r.Append("$ProcessId = ").Append(pid).Append("\n");
            r.Append("$ProcessStart = ").Append(ProcessStartTicks).Append("\n");
            Var(r, "Attempt", attempt); // mit Adminrechten der geschützte Vorbereitungsordner
            Var(r, "Exe", exe);
            Var(r, "Log", log);
            Var(r, "Work", work);
            // Wiederherstellung (attempt leer): die wiederhergestellte EXE kann älter sein; Start-Program prüft ihre Version
            Var(r, "AttemptId", attemptId);
            r.Append("$LegacyFallback = $").Append(string.IsNullOrEmpty(attempt) ? "true" : "false").Append("\n");
            Var(r, "StartFile", startFile);
            StartTexts(r);
            Var(r, "ReadyFile", readyFile);
            Var(r, "AckFile", ackFile);
            r.Append("$UserFiles = $").Append(pipe ? "false" : "true").Append("\n");
            r.Append("$Pipe = $").Append(pipe ? "true" : "false").Append("\n");
            r.Append("$Tray = $").Append(tray ? "true" : "false").Append("\n");
            ProcessStartInfo start = PowerShell(r + RestartScript);
            if (pipe)
            {
                start.UseShellExecute = false;
                start.CreateNoWindow = true;
                start.RedirectStandardInput = true;
                start.RedirectStandardOutput = true;
            }
            return Process.Start(start);
        }

        // ------------------------------------------------------------------ Offene Wiederherstellung

        /// <summary>Merker im Arbeitsordner: Austausch begonnen, aber nicht bestätigt abgeschlossen bzw. zurückgesetzt.</summary>
        const string PendingMarker = "Wiederherstellung-offen";

        /// <summary>Kurzmeldung für Anwender: Ein Update wurde nicht abgeschlossen (Technisches steht im Fehlerprotokoll).</summary>
        public static string PendingText { get { return L.T("Das letzte Update wurde nicht abgeschlossen."); } }

        /// <summary>
        /// Arbeitsordner eines nicht abgeschlossenen Updates für dieses Installationsziel (null = keiner). Nur lesend:
        /// Aufgeräumt wird ausschließlich in CleanupLocked unter der Sperre des Installationsziels.
        /// </summary>
        static string PendingRestore()
        {
            try { foreach (string dir in PendingDirs()) return dir; }
            catch { }
            return null;
        }

        /// <summary>Arbeitsordner mit Merker „Wiederherstellung-offen“ für dieses Ziel (Temp-Ordner und ProgramData).</summary>
        static List<string> PendingDirs()
        {
            List<string> dirs = new List<string>();
            if (Directory.Exists(Folder)) dirs.AddRange(Directory.GetDirectories(Folder, TargetId + "-*"));
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            dirs.AddRange(Directory.GetDirectories(data, "MonitorDimmer-Update-" + TargetId + "-*"));
            return dirs.FindAll(d => File.Exists(Path.Combine(d, PendingMarker)));
        }

        /// <summary>
        /// Sperre des Installationsziels kurz selbst halten (dieselbe Mutex wie Update- und Reparatur-Skript), damit
        /// Aufräumen und Prüfen nie gleichzeitig mit einem laufenden Update oder einer Wiederherstellung geschehen.
        /// false = gerade gesperrt (ein Skript läuft) – dann nichts tun.
        /// </summary>
        static bool WithTargetLock(Action action)
        {
            Mutex m;
            try { m = new Mutex(false, LockName); }
            catch (UnauthorizedAccessException) { return false; } // von einem Skript mit Administratorrechten gehalten
            using (m)
            {
                bool have;
                try { have = m.WaitOne(0); }
                catch (AbandonedMutexException) { have = true; }
                if (!have) return false;
                try { action(); }
                finally { m.ReleaseMutex(); }
                return true;
            }
        }

        /// <summary>Unter der Sperre still aufräumen, was nichts verändert hat (vor jedem Update bzw. jeder Wiederherstellung).</summary>
        public static void QuietCleanup()
        {
            try { WithTargetLock(CleanupLocked); } catch { }
        }

        /// <summary>
        /// Unter der Sperre: Arbeitsordner, bei denen laut Journal nichts zurückzusetzen ist, still entfernen – im
        /// Temp-Ordner immer, unter ProgramData nur mit Administratorrechten und nur in einem nachweislich geschützten,
        /// eigenen Arbeitsordner. Dazu abgebrochene Versuche (älter als ein Tag) im Temp-Ordner.
        /// </summary>
        static void CleanupLocked()
        {
            foreach (string dir in PendingDirs())
            {
                bool temp = dir.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                if (temp && !TempCleanupAllowed(dir)) continue; // nie mit Adminrechten, nur lokal ohne Umleitung
                if (!temp && !(Autostart.IsElevated && IsProtectedWork(dir))) continue;
                if (!NothingToRestore(dir)) continue;
                try
                {
                    Directory.Delete(dir, true);
                    ErrorLog("Nicht abgeschlossenes Update aufgeräumt, es war nichts zurückzusetzen: " + dir);
                }
                catch { }
            }
            if (Autostart.IsElevated) CleanPrepFolders();
            if (Directory.Exists(Folder) && TempCleanupAllowed(Folder)) CleanOldAttempts();
        }

        /// <summary>
        /// Aufräumen im Temp-Ordner (globale Vorgabe „Automatische Dateizugriffe“, Vorbild RDP Pilot, SafeToTouch): nie mit
        /// Adminrechten (der Temp-Ordner gehört dem Benutzer und könnte umgelenkt sein) und nur für lokale Pfade ohne
        /// Umleitung (kein Reparse Point, kein OneDrive, kein Netzwerk). Im Zweifel nein.
        /// </summary>
        static bool TempCleanupAllowed(string path)
        {
            if (Autostart.IsElevated) return false;
            bool missing;
            return ActionSeal.SafeToTouch(path, out missing) && !missing;
        }

        /// <summary>
        /// Geschützter Arbeitsordner eines Updates für dieses Ziel: direkt unter ProgramData, Name mit eigener TargetId,
        /// keine Verknüpfung, Besitzer Administratoren oder SYSTEM.
        /// </summary>
        static bool IsProtectedWork(string dir)
        {
            try
            {
                string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (!string.Equals(Path.GetDirectoryName(dir), data, StringComparison.OrdinalIgnoreCase)) return false;
                if (!Rx(Path.GetFileName(dir), "^MonitorDimmer-Update-" + TargetId + "-[0-9a-f]{32}$")) return false;
                return IsProtectedFolder(dir);
            }
            catch { return false; }
        }

        /// <summary>Keine Verknüpfung und Besitzer Administratoren oder SYSTEM? (Unter ProgramData darf jeder Ordner anlegen.)</summary>
        static bool IsProtectedFolder(string dir)
        {
            DirectoryInfo di = new DirectoryInfo(dir);
            if ((di.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            System.Security.Principal.SecurityIdentifier owner = (System.Security.Principal.SecurityIdentifier)
                di.GetAccessControl(System.Security.AccessControl.AccessControlSections.Owner).GetOwner(typeof(System.Security.Principal.SecurityIdentifier));
            return owner.IsWellKnown(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid) ||
                   owner.IsWellKnown(System.Security.Principal.WellKnownSidType.LocalSystemSid);
        }

        /// <summary>„Vorher“-Eintrag im Wiederherstellungsjournal.</summary>
        sealed class JournalEntry { public string N, Kind, Dst, Hash, Tmp; }

        // Formate des Wiederherstellungsjournals – beide werden ausdrücklich unterschieden, alles andere gilt als
        // unbekannt (Ordner und Sicherungen bleiben erhalten):
        // - Format 2 (ab 2.81): Merker „Journalformat 2“ + Alt-Ordner; Journal mit Formatzeile, „Geplant 1..n“, „Bereit“,
        //   Sicherungen mit SHA-256, „Ersetzt k“ direkt nach „Vorher k“ (Pflicht). Journal entsteht vor dem Merker.
        // - Format 2.75: Merker nur Alt-Ordner; Journal (Titel „Monitor-Dimmer-Update …“) ohne „Bereit“, Sicherungen ohne
        //   Prüfsumme, „Ersetzt“ kann fehlen. Der Merker entstand vor dem Journal. Mit Administratorrechten wird es nicht
        //   wiederhergestellt (Prüfsumme Pflicht), nur still aufgeräumt, wenn nichts verändert wurde.
        // Fehlt das Journal, ist der Stand ungeklärt.
        const string JournalFormat = "Journalformat 2";
        enum MarkerKind { Unknown, Legacy, Format2 }

        /// <summary>Merker lesen: Format 2 = „Journalformat 2“ + Alt-Ordner; alter Aufbau = nur der Alt-Ordner; sonst Unknown.</summary>
        static MarkerKind ReadMarker(string dir)
        {
            try
            {
                string marker = Path.Combine(dir, PendingMarker);
                string[] raw = SafeIo.ReadLines(marker, 4096, Encoding.UTF8); // einmal öffnen, Grenze beim Lesen
                if (raw == null) return MarkerKind.Unknown;
                List<string> lines = new List<string>();
                foreach (string l in raw)
                {
                    string t = l.Trim().TrimStart('﻿');
                    if (t.Length > 0) lines.Add(t);
                }
                string alt = Path.Combine(dir, "Alt");
                if (lines.Count == 2 && lines[0] == JournalFormat && string.Equals(lines[1], alt, StringComparison.OrdinalIgnoreCase)) return MarkerKind.Format2;
                if (lines.Count == 1 && string.Equals(lines[0], alt, StringComparison.OrdinalIgnoreCase)) return MarkerKind.Legacy;
            }
            catch { }
            return MarkerKind.Unknown;
        }

        /// <summary>
        /// Journal streng prüfen – dieselben Regeln wie im Reparatur-Skript. false = Stand ungeklärt (nichts aufräumen,
        /// Wiederherstellung endet mit OFFEN). Bei true enthält entries alle „Vorher“-Einträge in Reihenfolge.
        /// </summary>
        /// <summary>Journal ohne Prüfsummen (Format 2.75) bzw. eine Sicherung ohne SHA-256?</summary>
        static bool LacksHashes(string dir)
        {
            try
            {
                List<JournalEntry> entries;
                if (!ReadJournal(dir, out entries)) return ReadMarker(dir) == MarkerKind.Legacy;
                return entries.Exists(e => e.Kind == "Sicherung" && string.IsNullOrEmpty(e.Hash));
            }
            catch { return false; }
        }

        /// <summary>Zeitlimit für Regex-Abgleiche auf fremden Daten (Journal, Manifest, Ordnernamen).</summary>
        static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(250);

        /// <summary>Regex mit Zeitlimit; eine Zeitüberschreitung gilt als „passt nicht“ (nicht eindeutig prüfbar).</summary>
        static bool Rx(string input, string pattern)
        {
            try { return Regex.IsMatch(input ?? "", pattern, RegexOptions.None, RxTimeout); }
            catch (RegexMatchTimeoutException) { return false; }
        }

        /// <summary>Journal lesen; eine Zeitüberschreitung beim Prüfen gilt als ungeklärt (wie ein unlesbares Journal).</summary>
        static bool ReadJournal(string dir, out List<JournalEntry> entries)
        {
            try { return ReadJournalCore(dir, out entries); }
            catch (RegexMatchTimeoutException) { entries = null; return false; }
        }

        static bool ReadJournalCore(string dir, out List<JournalEntry> entries)
        {
            entries = null;
            string exe = Application.ExecutablePath;
            string manual = Path.Combine(Path.GetDirectoryName(exe), ManualName);
            string manualEn = Path.Combine(Path.GetDirectoryName(exe), ManualEnName);
            Func<string, bool> allowed = d => string.Equals(d, exe, StringComparison.OrdinalIgnoreCase) || string.Equals(d, manual, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d, manualEn, StringComparison.OrdinalIgnoreCase);
            MarkerKind kind = ReadMarker(dir);
            if (kind == MarkerKind.Unknown) return false;
            string journal = Path.Combine(dir, "Wiederherstellung.txt");
            if (!File.Exists(journal)) return false;
            string[] lines = SafeIo.ReadLines(journal, 64 * 1024, Encoding.UTF8); // einmal öffnen, Grenze beim Lesen
            if (lines == null || lines.Length < 2 || !(lines[0].StartsWith("Monitor Dimmer ", StringComparison.Ordinal) || lines[0].StartsWith("Monitor-Dimmer-Update ", StringComparison.Ordinal)) ||
                !lines[0].EndsWith(" - Wiederherstellungsjournal", StringComparison.Ordinal)) return false;
            bool format2 = kind == MarkerKind.Format2;
            bool formatReady = !format2 && Array.IndexOf(lines, "Bereit") >= 0;
            bool withHash = format2 || formatReady;
            List<string> planned = new List<string>();
            List<JournalEntry> list = new List<JournalEntry>();
            int i = 1;
            if (format2)
            {
                if (lines[1] != JournalFormat) return false;
                i = 2;
            }
            // Erklärtext bis zur ersten Zeile mit Schlüsselwort
            string first = format2 ? "Geplant " : formatReady ? "Bereit" : "Vorher ";
            while (i < lines.Length && !lines[i].StartsWith(first, StringComparison.Ordinal))
            {
                if (IsJournalKeyword(lines[i])) return false;
                i++;
            }
            if (format2)
            {
                for (; i < lines.Length && lines[i].StartsWith("Geplant ", StringComparison.Ordinal); i++)
                {
                    Match g = Regex.Match(lines[i], @"^Geplant (\d+): Ziel: (.+)$", RegexOptions.None, RxTimeout);
                    if (!g.Success || g.Groups[1].Value != (planned.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) || !allowed(g.Groups[2].Value)) return false;
                    string p = g.Groups[2].Value;
                    if (planned.Exists(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase))) return false;
                    planned.Add(p);
                }
                if (planned.Count == 0) return false;
            }
            if (withHash)
            {
                if (i >= lines.Length || lines[i] != "Bereit") return false;
                i++;
            }
            bool replacedLast = true;
            for (; i < lines.Length; i++)
            {
                string line = lines[i];
                Match e = Regex.Match(line, @"^Ersetzt (\d+)$", RegexOptions.None, RxTimeout);
                if (e.Success)
                {
                    if (list.Count == 0 || replacedLast || e.Groups[1].Value != list[list.Count - 1].N) return false;
                    replacedLast = true;
                    continue;
                }
                Match m = withHash
                    ? Regex.Match(line, @"^Vorher (\d+): (Sicherung|Neu) \| Ziel: ([^|]+?)(?: \| Sicherungsdatei: [^|]+? \| SHA256: ([0-9A-F]{64}))? \| Hilfsdatei: ([^|]+)$", RegexOptions.None, RxTimeout)
                    : Regex.Match(line, @"^Vorher (\d+): (Sicherung|Neu) \| Ziel: ([^|]+?)()(?: \| Sicherungsdatei: [^|]+?)? \| Hilfsdatei: ([^|]+)$", RegexOptions.None, RxTimeout);
                if (!m.Success) return false;
                JournalEntry entry = new JournalEntry();
                entry.N = m.Groups[1].Value; entry.Kind = m.Groups[2].Value; entry.Dst = m.Groups[3].Value;
                entry.Hash = m.Groups[4].Value; entry.Tmp = m.Groups[5].Value;
                // fortlaufend ab 1; nur im Format 2 muss die vorige Datei bestätigt sein („Ersetzt“ wird dort mit Abbruch
                // bei Fehler geschrieben, eine fehlende Zeile bedeutet also ein beschädigtes Journal)
                if (entry.N != (list.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) || (format2 && list.Count > 0 && !replacedLast) || !allowed(entry.Dst)) return false;
                if (withHash)
                {
                    if (entry.Kind == "Sicherung" && entry.Hash.Length == 0) return false;
                    if (entry.Kind == "Neu" && line.Contains(" | Sicherungsdatei: ")) return false;
                }
                if (format2 && (list.Count >= planned.Count || !string.Equals(planned[list.Count], entry.Dst, StringComparison.OrdinalIgnoreCase))) return false;
                // je Ziel höchstens eine „Vorher“-Zeile; ein doppeltes Ziel macht das Journal widersprüchlich
                if (list.Exists(x => string.Equals(x.Dst, entry.Dst, StringComparison.OrdinalIgnoreCase))) return false;
                list.Add(entry);
                replacedLast = false;
            }
            entries = list;
            return true;
        }

        static bool IsJournalKeyword(string line)
        {
            return line == "Bereit" || line == JournalFormat || line.StartsWith("Geplant ", StringComparison.Ordinal) ||
                   line.StartsWith("Vorher ", StringComparison.Ordinal) || line.StartsWith("Ersetzt ", StringComparison.Ordinal);
        }

        /// <summary>
        /// true, wenn das Journal die strenge Prüfung besteht und jede eingetragene Datei noch der Sicherung entspricht
        /// bzw. bei „Neu“ nicht vorhanden ist (das Update hat dann nichts verändert). Übrig gebliebene Hilfsdateien werden
        /// erst danach entfernt. Im Zweifel bleibt der Arbeitsordner erhalten.
        /// </summary>
        static bool NothingToRestore(string dir)
        {
            try
            {
                string target = ExeDirectory;
                List<JournalEntry> entries;
                if (!ReadJournal(dir, out entries)) return false;
                foreach (JournalEntry e in entries)
                {
                    if (e.Kind == "Sicherung")
                    {
                        string bak = Path.Combine(Path.Combine(dir, "Alt"), e.N);
                        // Stromausfall zwischen Kopie und Umbenennen: .teil nur mit Prüfsumme aus dem Journal (unten verglichen)
                        if (!File.Exists(bak) && e.Hash.Length > 0 && File.Exists(bak + ".teil")) bak += ".teil";
                        if (!File.Exists(bak) || !File.Exists(e.Dst)) return false;
                        string hash = Sha256Of(bak);
                        if ((e.Hash.Length > 0 && hash != e.Hash) || hash != Sha256Of(e.Dst)) return false;
                    }
                    else if (File.Exists(e.Dst)) return false;
                }
                foreach (JournalEntry e in entries)
                    // Hilfsdatei nur im Programmordner und mit dem erwarteten Namen entfernen
                    if (string.Equals(Path.GetDirectoryName(e.Tmp), target, StringComparison.OrdinalIgnoreCase) &&
                        Path.GetFileName(e.Tmp).StartsWith("." + Path.GetFileName(e.Dst) + ".update-", StringComparison.OrdinalIgnoreCase))
                        try { if (File.Exists(e.Tmp)) File.Delete(e.Tmp); } catch { }
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Nicht abgeschlossenes Update: nachfragen und die vorherige Version wiederherstellen (Monitor Dimmer wird dazu
        /// beendet und danach neu gestartet). true = Wiederherstellung läuft, Monitor Dimmer soll sich beenden.
        /// </summary>
        public static bool OfferRepair(IWin32Window owner, bool tray)
        {
            // im Projektordner (Erstellen.bat neben der EXE) wird nie etwas zurückgesetzt, wie beim Update
            if (InProjectFolder) return false;
            // erst unter der Sperre aufräumen, was nichts verändert hat; ist sie belegt, läuft gerade ein Update
            if (!WithTargetLock(CleanupLocked))
            {
                MessageBox.Show(owner, Running, "Update", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            string dir = PendingRestore();
            if (dir == null) return false;
            ErrorLog("Nicht abgeschlossenes Update gefunden: " + dir);
            // Mit Administratorrechten nur mit Prüfsummen im Journal (Journale von 2.75 haben keine): nicht zurücksetzen,
            // sondern auf die Neuinstallation aus dem signierten Paket hinweisen
            if (Autostart.IsElevated && LacksHashes(dir))
            {
                ErrorLog("Wiederherstellung nicht möglich: Journal ohne Prüfsummen (älteres Format).");
                if (MessageBox.Show(owner,
                    PendingText + "\n\n" + L.T("Die vorherige Version lässt sich nicht sicher wiederherstellen. Bitte Monitor Dimmer neu installieren: das signierte Paket von der Download-Seite herunterladen und die EXE ersetzen.\n\nDownload-Seite jetzt öffnen?"),
                    "Update", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    UserStarter.OpenUrl(ReleasesPage);
                return false;
            }
            if (MessageBox.Show(owner,
                PendingText + "\n\n" + L.T("Monitor Dimmer stellt jetzt die vorherige Version wieder her und startet danach neu.\n\nJetzt wiederherstellen?"),
                "Update", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return false;
            try { Repair(dir, tray); return true; }
            catch (Exception ex)
            {
                ErrorLog("Wiederherstellung nicht gestartet: " + ex.Message);
                MessageBox.Show(owner, ex.Message, "Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        static void Repair(string dir, bool tray)
        {
            // im Projektordner (Erstellen.bat neben der EXE) wird nichts zurückgesetzt – das Skript prüft es ebenso
            if (InProjectFolder) throw new Exception(L.T("Im Projektordner wird nichts wiederhergestellt – dort entsteht die EXE beim Erstellen."));
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            bool protectedDir = string.Equals(Path.GetDirectoryName(dir), data, StringComparison.OrdinalIgnoreCase);
            string exe = Application.ExecutablePath;
            bool admin = Autostart.IsElevated;
            // Sicherungen aus dem Temp-Ordner nie mit Administratorrechten zurückkopieren (jedes Programm des Benutzers
            // könnte sie verändert haben); dort hat das Update ohne Adminrechte gearbeitet, also reichen sie auch jetzt.
            // Läuft Monitor Dimmer selbst erhöht, repariert es deshalb nur geschützte Arbeitsordner (Abweichung Monitor Dimmer).
            if (!protectedDir && (admin || !CanWrite(Path.GetDirectoryName(exe))))
                throw new Exception(L.T(admin ? "Die vorherige Version lässt sich mit Administratorrechten nicht wiederherstellen. Bitte Monitor Dimmer einmal normal starten und dann aktualisieren." : "Die vorherige Version lässt sich nicht automatisch wiederherstellen. Bitte Monitor Dimmer neu herunterladen."));
            if (protectedDir && !IsProtectedWork(dir)) throw new Exception(L.T("Die vorherige Version lässt sich nicht automatisch wiederherstellen. Bitte Monitor Dimmer neu herunterladen."));
            bool elevated = protectedDir;
            string attemptId = Guid.NewGuid().ToString("N");
            int pid = Process.GetCurrentProcess().Id;
            StringBuilder vars = new StringBuilder();
            vars.Append("$ProcessId = ").Append(pid).Append("\n");
            // Die wiederhergestellte EXE kann älter als 2.81 sein: Start-Program prüft ihre Version. Ab 2.81 mit Kennung
            // und eigener Ergebnisdatei, sonst ohne --nach-update; das Ergebnis zeigt dann der Neustarthelfer selbst an
            // (die gemeinsame Update.log wird nicht mehr beschrieben)
            Var(vars, "AttemptId", attemptId);
            vars.Append("$LegacyFallback = $true\n");
            Var(vars, "ReleaseId", attemptId);
            Var(vars, "ReleaseFile", elevated && !admin ? ReleaseFileFor(attemptId) : "");
            vars.Append("$ParentAdmin = $").Append(admin ? "true" : "false").Append("\n");
            vars.Append("$ProcessStart = ").Append(ProcessStartTicks).Append("\n");
            Var(vars, "Work", dir);
            Var(vars, "Exe", exe);
            Var(vars, "ManualName", ManualName);
            Var(vars, "ManualEnName", ManualEnName);
            Var(vars, "LockName", LockName);
            Var(vars, "TargetId", TargetId);
            Var(vars, "Log", LogFor(attemptId));
            vars.Append("$Elevated = $").Append(elevated ? "true" : "false").Append("\n");
            vars.Append("$Tray = $").Append(tray ? "true" : "false").Append("\n");
            // Reparatur-Skript als Datei im Temp-Ordner (mit Adminrechten im geschützten Vorbereitungsordner), auf der Befehlszeile nur Lader, Werte und SHA-256 (wie beim
            // Update): Ein Austausch der Datei bleibt wirkungslos, und die Befehlszeile bleibt auch bei langen Pfaden kurz.
            string prep = admin ? CreatePrepFolder(attemptId) : Folder;
            if (!admin) Directory.CreateDirectory(Folder);
            byte[] body = new UTF8Encoding(false).GetBytes(Compact(RepairScript));
            string scriptFile = Path.Combine(prep, "Reparatur-Skript-" + Guid.NewGuid().ToString("N") + ".txt");
            SafeFile.WriteBytes(scriptFile, body);
            string scriptHash;
            using (SHA256 sha = SHA256.Create()) scriptHash = BitConverter.ToString(sha.ComputeHash(body)).Replace("-", "");
            Var(vars, "ScriptFile", scriptFile);
            Var(vars, "ScriptHash", scriptHash);
            StartTexts(vars);
            ProcessStartInfo start = PowerShell(vars + RepairLoader);
            if (!elevated)
            {
                Process.Start(start);
                return;
            }
            // Neustart über den Neustarthelfer (liest das Ergebnis aus dem geschützten Arbeitsordner)
            if (admin) StartAsAdmin(start, pid, "", exe, dir, attemptId, "Wiederherstellung", tray);
            else StartElevated(start, pid, "", exe, dir, attemptId, "Wiederherstellung", LogFor(attemptId), tray);
        }

        /// <summary>
        /// Arbeitsordner abgebrochener Versuche (älter als ein Tag) im Temp-Ordner entfernen; Ordner mit offener
        /// Wiederherstellung nie. Dazu Reparatur-Skripte, Start- und Freigabedateien und nicht abgeholte Ergebnisse
        /// dieses Ziels nach einem Tag.
        /// </summary>
        static void CleanOldAttempts()
        {
            try
            {
                foreach (string dir in Directory.GetDirectories(Folder))
                {
                    DirectoryInfo di = new DirectoryInfo(dir);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0 || !TempCleanupAllowed(dir)) continue;
                    if (File.Exists(Path.Combine(dir, PendingMarker))) continue; // Wiederherstellung offen: nie automatisch löschen
                    if (di.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) try { di.Delete(true); } catch { }
                }
                foreach (string pattern in new string[] { "Reparatur-Skript-*.txt", TargetId + "-*.start", TargetId + "-*.bereit",
                    TargetId + "-*.freigabe", TargetId + "-*.empfangen", TargetId + "-*.tmp", "Update-" + TargetId + "-*.log" })
                    foreach (string f in Directory.GetFiles(Folder, pattern))
                        try { if (TempCleanupAllowed(f) && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) File.Delete(f); } catch { }
            }
            catch { }
        }

        /// <summary>
        /// Technisches zum Update ins Protokoll (gehört nicht in Meldungen an Anwender). Zeilenumbrüche und Steuerzeichen
        /// werden maskiert, ein Eintrag bleibt eine Zeile.
        /// </summary>
        public static void ErrorLog(string text)
        {
            if (Demo.Active) return;
            StringBuilder clean = new StringBuilder();
            foreach (char c in text ?? "") clean.Append(char.IsControl(c) ? ' ' : c);
            Log.Error("Update: {0}", clean.ToString());
        }

        static string Sha256Of(string file)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
        }

        /// <summary>PowerShell über den festen Systempfad mit dem Skript als Kommando (-EncodedCommand).</summary>
        static ProcessStartInfo PowerShell(string script)
        {
            string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string ps = Path.Combine(system, @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(ps)) throw new Exception(L.T("Windows PowerShell wurde nicht gefunden."));
            string arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " +
                               Convert.ToBase64String(Encoding.Unicode.GetBytes(Compact(script)));
            if (arguments.Length > 32000) throw new Exception(L.T("Das Update-Skript ist zu lang."));
            ProcessStartInfo start = new ProcessStartInfo(ps, arguments);
            start.UseShellExecute = true;
            start.WindowStyle = ProcessWindowStyle.Hidden;
            start.WorkingDirectory = system;
            return start;
        }

        /// <summary>Kommentarzeilen und Einrückung weglassen: Die Befehlszeile darf höchstens 32767 Zeichen lang sein.</summary>
        static string Compact(string script)
        {
            StringBuilder compact = new StringBuilder();
            foreach (string raw in script.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                compact.Append(line).Append('\n');
            }
            return compact.ToString();
        }

        /// <summary>Texte für den Fall, dass sich Monitor Dimmer nach dem Update nicht starten lässt (Start-Program in den Skripten).</summary>
        static void StartTexts(StringBuilder sb)
        {
            Var(sb, "MsgDone", L.T("Das Update ist installiert."));
            Var(sb, "MsgStart", L.T("Monitor Dimmer konnte nicht neu starten, vielleicht hat Windows-Sicherheit den Start blockiert. Bitte Monitor Dimmer von Hand starten."));
        }

        /// <summary>Variable für das Skript als PowerShell-Text in einfachen Anführungszeichen.</summary>
        static void Var(StringBuilder sb, string name, string value)
        {
            sb.Append('$').Append(name).Append(" = '");
            foreach (char c in value ?? "")
            {
                if (c == '\n' || c == '\r') throw new Exception(L.T("Ungültiger Pfad für das Update."));
                sb.Append(c);
                // PowerShell nimmt auch typografische einfache Anführungszeichen als Begrenzer: verdoppeln
                if (c == '\'' || c == '‘' || c == '’' || c == '‚' || c == '‛') sb.Append(c);
            }
            sb.Append("'\n");
        }

        // ---------- Einstellungen: %LOCALAPPDATA%\Monitor Dimmer\Configurations\Update.ini (auto, last) ----------

        private static string SettingsFile { get { return Path.Combine(AppData.Configurations, "Update.ini"); } }

        private static string Read(string key)
        {
            string[] lines = DataFile.ReadLines(SettingsFile, SafeIo.SmallFile); // nicht lesbar: gesperrt und gemeldet
            if (lines == null) return null;
            foreach (var line in lines)
            {
                int i = line.IndexOf('=');
                if (i > 0 && string.Equals(line.Substring(0, i).Trim(), key, StringComparison.OrdinalIgnoreCase)) return line.Substring(i + 1).Trim();
            }
            return null;
        }

        /// <summary>Fehler des letzten Schreibens der Update-Einstellungen (Text für die Anzeige), sonst null.</summary>
        public static string SettingsError { get; private set; }

        private static void Write(bool auto, bool autoInstall, DateTime last)
        {
            SettingsError = null;
            try
            {
                DataFile.ThrowIfBlocked(SettingsFile);
                DataFile.WriteLines(SettingsFile, new[]
                {
                    "; Monitor Dimmer - Update-Prüfung über GitHub",
                    "auto=" + (auto ? "true" : "false"),
                    "autoinstall=" + (autoInstall ? "true" : "false"),
                    "last=" + (last == DateTime.MinValue ? "" : last.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture))
                }, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                SettingsError = ex.Message;
                Log.Error("Update-Einstellung konnte nicht gespeichert werden: {0}", ex.Message);
            }
        }

        /// <summary>Automatisch prüfen (kurz nach jedem Start, im Betrieb alle 6 Stunden). Standard: an.</summary>
        public static bool Auto
        {
            get { string v = Read("auto"); return v == null || !string.Equals(v, "false", StringComparison.OrdinalIgnoreCase); }
            set { Write(value, AutoInstall, LastCheck); }
        }

        /// <summary>Automatisch aktualisieren: neue Version ohne Rückfrage installieren, sobald nichts zu tun ist. Standard: aus.</summary>
        public static bool AutoInstall
        {
            get { return string.Equals(Read("autoinstall"), "true", StringComparison.OrdinalIgnoreCase); }
            set { Write(Auto, value, LastCheck); }
        }

        /// <summary>Zeitpunkt der letzten erfolgreichen Prüfung (UTC), sonst DateTime.MinValue.</summary>
        public static DateTime LastCheck
        {
            get
            {
                DateTime last;
                string v = Read("last");
                if (!string.IsNullOrEmpty(v) && DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out last)) return last.ToUniversalTime();
                return DateTime.MinValue;
            }
            set { Write(Auto, AutoInstall, value); }
        }

        /// <summary>
        /// Ergebnis des letzten Updates („OK x“, „FEHLER …“, „ZURUECK …“, „OFFEN …“) nach dem Neustart mit --nach-update.
        /// attemptId: Versuchskennung aus --nach-update (ab 2.81). Gelesen wird nur das Ergebnis genau dieses Versuchs
        /// und dieses Installationsziels (höchstens 16 KB): im Temp-Ordner (danach entfernt) oder – mit Administratorrechten
        /// – im geschützten Arbeitsordner des Versuchs. Ohne Kennung (Übergang) die gemeinsame Datei bzw. der neueste
        /// geschützte Arbeitsordner der letzten Stunde.
        /// </summary>
        public static string LastResult(string attemptId)
        {
            if (IsAttemptId(attemptId))
            {
                string text = ReadResult(LogFor(attemptId), true);
                if (Autostart.IsElevated) DeletePrepFolder(PrepFolder(attemptId)); // Paket und Skript dieses Versuchs
                if (text != null) return text;
                // erhöht: Ergebnisdatei je Versuch im geschützten Arbeitsordner – beim Update im eigenen Ordner, bei einer
                // Wiederherstellung im Ordner des früheren Versuchs
                string name = "Update-" + attemptId + ".log";
                string work = WorkFor(attemptId);
                if (IsProtectedWork(work) && File.Exists(Path.Combine(work, name))) return ReadResult(Path.Combine(work, name), false);
                try
                {
                    string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                    foreach (string d in Directory.GetDirectories(root, "MonitorDimmer-Update-" + TargetId + "-*"))
                        if (File.Exists(Path.Combine(d, name)) && IsProtectedWork(d)) return ReadResult(Path.Combine(d, name), false);
                }
                catch { }
                return null;
            }
            string shared = Autostart.IsElevated ? null : ReadResult(LogFile, true); // Temp-Ordner nie mit Adminrechten
            if (shared != null) return shared;
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                DirectoryInfo newest = null;
                foreach (DirectoryInfo d in new DirectoryInfo(root).GetDirectories("MonitorDimmer-Update-" + TargetId + "-*"))
                    if ((d.Attributes & FileAttributes.ReparsePoint) == 0 && (newest == null || d.LastWriteTimeUtc > newest.LastWriteTimeUtc)) newest = d;
                if (newest != null && newest.LastWriteTimeUtc > DateTime.UtcNow.AddHours(-1) && IsProtectedWork(newest.FullName))
                    return ReadResult(Path.Combine(newest.FullName, "Update.log"), false);
            }
            catch { }
            return null;
        }

        static string ReadResult(string file, bool delete)
        {
            try
            {
                if (!File.Exists(file)) return null;
                string text;
                using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length > 16 * 1024) text = "OFFEN Ergebnis des Updates unlesbar (Update.log zu groß).";
                    else text = Encoding.UTF8.GetString(ReadLimited(fs, 16 * 1024)).Trim().TrimStart('﻿');
                }
                if (delete) try { File.Delete(file); } catch { }
                return text;
            }
            catch { return null; }
        }

        // Skripte nach Dock Pilot 1.73 bzw. RDP Pilot 1.57 (Journalformat 2, Ergebnis je Versuch, Ablauf mit Rechteerhöhung),
        // ergänzt um die Abweichung „erhöht“ ($ParentAdmin, Neustarthelfer mit Pipe; aus Sync Pilot 1.102). Nur
        // ASCII-Anführungszeichen. InstallLoader/RepairLoader stehen mit den Werten auf der Befehlszeile, lesen $ScriptFile
        // einmal in den Speicher, prüfen die SHA-256 gegen $ScriptHash und führen genau diese Bytes aus.
        const string InstallLoader = @"
# alte Instanz an Prozess-ID und Startzeit erkennen (eine wiederverwendete Prozess-ID gilt nicht als alte Instanz)
# Startzeit ueber OpenProcess 0x1000 (QUERY_LIMITED_INFORMATION) und GetProcessTimes statt $p.StartTime: StartTime braucht
# vollen Zugriff und scheitert ohne Adminrechte an der erhoehten Instanz (Regel vom 08.12.2026, Vorbild Sync Pilot 1.132)
# Mit Administratorrechten: Startzeit direkt lesen (dort lesbar). Add-Type mit Quelltext uebersetzt ueber Dateien im
# Temp-Ordner des Benutzers, die jedes seiner Programme austauschen koennte (Regel vom 22.12.2026, ab 2.111)
function Get-PidStartTicks([int]$id) {
  if ($Elevated) { try { return (Get-Process -Id $id -ErrorAction Stop).StartTime.ToUniversalTime().Ticks } catch { return $null } }
  try {
    if (-not $script:pidTimes) {
      $s = '[DllImport(""kernel32.dll"")] public static extern IntPtr OpenProcess(int a, bool i, int p); [DllImport(""kernel32.dll"")] public static extern bool CloseHandle(IntPtr h); [DllImport(""kernel32.dll"")] public static extern bool GetProcessTimes(IntPtr h, out long c, out long e, out long k, out long u);'
      $script:pidTimes = Add-Type -MemberDefinition $s -Name 'Startzeit' -Namespace 'MonitorDimmerAlt' -PassThru
    }
    $h = $script:pidTimes::OpenProcess(0x1000, $false, $id)
    if ($h -eq [IntPtr]::Zero) { return $null }
    try {
      $c = 0L; $e = 0L; $k = 0L; $u = 0L
      if ($script:pidTimes::GetProcessTimes($h, [ref]$c, [ref]$e, [ref]$k, [ref]$u) -and $c -gt 0) { return [DateTime]::FromFileTimeUtc($c).Ticks }
      return $null
    } finally { [void]$script:pidTimes::CloseHandle($h) }
  } catch { return $null }
}
function Test-OldInstance {
  $p = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
  if (-not $p) { return $false }
  if ($ProcessStart -gt 0) { $t = Get-PidStartTicks $ProcessId; if ($t -eq $null) { return $true }; return ($t -eq $ProcessStart) }
  return $true
}
# Steuerdatei aus dem Temp-Ordner (Startdatei, Bestaetigung, Freigabe): einmal oeffnen und aus demselben Stream
# hoechstens 257 Bytes lesen; mehr als 256 Bytes oder nicht lesbar = ungueltig ($null)
function Read-Small([string]$p) {
  try {
    $fs = [System.IO.File]::Open($p, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try {
      $b = New-Object byte[] 257
      $n = 0
      while ($n -lt 257) { $k = $fs.Read($b, $n, 257 - $n); if ($k -le 0) { break }; $n += $k }
    } finally { $fs.Dispose() }
    if ($n -gt 256) { return $null }
    return [System.Text.Encoding]::ASCII.GetString($b, 0, $n).Trim()
  } catch { return $null }
}
# Ergebnis dieses Versuchs selbst anzeigen (fuer wiederhergestellte Fassungen ohne Versuchskennung): hoechstens 16 KB
# aus der eigenen Ergebnisdatei, ohne die gemeinsame Update.log anzufassen
function Show-Result([string]$file, [bool]$failed) {
  $text = $null
  try {
    $fs = [System.IO.File]::Open($file, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try {
      $b = New-Object byte[] 16385
      $n = 0
      while ($n -lt 16385) { $k = $fs.Read($b, $n, 16385 - $n); if ($k -le 0) { break }; $n += $k }
    } finally { $fs.Dispose() }
    if ($n -le 16384) { $text = (New-Object System.Text.UTF8Encoding($false)).GetString($b, 0, $n).TrimStart([char]0xFEFF).Trim() }
  } catch {}
  if (-not $text) { $text = 'OFFEN Ergebnis des Updates unbekannt.' }
  $icon = 'Warning'
  if ($text -match '^OK ') { $icon = 'Information' }
  if ($failed) {
    if ($icon -eq 'Information') { $text = $MsgDone }
    $text += ""`n`n"" + $MsgStart
    $icon = 'Warning'
  }
  $text = $text -replace '^(OK|FEHLER|ZURUECK|OFFEN) ', ''
  try {
    Add-Type -AssemblyName System.Windows.Forms
    [void][System.Windows.Forms.MessageBox]::Show($text, 'Monitor Dimmer', 'OK', $icon)
  } catch {}
}
# Neustart mit --nach-update und Versuchskennung. Nach einer Wiederherstellung ($LegacyFallback) kann die EXE aelter
# als 2.81 sein und kennt keine Kennung: Dann normal starten und das Ergebnis dieses Versuchs hier anzeigen. Die
# gemeinsame Update.log der aelteren Fassungen wird nicht mehr beschrieben (parallele Versuche ueberschreiben sich nicht).
function Start-Program([bool]$tray) {
  $modern = $true
  if ($LegacyFallback) { try { $modern = ([Version][System.Diagnostics.FileVersionInfo]::GetVersionInfo($Exe).FileVersion) -ge [Version]'2.81' } catch { $modern = $false } }
  $a = @()
  if ($modern) {
    $a += '--nach-update'
    if ($AttemptId) { $a += $AttemptId }
  }
  if ($tray) { $a += '/tray' }
  $s = @{ FilePath = $Exe; PassThru = $true; ErrorAction = 'Stop' }
  if ($a.Count -gt 0) { $s.ArgumentList = $a }
  # Start gescheitert (z. B. von Windows-Sicherheit blockiert) oder gleich wieder beendet, ohne das Ergebnis abzuholen:
  # selbst melden, sonst waere Monitor Dimmer nach dem Update ohne Hinweis weg. Kein weiterer Startversuch
  # (Regel vom 23.12.2026, ab 2.113, Vorbild Dock Pilot 1.110)
  $file = $Log
  $ok = $true
  $p = $null
  try { $p = Start-Process @s } catch { $ok = $false }
  if ($ok -and $modern) {
    try {
      if ($p.WaitForExit(5000) -and (Test-Path -LiteralPath $file) -and -not (Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($Exe)) -ErrorAction SilentlyContinue)) { $ok = $false }
    } catch {}
  }
  if (-not $modern -or -not $ok) { Show-Result $file (-not $ok) }
}
$ErrorActionPreference = 'Stop'
# geschuetzten Arbeitsordner anlegen: Besitzer Administratoren, schreiben nur SYSTEM und Administratoren, lesen angemeldete Benutzer
function New-WorkFolder {
  $admins = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')
  $system = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')
  $users = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-11')
  $root = [Environment]::GetFolderPath('CommonApplicationData')
  if ((Split-Path $Work -Parent) -ne $root -or (Split-Path $Work -Leaf) -notlike ('MonitorDimmer-Update-' + $TargetId + '-*')) { throw 'Unerwarteter Arbeitsordner.' }
  $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
  $none = [System.Security.AccessControl.PropagationFlags]::None
  $sec = New-Object System.Security.AccessControl.DirectorySecurity
  $sec.SetAccessRuleProtection($true, $false)
  $sec.SetOwner($admins)
  foreach ($sid in @($admins, $system)) {
    $sec.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($sid, 'FullControl', $inherit, $none, 'Allow')))
  }
  $sec.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($users, 'ReadAndExecute', $inherit, $none, 'Allow')))
  if (Test-Path -LiteralPath $Work) { throw 'Der Arbeitsordner fuer das Update existiert bereits.' }
  [void][System.IO.Directory]::CreateDirectory($Work, $sec)
  $o = (Get-Acl -LiteralPath $Work).GetOwner([System.Security.Principal.SecurityIdentifier])
  if (-not ($o -eq $admins -or $o -eq $system)) { throw 'Der Arbeitsordner fuer das Update ist nicht geschuetzt.' }
}
# Ergebnis im geschuetzten Arbeitsordner je Versuch, als Letztes atomar veroeffentlichen (erst .teil, dann umbenennen).
# Eine Reparatur nutzt den Arbeitsordner eines frueheren Versuchs: Der Name mit Versuchskennung haelt die Ergebnisse auseinander.
function Publish-WorkResult([string]$text) {
  $final = Join-Path $Work ('Update-' + $AttemptId + '.log')
  $part = $final + '.teil'
  $text | Out-File -LiteralPath $part -Encoding utf8 -ErrorAction Stop
  Move-Item -LiteralPath $part -Destination $final -Force -ErrorAction Stop
}
$code = $null
try {
  # hoechstens 256 KB lesen; waehrend des Lesens darf niemand schreiben (FileShare.Read)
  $fs = [System.IO.File]::Open($ScriptFile, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
  try {
    if ($fs.Length -gt 262144) { throw 'Das Update-Skript ist zu gross.' }
    $b = New-Object byte[] ([int]$fs.Length)
    $n = 0
    while ($n -lt $b.Length) { $k = $fs.Read($b, $n, $b.Length - $n); if ($k -le 0) { break }; $n += $k }
    if ($n -ne $b.Length) { throw 'Das Update-Skript ist unvollstaendig.' }
  } finally { $fs.Dispose() }
  $sha = [System.Security.Cryptography.SHA256]::Create()
  $h = [System.BitConverter]::ToString($sha.ComputeHash($b)).Replace('-', '')
  $sha.Dispose()
  if ($h -cne $ScriptHash) { throw 'Das Update-Skript wurde veraendert.' }
  $code = (New-Object System.Text.UTF8Encoding($false, $true)).GetString($b)
} catch {
  # eindeutiger Status: Skript nicht geladen, nichts veraendert (FEHLER = bisherige Version darf wieder starten)
  $msg = 'FEHLER Update-Skript nicht geladen, nichts veraendert: ' + $_.Exception.Message
  if ($Elevated) {
    # Ergebnis nur in den eigenen, geschuetzten Arbeitsordner; den Neustart macht der nicht erhoehte Helfer
    try { New-WorkFolder; Publish-WorkResult $msg } catch {}
  } else {
    try { $msg | Out-File -LiteralPath $Log -Encoding utf8 } catch {}
    $deadline = (Get-Date).AddSeconds(60)
    while ((Test-OldInstance) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
    # nach der Frist erneut pruefen: laeuft die alte Instanz noch, nicht starten (der Start wuerde ohnehin abgefangen)
    if (Test-OldInstance) {
      try { ($msg + ' Monitor Dimmer wurde nicht neu gestartet, weil die alte Instanz noch laeuft.') | Out-File -LiteralPath $Log -Encoding utf8 } catch {}
    }
    elseif ($Tray) { Start-Program $true }
    else { Start-Program $false }
  }
  exit 1
}
. ([scriptblock]::Create($code))
";

        const string InstallScript = @"
$ErrorActionPreference = 'Stop'
# Dateien begrenzt lesen bzw. kopieren; waehrenddessen darf niemand schreiben (FileShare.Read). Bei Ueberschreitung Abbruch, Teilkopie weg.
function Read-Limited([string]$path, [long]$max) {
  $fs = [System.IO.File]::Open($path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
  try {
    if ($fs.Length -gt $max) { throw ('Die Datei ist zu gross: ' + $path) }
    $buf = New-Object byte[] ([int]$fs.Length)
    $n = 0
    while ($n -lt $buf.Length) { $k = $fs.Read($buf, $n, $buf.Length - $n); if ($k -le 0) { break }; $n += $k }
    if ($n -ne $buf.Length) { throw ('Die Datei ist unvollstaendig: ' + $path) }
    return ,$buf
  } finally { $fs.Dispose() }
}
function Copy-Limited([string]$src, [string]$dst, [long]$max) {
  $in = [System.IO.File]::Open($src, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
  $out = $null
  try {
    if ($in.Length -gt $max) { throw ('Die Datei ist zu gross: ' + $src) }
    $out = [System.IO.File]::Open($dst, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
    $buf = New-Object byte[] 65536
    $total = 0
    while (($k = $in.Read($buf, 0, $buf.Length)) -gt 0) {
      $total += $k
      if ($total -gt $max) { throw ('Die Datei ist zu gross: ' + $src) }
      $out.Write($buf, 0, $k)
    }
    $out.Dispose()
    $out = $null
  } catch {
    if ($out) { $out.Dispose(); $out = $null; Remove-Item -LiteralPath $dst -Force -ErrorAction SilentlyContinue }
    throw
  } finally {
    if ($out) { $out.Dispose() }
    $in.Dispose()
  }
}
# ZIP hoechstens so gross wie heruntergeladen und nie ueber 64 MB
$zipMax = [Math]::Min([long]$ZipSize, [long]67108864)
$target = Split-Path $Exe -Parent
$workReady = -not $Elevated
$result = $null
$lock = $null
$haveLock = $false
$noRestart = $false
$archive = $null
$zipStream = $null
try {
  # nur ein Update zur Zeit (Sperre bis zum Ende dieses Skripts)
  $lock = New-Object System.Threading.Mutex($false, $LockName)
  try { $haveLock = $lock.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $haveLock = $true }
  if (-not $haveLock) { throw 'Ein anderes Update laeuft gerade.' }
  # tatsaechliches Token pruefen: erhoeht nur, wenn das Programm es so gestartet hat (geschuetzter Arbeitsordner)
  $isAdmin = (New-Object System.Security.Principal.WindowsPrincipal([System.Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
  if ($isAdmin -and -not $Elevated) { throw 'Das Update laeuft unerwartet mit Administratorrechten.' }
  # erst nach bestaetigtem Ende der alten Instanz Dateien aendern
  $deadline = (Get-Date).AddSeconds(60)
  while (Test-OldInstance) {
    if ((Get-Date) -gt $deadline) { throw 'Monitor Dimmer wurde nicht beendet.' }
    Start-Sleep -Milliseconds 250
  }
  Start-Sleep -Milliseconds 500
  # erhoeht: nur mit ausdruecklicher Freigabe fuer genau diesen Versuch. Monitor Dimmer erteilt sie erst, wenn der
  # Neustarthelfer bereit ist und die Startbestaetigung geschrieben wurde; ohne Freigabe nichts veraendern.
  # Monitor Dimmer selbst mit Administratorrechten ($ParentAdmin): Das Programm hat das Skript direkt gestartet und haelt
  # den Neustarthelfer ueber eine Pipe; ohne dessen Empfangsbestaetigung beendet es das Skript, bevor es etwas aendert.
  if ($Elevated -and -not ($ParentAdmin -and -not $ReleaseFile)) {
    $released = $false
    $released = ((Read-Small $ReleaseFile) -ceq $ReleaseId)
    if (-not $released) { throw 'Das Update wurde nicht freigegeben.' }
  }
  if ($Elevated) {
    $admins = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')
    $system = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')
    $root = [Environment]::GetFolderPath('CommonApplicationData')
    if ((Split-Path $Work -Parent) -ne $root -or (Split-Path $Work -Leaf) -notlike ('MonitorDimmer-Update-' + $TargetId + '-*')) { throw 'Unerwarteter Arbeitsordner.' }
    # alte Arbeitsordner frueherer Updates entfernen: nur eigene (Besitzer Administratoren), keine Verknuepfungen,
    # und nur nachweislich inaktive: gleiches Ziel (diese Sperre halten wir) oder anderes Ziel ohne gehaltene Sperre
    # und mindestens eine Stunde unveraendert; Ordner ohne Zielkennung (aeltere Versionen) nur nach einer Stunde
    Get-ChildItem -LiteralPath $root -Directory -Filter 'MonitorDimmer-Update-*' -Force -ErrorAction SilentlyContinue | ForEach-Object {
      try {
        if (-not ($_.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
          $o = (Get-Acl -LiteralPath $_.FullName).GetOwner([System.Security.Principal.SecurityIdentifier])
          if ($o -eq $admins -or $o -eq $system) {
            $inactive = $false
            if ($_.Name -match '^MonitorDimmer-Update-([0-9A-F]{24})-[0-9a-f]{32}$') {
              if ($Matches[1] -ceq $TargetId) { $inactive = $true }
              else {
                $held = $true
                try { $other = $null; $held = [System.Threading.Mutex]::TryOpenExisting('Global\MonitorDimmer-Update-' + $Matches[1], [ref]$other); if ($other) { $other.Dispose() } } catch { $held = $true }
                $inactive = (-not $held) -and ($_.LastWriteTimeUtc -lt [DateTime]::UtcNow.AddHours(-1))
              }
            } else {
              $inactive = $_.LastWriteTimeUtc -lt [DateTime]::UtcNow.AddHours(-1)
            }
            if (Test-Path -LiteralPath (Join-Path $_.FullName 'Wiederherstellung-offen')) { $inactive = $false }
            if ($inactive) { [System.IO.Directory]::Delete($_.FullName, $true) }
          }
        }
      } catch {}
    }
    # Arbeitsordner gleich mit Rechten anlegen (New-WorkFolder steht im Lader)
    New-WorkFolder
    $workReady = $true
    $zipWork = Join-Path $Work 'Update.zip'
    $manifestWork = Join-Path $Work 'Update.manifest'
    Copy-Limited $Zip $zipWork $zipMax
    Copy-Limited $Manifest $manifestWork 8192
  } else {
    $zipWork = $Zip
    $manifestWork = $Manifest
  }
  # Signatur des Manifests selbst pruefen (eigene Herausgeberpruefung, an der Kopie, die verwendet wird)
  $bytes = Read-Limited $manifestWork 8192
  $marker = [System.Text.Encoding]::ASCII.GetBytes([string][char]10 + 'Signatur=')
  $at = -1
  for ($i = 0; $i -le $bytes.Length - $marker.Length -and $at -lt 0; $i++) {
    $j = 0
    while ($j -lt $marker.Length -and $bytes[$i + $j] -eq $marker[$j]) { $j++ }
    if ($j -eq $marker.Length) { $at = $i }
  }
  if ($at -lt 0) { throw 'Im Manifest fehlt die Signatur.' }
  $signed = New-Object byte[] ($at + 1)
  [System.Array]::Copy($bytes, $signed, $at + 1)
  $sig = [System.Convert]::FromBase64String([System.Text.Encoding]::ASCII.GetString($bytes, $at + $marker.Length, $bytes.Length - $at - $marker.Length).Trim())
  $lines = (New-Object System.Text.UTF8Encoding($false, $true)).GetString($signed).Split([char]10)
  $names = @('Programm', 'Version', 'Datei', 'SHA256', 'Schluessel', 'Erstellt')
  if ($lines.Count -ne 7 -or $lines[6] -ne '') { throw 'Das Manifest hat nicht den erwarteten Aufbau.' }
  $mv = @{}
  for ($i = 0; $i -lt 6; $i++) {
    $p = $names[$i] + '='
    if (-not $lines[$i].StartsWith($p, [System.StringComparison]::Ordinal)) { throw ('Im Manifest fehlt ' + $names[$i] + '.') }
    $mv[$names[$i]] = $lines[$i].Substring($p.Length)
  }
  if ($mv['Schluessel'] -ceq 'Haupt') { $keyXml = $MainKey }
  elseif ($mv['Schluessel'] -ceq 'Reserve') { $keyXml = $ReserveKey }
  else { throw 'Unbekannter Schluessel im Manifest.' }
  $csp = New-Object System.Security.Cryptography.CspParameters -ArgumentList 24
  $rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider -ArgumentList $csp
  $rsa.PersistKeyInCsp = $false
  $rsa.FromXmlString($keyXml)
  $valid = $rsa.VerifyData($signed, 'SHA256', $sig)
  $rsa.Clear()
  if (-not $valid) { throw 'Die Signatur des Updates ist ungueltig.' }
  if ($mv['Programm'] -cne 'Monitor Dimmer' -or $mv['Version'] -cne $Version -or $mv['Datei'] -cne $AssetName) { throw 'Das Manifest passt nicht zu diesem Update.' }
  if ($mv['SHA256'] -cnotmatch '^[0-9a-f]{64}$') { throw 'Die Pruefsumme im Manifest ist ungueltig.' }
  $expected = $mv['SHA256'].ToUpperInvariant()
  if ($expected -ne $Sha256) { throw 'Die Pruefsumme im Manifest weicht von der Pruefung im Programm ab.' }
  # ZIP einmal oeffnen (waehrenddessen darf niemand schreiben oder loeschen), Pruefsumme ueber genau diesen Stream
  # berechnen und denselben Stream entpacken; er bleibt bis nach dem Austausch offen
  $zipStream = [System.IO.File]::Open($zipWork, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
  if ($zipStream.Length -gt $zipMax) { throw 'Das Update ist zu gross.' }
  $sha = [System.Security.Cryptography.SHA256]::Create()
  $hash = [System.BitConverter]::ToString($sha.ComputeHash($zipStream)).Replace('-', '')
  $sha.Dispose()
  if ($hash -ne $expected) { throw ('Die Pruefsumme des Updates stimmt nicht (erwartet ' + $expected + ', erhalten ' + $hash + ').') }
  $zipStream.Position = 0
  Add-Type -AssemblyName System.IO.Compression
  $archive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Read, $true)
  # nur bekannte Eintraege (feste Namen im Stammordner), je Datei begrenzt; geschrieben wird direkt aus dem Archiv ins Ziel
  function Find-Entry([string]$name, [long]$max) {
    $hits = @($archive.Entries | Where-Object { $_.FullName -eq $name })
    if ($hits.Count -gt 1) { throw ('Im ZIP steht ' + $name + ' mehrfach.') }
    if ($hits.Count -eq 0) { return $null }
    if ($hits[0].Length -gt $max) { throw ('Im ZIP ist ' + $name + ' zu gross.') }
    return $hits[0]
  }
  # erst vollstaendig in eine Hilfsdatei im Zielordner schreiben, auf den Datentraeger bringen und pruefen,
  # dann das Ziel in einem Schritt ersetzen (File.Replace bzw. File.Move): Das Ziel ist nie halb geschrieben
  function Write-Entry($entry, [string]$dst, [string]$tmp, [long]$max) {
    try {
      $in = $entry.Open()
      try {
        $out = [System.IO.File]::Open($tmp, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        try {
          $buf = New-Object byte[] 65536
          $total = 0
          while (($k = $in.Read($buf, 0, $buf.Length)) -gt 0) {
            $total += $k
            if ($total -gt $max) { throw ('Im ZIP ist ' + $entry.FullName + ' zu gross.') }
            $out.Write($buf, 0, $k)
          }
          $out.Flush($true)
        } finally { $out.Dispose() }
      } finally { $in.Dispose() }
      if ($total -ne $entry.Length) { throw ('Im ZIP ist ' + $entry.FullName + ' unvollstaendig.') }
      if (Test-Path -LiteralPath $dst) { [System.IO.File]::Replace($tmp, $dst, [NullString]::Value) }
      else { [System.IO.File]::Move($tmp, $dst) }
    } catch {
      Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
      throw
    }
  }
  # Ruecksicherung ebenso: Sicherung erst vollstaendig in eine Hilfsdatei im Zielordner, dann das Ziel in einem Schritt ersetzen
  function Restore-File([string]$src, [string]$dst) {
    $tmp = Join-Path (Split-Path $dst -Parent) ('.' + (Split-Path $dst -Leaf) + '.zurueck-' + [Guid]::NewGuid().ToString('N'))
    try {
      $in = [System.IO.File]::Open($src, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
      try {
        $out = [System.IO.File]::Open($tmp, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        try { $in.CopyTo($out); $out.Flush($true) } finally { $out.Dispose() }
        if ((Get-Item -LiteralPath $tmp).Length -ne $in.Length) { throw ('Ruecksicherung von ' + $dst + ' unvollstaendig.') }
      } finally { $in.Dispose() }
      # [NullString]::Value statt $null: PowerShell macht aus $null sonst einen leeren Text (ungueltiger Pfad)
      if (Test-Path -LiteralPath $dst) { [System.IO.File]::Replace($tmp, $dst, [NullString]::Value) }
      else { [System.IO.File]::Move($tmp, $dst) }
    } catch {
      Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
      throw
    }
  }
  $exeEntry = Find-Entry $ExeName 33554432
  if (-not $exeEntry) { throw ('Im ZIP fehlt ' + $ExeName) }
  $pairs = @(,@($exeEntry, $Exe, 33554432))
  $manualEntry = Find-Entry $ManualName 1048576
  if ($manualEntry) { $pairs += ,@($manualEntry, (Join-Path $target $ManualName), 1048576) }
  $manualEnEntry = Find-Entry $ManualEnName 1048576
  if ($manualEnEntry) { $pairs += ,@($manualEnEntry, (Join-Path $target $ManualEnName), 1048576) }
  # unter der Sperre erneut nach offenen Wiederherstellungen fuer dieses Ziel suchen (ein anderer Versuch kann seit
  # der Vorpruefung im Programm abgebrochen sein); Treffer oder fehlgeschlagene Pruefung = nichts austauschen
  $open = $null
  try {
    $roots = @(@($TempRoot, ($TargetId + '-*')), @([Environment]::GetFolderPath('CommonApplicationData'), ('MonitorDimmer-Update-' + $TargetId + '-*')))
    foreach ($r in $roots) {
      if (Test-Path -LiteralPath $r[0]) {
        foreach ($d in @(Get-ChildItem -LiteralPath $r[0] -Directory -Filter $r[1] -Force -ErrorAction Stop)) {
          if ($d.FullName -ne $Work -and (Test-Path -LiteralPath (Join-Path $d.FullName 'Wiederherstellung-offen'))) { $open = $d.FullName }
        }
      }
    }
  } catch { throw ('Offene Wiederherstellungen konnten nicht geprueft werden: ' + $_.Exception.Message) }
  if ($open) { throw ('Eine fruehere Wiederherstellung ist noch offen (' + $open + ').') }
  # Wiederherstellungsdaten dauerhaft schreiben (WriteThrough + Flush auf den Datentraeger), bevor die zugehoerige
  # Programmdatei ausgetauscht wird: Nach einem Stromausfall darf das Journal nie hinter dem Dateistand zurueckliegen.
  function Write-Durable([string]$path, [string[]]$lines, [bool]$append) {
    if ($append) { $mode = [System.IO.FileMode]::Append } else { $mode = [System.IO.FileMode]::CreateNew }
    $fs = New-Object System.IO.FileStream($path, $mode, [System.IO.FileAccess]::Write, [System.IO.FileShare]::Read, 4096, [System.IO.FileOptions]::WriteThrough)
    try {
      $nl = [string][char]13 + [char]10
      $bytes = (New-Object System.Text.UTF8Encoding($false)).GetBytes(($lines -join $nl) + $nl)
      $fs.Write($bytes, 0, $bytes.Length)
      $fs.Flush($true)
    } finally { $fs.Dispose() }
  }
  function Copy-Durable([string]$src, [string]$dst) {
    $in = [System.IO.File]::Open($src, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try {
      $out = New-Object System.IO.FileStream($dst, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None, 81920, [System.IO.FileOptions]::WriteThrough)
      try { $in.CopyTo($out); $out.Flush($true) } finally { $out.Dispose() }
      if ((Get-Item -LiteralPath $dst).Length -ne $in.Length) { throw ('Sicherung von ' + $src + ' unvollstaendig.') }
    } finally { $in.Dispose() }
  }
  # Rueckfallkopien im eigenen Arbeitsordner, nicht neben den Programmdateien
  $alt = Join-Path $Work 'Alt'
  New-Item -ItemType Directory -Path $alt -Force | Out-Null
  # Journal zuerst (Format 2: geplante Dateien, dann ""Bereit""), dann der Status: Ein Status ohne vollstaendiges Journal gilt als beschaedigt.
  # Wiederherstellungsjournal: vor jedem Austausch Zielpfad, Sicherungsdatei und ob das Ziel vorher existierte
  $journal = Join-Path $Work 'Wiederherstellung.txt'
  $plan = @()
  $k = 0
  foreach ($p in $pairs) { $k++; $plan += ('Geplant ' + $k + ': Ziel: ' + $p[1]) }
  $journalHead = @((('Monitor Dimmer ' + $Version + ' - Wiederherstellungsjournal'), 'Journalformat 2',
    'Jede Zeile ""Vorher"" gilt als moeglicherweise ueberschrieben, auch ohne folgende Zeile ""Ersetzt"" (Abbruch waehrend des Kopierens).',
    'Wiederherstellen fuer jede Zeile ""Vorher"": bei ""Sicherung"" die Sicherungsdatei auf das Ziel zurueckkopieren (sie ist vollstaendig), bei ""Neu"" die Zieldatei loeschen, falls vorhanden.',
    '""Ersetzt n"" bestaetigt nur, dass der Austausch dieser Datei abgeschlossen wurde. Eine uebrig gebliebene ""Hilfsdatei"" kann geloescht werden.',
    '') + $plan + @('Bereit'))
  Write-Durable $journal $journalHead $false
  # Status vor dem ersten Ueberschreiben dauerhaft anlegen: bricht der Austausch ab (auch hart beendet), bleibt der
  # Arbeitsordner geschuetzt und neue Updates gesperrt. Laesst er sich nicht schreiben, wird nichts ausgetauscht.
  $pending = Join-Path $Work 'Wiederherstellung-offen'
  Write-Durable $pending @('Journalformat 2', $alt) $false
  if (-not (Test-Path -LiteralPath $pending)) { throw 'Statusdatei konnte nicht angelegt werden.' }
  $done = @()
  $i = 0
  try {
    foreach ($p in $pairs) {
      $i++
      $bak = Join-Path $alt ([string]$i)
      $tmp = Join-Path (Split-Path $p[1] -Parent) ('.' + (Split-Path $p[1] -Leaf) + '.update-' + [Guid]::NewGuid().ToString('N'))
      $had = Test-Path -LiteralPath $p[1]
      if ($had) {
        # erst vollstaendig unter Hilfsnamen kopieren, dann umbenennen: vorhandene Sicherungsdatei = vollstaendig
        Remove-Item -LiteralPath ($bak + '.teil') -Force -ErrorAction SilentlyContinue
        Copy-Durable $p[1] ($bak + '.teil')
        Move-Item -LiteralPath ($bak + '.teil') -Destination $bak -Force
        $bakHash = (Get-FileHash -LiteralPath $bak -Algorithm SHA256).Hash
        $line = 'Vorher ' + $i + ': Sicherung | Ziel: ' + $p[1] + ' | Sicherungsdatei: ' + $bak + ' | SHA256: ' + $bakHash + ' | Hilfsdatei: ' + $tmp
      } else {
        $line = 'Vorher ' + $i + ': Neu | Ziel: ' + $p[1] + ' | Hilfsdatei: ' + $tmp
      }
      Write-Durable $journal @($line) $true
      $done += ,@($p[1], $bak, $had)
      Write-Entry $p[0] $p[1] $tmp $p[2]
      Write-Durable $journal @('Ersetzt ' + $i) $true
    }
  } catch {
    # jede Datei einzeln zuruecksetzen, Fehler sammeln; bei unvollstaendiger Ruecksicherung Sicherung behalten und nicht neu starten
    $err = $_.Exception.Message
    $failed = @()
    foreach ($d in $done) {
      try {
        if ($d[2]) { Restore-File $d[1] $d[0] }
        else { Remove-Item -LiteralPath $d[0] -Force -ErrorAction Stop }
      } catch { $failed += $d[0] }
    }
    if ($failed.Count -gt 0) {
      # Status bleibt stehen: Arbeitsordner wird nie automatisch bereinigt, neue Updates sind gesperrt
      $noRestart = $true
      throw ('Ruecksicherung unvollstaendig (' + ($failed -join ', ') + '). Die alten Dateien liegen in ' + $alt + ', die Zuordnung steht in ' + $journal + '. Fehler: ' + $err)
    }
    # Ruecksicherung vollstaendig bestaetigt: Status entfernen; klappt das nicht, sicherheitshalber nicht neu starten
    try { if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending -Force -ErrorAction Stop } } catch { $noRestart = $true }
    throw
  }
  # Installation vollstaendig: erst Status entfernen, dann die Rueckfallkopien
  try { Remove-Item -LiteralPath $pending -Force -ErrorAction Stop }
  catch { $noRestart = $true; throw ('Update installiert, aber der Status in ' + $Work + ' konnte nicht entfernt werden.') }
  Remove-Item -LiteralPath $alt -Recurse -Force -ErrorAction SilentlyContinue
  $archive.Dispose()
  $zipStream.Dispose()
  Remove-Item -LiteralPath $zipWork -Force -ErrorAction SilentlyContinue
  if ($Elevated) { Remove-Item -LiteralPath $manifestWork -Force -ErrorAction SilentlyContinue }
  $result = 'OK ' + $Version
} catch {
  if ($archive) { try { $archive.Dispose() } catch {} }
  if ($zipStream) { try { $zipStream.Dispose() } catch {} }
  # Abschlussstatus: FEHLER = nichts veraendert bzw. vollstaendig zurueckgesetzt (Neustart erlaubt),
  # OFFEN = Ruecksicherung unvollstaendig (kein Neustart, Sicherung bleibt)
  if ($noRestart) { $result = 'OFFEN ' + $_.Exception.Message } else { $result = 'FEHLER ' + $_.Exception.Message }
}
if ($Elevated) {
  # Ergebnis nur in den eigenen, geschuetzten Arbeitsordner schreiben; Neustart macht der nicht erhoehte Prozess
  if ($workReady) { try { Publish-WorkResult $result } catch {} }
} else {
  try { $result | Out-File -LiteralPath $Log -Encoding utf8 } catch { $noRestart = $true }
  if (-not $noRestart) { Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue }
}
if ($haveLock) { try { $lock.ReleaseMutex() } catch {} }
if (-not $Elevated -and -not $noRestart) {
  # nur starten, wenn die alte Instanz beendet ist (z. B. nicht nach Ablauf der Wartefrist)
  if (Test-OldInstance) {
    try { ($result + ' Monitor Dimmer wurde nicht neu gestartet, weil die alte Instanz noch laeuft.') | Out-File -LiteralPath $Log -Encoding utf8 } catch {}
  }
  elseif ($Tray) { Start-Program $true }
  else { Start-Program $false }
}
";

        const string RepairLoader = @"
# alte Instanz an Prozess-ID und Startzeit erkennen (eine wiederverwendete Prozess-ID gilt nicht als alte Instanz)
# Startzeit ueber OpenProcess 0x1000 (QUERY_LIMITED_INFORMATION) und GetProcessTimes statt $p.StartTime: StartTime braucht
# vollen Zugriff und scheitert ohne Adminrechte an der erhoehten Instanz (Regel vom 08.12.2026, Vorbild Sync Pilot 1.132)
# Mit Administratorrechten: Startzeit direkt lesen (dort lesbar). Add-Type mit Quelltext uebersetzt ueber Dateien im
# Temp-Ordner des Benutzers, die jedes seiner Programme austauschen koennte (Regel vom 22.12.2026, ab 2.111)
function Get-PidStartTicks([int]$id) {
  if ($Elevated) { try { return (Get-Process -Id $id -ErrorAction Stop).StartTime.ToUniversalTime().Ticks } catch { return $null } }
  try {
    if (-not $script:pidTimes) {
      $s = '[DllImport(""kernel32.dll"")] public static extern IntPtr OpenProcess(int a, bool i, int p); [DllImport(""kernel32.dll"")] public static extern bool CloseHandle(IntPtr h); [DllImport(""kernel32.dll"")] public static extern bool GetProcessTimes(IntPtr h, out long c, out long e, out long k, out long u);'
      $script:pidTimes = Add-Type -MemberDefinition $s -Name 'Startzeit' -Namespace 'MonitorDimmerAlt' -PassThru
    }
    $h = $script:pidTimes::OpenProcess(0x1000, $false, $id)
    if ($h -eq [IntPtr]::Zero) { return $null }
    try {
      $c = 0L; $e = 0L; $k = 0L; $u = 0L
      if ($script:pidTimes::GetProcessTimes($h, [ref]$c, [ref]$e, [ref]$k, [ref]$u) -and $c -gt 0) { return [DateTime]::FromFileTimeUtc($c).Ticks }
      return $null
    } finally { [void]$script:pidTimes::CloseHandle($h) }
  } catch { return $null }
}
function Test-OldInstance {
  $p = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
  if (-not $p) { return $false }
  if ($ProcessStart -gt 0) { $t = Get-PidStartTicks $ProcessId; if ($t -eq $null) { return $true }; return ($t -eq $ProcessStart) }
  return $true
}
# Steuerdatei aus dem Temp-Ordner (Startdatei, Bestaetigung, Freigabe): einmal oeffnen und aus demselben Stream
# hoechstens 257 Bytes lesen; mehr als 256 Bytes oder nicht lesbar = ungueltig ($null)
function Read-Small([string]$p) {
  try {
    $fs = [System.IO.File]::Open($p, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try {
      $b = New-Object byte[] 257
      $n = 0
      while ($n -lt 257) { $k = $fs.Read($b, $n, 257 - $n); if ($k -le 0) { break }; $n += $k }
    } finally { $fs.Dispose() }
    if ($n -gt 256) { return $null }
    return [System.Text.Encoding]::ASCII.GetString($b, 0, $n).Trim()
  } catch { return $null }
}
# Ergebnis dieses Versuchs selbst anzeigen (fuer wiederhergestellte Fassungen ohne Versuchskennung): hoechstens 16 KB
# aus der eigenen Ergebnisdatei, ohne die gemeinsame Update.log anzufassen
function Show-Result([string]$file, [bool]$failed) {
  $text = $null
  try {
    $fs = [System.IO.File]::Open($file, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try {
      $b = New-Object byte[] 16385
      $n = 0
      while ($n -lt 16385) { $k = $fs.Read($b, $n, 16385 - $n); if ($k -le 0) { break }; $n += $k }
    } finally { $fs.Dispose() }
    if ($n -le 16384) { $text = (New-Object System.Text.UTF8Encoding($false)).GetString($b, 0, $n).TrimStart([char]0xFEFF).Trim() }
  } catch {}
  if (-not $text) { $text = 'OFFEN Ergebnis des Updates unbekannt.' }
  $icon = 'Warning'
  if ($text -match '^OK ') { $icon = 'Information' }
  if ($failed) {
    if ($icon -eq 'Information') { $text = $MsgDone }
    $text += ""`n`n"" + $MsgStart
    $icon = 'Warning'
  }
  $text = $text -replace '^(OK|FEHLER|ZURUECK|OFFEN) ', ''
  try {
    Add-Type -AssemblyName System.Windows.Forms
    [void][System.Windows.Forms.MessageBox]::Show($text, 'Monitor Dimmer', 'OK', $icon)
  } catch {}
}
# Neustart mit --nach-update und Versuchskennung. Nach einer Wiederherstellung ($LegacyFallback) kann die EXE aelter
# als 2.81 sein und kennt keine Kennung: Dann normal starten und das Ergebnis dieses Versuchs hier anzeigen. Die
# gemeinsame Update.log der aelteren Fassungen wird nicht mehr beschrieben (parallele Versuche ueberschreiben sich nicht).
function Start-Program([bool]$tray) {
  $modern = $true
  if ($LegacyFallback) { try { $modern = ([Version][System.Diagnostics.FileVersionInfo]::GetVersionInfo($Exe).FileVersion) -ge [Version]'2.81' } catch { $modern = $false } }
  $a = @()
  if ($modern) {
    $a += '--nach-update'
    if ($AttemptId) { $a += $AttemptId }
  }
  if ($tray) { $a += '/tray' }
  $s = @{ FilePath = $Exe; PassThru = $true; ErrorAction = 'Stop' }
  if ($a.Count -gt 0) { $s.ArgumentList = $a }
  # Start gescheitert (z. B. von Windows-Sicherheit blockiert) oder gleich wieder beendet, ohne das Ergebnis abzuholen:
  # selbst melden, sonst waere Monitor Dimmer nach dem Update ohne Hinweis weg. Kein weiterer Startversuch
  # (Regel vom 23.12.2026, ab 2.113, Vorbild Dock Pilot 1.110)
  $file = $Log
  $ok = $true
  $p = $null
  try { $p = Start-Process @s } catch { $ok = $false }
  if ($ok -and $modern) {
    try {
      if ($p.WaitForExit(5000) -and (Test-Path -LiteralPath $file) -and -not (Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($Exe)) -ErrorAction SilentlyContinue)) { $ok = $false }
    } catch {}
  }
  if (-not $modern -or -not $ok) { Show-Result $file (-not $ok) }
}
# Ergebnis im geschuetzten Arbeitsordner je Versuch, als Letztes atomar veroeffentlichen (erst .teil, dann umbenennen).
# Eine Reparatur nutzt den Arbeitsordner eines frueheren Versuchs: Der Name mit Versuchskennung haelt die Ergebnisse auseinander.
function Publish-WorkResult([string]$text) {
  $final = Join-Path $Work ('Update-' + $AttemptId + '.log')
  $part = $final + '.teil'
  $text | Out-File -LiteralPath $part -Encoding utf8 -ErrorAction Stop
  Move-Item -LiteralPath $part -Destination $final -Force -ErrorAction Stop
}
$code = $null
try {
  # hoechstens 256 KB lesen; waehrend des Lesens darf niemand schreiben (FileShare.Read)
  $fs = [System.IO.File]::Open($ScriptFile, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
  try {
    if ($fs.Length -gt 262144) { throw 'Das Reparatur-Skript ist zu gross.' }
    $b = New-Object byte[] ([int]$fs.Length)
    $n = 0
    while ($n -lt $b.Length) { $k = $fs.Read($b, $n, $b.Length - $n); if ($k -le 0) { break }; $n += $k }
    if ($n -ne $b.Length) { throw 'Das Reparatur-Skript ist unvollstaendig.' }
  } finally { $fs.Dispose() }
  $sha = [System.Security.Cryptography.SHA256]::Create()
  $h = [System.BitConverter]::ToString($sha.ComputeHash($b)).Replace('-', '')
  $sha.Dispose()
  if ($h -cne $ScriptHash) { throw 'Das Reparatur-Skript wurde veraendert.' }
  $code = (New-Object System.Text.UTF8Encoding($false, $true)).GetString($b)
} catch {
  # nichts veraendert. Erhoeht: ohne Ergebnisdatei beenden (Neustarthelfer: Ergebnis unbekannt, kein Neustart).
  # Ohne Adminrechte: FEHLER ins Protokoll und die bisherige Version wieder starten.
  if (-not $Elevated) {
    $msg = 'FEHLER Reparatur-Skript nicht geladen, nichts veraendert: ' + $_.Exception.Message
    try { $msg | Out-File -LiteralPath $Log -Encoding utf8 } catch {}
    $deadline = (Get-Date).AddSeconds(60)
    while ((Test-OldInstance) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
    if (-not (Test-OldInstance)) { Start-Program ([bool]$Tray) }
  }
  exit 1
}
. ([scriptblock]::Create($code))
";

        const string RepairScript = @"
$ErrorActionPreference = 'Stop'
# Regex mit Zeitlimit (250 ms) fuer das Journal (fremde Daten): Treffer als Gruppenliste, kein Treffer = $null,
# Zeitueberschreitung = nicht eindeutig pruefbar (Abbruch ohne Aenderung, Ergebnis OFFEN)
function Match-Rx([string]$s, [string]$p) {
  try { $m = [regex]::Match($s, $p, [System.Text.RegularExpressions.RegexOptions]::None, [TimeSpan]::FromMilliseconds(250)) }
  catch [System.Text.RegularExpressions.RegexMatchTimeoutException] { throw 'Das Journal ist nicht eindeutig pruefbar (Zeitlimit).' }
  if (-not $m.Success) { return $null }
  $g = @{}
  for ($k = 0; $k -lt $m.Groups.Count; $k++) { $g[$k] = $m.Groups[$k].Value }
  return $g
}
# Zeilen begrenzt lesen (Merker, Journal): einmal oeffnen, hoechstens $max + 1 Bytes aus demselben Stream, mehr = $tooBig
# (nicht erst die Laenge pruefen und dann neu oeffnen). Kodierung wie ReadAllLines (UTF-8, Byte-Order-Mark wird erkannt).
function Read-Lines([string]$p, [int]$max, [string]$tooBig) {
  $fs = [System.IO.File]::Open($p, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
  try {
    $b = New-Object byte[] ($max + 1)
    $n = 0
    while ($n -le $max) { $k = $fs.Read($b, $n, $max + 1 - $n); if ($k -le 0) { break }; $n += $k }
  } finally { $fs.Dispose() }
  if ($n -gt $max) { throw $tooBig }
  $ms = New-Object System.IO.MemoryStream -ArgumentList $b, 0, $n
  $sr = New-Object System.IO.StreamReader -ArgumentList $ms, ([System.Text.Encoding]::UTF8), $true
  try { $t = $sr.ReadToEnd() } finally { $sr.Dispose() }
  $lr = New-Object System.IO.StringReader -ArgumentList $t
  $out = New-Object System.Collections.Generic.List[string]
  while ($null -ne ($l = $lr.ReadLine())) { $out.Add($l) }
  return ,$out.ToArray()
}
$result = $null
$noRestart = $false
$haveLock = $false
$lock = $null
$workTrusted = $false
$target = Split-Path $Exe -Parent
try {
  $deadline = (Get-Date).AddSeconds(60)
  while ((Test-OldInstance) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
  if (Test-OldInstance) { throw 'Monitor Dimmer wurde nicht beendet.' }
  # im Projektordner (Erstellen.bat neben der EXE) nie etwas zuruecksetzen
  if (Test-Path -LiteralPath (Join-Path $target 'Erstellen.bat')) { throw 'Im Projektordner wird nichts zurueckgesetzt.' }
  $running = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -eq $Exe } catch { $false } })
  if ($running.Count -gt 0) { throw 'Ein anderer Monitor-Dimmer-Prozess laeuft noch.' }
  # tatsaechliches Token pruefen: erhoeht nur, wenn das Programm es so gestartet hat
  $isAdmin = (New-Object System.Security.Principal.WindowsPrincipal([System.Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
  if ($isAdmin -and -not $Elevated) { throw 'Die Wiederherstellung laeuft unerwartet mit Administratorrechten.' }
  # erhoeht: nur mit ausdruecklicher Freigabe fuer genau diesen Versuch. Monitor Dimmer erteilt sie erst, wenn der
  # Neustarthelfer bereit ist und die Startbestaetigung geschrieben wurde; ohne Freigabe nichts veraendern.
  # Monitor Dimmer selbst mit Administratorrechten ($ParentAdmin): Das Programm hat das Skript direkt gestartet und haelt
  # den Neustarthelfer ueber eine Pipe; ohne dessen Empfangsbestaetigung beendet es das Skript, bevor es etwas aendert.
  if ($Elevated -and -not ($ParentAdmin -and -not $ReleaseFile)) {
    $released = $false
    $released = ((Read-Small $ReleaseFile) -ceq $ReleaseId)
    if (-not $released) { throw 'Die Wiederherstellung wurde nicht freigegeben.' }
  }
  # dieselbe Sperre wie das Update: nie zwei Wiederherstellungen oder Update und Wiederherstellung gleichzeitig
  $lock = New-Object System.Threading.Mutex($false, $LockName)
  try { $haveLock = $lock.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $haveLock = $true }
  if (-not $haveLock) { throw 'Ein anderes Update laeuft gerade.' }
  # unter der Sperre erneut pruefen: Eine andere Wiederherstellung kann inzwischen fertig sein
  if (-not (Test-Path -LiteralPath (Join-Path $Work 'Wiederherstellung-offen'))) { throw 'Es ist keine Wiederherstellung mehr offen.' }
  $item = Get-Item -LiteralPath $Work -Force
  if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) { throw 'Unerwarteter Arbeitsordner.' }
  if ($Elevated) {
    $admins = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')
    $system = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')
    $root = [Environment]::GetFolderPath('CommonApplicationData')
    if ((Split-Path $Work -Parent) -ne $root -or (Split-Path $Work -Leaf) -notlike ('MonitorDimmer-Update-' + $TargetId + '-*')) { throw 'Unerwarteter Arbeitsordner.' }
    $o = (Get-Acl -LiteralPath $Work).GetOwner([System.Security.Principal.SecurityIdentifier])
    if (-not ($o -eq $admins -or $o -eq $system)) { throw 'Der Arbeitsordner ist nicht geschuetzt.' }
  }
  # Erhoeht: Arbeitsordner, Journal, Ordner Alt und jede Sicherung muessen den Administratoren oder SYSTEM gehoeren,
  # duerfen keine Umleitung sein und duerfen fuer niemand anderen beschreibbar sein (wirksame ACL, ohne reine
  # Vererbungseintraege). Sonst koennte ein Prozess ohne Adminrechte untergeschobene Dateien zuruecksetzen lassen.
  $trusted = @('S-1-5-32-544', 'S-1-5-18', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
  $writeMask = 0x2 -bor 0x4 -bor 0x10 -bor 0x40 -bor 0x100 -bor 0x10000 -bor 0x40000 -bor 0x80000 -bor 0x10000000 -bor 0x40000000
  function Assert-Protected([string]$p) {
    if (-not $Elevated) { return }
    $it = Get-Item -LiteralPath $p -Force
    if ($it.Attributes -band [System.IO.FileAttributes]::ReparsePoint) { throw ('Unerwartete Umleitung: ' + $p) }
    $acl = Get-Acl -LiteralPath $p
    if ($trusted -notcontains $acl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value) { throw ('Nicht geschuetzt (Besitzer): ' + $p) }
    foreach ($rule in $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])) {
      if ($rule.AccessControlType -ne [System.Security.AccessControl.AccessControlType]::Allow) { continue }
      if ($rule.PropagationFlags -band [System.Security.AccessControl.PropagationFlags]::InheritOnly) { continue }
      if ($trusted -contains $rule.IdentityReference.Value) { continue }
      if (([int64]$rule.FileSystemRights -band $writeMask) -ne 0) { throw ('Nicht geschuetzt (Schreibrecht fuer ' + $rule.IdentityReference.Value + '): ' + $p) }
    }
  }
  Assert-Protected $Work
  function Restore-File([string]$src, [string]$dst) {
    $tmp = Join-Path (Split-Path $dst -Parent) ('.' + (Split-Path $dst -Leaf) + '.zurueck-' + [Guid]::NewGuid().ToString('N'))
    try {
      $in = [System.IO.File]::Open($src, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
      try {
        $out = [System.IO.File]::Open($tmp, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        try { $in.CopyTo($out); $out.Flush($true) } finally { $out.Dispose() }
        if ((Get-Item -LiteralPath $tmp).Length -ne $in.Length) { throw ('Ruecksicherung von ' + $dst + ' unvollstaendig.') }
      } finally { $in.Dispose() }
      if (Test-Path -LiteralPath $dst) { [System.IO.File]::Replace($tmp, $dst, [NullString]::Value) }
      else { [System.IO.File]::Move($tmp, $dst) }
    } catch {
      Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
      throw
    }
  }
  $allowed = @($Exe, (Join-Path $target $ManualName), (Join-Path $target $ManualEnName))
  $journal = Join-Path $Work 'Wiederherstellung.txt'
  # Journal vollstaendig und streng pruefen, bevor irgendetwas zurueckgesetzt wird (dieselben Regeln wie im Programm,
  # ReadMarker/ReadJournal). Passt etwas nicht: Stand ungeklaert, Merker bleibt, kein Neustart (OFFEN).
  # Formate: Format 2 ab 2.81 (Merker ""Journalformat 2"" + Alt-Ordner; Formatzeile, ""Geplant 1..n"", ""Bereit"", Hash,
  # ""Ersetzt"" Pflicht) und Format 2.75 (Merker nur Alt-Ordner; ohne ""Bereit"" und Hash, nur ohne Adminrechten).
  # Unbekannter Merker oder fehlendes Journal: ungeklaert.
  $noRestart = $true
  $markerFile = Join-Path $Work 'Wiederherstellung-offen'
  Assert-Protected $markerFile
  $altDir = Join-Path $Work 'Alt'
  $mraw = Read-Lines $markerFile 4096 'Der Status ist zu gross.'
  $mlines = @($mraw | ForEach-Object { $_.Trim().TrimStart([char]0xFEFF) } | Where-Object { $_.Length -gt 0 })
  if ($mlines.Count -eq 2 -and $mlines[0] -ceq 'Journalformat 2' -and $mlines[1] -eq $altDir) { $format2 = $true }
  elseif ($mlines.Count -eq 1 -and $mlines[0] -eq $altDir) { $format2 = $false }
  else { throw 'Der Status ist nicht lesbar.' }
  $entries = @()
  $keywords = '^(Bereit$|Journalformat 2$|Geplant |Vorher |Ersetzt )'
  if (-not (Test-Path -LiteralPath $journal -PathType Leaf)) { throw 'Das Wiederherstellungsjournal fehlt.' }
  Assert-Protected $journal
  if (Test-Path -LiteralPath $altDir) { Assert-Protected $altDir }
  $workTrusted = $true
  $lines = Read-Lines $journal 65536 'Das Wiederherstellungsjournal ist zu gross.'
  if ($lines.Count -lt 2 -or -not ($lines[0].StartsWith('Monitor Dimmer ') -or $lines[0].StartsWith('Monitor-Dimmer-Update ')) -or -not $lines[0].EndsWith(' - Wiederherstellungsjournal')) { throw 'Das Journal ist nicht lesbar.' }
  $format155 = (-not $format2) -and ($lines -ccontains 'Bereit')
  $withHash = $format2 -or $format155
  # mit Administratorrechten nur mit Pruefsummen (Journale von 2.75 haben keine: Stand ungeklaert)
  if ($Elevated -and -not $withHash) { throw 'Das Journal hat keine Pruefsummen.' }
  $planned = @()
  $i = 1
  if ($format2) {
    if ($lines[1] -cne 'Journalformat 2') { throw 'Das Journal ist nicht lesbar.' }
    $i = 2
  }
  if ($format2) { $first = 'Geplant ' } elseif ($format155) { $first = 'Bereit' } else { $first = 'Vorher ' }
  while ($i -lt $lines.Count -and -not $lines[$i].StartsWith($first)) { if (Match-Rx $lines[$i] $keywords) { throw 'Das Journal ist nicht lesbar.' }; $i++ }
  if ($format2) {
    while ($i -lt $lines.Count -and $lines[$i].StartsWith('Geplant ')) {
      $g = Match-Rx $lines[$i] '^Geplant (\d+): Ziel: (.+)$'
      if (-not $g) { throw 'Das Journal ist nicht lesbar.' }
      if ($g[1] -ne [string]($planned.Count + 1) -or $allowed -notcontains $g[2] -or $planned -contains $g[2]) { throw 'Unerwarteter Eintrag im Journal.' }
      $planned += $g[2]
      $i++
    }
    if ($planned.Count -eq 0) { throw 'Das Journal ist unvollstaendig.' }
  }
  if ($withHash) {
    if ($i -ge $lines.Count -or $lines[$i] -cne 'Bereit') { throw 'Das Journal ist unvollstaendig.' }
    $i++
  }
  $replacedLast = $true
    for (; $i -lt $lines.Count; $i++) {
      $line = $lines[$i]
      $g = Match-Rx $line '^Ersetzt (\d+)$'
      if ($g) {
        if ($entries.Count -eq 0 -or $replacedLast -or $g[1] -ne $entries[$entries.Count - 1].N) { throw 'Das Journal ist nicht lesbar.' }
        $replacedLast = $true
        continue
      }
      if ($withHash) { $g = Match-Rx $line '^Vorher (\d+): (Sicherung|Neu) \| Ziel: ([^|]+?)(?: \| Sicherungsdatei: [^|]+? \| SHA256: ([0-9A-F]{64}))? \| Hilfsdatei: ([^|]+)$' }
      else { $g = Match-Rx $line '^Vorher (\d+): (Sicherung|Neu) \| Ziel: ([^|]+?)()(?: \| Sicherungsdatei: [^|]+?)? \| Hilfsdatei: ([^|]+)$' }
      if (-not $g) { throw 'Das Journal ist nicht lesbar.' }
      $e = @{ N = $g[1]; Kind = $g[2]; Dst = $g[3]; Hash = [string]$g[4]; Tmp = $g[5] }
      if ($e.N -ne [string]($entries.Count + 1) -or ($format2 -and $entries.Count -gt 0 -and -not $replacedLast) -or $allowed -notcontains $e.Dst) { throw 'Unerwarteter Eintrag im Journal.' }
      if ($format2 -and ($entries.Count -ge $planned.Count -or $planned[$entries.Count] -ne $e.Dst)) { throw 'Unerwarteter Eintrag im Journal.' }
      if ($withHash) {
        if ($e.Kind -eq 'Sicherung' -and $e.Hash.Length -eq 0) { throw 'Das Journal ist nicht lesbar.' }
        if ($e.Kind -eq 'Neu' -and $line.Contains(' | Sicherungsdatei: ')) { throw 'Das Journal ist nicht lesbar.' }
      }
      if ($e.Kind -eq 'Sicherung') {
        $alt = Join-Path $Work 'Alt'
        $e.Bak = Join-Path $alt $e.N
        # Stromausfall zwischen Kopie und Umbenennen: die vollstaendige .teil-Datei nur mit passender Pruefsumme nehmen
        if (-not (Test-Path -LiteralPath $e.Bak -PathType Leaf) -and $e.Hash.Length -gt 0 -and (Test-Path -LiteralPath ($e.Bak + '.teil') -PathType Leaf)) { $e.Bak = $e.Bak + '.teil' }
        if (-not (Test-Path -LiteralPath $e.Bak -PathType Leaf)) { throw ('Sicherung fehlt: ' + $e.Bak) }
        Assert-Protected $alt
        Assert-Protected $e.Bak
        $bakHash = (Get-FileHash -LiteralPath $e.Bak -Algorithm SHA256).Hash
        if ($e.Hash.Length -gt 0 -and $bakHash -ne $e.Hash) { throw ('Sicherung veraendert: ' + $e.Bak) }
        $e.Hash = $bakHash
      }
      foreach ($x in $entries) { if ($x.Dst -eq $e.Dst) { throw 'Das Journal nennt ein Ziel doppelt.' } }
      $entries += ,$e
      $replacedLast = $false
  }
  # ab hier kann schon eine Datei zurueckgesetzt sein: jeder Abbruch ist OFFEN (Merker bleibt, kein Neustart)
  $failed = @()
  foreach ($e in $entries) {
    $kind = $e.Kind; $dst = $e.Dst; $tmp = $e.Tmp
    try {
      if ($kind -eq 'Sicherung') {
        $bak = $e.Bak
        $same = (Test-Path -LiteralPath $dst) -and ((Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash -eq $e.Hash)
        if (-not $same) { Restore-File $bak $dst }
      } elseif (Test-Path -LiteralPath $dst) {
        Remove-Item -LiteralPath $dst -Force
      }
      if ((Split-Path $tmp -Parent) -eq $target -and (Split-Path $tmp -Leaf) -like ('.' + (Split-Path $dst -Leaf) + '.update-*')) {
        Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
      }
    } catch { $failed += ($dst + ': ' + $_.Exception.Message) }
  }
  if ($failed.Count -gt 0) { $noRestart = $true; throw ('Wiederherstellung unvollstaendig (' + ($failed -join '; ') + ').') }
  Remove-Item -LiteralPath (Join-Path $Work 'Wiederherstellung-offen') -Force
  # vollstaendig zurueckgesetzt und Merker entfernt: Neustart erlaubt
  $noRestart = $false
  $result = 'ZURUECK Die vorherige Version wurde wiederhergestellt.'
} catch {
  if ($noRestart) { $result = 'OFFEN ' + $_.Exception.Message } else { $result = 'FEHLER ' + $_.Exception.Message }
}
if ($haveLock) { try { $lock.ReleaseMutex() } catch {} }
if ($Elevated) {
  # Ergebnis nur in einen gepruefen Arbeitsordner; sonst ohne Update.log beenden (Neustarthelfer: Ergebnis unbekannt,
  # kein Neustart)
  if (-not $workTrusted) { if ($haveLock) { try { $lock.ReleaseMutex() } catch {} }; exit 1 }
  try { Publish-WorkResult $result } catch {}
} else {
  try { $result | Out-File -LiteralPath $Log -Encoding utf8 } catch { $noRestart = $true }
  if ($result.StartsWith('ZURUECK')) { Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue }
  if (-not $noRestart -and -not (Test-OldInstance)) {
    if ($Tray) { Start-Program $true }
    else { Start-Program $false }
  }
}
";

        const string RestartScript = @"
# alte Instanz an Prozess-ID und Startzeit erkennen (eine wiederverwendete Prozess-ID gilt nicht als alte Instanz)
# Startzeit ueber OpenProcess 0x1000 (QUERY_LIMITED_INFORMATION) und GetProcessTimes statt $p.StartTime: StartTime braucht
# vollen Zugriff und scheitert ohne Adminrechte an der erhoehten Instanz (Regel vom 08.12.2026, Vorbild Sync Pilot 1.132)
# Mit Administratorrechten: Startzeit direkt lesen (dort lesbar). Add-Type mit Quelltext uebersetzt ueber Dateien im
# Temp-Ordner des Benutzers, die jedes seiner Programme austauschen koennte (Regel vom 22.12.2026, ab 2.111)
function Get-PidStartTicks([int]$id) {
  if ($Pipe) { try { return (Get-Process -Id $id -ErrorAction Stop).StartTime.ToUniversalTime().Ticks } catch { return $null } }
  try {
    if (-not $script:pidTimes) {
      $s = '[DllImport(""kernel32.dll"")] public static extern IntPtr OpenProcess(int a, bool i, int p); [DllImport(""kernel32.dll"")] public static extern bool CloseHandle(IntPtr h); [DllImport(""kernel32.dll"")] public static extern bool GetProcessTimes(IntPtr h, out long c, out long e, out long k, out long u);'
      $script:pidTimes = Add-Type -MemberDefinition $s -Name 'Startzeit' -Namespace 'MonitorDimmerAlt' -PassThru
    }
    $h = $script:pidTimes::OpenProcess(0x1000, $false, $id)
    if ($h -eq [IntPtr]::Zero) { return $null }
    try {
      $c = 0L; $e = 0L; $k = 0L; $u = 0L
      if ($script:pidTimes::GetProcessTimes($h, [ref]$c, [ref]$e, [ref]$k, [ref]$u) -and $c -gt 0) { return [DateTime]::FromFileTimeUtc($c).Ticks }
      return $null
    } finally { [void]$script:pidTimes::CloseHandle($h) }
  } catch { return $null }
}
function Test-OldInstance {
  $p = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
  if (-not $p) { return $false }
  if ($ProcessStart -gt 0) { $t = Get-PidStartTicks $ProcessId; if ($t -eq $null) { return $true }; return ($t -eq $ProcessStart) }
  return $true
}
# Steuerdatei aus dem Temp-Ordner (Startdatei, Bestaetigung, Freigabe): einmal oeffnen und aus demselben Stream
# hoechstens 257 Bytes lesen; mehr als 256 Bytes oder nicht lesbar = ungueltig ($null)
function Read-Small([string]$p) {
  try {
    $fs = [System.IO.File]::Open($p, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try {
      $b = New-Object byte[] 257
      $n = 0
      while ($n -lt 257) { $k = $fs.Read($b, $n, 257 - $n); if ($k -le 0) { break }; $n += $k }
    } finally { $fs.Dispose() }
    if ($n -gt 256) { return $null }
    return [System.Text.Encoding]::ASCII.GetString($b, 0, $n).Trim()
  } catch { return $null }
}
# Ergebnis dieses Versuchs selbst anzeigen (fuer wiederhergestellte Fassungen ohne Versuchskennung): hoechstens 16 KB
# aus der eigenen Ergebnisdatei, ohne die gemeinsame Update.log anzufassen
function Show-Result([string]$file, [bool]$failed) {
  $text = $null
  try {
    $fs = [System.IO.File]::Open($file, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try {
      $b = New-Object byte[] 16385
      $n = 0
      while ($n -lt 16385) { $k = $fs.Read($b, $n, 16385 - $n); if ($k -le 0) { break }; $n += $k }
    } finally { $fs.Dispose() }
    if ($n -le 16384) { $text = (New-Object System.Text.UTF8Encoding($false)).GetString($b, 0, $n).TrimStart([char]0xFEFF).Trim() }
  } catch {}
  if (-not $text) { $text = 'OFFEN Ergebnis des Updates unbekannt.' }
  $icon = 'Warning'
  if ($text -match '^OK ') { $icon = 'Information' }
  if ($failed) {
    if ($icon -eq 'Information') { $text = $MsgDone }
    $text += ""`n`n"" + $MsgStart
    $icon = 'Warning'
  }
  $text = $text -replace '^(OK|FEHLER|ZURUECK|OFFEN) ', ''
  try {
    Add-Type -AssemblyName System.Windows.Forms
    [void][System.Windows.Forms.MessageBox]::Show($text, 'Monitor Dimmer', 'OK', $icon)
  } catch {}
}
# Neustart mit --nach-update und Versuchskennung. Nach einer Wiederherstellung ($LegacyFallback) kann die EXE aelter
# als 2.81 sein und kennt keine Kennung: Dann normal starten und das Ergebnis dieses Versuchs hier anzeigen. Die
# gemeinsame Update.log der aelteren Fassungen wird nicht mehr beschrieben (parallele Versuche ueberschreiben sich nicht).
function Start-Program([bool]$tray) {
  $modern = $true
  if ($LegacyFallback) { try { $modern = ([Version][System.Diagnostics.FileVersionInfo]::GetVersionInfo($Exe).FileVersion) -ge [Version]'2.81' } catch { $modern = $false } }
  $a = @()
  if ($modern) {
    $a += '--nach-update'
    if ($AttemptId) { $a += $AttemptId }
  }
  if ($tray) { $a += '/tray' }
  $s = @{ FilePath = $Exe; PassThru = $true; ErrorAction = 'Stop' }
  if ($a.Count -gt 0) { $s.ArgumentList = $a }
  # Start gescheitert (z. B. von Windows-Sicherheit blockiert) oder gleich wieder beendet, ohne das Ergebnis abzuholen:
  # selbst melden, sonst waere Monitor Dimmer nach dem Update ohne Hinweis weg. Kein weiterer Startversuch
  # (Regel vom 23.12.2026, ab 2.113, Vorbild Dock Pilot 1.110)
  $file = $(if ($UserFiles) { $Log } else { $workLog })
  $ok = $true
  $p = $null
  try { $p = Start-Process @s } catch { $ok = $false }
  if ($ok -and $modern) {
    try {
      if ($p.WaitForExit(5000) -and (Test-Path -LiteralPath $file) -and -not (Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($Exe)) -ErrorAction SilentlyContinue)) { $ok = $false }
    } catch {}
  }
  if (-not $modern -or -not $ok) { Show-Result $file (-not $ok) }
}
# Ergebnis festhalten: ohne Adminrechte in der Datei je Versuch im Temp-Ordner; mit Adminrechten ($UserFiles = $false)
# nichts im Temp-Ordner des Benutzers schreiben, sondern nur im geschuetzten Arbeitsordner
# Das erhoehte Skript veroeffentlicht sein Ergebnis als Update-<Versuch>.log im Arbeitsordner; nur diese Datei zaehlt
$workLog = Join-Path $Work ('Update-' + $AttemptId + '.log')
function Write-Result([string]$text) {
  if ($UserFiles) { $text | Out-File -LiteralPath $Log -Encoding utf8 -ErrorAction Stop }
  elseif (Test-Path -LiteralPath $Work) {
    $text | Out-File -LiteralPath ($workLog + '.teil') -Encoding utf8 -ErrorAction Stop
    Move-Item -LiteralPath ($workLog + '.teil') -Destination $workLog -Force -ErrorAction Stop
  }
}
$ErrorActionPreference = 'SilentlyContinue'
$ProgressPreference = 'SilentlyContinue'
$Installer = 0
if ($Pipe) {
  # Monitor Dimmer laeuft selbst mit Administratorrechten und spricht ueber eine Pipe mit diesem Helfer: bereit melden,
  # Prozess-ID des Skripts empfangen, Handle oeffnen und den Empfang bestaetigen
  [Console]::Out.WriteLine('bereit')
  [Console]::Out.Flush()
  $s = [Console]::In.ReadLine()
  if ($s -and $s.Trim() -match '^[0-9]{1,10}$') { $Installer = [int]$s.Trim() }
} else {
  # Startbestaetigung abwarten: Monitor Dimmer schreibt nach dem Start des erhoehten Skripts dessen Prozess-ID in
  # $StartFile (oder ABBRUCH). Endet Monitor Dimmer ohne Bestaetigung bzw. kommt ABBRUCH, wurde nichts Erhoehtes gestartet.
  try { 'bereit' | Out-File -LiteralPath $ReadyFile -Encoding ascii } catch {}
  $end = (Get-Date).AddMinutes(15)
  while ((Get-Date) -lt $end) {
    if (Test-Path -LiteralPath $StartFile) {
      $s = [string](Read-Small $StartFile)
      Remove-Item -LiteralPath $StartFile -Force
      if ($s.Trim() -match '^[0-9]{1,10}$') { $Installer = [int]$s.Trim() }
      break
    }
    if (-not (Test-OldInstance)) {
      Start-Sleep -Milliseconds 500
      if (-not (Test-Path -LiteralPath $StartFile)) { break }
    } else { Start-Sleep -Milliseconds 250 }
  }
}
if ($Installer -le 0) { exit }
# Handle auf genau diesen Prozess oeffnen (SYNCHRONIZE | QUERY_LIMITED_INFORMATION). Monitor Dimmer haelt seinen eigenen
# Handle offen, bis diese Bestaetigung da ist: Die Prozess-ID kann bis dahin nicht neu vergeben werden.
$hInst = [IntPtr]::Zero
$waitNote = $null
# Mit Administratorrechten ($Pipe) ohne Add-Type: Das Prozessobjekt haelt den Handle, solange es lebt
$pInst = $null
if ($Pipe) {
  try { $pInst = [System.Diagnostics.Process]::GetProcessById($Installer); [void]$pInst.Handle }
  catch { $pInst = $null; $waitNote = 'Warten ueber Handle nicht moeglich, Rueckfall auf die Prozess-ID: ' + $_.Exception.Message }
} else { try {
  $sig = '[DllImport(""kernel32.dll"", SetLastError = true)] public static extern IntPtr OpenProcess(int access, bool inherit, int pid); [DllImport(""kernel32.dll"", SetLastError = true)] public static extern uint WaitForSingleObject(IntPtr handle, int ms); [DllImport(""kernel32.dll"")] public static extern bool CloseHandle(IntPtr handle); [DllImport(""kernel32.dll"", SetLastError = true)] public static extern bool GetProcessTimes(IntPtr handle, out long creation, out long exit, out long kernel, out long user);'
  $k32 = Add-Type -MemberDefinition $sig -Name 'Warten' -Namespace 'MonitorDimmerNeustart' -PassThru
  $hInst = $k32::OpenProcess(0x00101000, $false, $Installer)
  if ($hInst -eq [IntPtr]::Zero) { $waitNote = 'Kein Zugriff auf das Update (Windows-Fehler ' + [System.Runtime.InteropServices.Marshal]::GetLastWin32Error() + '), Rueckfall auf die Prozess-ID.' }
} catch { $waitNote = 'Warten ueber Handle nicht moeglich, Rueckfall auf die Prozess-ID: ' + $_.Exception.Message } }
# Startzeit des Installers merken, wenn Windows sie liefert (ueber den Handle oder mit eingeschraenktem Abfragerecht):
# Beim Rueckfall auf die Prozess-ID gilt ein Prozess mit anderer Startzeit nicht als der Installer (wiederverwendete ID).
# Wie Fensterpositionen wiederherstellen 2.70 (Get-StartTicks).
function Get-StartTicks([IntPtr]$h, [int]$id) {
  if ($Pipe) { return (Get-PidStartTicks $id) }
  try {
    $own = $false
    if ($h -eq [IntPtr]::Zero) { $h = $k32::OpenProcess(0x1000, $false, $id); $own = $true }
    if ($h -eq [IntPtr]::Zero) { return $null }
    try {
      $c = [long]0; $x = [long]0; $kt = [long]0; $ut = [long]0
      if ($k32::GetProcessTimes($h, [ref]$c, [ref]$x, [ref]$kt, [ref]$ut) -and $c -ne 0) { return $c }
    } finally { if ($own) { [void]$k32::CloseHandle($h) } }
  } catch {}
  return $null
}
$installerStart = Get-StartTicks $hInst $Installer
# Empfang bestaetigen: erst danach gibt Monitor Dimmer das Skript frei
if ($Pipe) {
  try { [Console]::Out.WriteLine('empfangen ' + $Installer); [Console]::Out.Flush() } catch { exit }
} else {
  try { [string]$Installer | Out-File -LiteralPath $AckFile -Encoding ascii } catch { exit }
}
# $true = laeuft noch. Liegt das Ergebnis dieses Versuchs vor, ist das Skript fertig (es schreibt es als Letztes).
# WAIT_OBJECT_0 (0) = beendet, WAIT_TIMEOUT (258) = laeuft; WAIT_FAILED: Fehlercode merken und ab dann ueber die
# Prozess-ID pruefen. Im Rueckfall gilt ein Prozess mit anderer Startzeit nicht als das Update.
# $endConfirmed: Ende belegt (Ergebnisdatei, Handle signalisiert, kein Prozess mit der ID, andere Startzeit). Nur dann
# darf der Versuchsordner geloescht werden; sonst bleibt er fuer die spaetere Bereinigung.
$unclearEnd = $null
$endConfirmed = $false
function Test-Installer {
  if (Test-Path -LiteralPath $workLog) { $script:endConfirmed = $true; return $false }
  if ($pInst) {
    try {
      if (-not $pInst.HasExited) { return $true }
      $script:endConfirmed = $true
      return $false
    } catch {
      $script:waitNote = 'Warten auf das Update fehlgeschlagen, Rueckfall auf die Prozess-ID: ' + $_.Exception.Message
      $script:pInst = $null
    }
  }
  if ($hInst -ne [IntPtr]::Zero) {
    $r = $k32::WaitForSingleObject($hInst, 0)
    if ($r -eq 0) { $script:endConfirmed = $true; return $false }
    if ($r -eq 258) { return $true }
    $script:waitNote = 'Warten auf das Update fehlgeschlagen (Windows-Fehler ' + [System.Runtime.InteropServices.Marshal]::GetLastWin32Error() + '), Rueckfall auf die Prozess-ID.'
    try { [void]$k32::CloseHandle($hInst) } catch {}
    $script:hInst = [IntPtr]::Zero
  }
  if (-not (Get-Process -Id $Installer -ErrorAction SilentlyContinue)) { $script:endConfirmed = $true; return $false }
  if ($installerStart) {
    $now = Get-StartTicks ([IntPtr]::Zero) $Installer
    if ($now -and $now -ne $installerStart) { $script:endConfirmed = $true; return $false }
    if ($now) { return $true }
  }
  # Identitaet ungeklaert (kein Handle, keine vergleichbare Startzeit): Ein Prozess mit dieser ID beweist nichts. Dann
  # zaehlt nur noch die Ergebnisdatei dieses Versuchs (oben); kommt sie nicht innerhalb von 2 Minuten, endet das Warten,
  # und ohne Ergebnis wird ein unklarer Zustand gemeldet (kein Neustart).
  if (-not $script:waitNote) { $script:waitNote = 'Das Update liess sich nur ueber die Prozess-ID verfolgen.' }
  elseif ($script:waitNote -notmatch 'nur ueber die Prozess-ID') { $script:waitNote += ' Das Update liess sich nur ueber die Prozess-ID verfolgen.' }
  if ($script:unclearEnd -eq $null) { $script:unclearEnd = (Get-Date).AddMinutes(2) }
  return ((Get-Date) -lt $script:unclearEnd)
}
# Neustart erst nach bestaetigtem Ende des Skripts, hoechstens 15 Minuten. Bei Fristablauf Fehler melden und nicht starten.
$end = (Get-Date).AddMinutes(15)
$finished = $false
while ((Get-Date) -lt $end) {
  if (-not (Test-Installer)) { $finished = $true; break }
  Start-Sleep -Milliseconds 500
}
if ($hInst -ne [IntPtr]::Zero) { try { [void]$k32::CloseHandle($hInst) } catch {} }
if (-not $finished) {
  $msg = 'OFFEN Das Update ist nach 15 Minuten nicht fertig geworden. Monitor Dimmer wurde nicht neu gestartet.'
  if ($waitNote) { $msg += ' ' + $waitNote }
  try { Write-Result $msg } catch {}
  exit
}
Start-Sleep -Milliseconds 300
$text = $null
try {
  $fs = [System.IO.File]::Open($workLog, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
  try {
    $b = New-Object byte[] 16385
    $n = 0
    while ($n -lt 16385) { $k = $fs.Read($b, $n, 16385 - $n); if ($k -le 0) { break }; $n += $k }
  } finally { $fs.Dispose() }
  if ($n -le 16384) { $text = (New-Object System.Text.UTF8Encoding($false)).GetString($b, 0, $n).TrimStart([char]0xFEFF) }
} catch {}
if ($text) { $text = $text.Trim() }
# Neustart nur bei eindeutigem Abschluss: installiert (OK), nichts veraendert bzw. vollstaendig zurueckgesetzt
# (FEHLER) oder wiederhergestellt (ZURUECK), und ohne offenen Merker
$clear = $text -and ($text -match '^(OK|FEHLER|ZURUECK) ') -and -not (Test-Path -LiteralPath (Join-Path $Work 'Wiederherstellung-offen'))
if (-not $clear) {
  if (-not $text) { $text = 'OFFEN Ergebnis des Updates unbekannt.'; if ($waitNote) { $text += ' ' + $waitNote } }
  try { Write-Result ($text + ' Monitor Dimmer wurde nicht neu gestartet.') } catch {}
  exit
}
if ($UserFiles) {
  # laesst sich das Ergebnis nicht schreiben, nicht neu starten (Download-Ordner bleibt)
  try { Write-Result $text } catch { exit }
  # Versuchsordner (Eingabedateien des Updates) nur bei belegtem Ende loeschen
  if ($Attempt -and $endConfirmed) { Remove-Item -LiteralPath $Attempt -Recurse -Force }
} elseif ($Attempt -and $endConfirmed) {
  # mit Administratorrechten liegt der Versuchsordner geschuetzt unter ProgramData
  Remove-Item -LiteralPath $Attempt -Recurse -Force
}
# alte Instanz muss beendet sein (Ladefehler kommen sehr frueh)
$deadline = (Get-Date).AddSeconds(60)
while ((Test-OldInstance) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
if (Test-OldInstance) {
  try { Write-Result ($text + ' Monitor Dimmer wurde nicht neu gestartet, weil die alte Instanz noch laeuft.') } catch {}
  exit
}
if ($Tray) { Start-Program $true }
else { Start-Program $false }
";
    }


    internal enum UpdateKind { Unknown, Current, Available, Failed, Checking }

    /// <summary>Stand der Update-Prüfung für das Info-Fenster.</summary>
    internal sealed class UpdateStatus
    {
        public readonly UpdateKind Kind;
        public readonly string Title, Detail;
        /// <summary>Technischer Originaltext für „Details“ (leer = kein „Details“).</summary>
        public string More = "";
        public UpdateStatus(UpdateKind kind, string title, string detail) { Kind = kind; Title = title; Detail = detail ?? ""; }

        /// <summary>
        /// Fehler der Prüfung als Stand: feste Kurzmeldung (Message) mit Originaltext in Data["Detail"];
        /// unbekannte Fehler nur mit „Details“. „Nur Vorabversionen“ ist kein Fehler.
        /// </summary>
        public static UpdateStatus FromError(Exception ex)
        {
            if (ex.Data.Contains("Prerelease"))
                return new UpdateStatus(UpdateKind.Unknown, L.T("Nur Vorabversionen"), L.T("Noch keine fertige Version."));
            if (ex.Data.Contains("Detail"))
                return new UpdateStatus(UpdateKind.Failed, L.T("Prüfung nicht möglich"), ex.Message) { More = ex.Data["Detail"] as string ?? "" };
            return new UpdateStatus(UpdateKind.Failed, L.T("Prüfung nicht möglich"), "") { More = ex.Message };
        }
    }

    /// <summary>Verbindung des Info-Fensters zur Update-Prüfung im Tray-Programm (wie Wake on LAN).</summary>
    internal sealed class UpdateHooks
    {
        public Func<UpdateStatus> Status;
        public Func<bool> Auto;
        public Action<bool> SetAuto;
        public Func<Task<UpdateStatus>> CheckNow;
        public Func<bool> CanInstall;
        public Action Install;
        public Action OpenPage;
        /// <summary>„Automatisch aktualisieren“ (seit 2.93 auf der Seite „Allgemein“, nicht mehr im Info-Fenster).</summary>
        public Func<bool> AutoInstall;
        public Action<bool> SetAutoInstall;
    }

    /// <summary>Symbol des Update-Stands (Segoe Fluent Icons 11 pt, nach Pixeln zentriert).</summary>
    internal sealed class StatusGlyph : Control
    {
        private readonly float k;
        private char _glyph;
        private Color _color;

        public StatusGlyph(float scale)
        {
            k = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        }

        public void Set(char glyph, Color color)
        {
            _glyph = glyph;
            _color = color;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Parent.BackColor : Ui.Card);
            if (_glyph == '\0') return;
            int gs = (int)Math.Round(11f * 96f / 72f * k);
            var img = MenuHelper.Glyph(_glyph, _color, gs);
            if (img == null) return;
            e.Graphics.DrawImage(img, (Width - gs) / 2, (Height - gs) / 2, gs, gs);
            img.Dispose();
        }
    }

    /// <summary>Hinweisleiste "Neue Version verfügbar" oben im Fenster (Referenz Wake on LAN).</summary>
    internal sealed class UpdateBar : Control
    {
        private readonly float k;
        public readonly ModernButton Install, Page, Later;

        public UpdateBar(float scale)
        {
            k = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = new Font("Segoe UI Semibold", 9.5f);
            Install = new ModernButton(L.T("Jetzt aktualisieren"), MenuHelper.Download, true, k) { Margin = Padding.Empty };
            Page = new ModernButton(L.T("Release-Seite"), MenuHelper.Globe, false, k) { Margin = Padding.Empty };
            Later = new ModernButton(L.T("Später"), MenuHelper.Clock, false, k) { Margin = Padding.Empty };
            foreach (var b in new[] { Install, Page, Later })
            {
                b.Kind = ButtonKind.Row; // Knopf in einer Zeile (32 hoch)
                Controls.Add(b);
            }
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

        /// <summary>
        /// Kurzform für wenig Platz (globale Vorgabe, Referenz Dock Pilot): passt Text nicht in eine Zeile, oben fett
        /// Headline („Neue Version x“), darunter grau Detail („Installiert ist y“).
        /// </summary>
        public string Headline { get { return _headline; } set { _headline = value; Invalidate(); } }
        public string Detail { get { return _detail; } set { _detail = value; Invalidate(); } }
        private string _headline, _detail;

        /// <summary>Getönte Füllfarbe der Leiste. Die Knöpfe füllen ihre runden Ecken mit Parent.BackColor,
        /// daher muss die Leiste diese Farbe melden (sonst Ecken in Fensterfarbe). Setzen (z. B. Theme.Apply) wird ignoriert.</summary>
        public override Color BackColor
        {
            get { return Accent.Mix(Ui.Primary, Parent != null ? Parent.BackColor : Ui.Back, 0.14); }
            set { }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Install == null || Page == null || Later == null) return; // schon beim Setzen der Schrift im Konstruktor
            int x = Width - (int)(12 * k);
            foreach (var b in new[] { Later, Page, Install })
            {
                x -= b.Width;
                b.Location = new Point(x, (Height - b.Height) / 2);
                x -= (int)(8 * k);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color back = Parent != null ? Parent.BackColor : Ui.Back;
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = MonitorForm.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8 * k))
            using (var b = new SolidBrush(Accent.Mix(Ui.Primary, back, 0.14)))
            using (var pen = new Pen(Accent.Mix(Ui.Primary, back, 0.45)))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            int x = (int)(16 * k), gs = (int)Math.Round(11f * 96f / 72f * k);
            var img = MenuHelper.Glyph(MenuHelper.Download, Ui.AccentText, gs);
            if (img != null)
            {
                g.DrawImage(img, x, (Height - gs) / 2, gs, gs);
                img.Dispose();
            }
            x += (int)(34 * k);
            int right = (Install != null ? Install.Left : Width) - (int)(12 * k);
            int w = Math.Max(10, right - x);
            var one = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            bool fits = TextRenderer.MeasureText(g, Text, Font, new Size(int.MaxValue, Height), one).Width <= w;
            if (fits || string.IsNullOrEmpty(_headline))
            {
                TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, w, Height), Ui.Text, one);
                return;
            }
            // wenig Platz: zwei Zeilen, oben fett die neue Version, darunter grau die installierte
            var flags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                        TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            using (var f1 = new Font("Segoe UI Semibold", 9.5f))
            using (var f2 = new Font("Segoe UI", 8.75f))
            {
                bool two = !string.IsNullOrEmpty(_detail);
                int h1 = TextRenderer.MeasureText(g, "Ag", f1, Size.Empty, flags).Height;
                int h2 = two ? TextRenderer.MeasureText(g, "Ag", f2, Size.Empty, flags).Height : 0;
                int top = (Height - h1 - h2) / 2;
                TextRenderer.DrawText(g, _headline, f1, new Rectangle(x, top, w, h1), Ui.Text, flags);
                if (two) TextRenderer.DrawText(g, _detail, f2, new Rectangle(x, top + h1, w, h2), Ui.Muted, flags);
            }
        }
    }

    /// <summary>Kleiner JSON-Leser (Objekte, Listen, Texte, Zahlen, true/false/null) für die GitHub-Antwort.</summary>
    internal static class MiniJson
    {
        public static object Parse(string s)
        {
            int i = 0;
            object v = Value(s, ref i, 0);
            Skip(s, ref i);
            if (i != s.Length) throw new InvalidDataException("JSON: unerwartete Zeichen am Ende.");
            return v;
        }

        private static void Skip(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        /// <summary>Höchste Verschachtelungstiefe: tiefer verschachtelte Antworten werden abgelehnt statt den Stapel zu sprengen.</summary>
        private const int MaxDepth = 64;

        private static object Value(string s, ref int i, int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException("JSON: zu tief verschachtelt.");
            Skip(s, ref i);
            if (i >= s.Length) throw new InvalidDataException("JSON: unerwartetes Ende.");
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>();
                i++;
                Skip(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    Skip(s, ref i);
                    string key = Str(s, ref i);
                    Skip(s, ref i);
                    Expect(s, ref i, ':');
                    d[key] = Value(s, ref i, depth + 1);
                    Skip(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, '}');
                    return d;
                }
            }
            if (c == '[')
            {
                var l = new List<object>();
                i++;
                Skip(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Value(s, ref i, depth + 1));
                    Skip(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, ']');
                    return l;
                }
            }
            if (c == '"') return Str(s, ref i);
            if (Word(s, ref i, "true")) return true;
            if (Word(s, ref i, "false")) return false;
            if (Word(s, ref i, "null")) return null;
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == start) throw new InvalidDataException("JSON: unerwartetes Zeichen '" + c + "'.");
            double num;
            double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out num);
            return num;
        }

        private static bool Word(string s, ref int i, string w)
        {
            if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) return false;
            i += w.Length;
            return true;
        }

        private static void Expect(string s, ref int i, char c)
        {
            if (i >= s.Length || s[i] != c) throw new InvalidDataException("JSON: '" + c + "' erwartet.");
            i++;
        }

        private static string Str(string s, ref int i)
        {
            Expect(s, ref i, '"');
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new InvalidDataException("JSON: Text ohne Ende.");
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) throw new InvalidDataException("JSON: Text ohne Ende.");
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new InvalidDataException("JSON: \\u unvollständig.");
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: sb.Append(e); break; // \" \\ \/
                }
            }
        }
    }
}
