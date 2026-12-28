using System;
using System.Collections.Generic;
using System.Globalization;
using Blasphemous.ModdingAPI;
using Gameplay.GameControllers.Entities;
using UnityEngine;

namespace Blasphemous.Multiplayer.Client
{
    /// <summary>
    /// ③-bis, THE SECOND LAYER — A MEASUREMENT, NOT A FIX, and this header says why.
    ///
    /// WHAT IS ALREADY MEASURED. ③ worked on its own criterion: <c>animRepeat</c> fell from
    /// 1273/1440 (88%) to 102/380 (27%) on Drago and from 64/204 (31%) to 38/392 (9.7%) on G2. But
    /// the SECOND criterion did not move: <c>durata&lt;0,10 s</c> is still 405/627 = 64.6% (Drago) and
    /// 536/616 = 87% (G2), median 0.02 s, and <c>|imposta-fase| &gt; 0.30 s</c> only in 33/213 and
    /// 33/128. So the phrase is: the clip is no longer RE-APPLIED, and it still does not reach the end.
    ///
    /// THE HYPOTHESIS TO TEST (from the brief): the wire sends a DIFFERENT state at every packet
    /// (20 Hz), so the puppet transits twenty times a second, and a 0.02 s clip is not a clip - it is
    /// one frame. If that were true, the cure would be a minimum-dwell hysteresis on the state (do not
    /// change state if the requested one lasted less than X ms), the shape coop-anything uses.
    ///
    /// WHAT THE CODE ALREADY SAYS, and it is not enough to decide:
    ///   * the sender transmits a state ONLY when it CHANGES (<c>previous.AnimState != animState</c>),
    ///     plus one full sweep per second (SEND_INTERVAL 0.05 s, FULL_RESEND_INTERVAL 1 s). A state
    ///     can therefore reach the wire at most 20 times a second - never once per frame;
    ///   * the receiver records what it imposed (<c>_appliedAnim</c>, <c>_appliedAnimPrev</c>) and
    ///     <c>LogAnimationChanges</c> does NOT log an observed transition into a state this machine
    ///     just imposed. ⇒ the <c>[EnemyAnim]</c> population the <c>durata</c> is measured on - and
    ///     therefore the second criterion - EXCLUDES by construction the impositions ③ removed. Those
    ///     lines are, by definition, transitions toward states WE DID NOT IMPOSE.
    ///   * but the echo filter is imperfect (the <c>_appliedAnimPrev</c> marker is sticky, and the
    ///     Animator reports the state being LEFT for one more frame), so a fast churn of DISTINCT
    ///     states on the wire can still produce short-duration lines. Reading cannot separate the two.
    ///
    /// ⇒ TWO HYPOTHESES SURVIVE READING, and they need OPPOSITE cures:
    ///   (A) the wire: a different state at almost every packet. Cure = minimum dwell on the state.
    ///   (B) the puppet: the animator leaves the imposed state by itself, one frame later, because the
    ///       parameters the game writes every frame (GROUNDED, WALK, REACH_MAX_HEIGHT, triggers) drive
    ///       the controller's own transitions. Cure = NOT a hysteresis: it would delay the wire while
    ///       the graph keeps pulling the state back, i.e. the puppet would skip states.
    ///
    /// ⇒ SO THIS FILE MEASURES WHICH ONE. Read-only: it writes no field of the game, calls no game
    /// method, changes no decision. Two facts per enemy:
    ///   <c>arrivi</c> / <c>ripetuti</c> / <c>ritorni</c> / <c>distinti</c> / <c>intervallo</c>
    ///       the sequence of states the WIRE asks for: how many requests arrive, how many ask for the
    ///       SAME state as the previous one, how many go BACK to the state requested two steps earlier
    ///       (A→B→A, which is exactly "the to comes back" instead of "a new state every packet"), how
    ///       many distinct states, and the mean interval between two different requests;
    ///   <c>dalFilo</c> / <c>dalPuppet</c>
    ///       for every transition <c>[EnemyAnim]</c> actually LOGS (the non-echo population, the same
    ///       one <c>durata</c> is measured on): did the state the animator entered correspond to a
    ///       state the wire asked for within <c>WIRE_WINDOW</c>? If yes it is the wire's; if no
    ///       the puppet went where nobody asked it to.
    ///   <c>corte*</c> = the same split restricted to <c>durata &lt; 0.10 s</c>, the second criterion.
    ///   <c>locali*</c> = enemies THIS machine simulates (their animation is the game's own, not the
    ///       wire's): counted separately, because 64.6% on the host and 87% on the client are not
    ///       necessarily the same phenomenon and a number without its side says nothing.
    ///
    /// THE CRITERION, DECLARED BEFORE THE NEXT SESSION (so the verdict cannot be chosen afterwards):
    ///   * if <c>corteDalPuppet</c> dominates ⇒ hypothesis (B). The wire's churn is NOT the cause, a
    ///     minimum dwell would not cure it, and the cure lives in what the puppet's own parameters
    ///     make the controller do;
    ///   * if <c>corteDalFilo</c> dominates ⇒ hypothesis (A). The dwell-time hysteresis is then the
    ///     candidate, with the threshold to be read off <c>intervallo</c>, and it must be a DECLARED
    ///     new step (it changes the combat as perceived, and a wrong threshold gives the opposite
    ///     defect: one attack in two never seen).
    ///   Whichever it is, ③'s latch is not touched: it is not this measurement's business.
    /// </summary>
    internal static class AnimWireWitness
    {
        /// <summary>Marker family of this file: the same <c>[Anim]</c> the other ③ lines use.</summary>
        internal const string Marker = "[Anim]";

