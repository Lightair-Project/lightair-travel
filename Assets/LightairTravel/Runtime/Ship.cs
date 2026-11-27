using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace LightairTravel
{
    /// <summary>
    /// The player's ship: a swept-wing space jet built from code (faceted hull, glowing canopy,
    /// twin engines), with engine exhaust particles and wingtip light trails. About 11 units long,
    /// nose towards +Z.
    /// </summary>
    public sealed class Ship
    {
        public readonly Transform Root;
        public static readonly Vector3[] Guns = { new Vector3(-1.3f, -0.1f, 1.6f), new Vector3(1.3f, -0.1f, 1.6f) };
        static readonly Vector3[] Nozzles = { new Vector3(-0.75f, -0.15f, -5.0f), new Vector3(0.75f, -0.15f, -5.0f) };

        readonly Material engineGlow;
        readonly ParticleSystem[] flames = new ParticleSystem[2];
        readonly ParticleSystem[] sparkles = new ParticleSystem[2];
        readonly TrailRenderer[] ribbons = new TrailRenderer[2];
        readonly TrailRenderer[] trails = new TrailRenderer[2];

        static readonly Color Hull = new Color(0.93f, 0.9f, 0.85f);
        static readonly Color Belly = new Color(0.17f, 0.15f, 0.27f);
        public static readonly Color PlayerAccent = new Color(0.88f, 0.25f, 0.48f);
        static Color Accent = PlayerAccent;   // stripes, fin edges: per ship
        static readonly Color Gold = new Color(1f, 0.71f, 0.28f);
        static readonly Color Dark = new Color(0.1f, 0.09f, 0.16f);
        static readonly Color EngineColor = new Color(0.45f, 0.95f, 1f);

        public Ship(Transform parent, TravelLook look, Color? accent = null, string name = "Ship")
        {
            Accent = accent ?? PlayerAccent;
            Root = new GameObject(name).transform;
            Root.SetParent(parent, false);

            var hull = new MeshBuilder();
            var glow = new MeshBuilder();
            BuildHull(hull, glow);

            var mesh = new Mesh { name = "Ship" };
            var verts = new List<Vector3>(hull.Verts);
            verts.AddRange(glow.Verts);
            var colors = new List<Color>(hull.Colors);
            colors.AddRange(glow.Colors);
            mesh.SetVertices(verts);
            mesh.SetColors(colors);
            mesh.subMeshCount = 2;
            var hullIdx = new int[hull.Verts.Count];
            for (int i = 0; i < hullIdx.Length; i++) hullIdx[i] = i;
            var glowIdx = new int[glow.Verts.Count];
            for (int i = 0; i < glowIdx.Length; i++) glowIdx[i] = hull.Verts.Count + i;
            mesh.SetTriangles(hullIdx, 0);
            mesh.SetTriangles(glowIdx, 1);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            var body = new GameObject("Body");
            body.transform.SetParent(Root, false);
            body.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = body.AddComponent<MeshRenderer>();
            engineGlow = Kit.Glow(Color.white, 4f, fresnel: 1.5f);
            mr.sharedMaterials = new[] { Kit.Solid(look, specular: 0.8f), engineGlow };
            mr.shadowCastingMode = ShadowCastingMode.On;

            var flameMat = Kit.Particle(Kit.Shape.Dot, additive: true, intensity: 3f);
            var sparkMat = Kit.Particle(Kit.Shape.Spark, additive: true, intensity: 3f);
            var trailMat = Kit.Particle(Kit.Shape.Ribbon, additive: true, intensity: 1.6f);
            var ribbonMat = Kit.Particle(Kit.Shape.Ribbon, additive: true, intensity: 2.4f);
            for (int i = 0; i < 2; i++)
            {
                flames[i] = Flame($"Engine flame {i}", Nozzles[i], flameMat, (uint)(11 + i));
                sparkles[i] = Sparkles($"Engine sparkles {i}", Nozzles[i], sparkMat, (uint)(21 + i));
                ribbons[i] = Trail($"Engine trail {i}", Nozzles[i], ribbonMat, 0.5f, 1.1f,
                    Kit.Fade(new Color(0.55f, 0.95f, 1f), new Color(0.6f, 0.25f, 1f), 0f, 0.15f));
                trails[i] = Trail($"Wingtip trail {i}", new Vector3(i == 0 ? -4.95f : 4.95f, 0.2f, -3.0f), trailMat, 0.8f, 0.22f,
                    Kit.Fade(new Color(1f, 0.85f, 0.95f), new Color(0.6f, 0.5f, 1f), 0f, 0.2f));
            }
        }

        // A jet of flame: short-lived, fast, stretched particles that move with the ship.
        ParticleSystem Flame(string name, Vector3 at, Material mat, uint seed)
        {
            var ps = Kit.System(name, Root, mat, seed, ParticleSystemSimulationSpace.Local);
            ps.transform.localPosition = at;
            ps.transform.localRotation = Quaternion.LookRotation(Vector3.back);
            var main = ps.main;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.06f, 0.12f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(30f, 45f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.7f, 1f);
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 2f;
            shape.radius = 0.18f;
            var col = ps.colorOverLifetime;
            col.enabled = true;
            col.color = Kit.Fade(Color.white, new Color(0.45f, 0.55f, 1f), 0f, 0.3f);
            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, Kit.Curve(0f, 1f, 1f, 0.3f));
            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = 0.05f;
            r.lengthScale = 2f;
            ps.Play();
            return ps;
        }

        // Sparks left behind in space.
        ParticleSystem Sparkles(string name, Vector3 at, Material mat, uint seed)
        {
            var ps = Kit.System(name, Root, mat, seed);
            ps.transform.localPosition = at;
            ps.transform.localRotation = Quaternion.LookRotation(Vector3.back);
            var main = ps.main;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.4f, 0.9f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(3f, 9f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.1f, 0.25f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.6f, 0.95f, 1f), new Color(1f, 0.6f, 1f));
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 18f;
            shape.radius = 0.3f;
            var col = ps.colorOverLifetime;
            col.enabled = true;
            col.color = Kit.Fade(Color.white, new Color(0.6f, 0.4f, 1f), 0f, 0.4f);
            ps.Play();
            return ps;
        }

        TrailRenderer Trail(string name, Vector3 at, Material mat, float time, float width, Gradient color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(Root, false);
            go.transform.localPosition = at;
            var trail = go.AddComponent<TrailRenderer>();
            trail.sharedMaterial = mat;
            trail.time = time;
            trail.minVertexDistance = 0.5f;
            trail.widthCurve = Kit.Curve(0f, width, 1f, 0f);
            trail.colorGradient = color;
            trail.shadowCastingMode = ShadowCastingMode.Off;
            trail.receiveShadows = false;
            trail.emitting = true;
            return trail;
        }

        public void SetPose(Pose pose) => Root.SetPositionAndRotation(pose.position, pose.rotation);

        ParticleSystem puffs;

        /// <summary>Manoeuvring thrusters fire: white puffs from the nose and wingtips, to one side.</summary>
        public void Puff(float side)
        {
            if (puffs == null)
            {
                puffs = Kit.System("Thruster puffs", Root, Kit.Particle(Kit.Shape.Dot, false, 1.4f), 31);
                var main = puffs.main;
                main.loop = true;
                var shape = puffs.shape;
                shape.enabled = false;
                var col = puffs.colorOverLifetime;
                col.enabled = true;
                col.color = Kit.Fade(Color.white, new Color(0.8f, 0.9f, 1f), 0f, 0.2f);
                var size = puffs.sizeOverLifetime;
                size.enabled = true;
                size.size = new ParticleSystem.MinMaxCurve(1f, Kit.Curve(0f, 0.4f, 1f, 1.6f));
                puffs.Play();
            }
            var rng = new Unity.Mathematics.Random((uint)(Time.frameCount * 7919 + 1));
            Vector3[] ports = { new Vector3(0f, 0.2f, 5.2f), new Vector3(-4.9f, 0.2f, -3f), new Vector3(4.9f, 0.2f, -3f) };
            for (int p = 0; p < ports.Length; p++)
            {
                var at = Root.TransformPoint(ports[p]);
                var dir = Root.TransformDirection(new Vector3(-side, p == 0 ? 0.3f : (p == 1 ? 1f : -1f) * side, 0f)).normalized;
                for (int i = 0; i < 6; i++)
                    puffs.Emit(new ParticleSystem.EmitParams
                    {
                        position = at, velocity = (dir + (Vector3)rng.NextFloat3Direction() * rng.NextFloat(0f, 0.3f)) * 14f,
                        startSize = 0.6f + i * 0.08f, startLifetime = 0.35f, startColor = new Color(1f, 1f, 1f, 0.7f),
                    }, 1);
            }
        }

        /// <summary>Stretches the ship along its length (the moment of the jump).</summary>
        public void SetStretch(float stretch) => Root.localScale = new Vector3(1f / Mathf.Sqrt(stretch), 1f / Mathf.Sqrt(stretch), stretch);

        /// <summary>0 idle, 1 cruise, 2+ boost / light speed.</summary>
        public void SetThrust(float thrust)
        {
            engineGlow.SetFloat("_Intensity", 2f + 3f * thrust);
            for (int i = 0; i < 2; i++)
            {
                var e = flames[i].emission;
                e.rateOverTime = 260f + 240f * thrust;
                var main = flames[i].main;
                main.startSpeedMultiplier = 0.7f + 0.45f * thrust;
                main.startSizeMultiplier = 0.8f + 0.35f * thrust;
                var sp = sparkles[i].emission;
                sp.rateOverTime = 30f * thrust;
                ribbons[i].time = 0.25f + 0.25f * thrust;
                ribbons[i].widthMultiplier = 0.8f + 0.25f * thrust;
            }
        }

        public void SetTrails(bool on)
        {
            foreach (var t in trails) t.emitting = on;
            foreach (var t in ribbons) t.emitting = on;
        }

        /// <summary>Forgets particle and trail history (after a jump to another place).</summary>
        public void ClearHistory()
        {
            foreach (var t in trails) t.Clear();
            foreach (var t in ribbons) t.Clear();
            foreach (var e in flames) e.Clear();
            foreach (var e in sparkles) e.Clear();
        }

        public Vector3 GunWorld(int i) => Root.TransformPoint(Guns[i]);

        // ---- Geometry ---------------------------------------------------------------------

        static void BuildHull(MeshBuilder hull, MeshBuilder glow)
        {
            // Fuselage: lofted 8-sided sections, nose at +Z.
            var body = new[]
            {
                new Section(6.0f, 0.03f, 0.03f, 0.05f),
                new Section(4.6f, 0.45f, 0.32f, 0.05f),
                new Section(2.8f, 0.85f, 0.55f, 0.1f),
                new Section(1.0f, 1.05f, 0.72f, 0.12f),
                new Section(-1.0f, 1.15f, 0.75f, 0.1f),
                new Section(-3.0f, 1.0f, 0.65f, 0.05f),
                new Section(-4.6f, 0.8f, 0.5f, 0f),
            };
            hull.Centre = new Vector3(0f, 0.08f, 0.5f);
            Loft(hull, body, (ring, seg) =>
            {
                if (ring >= 3 && ring <= 5) return Belly;           // underside
                if ((ring == 1 || ring == 7) && seg >= 1 && seg <= 4) return Accent;  // side stripes
                if (ring == 0 && seg == 3) return Gold;
                return Hull;
            });
            hull.Centre = new Vector3(0f, 0f, -3f);
            CapBack(hull, body[body.Length - 1], Dark);

            // Canopy.
            var canopy = new[]
            {
                new Section(3.2f, 0.04f, 0.04f, 0.6f),
                new Section(2.2f, 0.42f, 0.36f, 0.72f),
                new Section(0.6f, 0.5f, 0.44f, 0.8f),
                new Section(-0.6f, 0.36f, 0.3f, 0.76f),
                new Section(-1.5f, 0.04f, 0.04f, 0.7f),
            };
            glow.Centre = new Vector3(0f, 0.62f, 0.8f);
            Loft(glow, canopy, (ring, seg) => new Color(0.35f, 0.85f, 1f) * 0.6f);

            // Main wings (swept), canards, twin canted fins.
            for (int side = -1; side <= 1; side += 2)
            {
                Wing(hull, side, new Vector2(0.9f, 1.2f), new Vector2(4.8f, -2.4f), new Vector2(5.0f, -3.4f), new Vector2(0.9f, -3.6f),
                    -0.05f, 0.1f, 0.06f, Hull, Accent);
                Wing(hull, side, new Vector2(0.7f, 3.2f), new Vector2(1.7f, 2.2f), new Vector2(1.75f, 1.8f), new Vector2(0.7f, 2.1f),
                    0.05f, 0.05f, 0.03f, Hull, Gold);
                Fin(hull, side);

                // Engine nacelle with a glowing nozzle.
                var c = new Vector3(0.75f * side, -0.15f, 0f);
                hull.Centre = c + Vector3.forward * -3f;
                Cylinder(hull, c, -1.2f, -4.8f, 0.42f, 10, Belly, Dark);
                glow.Centre = new Vector3(c.x, c.y, -4.3f);
                Disc(glow, new Vector3(c.x, c.y, -4.85f), 0.34f, 10, EngineColor * 1.2f, back: true);

                // Wingtip running light.
                glow.Centre = new Vector3(4.95f * side, 0.2f, -3.0f);
                Box(glow, new Vector3(4.95f * side, 0.2f, -3.0f), new Vector3(0.18f, 0.12f, 0.6f),
                    side < 0 ? new Color(1f, 0.3f, 0.6f) : new Color(0.3f, 1f, 0.9f));
            }
        }

        struct Section
        {
            public float z, w, h, y;
            public Section(float z, float w, float h, float y) { this.z = z; this.w = w; this.h = h; this.y = y; }

            public Vector3 Point(int i)
            {
                // Eight points round the section, starting at the top, going clockwise from behind.
                float[] xs = { 0f, 0.62f, 1f, 0.62f, 0f, -0.62f, -1f, -0.62f };
                float[] ys = { 1f, 0.72f, 0.05f, -0.6f, -0.82f, -0.6f, 0.05f, 0.72f };
                return new Vector3(xs[i] * w, y + ys[i] * h, z);
            }
        }

        static void Loft(MeshBuilder b, Section[] sections, System.Func<int, int, Color> color)
        {
            for (int s = 0; s < sections.Length - 1; s++)
            for (int i = 0; i < 8; i++)
            {
                int j = (i + 1) % 8;
                var a0 = sections[s].Point(i);
                var a1 = sections[s].Point(j);
                var b0 = sections[s + 1].Point(i);
                var b1 = sections[s + 1].Point(j);
                b.Quad(a0, a1, b1, b0, color(i, s));
            }
        }

        static void CapBack(MeshBuilder b, Section s, Color color)
        {
            var centre = new Vector3(0f, s.y, s.z);
            for (int i = 0; i < 8; i++)
                b.Tri(centre, s.Point((i + 1) % 8), s.Point(i), color);
        }

        // A wing from a quad outline in (x, z), mirrored by `side`, with thickness and dihedral.
        static void Wing(MeshBuilder b, int side, Vector2 rootFront, Vector2 tipFront, Vector2 tipBack, Vector2 rootBack,
            float y, float rootThick, float tipThick, Color main, Color stripe)
        {
            Vector3 P(Vector2 p, float up)
            {
                float t = Mathf.InverseLerp(rootFront.x, tipFront.x, p.x);
                float thick = Mathf.Lerp(rootThick, tipThick, t);
                return new Vector3(p.x * side, y + p.x * 0.06f + up * thick, p.y);
            }

            // Leading-edge stripe across the first quarter of the chord.
            var rootMid = Vector2.Lerp(rootFront, rootBack, 0.25f);
            var tipMid = Vector2.Lerp(tipFront, tipBack, 0.25f);

            var outline = new[] { rootFront, tipFront, tipBack, rootBack };
            var mid = (rootFront + tipFront + tipBack + rootBack) * 0.25f;
            b.Centre = P(mid, 0f);
            if (side > 0)
            {
                b.Quad(P(rootFront, 1), P(tipFront, 1), P(tipMid, 1), P(rootMid, 1), stripe);
                b.Quad(P(rootMid, 1), P(tipMid, 1), P(tipBack, 1), P(rootBack, 1), main);
                b.Quad(P(rootBack, -1), P(tipBack, -1), P(tipFront, -1), P(rootFront, -1), Belly);
            }
            else
            {
                b.Quad(P(rootMid, 1), P(tipMid, 1), P(tipFront, 1), P(rootFront, 1), stripe);
                b.Quad(P(rootBack, 1), P(tipBack, 1), P(tipMid, 1), P(rootMid, 1), main);
                b.Quad(P(rootFront, -1), P(tipFront, -1), P(tipBack, -1), P(rootBack, -1), Belly);
            }
            for (int i = 0; i < 4; i++)
            {
                var p = outline[i];
                var q = outline[(i + 1) % 4];
                if (side > 0) b.Quad(P(p, -1), P(q, -1), P(q, 1), P(p, 1), Dark);
                else b.Quad(P(q, -1), P(p, -1), P(p, 1), P(q, 1), Dark);
            }
        }

        static void Fin(MeshBuilder b, int side)
        {
            float cant = 0.35f * side;
            Vector3 P(float z, float h, float off)
            {
                float x = 0.5f * side + h * cant + off;
                return new Vector3(x, 0.45f + h, z);
            }
            float t = 0.05f;
            b.Centre = P(-3.6f, 0.75f, 0f);
            var rf = (z: -2.0f, h: 0f);
            var rb = (z: -4.5f, h: 0f);
            var tb = (z: -4.9f, h: 1.5f);
            var tf = (z: -3.8f, h: 1.5f);
            if (side > 0)
            {
                b.Quad(P(rf.z, rf.h, t), P(rb.z, rb.h, t), P(tb.z, tb.h, t), P(tf.z, tf.h, t), Hull);
                b.Quad(P(tf.z, tf.h, -t), P(tb.z, tb.h, -t), P(rb.z, rb.h, -t), P(rf.z, rf.h, -t), Hull);
                b.Quad(P(tf.z, tf.h, t), P(tb.z, tb.h, t), P(tb.z, tb.h, -t), P(tf.z, tf.h, -t), Accent);
            }
            else
            {
                b.Quad(P(tf.z, tf.h, -t), P(tb.z, tb.h, -t), P(rb.z, rb.h, -t), P(rf.z, rf.h, -t), Hull);
                b.Quad(P(rf.z, rf.h, t), P(rb.z, rb.h, t), P(tb.z, tb.h, t), P(tf.z, tf.h, t), Hull);
                b.Quad(P(tf.z, tf.h, -t), P(tb.z, tb.h, -t), P(tb.z, tb.h, t), P(tf.z, tf.h, t), Accent);
            }
        }

        static void Cylinder(MeshBuilder b, Vector3 c, float zFront, float zBack, float r, int sides, Color body, Color intake)
        {
            for (int i = 0; i < sides; i++)
            {
                float a0 = i / (float)sides * Mathf.PI * 2f;
                float a1 = (i + 1) / (float)sides * Mathf.PI * 2f;
                var d0 = new Vector3(Mathf.Cos(a0) * r, Mathf.Sin(a0) * r, 0f);
                var d1 = new Vector3(Mathf.Cos(a1) * r, Mathf.Sin(a1) * r, 0f);
                var f0 = c + d0 + Vector3.forward * zFront;
                var f1 = c + d1 + Vector3.forward * zFront;
                var k0 = c + d0 * 1.1f + Vector3.forward * zBack;
                var k1 = c + d1 * 1.1f + Vector3.forward * zBack;
                b.Quad(f1, f0, k0, k1, body);
                b.Tri(c + Vector3.forward * (zFront + 0.15f), f0, f1, intake);
            }
        }

        static void Disc(MeshBuilder b, Vector3 c, float r, int sides, Color color, bool back)
        {
            for (int i = 0; i < sides; i++)
            {
                float a0 = i / (float)sides * Mathf.PI * 2f;
                float a1 = (i + 1) / (float)sides * Mathf.PI * 2f;
                var p0 = c + new Vector3(Mathf.Cos(a0) * r, Mathf.Sin(a0) * r, 0f);
                var p1 = c + new Vector3(Mathf.Cos(a1) * r, Mathf.Sin(a1) * r, 0f);
                if (back) b.Tri(c, p0, p1, color);
                else b.Tri(c, p1, p0, color);
            }
        }

        static void Box(MeshBuilder b, Vector3 c, Vector3 size, Color color)
        {
            var h = size * 0.5f;
            Vector3 V(float x, float y, float z) => c + new Vector3(x * h.x, y * h.y, z * h.z);
            b.Quad(V(-1, 1, -1), V(-1, 1, 1), V(1, 1, 1), V(1, 1, -1), color);
            b.Quad(V(-1, -1, 1), V(-1, -1, -1), V(1, -1, -1), V(1, -1, 1), color);
            b.Quad(V(-1, -1, 1), V(-1, 1, 1), V(-1, 1, -1), V(-1, -1, -1), color);
            b.Quad(V(1, -1, -1), V(1, 1, -1), V(1, 1, 1), V(1, -1, 1), color);
            b.Quad(V(-1, -1, -1), V(-1, 1, -1), V(1, 1, -1), V(1, -1, -1), color);
            b.Quad(V(1, -1, 1), V(1, 1, 1), V(-1, 1, 1), V(-1, -1, 1), color);
        }
    }

    /// <summary>Flat-shaded triangles with per-face colours (stored linear).</summary>
    public sealed class MeshBuilder
    {
        public readonly List<Vector3> Verts = new List<Vector3>();
        public readonly List<Color> Colors = new List<Color>();

        /// <summary>A point inside the part being built: every triangle is turned to face away from it.</summary>
        public Vector3 Centre;

        public void Tri(Vector3 a, Vector3 b, Vector3 c, Color color)
        {
            var n = Vector3.Cross(b - a, c - a);
            if (Vector3.Dot(n, (a + b + c) / 3f - Centre) < 0f)
                (b, c) = (c, b);
            var lin = color.linear;
            Verts.Add(a); Verts.Add(b); Verts.Add(c);
            Colors.Add(lin); Colors.Add(lin); Colors.Add(lin);
        }

        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color)
        {
            Tri(a, b, c, color);
            Tri(a, c, d, color);
        }
    }
}
