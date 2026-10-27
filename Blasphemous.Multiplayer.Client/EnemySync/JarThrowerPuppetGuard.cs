using System;
using System.Collections.Generic;
using System.Globalization;
using Blasphemous.ModdingAPI;
using Framework.Managers;
using Gameplay.GameControllers.Enemies.JarThrower;
using Gameplay.GameControllers.Enemies.JarThrower.Animator;
using HarmonyLib;
using UnityEngine;

namespace Blasphemous.Multiplayer.Client
{
    /// <summary>
    /// NU1 - THE PUPPET DOES NOT CREATE THE JAR. It animates, and the jar arrives from the owner.
    ///
    /// THE DEFECT, MEASURED. The jar is not decided by AI: it is an ANIMATION EVENT. The clip
    /// <c>botijera_attack_throwJar</c> calls <c>JarThrowerAnimator.ThrowJar()</c>, which reaches
    /// <c>PoolManager.ReuseObject</c> and puts a real, damaging projectile in the world. This mod
    /// replays the owner's animation on the puppet with <c>Animator.Play</c> (ApplyAnimation), and
    /// <c>Play</c> FIRES THE CLIP EVENTS - so the jar is created on the machine that is NOT
    /// simulating the enemy too. <c>EffectRelay</c> then announces that local jar to the other
    /// machine, which instantiates it (<c>ApplyFromWire</c>): TWO jars for ONE throw, both able to
    /// hurt. Measured in one session (G2): <c>[FxRelay] mando</c> 8 times against
    /// <c>[FxRelay] istanzio ... da=Drago</c> 5 times (2 deduplicated), pairs almost simultaneous
    /// (<c>2434/2437</c>, <c>2480/2484</c>, <c>2512/2513</c>, <c>2537/2538</c>), and the same player
    /// taking 35 + 35 fire damage (<c>2446</c>, <c>2515</c>). The existing dedup
    /// (<c>DEDUP_SECONDS = 0.5f</c>) is SPATIAL and the two copies are born ~15 units apart
    /// (-352 against -367), so it can never fire: that is why this is not a dedup problem.
    ///
    /// THE PRINCIPLE: "copy results, not events" (<c>coop-anything</c>, how-coop-mods-work.md:60-64,
    /// the Gothic 3 death that wrote only the state instead of re-running the script that paid XP and
    /// loot twice). Synchronising the animation must not re-run the animation's effects. The puppet
    /// must LOOK like it throws - and it does: the clip still plays, its sound
    /// (<c>JarThrowerAudio.PlayThrowJar</c>, a SEPARATE clip event) still plays - but the RESULT
    /// (the jar) reaches it once, from the owner, through the relay.
    ///
    /// WHY THIS TARGET AND NOT A BIGGER ONE.
    ///   * not the animation (option B): skipping <c>Animator.Play</c> for clips with events would
    ///     make the puppet stand still while attacking - strictly worse than the bug.
    ///   * not the relay (option C): <c>EffectRelay</c> does not know WHERE a pool spawn came from,
    ///     so it would need a flag threaded through the relay for every effect in the game.
    ///   * <c>ThrowJar</c> is the smallest gate that is also the exact one: it is the event's own
    ///     effect, on the event's own type, and nothing else calls it (<c>grep ThrowJar</c> in the
    ///     decompiled game: the animator only - the AI reaches it through the clip).
    ///
    /// WHAT <c>ThrowJar</c> DOES BESIDES CREATING THE JAR - verified line by line on
    /// <c>scratch\full\...\JarThrowerAnimator.cs:110-118</c>, because "if it does something else, kill
    /// only the creation":
    ///   1. <c>JarThrower.IsFalling = true</c> - read by <c>JarThrowerBehaviour.LookAtTarget</c>, whose
    ///      only caller is inside the behaviour tree, which is PAUSED on a puppet (that is what
    ///      "puppet" means here); the puppet's facing comes from <c>ApplyOrientation</c> instead. And
    ///      <c>JarThrower.OnUpdate</c> clears the flag once grounded, so not setting it leaves nothing
    ///      latched.
    ///   2. <c>SetProjectileWeaponDamage((int)Strength.Final)</c> - writes a field that only
    ///      <c>Shoot</c> reads, and every real throw writes it again immediately before shooting.
    ///   3. <c>JarAttack.Shoot(targetPosition)</c> - the creation: <c>PoolManager.ReuseObject</c> of
    ///      the projectile + muzzle flash, plus <c>CurrentWeaponAttack()</c>, which is the base
    ///      <c>Attack</c> no-op (no override in <c>BossStraightProjectileAttack</c> or
    ///      <c>EnemyAttack</c>).
    ///   4. <c>straightProjectile.Init(direction, speed)</c> - the motion of the projectile created by
    ///      step 3; it cannot exist without it.
    ///   ⇒ nothing here is "the throw" apart from the jar itself: the animation, the sound, the
    ///     landing and the height triggers all live in OTHER clip events and in the AI, and none of
    ///     them is touched.
    ///
    /// THE PREDICATE is the mod's own "I am not simulating this enemy" set
    /// (<see cref="EnemySyncManager.IsPuppet"/>), maintained exactly where ownership changes
    /// (<c>PauseEnemy</c>/<c>ResumeEnemy</c>) and already used by the orientation probe. No new state,
    /// no reflection, no protocol byte. When in doubt the patch abstains (<c>return true</c>) and the
    /// game does exactly what it did before: worst case is the old double jar, never a missing one on
    /// the machine that IS simulating it.
    ///
    /// ONE new Harmony target: the gate goes from 274 to 275 (declared in
    /// <c>tools\verify-patch-targets.ps1</c>).
    /// </summary>
    [HarmonyPatch(typeof(JarThrowerAnimator), nameof(JarThrowerAnimator.ThrowJar))]
    internal static class JarThrowerThrowJarPatch
    {
        /// <summary>
        /// Skips the throw on a puppet. Returning false skips the WHOLE method - which is what makes
        /// this the "effect, not the animation" fix: the state is already being played by
        /// <c>ApplyAnimation</c>, and only the jar it would spawn is refused.
        /// </summary>
        private static bool Prefix(JarThrowerAnimator __instance)
        {
            try
            {
                JarThrower thrower = __instance == null ? null : __instance.JarThrower;
                if (thrower == null)
                    return true; // singleton not wired yet: not our call to make

                if (!EnemySyncManager.IsPuppet(thrower))
                    return true; // this machine simulates the enemy: the jar is its to create

                VasoGuard.Report(thrower, __instance);
                return false;
            }
            catch (Exception)
            {
                // A diagnostic must never cost the game its throw: on any fault the original runs.
                return true;
            }
        }
    }

