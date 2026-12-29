using Gameplay.GameControllers.Entities.Animations;
using HarmonyLib;

namespace Blasphemous.Multiplayer.Client
{
    /// <summary>
    /// NU8 — THE INJECTOR'S PARAMETER WRITE IS CORRECTED IN THE SAME FRAME.
    ///
    /// <c>EnemyAnimatorInyector.Update</c> runs every frame on a puppet and calls its
    /// <c>OnUpdate</c>, which for several enemy types writes Animator parameters from the FROZEN
    /// local physics:
    ///   * JarThrowerAnimator: <c>GROUNDED = Status.IsGrounded</c> every frame, and
    ///     <c>REACH_MAX_HEIGHT = true</c> when IsAttacking &amp;&amp; VSpeed &lt; -0.1 &amp;&amp; !IsGrounded
    ///     (on this machine IsAttacking is false and physics is frozen at zero, which is why the
    ///     exit never came - REFERTO-3BIS §1);
    ///   * SwimmerAnimatorInyector: <c>GROUNDED</c>;
    ///   * BellCarrierAnimatorInyector: <c>TARGET_IN_LINE</c>;
    ///   * WheelCarrierAnimatorInyector / FlyingPortraitAnimator: <c>IS_PARRIED</c>.
    ///
    /// The owner's values arrive in the EnemyUpdate snapshot (EnemySyncManager), but the Unity
    /// player loop evaluates the Animator in PreLateUpdate - AFTER Update and BEFORE LateUpdate.
    /// Writing the snapshot only in the mod's OnLateUpdate (or only on packet arrival) would let
    /// this Update overwrite GROUNDED again BEFORE the controller evaluates it, every frame. The
    /// Postfix runs immediately after the injector's own write and restores the owner's values,
    /// so the graph sees them in that same frame's evaluation.
    ///
    /// Only puppets with a received snapshot are touched (EnemySyncManager.IsPuppet); on any
    /// other enemy, or with no snapshot, the Postfix is a dictionary miss and does nothing. The
    /// manager method never throws, so the game's injector cannot be broken by this patch.
    ///
    /// One new Harmony target (278 -> 279), declared in the report.
    /// </summary>
    [HarmonyPatch(typeof(EnemyAnimatorInyector), "Update")]
    internal static class EnemyAnimatorInyectorPuppetParamsPatch
    {
        private static void Postfix(EnemyAnimatorInyector __instance)
        {
            EnemySyncManager.ReapplyWireAnimatorParamsAfterInjector(__instance);
        }
    }
}
