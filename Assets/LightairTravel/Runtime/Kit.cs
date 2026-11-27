using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace LightairTravel
{
    /// <summary>Materials, particle systems and small meshes built in code, shared by every effect.</summary>
    public static class Kit
    {
        public enum Shape { Dot = 0, Ring = 1, Spark = 2, Ribbon = 3 }

        /// <summary>The layer new objects go on: a leg's own layer while it is being built, else 0.</summary>
        public static int BuildLayer;

        public static GameObject Make(string name) => new GameObject(name) { layer = BuildLayer };

        public static Shader Load(string name)
        {
            var shader = Resources.Load<Shader>(name);
            if (shader == null)
                throw new InvalidOperationException($"Lightair Travel: shader {name} is missing from Resources");
            return shader;
        }

        public static Material Particle(Shape shape, bool additive, float intensity = 1f)
        {
            var m = new Material(Load("TravelParticle")) { name = $"Particle {shape}" };
            m.SetFloat("_Shape", (float)shape);
            m.SetFloat("_DstBlend", additive ? (float)BlendMode.One : (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_Intensity", intensity);
            return m;
        }

        public static Material Glow(Color color, float intensity, float fresnel = 0f, float pulse = 0f)
        {
            var m = new Material(Load("TravelGlow")) { name = "Glow" };
            m.SetColor("_Color", color);
            m.SetFloat("_Intensity", intensity);
            m.SetFloat("_Fresnel", fresnel);
            m.SetFloat("_Pulse", pulse);
            m.enableInstancing = true;
            return m;
        }

        /// <summary>Lit painterly material for solid objects in space (not planet ground).</summary>
        public static Material Solid(TravelLook look, float specular = 0f)
        {
            var m = new Material(Load("TravelTerrain")) { name = "Solid" };
            m.SetColor("_ShadowTint", look.shadowTint);
            m.SetColor("_AmbientColor", look.ambient);
            m.SetColor("_RimColor", look.rim);
            m.SetFloat("_PlanetLit", 0f);
            m.SetFloat("_Specular", specular);
            m.enableInstancing = true;
            return m;
        }

        /// <summary>A particle system with the common defaults: not playing, fixed seed, no auto-random.</summary>
        public static ParticleSystem System(string name, Transform parent, Material material, uint seed,
            ParticleSystemSimulationSpace space = ParticleSystemSimulationSpace.World)
        {
            var go = Make(name);
            go.transform.SetParent(parent, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ps.useAutoRandomSeed = false;
            ps.randomSeed = seed;

            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = space;
            main.maxParticles = 4000;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;

            var emission = ps.emission;
            emission.rateOverTime = 0f;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.sortMode = ParticleSystemSortMode.None;
            return ps;
        }

        public static Gradient Fade(Color a, Color b, float fadeInEnd = 0.05f, float fadeOutStart = 0.6f)
        {
            var g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(a, 0f), new GradientColorKey(b, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, fadeInEnd), new GradientAlphaKey(1f, fadeOutStart), new GradientAlphaKey(0f, 1f) });
            return g;
        }

        public static Gradient Fire()
        {
            var g = new Gradient();
            g.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(1f, 0.97f, 0.85f), 0f),
                    new GradientColorKey(new Color(1f, 0.78f, 0.3f), 0.15f),
                    new GradientColorKey(new Color(1f, 0.35f, 0.15f), 0.4f),
                    new GradientColorKey(new Color(0.55f, 0.12f, 0.35f), 0.75f),
                    new GradientColorKey(new Color(0.15f, 0.05f, 0.2f), 1f),
                },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.9f, 0.4f), new GradientAlphaKey(0f, 1f) });
            return g;
        }

        public static AnimationCurve Curve(params float[] timeValuePairs)
        {
            var keys = new Keyframe[timeValuePairs.Length / 2];
            for (int i = 0; i < keys.Length; i++)
                keys[i] = new Keyframe(timeValuePairs[i * 2], timeValuePairs[i * 2 + 1]);
            var curve = new AnimationCurve(keys);
            for (int i = 0; i < keys.Length; i++)
                curve.SmoothTangents(i, 0f);
            return curve;
        }

        /// <summary>An open cylinder along +Z, UV x around it and y along it.</summary>
        public static Mesh Tube(float radius, float length, int around, int along)
        {
            var verts = new Vector3[(around + 1) * (along + 1)];
            var uvs = new Vector2[verts.Length];
            var tris = new int[around * along * 6];
            int vi = 0;
            for (int j = 0; j <= along; j++)
            for (int i = 0; i <= around; i++)
            {
                float a = i / (float)around * Mathf.PI * 2f;
                float z = (j / (float)along - 0.5f) * length;
                verts[vi] = new Vector3(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius, z);
                uvs[vi] = new Vector2(i / (float)around, j / (float)along);
                vi++;
            }
            int ti = 0;
            for (int j = 0; j < along; j++)
            for (int i = 0; i < around; i++)
            {
                int a = j * (around + 1) + i;
                int b = a + around + 1;
                tris[ti++] = a; tris[ti++] = b; tris[ti++] = a + 1;
                tris[ti++] = a + 1; tris[ti++] = b; tris[ti++] = b + 1;
            }
            var mesh = new Mesh { name = "Tube", vertices = verts, uv = uvs, triangles = tris };
            mesh.RecalculateNormals();
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(radius * 2f, radius * 2f, length));
            return mesh;
        }

        /// <summary>A ring around the Z axis (major radius 1).</summary>
        public static Mesh Torus(float thickness, int segments, int sides)
        {
            var verts = new System.Collections.Generic.List<Vector3>();
            var tris = new System.Collections.Generic.List<int>();
            for (int i = 0; i <= segments; i++)
            {
                float u = i / (float)segments * Mathf.PI * 2f;
                var centre = new Vector3(Mathf.Cos(u), Mathf.Sin(u), 0f);
                for (int j = 0; j <= sides; j++)
                {
                    float v = j / (float)sides * Mathf.PI * 2f;
                    verts.Add(centre * (1f + thickness * Mathf.Cos(v)) + Vector3.forward * thickness * Mathf.Sin(v));
                }
            }
            for (int i = 0; i < segments; i++)
            for (int j = 0; j < sides; j++)
            {
                int a = i * (sides + 1) + j, b = a + sides + 1;
                tris.Add(a); tris.Add(a + 1); tris.Add(b);
                tris.Add(a + 1); tris.Add(b + 1); tris.Add(b);
            }
            var mesh = new Mesh { name = "Torus" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// An asteroid: a smooth subdivided sphere pushed into a lumpy, stretched shape, with
        /// craters (bowls with raised rims) and layered colours: two rock tones, darker strata,
        /// lighter dust on the high spots and darker crater floors. Smooth-shaded.
        /// </summary>
        public sealed class RockData
        {
            public int seed;
            public Vector3[] verts;
            public Color[] colors;   // gamma; made linear when the mesh is built
            public int[] tris;
        }

        public static Mesh Rock(int seed, int subdivisions, Color dark, Color light, Color dust) =>
            RockMesh(RockShape(seed, subdivisions, dark, light, dust));

        public static Mesh RockMesh(RockData d)
        {
            var colors = new Color[d.colors.Length];
            for (int i = 0; i < colors.Length; i++) colors[i] = d.colors[i].linear;
            var mesh = new Mesh { name = $"Rock {d.seed}" };
            if (d.verts.Length > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = d.verts;
            mesh.colors = colors;
            mesh.triangles = d.tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>The rock's shape and colours, without touching Unity objects (safe on a worker thread).</summary>
        public static RockData RockShape(int seed, int subdivisions, Color dark, Color light, Color dust)
        {
            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 77));
            var off = rng.NextFloat3(-50f, 50f);
            var stretch = new Vector3(rng.NextFloat(0.7f, 1.25f), rng.NextFloat(0.55f, 1.05f), rng.NextFloat(0.85f, 1.45f));
            var strataAxis = (Vector3)rng.NextFloat3Direction();

            int craterCount = rng.NextInt(5, 11);
            var craters = new (Vector3 c, float r, float depth)[craterCount];
            for (int i = 0; i < craterCount; i++)
            {
                float r = rng.NextFloat(0.18f, 0.55f);
                craters[i] = ((Vector3)rng.NextFloat3Direction(), r, r * rng.NextFloat(0.18f, 0.32f));
            }

            Sphere(subdivisions, out var dirs, out var tris);
            var verts = new Vector3[dirs.Count];
            var colors = new Color[dirs.Count];
            for (int i = 0; i < dirs.Count; i++)
            {
                var d = dirs[i];
                var p = (Unity.Mathematics.float3)d;
                float lump = Unity.Mathematics.noise.snoise(p * 1.3f + off) * 0.3f
                           + Unity.Mathematics.noise.snoise(p * 3.1f + off) * 0.12f
                           + Unity.Mathematics.noise.snoise(p * 7.5f + off) * 0.045f
                           + Unity.Mathematics.noise.snoise(p * 16f + off) * 0.015f;
                float crater = 0f, floor = 0f;
                foreach (var (c, r, depth) in craters)
                {
                    float x = Mathf.Acos(Mathf.Clamp(Vector3.Dot(d, c), -1f, 1f)) / r;
                    if (x < 1f)
                    {
                        crater += (x * x - 1f) * depth;
                        floor = Mathf.Max(floor, 1f - x);
                    }
                    else if (x < 1.6f)
                    {
                        float rim = (x - 1.12f) / 0.16f;
                        crater += depth * 0.35f * Mathf.Exp(-rim * rim);
                    }
                }
                verts[i] = Vector3.Scale(d * (1f + lump + crater), stretch);

                float tone = Mathf.Clamp01(0.5f + Unity.Mathematics.noise.snoise(p * 2.2f + off + 9f) * 0.6f);
                var col = Color.Lerp(dark, light, tone);
                float strata = Mathf.Sin(Vector3.Dot(d, strataAxis) * 14f + lump * 10f);
                col *= 1f - 0.12f * Mathf.Clamp01(strata);
                col = Color.Lerp(col, dust, Mathf.Clamp01((lump - 0.12f) * 3.5f) * 0.6f);
                col *= 1f - 0.35f * floor;
                colors[i] = col;
            }

            return new RockData { seed = seed, verts = verts, colors = colors, tris = tris.ToArray() };
        }

        /// <summary>A unit sphere from a subdivided octahedron, with shared vertices (for smooth shading).</summary>
        static void Sphere(int subdivisions, out System.Collections.Generic.List<Vector3> verts, out System.Collections.Generic.List<int> tris)
        {
            verts = new System.Collections.Generic.List<Vector3>
            {
                Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back,
            };
            tris = new System.Collections.Generic.List<int> { 0, 4, 3, 0, 3, 5, 0, 5, 2, 0, 2, 4, 1, 3, 4, 1, 5, 3, 1, 2, 5, 1, 4, 2 };
            var vs = verts;
            for (int level = 0; level < subdivisions; level++)
            {
                var cache = new System.Collections.Generic.Dictionary<long, int>();
                int Mid(int a, int b)
                {
                    long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    if (cache.TryGetValue(key, out int m)) return m;
                    vs.Add((vs[a] + vs[b]).normalized);
                    cache[key] = vs.Count - 1;
                    return vs.Count - 1;
                }
                var next = new System.Collections.Generic.List<int>(tris.Count * 4);
                for (int t = 0; t < tris.Count; t += 3)
                {
                    int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                    int ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
                    next.AddRange(new[] { a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca });
                }
                tris = next;
            }
        }
    }
}
