// Monitor Dimmer – Konfiguration laden, speichern und sichern
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MonitorDimmer
{
    internal sealed class MonitorValues
    {
        public int? Brightness;
        public int? Contrast;
    }

    internal sealed class EventHandlerDef
    {
        public string Type;
        public bool Invisible;
        public string Executable;
        public string Arguments;
        /// <summary>
        /// Exitcodes, die als Erfolg gelten (Attribut SuccessExitCodes, z. B. "0" oder "0,3010"; ab 2.109). Leer bzw.
        /// null: jeder Exitcode gilt als Erfolg, wie bisher. Mit Regel zählt ein anderer Exitcode als fehlgeschlagener
        /// Schritt (beim Zurücksetzen nach dem Beenden: Wiederholung beim nächsten Start).
        /// </summary>
        public HashSet<int> SuccessExitCodes;
    }

    internal sealed class ProcessPattern
    {
        public string Raw;
        private readonly string _glob;
        private readonly bool _fileNameOnly;
        public bool HasWildcards;
        public string Expanded;

        public ProcessPattern(string raw)
        {
            Raw = raw;
            Expanded = Environment.ExpandEnvironmentVariables(raw.Trim());
            HasWildcards = Expanded.IndexOfAny(new[] { '*', '?' }) >= 0;
            _fileNameOnly = Expanded.IndexOf('\\') < 0 && Expanded.IndexOf('/') < 0;
            _glob = Expanded.Replace('/', '\\');
        }

        /// <summary>
        /// Platzhaltervergleich für * und ? ohne reguläre Ausdrücke: höchstens Länge(Text) × Länge(Muster) Schritte, also
        /// kein aufwendiges Zurückgehen bei vielen Sternen (Muster stammen aus der Konfiguration). Groß/klein egal.
        /// </summary>
        internal static bool Glob(string text, string pattern)
        {
            if (text == null || pattern == null) return false;
            int t = 0, p = 0, star = -1, mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])))
                {
                    t++; p++;
                }
                else if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    mark = t;
                }
                else if (star >= 0)
                {
                    p = star + 1;
                    t = ++mark;
                }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        public bool Matches(string fullPath, string fileName)
        {
            if (_fileNameOnly)
                return fileName != null && Glob(fileName, _glob);
            return fullPath != null && Glob(fullPath, _glob);
        }

        /// <summary>Trifft das Muster nur über den Dateinamen zu (Fallback, wenn der volle Pfad nicht lesbar ist).</summary>
        public bool MatchesFileNameOnly(string fileName)
        {
            if (fileName == null) return false;
            if (_fileNameOnly) return Glob(fileName, _glob);
            return Glob(fileName, Path.GetFileName(_glob));
        }
    }

    internal sealed class DimmingProfile
    {
        public string Name;
        public string DisplayName;
        public bool IsUndimmed;
        public bool AutoApply;
        public bool ForegroundTracker;
        public bool MouseTracker;
        public Dictionary<int, MonitorValues> Monitors = new Dictionary<int, MonitorValues>();
        public List<ProcessPattern> Patterns = new List<ProcessPattern>();
        public List<EventHandlerDef> Handlers = new List<EventHandlerDef>();
        /// <summary>Aktionen beim Aktivieren bzw. Deaktivieren (Abschnitt &lt;Actions&gt;).</summary>
        public List<ActionDef> OnApplied = new List<ActionDef>();
        public List<ActionDef> OnUnapplied = new List<ActionDef>();

        public bool IsAutomatic { get { return AutoApply && ForegroundTracker && !IsUndimmed; } }

        public string Title { get { return !string.IsNullOrEmpty(DisplayName) ? DisplayName : IsUndimmed && Name == "Undimmed" ? L.T("Ungedimmt") : Name; } }

        public ProcessPattern FindMatch(string fullPath, string fileName, bool fileNameOnly)
        {
            foreach (var p in Patterns)
            {
                if (fileNameOnly ? p.MatchesFileNameOnly(fileName) : p.Matches(fullPath, fileName))
                    return p;
            }
            return null;
        }
    }

    internal sealed class HotkeyDef
    {
        public string Keys;
        public string Action;
        public string Profile;
    }

    /// <summary>
    /// Zeitplan: In diesem Zeitraum gelten im Leerlauf (kein Spiel, Automatik) die Monitorwerte eines Profils
    /// statt "Ungedimmt", z. B. abends dunkler. Aktionen des Profils laufen dabei nicht.
    /// </summary>
    internal sealed class ScheduleDef
    {
        public bool Enabled;
        public string Profile = "";
        public TimeSpan From = new TimeSpan(20, 0, 0);
        public TimeSpan To = new TimeSpan(7, 0, 0);

        /// <summary>Liegt die Uhrzeit im Zeitraum? "Bis" vor "Von" bedeutet über Mitternacht.</summary>
        public bool Contains(TimeSpan time)
        {
            if (From == To) return false;
            return From < To ? time >= From && time < To : time >= From || time < To;
        }

        public static bool TryParseTime(string text, out TimeSpan time)
        {
            time = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var parts = text.Trim().Replace('.', ':').Split(':');
            int h, m = 0;
            if (parts.Length < 1 || parts.Length > 2) return false;
            if (!int.TryParse(parts[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out h) || h > 23) return false;
            if (parts.Length == 2 && (!int.TryParse(parts[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out m) || m > 59)) return false;
            time = new TimeSpan(h, m, 0);
            return true;
        }

        public static string Format(TimeSpan time)
        {
            return time.Hours.ToString("00") + ":" + time.Minutes.ToString("00");
        }
    }

    internal sealed class AppConfig
    {
        public string FilePath;
        public long TraceLogFileMaxSize;
        public string TrayIconFile;
        public string ProductName = "Monitor Dimmer";
        public int UndimDelaySeconds = 3;
        public int ReapplyDelaySeconds = 3;
        /// <summary>Skripte beim Entdimmen erst ausführen, wenn das Spiel beendet ist (nicht schon beim Wegklicken).</summary>
        public bool UndimScriptsOnGameExit = true;
        /// <summary>Knöpfe und Hervorhebungen in der Windows-Akzentfarbe statt im festen Blau.</summary>
        public bool UseWindowsAccentColor = true;
        /// <summary>Helligkeit beim Profilwechsel in mehreren Schritten überblenden statt springen.</summary>
        public bool SmoothTransition = true;
        /// <summary>Sprache der Oberfläche: "" = automatisch (Windows-Anzeigesprache), "DE" oder "EN".</summary>
        public string Language = L.AutoSetting; // „Auto“ oder Code der Sprache
        public ScheduleDef Schedule = new ScheduleDef();
        public List<DimmingProfile> Profiles = new List<DimmingProfile>();
        public List<HotkeyDef> Hotkeys = new List<HotkeyDef>();
        public List<string> GameSearchFolders = new List<string>();
        public List<string> IgnoredGameFolders = new List<string>();

        public DimmingProfile Undimmed
        {
            get { return Profiles.First(p => p.IsUndimmed); }
        }

        public DimmingProfile Find(string name)
        {
            return Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        // ------------------------------------------------------------------

        /// <summary>
        /// Legt beim ersten Start die Konfiguration aus der eingebetteten Startkonfiguration (Resources\Default.xml) an.
        /// Eine vorhandene Datei wird nie überschrieben.
        /// </summary>
        public static void EnsureExists(string path)
        {
            if (File.Exists(path)) return;
            using (var rs = typeof(AppConfig).Assembly.GetManifestResourceStream("Default.xml"))
            {
                if (rs == null) throw new FileNotFoundException("Konfiguration nicht gefunden und keine Startkonfiguration eingebettet.", path);
                using (var ms = new MemoryStream())
                {
                    rs.CopyTo(ms);
                    SafeFile.WriteBytes(path, ms.ToArray(), false, true); // legt auch den Ordner an, geprüft
                }
            }
        }

        public static AppConfig Load(string path)
        {
            return Read(DataFile.LoadConfig(path, LoadOptions.None), path);
        }

        /// <summary>Eingebettete Startkonfiguration (für „Ohne Speichern weiter“, wenn die vorhandene Datei nicht lesbar ist).</summary>
        public static AppConfig LoadBuiltIn(string path)
        {
            using (var rs = typeof(AppConfig).Assembly.GetManifestResourceStream("Default.xml"))
            {
                if (rs == null) throw new FileNotFoundException("Keine Startkonfiguration eingebettet.", path);
                return Read(XDocument.Load(rs), path);
            }
        }

        private static AppConfig Read(XDocument doc, string path)
        {
            var root = doc.Root;
            var cfg = new AppConfig();
            cfg.FilePath = path;

            cfg.TraceLogFileMaxSize = ParseLong(Child(root, "TraceLogFileMaxSize"), 0);
            cfg.TrayIconFile = Text(Child(root, "CustomTrayIconFilePath"));
            string product = Text(Child(root, "CustomProductName"));
            if (!string.IsNullOrWhiteSpace(product)) cfg.ProductName = product.Trim();
            cfg.UndimDelaySeconds = (int)ParseLong(Child(root, "UndimDelaySeconds"), 3);
            cfg.ReapplyDelaySeconds = (int)ParseLong(Child(root, "ReapplyDelaySeconds"), 3);
            cfg.UndimScriptsOnGameExit = ParseBool(Text(Child(root, "UndimScriptsOnGameExit")), true);
            cfg.UseWindowsAccentColor = ParseBool(Text(Child(root, "UseWindowsAccentColor")), true);
            cfg.SmoothTransition = ParseBool(Text(Child(root, "SmoothTransition")), true);
            cfg.Language = (Text(Child(root, "Language")) ?? "").Trim();

            var sched = Child(root, "Schedule");
            if (sched != null)
            {
                cfg.Schedule.Enabled = ParseBool(Attr(sched, "Enabled"), false);
                cfg.Schedule.Profile = (Attr(sched, "Profile") ?? "").Trim();
                TimeSpan t;
                if (ScheduleDef.TryParseTime(Attr(sched, "From"), out t)) cfg.Schedule.From = t;
                if (ScheduleDef.TryParseTime(Attr(sched, "To"), out t)) cfg.Schedule.To = t;
            }

            var profilesEl = Child(root, "DimmingProfiles");
            if (profilesEl != null)
            {
                foreach (var pe in Children(profilesEl, "DimmingProfile"))
                {
                    var p = new DimmingProfile();
                    p.Name = Attr(pe, "Name") ?? ("Profil" + (cfg.Profiles.Count + 1));
                    p.DisplayName = Text(Child(pe, "DisplayName"));
                    p.IsUndimmed = ParseBool(Attr(pe, "IsDefiningUndimmedState"), false);
                    p.AutoApply = ParseBool(Attr(pe, "AutoApplicationEnabled"), false);
                    p.ForegroundTracker = ParseBool(Attr(pe, "ForegroundWindowTrackerEnabled"), true);
                    p.MouseTracker = ParseBool(Attr(pe, "MousePointerTrackerEnabled"), false);

                    var pmps = Child(pe, "PhysicalMonitorProfiles");
                    if (pmps != null)
                    {
                        foreach (var m in Children(pmps, "PhysicalMonitorProfile"))
                        {
                            int handle = (int)ParseLong(Attr(m, "Handle"), -1);
                            if (handle < 0) continue;
                            var v = new MonitorValues();
                            var b = Child(m, "BrightnessValue");
                            var c = Child(m, "ContrastValue");
                            if (b != null && !string.IsNullOrWhiteSpace(b.Value)) v.Brightness = (int)ParseLong(b, 0);
                            if (c != null && !string.IsNullOrWhiteSpace(c.Value)) v.Contrast = (int)ParseLong(c, 0);
                            p.Monitors[handle] = v;
                        }
                    }

                    var paths = Child(pe, "ProcessExecutableFilePaths");
                    if (paths != null)
                    {
                        foreach (var x in Children(paths, "ProcessExecutableFilePath"))
                        {
                            if (string.IsNullOrWhiteSpace(x.Value)) continue;
                            p.Patterns.Add(new ProcessPattern(x.Value));
                        }
                    }

                    var handlers = Child(pe, "EventHandlers");
                    if (handlers != null)
                    {
                        foreach (var h in Children(handlers, "EventHandler"))
                        {
                            var eh = new EventHandlerDef();
                            eh.Type = Attr(h, "Type") ?? "";
                            eh.Invisible = ParseBool(Attr(h, "InvisibleExecutionEnabled"), false);
                            eh.Executable = Text(Child(h, "ExecutableFilePath"));
                            eh.Arguments = Text(Child(h, "CommandLineParameters")) ?? "";
                            eh.SuccessExitCodes = ParseExitCodes(Attr(h, "SuccessExitCodes"), eh.Executable);
                            if (!string.IsNullOrWhiteSpace(eh.Executable)) p.Handlers.Add(eh);
                        }
                    }
                    var actions = Child(pe, "Actions");
                    if (actions != null)
                    {
                        ReadActions(Child(actions, "OnApplied"), p.OnApplied);
                        ReadActions(Child(actions, "OnUnapplied"), p.OnUnapplied);
                    }
                    cfg.Profiles.Add(p);
                }
            }

            if (!cfg.Profiles.Any(p => p.IsUndimmed))
            {
                var u = new DimmingProfile { Name = "Undimmed", IsUndimmed = true }; // Anzeige „Ungedimmt“ in der eingestellten Sprache (Title)
                cfg.Profiles.Insert(0, u);
                Log.Warn("Kein Profil mit IsDefiningUndimmedState gefunden - leeres Ungedimmt-Profil angelegt");
            }

            var sf = Child(root, "GameSearchFolders");
            if (sf != null)
            {
                foreach (var f in Children(sf, "Folder"))
                    if (!string.IsNullOrWhiteSpace(f.Value)) cfg.GameSearchFolders.Add(f.Value.Trim());
            }

            var ig = Child(root, "IgnoredGameFolders");
            if (ig != null)
            {
                foreach (var f in Children(ig, "Folder"))
                    if (!string.IsNullOrWhiteSpace(f.Value)) cfg.IgnoredGameFolders.Add(f.Value.Trim());
            }

            var hk = Child(root, "Hotkeys");
            if (hk != null)
            {
                foreach (var h in Children(hk, "Hotkey"))
                {
                    cfg.Hotkeys.Add(new HotkeyDef { Keys = Attr(h, "Keys"), Action = Attr(h, "Action"), Profile = Attr(h, "Profile") });
                }
            }

            foreach (var p in cfg.Profiles)
            {
                if (p.MouseTracker)
                    Log.Warn("Profil \"{0}\": MousePointerTrackerEnabled wird nicht unterstützt und ignoriert", p.Name);
            }
            return cfg;
        }

        /// <summary>Liest die Programmpfade eines Profils direkt aus der Datei.</summary>
        public static List<string> ReadProcessPaths(string configPath, string profileName)
        {
            var doc = DataFile.LoadConfig(configPath, LoadOptions.None);
            var pe = FindProfileElement(doc, profileName);
            var list = Child(pe, "ProcessExecutableFilePaths");
            if (list == null) return new List<string>();
            return Children(list, "ProcessExecutableFilePath").Select(x => x.Value.Trim()).Where(x => x.Length > 0).ToList();
        }

        /// <summary>Fügt einen Programmpfad hinzu (sortiert, ohne Doppelte).</summary>
        public static void AddProcessPath(string configPath, string profileName, string exePath)
        {
            var paths = ReadProcessPaths(configPath, profileName);
            paths.Add(exePath);
            SetProcessPaths(configPath, profileName, paths);
        }

        /// <summary>
        /// Schreibt die Programmliste eines Profils neu: alphabetisch sortiert, ohne Doppelte, einheitlich eingerückt.
        /// Auskommentierte Einträge bleiben am Ende der Liste erhalten. Vorher wird eine Sicherung angelegt (Configurations\Sicherungen).
        /// </summary>
        public static void SetProcessPaths(string configPath, string profileName, IEnumerable<string> paths)
        {
            var doc = DataFile.LoadConfig(configPath, LoadOptions.PreserveWhitespace);
            var pe = FindProfileElement(doc, profileName);
            XNamespace ns = pe.Name.Namespace;
            string pIndent = GetIndent(pe);
            string lIndent = pIndent + "  ";
            string iIndent = lIndent + "  ";

            var clean = paths.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

            var list = Child(pe, "ProcessExecutableFilePaths");
            var comments = list == null ? new List<XComment>() : list.Nodes().OfType<XComment>().ToList();

            var newList = new XElement(ns + "ProcessExecutableFilePaths");
            foreach (var p in clean) newList.Add(new XText("\n" + iIndent), new XElement(ns + "ProcessExecutableFilePath", p));
            foreach (var c in comments) newList.Add(new XText("\n" + iIndent), new XComment(c.Value));
            newList.Add(new XText("\n" + lIndent));

            if (list != null)
            {
                list.ReplaceWith(newList);
            }
            else
            {
                var before = Child(pe, "EventHandlers");
                if (before != null)
                {
                    before.AddBeforeSelf(newList, new XText("\n" + lIndent));
                }
                else
                {
                    var last = pe.Nodes().LastOrDefault() as XText;
                    if (last != null) last.AddBeforeSelf(new XText("\n" + lIndent), newList);
                    else pe.Add(new XText("\n" + lIndent), newList, new XText("\n" + pIndent));
                }
            }
            Save(doc, configPath);
        }

        /// <summary>Schreibt den Abschnitt &lt;Hotkeys&gt; neu (vorher Sicherung in Configurations\Sicherungen).</summary>
        public static void SetHotkeys(string configPath, IEnumerable<HotkeyDef> hotkeys)
        {
            var doc = DataFile.LoadConfig(configPath, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            XNamespace ns = root.Name.Namespace;
            var newList = new XElement(ns + "Hotkeys");
            foreach (var h in hotkeys)
            {
                if (string.IsNullOrWhiteSpace(h.Keys) || string.IsNullOrWhiteSpace(h.Action)) continue;
                var el = new XElement(ns + "Hotkey", new XAttribute("Keys", h.Keys.Trim()), new XAttribute("Action", h.Action.Trim()));
                if (!string.IsNullOrWhiteSpace(h.Profile)) el.Add(new XAttribute("Profile", h.Profile.Trim()));
                newList.Add(new XText("\n    "), el);
            }
            newList.Add(new XText("\n  "));
            var list = Child(root, "Hotkeys");
            if (list != null)
            {
                list.ReplaceWith(newList);
            }
            else
            {
                var profiles = Child(root, "DimmingProfiles");
                if (profiles != null) profiles.AddBeforeSelf(newList, new XText("\n\n  "));
                else root.Add(new XText("  "), newList, new XText("\n"));
            }
            Save(doc, configPath);
        }

        /// <summary>Setzt eine einfache Einstellung direkt unter dem Wurzelelement, z. B. SmoothTransition (vorher Sicherung).</summary>
        public static void SetRootValue(string configPath, string name, string value)
        {
            var doc = DataFile.LoadConfig(configPath, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            XNamespace ns = root.Name.Namespace;
            var el = Child(root, name);
            if (el != null) el.Value = value;
            else AddBeforeProfiles(root, new XElement(ns + name, value));
            Save(doc, configPath);
        }

        /// <summary>Schreibt den Zeitplan (&lt;Schedule&gt;, vorher Sicherung).</summary>
        public static void SetSchedule(string configPath, ScheduleDef schedule)
        {
            var doc = DataFile.LoadConfig(configPath, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            XNamespace ns = root.Name.Namespace;
            var el = new XElement(ns + "Schedule",
                new XAttribute("Enabled", schedule.Enabled ? "true" : "false"),
                new XAttribute("Profile", schedule.Profile ?? ""),
                new XAttribute("From", ScheduleDef.Format(schedule.From)),
                new XAttribute("To", ScheduleDef.Format(schedule.To)));
            var old = Child(root, "Schedule");
            if (old != null) old.ReplaceWith(el);
            else AddBeforeProfiles(root, el);
            Save(doc, configPath);
        }

        private static void AddBeforeProfiles(XElement root, XElement el)
        {
            var profiles = Child(root, "DimmingProfiles");
            if (profiles != null) profiles.AddBeforeSelf(el, new XText("\n\n  "));
            else root.Add(new XText("  "), el, new XText("\n"));
        }

        private static void ReadActions(XElement list, List<ActionDef> target)
        {
            if (list == null) return;
            foreach (var a in Children(list, "Action"))
            {
                string type = Attr(a, "Type");
                if (string.IsNullOrWhiteSpace(type)) continue;
                target.Add(new ActionDef { Type = type.Trim(), Value = Attr(a, "Value") ?? "", Arguments = Attr(a, "Arguments") ?? "" });
            }
        }

        /// <summary>
        /// Schreibt die Aktionen je Profil (&lt;Actions&gt; im &lt;DimmingProfile&gt;).
        /// removeHandlers: bei diesen Profilen werden die alten &lt;EventHandlers&gt; (Skripte) entfernt.
        /// </summary>
        public static void SetActions(string configPath, IEnumerable<DimmingProfile> profiles, ICollection<string> removeHandlers)
        {
            var doc = DataFile.LoadConfig(configPath, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            XNamespace ns = root.Name.Namespace;
            var profilesEl = Child(root, "DimmingProfiles");
            if (profilesEl == null) throw new InvalidOperationException("Abschnitt DimmingProfiles fehlt.");
            foreach (var p in profiles)
            {
                var pe = Children(profilesEl, "DimmingProfile")
                    .FirstOrDefault(x => string.Equals(Attr(x, "Name"), p.Name, StringComparison.OrdinalIgnoreCase));
                if (pe == null) continue;
                RemoveWithIndent(Child(pe, "Actions"));
                if (removeHandlers != null && removeHandlers.Contains(p.Name)) RemoveWithIndent(Child(pe, "EventHandlers"));
                if (p.OnApplied.Count == 0 && p.OnUnapplied.Count == 0) continue;

                var el = new XElement(ns + "Actions");
                el.Add(new XText("\n        "), ActionList(ns, "OnApplied", p.OnApplied));
                el.Add(new XText("\n        "), ActionList(ns, "OnUnapplied", p.OnUnapplied));
                el.Add(new XText("\n      "));
                var last = pe.Nodes().LastOrDefault();
                var lastText = last as XText;
                if (lastText != null) lastText.AddBeforeSelf(new XText("\n      "), el);
                else pe.Add(new XText("\n      "), el, new XText("\n    "));
            }
            Save(doc, configPath);
        }

        private static XElement ActionList(XNamespace ns, string name, List<ActionDef> list)
        {
            var el = new XElement(ns + name);
            foreach (var a in list)
            {
                var x = new XElement(ns + "Action", new XAttribute("Type", a.Type), new XAttribute("Value", a.Value ?? ""));
                if (!string.IsNullOrEmpty(a.Arguments)) x.Add(new XAttribute("Arguments", a.Arguments));
                el.Add(new XText("\n          "), x);
            }
            el.Add(new XText(list.Count > 0 ? "\n        " : ""));
            return el;
        }

        private static void RemoveWithIndent(XElement el)
        {
            if (el == null) return;
            var prev = el.PreviousNode as XText;
            if (prev != null && string.IsNullOrWhiteSpace(prev.Value)) prev.Remove();
            el.Remove();
        }

        /// <summary>Merkt Spielordner, die bei "Neue suchen" nicht mehr vorgeschlagen werden (vor DimmingProfiles).</summary>
        public static void AddIgnoredFolders(string configPath, IEnumerable<string> folders)
        {
            var doc = DataFile.LoadConfig(configPath, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            XNamespace ns = root.Name.Namespace;
            var list = Child(root, "IgnoredGameFolders");
            var existing = list == null ? new List<string>() : Children(list, "Folder").Select(x => x.Value.Trim()).ToList();
            var all = existing.Concat(folders).Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

            var newList = new XElement(ns + "IgnoredGameFolders");
            foreach (var f in all) newList.Add(new XText("\n    "), new XElement(ns + "Folder", f));
            newList.Add(new XText("\n  "));
            if (list != null)
            {
                list.ReplaceWith(newList);
            }
            else
            {
                var profiles = Child(root, "DimmingProfiles");
                var comment = new XComment(" Spielordner, die bei \"Neue / fehlende suchen\" nicht vorgeschlagen werden ");
                if (profiles != null) profiles.AddBeforeSelf(comment, new XText("\n  "), newList, new XText("\n\n  "));
                else root.Add(new XText("  "), comment, new XText("\n  "), newList, new XText("\n"));
            }
            Save(doc, configPath);
        }

        private static XElement FindProfileElement(XDocument doc, string profileName)
        {
            var profilesEl = Child(doc.Root, "DimmingProfiles");
            var pe = profilesEl == null ? null : Children(profilesEl, "DimmingProfile")
                .FirstOrDefault(x => string.Equals(Attr(x, "Name"), profileName, StringComparison.OrdinalIgnoreCase));
            if (pe == null) throw new InvalidOperationException("Profil \"" + profileName + "\" nicht gefunden.");
            return pe;
        }

        private static void Save(XDocument doc, string configPath)
        {
            ConfigBackup.Create(configPath);
            byte[] data;
            using (var ms = new MemoryStream())
            {
                var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(true), OmitXmlDeclaration = false };
                using (var w = XmlWriter.Create(ms, settings)) doc.Save(w);
                data = ms.ToArray();
            }
            // gleiche Grenze wie beim Lesen, damit nie eine Datei entsteht, die danach nicht mehr lesbar ist
            if (data.Length > SafeIo.ConfigFile) throw new DataFileException(L.F("„{0}“ wäre zu groß und wurde nicht gespeichert.", Path.GetFileName(configPath)));
            // vollständig in eine Hilfsdatei, dann in einem Schritt austauschen: Default.xml ist nie halb geschrieben
            SafeFile.WriteBytes(configPath, data, check: true);
        }

        private static string GetIndent(XElement el)
        {
            var prev = el.PreviousNode as XText;
            if (prev == null) return "      ";
            string t = prev.Value;
            int nl = t.LastIndexOf('\n');
            return nl >= 0 ? t.Substring(nl + 1) : t;
        }

        // ---------- Hilfsfunktionen (Namensraum-unabhängig) ----------

        private static XElement Child(XElement parent, string localName)
        {
            if (parent == null) return null;
            return parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);
        }

        private static IEnumerable<XElement> Children(XElement parent, string localName)
        {
            return parent.Elements().Where(e => e.Name.LocalName == localName);
        }

        private static string Attr(XElement el, string name)
        {
            var a = el.Attribute(name);
            return a == null ? null : a.Value;
        }

        private static string Text(XElement el)
        {
            return el == null ? null : el.Value.Trim();
        }

        private static long ParseLong(XElement el, long def)
        {
            return el == null ? def : ParseLong(el.Value, def);
        }

        private static long ParseLong(string s, long def)
        {
            long v;
            if (s != null && long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
            return def;
        }

        /// <summary>„0,3010“ → {0, 3010}; leer → null (jeder Exitcode gilt als Erfolg). Ungültige Teile werden mit Hinweis
        /// ignoriert; bleibt nichts Gültiges, gilt wieder jeder Exitcode.</summary>
        private static HashSet<int> ParseExitCodes(string value, string script)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var set = new HashSet<int>();
            foreach (var part in value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int n;
                if (int.TryParse(part.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out n)) set.Add(n);
                else Log.Warn("SuccessExitCodes von \"{0}\": \"{1}\" ist kein Exitcode - ignoriert", script, part.Trim());
            }
            return set.Count > 0 ? set : null;
        }

        private static bool ParseBool(string s, bool def)
        {
            if (string.IsNullOrWhiteSpace(s)) return def;
            s = s.Trim();
            if (s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
            if (s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
            return def;
        }
    }

    /// <summary>
    /// Versionierte Sicherungen der Konfiguration in Configurations\Sicherungen,
    /// z. B. Default_2026-10-29_153012.xml. Die neuesten <see cref="Keep"/> bleiben erhalten.
    /// </summary>
    internal static class ConfigBackup
    {
        public const int Keep = 50;

        public static string Folder(string configPath)
        {
            return Path.Combine(Path.GetDirectoryName(configPath), "Sicherungen");
        }

        /// <summary>Sichert den aktuellen Stand, sofern er sich von der neuesten Sicherung unterscheidet.</summary>
        public static string Create(string configPath)
        {
            try
            {
                if (!File.Exists(configPath) || DataFile.Problem(configPath) != null) return null; // nicht lesbare Datei nicht sichern (verdrängt gute Sicherungen)
                string dir = Folder(configPath);
                MigrateOldBak(configPath, dir);

                byte[] current = SafeIo.ReadBytes(configPath, SafeIo.ConfigFile); // einmal öffnen, Grenze beim Lesen
                if (current == null) { Log.Warn("Sicherung übersprungen: Konfiguration größer als 16 MiB"); return null; }
                string newest = List(configPath).FirstOrDefault();
                if (newest != null && SameContent(newest, current)) return newest;

                string name = Path.GetFileNameWithoutExtension(configPath);
                string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
                string dest = Path.Combine(dir, name + "_" + stamp + ".xml");
                for (int i = 2; File.Exists(dest); i++)
                    dest = Path.Combine(dir, name + "_" + stamp + "-" + i + ".xml");
                SafeFile.WriteBytes(dest, current, false, true);
                Log.Info("Sicherung angelegt: {0}", Path.GetFileName(dest));
                Prune(configPath);
                return dest;
            }
            catch (Exception ex)
            {
                Log.Error("Sicherung der Konfiguration fehlgeschlagen: {0}", ex.Message);
                return null;
            }
        }

        /// <summary>Alle Sicherungen dieser Konfiguration, neueste zuerst.</summary>
        public static List<string> List(string configPath)
        {
            string dir = Folder(configPath);
            if (!Directory.Exists(dir)) return new List<string>();
            string name = Path.GetFileNameWithoutExtension(configPath);
            return Directory.GetFiles(dir, name + "_*.xml")
                .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
                .ThenByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void Prune(string configPath)
        {
            foreach (var old in List(configPath).Skip(Keep))
            {
                try { SafeFile.DeleteFile(old); } catch { }
            }
        }

        private static bool SameContent(string file, byte[] data)
        {
            try
            {
                byte[] other = SafeIo.ReadBytes(file, data.Length); // größer als die Vergleichsdaten = verschieden
                return other != null && other.SequenceEqual(data);
            }
            catch { return false; }
        }

        /// <summary>Die frühere Einzelsicherung Default.xml.bak wird einmalig in den Sicherungsordner übernommen.</summary>
        private static void MigrateOldBak(string configPath, string dir)
        {
            string bak = configPath + ".bak";
            if (!File.Exists(bak)) return;
            try
            {
                string name = Path.GetFileNameWithoutExtension(configPath);
                string stamp = File.GetLastWriteTime(bak).ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
                string dest = Path.Combine(dir, name + "_" + stamp + ".xml");
                if (!File.Exists(dest))
                {
                    byte[] data = SafeIo.ReadBytes(bak, SafeIo.ConfigFile);
                    if (data == null) return;
                    SafeFile.WriteBytes(dest, data, false, true);
                }
                SafeFile.DeleteFile(bak);
            }
            catch { }
        }
    }
}
