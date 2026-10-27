using System;
using System.Collections.Generic;
using System.Globalization;
using Blasphemous.ModdingAPI;
using Framework.Managers;
using Gameplay.GameControllers.Entities;
using HarmonyLib;
using UnityEngine;

namespace Blasphemous.Multiplayer.Client
{
    /// <summary>
    /// T15 MARKER - the only Harmony patch of this pair: it makes <c>AttackArea</c>, the channel that
    /// was MUTE, say who touches it.
    ///
    /// The symptom it makes measurable: <c>SwimmerBehaviour.Attack()</c> (<c>:212</c>) calls
    /// <c>ContactAttack(Core.Logic.Penitent)</c> - the LOCAL Penitent, written by hand - gated only by
    /// <c>swimmerAttack.IsTargetTouched</c>, which <c>AttackArea.OnTriggerEnter2D</c> raises for
    /// EVERY collider on its layer mask. The mod's aggro proxy (the teammate) stands on the
    /// <c>Penitent</c> layer, so its entry alone is enough for the local player to take the hit.
    /// Before this patch nothing in the log said which collider entered which attack area: the
    /// claim "the ally touched it" could not be checked from a session.
    ///
    /// POSTFIX, not Prefix: it cannot skip, replace or alter the original method - it only reads.
    /// The entry is logged AFTER the game's own gate, so <c>accettato=</c> is the game's verdict,
    /// not a re-implementation of it.
    ///
    /// ONE target, deliberately: a second one on <c>OnTriggerExit2D</c> would raise the Harmony
    /// count (275 -> 276, after the NU1 one on <c>JarThrowerAnimator.ThrowJar</c>) and would not
    /// measure anything new - the blind blow is latched on ENTRY
    /// (<c>IsTargetTouched</c>); the exit only clears it. Says so also in the report.
    /// </summary>
    [HarmonyPatch(typeof(AttackArea), "OnTriggerEnter2D")]
    internal static class AttackAreaEntryProxyGuard_Patch
    {
        private static void Postfix(AttackArea __instance, Collider2D col)
        {
            AttackAreaProxyGuard.Report(__instance, col);
        }
    }

    /// <summary>
    /// The logging half of the <c>[ProxyGuard]</c> family (same prefix as
    /// <see cref="ProxyDamageGuard"/>): ONE line per (area, entrant, room), never a flood.
    ///
    /// Line, one per pair:
    /// <code>
    /// [ProxyGuard] entrata chi=CoopRemoteProxy layer=Penitent area=AttackArea padrone=Swimmer
    ///               nemico=Swimmer accettato=True proxy=True stanza=D02Z01S03 pos=(-328.0, 82.0)
    /// </code>
    /// <c>accettato=</c> is the game's layer gate (<c>enemyLayerMask</c> vs the collider's layer),
    /// <c>proxy=</c> says whether the object is this mod's stand-in for the other player,
    /// <c>nemico=</c> the class of the entity that owns the attack area.
    ///
    /// THE RATE LIMIT (measured: 299 lines / 57.8 KB = 17.3% of a 248 s log, 250 of them
    /// <c>accettato=False</c> - see <c>scratch\VERIFICA-ROCKTHROWER-E-LOG.md</c> §(c)): the key is
    /// the PAIR by name (area, entrant, room), not the instance ids. With instance ids every
    /// re-entry of the repositioned proxy was a "new" pair, so the old dedup never fired.
    ///
    /// The entries that COUNT are never silenced: <c>accettato=True</c> (the game let the collider
    /// through) and <c>proxy=True</c> (this mod's stand-in for the other player) are exactly what
    /// T15 needs to be measured. They speak every time they happen, up to a session ceiling; past
    /// it they fall back to one line per pair like the others, and say so once.
    ///
    /// READ-ONLY: nothing is written, no damage is changed, no method of the game is called.
    /// </summary>
    internal static class AttackAreaProxyGuard
    {
        /// <summary>
        /// Bound on the (area, entrant) pairs kept per session. Beyond it the dedup restarts with a
        /// line saying so: the previous 4950-line flood is the precedent this limit exists for.
        /// </summary>
        private const int MAX_VISTI = 512;