        /// <summary>Verb of this measurement: a grep target, written once.</summary>
        internal const string Verb = "filo";

        /// <summary>
        /// How recent a wire request must be for a logged transition to be attributed to it. Six send
        /// ticks at 20 Hz: long enough to cover the Animator's one-frame lag and the blend, short
        /// enough that "the wire asked for it" still means something.
        /// </summary>
        private const float WIRE_WINDOW = 0.30f;

        /// <summary>The second criterion of ③-bis, as measured in the triage: "a clip shorter than this".</summary>
        private const float SHORT_SECONDS = 0.10f;

        /// <summary>Per-enemy rate limit: the requests alone arrive at 20 Hz.</summary>
        private const float LOG_COOLDOWN = 2f;

        /// <summary>Global budget, so a room full of enemies cannot turn a measurement into a flood.</summary>
        private const int MAX_LINES_PER_SECOND = 8;

        /// <summary>Bound on the enemy table (the 4950-line flood is the precedent for bounding it).</summary>
        private const int MAX_ENEMIES = 128;

        /// <summary>Bound on the distinct states remembered per enemy.</summary>
        private const int MAX_DISTINCT = 32;

        /// <summary>What one enemy's measurement is made of.</summary>
        private class Record
        {
            public string Id;
            public Enemy Enemy;

            // --- the wire's side ---
            public int LastTo;
            public int BeforeLastTo;
            public float LastToAt;
            public float BeforeLastToAt;
            public int Arrivals;      // requests asking for a state different from the previous one
            public int Repeated;      // requests asking for the state the previous request asked for
            public int Returns;       // A, B, A: the request GOES BACK instead of moving on
            public int Intervals;     // how many arrivals contributed to TotalGap
            public float TotalGap;
            public int LastLogArrivals;
            public int LastLogAttributions;

            // --- the animator's side ---
            public int Transitions;   // [EnemyAnim] lines attributed (the non-echo population)
            public int FirstSight;    // durata==0: first transition after a load, NOT a short clip
            public int FromWire;
            public int FromWirePrev;
            public int FromPuppet;
            public int Short;
            public int ShortFromWire;
            public int ShortFromWirePrev;
            public int ShortFromPuppet;
            public int Locals;
            public int LocalsShort;

            public float LastLog;

            public readonly Dictionary<int, int> Distinct = new Dictionary<int, int>();

            public int DistinctCount
            {
                get { return Distinct.Count; }
            }
        }

        private static readonly Dictionary<int, Record> _records = new Dictionary<int, Record>();

        private static float _windowAt = -1000f;
        private static int _window;

        private static int _sessionArrivals;
        private static int _sessionReturns;
        private static int _sessionTransitions;
        private static int _sessionFirstSight;
        private static int _sessionFromWire;
        private static int _sessionFromPuppet;
        private static int _sessionShort;
        private static int _sessionShortFromWire;
        private static int _sessionShortFromPuppet;
        private static int _sessionLocals;
        private static int _sessionLocalsShort;

