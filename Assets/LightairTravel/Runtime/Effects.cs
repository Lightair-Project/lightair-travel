using UnityEngine;

namespace LightairTravel
{
    /// <summary>
    /// The light-speed jump's effects, driven by the time into the jump:
    /// - build-up: a portal ring forms ahead, energy spirals into the ship's nose, stars begin to stretch;
    /// - jump: a shockwave and sparks burst from the portal as the ship goes through;
    /// - tunnel: two layers of twisting light, rings rushing past, star streaks at full speed;
    /// - exit: a second shockwave around the ship as it drops out.
    /// </summary>
    public sealed class Warp
    {
        public const float Length = 8f;
        public const float JumpAt = 2.4f;
        public const float ExitAt = 6.4f;
        public const float SwitchAt = 4.4f;   // the place changes here, hidden by the tunnel

        readonly Transform inner, outer;
        readonly Material innerMat, outerMat;
        readonly ParticleSystem streaks;
        readonly ParticleSystem charge;
        readonly Transform portal;
        readonly Material portalMat;
        readonly ParticleSystem portalSparks;
        readonly ParticleSystem[] jumpBurst;
        readonly ParticleSystem[] exitBurst;
        float last = -1f;

        public Warp(Transform cameraTransform, Transform shipRoot)
        {
            inner = Tunnel("Warp tunnel", 26f, 1800f, 64f, 2.2f, 3.2f, 0f, out innerMat);
            outer = Tunnel("Warp tunnel (outer)", 75f, 2600f, 40f, -1.4f, 1.6f, 9f, out outerMat);
            outerMat.SetFloat("_Rings", 0.35f);

            streaks = Kit.System("Warp streaks", cameraTransform, Kit.Particle(Kit.Shape.Dot, true, 2.2f), 301,
                ParticleSystemSimulationSpace.Local);
            streaks.transform.localPosition = new Vector3(0f, 0f, 300f);
            var main = streaks.main;
            main.loop = true;
            main.startLifetime = 0.6f;
            main.startSpeed = -900f;
            main.startSize = new ParticleSystem.MinMaxCurve(0.4f, 1.2f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.6f, 0.85f, 1f), new Color(1f, 0.6f, 1f));
            var shape = streaks.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(220f, 150f, 40f);
            var r = streaks.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = 0.04f;
            r.lengthScale = 1f;
            streaks.Play();

            // Energy spiralling into the nose.
            charge = Kit.System("Warp charge", shipRoot, Kit.Particle(Kit.Shape.Dot, true, 3f), 302,
                ParticleSystemSimulationSpace.Local);
            charge.transform.localPosition = new Vector3(0f, 0f, 7f);
            var cmain = charge.main;
            cmain.loop = true;
            cmain.startLifetime = 0.8f;
            cmain.startSpeed = 0f;
            cmain.startSize = new ParticleSystem.MinMaxCurve(0.25f, 0.7f);
            cmain.startColor = new ParticleSystem.MinMaxGradient(new Color(0.5f, 0.9f, 1f), new Color(1f, 0.55f, 1f));
            var cshape = charge.shape;
            cshape.shapeType = ParticleSystemShapeType.Sphere;
            cshape.radius = 16f;
            cshape.radiusThickness = 0.1f;
            var cvel = charge.velocityOverLifetime;
            cvel.enabled = true;
            cvel.space = ParticleSystemSimulationSpace.Local;
            cvel.orbitalZ = new ParticleSystem.MinMaxCurve(4f, 6f);
            cvel.radial = new ParticleSystem.MinMaxCurve(-22f, -16f);
            var col = charge.colorOverLifetime;
            col.enabled = true;
            col.color = Kit.Fade(new Color(0.7f, 0.95f, 1f), Color.white, 0.2f, 0.85f);
            var cr = charge.GetComponent<ParticleSystemRenderer>();
            cr.renderMode = ParticleSystemRenderMode.Stretch;
            cr.velocityScale = 0.08f;
            charge.Play();

            // The portal: a glowing ring with sparks running round it.
            var portalGo = new GameObject("Warp portal");
            portalGo.AddComponent<MeshFilter>().sharedMesh = Kit.Torus(0.035f, 96, 10);
            portalMat = Kit.Glow(new Color(0.55f, 0.9f, 1f), 6f, fresnel: 2f, pulse: 0.15f);
            var pmr = portalGo.AddComponent<MeshRenderer>();
            pmr.sharedMaterial = portalMat;
            pmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            portal = portalGo.transform;