    /// <summary>
    /// The marker half of the fix: <c>[Vaso] soppressa la creazione sul puppet: nemico=... clip=...
    /// </c>, so the next session's log SHOWS the suppression instead of leaving it to be inferred
    /// from a missing <c>[FxRelay] mando</c>.
    ///
    /// RATE LIMIT, and why this shape. A suppressed throw is a bounded event (a botijera that jumps
    /// and attacks every couple of seconds), but a log is what somebody has to read: one line per
    /// ENEMY INSTANCE at once, then at most one every <see cref="LOG_COOLDOWN"/> seconds carrying how
    /// many it stands for - the same shape the <c>[Vita] scartata</c> marker uses. The session total
    /// is printed once at shutdown, so a shorter log is a counted one, not a lost one.
    ///
    /// READ-ONLY: no field of the game is written, no method is called.
    /// </summary>
    internal static class VasoGuard
    {
        /// <summary>The marker: a grep target, so it is written once here.</summary>
        internal const string Marker = "[Vaso]";

        /// <summary>Seconds between two lines for the same enemy (the first one speaks at once).</summary>
        private const float LOG_COOLDOWN = 2f;

        /// <summary>
        /// Bound on the enemy instances remembered, so a pathological scene cannot grow this table:
        /// past it the table is cleared and says so (the precedent is the 4950-line flood).
        /// </summary>
        private const int MAX_NEMICI = 256;