        /// <summary>Scene change: the ids and the counters of the previous scene mean nothing here.</summary>
        internal static void LevelLoaded()
        {
            try
            {
                _records.Clear();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// The wire asked for a state on a puppet. Called from <c>ApplyAnimation</c>, AFTER the
        /// Animator's "I am already there" early return and BEFORE ③'s latch decision, so the counts
        /// describe what the wire asks for, not what this machine decides to do with it.
        ///
        /// Nothing is read back into the decision: the value returned is not used to skip anything.
        /// </summary>
        internal static void NoteRequest(Enemy enemy, string id, int stateHash)
        {
            try
            {
                if (stateHash == 0)
                    return;

                Record record = Get(enemy);
                if (record == null)
                    return;

                if (record.Id == null && !string.IsNullOrEmpty(id))
                    record.Id = id;

                float now = Time.time;

                if (record.LastTo == stateHash)
                {
                    record.Repeated++;
                    return;
                }

                // A real change of what the wire asks for. "Returns" is the fact the brief asks about:
                // the request going BACK to the state asked two steps earlier (A, B, A) instead of
                // walking through new states.
                record.Arrivals++;
                _sessionArrivals++;

                if (record.BeforeLastTo == stateHash)
                {
                    record.Returns++;
                    _sessionReturns++;
                }

                if (record.LastTo != 0)
                {
                    record.Intervals++;
                    record.TotalGap += now - record.LastToAt;
                }

                record.BeforeLastTo = record.LastTo;
                record.BeforeLastToAt = record.LastToAt;
                record.LastTo = stateHash;
                record.LastToAt = now;

                if (!record.Distinct.ContainsKey(stateHash) && record.Distinct.Count < MAX_DISTINCT)
                    record.Distinct[stateHash] = 0;

                Emit(record, now);
            }
            catch (Exception)
            {
                // A measurement must never cost a packet: this one also carries position and life.
            }
        }

        /// <summary>
        /// A transition the animation log is about to report (<c>[EnemyAnim]</c>), i.e. one of the
        /// non-echo transitions - the population <c>durata</c> is measured on. Attribution only.
        /// <paramref name="puppet"/> is false for an enemy THIS machine simulates, whose animation is
        /// the game's own and whose counts are kept apart on purpose.
        /// </summary>
        internal static void NoteTransition(Enemy enemy, string id, int from, int to, float durata, bool puppet)
        {
            try
            {
                Record record = Get(enemy);
                if (record == null)
                    return;

                if (record.Id == null && !string.IsNullOrEmpty(id))
                    record.Id = id;

                record.Transitions++;
                _sessionTransitions++;

                // `durata` is 0 when this enemy had no previous change timestamp: the first transition
                // seen after a scene load, which <c>[EnemyAnim]</c> prints as `durata=0.00`. That is the
                // artefact already documented for the probe (referto ③ §3b): it is NOT a clip that
                // lasted zero, and counting it as "short" would inflate the very criterion being
                // measured. It is counted on its own instead of silently dropped.
                bool firstSight = durata <= 0f;
                bool shortOne = !firstSight && durata < SHORT_SECONDS;

                if (firstSight)
                {
                    record.FirstSight++;
                    _sessionFirstSight++;
                }
                else if (shortOne)
                {
                    record.Short++;
                    _sessionShort++;
                }

                if (!puppet)
                {
                    // The game's own animation on the machine that simulates it. Nothing to attribute:
                    // it says what the criterion measures on that side.
                    record.Locals++;
                    _sessionLocals++;

                    if (shortOne)
                    {
                        record.LocalsShort++;
                        _sessionLocalsShort++;
                    }

                    return;
                }

                float now = Time.time;
                bool fromWire = record.LastTo == to && now - record.LastToAt <= WIRE_WINDOW;
                bool fromWirePrev = record.BeforeLastTo == to && now - record.BeforeLastToAt <= WIRE_WINDOW;

                if (fromWire)
                {
                    record.FromWire++;
                    _sessionFromWire++;

                    if (shortOne)
                    {
                        record.ShortFromWire++;
                        _sessionShortFromWire++;
                    }
                }
                else if (fromWirePrev)
                {
                    record.FromWirePrev++;

                    if (shortOne)
                        record.ShortFromWirePrev++;
                }
                else
                {
                    // The animator entered a state NOBODY ASKED FOR: the puppet went where the wire did
                    // not send it. This is the count that refutes or confirms hypothesis (A).
                    record.FromPuppet++;
                    _sessionFromPuppet++;

                    if (shortOne)
                    {
                        record.ShortFromPuppet++;
                        _sessionShortFromPuppet++;
                    }
                }

                Emit(record, now);
            }
            catch (Exception)
            {
                // Same rule as every other marker in this mod.
            }
        }

        /// <summary>
        /// Session totals, printed at shutdown next to the other summaries. The two numbers that
        /// decide ③-bis are <c>corteDalFilo</c> and <c>corteDalPuppet</c>: the criterion is declared in
        /// the header, before the data exists.
        /// </summary>
        internal static string Summary()
        {
            return $"summary sessione: arrivi={_sessionArrivals} ritorni={_sessionReturns} " +
                   $"transizioni={_sessionTransitions} primaVeduta={_sessionFirstSight} " +
                   $"dalFilo={_sessionFromWire} " +
                   $"dalPuppet={_sessionFromPuppet} corte={_sessionShort} " +
                   $"corteDalFilo={_sessionShortFromWire} corteDalPuppet={_sessionShortFromPuppet} " +
                   $"locali={_sessionLocals} localiCorte={_sessionLocalsShort}";
        }

        /// <summary>
        /// One line per enemy, at most every <c>LOG_COOLDOWN</c> seconds and only if something
        /// new happened; a global budget on top. The two halves of the question sit in the same line so
        /// they can never be read apart.
        /// </summary>
        private static void Emit(Record record, float now)
        {
            if (record.LastLogArrivals == record.Arrivals &&
                record.LastLogAttributions == record.Transitions)
                return;

            if (now - record.LastLog < LOG_COOLDOWN)
                return;

            if (now - _windowAt >= 1f)
            {
                _windowAt = now;
                _window = 0;
            }

            if (_window >= MAX_LINES_PER_SECOND)
                return;

            _window++;
            record.LastLog = now;
            record.LastLogArrivals = record.Arrivals;
            record.LastLogAttributions = record.Transitions;

            float mean = record.Intervals > 0 ? record.TotalGap / record.Intervals : 0f;

            ModLog.Info($"{Marker} {Verb}: nemico={Label(record)} arrivi={record.Arrivals} " +
                        $"ripetuti={record.Repeated} ritorni={record.Returns} " +
                        $"distinti={record.DistinctCount} intervallo={Ms(mean)} · " +
                        $"chi: transizioni={record.Transitions} primaVeduta={record.FirstSight} " +
                        $"dalFilo={record.FromWire} " +
                        $"dalFiloPrec={record.FromWirePrev} dalPuppet={record.FromPuppet} " +
                        $"corte={record.Short} corteDalFilo={record.ShortFromWire} " +
                        $"corteDalPuppet={record.ShortFromPuppet} " +
                        $"locali={record.Locals} localiCorte={record.LocalsShort} · t={Tempo()}");
        }

        private static Record Get(Enemy enemy)
        {
            if (enemy == null)
                return null;

            int key;
            try
            {
                key = enemy.GetInstanceID();
            }
            catch (Exception)
            {
                return null;
            }

            Record record;
            if (_records.TryGetValue(key, out record))
                return record;

            if (_records.Count >= MAX_ENEMIES)
                return null; // past the bound the measurement stops growing rather than the log flooding

            record = new Record();
            record.Enemy = enemy;
            _records[key] = record;
            return record;
        }

        /// <summary>
        /// The enemy by its FULL id (NU note: ShortId collapsed all 31 [Anim] filo lines onto
        /// "nemico=D02Z01S03@SPAWN"). This line carries no position, so a unique label is the only
        /// way to read it per enemy; FullId is the same key [EnemyTree]/[EnemyTick] use. Read lazily,
        /// only when a line is written (once every two seconds per enemy): resolving the id costs a
        /// lookup per registered enemy and has no business running twenty times a second.
        /// </summary>
        private static string Label(Record record)
        {
            try
            {
                if (!string.IsNullOrEmpty(record.Id))
                    return EnemySyncManager.FullIdOf(record.Id);

                return record.Enemy != null ? record.Enemy.GetType().Name : "?";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static string Ms(float seconds)
        {
            return (seconds * 1000f).ToString("F0", CultureInfo.InvariantCulture) + "ms";
        }

        private static string Tempo()
        {
            return Time.time.ToString("F1", CultureInfo.InvariantCulture);
        }
    }
}
