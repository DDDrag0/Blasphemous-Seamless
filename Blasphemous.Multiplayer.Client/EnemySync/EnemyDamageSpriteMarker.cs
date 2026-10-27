using System;
using System.Collections.Generic;
using System.Globalization;
using Blasphemous.ModdingAPI;
using Framework.Managers;
using Gameplay.GameControllers.Enemies.WaxCrawler;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Penitent;
using Gameplay.GameControllers.Penitent.Damage;
using UnityEngine;

namespace Blasphemous.Multiplayer.Client
{
    /// <summary>
    /// T3b MARKER - the visibility of the enemy that CAUSED the damage, read at the instant the
    /// damage is applied.
    ///
    /// The symptom it makes measurable: a MudCrawler (and a Dirt Diver) that the peer cannot see
    /// still deals damage, because <c>WaxCrawlerMeltingBehaviour.OnStateEnter</c> ties the damage
    /// collider to the Animator state (<c>DamageAreaCollider.enabled = IsName("Appear")</c>) and
    /// <c>CanBeAttacked = flag</c> - and on the puppet the Animator is driven by THIS MOD
    /// (<c>EnemySyncManager.ApplyAnimation</c>). So the collider can be ON on an enemy the player
    /// never saw. The existing <c>[DannoVita]</c> line names the attacker (<c>da=</c>) but says
    /// nothing about whether that attacker was visible: "the damage came from an invisible enemy"
    /// could only be deduced from other markers, never read.
    ///
    /// WHERE IT SPEAKS - the one point every enemy-to-player hit passes through, locally AND from
    /// the wire: <c>penitent.Damage(hit)</c> raises <c>PenitentDamageArea.OnDamagedGlobal</c>, which
    /// fires after life was actually subtracted (<c>PenitentDamageArea</c> :254). That covers both
    /// doors - the game's own attack (<c>SwimmerBehaviour.Attack</c> -> <c>ContactAttack</c>) and the
    /// forwarded hit (<c>EnemyHitPeer.ApplyFromWire</c> -> <c>penitent.Damage</c>) - and at that
    /// point the enemy source IS known: <c>hit.AttackingEntity</c> (the local copy on the receiving
    /// machine, resolved from the packet's handle).
    ///
    /// WHAT IT PRINTS, once per (enemy, room) and then every <see cref="RIGA_OGNI"/> hits:
    /// <code>
    /// [DannoSprite] nemico che ha colpito: da=MudCrawler classe=WaxCrawler sprite=True alpha=0.00
    ///               collider=True visibile=False attaccabile=True stanza=D02Z01S03 pos=(-328.0, 82.0)
    ///               colpi=1 danno=28 elem=Contact su=locale · t=247.6
    /// </code>
    /// <c>t=</c> is the same session clock the lines that already had one use
    /// (<c>[EnemySync] t={Time.time:F1}</c>): at the END, so the prefix and every field before it
    /// stay where the byte check expects them.
    /// <c>sprite=</c> is <c>SpriteRenderer.enabled</c>, <c>alpha=</c> its colour alpha (the Swimmer
    /// family hides by FADE, not by <c>enabled</c>), <c>collider=</c> the enemy's damage-area
    /// collider, <c>visibile=</c> the conjunction the game does NOT make for us
    /// (<c>enabled &amp;&amp; alpha &gt; 0.01</c>) and <c>attaccabile=</c> the WaxCrawler family's
    /// <c>CanBeAttacked</c> (the twin flag of the collider).
    ///
    /// READ-ONLY: no state is written, no game method is called, nothing is skipped. No Harmony
    /// patch: it rides the same public delegate <c>[DannoVita]</c> already subscribes to, so the
    /// Harmony target count does not change.
    ///
    /// LIMIT (declared, not hidden): the marker describes THIS machine's copy of the enemy. It says
    /// nothing about how the enemy looked on the peer's screen, and when the attacker is not
    /// resolvable to an <c>Enemy</c> (a trap, a level hazard, or a forwarded hit whose local copy is
    /// gone - <c>ApplyFromWire</c> then falls back to the Penitent itself) it prints
    /// <c>da=... classe=n/d sprite=n/d ...</c>: at that point the original enemy is NOT knowable
    /// here, and the line says so instead of inventing it.
    /// </summary>
    internal static class EnemyDamageSpriteMarker
    {
        /// <summary>Distinct from [DannoVita] and [DannoPeer]: a third measurement, not a rename.</summary>
        internal const string Marker = "[DannoSprite]";

