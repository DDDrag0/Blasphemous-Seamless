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
    /// count (274 -> 275) and would not measure anything new - the blind blow is latched on ENTRY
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
    /// <see cref="ProxyDamageGuard"/>): a line per (area, object, room), never a flood.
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
    /// READ-ONLY: nothing is written, no damage is changed, no method of the game is called.
    /// </summary>
    internal static class AttackAreaProxyGuard
    {
        /// <summary>
        /// Bound on the (area, object) pairs kept per session. Beyond it the dedup restarts with a
        /// line saying so: the previous 4950-line flood is the precedent this limit exists for.
        /// </summary>
        private const int MAX_VISTI = 512;

        /// <summary>Pairs already written, keyed area|object|room. The room is in the key on purpose.</summary>
        private static readonly HashSet<string> _visti = new HashSet<string>();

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

                if (_visti.Count >= MAX_VISTI)
                {
                    _visti.Clear();
                    ModLog.Info($"{ProxyDamageGuard.Marker} elenco svuotato (oltre {MAX_VISTI} coppie " +
                                "area/oggetto): le righe ripartono una per coppia, non e' un flood");
                }

                string chiave = Id(area) + "|" + Id(oggetto) + "|" + stanza;
                if (!_visti.Add(chiave))
                    return;

                Entity padrone = area.Entity;
                int layer = oggetto.layer;

                // The same test the game does before it notifies: read here, not re-applied.
                bool accettato = (area.enemyLayerMask.value & (1 << layer)) != 0;

                ModLog.Info($"{ProxyDamageGuard.Marker} entrata " +
                            $"chi={Nome(oggetto)} layer={NomeLayer(layer)} " +
                            $"area={Nome(area.gameObject)} " +
                            $"padrone={(padrone == null || padrone.gameObject == null ? "?" : Nome(padrone.gameObject))} " +
                            $"nemico={(padrone == null ? "no" : padrone.GetType().Name)} " +
                            $"accettato={accettato} proxy={EnemySyncManager.IsRemoteTargetProxy(oggetto)} " +
                            $"stanza={stanza} pos={Pos(oggetto.transform.position)}");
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

        private static string Id(UnityEngine.Object ogg)
        {
            try
            {
                return ogg.GetInstanceID().ToString(CultureInfo.InvariantCulture);
            }
            catch
            {
                return "?";
            }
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
