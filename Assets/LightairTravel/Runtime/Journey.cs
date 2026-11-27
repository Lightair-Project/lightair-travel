using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace LightairTravel
{
    /// <summary>
    /// An endless journey from one seed: a chain of legs (planet low-flights, asteroid-belt
    /// runs, black-hole slingshots), each with its own random size, path, length and camera
    /// shots, joined by light-speed jumps. Leg i follows from the seed and i alone, so any
    /// moment of the journey is the same on every run. Each place is built around the origin;
    /// the next is built in the background during the current one and switched in, hidden by
    /// the jump's tunnel; the one behind is then thrown away.
    /// </summary>
    public sealed class Journey
    {
        sealed class Plan
        {
            public LegKind kind;
            public int seed;
            public double start;      // when the leg's own part begins (after the jump into it)
            public float duration;
            public Leg leg;
        }

        readonly int seed;
        readonly string quality;
        readonly Transform root;
        readonly List<Plan> plans = new List<Plan>();
        readonly Ship ship;
        readonly Ship[] wingmen;
        readonly Warp warp;
        readonly Dust dust;
        readonly Camera cam;
        readonly Light sun;
        readonly ColorAdjustments grade;
        readonly ChromaticAberration aberration;
        readonly LensDistortion lens;
        int current;        // the leg whose part (or the jump after it) we're in
        int active = -1;    // the leg whose place is in the scene
        float lastJump = -1f; // seconds into the jump last frame (-1: not jumping)
        float lastLegTime = float.NegativeInfinity;
        int lastLeg = -1;
        static readonly int TravelTimeId = Shader.PropertyToID("_TravelTime");

        public Vector3 ShipPosition => ship.Root.position;

        /// <summary>What the cockpit display shows, filled each frame.</summary>
        public HudState Hud;
        readonly List<Vector3> targets = new List<Vector3>();

        public Journey(Transform root, TravelArgs args, Camera cam, Light sun, VolumeProfile profile)
        {
            this.root = root;
            this.cam = cam;
            this.sun = sun;
            seed = args.Seed;
            quality = args.Quality;
            profile.TryGet(out grade);
            profile.TryGet(out aberration);
            profile.TryGet(out lens);

            ship = new Ship(root, TravelLook.FromSeed(seed));
            new Arsenal(root, ship.Root, TravelLook.FromSeed(seed));
            wingmen = new[]
            {
                new Ship(root, TravelLook.FromSeed(seed), new Color(0.2f, 0.75f, 0.8f), "Wingman left"),
                new Ship(root, TravelLook.FromSeed(seed), new Color(1f, 0.7f, 0.25f), "Wingman right"),
            };
            warp = new Warp(cam.transform, ship.Root);
            dust = new Dust(cam.transform, ship.Root);
            LegAt(0).Finish();

        }

        Plan PlanAt(int i)
        {
            while (plans.Count <= i)
            {
                int n = plans.Count;
                var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 9000 + n));
                LegKind kind;
                if (n == 0) kind = LegKind.Belt;
                else
                {
                    var previous = plans[n - 1].kind;
                    do
                    {
                        float r = rng.NextFloat();
                        kind = r < 0.4f ? LegKind.Planet : r < 0.72f ? LegKind.Belt : LegKind.Hole;
                    } while (kind == previous);
                }
                var plan = new Plan { kind = kind, seed = (int)PlanetShape.Hash(seed, 7000 + n) & 0x3fffffff };
                plan.leg = Leg.Create(kind, n, plan.seed, quality, root);
                plan.duration = plan.leg.Duration;
                plan.start = n == 0 ? 0.0 : plans[n - 1].start + plans[n - 1].duration + Warp.Length;
                plans.Add(plan);
            }
            return plans[i];
        }

        Leg LegAt(int i) => PlanAt(i).leg;

        /// <summary>When the first leg of this kind begins (its own part, after the jump into it).</summary>
        public double StartOf(LegKind kind)
        {
            for (int i = 0; i < 64; i++)
                if (PlanAt(i).kind == kind) return PlanAt(i).start;
            return 0.0;
        }

        /// <summary>Puts everything where it belongs at `time` seconds into the journey.</summary>
        public void Apply(double time)
        {
            if (time < PlanAt(current).start) current = 0;
            while (time >= PlanAt(current + 1).start) current++;

            var leg = LegAt(current);
            var next = LegAt(current + 1);
            float s = (float)(time - PlanAt(current).start);
            bool jumping = s >= leg.Duration;
            float w = s - leg.Duration;   // seconds into the jump after this leg
            int place = jumping && w >= Warp.SwitchAt ? current + 1 : current;
            if (place != active)
                Activate(place);

            Graveyard.Step(40);

            // Build the next place a little each frame.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            LegAt(place + 1).Step(4f);
            if (watch.ElapsedMilliseconds > 12)
                Debug.Log($"Lightair Travel: building leg {place + 1} took {watch.ElapsedMilliseconds} ms this frame");

            Pose shipPose;
            Vector3 camPos;
            Quaternion camRot;
            float fov, shake = 0f, exposure = 0f, fringe = 0.12f, distortion = 0f, stretch = 1f, thrust, dustAmount, reentry = 0f;
            Pose gate = default;
            float clock;

            Arsenal.Instance.BeginFrame();
            if (!jumping)
            {
                shipPose = leg.Ship(s);
                leg.Camera(s, out camPos, out camRot, out fov);
                Arsenal.Instance.CameraPosition = camPos;
                leg.Update(s);
                var fx = leg.Fx(s);
                thrust = fx.thrust + leg.Surge(s) * 1.6f;
                dustAmount = fx.dust;
                reentry = fx.reentry;
                exposure = fx.exposure;
                shake = fx.shake;
                clock = s;
            }
            else
            {
                Jump(w, leg.Ship(leg.Duration), leg.Speed(leg.Duration), next.Ship(0f), next.Speed(0f),
                    out shipPose, out gate, out camPos, out camRot, out fov, out thrust, out shake,
                    out exposure, out fringe, out distortion, out stretch);
                dustAmount = 0.3f;
                clock = w < Warp.SwitchAt ? s : w - Warp.Length;

                Arsenal.Instance.Shield(0f, Vector3.zero);
            }
            Shader.SetGlobalFloat(TravelTimeId, clock);

            // Sound.
            var audio = AudioDirector.Instance;
            if (audio != null)
            {
                float jw = jumping ? w : -1f;
                if (jumping && lastJump < 0f) audio.Play(Sfx.WarpCharge);
                if (jumping && lastJump < Warp.JumpAt && w >= Warp.JumpAt) audio.Play(Sfx.WarpJump);
                if (jumping && lastJump < Warp.ExitAt && w >= Warp.ExitAt) audio.Play(Sfx.WarpExit);
                lastJump = jw;
                bool inTunnel = jumping && w > Warp.JumpAt && w < Warp.ExitAt + 0.2f;
                audio.SetLoop(LoopSound.Tunnel, inTunnel ? 1f : 0f, 0.9f + 0.2f * Mathf.Clamp01((w - Warp.JumpAt) / 3f));
                audio.SetLoop(LoopSound.Engine, 0.45f + 0.2f * thrust, 0.75f + 0.12f * thrust);
                audio.SetLoop(LoopSound.Reentry, reentry);
                audio.SetLoop(LoopSound.Wind, !jumping && leg.Kind == LegKind.Planet ? 1f - dustAmount : 0f);
                if (jumping) audio.SetLoop(LoopSound.Beam, 0f);
            }

            ship.SetPose(shipPose);
            ship.SetStretch(stretch);
            ship.SetThrust(thrust);

            targets.Clear();
            if (!jumping) leg.Fight?.Targets(s, targets);
            var shown = jumping && w >= Warp.SwitchAt ? next : leg;
            Hud = new HudState
            {
                ship = shipPose,
                speed = jumping ? Mathf.Lerp(leg.Speed(leg.Duration), 299792f, Mathf.Clamp01((w - Warp.JumpAt) * 2f) * Mathf.Clamp01((Warp.ExitAt - w) * 2f)) : leg.Speed(s),
                altitude = jumping ? -1f : leg.Altitude(shipPose.position),
                shield = jumping ? 0f : leg.Fight?.ShieldGlow ?? 0f,
                legIndex = shown.Index,
                kind = shown.Kind,
                place = global::LightairTravel.Hud.PlaceName(shown.Seed, shown.Kind),
                legTime = jumping ? (w >= Warp.SwitchAt ? w - Warp.Length : s) : s,
                jump = jumping ? w : -1f,
                weapon = jumping ? null : leg.Fight?.WeaponName(s),
                targets = targets,
            };

            // Wingmen: their own flying during a leg; in formation through the jumps.
            float wingClock = jumping ? (w < Warp.SwitchAt ? leg.Duration + w : w - Warp.Length) : s;
            for (int i = 0; i < wingmen.Length; i++)
            {
                Pose pose;
                if (!jumping) pose = leg.Wingman(i, s);
                else
                {
                    var slot = (Leg.WingSlots[i] + Leg.WingDrift(i, wingClock)) * Mathf.Lerp(1f, 1.4f, Mathf.Clamp01(stretch - 1f));
                    pose = new Pose { position = shipPose.position + shipPose.rotation * slot, rotation = shipPose.rotation };
                }
                wingmen[i].SetPose(pose);
                if (!jumping) audio?.Track(1 + i, pose.position, Time.unscaledDeltaTime);
                wingmen[i].SetStretch(stretch);
                wingmen[i].SetThrust(thrust);
            }

            // The ship's manoeuvres: thruster puffs and sounds as each begins.
            if (!jumping)
            {
                if (lastLeg != current || s < lastLegTime) lastLegTime = s;
                foreach (var m in leg.Started(lastLegTime, s))
                {
                    if (m.move == Leg.Move.Boost) audio?.Play(Sfx.Boost);
                    else
                    {
                        audio?.Play(Sfx.Thruster, shipPose.position, 1f, m.move == Leg.Move.Roll ? 1f : 1.2f);
                        ship.Puff(m.sign);
                    }
                }
                lastLegTime = s;
                lastLeg = current;
            }
            warp.Apply(jumping ? w : -1f, shipPose, gate);
            dust.Set(dustAmount, reentry);

            // Shake: slow, smooth noise (no jitter), only for big moments.
            if (shake > 0f)
            {
                float tt = (float)(time % 1000.0);
                float nx = Mathf.PerlinNoise(tt * 4f, 0.3f) - 0.5f;
                float ny = Mathf.PerlinNoise(0.7f, tt * 4.6f) - 0.5f;
                camPos += camRot * new Vector3(nx, ny, 0f) * shake * 1.2f;
                camRot *= Quaternion.Euler(ny * shake * 1.5f, nx * shake * 1.5f, 0f);
            }
            cam.transform.SetPositionAndRotation(camPos, camRot);
            cam.fieldOfView = fov;

            if (grade != null) grade.postExposure.Override(exposure);
            if (aberration != null) aberration.intensity.Override(fringe);
            if (lens != null) lens.intensity.Override(distortion);
        }

        void Activate(int place)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var leg = LegAt(place);
            bool ready = leg.Built;
            leg.Finish();   // normally already built in the background
            long finish = watch.ElapsedMilliseconds;

            // Throw away places behind us.
            for (int i = 0; i < place; i++)
            {
                if (!plans[i].leg.Released)
                    plans[i].leg.Release();
            }
            // Show this leg's layer, hide the other leg layer.
            int hidden = 1 << (leg.Layer == 8 ? 9 : 8);
            cam.cullingMask = ~hidden;
            sun.cullingMask = ~hidden;
            leg.Enter(sun);
            ship.ClearHistory();
            foreach (var w in wingmen) w.ClearHistory();
            dust.Clear();
            Arsenal.Instance.Clear();
            active = place;
            AudioDirector.Instance?.SetBed(leg.Kind);
            AudioDirector.Instance?.Play(Sfx.Banner);
            Debug.Log($"Lightair Travel: leg {place}: {leg.Kind}, {leg.Duration:0.0} s (switch {watch.ElapsedMilliseconds} ms, finishing {finish} ms, was ready: {ready})");
        }

        public static float Pulse(float t, float at, float decay)
        {
            if (t < at - 0.06f) return 0f;
            if (t < at) return (t - (at - 0.06f)) / 0.06f;
            return Mathf.Exp(-(t - at) / decay);
        }

        /// <summary>
        /// The light-speed jump, `s` seconds in. Build-up: the ship cruises on, a portal opens
        /// ahead, the camera swings behind and pushes in while the view narrows. Jump: the view
        /// snaps wide, a flash and shockwave, the ship stretches and accelerates away into the
        /// tunnel. Exit: a second flash, the view settles, the ship arrives at the next place.
        /// </summary>
        static void Jump(float s, Pose from, float fromSpeed, Pose to, float toSpeed,
            out Pose pose, out Pose gate, out Vector3 camPos, out Quaternion camRot, out float fov,
            out float thrust, out float shake, out float exposure, out float fringe, out float distortion, out float stretch)
        {
            const float hyper = 900f;
            float J = Warp.JumpAt, X = Warp.ExitAt, L = Warp.Length;

            float Out(float x) => fromSpeed * x + (x > J ? hyper * (x - J) * (x - J) : 0f);
            float In(float x)
            {
                float r = L - x;
                float before = (L - X);
                return toSpeed * r + (r > before ? hyper * (r - before) * (r - before) : 0f);
            }

            // Inside the tunnel the ship turns smoothly from the old heading to the new one, so
            // the switch of place in the middle doesn't show.
            float turn = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(J + 0.4f, X - 0.4f, s));
            var heading = Quaternion.Slerp(from.rotation, to.rotation, turn);
            gate = new Pose { position = from.position + from.Forward * Out(J), rotation = from.rotation };
            if (s < Warp.SwitchAt)
                pose = new Pose { position = from.position + from.Forward * Out(s), rotation = heading };
            else
                pose = new Pose { position = to.position - to.Forward * In(s), rotation = heading };

            // Camera.
            if (s < 1.6f)
            {
                // Three-quarter view from behind: the ship, and the portal forming ahead of it.
                float drift = s / 1.6f;
                camPos = pose.position - pose.Forward * 16f + pose.Right * (13f - 3f * drift) + pose.Up * 3.5f;
                camRot = Quaternion.LookRotation(pose.position + pose.Forward * 70f - camPos, pose.Up);
                fov = 52f;
            }
            else if (s < J)
            {
                // Push in from behind, the view narrowing: tension.
                float k = Mathf.SmoothStep(0f, 1f, (s - 1.6f) / (J - 1.6f));
                camPos = pose.position - pose.Forward * Mathf.Lerp(26f, 13f, k) + pose.Up * 3f;
                camRot = Quaternion.LookRotation(pose.position + pose.Forward * 20f - camPos, pose.Up);
                fov = Mathf.Lerp(50f, 36f, k);
            }
            else
            {
                // In the tunnel the camera falls back as the ship surges, then rides behind it,
                // rolling slowly with the vortex.
                float since = s - J;
                float lag = 14f * Mathf.Exp(-since / 0.35f);
                float roll = s < X ? since * 22f : (X - J) * 22f * Mathf.Exp(-(s - X) / 0.4f);
                var rolled = pose.rotation * Quaternion.AngleAxis(roll, Vector3.forward);
                camPos = pose.position - pose.Forward * (17f + lag) + (rolled * Vector3.up) * 3f;
                camRot = Quaternion.LookRotation(pose.position + pose.Forward * 20f - camPos, rolled * Vector3.up);
                float wide = s < X ? 1f - Mathf.Exp(-since / 0.08f) : Mathf.Exp(-(s - X) / 0.25f);
                fov = Mathf.Lerp(58f, 104f, wide) + (s < X ? 4f * Mathf.Sin(since * 5f) : 0f);
                if (s > X) fov -= 6f * Mathf.Sin(Mathf.Clamp01((s - X) / 0.6f) * Mathf.PI) * Mathf.Exp(-(s - X));
            }

            float build = Mathf.Clamp01(s / J);
            thrust = s < J ? Mathf.Lerp(1.2f, 3.5f, build * build) : s < X ? 3f : Mathf.Lerp(3f, 1.2f, Mathf.Clamp01((s - X) / 1.2f));

            shake = s < J ? 0.5f * build * build : 0f;
            shake += 1.4f * Pulse(s, J, 0.45f) + (s > J && s < X ? 0.25f : 0f) + 0.9f * Pulse(s, X, 0.4f);

            // A dip just before the jump, then the flash; another flash on the way out.
            exposure = -0.7f * Mathf.Clamp01((s - (J - 0.45f)) / 0.45f) * (s < J ? 1f : 0f);
            exposure += 3.4f * Pulse(s, J, 0.4f) + 2.6f * Pulse(s, X, 0.5f);

            float tunnel = s > J && s < X + 0.3f ? 1f : 0f;
            fringe = Mathf.Max(0.12f, s < J ? 0.6f * build * build : 0f, tunnel, Mathf.Exp(-Mathf.Max(0f, s - X) / 0.5f) * (s > X ? 1f : 0f));
            distortion = s < J ? 0.18f * build * build : s < X ? -0.38f - 0.35f * Pulse(s, J, 0.3f) : -0.38f * Mathf.Exp(-(s - X) / 0.3f);

            stretch = 1f + 1.7f * Mathf.Exp(-Mathf.Pow((s - J - 0.1f) / 0.15f, 2f)) + 0.9f * Mathf.Exp(-Mathf.Pow((s - X) / 0.12f, 2f));
            if (s > J && s < X) stretch += 0.35f;
        }

    }

    /// <summary>
    /// Destroys what left-behind legs made, a little each frame: destroying a whole planet's
    /// thousands of chunks at once would stall a frame.
    /// </summary>
    public static class Graveyard
    {
        static readonly Queue<Object> queue = new Queue<Object>();

        public static void Bury(Object o)
        {
            if (o != null) queue.Enqueue(o);
        }

        public static void Step(int count)
        {
            for (int i = 0; i < count && queue.Count > 0; i++)
            {
                var o = queue.Dequeue();
                if (o != null) Object.Destroy(o);
            }
        }
    }

    /// <summary>Materials and globals for planets and the sky.</summary>
    public static class Materials
    {
        static readonly int SunDirId = Shader.PropertyToID("_TravelSunDir");
        static readonly int PlanetId = Shader.PropertyToID("_TravelPlanet");

        public static Material Terrain(TravelLook look)
        {
            var m = new Material(Kit.Load("TravelTerrain")) { name = "Terrain" };
            m.SetColor("_ShadowTint", look.shadowTint);
            m.SetColor("_AmbientColor", look.ambient);
            m.SetColor("_RimColor", look.rim);
            m.SetFloat("_PlanetLit", 1f);
            return m;
        }

        public static Material Ocean(TravelLook look)
        {
            var m = new Material(Kit.Load("TravelOcean")) { name = "Ocean" };
            m.SetColor("_Shallow", look.oceanShallow);
            m.SetColor("_Deep", look.oceanDeep);
            m.SetColor("_Foam", look.foam);
            m.SetColor("_ShadowTint", look.shadowTint);
            m.SetColor("_SkyColor", look.airDay);
            return m;
        }

        public static void Atmosphere(Transform parent, PlanetShape shape)
        {
            var m = new Material(Kit.Load("TravelAtmosphere")) { name = "Atmosphere" };
            var go = Kit.Make("Atmosphere");
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = PlanetMesher.Sphere(shape.airRadius * 1.08f, 24);
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = m;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        /// <summary>A cloud layer 600 above sea level, its look from the seed.</summary>
        public static Material Clouds(Transform parent, PlanetShape shape, TravelLook look, int seed)
        {
            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 70));
            var m = new Material(Kit.Load("TravelClouds")) { name = "Clouds" };
            m.SetFloat("_Coverage", rng.NextFloat(0.5f, 0.58f));
            m.SetFloat("_Scale", rng.NextFloat(4f, 7f));
            m.SetFloat("_Seed", rng.NextFloat(0f, 100f));
            m.SetColor("_Shade", Color.Lerp(look.shadowTint, Color.white, 0.35f));
            m.SetColor("_Sunset", look.airSunset);
            var go = Kit.Make("Clouds");
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = PlanetMesher.Sphere(shape.radius + 600f, 48);
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = m;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return m;
        }

        /// <summary>The air of the planet in use (colours and thickness), for every shader.</summary>
        public static void Air(PlanetShape shape, TravelLook look)
        {
            // Thin enough that the ground shows clearly from orbit, glowing brightly enough to
            // make a sky from below.
            Shader.SetGlobalVector(PlanetId, new Vector4(shape.radius, shape.airRadius, 1.9f, 0f));
            Shader.SetGlobalVector("_TravelAirDay", (Vector4)look.airDay.linear);
            Shader.SetGlobalVector("_TravelAirSunset", (Vector4)look.airSunset.linear);
            Shader.SetGlobalVector("_TravelAirNight", (Vector4)look.airNight.linear);
            float thickness = shape.airRadius - shape.radius;
            Shader.SetGlobalVector("_TravelAirParams", new Vector4(0.65f / thickness, 4.5f, 0.5f, 2.5f));
        }

        public static void NoAir() => Shader.SetGlobalVector(PlanetId, Vector4.zero);

        public static void Sky(TravelLook look, Vector3 sunDir, int seed, bool sunDisc)
        {
            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 5));
            Vector3 band = rng.NextFloat3Direction();
            Shader.SetGlobalVector(SunDirId, sunDir);
            Shader.SetGlobalVector("_TravelSpace", (Vector4)look.space.linear);
            Shader.SetGlobalVector("_TravelNebulaA", (Vector4)look.nebulaA.linear);
            Shader.SetGlobalVector("_TravelNebulaB", (Vector4)look.nebulaB.linear);
            Shader.SetGlobalVector("_TravelSunColor", sunDisc ? (Vector4)look.sun.linear : Vector4.zero);
            Shader.SetGlobalVector("_TravelBandNormal", new Vector4(band.x, band.y, band.z, rng.NextFloat(0f, 100f)));
        }
    }
}
