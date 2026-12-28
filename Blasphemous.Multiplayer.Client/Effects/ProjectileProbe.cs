using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Blasphemous.ModdingAPI;
using Framework.Managers;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Enemies.Projectiles;
using HarmonyLib;
using UnityEngine;

namespace Blasphemous.Multiplayer.Client
{
    /// <summary>
    /// NU4a - THE PROJECTILE'S POSITION MARKER. Read-only: nothing here writes a field of the game,
    /// calls a game method or changes a decision.
    ///
    /// WHY IT EXISTS. Before this probe the log could not answer "does the projectile MOVE?".
    /// Measured in the session-3 log: <c>[Proj]</c> / <c>[Projectile]</c> = 0 occurrences in either
    /// file; the <c>pos=</c> of <c>[ProxyGuard]</c> is WHO ENTERED THE AREA (a player), never the jar.
    /// The relay announces a projectile ONCE - <c>[FxRelay] mando prefab="JarProjectile"
    /// pos=(-361.7, 97.9) rotZ=0.0</c> - and the receiver then creates a pool copy and says so
    /// (<c>istanzio ... (local copy from pool: effect now belongs to THIS machine)</c>), after which
    /// the copy is on its own. So the ONE missing datum is the projectile's position over time: every
    /// NU4 fix after this one is judged on it.
    ///
    /// WHERE THE PROJECTILES LIVE (found by reading the game, declared here because this file is the
    /// place somebody will come back to):
    ///   * <c>Gameplay.GameControllers.Enemies.Projectiles.Projectile : Entity</c> - the base type.
    ///     It has <c>public Entity owner</c>, <c>public Vector2 velocity</c>,
    ///     <c>public float timeToLive</c> and moves itself in <c>OnUpdate</c> with
    ///     <c>transform.Translate(velocity * Time.deltaTime)</c>. Subtypes: StraightProjectile (the
    ///     jar), HomingProjectile, BoomerangProjectile, AcceleratedProjectile, CurvedProjectile,
    ///     OscillatingProjectile, TargetedProjectile, SplineFollowingProjectile, BouncingProjectile,
    ///     CrawlerProjectile, ParriableProjectile.
    ///   * <c>BossStraightProjectileAttack.Shoot</c> (bosses/common attacks, the botijera's
    ///     <c>JarAttack</c> is one) creates the copy through <c>PoolManager.Instance.ReuseObject</c>
    ///     and only THEN calls <c>Init(direction, speed)</c>, which is what writes <c>velocity</c>.
    ///     That is why the birth line reads <c>vel=(0.0, 0.0)</c>: the velocity is handed over one
    ///     call later, and the <c>primo-movimento</c> line is what catches it.
    ///   * <c>ProjectilePool.Spawn</c> (BellGhost, MeltedLady, RangedBoomerang) does NOT go through
    ///     PoolManager: it re-activates an <c>Object.Instantiate</c>d copy. Those are not visible to
    ///     the hook below, which is why there is a SECOND, slow source: <c>Adopt</c> scans
    ///     <c>Entity.LivingEntities</c> once a second and picks up any live Projectile the pool hook
    ///     never saw. Read-only as well.
    ///   * NOT covered, stated instead of hidden: <c>StonersRock</c> (the stoner's rock) is a
    ///     <c>Weapon</c>, not a <c>Projectile</c>, it is born in <c>RockPool.GetRock</c> with
    ///     <c>Object.Instantiate</c> and moves through a <c>Rigidbody2D</c>. Neither hook sees it.
    ///
    /// WHAT THE HANDLE IS. The concern "a pool copy with no handle cannot be read" does not apply
    /// here: <c>PoolManager.ReuseObject</c> RETURNS its <c>ObjectInstance</c>, which exposes
    /// <c>GameObject</c>. The postfix takes it as <c>__result</c>, so every birth arrives with its
    /// own handle and the marker reads <c>transform.position</c>, <c>velocity</c> and the remaining
    /// time to live from the real object - not from a name looked up later.
    ///
    /// THE LINE, and the four moments it is written (per projectile, with <c>id</c> and
    /// <c>prefab</c>, rate-limited to <c>SAMPLE_SECONDS</c> = 2 lines per second):
    ///   nascita          one line, at the creation (pos = the spawn point, owner = io/altro)
    ///   primo-movimento  one line, the first frame in which velocity or position is no longer the
    ///                    birth value - this is the "the velocity arrives after Shoot returns" moment
    ///   samples          every 0.5 s at most, so "does it move" has an answer over time
    ///   dopo=&lt;N&gt;s       one line at <c>AFTER_SECONDS</c> (0.2 s since NU4b): it carries
    ///                    <c>esito=si-muove|fermo</c>, the verdict the question asks for. A copy
    ///                    retired before that gets the same verdict on its <c>alla-fine</c> line,
    ///                    so a short-lived jar (the owner's too) is still judged
    ///   fine             one line, when the copy is destroyed or goes back to the pool
    /// </summary>
    [HarmonyPatch(typeof(PoolManager), nameof(PoolManager.ReuseObject))]
    internal static class ProjectilePoolHook
    {
        /// <summary>
        /// Postfix on the game's only pool instantiation method. <c>__result</c> is the
        /// <c>ObjectInstance</c> the game just handed out: it is the handle to the projectile, which
        /// is exactly what a marker needs. Observing only: the return value is not touched.
        /// </summary>
        [HarmonyPostfix]
        private static void Postfix(GameObject prefab, PoolManager.ObjectInstance __result)
        {
            ProjectileProbe.NotePoolSpawn(prefab, __result);
        }
    }

