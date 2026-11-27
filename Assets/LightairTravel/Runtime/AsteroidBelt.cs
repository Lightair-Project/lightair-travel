using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace LightairTravel
{
    /// <summary>
    /// A ring of tumbling asteroids around a planet, in the XZ plane at `ringRadius`. Dense along
    /// the stretch the ship flies through (more the closer, keeping a clear tube around its
    /// path), sparse elsewhere, seen as a band from a distance. Drawn instanced. Big rocks next
    /// to the path are targets: the ship's guns hit them at `hitTimes` and they explode.
    /// </summary>
    public sealed class AsteroidBelt
    {
        struct Rock
        {
            public int variant;
            public Vector3 position;
            public float size;
            public Quaternion rotation;
            public Vector3 axis;
            public float spin;
        }

        public Transform Root { get; private set; }
        Mesh[] meshes;
        Material material;
        Rock[] rocks;
        Matrix4x4[][] matrices;
        int[] counts;
        RenderParams renderParams;

        Target[] targets;
        Func<float, Pose> shipAt;

        public const float BoltTime = 0.35f;
        public const float BoltGap = 0.08f;
        const int Normal = 8, Giant = 3;

        sealed class Target
        {
            public float hitTime;
            public Vector3 position;
            public GameObject rock;
            public Explosion explosion;
            public Transform[] bolts;
            public bool exploded;
        }

        /// <summary>Builds the belt a step at a time (MoveNext until it ends).</summary>
        public System.Collections.IEnumerator Build(Transform parent, TravelLook look, int seed, string quality, float ringRadius,
            Func<float, Vector3> path, float pathStart, float pathEnd, Func<float, Pose> shipAt, float[] hitTimes)
        {
            this.shipAt = shipAt;
            Root = Kit.Make("Asteroid belt").transform;
            Root.SetParent(parent, false);

            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 40));
            var dark = look.rockDark;
            var light = Color.Lerp(look.rock, look.sand, 0.3f);
            var dust = Color.Lerp(look.sand, Color.white, 0.25f);
            meshes = new Mesh[Normal + Giant];
            // Rock shapes are worked out on a worker thread; only the meshes are made here.
            var shapes = System.Threading.Tasks.Task.Run(() =>
            {
                var list = new Kit.RockData[Normal + Giant];
                for (int i = 0; i < list.Length; i++)
                    list[i] = Kit.RockShape(seed * 31 + i, i < Normal ? 3 : 4, dark, light, dust);
                return list;
            });
            while (!shapes.IsCompleted) yield return Leg.Wait;
            for (int i = 0; i < meshes.Length; i++)
            {
                meshes[i] = Kit.RockMesh(shapes.Result[i]);
                yield return null;
            }
            material = Kit.Solid(look);
            yield return null;

            // Where the ship goes, to keep rocks out of its way.
            var pathPoints = new List<Vector3>();
            for (float t = pathStart; t <= pathEnd; t += 0.1f)
                pathPoints.Add(path(t));

            // Targets first, so other rocks keep clear of them too.
            targets = new Target[hitTimes.Length];
            var boltMat = Kit.Glow(new Color(1f, 0.35f, 0.55f), 6f);
            var boltMesh = BoltMesh();
            var rockMat = Kit.Solid(look);
            for (int i = 0; i < hitTimes.Length; i++)
            {
                float hit = hitTimes[i];
                var pose = shipAt(hit + 1.0f);
                float side = rng.NextBool() ? 1f : -1f;
                var position = pose.position + pose.Right * side * rng.NextFloat(75f, 95f) + pose.Up * rng.NextFloat(-20f, 25f);
                var go = Kit.Make($"Target {i}");
                go.transform.SetParent(Root, false);
                go.transform.localPosition = position;
                go.transform.localRotation = rng.NextQuaternionRotation();
                go.transform.localScale = Vector3.one * rng.NextFloat(18f, 26f);
                go.AddComponent<MeshFilter>().sharedMesh = meshes[Normal + rng.NextInt(Giant)];
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = rockMat;

                var bolts = new Transform[2];
                for (int b = 0; b < 2; b++)
                {
                    var bolt = Kit.Make($"Bolt {i}.{b}");
                    bolt.transform.SetParent(Root, false);
                    bolt.AddComponent<MeshFilter>().sharedMesh = boltMesh;
                    var bmr = bolt.AddComponent<MeshRenderer>();
                    bmr.sharedMaterial = boltMat;
                    bmr.shadowCastingMode = ShadowCastingMode.Off;
                    bolt.SetActive(false);
                    bolts[b] = bolt.transform;
                }

                targets[i] = new Target
                {
                    hitTime = hit,
                    position = position,
                    rock = go,
                    bolts = bolts,
                    explosion = new Explosion(Root, position, look, (uint)(seed * 13 + i * 7 + 1), 2.6f),
                };
                yield return null;
            }

            // Dense around the flight path (more the closer), with a few giants further out; a
            // thin ring all the way round.
            int dense = quality switch { "low" => 450, "high" => 1100, _ => 700 };
            int sparse = quality switch { "low" => 1200, "high" => 3200, _ => 2000 };
            var list = new List<Rock>();
            int attempts = 0;
            while (list.Count < dense && attempts++ < dense * 8)
            {
                var along = pathPoints[rng.NextInt(pathPoints.Count)];
                float reach = 140f + 1300f * rng.NextFloat() * rng.NextFloat();
                var pos = along + (Vector3)rng.NextFloat3Direction() * reach;
                pos.y *= 0.6f;
                float size = Mathf.Lerp(8f, 95f, Mathf.Pow(rng.NextFloat(), 2.2f));
                if (rng.NextFloat() < 0.012f) size = rng.NextFloat(200f, 480f);
                if (!Clear(pos, size, pathPoints, 48f)) continue;
                list.Add(NewRock(ref rng, pos, size));
                if (list.Count % 300 == 0) yield return null;
            }
            for (int i = 0; i < sparse; i++)
            {
                float theta = rng.NextFloat(0f, Mathf.PI * 2f);
                float r = ringRadius + rng.NextFloat(-900f, 900f);
                var pos = new Vector3(Mathf.Cos(theta) * r, rng.NextFloat(-260f, 260f), Mathf.Sin(theta) * r);
                float size = Mathf.Lerp(25f, 160f, Mathf.Pow(rng.NextFloat(), 2f));
                if (!Clear(pos, size, pathPoints, 60f)) continue;
                list.Add(NewRock(ref rng, pos, size));
            }
            rocks = list.ToArray();

            counts = new int[meshes.Length];
            foreach (var rock in rocks) counts[rock.variant]++;
            matrices = new Matrix4x4[meshes.Length][];
            for (int i = 0; i < meshes.Length; i++) matrices[i] = new Matrix4x4[counts[i]];

            renderParams = new RenderParams(material)
            {
                shadowCastingMode = ShadowCastingMode.On,
                receiveShadows = true,
                worldBounds = new Bounds(Vector3.zero, Vector3.one * 40000f),
                layer = Kit.BuildLayer,
            };

            bool Clear(Vector3 pos, float size, List<Vector3> points, float tube)
            {
                float need = size + tube;
                foreach (var p in points)
                    if ((p - pos).sqrMagnitude < need * need) return false;
                foreach (var t in targets)
                    if (t != null && (t.position - pos).sqrMagnitude < (need + 10f) * (need + 10f)) return false;
                return true;
            }
        }

        // Big rocks get the detailed meshes.
        static Rock NewRock(ref Unity.Mathematics.Random rng, Vector3 pos, float size) => new Rock
        {
            variant = size > 140f ? Normal + rng.NextInt(Giant) : rng.NextInt(Normal),
            position = pos,
            size = size,
            rotation = rng.NextQuaternionRotation(),
            axis = rng.NextFloat3Direction(),
            spin = rng.NextFloat(-25f, 25f) / Mathf.Max(1f, size * 0.3f),
        };

        static Mesh BoltMesh()
        {
            var b = new MeshBuilder();
            float w = 0.18f, l = 4f;
            var front = new Vector3(0, 0, l);
            var back = new Vector3(0, 0, -l);
            Vector3[] mid = { new Vector3(w, 0, 0), new Vector3(0, w, 0), new Vector3(-w, 0, 0), new Vector3(0, -w, 0) };
            for (int i = 0; i < 4; i++)
            {
                b.Tri(front, mid[i], mid[(i + 1) % 4], Color.white);
                b.Tri(back, mid[(i + 1) % 4], mid[i], Color.white);
            }
            var mesh = new Mesh { name = "Bolt" };
            mesh.SetVertices(b.Verts);
            mesh.SetColors(b.Colors);
            var idx = new int[b.Verts.Count];
            for (int i = 0; i < idx.Length; i++) idx[i] = i;
            mesh.SetTriangles(idx, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        /// <summary>Draws the rocks and runs the gunfire and explosions for leg time `t`.</summary>
        public void Update(float t)
        {
            Array.Clear(counts, 0, counts.Length);
            foreach (var rock in rocks)
            {
                var rot = rock.rotation * Quaternion.AngleAxis(rock.spin * t, rock.axis);
                matrices[rock.variant][counts[rock.variant]++] = Matrix4x4.TRS(rock.position, rot, Vector3.one * rock.size);
            }
            for (int v = 0; v < meshes.Length; v++)
            {
                for (int start = 0; start < counts[v]; start += 1023)
                    Graphics.RenderMeshInstanced(renderParams, meshes[v], 0, matrices[v], Mathf.Min(1023, counts[v] - start), start);
            }

            foreach (var target in targets)
            {
                float fire = target.hitTime - BoltTime - BoltGap;
                for (int b = 0; b < 2; b++)
                {
                    float shot = fire + b * BoltGap;
                    float k = (t - shot) / BoltTime;
                    var bolt = target.bolts[b];
                    bool flying = k >= 0f && k <= 1f;
                    if (bolt.gameObject.activeSelf != flying)
                        bolt.gameObject.SetActive(flying);
                    if (flying)
                    {
                        var pose = shipAt(shot);
                        var gun = pose.position + pose.rotation * Ship.Guns[b];
                        var dir = target.position - gun;
                        bolt.localPosition = Vector3.Lerp(gun, target.position, k);
                        bolt.localRotation = Quaternion.LookRotation(dir);
                    }
                }

                bool shouldBeGone = t >= target.hitTime;
                if (shouldBeGone && !target.exploded)
                {
                    target.exploded = true;
                    target.rock.SetActive(false);
                    target.explosion.Play();
                }
                else if (!shouldBeGone && target.exploded)
                {
                    target.exploded = false;
                    target.rock.SetActive(true);
                    target.explosion.Clear();
                }
            }
        }

        /// <summary>Frees the meshes this belt made.</summary>
        public void Release()
        {
            foreach (var m in meshes) Graveyard.Bury(m);
        }
    }

    /// <summary>One explosion: flash, fireball, sparks, rock debris, smoke, lingering embers and a shockwave ring.</summary>
    public sealed class Explosion
    {
        readonly ParticleSystem[] parts;
        readonly Transform root;

        public Explosion(Transform parent, Vector3 position, TravelLook look, uint seed, float scale = 1f)
        {
            root = Kit.Make("Explosion").transform;
            root.SetParent(parent, false);
            root.localPosition = position;

            var dot = Kit.Particle(Kit.Shape.Dot, true, 1.6f);
            var flashMat = Kit.Particle(Kit.Shape.Dot, true, 3f);
            var sparkMat = Kit.Particle(Kit.Shape.Spark, true, 3f);
            var ringMat = Kit.Particle(Kit.Shape.Ring, true, 2f);
            var smokeMat = Kit.Particle(Kit.Shape.Dot, false, 1f);
            var ribbonMat = Kit.Particle(Kit.Shape.Ribbon, true, 2f);

            var flash = Burst("Flash", root, flashMat, seed, scale, 1, 0.22f, 0.22f, 0f, 0f, 70f, 70f);
            SetColor(flash, Kit.Fade(new Color(1f, 0.95f, 0.8f), new Color(1f, 0.6f, 0.3f), 0f, 0.3f));
            SetSize(flash, Kit.Curve(0f, 0.4f, 0.3f, 1f, 1f, 0.6f));

            var fire = Burst("Fireball", root, dot, seed + 1, scale, 70, 0.7f, 1.6f, 6f, 30f, 5f, 13f);
            fire.emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 70), new ParticleSystem.Burst(0.12f, 45) });
            SetColor(fire, Kit.Fire());
            SetSize(fire, Kit.Curve(0f, 0.6f, 1f, 1.7f));
            Sphere(fire, 2.5f * scale);
            Damp(fire, 0.12f);
            Turbulence(fire, 7f * scale, 0.4f);

            var core = Burst("Core", root, flashMat, seed + 7, scale, 1, 0.7f, 0.7f, 0f, 0f, 26f, 26f);
            SetColor(core, Kit.Fade(Color.white, new Color(1f, 0.55f, 0.25f), 0f, 0.2f));
            SetSize(core, Kit.Curve(0f, 0.5f, 0.15f, 1f, 1f, 0.2f));

            var sparks = Burst("Sparks", root, sparkMat, seed + 2, scale, 300, 0.4f, 1.3f, 40f, 150f, 0.2f, 0.55f);
            SetColor(sparks, Kit.Fade(new Color(1f, 0.95f, 0.8f), new Color(1f, 0.4f, 0.15f), 0f, 0.5f));
            Sphere(sparks, 1f * scale);
            Damp(sparks, 0.05f);
            var sr = sparks.GetComponent<ParticleSystemRenderer>();
            sr.renderMode = ParticleSystemRenderMode.Stretch;
            sr.velocityScale = 0.06f;
            sr.lengthScale = 2f;
            Trails(sparks, ribbonMat, 0.2f, 0.6f, Kit.Fade(new Color(1f, 0.9f, 0.6f), new Color(1f, 0.35f, 0.2f), 0f, 0.1f));

            var debrisMat = Kit.Solid(look);
            debrisMat.SetColor("_Tint", Color.Lerp(look.rock, look.rockDark, 0.4f));
            debrisMat.SetFloat("_TintAmount", 1f);
            var debris = Burst("Debris", root, debrisMat, seed + 3, scale, 26, 2.5f, 4f, 8f, 35f, 0.6f, 2.2f);
            var dmain = debris.main;
            dmain.startColor = new ParticleSystem.MinMaxGradient(look.rock, look.rockDark);
            dmain.startRotation3D = true;
            dmain.startRotationX = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            dmain.startRotationY = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            dmain.startRotationZ = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            var spin = debris.rotationOverLifetime;
            spin.enabled = true;
            spin.separateAxes = true;
            spin.x = new ParticleSystem.MinMaxCurve(-3f, 3f);
            spin.y = new ParticleSystem.MinMaxCurve(-3f, 3f);
            spin.z = new ParticleSystem.MinMaxCurve(-3f, 3f);
            Sphere(debris, 2f * scale);
            var dr = debris.GetComponent<ParticleSystemRenderer>();
            dr.renderMode = ParticleSystemRenderMode.Mesh;
            dr.mesh = Kit.Rock((int)seed, 2, look.rockDark, look.rock, look.sand);
            dr.alignment = ParticleSystemRenderSpace.Local;
            dr.shadowCastingMode = ShadowCastingMode.On;
            Trails(debris, ribbonMat, 0.7f, 1f, Kit.Fire());

            var smoke = Burst("Smoke", root, smokeMat, seed + 4, scale, 22, 2f, 3.5f, 3f, 10f, 8f, 16f);
            SetColor(smoke, Kit.Fade(new Color(0.32f, 0.22f, 0.38f), new Color(0.12f, 0.08f, 0.16f), 0.1f, 0.3f));
            SetSize(smoke, Kit.Curve(0f, 0.6f, 1f, 2f));
            Sphere(smoke, 3f * scale);
            var smain = smoke.main;
            smain.startColor = new Color(1f, 1f, 1f, 0.55f);
            Turbulence(smoke, 4f * scale, 0.25f);

            var embers = Burst("Embers", root, dot, seed + 5, scale, 60, 2f, 4f, 2f, 9f, 0.3f, 0.7f);
            SetColor(embers, Kit.Fade(new Color(1f, 0.7f, 0.3f), new Color(1f, 0.25f, 0.4f), 0f, 0.5f));
            Sphere(embers, 4f * scale);

            var ring = Burst("Shockwave", root, ringMat, seed + 6, scale, 1, 0.6f, 0.6f, 0f, 0f, 110f, 110f);
            SetColor(ring, Kit.Fade(new Color(0.7f, 0.95f, 1f), new Color(1f, 0.5f, 0.9f), 0f, 0.2f));
            SetSize(ring, Kit.Curve(0f, 0.04f, 1f, 1f));

            var ring2 = Burst("Shockwave 2", root, ringMat, seed + 8, scale, 1, 1.1f, 1.1f, 0f, 0f, 170f, 170f);
            SetColor(ring2, Kit.Fade(new Color(1f, 0.7f, 0.4f), new Color(0.6f, 0.3f, 0.9f), 0f, 0.15f));
            SetSize(ring2, Kit.Curve(0f, 0.02f, 1f, 1f));

            parts = new[] { flash, core, fire, sparks, debris, smoke, embers, ring, ring2 };
        }

        public void Play()
        {
            foreach (var p in parts) p.Play();
        }

        public void PlayAt(Vector3 position)
        {
            root.localPosition = position;
            foreach (var p in parts)
            {
                p.Clear();
                p.Play();
            }
        }

        public void Clear()
        {
            foreach (var p in parts) p.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        static ParticleSystem Burst(string name, Transform parent, Material mat, uint seed, float scale, int count,
            float lifeMin, float lifeMax, float speedMin, float speedMax, float sizeMin, float sizeMax)
        {
            speedMin *= scale; speedMax *= scale; sizeMin *= scale; sizeMax *= scale;
            var ps = Kit.System(name, parent, mat, seed);
            var main = ps.main;
            main.duration = 0.1f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(lifeMin, lifeMax);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speedMin, speedMax);
            main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
            var emission = ps.emission;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)count) });
            var shape = ps.shape;
            shape.enabled = false;
            return ps;
        }

        static void Sphere(ParticleSystem ps, float radius)
        {
            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = radius;
        }

        static void SetColor(ParticleSystem ps, Gradient g)
        {
            var c = ps.colorOverLifetime;
            c.enabled = true;
            c.color = g;
        }

        static void SetSize(ParticleSystem ps, AnimationCurve curve)
        {
            var s = ps.sizeOverLifetime;
            s.enabled = true;
            s.size = new ParticleSystem.MinMaxCurve(1f, curve);
        }

        static void Turbulence(ParticleSystem ps, float strength, float frequency)
        {
            var n = ps.noise;
            n.enabled = true;
            n.strength = strength;
            n.frequency = frequency;
            n.scrollSpeed = 0.6f;
            n.octaveCount = 2;
        }

        static void Trails(ParticleSystem ps, Material mat, float lifetime, float width, Gradient color)
        {
            var t = ps.trails;
            t.enabled = true;
            t.ratio = 1f;
            t.lifetime = lifetime;
            t.minVertexDistance = 0.5f;
            t.worldSpace = true;
            t.inheritParticleColor = false;
            t.colorOverTrail = color;
            t.widthOverTrail = new ParticleSystem.MinMaxCurve(width, Kit.Curve(0f, 1f, 1f, 0f));
            t.dieWithParticles = false;
            ps.GetComponent<ParticleSystemRenderer>().trailMaterial = mat;
        }

        static void Damp(ParticleSystem ps, float drag)
        {
            var limit = ps.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.drag = drag;
            limit.multiplyDragByParticleSize = false;
        }
    }
}