        /// <summary>Per-enemy rate-limit record: when the marker last spoke, and how much it stands for.</summary>
        private class Record
        {
            public float Last;
            public int Count;
        }

        private static readonly Dictionary<int, Record> _records = new Dictionary<int, Record>();

        /// <summary>Suppressed creations this session: the number that proves the fix fired.</summary>
        private static int _soppressi;

        /// <summary>
        /// Reports one suppressed creation. Never throws: a marker must not cancel the skip, or the
        /// jar would come back on a logging failure.
        /// </summary>
        internal static void Report(JarThrower thrower, JarThrowerAnimator animator)
        {
            try
            {
                _soppressi++;

                int key = thrower.GetInstanceID();

                Record record;
                if (!_records.TryGetValue(key, out record))
                {
                    if (_records.Count >= MAX_NEMICI)
                    {
                        _records.Clear();
                        ModLog.Info($"{Marker} elenco svuotato (oltre {MAX_NEMICI} nemici distinti): " +
                                    "le righe ripartono una per nemico, non e' un flood");
                    }

                    record = new Record();
                    _records[key] = record;
                }

                record.Count++;

                // The first suppression of an enemy speaks at once; after that, at most one line per
                // cooldown, carrying how many were silenced since.
                if (record.Count > 1 && Time.time - record.Last < LOG_COOLDOWN)
                    return;

                record.Last = Time.time;

                ModLog.Info($"{Marker} soppressa la creazione sul puppet: nemico={thrower.GetType().Name} " +
                            $"clip={ClipName(animator, thrower)} stanza={Stanza()} pos={Pos(thrower)} " +
                            $"soppressi={record.Count} t={Tempo()}");
            }
            catch (Exception)
            {
                // Losing a line costs a measurement; throwing here would cost the game its state.
            }
        }

        /// <summary>
        /// Session total, printed at shutdown next to the <c>[ProxyGuard]</c> one. Zero is a result
        /// too: it says the fix never had to fire (no puppet threw), not that it is absent.
        /// </summary>
        internal static string Summary()
        {
            return $"totale sessione: {_soppressi} creazioni soppresse su {_records.Count} nemici distinti";
        }

        /// <summary>
        /// The clip the event came from, read from the Animator itself - the state hash cannot be
        /// reversed from outside the game, so the clip name is the only readable answer. It is what
        /// ties the line to the measured defect (<c>botijera_attack_throwJar</c>).
        /// </summary>
        private static string ClipName(JarThrowerAnimator animator, JarThrower thrower)
        {
            try
            {
                Animator source = animator != null && animator.EntityAnimator != null
                    ? animator.EntityAnimator
                    : (thrower != null ? thrower.Animator : null);

                if (source == null)
                    return "?";

                AnimatorClipInfo[] clips = source.GetCurrentAnimatorClipInfo(0);
                if (clips == null || clips.Length == 0 || clips[0].clip == null)
                    return "?";

                return clips[0].clip.name;
            }
            catch (Exception)
            {
                return "?";
            }
        }

        /// <summary>The room: without it two scenes' lines would read identically.</summary>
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

        /// <summary>
        /// Position, one decimal, invariant separator: SPAWN labels permute between runs, so the
        /// position is what tells two botijeras of the same room apart (the same choice the
        /// orientation probe makes).
        /// </summary>
        private static string Pos(JarThrower thrower)
        {
            try
            {
                Vector3 p = thrower.transform.position;
                return "(" + p.x.ToString("F1", CultureInfo.InvariantCulture) + ", " +
                             p.y.ToString("F1", CultureInfo.InvariantCulture) + ")";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        /// <summary>The session clock, same format as the other markers: <c>t={Time.time:F1}</c>.</summary>
        private static string Tempo()
        {
            return Time.time.ToString("F1", CultureInfo.InvariantCulture);
        }
    }
}