    internal static class ProjectileProbe
    {
        /// <summary>The marker: a grep target, so it is written once here.</summary>
        internal const string Marker = "[Proj]";

        /// <summary>Seconds between two samples of the same projectile (2 lines per second).</summary>
        private const float SAMPLE_SECONDS = 0.5f;

        /// <summary>
        /// When the "does it move?" line is due, measured from the birth. NU4b: lowered from 1.0 s
        /// because a jar is often retired in 0.2-0.4 s - the owner too - and the 1.0 s verdict was
        /// lost for every one of them. A flight that ends before this still gets its verdict at
        /// the end (EmitVerdict on Gone).
        /// </summary>
        private const float AFTER_SECONDS = 0.2f;

        /// <summary>Distance from the birth point that counts as "moved", in world units.</summary>
        private const float MOVED_UNITS = 0.5f;

        /// <summary>First-movement threshold: any of the two means the projectile has started.</summary>
        private const float FIRST_MOVE_UNITS = 0.05f;
        private const float FIRST_MOVE_SPEED = 0.05f;

        /// <summary>
        /// Projectiles followed at once. Past it the OLDEST record is dropped (and counted), never the
        /// newest: a diagnostic must not grow without a bound - the precedent is the 4950-line flood.
        /// </summary>
        private const int MAX_TRACKED = 64;

        /// <summary>
        /// Budget for the PERIODIC samples only (the four event lines bypass it: they are one per
        /// projectile and they are the measurement). Same shape as the relay's 20/s brake.
        /// </summary>
        private const int MAX_SAMPLES_PER_SECOND = 12;

        /// <summary>How often the adoption scan runs: it is an array allocation, so not per frame.</summary>
        private const float ADOPT_SECONDS = 1f;

        /// <summary>What one projectile's line is made of.</summary>
        private class Record
        {
            public int Id;
            public string Prefab;
            public string Owner;
            public Projectile Proj;
            public GameObject Go;
            public Vector3 Birth;
            public float BirthAt;
            public float LastSample;
            public bool FirstMove;
            public bool After;
        }

        private static readonly List<Record> _records = new List<Record>();

        /// <summary>Handles already registered, so the pool's own recursion cannot register twice.</summary>
        private static readonly Dictionary<int, Record> _byHandle = new Dictionary<int, Record>();

        /// <summary>
        /// Prefab instance id -> "this one carries a Projectile". The postfix runs for EVERY pool spawn
        /// in the game (dust, blood, muzzle flashes), so the component lookup is answered once per
        /// prefab instead of on every spawn; same shape as the relay's own <c>_interesting</c> cache.
        /// </summary>
        private static readonly Dictionary<int, bool> _isProjectile = new Dictionary<int, bool>();

        /// <summary>Births this session: the id in the line is the n-th birth, not a game handle.</summary>
        private static int _births;
        private static int _lines;
        private static int _scartati;
        private static int _fini;
        private static int _siMuove;
        private static int _fermo;
        private static int _primiMovimenti;

        private static float _sampleWindowAt = -1000f;
        private static int _sampleWindow;
        private static float _lastAdopt = -1000f;

        private static FieldInfo _ttlField;
        private static bool _ttlLooked;

