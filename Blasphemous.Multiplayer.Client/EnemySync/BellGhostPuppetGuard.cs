using System;
using System.Collections.Generic;
using System.Globalization;
using Blasphemous.ModdingAPI;
using Framework.Managers;
using Gameplay.GameControllers.Enemies.BellGhost;
using Gameplay.GameControllers.Enemies.BellGhost.Animator;
using HarmonyLib;
using UnityEngine;

namespace Blasphemous.Multiplayer.Client
{
    /// <summary>
    /// BellGhostBehaviour.Ramming() NRE ON A PUPPET — THE ANIMATION EVENT, NOT THE AI.
    ///
    /// THE FACT (session 6, host G2 = puppet, client Drago = owner): three unhandled
    /// <c>NullReferenceException</c> in <c>BellGhostBehaviour.Ramming()</c>, all on G2, none on
    /// Drago. The stack is ALWAYS the same pair:
    ///   Gameplay.GameControllers.Enemies.BellGhost.Animator.BellGhostAnimatorBridge.Ramming()
    ///   Gameplay.GameControllers.Enemies.BellGhost.AI.BellGhostBehaviour.Ramming()
    /// BellGhostAnimatorBridge is a plain MonoBehaviour whose public <c>Ramming()</c> forwards to
    /// <c>_bellGhost.Behaviour.Ramming()</c> — it is an ANIMATION EVENT of the ramming clip. The
    /// mod replays the owner's animation with Animator.Play (ApplyAnimation), so the event fires
    /// on the puppet too.
    ///
    /// WHY IT THROWS. BellGhostBehaviour.Ramming() first reads its private <c>_target</c>
    /// (Transform): <c>LookAtTarget(_target.position)</c>. <c>_target</c> is assigned ONLY by the
    /// AI — Chase() sets it from _bellGhost.Target, GetDistanceToTarget() sets it via GetTarget()
    /// — i.e. by the behaviour tree (and by the FSM states where there are any). On a puppet the
    /// tree is paused (PauseBehaviour in PauseEnemy), so Chase never runs: the field is null (or
    /// stale) while the replayed clip still fires the event.
    ///
    /// NOT A SIDE EFFECT OF 3-bis. BellGhost has NO <c>Gameplay.GameControllers.Entities.StateMachine.StateMachine</c>
    /// in its hierarchy (its only listed AI classes are BellGhostBehaviour and the NodeCanvas
    /// tree; the decompiled set has no BellGhost state class), so PauseStateMachines is a no-op
    /// for it. The same trace is already in the SESSION 1 log (T8: D:52418, idem 52560, 52620,
    /// 53260), long before 3-bis existed: the defect is pre-existing and was only measured again.
    ///
    /// THE PRINCIPLE is the one of NU1 (<see cref="JarThrowerThrowJarPatch"/>): "copy results, not
    /// events". Synchronising the animation must not re-run the animation's effects. On the puppet
    /// the effect of this event is to reach AI state that only the owner legitimately has
    /// (_target set by Chase) and to start a MotionLerper that fights the position the wire
    /// interpolates every frame. So the event is refused on the puppet: the clip still plays (the
    /// wire already imposed its state), the owner keeps the whole Ramming effect, and the puppet
    /// simply does not run it.
    ///
    /// WHY THIS GATE AND NOT A BIGGER ONE.
    ///   * not "seed _target": giving Ramming a valid target would remove the NRE but would then
    ///     start GhostTrail and <c>_bellGhost.MotionLerper.StartLerping</c> on the puppet, moving
    ///     it against InterpolateRemoteEnemies — a different, visible defect;
    ///   * not "exclude BellGhost from PauseStateMachines": it has no StateMachine to exclude,
    ///     and enabling its tree would hand the puppet back to its own AI;
    ///   * not a null-check inside Ramming's callers: the private field is the game's, and a
    ///     Harmony prefix on the event entry point is the smallest gate that is exactly the event's
    ///     own effect, on the event's own type.
    ///
    /// THE PREDICATE is the mod's "I am not simulating this enemy" set,
    /// <see cref="EnemySyncManager.IsPuppet"/>, maintained where ownership changes
    /// (PauseEnemy/ResumeEnemy). No new state, no reflection, no protocol byte. When in doubt the
    /// patch abstains (<c>return true</c>) and the game does exactly what it did before.
    ///
    /// ONE new Harmony target: the gate goes from 276 to 277 (declared here and in the referto).
    /// </summary>
    [HarmonyPatch(typeof(BellGhostAnimatorBridge), nameof(BellGhostAnimatorBridge.Ramming))]
    internal static class BellGhostRammingPatch
    {
        /// <summary>
        /// Skips the animation event on a puppet. Returning false skips the WHOLE bridge method,
        /// i.e. the call to BellGhostBehaviour.Ramming(); the clip itself is unaffected.
        /// </summary>
        private static bool Prefix(BellGhostAnimatorBridge __instance)
        {
            try
            {
                if (__instance == null)
                    return true;

                BellGhost ghost = __instance.GetComponentInParent<BellGhost>();
                if (ghost == null)
                    return true; // bridge not wired into a BellGhost: not our call to make

                if (!EnemySyncManager.IsPuppet(ghost))
                    return true; // this machine simulates it: the ram is the owner's to run

                BellGhostRammingGuard.Report(ghost);
                return false;
            }
            catch (Exception)
            {
                // A diagnostic must never cost the game its call: on any fault the original runs.
                return true;
            }
        }
    }

    /// <summary>
    /// The marker half of the fix: <c>[BellGhost] Ramming soppresso sul puppet: ...</c>, so the
    /// next session's log SHOWS the suppression (and the absence of the NRE) instead of leaving it
    /// to be inferred. Rate-limited per enemy instance like the other markers: the first speaks at
    /// once, then at most one line per cooldown carrying how many it stands for. READ-ONLY: no
    /// field of the game is written and no game method is called.
    /// </summary>
    internal static class BellGhostRammingGuard
    {
        internal const string Marker = "[BellGhost]";

        private const float LOG_COOLDOWN = 2f;

        /// <summary>Bound on remembered instances; past it the table restarts (never a flood).</summary>
        private const int MAX_NEMICI = 64;

        private class Record
        {
            public float Last;
            public int Count;
        }

        private static readonly Dictionary<int, Record> _records = new Dictionary<int, Record>();

        private static int _soppressi;

        internal static void Report(BellGhost ghost)
        {
            try
            {
                _soppressi++;

                int key = ghost.GetInstanceID();

                Record record;
                if (!_records.TryGetValue(key, out record))
                {
                    if (_records.Count >= MAX_NEMICI)
                        _records.Clear();

                    record = new Record();
                    _records[key] = record;
                }

                record.Count++;

                if (record.Count > 1 && Time.time - record.Last < LOG_COOLDOWN)
                    return;

                record.Last = Time.time;

                ModLog.Info($"{Marker} Ramming soppresso sul puppet: nemico={ghost.GetType().Name} " +
                            $"stanza={Stanza()} pos={Pos(ghost)} soppressi={record.Count} " +
                            $"totale={_soppressi} t={Tempo()} · l'owner esegue il resto, il puppet non ha _target");
            }
            catch (Exception)
            {
                // Losing a line costs a measurement; throwing here would cost the game its state.
            }
        }

        private static string Stanza()
        {
            try
            {
                return Core.LevelManager == null || Core.LevelManager.currentLevel == null
                    ? "?"
                    : Core.LevelManager.currentLevel.LevelName;
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static string Pos(BellGhost ghost)
        {
            try
            {
                Vector3 p = ghost.transform.position;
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