        /// <summary>
        /// How many lines the USEFUL entries (<c>accettato=True</c> or <c>proxy=True</c>) may write
        /// per session without any dedup. A ceiling exists because "never suppress" without a bound
        /// would be the old flood with a new name; 256 is ~5x what the measured session produced.
        /// </summary>
        private const int TETTO_UTILI = 256;

        /// <summary>How many times each (area, entrant, room) pair was seen, keyed by name.</summary>
        private static readonly Dictionary<string, Vista> _viste = new Dictionary<string, Vista>();

        /// <summary>Entries seen while a session existed: the denominator of the cut.</summary>
        private static int _ingressi;

        /// <summary>Entries seen but NOT written: the measure of the rate limit itself.</summary>
        private static int _soppressi;

        /// <summary>Useful entries written without dedup, against <see cref="TETTO_UTILI"/>.</summary>
        private static int _utiliScritti;

        /// <summary>How many times a pair has been seen, and so whether the line is a first or a repeat.</summary>
        private class Vista
        {
            public int Count;
        }

        /// <summary>
        /// Logs one entry. Every field is read, nothing is inferred; any fault logs once and stops
        /// (a marker must never break the game's collision handling).
        /// </summary>
        internal static void Report(AttackArea area, Collider2D col)
        {
            try
            {
                if (area == null || col == null)
                    return;

                GameObject oggetto = col.gameObject;
                if (oggetto == null)
                    return;

                // Only while a session exists: the proxy this marker exists for does not exist
                // otherwise, and AttackArea fires for every weapon swing of the whole game.
                if (!Connesso())
                    return;

                string stanza = Stanza();
                Entity padrone = area.Entity;
                int layer = oggetto.layer;

                // The same test the game does before it notifies: read here, not re-applied.
                bool accettato = (area.enemyLayerMask.value & (1 << layer)) != 0;
                bool proxy = EnemySyncManager.IsRemoteTargetProxy(oggetto);
                bool utile = accettato || proxy;

                _ingressi++;

                string chiave = Chiave(area, padrone, oggetto, layer, stanza);

                if (!_viste.TryGetValue(chiave, out Vista vista))
                {
                    if (_viste.Count >= MAX_VISTI)
                    {
                        _viste.Clear();
                        ModLog.Info($"{ProxyDamageGuard.Marker} elenco svuotato (oltre {MAX_VISTI} coppie " +
                                    "area/oggetto): le righe ripartono una per coppia, non e' un flood");
                    }

                    vista = new Vista();
                    _viste[chiave] = vista;
                }

                vista.Count++;

                // THE RATE LIMIT. First sighting of a pair: always written. Repeats: written only
                // for the entries that count, and only until the session ceiling.
                bool scrivi = vista.Count == 1 || (utile && _utiliScritti < TETTO_UTILI);
                if (!scrivi)
                {
                    _soppressi++;
                    return;
                }

                if (utile)
                {
                    if (_utiliScritti == TETTO_UTILI)
                        ModLog.Info($"{ProxyDamageGuard.Marker} tetto degli ingressi utili raggiunto " +
                                    $"({TETTO_UTILI}): da qui una riga per coppia, come le altre - " +
                                    "il totale resta in fondo alla sessione");

                    _utiliScritti++;
                }

                // Only a repeat carries the counter, so the FIRST line of a pair is byte-identical
                // to what the marker wrote before the rate limit existed.
                string ripetuto = vista.Count > 1 ? $" (ripetuto {vista.Count} volte)" : string.Empty;

                ModLog.Info($"{ProxyDamageGuard.Marker} entrata " +
                            $"chi={Nome(oggetto)} layer={NomeLayer(layer)} " +
                            $"area={Nome(area.gameObject)} " +
                            $"padrone={(padrone == null || padrone.gameObject == null ? "?" : Nome(padrone.gameObject))} " +
                            $"nemico={(padrone == null ? "no" : padrone.GetType().Name)} " +
                            $"accettato={accettato} proxy={proxy} " +
                            $"stanza={stanza} pos={Pos(oggetto.transform.position)}{ripetuto}");
            }
            catch (Exception e)
            {
                try
                {
                    ModLog.Error($"{ProxyDamageGuard.Marker} AttackArea riga fallita ({e.GetType().Name}): " +
                                 $"{e.Message} - il marker tace, il gioco no");
                }
                catch
                {
                    // A marker that throws while reporting that it threw must not break anything.
                }
            }
        }