        /// <summary>
        /// A copy was just taken from a pool. Called by the postfix; never throws (a marker must not
        /// cost the game an effect).
        /// </summary>
        internal static void NotePoolSpawn(GameObject prefab, PoolManager.ObjectInstance instance)
        {
            try
            {
                if (instance == null)
                    return;

                GameObject go = instance.GameObject;
                if (go == null)
                    return;

                if (!CarriesProjectile(prefab))
                    return; // not a projectile: the [FxRelay] marker owns those

                Projectile projectile = go.GetComponent<Projectile>();
                if (projectile == null)
                    projectile = go.GetComponentInChildren<Projectile>(true);
                if (projectile == null)
                    return; // the prefab has one, this copy does not: nothing to read

                Register(projectile, go, go.transform.position,
                         prefab != null ? Clean(prefab.name) : Clean(go.name));
            }
            catch (Exception)
            {
                // Losing a measurement is survivable; throwing out of a pool postfix is not.
            }
        }

        /// <summary>
        /// Per frame, from <c>Multiplayer.OnLateUpdate</c>. Samples the tracked projectiles and, once a
        /// second, adopts the ones the pool hook cannot see.
        /// </summary>
        internal static void Tick()
        {
            try
            {
                Sample();
                Adopt();
            }
            catch (Exception)
            {
                // Same rule as every other marker in this mod.
            }
        }