            portalSparks = Kit.System("Portal sparks", portal, Kit.Particle(Kit.Shape.Spark, true, 3f), 303,
                ParticleSystemSimulationSpace.Local);
            var pm = portalSparks.main;
            pm.loop = true;
            pm.startLifetime = new ParticleSystem.MinMaxCurve(0.3f, 0.7f);
            pm.startSpeed = 0f;
            pm.startSize = new ParticleSystem.MinMaxCurve(0.03f, 0.08f);
            pm.startColor = new ParticleSystem.MinMaxGradient(new Color(0.6f, 0.95f, 1f), new Color(1f, 0.5f, 1f));
            var ps = portalSparks.shape;
            ps.shapeType = ParticleSystemShapeType.Circle;
            ps.radius = 1f;
            ps.radiusThickness = 0f;
            var pv = portalSparks.velocityOverLifetime;
            pv.enabled = true;
            pv.space = ParticleSystemSimulationSpace.Local;
            pv.orbitalZ = new ParticleSystem.MinMaxCurve(2.5f, 4f);
            pv.radial = new ParticleSystem.MinMaxCurve(-0.05f, 0.25f);
            var psr = portalSparks.GetComponent<ParticleSystemRenderer>();
            psr.renderMode = ParticleSystemRenderMode.Stretch;
            psr.velocityScale = 0.15f;
            portalSparks.Play();
            portalGo.SetActive(false);

            jumpBurst = Burst("Jump burst", 304, new Color(0.7f, 0.95f, 1f), new Color(1f, 0.5f, 1f));
            exitBurst = Burst("Exit burst", 306, new Color(1f, 0.85f, 1f), new Color(0.5f, 0.8f, 1f));
            Apply(-1f, default, default);
        }

        static Transform Tunnel(string name, float radius, float length, float lanes, float twist, float speed, float seed, out Material mat)
        {
            var go = new GameObject(name);
            go.AddComponent<MeshFilter>().sharedMesh = Kit.Tube(radius, length, 64, 12);
            var mr = go.AddComponent<MeshRenderer>();
            mat = new Material(Kit.Load("TravelWarp")) { name = name };
            mat.SetFloat("_Lanes", lanes);
            mat.SetFloat("_Twist", twist);
            mat.SetFloat("_Speed", speed);
            mat.SetFloat("_Seed", seed);
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            go.SetActive(false);
            return go.transform;
        }

