using System;
using System.Collections.Generic;
using System.Globalization;
using Blasphemous.ModdingAPI;
using HarmonyLib;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Enemies.Framework.Damage;
using Framework.Managers;
using UnityEngine;

namespace Blasphemous.Multiplayer.Client
{
    /// <summary>
    /// Implements host-authoritative enemy damage by patching <see cref="EnemyDamageArea.TakeDamage"/>.
    /// The Postfix broadcasts after the call; the same-frame guard below makes sure a call the game
    /// rejected with its own <c>accumDamage</c> early return is not reported (⑤).
    /// The host applies and broadcasts the damage; peers send damage requests to the host.
    /// Incoming remote damage is flagged via <see cref="EnemySyncManager.IsApplyingRemoteDamage"/> to prevent infinite loops.
    /// </summary>
    [HarmonyPatch(typeof(EnemyDamageArea), "TakeDamage")]
    public class EnemyDamagePatch
    {
        /// <summary>
        /// ⑤ - ONE SWING, ONE REPORT. <see cref="EnemyDamageArea.TakeDamage"/> starts with
        /// <c>if (accumDamage &gt; 0) return;</c> (IL: ldarg.0 / ldfld accumDamage / ble) and resets it
        /// in LateUpdate: the game accepts AT MOST ONE hit per frame per damage area. A Harmony
        /// Postfix runs even when the original returned early, so a second call in the same frame
        /// was never applied by the game but STILL sent its EnemyDamageRequest: the other machine
        /// subtracted it a second time (a real source of "one swing, two damage messages"). The
        /// frame of the last call is remembered per area instance: the first call of a frame is
        /// reported, any further call of the same area in that same frame is not.
        /// </summary>
        private static readonly Dictionary<int, int> _lastCallFrame = new Dictionary<int, int>();

        private const float DEDUPE_LOG_COOLDOWN = 2f;
        private static readonly Dictionary<int, int> _dedupeCount = new Dictionary<int, int>();
        private static readonly Dictionary<int, float> _dedupeLastLog = new Dictionary<int, float>();
        private static int _dedupeTotal;

        [HarmonyPostfix]
        public static void Postfix(EnemyDamageArea __instance, Hit hit)
        {
            bool repeatedThisFrame = false;
            if (__instance != null)
            {
                int areaKey = __instance.GetInstanceID();
                int lastFrame;
                if (_lastCallFrame.TryGetValue(areaKey, out lastFrame) && lastFrame == Time.frameCount)
                    repeatedThisFrame = true;

                if (_lastCallFrame.Count > 512)
                    _lastCallFrame.Clear();
                _lastCallFrame[areaKey] = Time.frameCount;
            }

            // Prevent infinite echo loops from incoming remote damage.
            if (EnemySyncManager.IsApplyingRemoteDamage)
                return;

            if (!Main.Multiplayer.NetworkManager.IsConnected)
                return;

            if (!IsLocalPlayerHit(hit))
                return;

            Enemy enemy = FindEnemy(__instance);
            if (enemy == null)
                return;

            if (repeatedThisFrame)
            {
                ReportSameFrameDuplicate(enemy);
                return;
            }

            uint handle;
            if (!EnemySyncManager.TryGetEnemyHandle(enemy, out handle))
                return;

            // Match the base game's truncation to int to maintain exact health sync across all clients.
            float amount = (float)(int)hit.DamageAmount;

            // Extract Hit metadata to ensure accurate remote recreation, preserving impact audio, 
            // specific enemy reactions, and damage flags.
            byte damageType = (byte)hit.DamageType;
            byte damageElement = (byte)hit.DamageElement;
            byte flags = EnemySyncManager.HitFlagsFrom(hit);

            if (EnemySyncManager.IsHost)
            {
                EnemySyncManager.RecordDamageApplied();
                Main.Multiplayer.SendEnemyDamageRequest(handle, amount, damageType, damageElement, flags);
            }
            else
            {
                EnemySyncManager.RecordDamageSent();
                Main.Multiplayer.SendEnemyDamageRequest(handle, amount, damageType, damageElement, flags);
            }
        }

        private static bool IsLocalPlayerHit(Hit hit)
        {
            if (hit.AttackingEntity == null || Core.Logic.Penitent == null)
                return false;

            return hit.AttackingEntity == Core.Logic.Penitent.gameObject ||
                   hit.AttackingEntity.transform.IsChildOf(Core.Logic.Penitent.transform);
        }

        private static Enemy FindEnemy(EnemyDamageArea area)
        {
            if (area == null)
                return null;

            // Fallback lookup via EnemyBehaviour.
            var behaviour = area.GetComponentInParent<Gameplay.GameControllers.Enemies.Framework.IA.EnemyBehaviour>();
            if (behaviour != null)
                return behaviour.GetComponent<Enemy>() ?? behaviour.GetComponentInParent<Enemy>();

            return area.GetComponentInParent<Enemy>();
        }

        /// <summary>
        /// ⑤ marker: a second TakeDamage on the same area in the same frame, already rejected by
        /// the game, is not re-sent. Rate-limited per enemy (first speaks at once, then at most one
        /// line per cooldown carrying the count). Never throws.
        /// </summary>
        private static void ReportSameFrameDuplicate(Enemy enemy)
        {
            try
            {
                _dedupeTotal++;
                int key = enemy.GetInstanceID();

                int count;
                _dedupeCount.TryGetValue(key, out count);
                count++;
                if (_dedupeCount.Count > 128)
                {
                    _dedupeCount.Clear();
                    _dedupeLastLog.Clear();
                }
                _dedupeCount[key] = count;

                float last;
                bool seen = _dedupeLastLog.TryGetValue(key, out last);
                if (seen && count > 1 && Time.time - last < DEDUPE_LOG_COOLDOWN)
                    return;

                _dedupeLastLog[key] = Time.time;
                ModLog.Info($"[DannoDedup] secondo report nella stessa frame soppresso: " +
                            $"il gioco non l'aveva applicato (accumDamage) · nemico={enemy.name} " +
                            $"classe={enemy.GetType().Name} pos={Pos(enemy.transform.position)} " +
                            $"ripetizioni={count} totale={_dedupeTotal} t={Tempo()}");
            }
            catch (Exception)
            {
                // A marker must never stop a hit report.
            }
        }

        private static string Pos(Vector3 p)
        {
            return "(" + p.x.ToString("F1", CultureInfo.InvariantCulture) + ", " +
                         p.y.ToString("F1", CultureInfo.InvariantCulture) + ")";
        }

        private static string Tempo()
        {
            return Time.time.ToString("F1", CultureInfo.InvariantCulture);
        }
    }
}