        /// <summary>A recap line every this many hits on the same (enemy, room) pair.</summary>
        private const int RIGA_OGNI = 10;

        /// <summary>Bound on the per-pair counters: a marker must not grow without limit.</summary>
        private const int MAX_COPPIE = 128;

        /// <summary>Hits seen per (enemy, room). The counter IS the rate limit.</summary>
        private static readonly Dictionary<string, int> _colpi = new Dictionary<string, int>();

        /// <summary>Subscription is per-process: two subscriptions would log twice per hit.</summary>
        private static bool _armato;

        /// <summary>Subscribes to the Penitent hurtbox delegate. Never throws.</summary>
        internal static void Arm()
        {
            if (_armato)
                return;

            try
            {
                PenitentDamageArea.OnDamagedGlobal += OnDamaged;
                _armato = true;
            }
            catch (Exception e)
            {
                _armato = false;
                Fallita("iscrizione", e);
            }
        }

        /// <summary>Unsubscribes. Called from Multiplayer.OnDispose.</summary>
        internal static void Disarm()
        {
            if (!_armato)
                return;

            try
            {
                PenitentDamageArea.OnDamagedGlobal -= OnDamaged;
            }
            catch (Exception e)
            {
                Fallita("disiscrizione", e);
            }

            _armato = false;
            _colpi.Clear();
        }

        /// <summary>
        /// The hit was APPLIED (life already subtracted): read the attacker's visibility NOW.
        /// One line per (enemy, room), then one recap every <see cref="RIGA_OGNI"/> hits.
        /// </summary>
        private static void OnDamaged(Penitent ferito, Hit colpo)
        {
            try
            {
                // Hit is a VALUE type: there is no null to guard against here, and every field read
                // below is wrapped on its own (a default Hit must not throw either).
                string stanza = Stanza();
                Enemy nemico = Sorgente(colpo);
                string chiave = Chiave(nemico, colpo, stanza);

                int colpi;
                _colpi.TryGetValue(chiave, out colpi);
                colpi++;

                // The pair list is bounded: beyond the cap it restarts. A lost dedup entry costs
                // one extra line, never a wrong one.
                if (_colpi.Count >= MAX_COPPIE && !_colpi.ContainsKey(chiave))
                {
                    _colpi.Clear();
                    ModLog.Info($"{Marker} contatori azzerati (oltre {MAX_COPPIE} coppie " +
                                "nemico/stanza): le righe ripartono, non e' un cambio di misura · " +
                                $"t={Tempo()}");
                }

                _colpi[chiave] = colpi;

                bool prima = colpi == 1;
                bool riepilogo = colpi % RIGA_OGNI == 0;
                if (!prima && !riepilogo)
                    return;

                string dove = nemico != null && nemico.transform != null
                    ? Pos(nemico.transform.position)
                    : "?";

                ModLog.Info($"{Marker} {(prima ? "nemico che ha colpito" : "ancora lo stesso nemico")}: " +
                            $"da={Nome(nemico, colpo)} classe={(nemico == null ? "n/d" : nemico.GetType().Name)} " +
                            $"{StatoSprite(nemico)} stanza={stanza} pos={dove} colpi={colpi} " +
                            $"danno={Danno(colpo)} elem={Elemento(colpo)} su={Lato(ferito)} · t={Tempo()}");
            }
            catch (Exception e)
            {
                Fallita("riga", e);
            }
        }

