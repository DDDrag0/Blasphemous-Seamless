using System;
using System.Collections.Generic;
using System.Globalization;
using Blasphemous.ModdingAPI;
using Framework.Managers;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Enemies.Swimmer;
using Gameplay.GameControllers.Enemies.Swimmer.AI;
using Gameplay.GameControllers.Enemies.Swimmer.Attack;
using Gameplay.GameControllers.Penitent;
using HarmonyLib;
using UnityEngine;

namespace Blasphemous.Multiplayer.Client
{
    /// <summary>
    /// T15 - THE BLIND ContactAttack OF THE SWIMMER (the Dirt Diver).
    ///
    /// THE DEFECT. <c>SwimmerBehaviour.Attack()</c> asks the game's own gate
    /// <c>SwimmerAttack.IsTargetTouched</c> and then calls
    /// <c>swimmerAttack.ContactAttack(Core.Logic.Penitent)</c> - the LOCAL Penitent, written by hand.
    /// The gate is raised by <c>AttackArea.OnTriggerEnter2D</c> for EVERY collider on its layer mask,
    /// and the mod's aggro proxy stands on the "Penitent" layer. So the ally's proxy entering the
    /// swimmer's attack area is enough for the LOCAL player to be hit, although it was the other
    /// player standing there: measured session 3, 33/33 <c>[DannoVita] su=locale</c>, 0 inoltri,
    /// proxy accepted. The animation event <c>SwimmerAnimatorInyector.Attack()</c> calls the same
    /// method, so on a puppet the mod's own playback of the clip fires it too.
    ///
    /// THE CURE. The hit goes to what the AttackArea ACTUALLY touched, through the game's own
    /// <c>EnemyAttack.ContactAttack(IDamageable)</c>:
    ///   * only the local Penitent inside -> the original method runs, unchanged;
    ///   * the proxy inside -> the proxy's <see cref="IDamageable"/> is the target:
    ///     <see cref="CoopRemoteTargetDamageable.Damage"/> forwards the hit to the peer
    ///     (<see cref="EnemyHitPeer.Forward"/>), where the victim's own Penitent takes it;
    ///   * both inside -> both are hit (the local one and the forwarded one);
    ///   * the gate is open but neither is inside -> nobody is hit (the blind blow is refused).
    ///
    /// THE TWIN. On a PUPPET the method is skipped entirely: the owner is the only attacker of this
    /// swing (its own local hit + the forwarded proxy hit). The puppet's clip still plays; without
    /// this, the owner would forward a hit to the peer AND the puppet would forward its own, while
    /// each machine would also hit its own local Penitent for a blow whose owner says otherwise.
    ///
    /// NOT TOUCHED: <c>AttackArea</c>, its trigger logic, <c>SwimmerAttack.IsTargetTouched</c>, the
    /// <c>ContactAttack</c> implementation of the game. READ-ONLY on the game state: the only
    /// methods called are the game's own (<c>OverlappedEntities</c>, <c>ContactAttack</c>).
    ///
    /// ONE new Harmony target: <c>SwimmerBehaviour.Attack</c>. The gate goes from 277 to 278
    /// (declared here and in the referto).
    /// </summary>
    [HarmonyPatch(typeof(SwimmerBehaviour), nameof(SwimmerBehaviour.Attack))]
    internal static class SwimmerContactTarget_Patch
    {
        private static bool Prefix(SwimmerBehaviour __instance)
        {
            try
            {
                if (__instance == null)
                    return true; // not our call to make

                Swimmer swimmer = __instance.Swimmer;
                if (swimmer == null)
                    return true; // the original returns immediately too

                SwimmerAttack attack = swimmer.EntityAttack as SwimmerAttack;
                if (attack == null)
                    return true; // different attack type: abstain

                // The same area the game subscribes to in SwimmerAttack.OnStart.
                AttackArea area = swimmer.GetComponentInChildren<AttackArea>();
                if (area == null)
                    return true; // cannot measure what was touched: abstain

                // THE TWIN: on the puppet the owner is the only attacker of this swing.
                if (EnemySyncManager.IsPuppet(swimmer))
                {
                    SwimmerContactGuard.ReportPuppet(swimmer, area);
                    return false;
                }

                // The game's gate stays the gate: when it is closed the original does nothing.
                if (!attack.IsTargetTouched)
                    return true;

                Penitent local = Core.Logic.Penitent;
                bool localTouched = false;
                IDamageable proxyTarget = null;

                GameObject[] overlapped = area.OverlappedEntities();
                if (overlapped != null)
                {
                    for (int i = 0; i < overlapped.Length; i++)
                    {
                        GameObject go = overlapped[i];
                        if (go == null)
                            continue;

                        if (EnemySyncManager.IsRemoteTargetProxy(go))
                        {
                            if (proxyTarget == null)
                                proxyTarget = go.GetComponentInParent<IDamageable>();
                            continue;
                        }

                        if (local != null && !localTouched &&
                            (go == local.gameObject || go.transform.IsChildOf(local.transform) ||
                             go.GetComponentInParent<Penitent>() == local))
                        {
                            localTouched = true;
                        }
                    }
                }

                // The gate says someone touched the area, but at the hit frame neither the local
                // Penitent nor the proxy is inside: there is no victim. The original would hit the
                // local Penitent anyway - that is the blind blow, and here it is refused.
                if (!localTouched && proxyTarget == null)
                {
                    SwimmerContactGuard.ReportBlind(swimmer, area);
                    return false;
                }

                // Only the local Penitent: the original does exactly this. Leave it alone.
                if (proxyTarget == null)
                    return true;

                // The proxy (the other player) is inside. Hit what the area touched, through the
                // game's own ContactAttack: the local Penitent too if it is inside, then the proxy
                // -> CoopRemoteTargetDamageable.Damage -> EnemyHitPeer.Forward -> the peer's Penitent.
                if (localTouched && local != null)
                    attack.ContactAttack(local);

                attack.ContactAttack(proxyTarget);
                SwimmerContactGuard.ReportProxy(swimmer, area, localTouched);
                return false;
            }
            catch (Exception)
            {
                // A guard must never cost the game its attack: on any fault the original runs.
                return true;
            }
        }
    }

