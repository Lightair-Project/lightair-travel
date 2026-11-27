using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LightairTravel
{
    public enum LegKind { Planet, Belt, Hole }

    /// <summary>What a leg asks of the ship, camera and screen at a moment.</summary>
    public struct LegFx
    {
        public float thrust, dust, reentry, exposure, shake;
        public static LegFx Default => new LegFx { thrust = 1.1f, dust = 1f };
    }

    /// <summary>
    /// One stop on the journey, built around its own origin. Planning (paths, shots, timing) is
    /// done in the constructor from the leg's seed and is cheap; the geometry is built a step at
    /// a time by `Step`, so the next leg can be built in the background during the current one.
    /// </summary>
    public abstract class Leg
    {
        public readonly int Index;
        public readonly int Seed;
        public readonly float Duration;
        public readonly LegKind Kind;
        protected readonly string quality;
        protected readonly TravelLook look;
        protected readonly List<Object> owned = new List<Object>();
        protected readonly List<Shot> shots = new List<Shot>();
        protected Combat combat;
        public GameObject Root { get; private set; }
        IEnumerator build;
        int stepCount;

        /// <summary>Yielded by a build that is waiting on a worker thread: stop for this frame.</summary>
        public static readonly object Wait = new object();
        public bool Built { get; private set; }

        protected Leg(LegKind kind, int index, int seed, float duration, string quality)
        {
            Kind = kind;
            Index = index;
            Seed = seed;
            Duration = duration;
            this.quality = quality;
            look = TravelLook.FromSeed(seed);
        }

        public static Leg Create(LegKind kind, int index, int seed, string quality, Transform parent)
        {
            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 60));
            Leg leg = kind switch
            {
                LegKind.Planet => new PlanetLeg(index, seed, rng.NextFloat(42f, 56f), quality),
                LegKind.Belt => new BeltLeg(index, seed, rng.NextFloat(32f, 42f), quality),
                _ => new HoleLeg(index, seed, rng.NextFloat(26f, 34f), quality),
            };
            leg.Root = new GameObject($"Leg {index}: {kind}") { layer = leg.Layer };
            leg.Root.transform.SetParent(parent, false);
            return leg;
        }

        /// <summary>
        /// Builds for about `budgetMs` (at least one step); true once everything is built.
        /// </summary>
        public bool Step(float budgetMs)
        {
            if (Built) return true;
            int previousLayer = Kit.BuildLayer;
            Kit.BuildLayer = Layer;
            try { return StepBuild(budgetMs); }
            finally { Kit.BuildLayer = previousLayer; }
        }

        bool StepBuild(float budgetMs)
        {
            build ??= Build(Root.transform);
            var total = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                bool more = build.MoveNext();
                stepCount++;
                if (watch.ElapsedMilliseconds > 6)
                    Debug.Log($"Lightair Travel: {Kind} leg {Index} build step {stepCount} took {watch.ElapsedMilliseconds} ms");
                if (!more)
                {
                    Built = true;
                    return true;
                }
                if (build.Current == Wait && budgetMs < 1e5f)
                    return false;
                if (total.Elapsed.TotalMilliseconds >= budgetMs)
                    return false;
            }
        }

        /// <summary>
        /// Legs alternate between two layers. Each is built in place on its own layer, which the
        /// camera and sun don't see until it's that leg's turn; switching places is then just a
        /// change of what the camera sees, with nothing to move or switch on.
        /// </summary>
        public int Layer => 8 + Index % 2;

        public void Finish()
        {
            while (!Step(1e6f)) { }
        }

        protected abstract IEnumerator Build(Transform root);

        /// <summary>The ship's path pose `s` seconds into the leg (banked into turns), before manoeuvres.</summary>
        public abstract Pose Base(float s);

        /// <summary>The ship itself: the path pose with this leg's manoeuvres on top.</summary>
        public Pose Ship(float s) => Maneuvered(Base(s), s);

        /// <summary>The same, kept level (for the camera).</summary>
        public abstract Pose Frame(float s);

        /// <summary>Height above the ground at `p`, or -1 where there's no planet below.</summary>
        public virtual float Altitude(Vector3 p) => -1f;

        public Combat Fight => combat;

        public float Speed(float s) => (Base(s + 0.05f).position - Base(s - 0.05f).position).magnitude / 0.1f;

        public virtual void Update(float s) => combat?.Update(s);

        public virtual LegFx Fx(float s)
        {
            var fx = LegFx.Default;
            if (combat != null) fx.exposure += combat.Exposure(s);
            return fx;
        }

        /// <summary>The fights of this leg, in the given windows of leg time.</summary>
        protected void Fights(Transform root, params (float from, float to)[] windows) =>
            combat = new Combat(this, Seed, root, look, windows);

        /// <summary>Sets the sky, the air and the sun for this place.</summary>
        public abstract void Enter(Light sun);

        public void Camera(float s, out Vector3 position, out Quaternion rotation, out float fov)
        {
            // During a fight: behind the ship, leaning towards the enemies.
            if (combat != null && combat.InFight(s))
            {
                var ship = Base(s);
                var behind = Frame(s - 0.3f);
                position = ship.position - behind.Forward * 24f + behind.Up * 8f;
                var focus = combat.Focus(s, out float weight);
                var ahead = ship.position + ship.Forward * 30f;
                var target = weight > 0f ? Vector3.Lerp(ahead, focus, 0.4f * weight / (1f + weight) * 2f) : ahead;
                rotation = Quaternion.LookRotation(target - position, behind.Up);
                fov = 60f;
                return;
            }

            var shot = shots[shots.Count - 1];
            foreach (var candidate in shots)
                if (s < candidate.end) { shot = candidate; break; }
            shot.Evaluate(this, s, out position, out rotation, out fov);
        }

        public bool Released { get; private set; }

        /// <summary>Hands everything the leg made to the graveyard, which destroys it a little each frame.</summary>
        public virtual void Release()
        {
            if (Released) return;
            Released = true;
            foreach (Transform child in Root.transform) Graveyard.Bury(child.gameObject);
            foreach (var o in owned) Graveyard.Bury(o);
            Graveyard.Bury(Root);
        }

        protected static void SetLight(Light sun, Vector3 towardsSun, Color color, float intensity, TravelLook look)
        {
            sun.transform.rotation = Quaternion.LookRotation(-towardsSun);
            sun.color = color;
            sun.intensity = intensity;
            RenderSettings.ambientSkyColor = look.ambient;
            RenderSettings.ambientEquatorColor = look.ambient * 0.6f;
            RenderSettings.ambientGroundColor = look.shadowTint * 0.4f;
        }

        // ---- The ship's manoeuvres ---------------------------------------------------------

        public enum Move { Roll, Jink, Boost }

        public struct Maneuver
        {
            public Move move;
            public float start, length, sign;
        }

        protected readonly List<Maneuver> maneuvers = new List<Maneuver>();

        /// <summary>Plans rolls, jinks and boosts every 4–9 s over [from, to), skipping the `quiet` windows.</summary>
        protected void PlanManeuvers(int salt, float from, float to, params (float a, float b)[] quiet)
        {
            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(Seed, salt));
            for (float t = from + rng.NextFloat(1f, 4f); t < to - 3f; t += rng.NextFloat(4f, 9f))
            {
                bool skip = false;
                foreach (var (a, b) in quiet) if (t > a - 2.5f && t < b) skip = true;
                if (skip) continue;
                var move = (Move)rng.NextInt(3);
                float length = move switch { Move.Roll => rng.NextFloat(1.1f, 1.5f), Move.Jink => rng.NextFloat(0.9f, 1.4f), _ => rng.NextFloat(2f, 2.8f) };
                maneuvers.Add(new Maneuver { move = move, start = t, length = length, sign = rng.NextBool() ? 1f : -1f });
            }
        }

        /// <summary>Manoeuvres that started in (from, to], for their sounds and thruster puffs.</summary>
        public IEnumerable<Maneuver> Started(float from, float to)
        {
            foreach (var m in maneuvers)
                if (m.start > from && m.start <= to) yield return m;
        }

        /// <summary>Extra thrust from a boost in progress (0..1).</summary>
        public float Surge(float s)
        {
            float x = 0f;
            foreach (var m in maneuvers)
                if (m.move == Move.Boost && s >= m.start && s < m.start + m.length)
                    x = Mathf.Max(x, Mathf.Sin((s - m.start) / m.length * Mathf.PI));
            return x;
        }

        Pose Maneuvered(Pose b, float s)
        {
            var offset = Vector3.zero;
            float roll = 0f, pitch = 0f, yaw = 0f;
            foreach (var m in maneuvers)
            {
                if (s < m.start || s >= m.start + m.length) continue;
                float u = (s - m.start) / m.length;
                switch (m.move)
                {
                    case Move.Roll:
                    {
                        // A barrel roll around a small corkscrew.
                        float e = u * u * (3f - 2f * u);
                        float a = e * Mathf.PI * 2f;
                        roll += m.sign * e * 360f;
                        offset += new Vector3(Mathf.Sin(a) * 3.5f * m.sign, (1f - Mathf.Cos(a)) * 1.8f, 0f);
                        break;
                    }
                    case Move.Jink:
                    {
                        // A quick side-step and back, leaning into it.
                        float x = Mathf.SmoothStep(0f, 1f, u / 0.35f) - Mathf.SmoothStep(0f, 1f, (u - 0.55f) / 0.45f);
                        float dx = (u < 0.35f ? 1f : u > 0.55f ? -1f : 0f) * Mathf.Sin(Mathf.Clamp01(u < 0.35f ? u / 0.35f : (u - 0.55f) / 0.45f) * Mathf.PI);
                        offset.x += x * 8f * m.sign;
                        roll -= dx * 28f * m.sign;
                        yaw += dx * 6f * m.sign;
                        break;
                    }
                    default:
                    {
                        // Boost: surge ahead of where the path is, nose a touch up.
                        float k = Mathf.Sin(u * Mathf.PI);
                        offset.z += k * k * 36f;
                        pitch -= k * 3f;
                        break;
                    }
                }
            }
            // A little life even when cruising.
            roll += Mathf.Sin(s * 1.3f + Seed) * 1.2f;
            pitch += Mathf.Sin(s * 0.9f + Seed * 0.5f) * 0.8f;

            var rot = b.rotation * Quaternion.Euler(pitch, yaw, roll);
            return new Pose { position = b.position + b.rotation * offset, rotation = rot };
        }

        // ---- Wingmen ------------------------------------------------------------------------

        public static readonly Vector3[] WingSlots = { new Vector3(-16f, -1.5f, -9f), new Vector3(17f, -2.5f, -13f) };

        enum Wing { Slot, Spread, Cross, Roll, Cover, Attack }

        struct WingMove
        {
            public Wing move;
            public float start, length;
        }

        List<WingMove>[] wingPlans;

        void PlanWings()
        {
            if (wingPlans != null) return;
            wingPlans = new List<WingMove>[2];
            for (int k = 0; k < 2; k++)
            {
                var rng = new Unity.Mathematics.Random(PlanetShape.Hash(Seed, 820 + k));
                var list = new List<WingMove>();
                for (float t = rng.NextFloat(0.5f, 3f); t < Duration - 2f;)
                {
                    float len = rng.NextFloat(3f, 6.5f);
                    bool fight = combat != null && combat.InFight(t + len * 0.5f);
                    var move = fight && rng.NextFloat() < 0.7f ? Wing.Attack : (Wing)rng.NextInt(5);
                    list.Add(new WingMove { move = move, start = t, length = Mathf.Min(len, Duration - 1f - t) });
                    t += len + rng.NextFloat(0.5f, 2.5f);
                }
                wingPlans[k] = list;
            }
        }

        /// <summary>The gentle drift every wingman has in its slot.</summary>
        public static Vector3 WingDrift(int k, float s) =>
            new Vector3(2.5f * Mathf.Sin(0.7f * s + k * 2.1f), 1.5f * Mathf.Sin(0.9f * s + k), 3f * Mathf.Sin(0.5f * s + k * 1.4f));

        /// <summary>Where wingman `k` is relative to the lead's level frame (right, up, forward), `s` into the leg.</summary>
        Vector3 WingOffset(int k, float s, out float roll)
        {
            PlanWings();
            var slot = WingSlots[k];
            float side = Mathf.Sign(slot.x);
            roll = 0f;
            var o = slot + WingDrift(k, s);
            foreach (var m in wingPlans[k])
            {
                if (s < m.start || s >= m.start + m.length) continue;
                float u = (s - m.start) / m.length;
                float w = Mathf.SmoothStep(0f, 1f, u / 0.2f) * Mathf.SmoothStep(0f, 1f, (1f - u) / 0.2f);   // in and out of the move
                Vector3 target = slot;
                switch (m.move)
                {
                    case Wing.Spread:
                        target = new Vector3(slot.x * 2.3f + 10f * Mathf.Sin(u * 9f) * side, slot.y + 6f * Mathf.Sin(u * 7f), slot.z - 6f);
                        break;
                    case Wing.Cross:
                        target = new Vector3(-slot.x * 1.2f, slot.y + 9f * Mathf.Sin(u * Mathf.PI) * (k == 0 ? 1f : -1f), slot.z - 4f);
                        break;
                    case Wing.Roll:
                    {
                        float e = Mathf.Clamp01((u - 0.2f) / 0.6f);
                        e = e * e * (3f - 2f * e);
                        roll = e * 360f * side;
                        target = slot + new Vector3(Mathf.Sin(e * Mathf.PI * 2f) * 4f * side, (1f - Mathf.Cos(e * Mathf.PI * 2f)) * 2f, 0f);
                        break;
                    }
                    case Wing.Cover:
                        target = new Vector3(slot.x * 0.6f + 8f * Mathf.Sin(u * 5f), 24f + 4f * Mathf.Sin(u * 4f), -28f);
                        break;
                    case Wing.Attack:
                        target = new Vector3(slot.x * 0.7f + 14f * Mathf.Sin(u * 6f) * side, 5f + 5f * Mathf.Sin(u * 8f), 55f + 15f * Mathf.Sin(u * 3f));
                        break;
                }
                o = Vector3.Lerp(o, target, w);
            }
            return o;
        }

        /// <summary>Wingman `k`'s pose `s` into the leg: its own flying around the lead, banked by its motion.</summary>
        public Pose Wingman(int k, float s)
        {
            Vector3 At(float t, out float r)
            {
                var f = Frame(t);
                var o = WingOffset(k, t, out r);
                return f.position + f.Right * o.x + f.Up * o.y + f.Forward * o.z;
            }
            var p = At(s, out float roll);
            var a = At(s - 0.05f, out _);
            var c = At(s + 0.05f, out _);
            var frame = Frame(s);
            var v = (c - a) / 0.1f;
            var acc = (c - 2f * p + a) / 0.0025f;
            var forward = v.sqrMagnitude > 1f ? v.normalized : frame.Forward;
            var right = Vector3.Cross(frame.Up, forward).normalized;
            float bank = Mathf.Clamp(Mathf.Atan(Vector3.Dot(acc, right) / 160f), -1.1f, 1.1f) * Mathf.Rad2Deg;
            var rot = Quaternion.LookRotation(forward, frame.Up) * Quaternion.AngleAxis(-bank + roll, Vector3.forward);
            return new Pose { position = p, rotation = rot };
        }

        /// <summary>Fills [from, to) with random shots from `choices`, each 4–8 s long.</summary>
        protected void RandomShots(ref Unity.Mathematics.Random rng, float from, float to, params Func<float, float, Shot>[] choices)
        {
            int last = -1;
            float t = from;
            while (t < to - 0.01f)
            {
                float len = rng.NextFloat(4f, 8f);
                float end = to - (t + len) < 3f ? to : t + len;
                int pick;
                do pick = rng.NextInt(choices.Length); while (choices.Length > 1 && pick == last);
                last = pick;
                shots.Add(choices[pick](t, end));
                t = end;
            }
        }
    }

    /// <summary>A camera shot over [start, end) of a leg.</summary>
    public sealed class Shot
    {
        public float start, end;
        public Func<Leg, float, (Vector3 pos, Quaternion rot, float fov)> eval;

        public void Evaluate(Leg leg, float s, out Vector3 pos, out Quaternion rot, out float fov)
        {
            var r = eval(leg, s);
            pos = r.pos;
            rot = r.rot;
            fov = r.fov;
        }

        static Shot Make(float start, float end, Func<Leg, float, (Vector3, Quaternion, float)> eval) =>
            new Shot { start = start, end = end, eval = eval };

        /// <summary>
        /// Chase: behind and above the ship along the level frame a moment ago (so it swings out
        /// in turns), rolling with only part of the ship's bank.
        /// </summary>
        public static Shot Chase(float start, float end, float distance, float height, float side = 0f, float lag = 0.35f) =>
            Make(start, end, (leg, s) =>
            {
                var ship = leg.Base(s);
                var level = leg.Frame(s);
                var behind = leg.Frame(s - lag);
                var pos = ship.position - behind.Forward * distance + behind.Up * height + behind.Right * side;
                float bank = Vector3.SignedAngle(level.Up, ship.Up, ship.Forward);
                var up = Quaternion.AngleAxis(bank * 0.3f, behind.Forward) * behind.Up;
                return (pos, Quaternion.LookRotation(ship.position + ship.Forward * 10f - pos, up), 58f);
            });

        /// <summary>Alongside the ship, looking a little ahead of it.</summary>
        public static Shot Side(float start, float end, float sign) =>
            Make(start, end, (leg, s) =>
            {
                var ship = leg.Base(s);
                var f = leg.Frame(s);
                var pos = ship.position + f.Right * 22f * sign + f.Up * 3f - f.Forward * 6f;
                return (pos, Quaternion.LookRotation(ship.position + f.Forward * 8f - pos, f.Up), 58f);
            });

        /// <summary>Ahead of the ship, looking back at it.</summary>
        public static Shot Front(float start, float end, float sign) =>
            Make(start, end, (leg, s) =>
            {
                var ship = leg.Base(s);
                var f = leg.Frame(s);
                var pos = ship.position + f.Forward * 26f - f.Up * 3f + f.Right * 7f * sign;
                return (pos, Quaternion.LookRotation(ship.position - pos, f.Up), 58f);
            });

        /// <summary>Circling the ship.</summary>
        public static Shot Orbit(float start, float end, float sign) =>
            Make(start, end, (leg, s) =>
            {
                var ship = leg.Base(s);
                var f = leg.Frame(s);
                float angle = (s - start) / Mathf.Max(end - start, 0.1f) * 160f * sign;
                var pos = ship.position + Quaternion.AngleAxis(angle, f.Up) * (-f.Forward * 28f) + f.Up * 6f;
                return (pos, Quaternion.LookRotation(ship.position - pos, f.Up), 58f);
            });

        /// <summary>A fixed camera just off the path, where the ship will be at `anchor`; it watches the ship come.</summary>
        public static Shot Flyby(float start, float end, float anchor, float sign) =>
            Make(start, end, (leg, s) =>
            {
                var spot = leg.Frame(anchor);
                var ship = leg.Base(s);
                var pos = spot.position + spot.Right * 20f * sign + spot.Up * 6f;
                return (pos, Quaternion.LookRotation(ship.position - pos, spot.Up), 50f);
            });
    }

    /// <summary>A planet with an asteroid belt: leave low orbit, climb into the belt, weave through it shooting rocks.</summary>
    public sealed class BeltLeg : Leg
    {
        readonly PlanetShape shape;
        readonly float ringRadius;
        readonly Func<float, Vector3> path;
        readonly float[] hits;
        readonly Vector3 sunDir;
        AsteroidBelt belt;

        public BeltLeg(int index, int seed, float duration, string quality) : base(LegKind.Belt, index, seed, duration, quality)
        {
            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 61));
            shape = PlanetShape.FromSeed(seed);
            ringRadius = rng.NextFloat(11000f, 12500f);
            sunDir = new Vector3(rng.NextFloat(-1f, 1f), rng.NextFloat(0.15f, 0.6f), rng.NextFloat(-1f, 1f)).normalized;

            Vector3 Ring(float theta, float r, float y) => new Vector3(Mathf.Cos(theta) * r, y, Mathf.Sin(theta) * r);
            float sign = rng.NextBool() ? 1f : -1f;
            float theta0 = rng.NextFloat(0f, Mathf.PI * 2f);
            float speed = rng.NextFloat(230f, 300f);
            var times = new List<float> { 0f, 6f, 12f, 16f };
            var points = new List<Vector3>
            {
                Ring(theta0, shape.radius + rng.NextFloat(700f, 1100f), rng.NextFloat(150f, 350f)),
                Ring(theta0 + 0.10f * sign, shape.radius + 1300f, rng.NextFloat(300f, 550f)),
                Ring(theta0 + 0.24f * sign, ringRadius - 1000f, rng.NextFloat(200f, 400f)),
                Ring(theta0 + 0.33f * sign, ringRadius - 200f, rng.NextFloat(60f, 160f)),
            };
            float theta = theta0 + 0.33f * sign;
            for (float t = 20f; t <= duration + 4.01f; t += 4f)
            {
                theta += speed * 4f / ringRadius * sign;
                times.Add(t);
                points.Add(Ring(theta, ringRadius + rng.NextFloat(-160f, 160f), rng.NextFloat(-90f, 90f)));
            }
            var spline = new Spline(times.ToArray(), points.ToArray());
            path = Motion.Smooth(spline.At, 0.5f);

            hits = Array.Empty<float>();

            PlanManeuvers(830, 3f, duration);
            float flySide = rng.NextBool() ? 1f : -1f;
            shots.Add(Shot.Flyby(0f, 7f, 9f, flySide));
            shots.Add(Shot.Chase(7f, 15f, 24f, 6f));
            RandomShots(ref rng, 15f, duration,
                (a, b) => Shot.Chase(a, b, 18f, 3.5f, 2.5f, 0.25f),
                (a, b) => Shot.Side(a, b, rng.NextBool() ? 1f : -1f),
                (a, b) => Shot.Chase(a, b, 24f, 7f),
                (a, b) => Shot.Orbit(a, b, rng.NextBool() ? 1f : -1f),
                (a, b) => Shot.Front(a, b, rng.NextBool() ? 1f : -1f));
        }

        public override Pose Base(float s) => Pose.Along(path, s, Vector3.up);
        public override Pose Frame(float s) => Pose.Along(path, s, Vector3.up, 0f);

        public override float Altitude(Vector3 p) => p.magnitude - shape.radius - Mathf.Max(0f, PlanetNoise.CoarseHeight(p.normalized, shape));

        protected override IEnumerator Build(Transform root)
        {
            var focus = new List<Vector3>();
            for (float t = 0f; t <= 16f; t += 0.1f) focus.Add(path(t));
            var terrain = Materials.Terrain(look);
            var ocean = Materials.Ocean(look);
            owned.Add(terrain);
            owned.Add(ocean);
            var planet = PlanetMesher.Build(root, shape, look.Palette, 4, quality == "high" ? 4 : 3, 1.6f, focus, terrain, ocean, owned);
            while (planet.MoveNext()) yield return null;
            Materials.Atmosphere(root, shape);
            owned.Add(Materials.Clouds(root, shape, look, Seed));
            yield return null;
            belt = new AsteroidBelt();
            var steps = belt.Build(root, look, Seed, quality, ringRadius, path, 10f, Duration + 1f, Ship, hits);
            while (steps.MoveNext()) yield return null;
            Fights(root, (15f, Duration - 1f));
        }

        public override void Update(float s)
        {
            belt?.Update(s);
            base.Update(s);
        }

        public override LegFx Fx(float s)
        {
            var fx = base.Fx(s);
            fx.thrust = s < 16f ? Mathf.Lerp(0.6f, 1.3f, s / 16f) : 1.4f;
            return fx;
        }

        public override void Enter(Light sun)
        {
            Materials.Air(shape, look);
            Materials.Sky(look, sunDir, Seed, sunDisc: true);
            SetLight(sun, sunDir, look.sun, 1.6f, look);
        }

        public override void Release()
        {
            belt?.Release();
            base.Release();
        }
    }

    /// <summary>A planet: arrive from orbit, dive through the air (re-entry), fly low over the ground, climb out.</summary>
    public sealed class PlanetLeg : Leg
    {
        readonly PlanetShape shape;
        readonly System.Threading.Tasks.Task<FlightPath> planning;
        FlightPath flight;
        Func<float, Vector3> path;

        public PlanetLeg(int index, int seed, float duration, string quality) : base(LegKind.Planet, index, seed, duration, quality)
        {
            shape = PlanetShape.FromSeed(seed);
            var planShape = shape;
            planning = System.Threading.Tasks.Task.Run(() => FlightPath.Create(planShape, seed, duration));
            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 62));
            float u(float f) => f * duration;
            float sign() => rng.NextBool() ? 1f : -1f;
            shots.Add(Shot.Chase(0f, u(0.2f), 30f, 8f, 0f, 0.45f));
            shots.Add(Shot.Front(u(0.2f), u(0.37f), sign()));
            if (rng.NextBool())
                shots.Add(Shot.Chase(u(0.37f), u(0.65f), 22f, 6f));
            else
            {
                shots.Add(Shot.Chase(u(0.37f), u(0.5f), 22f, 6f));
                shots.Add(Shot.Side(u(0.5f), u(0.65f), sign()));
            }
            float anchor = u(0.765f), flySide = sign();
            shots.Add(new Shot
            {
                start = u(0.65f), end = u(0.76f),
                eval = (leg, s) =>
                {
                    var p = (PlanetLeg)leg;
                    var spot = p.Frame(anchor);
                    var up = spot.position.normalized;
                    var ground = up * (p.shape.radius + Mathf.Max(0f, PlanetNoise.Height(up, p.shape)));
                    var pos = ground + up * 8f + spot.Right * 30f * flySide;
                    return (pos, Quaternion.LookRotation(p.Base(s).position - pos, up), 52f);
                },
            });
            shots.Add(Shot.Chase(u(0.76f), duration, 24f, 7f));
            PlanManeuvers(831, 1f, duration, (u(0.12f), u(0.4f)));
        }

        void Plan()
        {
            if (flight != null) return;
            flight = planning.Result;
            path = Motion.Smooth(flight.PositionAt, 0.25f);
        }

        public override Pose Base(float s)
        {
            Plan();
            return Pose.Along(path, s, path(s).normalized, 0.7f);
        }

        public override Pose Frame(float s)
        {
            Plan();
            return Pose.Along(path, s, path(s).normalized, 0f);
        }

        public override float Altitude(Vector3 p) => p.magnitude - shape.radius - Mathf.Max(0f, PlanetNoise.CoarseHeight(p.normalized, shape));

        protected override IEnumerator Build(Transform root)
        {
            while (flight == null && !planning.IsCompleted)
                yield return Wait;
            Plan();
            yield return null;
            var focus = new List<Vector3>();
            for (float t = 0f; t <= Duration; t += 0.1f) focus.Add(path(t));
            int depth = quality switch { "low" => 4, "high" => 6, _ => 5 };
            float detail = quality switch { "low" => 1.2f, "high" => 2.2f, _ => 1.6f };
            var terrain = Materials.Terrain(look);
            var ocean = Materials.Ocean(look);
            owned.Add(terrain);
            owned.Add(ocean);
            var planet = PlanetMesher.Build(root, shape, look.Palette, 4, depth, detail, focus, terrain, ocean, owned);
            while (planet.MoveNext()) yield return null;
            Materials.Atmosphere(root, shape);
            owned.Add(Materials.Clouds(root, shape, look, Seed));
            yield return null;
            Fights(root, (0.38f * Duration, 0.74f * Duration));
        }

        public override LegFx Fx(float s)
        {
            float u = s / Duration;
            var fx = base.Fx(s);
            fx.reentry = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.17f, 0.22f, u)) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.31f, 0.36f, u)));
            fx.dust = 1f - Mathf.InverseLerp(0.22f, 0.26f, u);
            fx.thrust = fx.reentry > 0.1f ? 0.5f : 1.1f;
            fx.shake = 0.25f * fx.reentry;
            return fx;
        }

        public override void Enter(Light sun)
        {
            Plan();
            Materials.Air(shape, look);
            Materials.Sky(look, flight.SunDirection, Seed, sunDisc: true);
            SetLight(sun, flight.SunDirection, look.sun, 1.6f, look);
        }
    }

    /// <summary>A black hole: come in from far out, skim low over the accretion disk, slingshot away.</summary>
    public sealed class HoleLeg : Leg
    {
        readonly float horizon;
        readonly Quaternion tilt;
        readonly Func<float, Vector3> path;
        readonly Vector3 up;
        readonly Vector3 sunDir;
        readonly TravelLook voidLook;

        public HoleLeg(int index, int seed, float duration, string quality) : base(LegKind.Hole, index, seed, duration, quality)
        {
            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 63));
            horizon = rng.NextFloat(1050f, 1400f);
            tilt = Quaternion.Euler(rng.NextFloat(-35f, 35f), rng.NextFloat(0f, 360f), rng.NextFloat(-35f, 35f));
            up = tilt * Vector3.up;
            sunDir = tilt * new Vector3(0.3f, -0.85f, 0.2f).normalized;

            voidLook = TravelLook.FromSeed(seed + 500);
            voidLook.nebulaA = Color.HSVToRGB(rng.NextFloat(0.7f, 0.85f), 0.7f, 0.75f);
            voidLook.nebulaB = Color.HSVToRGB(rng.NextFloat(0.02f, 0.12f), 0.8f, 1f);
            voidLook.space = new Color(0.02f, 0.01f, 0.04f);

            // In the hole's own frame (disk in y = 0), in units of the horizon radius.
            float H = horizon;
            float sign = rng.NextBool() ? 1f : -1f;
            float phi = rng.NextFloat(0f, Mathf.PI * 2f);
            float e0 = rng.NextFloat(0.06f, 0.14f), e1 = rng.NextFloat(0.05f, 0.15f);
            float rp = rng.NextFloat(4.5f, 7f) * H, hp = rng.NextFloat(0.12f, 0.3f) * H;
            Vector3 At(float r, float azimuth, float height) =>
                tilt * new Vector3(Mathf.Cos(phi + azimuth * sign) * r, height, Mathf.Sin(phi + azimuth * sign) * r);
            var points = new[]
            {
                At(26f * H, 0f, e0 * 26f * H), At(18f * H, 0.12f, e0 * 16f * H), At(10f * H, 0.4f, 0.8f * H),
                At(rp, 1.15f, hp), At(10f * H, 1.9f, 1.2f * H), At(18f * H, 2.25f, e1 * 18f * H), At(26f * H, 2.45f, e1 * 26f * H),
            };
            var fractions = new[] { 0f, 0.22f, 0.4f, 0.52f, 0.64f, 0.8f, 1f };
            var times = new float[fractions.Length];
            for (int i = 0; i < times.Length; i++) times[i] = fractions[i] * duration;
            var spline = new Spline(times, points);
            path = Motion.Smooth(spline.At, 0.6f);

            float est = 0.3f * duration, chase = 0.62f * duration;
            shots.Add(new Shot
            {
                start = 0f, end = est,
                eval = (leg, s) =>
                {
                    var ship = leg.Base(s);
                    var toHole = (-ship.position).normalized;
                    var right = Vector3.Cross(up, toHole).normalized;
                    var pos = ship.position - toHole * 55f + up * 14f + right * 10f;
                    return (pos, Quaternion.LookRotation(Vector3.Lerp(ship.position, Vector3.zero, 0.04f) - pos, up), 52f);
                },
            });
            shots.Add(Shot.Chase(est, chase, 26f, 7f, 0f, 0.4f));
            shots.Add(rng.NextBool() ? Shot.Orbit(chase, duration, rng.NextBool() ? 1f : -1f) : Shot.Chase(chase, duration, 34f, 10f, 6f, 0.5f));
            PlanManeuvers(832, 2f, duration);
        }

        public override Pose Base(float s) => Pose.Along(path, s, up, 0.8f);
        public override Pose Frame(float s) => Pose.Along(path, s, up, 0f);

        protected override IEnumerator Build(Transform root)
        {
            var hole = new BlackHole(root, horizon, quality, (uint)(Seed * 7 + 501));
            hole.Root.localRotation = tilt;
            yield return null;
            Fights(root, (0.06f * Duration, 0.5f * Duration));
        }

        public override LegFx Fx(float s)
        {
            var fx = base.Fx(s);
            fx.thrust = 1.3f;
            return fx;
        }

        public override void Enter(Light sun)
        {
            Materials.NoAir();
            Materials.Sky(voidLook, sunDir, Seed + 500, sunDisc: false);
            SetLight(sun, sunDir, new Color(1f, 0.62f, 0.38f), 1.5f, voidLook);
        }
    }
}