        /// <summary>
        /// Session total of the rate limit, printed at the end of the session and inside the
        /// "multiplayer sync" summary. Without it a suppressed line would simply be gone: the two
        /// numbers say how much the log shrank AND that nothing was lost, it was counted.
        /// Never throws (it only interpolates two ints).
        /// </summary>
        internal static string Summary()
        {
            return $"proxyGuard: {_ingressi} ingressi, {_soppressi} soppressi";
        }

        /// <summary>Reads the connection state; false on any doubt (silence costs less than noise).</summary>
        private static bool Connesso()
        {
            try
            {
                return Main.Multiplayer != null &&
                       Main.Multiplayer.NetworkManager != null &&
                       Main.Multiplayer.NetworkManager.IsConnected;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>The room, part of the key: the next visit speaks again.</summary>
        private static string Stanza()
        {
            try
            {
                return Core.LevelManager == null || Core.LevelManager.currentLevel == null
                    ? "?"
                    : Core.LevelManager.currentLevel.LevelName;
            }
            catch
            {
                return "?";
            }
        }

        /// <summary>
        /// The rate-limit key: (area, entrant, room) read by NAME, not by instance id. Instance ids
        /// made every pair unique, so the same attack area on the same enemy spoke again at every
        /// re-entry of the repositioned proxy - 299 lines, 250 of them <c>accettato=False</c>.
        /// The layer travels too, because <c>accettato=</c> is the layer gate.
        /// </summary>
        private static string Chiave(AttackArea area, Entity padrone, GameObject oggetto, int layer, string stanza)
        {
            string dove = area == null || area.gameObject == null ? "?" : Nome(area.gameObject);
            string chi = padrone == null || padrone.gameObject == null
                ? "?"
                : Nome(padrone.gameObject) + ":" + padrone.GetType().Name;

            return dove + "|" + chi + "|" + Nome(oggetto) + "|" +
                   layer.ToString(CultureInfo.InvariantCulture) + "|" + stanza;
        }

        private static string Nome(GameObject ogg)
        {
            try
            {
                if (ogg == null || string.IsNullOrEmpty(ogg.name))
                    return "(no name)";

                return ogg.name.Replace("(Clone)", string.Empty).Trim();
            }
            catch
            {
                return "?";
            }
        }

        /// <summary>Layer name, or the bare number when the project left it unnamed.</summary>
        private static string NomeLayer(int layer)
        {
            try
            {
                string nome = LayerMask.LayerToName(layer);
                return string.IsNullOrEmpty(nome)
                    ? layer.ToString(CultureInfo.InvariantCulture)
                    : nome;
            }
            catch
            {
                return "?";
            }
        }

        /// <summary>Coordinates with the invariant decimal separator: two logs must compare.</summary>
        private static string Pos(Vector3 posizione)
        {
            return "(" + posizione.x.ToString("F1", CultureInfo.InvariantCulture) + ", " +
                         posizione.y.ToString("F1", CultureInfo.InvariantCulture) + ")";
        }
    }
}