    /// <summary>
    /// Markers of the T15 cure, prefix <c>[T15]</c>, one line per kind and per enemy at most every
    /// <see cref="LOG_COOLDOWN"/> seconds after the first (which speaks at once); the deferred
    /// lines carry the count. Never throws. READ-ONLY on the game: only log lines.
    /// </summary>
    internal static class SwimmerContactGuard
    {
        internal const string Marker = "[T15]";

        private const float LOG_COOLDOWN = 2f;

        /// <summary>Bound on remembered (kind, enemy) pairs; past it the table restarts.</summary>
        private const int MAX_RECORDS = 128;

        private class Record
        {
            public float Last;
            public int Count;
        }

        private static readonly Dictionary<string, Record> _records = new Dictionary<string, Record>();
        private static int _blind;
        private static int _proxy;
        private static int _puppet;

        /// <summary>The gate was open but neither the local Penitent nor the proxy is in the area.</summary>
        internal static void ReportBlind(Swimmer swimmer, AttackArea area)
        {
            Report("cieco", swimmer, area, "localeToccato=False", "proxy=False",
                "colpo cieco fermato: il cancello del gioco era aperto ma l'AttackArea non tocca " +
                "ne' il Penitent locale ne' il proxy", ref _blind);
        }

        /// <summary>The AttackArea touched the proxy: the hit goes to the proxy (forwarded).</summary>
        internal static void ReportProxy(Swimmer swimmer, AttackArea area, bool localTouched)
        {
            Report("proxy", swimmer, area,
                "localeToccato=" + (localTouched ? "True" : "False"), "proxy=True",
                "proxy colpito al posto del locale: l'AttackArea tocca il proxy, il colpo va " +
                "all'IDamageable del proxy (EnemyHitPeer.Forward)", ref _proxy);
        }

        /// <summary>The puppet's Attack event was skipped: the owner is the only attacker.</summary>
        internal static void ReportPuppet(Swimmer swimmer, AttackArea area)
        {
            Report("puppet", swimmer, area, "localeToccato=?", "proxy=?",
                "Attack saltato sul puppet: l'owner esegue il colpo e inoltra al proxy", ref _puppet);
        }

        private static void Report(string kind, Swimmer swimmer, AttackArea area,
                                   string localTouched, string proxy, string what, ref int total)
        {
            try
            {
                total++;

                string key = kind + "|" + swimmer.GetInstanceID();
                Record record;
                if (!_records.TryGetValue(key, out record))
                {
                    if (_records.Count >= MAX_RECORDS)
                        _records.Clear();

                    record = new Record();
                    _records[key] = record;
                }

                record.Count++;

                if (record.Count > 1 && Time.time - record.Last < LOG_COOLDOWN)
                    return;

                record.Last = Time.time;

                ModLog.Info($"{Marker} {what} · nemico={swimmer.GetType().Name} " +
                            $"area={NameOf(area)} {localTouched} {proxy} " +
                            $"pos={Pos(swimmer)} casi={record.Count} totale={total} t={Tempo()}");
            }
            catch (Exception)
            {
                // A marker must never stop the hit: there is nothing else to do here.
            }
        }

        private static string NameOf(AttackArea area)
        {
            try
            {
                return area == null || area.gameObject == null ? "?" : area.gameObject.name;
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static string Pos(Swimmer swimmer)
        {
            try
            {
                Vector3 p = swimmer.transform.position;
                return "(" + p.x.ToString("F1", CultureInfo.InvariantCulture) + ", " +
                             p.y.ToString("F1", CultureInfo.InvariantCulture) + ")";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static string Tempo()
        {
            return Time.time.ToString("F1", CultureInfo.InvariantCulture);
        }
    }
}