        // A shockwave ring, a ring of sparks flung outwards, and a flash.
        static ParticleSystem[] Burst(string name, uint seed, Color a, Color b)
        {
            var root = new GameObject(name).transform;

            var ring = Kit.System("Ring", root, Kit.Particle(Kit.Shape.Ring, true, 3f), seed);
            var rm = ring.main;
            rm.duration = 0.1f;
            rm.startLifetime = 0.9f;
            rm.startSpeed = 0f;
            rm.startSize = 260f;
            ring.emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 2) });
            var rs = ring.sizeOverLifetime;
            rs.enabled = true;
            rs.size = new ParticleSystem.MinMaxCurve(1f, Kit.Curve(0f, 0.02f, 0.4f, 0.7f, 1f, 1f));
            var rc = ring.colorOverLifetime;
            rc.enabled = true;
            rc.color = Kit.Fade(a, b, 0f, 0.25f);
            ring.GetComponent<ParticleSystemRenderer>().alignment = ParticleSystemRenderSpace.Local;

            var sparks = Kit.System("Sparks", root, Kit.Particle(Kit.Shape.Spark, true, 3.5f), seed + 1);
            var sm = sparks.main;
            sm.duration = 0.1f;
            sm.startLifetime = new ParticleSystem.MinMaxCurve(0.5f, 1.2f);
            sm.startSpeed = new ParticleSystem.MinMaxCurve(120f, 320f);
            sm.startSize = new ParticleSystem.MinMaxCurve(0.3f, 0.8f);
            sm.startColor = new ParticleSystem.MinMaxGradient(a, b);
            sparks.emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 400) });
            var ss = sparks.shape;
            ss.enabled = true;
            ss.shapeType = ParticleSystemShapeType.Circle;
            ss.radius = 8f;
            var sl = sparks.limitVelocityOverLifetime;
            sl.enabled = true;
            sl.drag = 2.5f;
            sl.multiplyDragByParticleSize = false;
            var sc = sparks.colorOverLifetime;
            sc.enabled = true;
            sc.color = Kit.Fade(Color.white, b, 0f, 0.4f);
            var sr = sparks.GetComponent<ParticleSystemRenderer>();
            sr.renderMode = ParticleSystemRenderMode.Stretch;
            sr.velocityScale = 0.05f;
            sr.lengthScale = 2f;

            var flash = Kit.System("Flash", root, Kit.Particle(Kit.Shape.Dot, true, 4f), seed + 2);
            var fm = flash.main;
            fm.duration = 0.1f;
            fm.startLifetime = 0.35f;
            fm.startSpeed = 0f;
            fm.startSize = 160f;
            flash.emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 1) });
            var fc = flash.colorOverLifetime;
            fc.enabled = true;
            fc.color = Kit.Fade(Color.white, a, 0f, 0.1f);
            var fs = flash.sizeOverLifetime;
            fs.enabled = true;
            fs.size = new ParticleSystem.MinMaxCurve(1f, Kit.Curve(0f, 0.3f, 0.2f, 1f, 1f, 1.3f));

            return new[] { ring, sparks, flash };
        }

        static void Fire(ParticleSystem[] burst, Vector3 position, Quaternion rotation)
        {
            burst[0].transform.parent.SetPositionAndRotation(position, rotation);
            foreach (var p in burst)
            {
                p.Clear();
                p.Play();
            }
        }

        static void Stop(ParticleSystem[] burst)
        {
            foreach (var p in burst) p.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        /// <summary>
        /// `s`: seconds into the jump (negative when not jumping). `ship`: the ship now.
        /// `gate`: where the ship crosses into light speed (the portal).
        /// </summary>
        public void Apply(float s, Pose ship, Pose gate)
        {
            bool jumping = s >= 0f && s <= Length;
            float tunnel = jumping ? Mathf.Clamp01((s - JumpAt) / 0.25f) * Mathf.Clamp01((ExitAt + 0.05f - s) / 0.3f) : 0f;
            float build = jumping ? Mathf.Clamp01(s / JumpAt) : 0f;

            bool on = tunnel > 0.001f;
            if (inner.gameObject.activeSelf != on)
            {
                inner.gameObject.SetActive(on);
                outer.gameObject.SetActive(on);
            }
            if (on)
            {
                // The tunnel turns about the ship as it flies.
                var spin = Quaternion.AngleAxis((s - JumpAt) * 35f, Vector3.forward);
                inner.SetPositionAndRotation(ship.position, ship.rotation * spin);
                outer.SetPositionAndRotation(ship.position, ship.rotation * Quaternion.Inverse(spin));
                float throb = 1f + 0.15f * Mathf.Sin(s * 9f);
                innerMat.SetFloat("_Intensity", tunnel * throb);
                innerMat.SetFloat("_WarpTime", s);
                outerMat.SetFloat("_WarpTime", s);
                outerMat.SetFloat("_Intensity", tunnel * 0.7f);
            }

            // Stars stretch slowly during the build-up, then rush past in the tunnel.
            float starAmount = jumping ? Mathf.Max(tunnel, build > 0.5f && s < JumpAt ? (build - 0.5f) * 0.8f : 0f) : 0f;
            if (jumping && s > ExitAt) starAmount = Mathf.Max(starAmount, Mathf.Clamp01(1f - (s - ExitAt) / 1.2f) * 0.6f);
            var e = streaks.emission;
            e.rateOverTime = 2600f * starAmount;
            var main = streaks.main;
            main.startSpeed = s < JumpAt ? -250f : -1100f;

            var c = charge.emission;
            c.rateOverTime = jumping && s < JumpAt ? 900f * build * build : 0f;

            // The portal opens ahead during the build-up and closes behind the ship.
            float open = jumping ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.3f, 2.0f, s)) * Mathf.Clamp01((JumpAt + 0.5f - s) / 0.5f) : 0f;
            bool portalOn = open > 0.001f;
            if (portal.gameObject.activeSelf != portalOn) portal.gameObject.SetActive(portalOn);
            if (portalOn)
            {
                float radius = 34f * open * (1f + 0.04f * Mathf.Sin(s * 14f));
                portal.SetPositionAndRotation(gate.position, gate.rotation * Quaternion.AngleAxis(s * 40f, Vector3.forward));
                portal.localScale = Vector3.one * radius;
                portalMat.SetFloat("_Intensity", 4f + 10f * build * build);
                var pe = portalSparks.emission;
                pe.rateOverTime = 1200f * open;
            }

            // Bursts as the ship crosses in and out.
            if (jumping && last < JumpAt && s >= JumpAt) Fire(jumpBurst, gate.position, gate.rotation);
            if (jumping && last < ExitAt && s >= ExitAt) Fire(exitBurst, ship.position + ship.Forward * 30f, ship.rotation);
            if (s < last) { Stop(jumpBurst); Stop(exitBurst); }
            last = s;
        }
    }

    /// <summary>Space dust around the camera that streaks with its speed, plus re-entry plasma around the ship.</summary>
    public sealed class Dust
    {
        readonly ParticleSystem dust;
        readonly ParticleSystem plasma;
        readonly ParticleSystem plasmaSparks;

        public Dust(Transform cameraTransform, Transform shipRoot)
        {
            dust = Kit.System("Space dust", cameraTransform, Kit.Particle(Kit.Shape.Dot, true, 1.6f), 401);
            var main = dust.main;
            main.loop = true;
            main.startLifetime = 2f;
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(0.15f, 0.45f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.75f, 0.85f, 1f, 0.9f), new Color(1f, 0.8f, 0.95f, 0.9f));
            var shape = dust.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(160f, 110f, 260f);
            var col = dust.colorOverLifetime;
            col.enabled = true;
            col.color = Kit.Fade(Color.white, Color.white, 0.15f, 0.7f);
            var r = dust.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.cameraVelocityScale = 0.05f;
            r.lengthScale = 1f;
            r.velocityScale = 0f;
            r.maxParticleSize = 0.5f;
            dust.Play();

            plasma = Kit.System("Re-entry plasma", shipRoot, Kit.Particle(Kit.Shape.Dot, true, 2.2f), 402);
            plasma.transform.localPosition = new Vector3(0f, -0.3f, 5.5f);
            var pm = plasma.main;
            pm.loop = true;
            pm.startLifetime = new ParticleSystem.MinMaxCurve(0.25f, 0.55f);
            pm.startSpeed = new ParticleSystem.MinMaxCurve(0f, 4f);
            pm.startSize = new ParticleSystem.MinMaxCurve(3f, 7f);
            var ps = plasma.shape;
            ps.shapeType = ParticleSystemShapeType.Hemisphere;
            ps.radius = 3.5f;
            var pc = plasma.colorOverLifetime;
            pc.enabled = true;
            var g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(new Color(1f, 0.97f, 0.85f), 0f), new GradientColorKey(new Color(1f, 0.5f, 0.3f), 0.3f), new GradientColorKey(new Color(0.75f, 0.2f, 0.95f), 1f) },
                new[] { new GradientAlphaKey(0.95f, 0f), new GradientAlphaKey(0.6f, 0.5f), new GradientAlphaKey(0f, 1f) });
            pc.color = g;
            var psize = plasma.sizeOverLifetime;
            psize.enabled = true;
            psize.size = new ParticleSystem.MinMaxCurve(1f, Kit.Curve(0f, 0.6f, 1f, 2.2f));
            var pn = plasma.noise;
            pn.enabled = true;
            pn.strength = 3f;
            pn.frequency = 0.8f;
            plasma.Play();

            plasmaSparks = Kit.System("Re-entry sparks", shipRoot, Kit.Particle(Kit.Shape.Spark, true, 3f), 403);
            plasmaSparks.transform.localPosition = new Vector3(0f, 0f, 3f);
            var sm = plasmaSparks.main;
            sm.loop = true;
            sm.startLifetime = new ParticleSystem.MinMaxCurve(0.3f, 0.8f);
            sm.startSpeed = new ParticleSystem.MinMaxCurve(2f, 12f);
            sm.startSize = new ParticleSystem.MinMaxCurve(0.15f, 0.4f);
            sm.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.9f, 0.6f), new Color(1f, 0.5f, 0.3f));
            var ss = plasmaSparks.shape;
            ss.shapeType = ParticleSystemShapeType.Sphere;
            ss.radius = 5f;
            var sr = plasmaSparks.GetComponent<ParticleSystemRenderer>();
            sr.renderMode = ParticleSystemRenderMode.Stretch;
            sr.cameraVelocityScale = 0.02f;
            sr.velocityScale = 0.05f;
            plasmaSparks.Play();
            Set(1f, 0f);
        }

        public void Set(float dustAmount, float reentry)
        {
            var e = dust.emission;
            e.rateOverTime = 700f * dustAmount;
            var p = plasma.emission;
            p.rateOverTime = 900f * reentry;
            var s = plasmaSparks.emission;
            s.rateOverTime = 400f * reentry;
        }

        public void Clear()
        {
            dust.Clear();
            plasma.Clear();
            plasmaSparks.Clear();
        }
    }
}
