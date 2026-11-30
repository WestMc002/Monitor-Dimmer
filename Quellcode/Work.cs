// Monitor Dimmer – Hintergrundarbeit zählen und vor einem Update anhalten
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;

namespace MonitorDimmer
{
    /// <summary>
    /// Laufende Hintergrundarbeit (Aktionen und Skripte beim Profilwechsel, „Jetzt testen“) und die Sperre für ein Update:
    /// Ab der Bestätigung eines Updates startet keine neue Arbeit mehr (Aktionen beim Profilwechsel werden zurückgestellt),
    /// laufende Arbeit wird abgewartet und unmittelbar vor dem Start des Update-Skripts noch einmal geprüft. Scheitert das
    /// Update oder wird es verschoben, geht die Sperre wieder auf (globale Vorgabe „Hintergrundarbeit vor dem Beenden“,
    /// Vorbild Sync Pilot 1.113, Runner.CloseGate, und Dock Pilot 1.91, Work.cs).
    /// </summary>
    internal static class Work
    {
        private static int _running;
        private static volatile bool _closed;

        /// <summary>Anzahl laufender bzw. anstehender Arbeiten.</summary>
        public static int Running { get { return Thread.VolatileRead(ref _running); } }

        /// <summary>Sperre für ein Update ist gesetzt: keine neue Hintergrundarbeit starten.</summary>
        public static bool GateClosed { get { return _closed; } }

        /// <summary>Arbeit anmelden, wenn die Sperre offen ist; false = zurückstellen.</summary>
        public static bool TryEnter()
        {
            Interlocked.Increment(ref _running);
            if (!_closed) return true;
            Interlocked.Decrement(ref _running);
            return false;
        }

        /// <summary>Arbeit ohne Rücksicht auf die Sperre anmelden (z. B. Aktionen beim Beenden).</summary>
        public static void Enter() { Interlocked.Increment(ref _running); }

        public static void Leave()
        {
            if (Interlocked.Decrement(ref _running) < 0) Interlocked.Exchange(ref _running, 0);
        }

        public static void CloseGate() { _closed = true; }

        public static void OpenGate() { _closed = false; }

        /// <summary>Wartet höchstens timeoutMs, bis keine Arbeit mehr läuft; true = nichts läuft.</summary>
        public static bool WaitIdle(int timeoutMs)
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (Running > 0)
            {
                if (DateTime.UtcNow >= until) return false;
                Thread.Sleep(200);
            }
            return true;
        }
    }
}