        /// <summary>
        /// The enemy that caused this hit, read the same way <c>EnemyHitPeer.AttackerOf</c> reads it
        /// (some attacks build the <c>Hit</c> with the enemy root, others with a child component).
        /// Null for traps, hazards and effect attackers - those are NOT enemies.
        /// </summary>
        private static Enemy Sorgente(Hit colpo)
        {
            try
            {
                if (colpo.AttackingEntity == null)
                    return null;

                return colpo.AttackingEntity.GetComponentInParent<Enemy>();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// The three states the game uses to hide a family, in one string. The two families hide
        /// differently: the WaxCrawler turns <c>SpriteRenderer.enabled</c> off, the Swimmer fades
        /// the alpha to 0 and keeps <c>enabled = true</c> - which is why both are read.
        /// </summary>
        private static string StatoSprite(Enemy nemico)
        {
            try
            {
                if (nemico == null)
                    return "sprite=n/d alpha=n/d collider=n/d visibile=n/d attaccabile=n/d";

                SpriteRenderer sprite = nemico.GetComponentInChildren<SpriteRenderer>();
                DamageArea area = nemico.EntityDamageArea;
                Collider2D collider = area != null ? area.DamageAreaCollider : null;

                bool spriteOn = sprite != null && sprite.enabled;
                float alpha = sprite != null ? sprite.color.a : -1f;
                bool colliderOn = collider != null && collider.enabled;

                // The judgement the game never writes in one place: "the player could have seen it".
                bool visibile = spriteOn && alpha > 0.01f;

                string attaccabile = "n/d";
                if (nemico is WaxCrawler crawler)
                    attaccabile = crawler.CanBeAttacked.ToString();

                return "sprite=" + (sprite == null ? "n/d" : spriteOn.ToString()) +
                       " alpha=" + (sprite == null ? "n/d" : alpha.ToString("F2", CultureInfo.InvariantCulture)) +
                       " collider=" + (collider == null ? "n/d" : colliderOn.ToString()) +
                       " visibile=" + visibile +
                       " attaccabile=" + attaccabile;
            }
            catch
            {
                return "sprite=? alpha=? collider=? visibile=? attaccabile=?";
            }
        }

        /// <summary>
        /// Identity of the pair the rate limit counts on: the enemy INSTANCE (an id would be better
        /// but the hit does not carry one) plus the room, so a new visit speaks again.
        /// </summary>
        private static string Chiave(Enemy nemico, Hit colpo, string stanza)
        {
            if (nemico != null)
            {
                try
                {
                    return nemico.GetInstanceID().ToString(CultureInfo.InvariantCulture) + "|" + stanza;
                }
                catch
                {
                    // Unity compares a destroyed object as null; fall through to the name key.
                }
            }

            return "senza-nemico|" + Nome(nemico, colpo) + "|" + stanza;
        }

        /// <summary>
        /// Attacker name without Unity's instance suffix, or the class of what the hit says when no
        /// <c>Enemy</c> can be resolved (the limit is printed, not hidden).
        /// </summary>
        private static string Nome(Enemy nemico, Hit colpo)
        {
            try
            {
                if (nemico != null && !string.IsNullOrEmpty(nemico.name))
                    return nemico.name.Replace("(Clone)", string.Empty).Trim();

                if (colpo.AttackingEntity == null)
                    return "(none)";

                string nome = colpo.AttackingEntity.name;
                if (string.IsNullOrEmpty(nome))
                    return "(no name)";

                return nome.Replace("(Clone)", string.Empty).Trim();
            }
            catch
            {
                return "?";
            }
        }

        /// <summary>
        /// <c>locale</c> for this machine's Penitent, <c>altro(nome)</c> otherwise: the same reading
        /// <c>[DannoVita]</c> does, so the two lines can be put side by side.
        /// </summary>
        private static string Lato(Penitent ferito)
        {
            try
            {
                Penitent locale = Core.Logic == null ? null : Core.Logic.Penitent;
                if (locale == null)
                    return ferito != null && ferito.name != null ? "altro(" + ferito.name + ")" : "?";

                return ReferenceEquals(ferito, locale) ? "locale" : "altro(" + ferito.name + ")";
            }
            catch
            {
                return "?";
            }
        }

        /// <summary>The room this hit happened in - part of the rate-limit key, and in the line.</summary>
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

        private static string Danno(Hit colpo)
        {
            try
            {
                return colpo.DamageAmount.ToString("F1", CultureInfo.InvariantCulture);
            }
            catch
            {
                return "?";
            }
        }

        private static string Elemento(Hit colpo)
        {
            try
            {
                return colpo.DamageElement.ToString();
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

        /// <summary>
        /// The session clock, in the SAME format the lines that already had one use -
        /// <c>[EnemySync] t={Time.time:F1}</c>, <c>[Proprieta''] t={Time.time:F1}</c>: one decimal,
        /// invariant separator. It goes at the END of the line, so the marker prefix and every field
        /// before it stay where they were (the markers are checked byte by byte). Without it the tail
        /// of a session was clockless: in G2 the last <c>t=</c> was at line 2943 and the fall, the
        /// final hit and the death all came after it.
        /// </summary>
        private static string Tempo()
        {
            return Time.time.ToString("F1", CultureInfo.InvariantCulture);
        }

        private static void Fallita(string cosa, Exception e)
        {
            try
            {
                ModLog.Error($"{Marker} {cosa} fallita ({e.GetType().Name}): {e.Message} - " +
                             "il marker tace, il gioco no");
            }
            catch
            {
                // A marker that throws while reporting that it threw must not break anything.
            }
        }
    }
}