        /// <summary>Scene change: every copy of the previous scene is gone.</summary>
        internal static void LevelLoaded()
        {
            try
            {
                _records.Clear();
                _byHandle.Clear();

                // Cleared too: a scene's prefabs are unloaded with it, and Unity can hand their
                // instance ids to something else. Answering "not a projectile" from the previous
                // scene would silently lose a whole room's measurement.
                _isProjectile.Clear();

                _lastAdopt = -1000f;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Session total, printed at shutdown next to the other summaries: a shorter log is a counted
        /// one, not a lost one. Zero births is a result too - it says no projectile was followed.
        /// </summary>
        internal static string Summary()
        {
            return $"summary sessione: nati={_births} primoMovimento={_primiMovimenti} " +
                   $"siMuove={_siMuove} fermo={_fermo} fini={_fini} righe={_lines} " +
                   $"scartatiPerTetto={_scartati}";
        }

        // ------------------------------------------------------------------------------------------
        // REGISTRATION
        // ------------------------------------------------------------------------------------------

        /// <summary>
        /// "Does this prefab carry a Projectile?", answered once per prefab. On a cache miss the answer
        /// is looked up on the live copy that is being handed out (a pooled copy is an Instantiate of
        /// the prefab, so the two have the same components); when there is no prefab at all the answer
        /// is "probe the copy", which the caller does anyway.
        /// </summary>
        private static bool CarriesProjectile(GameObject prefab)
        {
            if (prefab == null)
                return true;

            int id;
            try
            {
                id = prefab.GetInstanceID();
            }
            catch (Exception)
            {
                return true;
            }

            bool cached;
            if (_isProjectile.TryGetValue(id, out cached))
                return cached;

            bool value = false;
            try
            {
                value = prefab.GetComponent<Projectile>() != null ||
                        prefab.GetComponentInChildren<Projectile>(true) != null;
            }
            catch (Exception)
            {
                value = false;
            }

            _isProjectile[id] = value;
            return value;
        }

        private static void Register(Projectile projectile, GameObject go, Vector3 position, string prefab)
        {
            int handle;
            try
            {
                handle = go.GetInstanceID();
            }
            catch (Exception)
            {
                return;
            }

            float now = Time.time;

            Record existing;
            if (_byHandle.TryGetValue(handle, out existing))
            {
                // The pool's own recursion (ReuseObject -> CreatePool -> ReuseObject) reports the same
                // object twice in the same frame. That is ONE birth, not two: anything closer than
                // half a frame is the same call arriving twice.
                if (now - existing.BirthAt < 0.001f)
                    return;

                // A real reuse: the same pool copy, thrown again. It is a NEW birth (new id) and the
                // counters restart, because the old flight is over.
                existing.Proj = projectile;
                existing.Owner = Owner(projectile);
                existing.Birth = position;
                existing.BirthAt = now;
                existing.LastSample = now;
                existing.FirstMove = false;
                existing.After = false;
                existing.Id = ++_births;
                existing.Prefab = prefab;

                _lines++;
                Write(existing, "nuova nascita (copia di pool riusata)");
                return;
            }

            if (_records.Count >= MAX_TRACKED)
            {
                Record oldest = _records[0];
                _records.RemoveAt(0);
                _byHandle.Remove(HandleOf(oldest));

                _scartati++;
                LogThrottled(ref _lastDropLog,
                             $"{Marker} tetto di {MAX_TRACKED} proiettili seguiti: il piu' vecchio " +
                             $"e' uscito dalla misura (scartati per tetto={_scartati})");
            }

            Record record = new Record();
            record.Id = ++_births;
            record.Prefab = prefab;
            record.Owner = Owner(projectile);
            record.Proj = projectile;
            record.Go = go;
            record.Birth = position;
            record.BirthAt = now;
            record.LastSample = now;

            _records.Add(record);
            _byHandle[handle] = record;

            _lines++;
            Write(record, "nascita");
        }

        private static float _lastDropLog = -1000f;

        // ------------------------------------------------------------------------------------------
        // SAMPLING
        // ------------------------------------------------------------------------------------------

        private static void Sample()
        {
            int count = _records.Count;
            for (int i = count - 1; i >= 0; i--)
            {
                Record record = _records[i];
                if (record == null)
                {
                    _records.RemoveAt(i);
                    continue;
                }

                string reason;
                if (Gone(record, out reason))
                {
                    // NU4b: judge the flight even when the game retires the copy before
                    // AFTER_SECONDS. This is the same criterion (distance from birth > MOVED_UNITS),
                    // read where the jar actually ends instead of never being read.
                    if (!record.After)
                    {
                        Vector3 finalPosition = record.Birth;
                        try
                        {
                            if (record.Go != null)
                                finalPosition = record.Go.transform.position;
                        }
                        catch (Exception)
                        {
                            finalPosition = record.Birth;
                        }

                        EmitVerdict(record, finalPosition,
                                    $"alla-fine (vissuto={F(Time.time - record.BirthAt)}s)");
                    }

                    _lines++;
                    Write(record, "fine (" + reason + ")");
                    _fini++;
                    _byHandle.Remove(HandleOf(record));
                    _records.RemoveAt(i);
                    continue;
                }

                Vector3 position = record.Go.transform.position;
                float moved = Vector3.Distance(position, record.Birth);
                float speed = Speed(record.Proj);

                if (!record.FirstMove && (moved > FIRST_MOVE_UNITS || speed > FIRST_MOVE_SPEED))
                {
                    record.FirstMove = true;
                    _primiMovimenti++;
                    _lines++;
                    Write(record, "primo-movimento");
                }

                if (!record.After && Time.time - record.BirthAt >= AFTER_SECONDS)
                {
                    EmitVerdict(record, position, $"dopo={F(AFTER_SECONDS)}s");
                }

                if (Time.time - record.LastSample >= SAMPLE_SECONDS && SampleBudget())
                {
                    record.LastSample = Time.time;
                    _lines++;
                    Write(record, "campione");
                }
            }
        }

        /// <summary>
        /// NU4b — the one verdict, shared by the timed line and the at-death line: "moved" means
        /// more than MOVED_UNITS from the birth point. Missing it would either double-count a
        /// projectile (timed AND at death) or lose the jar that dies before AFTER_SECONDS.
        /// </summary>
        private static void EmitVerdict(Record record, Vector3 position, string label)
        {
            if (record == null || record.After)
                return;

            record.After = true;

            float moved = Vector3.Distance(position, record.Birth);
            bool moves = moved > MOVED_UNITS;
            if (moves)
                _siMuove++;
            else
                _fermo++;

            _lines++;
            Write(record, label + " esito=" + (moves ? "si-muove" : "fermo"));
        }

        private static bool Gone(Record record, out string reason)
        {
            reason = null;

            try
            {
                if (record.Go == null)
                {
                    reason = "distrutto";
                    return true;
                }

                if (!record.Go.activeInHierarchy)
                {
                    reason = "disattivato, tornato al pool";
                    return true;
                }

                if (record.Proj == null)
                {
                    reason = "componente distrutto";
                    return true;
                }

                return false;
            }
            catch (Exception)
            {
                reason = "illeggibile";
                return true;
            }
        }

        private static bool SampleBudget()
        {
            float now = Time.time;

            if (now - _sampleWindowAt >= 1f)
            {
                _sampleWindowAt = now;
                _sampleWindow = 0;
            }

            if (_sampleWindow < MAX_SAMPLES_PER_SECOND)
            {
                _sampleWindow++;
                return true;
            }

            return false;
        }

        /// <summary>
        /// The second source: projectiles born WITHOUT the pool (<c>ProjectilePool.Spawn</c> in
        /// BellGhost, MeltedLady, RangedBoomerang, and the enemies that call Object.Instantiate
        /// directly). One scan per second over the game's own list of live entities: an allocation,
        /// so it is rate-limited and never per frame.
        /// </summary>
        private static void Adopt()
        {
            if (Time.time - _lastAdopt < ADOPT_SECONDS)
                return;

            _lastAdopt = Time.time;

            Entity[] all;
            try
            {
                all = Entity.LivingEntities;
            }
            catch (Exception)
            {
                return;
            }

            if (all == null)
                return;

            for (int i = 0; i < all.Length; i++)
            {
                Projectile projectile = all[i] as Projectile;
                if (projectile == null)
                    continue;

                GameObject go;
                try
                {
                    go = projectile.gameObject;
                }
                catch (Exception)
                {
                    continue;
                }

                if (go == null || !go.activeInHierarchy)
                    continue;

                int handle;
                try
                {
                    handle = go.GetInstanceID();
                }
                catch (Exception)
                {
                    continue;
                }

                if (_byHandle.ContainsKey(handle))
                    continue;

                Register(projectile, go, go.transform.position, Clean(go.name));
            }
        }

        // ------------------------------------------------------------------------------------------
        // THE LINE
        // ------------------------------------------------------------------------------------------

        private static void Write(Record record, string what)
        {
            try
            {
                Vector3 position = record.Go != null ? record.Go.transform.position : record.Birth;
                float rotZ = record.Go != null ? record.Go.transform.eulerAngles.z : 0f;
                float moved = Vector3.Distance(position, record.Birth);
                Vector2 velocity = Velocity(record.Proj);

                ModLog.Info($"{Marker} id={record.Id} prefab=\"{record.Prefab}\" owner={record.Owner} " +
                            $"pos=({F(position.x)}, {F(position.y)}) rotZ={F(rotZ)} " +
                            $"vel=({F(velocity.x)}, {F(velocity.y)}) vita={F(Life(record.Proj))} " +
                            $"spostato={F(moved)} t={Tempo()} · {what}");
            }
            catch (Exception)
            {
                // A line that cannot be written is worth less than the frame it was written in.
            }
        }

        /// <summary>
        /// Which machine the copy belongs to, in the terms the relay already uses: <c>io</c> when the
        /// local game created it, <c>altro</c> when it exists here because the other machine sent it
        /// (<c>EffectRelay.ApplyFromWire</c>). It is the field that tells "the jar I threw" from "the
        /// jar that arrived", which is the whole NU4 question.
        /// </summary>
        private static string Owner(Projectile projectile)
        {
            try
            {
                return EffectRelay.ApplyingFromWire ? "altro" : "io";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static Vector2 Velocity(Projectile projectile)
        {
            try
            {
                return projectile != null ? projectile.velocity : Vector2.zero;
            }
            catch (Exception)
            {
                return Vector2.zero;
            }
        }

        private static float Speed(Projectile projectile)
        {
            return Velocity(projectile).magnitude;
        }

        /// <summary>
        /// Remaining life: <c>_currentTTL</c>, the protected field <c>Projectile.OnUpdate</c>
        /// decrements. Read by reflection because the game keeps it protected and the public
        /// <c>timeToLive</c> is only the RESET value, not the remaining one. On any failure the public
        /// field is printed instead, so the column is never empty.
        /// </summary>
        private static float Life(Projectile projectile)
        {
            if (projectile == null)
                return 0f;

            try
            {
                if (!_ttlLooked)
                {
                    _ttlLooked = true;
                    _ttlField = typeof(Projectile).GetField("_currentTTL",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                }

                if (_ttlField != null)
                    return Convert.ToSingle(_ttlField.GetValue(projectile), CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
            }

            try
            {
                return projectile.timeToLive;
            }
            catch (Exception)
            {
                return 0f;
            }
        }

        private static int HandleOf(Record record)
        {
            try
            {
                return record != null && record.Go != null ? record.Go.GetInstanceID() : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>
        /// The prefab name without Unity's instantiation suffix, so the same projectile reads the same
        /// way as the <c>prefab="JarProjectile"</c> of <c>[FxRelay]</c> and the two markers join.
        /// </summary>
        private static string Clean(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "?";

            int clone = name.LastIndexOf("(Clone)", StringComparison.Ordinal);
            if (clone > 0)
                name = name.Substring(0, clone).TrimEnd();

            return name;
        }

        private static string F(float value)
        {
            return value.ToString("F1", CultureInfo.InvariantCulture);
        }

        private static string Tempo()
        {
            return Time.time.ToString("F1", CultureInfo.InvariantCulture);
        }

        private static void LogThrottled(ref float last, string line)
        {
            float now = Time.time;
            if (now - last < 1f)
                return;

            last = now;
            ModLog.Info(line);
        }
    }
}
