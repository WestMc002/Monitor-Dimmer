// Monitor Dimmer – Begrenztes Lesen von Steuer- und Einstellungsdateien
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml.Linq;

namespace MonitorDimmer
{
    /// <summary>
    /// Dateien mit Größengrenze lesen: einmal öffnen und die Grenze beim Lesen aus demselben Stream durchsetzen
    /// (nicht erst FileInfo.Length prüfen und dann neu öffnen – dazwischen könnte die Datei wachsen oder getauscht
    /// werden). Vorbild WindowGrid, SafeIo.ReadText/ReadLines.
    /// </summary>
    internal static class SafeIo
    {
        /// <summary>Höchstgröße kleiner Einstellungsdateien (64 KiB).</summary>
        public const int SmallFile = 64 * 1024;

        /// <summary>Höchstgröße einer Konfigurationsdatei (XML, 16 MiB).</summary>
        public const int ConfigFile = 16 * 1024 * 1024;

        /// <summary>Höchstens max Bytes lesen (max + 1 werden versucht); mehr als max = null (zu groß). Fehlt die Datei: Ausnahme wie File.ReadAllBytes.</summary>
        public static byte[] ReadBytes(string path, int max)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var buf = new byte[Math.Min((long)max + 1, Math.Max(0L, fs.Length) + 1)];
                int n = 0, k;
                while (true)
                {
                    if (n == buf.Length)
                    {
                        if (n > max) break;
                        Array.Resize(ref buf, (int)Math.Min((long)max + 1, (long)buf.Length * 2));
                    }
                    k = fs.Read(buf, n, buf.Length - n);
                    if (k <= 0) break;
                    n += k;
                }
                if (n > max) return null;
                if (n != buf.Length) Array.Resize(ref buf, n);
                return buf;
            }
        }

        /// <summary>Text lesen (Byte-Order-Mark wird erkannt, sonst enc); zu groß = null.</summary>
        public static string ReadText(string path, int max, Encoding enc)
        {
            byte[] data = ReadBytes(path, max);
            if (data == null) return null;
            using (var reader = new StreamReader(new MemoryStream(data), enc, true))
                return reader.ReadToEnd();
        }

        /// <summary>Zeilen lesen wie File.ReadAllLines (Trennung an CR, LF und CR LF); zu groß = null.</summary>
        public static string[] ReadLines(string path, int max, Encoding enc)
        {
            string text = ReadText(path, max, enc);
            if (text == null) return null;
            var lines = new List<string>();
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null) lines.Add(line);
            }
            return lines.ToArray();
        }

        /// <summary>
        /// XML-Datei begrenzt laden (Kodierung erkennt XDocument wie bei XDocument.Load(path)).
        /// Zu groß = InvalidDataException (wird wie eine beschädigte Datei behandelt).
        /// </summary>
        public static XDocument LoadXml(string path, LoadOptions options)
        {
            byte[] data = ReadBytes(path, ConfigFile);
            if (data == null) throw new InvalidDataException("Die Datei „" + Path.GetFileName(path) + "“ ist zu groß (höchstens 16 MiB).");
            using (var ms = new MemoryStream(data))
                return XDocument.Load(ms, options);
        }
    }
}
