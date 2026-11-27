using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Random = Unity.Mathematics.Random;

namespace LightairTravel
{
    public enum Weapon { Blaster, Pulse, Beam, Missiles, Rail }

    /// <summary>
    /// Everything that draws the fighting and outlives a single leg: bolts and beams (drawn each
    /// frame, no objects), missiles' smoke and flame, muzzle flashes, impact sparks, enemy
    /// warp-in flashes, the rail gun's spiral, a pool of explosions and the ship's shield.
    /// </summary>
    public sealed class Arsenal
    {
        public static Arsenal Instance { get; private set; }

        public Vector3 CameraPosition;
        readonly Mesh strip;
        readonly Material beam;
        readonly Mesh missileMesh;
        readonly Material missileMat;
        readonly List<MaterialPropertyBlock> blocks = new List<MaterialPropertyBlock>();
        int used;
        readonly ParticleSystem muzzle, sparks, smoke, flame, warpIn, helix;
        readonly Explosion[] explosions = new Explosion[8];
        int nextExplosion;
        readonly Material shieldMat;
        readonly Transform shield;
        readonly Transform ship;

        static readonly int CoreId = Shader.PropertyToID("_Core");
        static readonly int GlowId = Shader.PropertyToID("_Glow");
        static readonly int IntensityId = Shader.PropertyToID("_Intensity");
        static readonly int LengthId = Shader.PropertyToID("_Length");
        static readonly int PhaseId = Shader.PropertyToID("_Phase");

        public Arsenal(Transform root, Transform shipRoot, TravelLook look)
        {
            Instance = this;
            ship = shipRoot;
            strip = new Mesh { name = "Strip" };
            strip.vertices = new[] { new Vector3(0, -1, 0), new Vector3(1, -1, 0), new Vector3(0, 1, 0), new Vector3(1, 1, 0) };
            strip.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
            strip.triangles = new[] { 0, 2, 1, 1, 2, 3 };
            strip.bounds = new Bounds(new Vector3(0.5f, 0, 0), new Vector3(1, 2, 2));
            beam = new Material(Kit.Load("TravelBeam")) { name = "Beam" };

            var mb = new MeshBuilder();
            mb.Centre = Vector3.zero;
            var tip = new Vector3(0, 0, 1.6f);
            var tail = new Vector3(0, 0, -1.2f);
            Vector3[] ring = { new Vector3(0.22f, 0, 0), new Vector3(0, 0.22f, 0), new Vector3(-0.22f, 0, 0), new Vector3(0, -0.22f, 0) };
            for (int i = 0; i < 4; i++)
            {
                mb.Tri(tip, ring[i], ring[(i + 1) % 4], new Color(1f, 0.85f, 0.6f));
                mb.Tri(tail, ring[(i + 1) % 4], ring[i], new Color(1f, 0.5f, 0.2f));
            }
            missileMesh = Mesh(mb, "Missile");
            missileMat = Kit.Glow(Color.white, 3f);

            var holder = new GameObject("Arsenal").transform;
            holder.SetParent(root, false);
            muzzle = Effect("Muzzle flashes", holder, Kit.Particle(Kit.Shape.Dot, true, 3.5f), 801);
            sparks = Effect("Impact sparks", holder, Kit.Particle(Kit.Shape.Spark, true, 3f), 802);
            var sr = sparks.GetComponent<ParticleSystemRenderer>();
            sr.renderMode = ParticleSystemRenderMode.Stretch;
            sr.velocityScale = 0.04f;
            var sl = sparks.limitVelocityOverLifetime;
            sl.enabled = true;
            sl.drag = 2f;
            sl.multiplyDragByParticleSize = false;
            smoke = Effect("Missile smoke", holder, Kit.Particle(Kit.Shape.Dot, false, 1f), 803);
            var sz = smoke.sizeOverLifetime;
            sz.enabled = true;
            sz.size = new ParticleSystem.MinMaxCurve(1f, Kit.Curve(0f, 0.4f, 1f, 2.2f));
            var sc = smoke.colorOverLifetime;
            sc.enabled = true;
            sc.color = Kit.Fade(Color.white, Color.white, 0.05f, 0.3f);
            var sn = smoke.noise;
            sn.enabled = true;
            sn.strength = 2f;
            sn.frequency = 0.5f;
            flame = Effect("Missile flame", holder, Kit.Particle(Kit.Shape.Dot, true, 3f), 804);
            var fc = flame.colorOverLifetime;
            fc.enabled = true;
            fc.color = Kit.Fade(new Color(1f, 0.95f, 0.8f), new Color(1f, 0.35f, 0.15f), 0f, 0.3f);
            warpIn = Effect("Enemy warp-in", holder, Kit.Particle(Kit.Shape.Ring, true, 3f), 805);
            var ws = warpIn.sizeOverLifetime;
            ws.enabled = true;
            ws.size = new ParticleSystem.MinMaxCurve(1f, Kit.Curve(0f, 0.1f, 0.3f, 1f, 1f, 0.2f));
            helix = Effect("Rail spiral", holder, Kit.Particle(Kit.Shape.Dot, true, 3f), 806);
            var hc = helix.colorOverLifetime;
            hc.enabled = true;
            hc.color = Kit.Fade(new Color(0.8f, 1f, 0.85f), new Color(0.2f, 1f, 0.5f), 0f, 0.3f);

            for (int i = 0; i < explosions.Length; i++)
                explosions[i] = new Explosion(holder, Vector3.zero, look, (uint)(900 + i * 11), 1.6f);

            var shieldGo = new GameObject("Shield");
            shieldGo.transform.SetParent(shipRoot, false);
            shieldGo.transform.localScale = new Vector3(7f, 3.8f, 8.5f);
            shieldGo.AddComponent<MeshFilter>().sharedMesh = PlanetMesher.Sphere(1f, 16);
            shieldMat = new Material(Kit.Load("TravelShield")) { name = "Shield" };
            var smr = shieldGo.AddComponent<MeshRenderer>();
            smr.sharedMaterial = shieldMat;
            smr.shadowCastingMode = ShadowCastingMode.Off;
            shieldGo.GetComponent<MeshFilter>().sharedMesh.RecalculateNormals();
            shield = shieldGo.transform;
        }

        static Mesh Mesh(MeshBuilder b, string name)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(b.Verts);
            mesh.SetColors(b.Colors);
            var idx = new int[b.Verts.Count];
            for (int i = 0; i < idx.Length; i++) idx[i] = i;
            mesh.SetTriangles(idx, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        static ParticleSystem Effect(string name, Transform parent, Material mat, uint seed)
        {
            var ps = Kit.System(name, parent, mat, seed);
            var main = ps.main;
            main.loop = true;
            main.maxParticles = 6000;
            var shape = ps.shape;
            shape.enabled = false;
            ps.Play();
            return ps;
        }

        public void BeginFrame() => used = 0;

        /// <summary>A glowing strip from `a` to `b`, `width` across, turned to face the camera.</summary>
        public void Strip(Vector3 a, Vector3 b, float width, Color core, Color glow, float intensity, float phase)
        {
            var axis = b - a;
            float length = axis.magnitude;
            if (length < 0.01f || intensity <= 0f) return;
            var mid = (a + b) * 0.5f;
            var side = Vector3.Cross(axis, CameraPosition - mid);
            if (side.sqrMagnitude < 1e-8f) side = Vector3.Cross(axis, Vector3.up);
            side = side.normalized * width;
            var normal = Vector3.Cross(axis, side).normalized;
            var m = new Matrix4x4(
                new Vector4(axis.x, axis.y, axis.z, 0f),
                new Vector4(side.x, side.y, side.z, 0f),
                new Vector4(normal.x, normal.y, normal.z, 0f),
                new Vector4(a.x, a.y, a.z, 1f));

            if (used == blocks.Count) blocks.Add(new MaterialPropertyBlock());
            var block = blocks[used++];
            block.SetColor(CoreId, core);
            block.SetColor(GlowId, glow);
            block.SetFloat(IntensityId, intensity);
            block.SetFloat(LengthId, length);
            block.SetFloat(PhaseId, phase);
            var rp = new RenderParams(beam) { matProps = block, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
            Graphics.RenderMesh(rp, strip, 0, m);
        }

        public void Missile(Vector3 position, Vector3 forward, float time, Random rng)
        {
            var rp = new RenderParams(missileMat) { shadowCastingMode = ShadowCastingMode.Off };
            Graphics.RenderMesh(rp, missileMesh, 0, Matrix4x4.TRS(position, Quaternion.LookRotation(forward), Vector3.one * 1.4f));
            var back = position - forward * 2f;
            flame.Emit(new ParticleSystem.EmitParams
            {
                position = back, velocity = -forward * 25f, startSize = rng.NextFloat(1.2f, 2f), startLifetime = 0.12f,
                startColor = Color.white,
            }, 1);
            smoke.Emit(new ParticleSystem.EmitParams
            {
                position = back, velocity = (Vector3)rng.NextFloat3Direction() * 1.5f, startSize = rng.NextFloat(1.6f, 2.6f),
                startLifetime = rng.NextFloat(1.2f, 2f), startColor = new Color(0.85f, 0.8f, 0.9f, 0.5f),
            }, 1);
        }

        public void Muzzle(Vector3 at, Color color, float size)
        {
            muzzle.Emit(new ParticleSystem.EmitParams { position = at, velocity = Vector3.zero, startSize = size, startLifetime = 0.07f, startColor = color }, 1);
        }

        public void Sparks(Vector3 at, Vector3 normal, Color color, int count, ref Random rng, float speed = 60f)
        {
            for (int i = 0; i < count; i++)
            {
                var dir = ((Vector3)rng.NextFloat3Direction() + normal * 0.8f).normalized;
                sparks.Emit(new ParticleSystem.EmitParams
                {
                    position = at, velocity = dir * rng.NextFloat(0.3f, 1f) * speed, startSize = rng.NextFloat(0.15f, 0.4f),
                    startLifetime = rng.NextFloat(0.2f, 0.55f), startColor = color,
                }, 1);
            }
        }

        public void WarpIn(Vector3 at, float size)
        {
            warpIn.Emit(new ParticleSystem.EmitParams { position = at, startSize = size, startLifetime = 0.45f, startColor = new Color(1f, 0.4f, 0.35f) }, 1);
            muzzle.Emit(new ParticleSystem.EmitParams { position = at, startSize = size * 0.6f, startLifetime = 0.2f, startColor = new Color(1f, 0.55f, 0.5f) }, 1);
        }

        public void Spiral(Vector3 a, Vector3 b, ref Random rng)
        {
            var axis = b - a;
            var dir = axis.normalized;
            var right = Vector3.Cross(dir, Vector3.up).normalized;
            if (right.sqrMagnitude < 0.01f) right = Vector3.Cross(dir, Vector3.right).normalized;
            var up = Vector3.Cross(right, dir);
            int count = Mathf.Clamp((int)(axis.magnitude / 2f), 20, 300);
            for (int i = 0; i < count; i++)
            {
                float k = i / (float)count;
                float turn = k * axis.magnitude * 0.25f;
                var radial = right * Mathf.Cos(turn) + up * Mathf.Sin(turn);
                helix.Emit(new ParticleSystem.EmitParams
                {
                    position = a + axis * k + radial * 1.2f, velocity = radial * rng.NextFloat(2f, 6f),
                    startSize = rng.NextFloat(0.3f, 0.6f), startLifetime = rng.NextFloat(0.4f, 0.9f), startColor = Color.white,
                }, 1);
            }
        }

        public void Explode(Vector3 at)
        {
            var e = explosions[nextExplosion];
            nextExplosion = (nextExplosion + 1) % explosions.Length;
            e.PlayAt(at);
        }

        /// <summary>Lights the shield up; `from` is where the hit came from (world).</summary>
        public void Shield(float intensity, Vector3 from)
        {
            shieldMat.SetFloat("_Intensity", intensity);
            if (intensity > 0f)
                shieldMat.SetVector("_Impact", shield.InverseTransformDirection((from - ship.position).normalized));
        }

        public void Clear()
        {
            foreach (var ps in new[] { muzzle, sparks, smoke, flame, warpIn, helix }) ps.Clear();
            foreach (var e in explosions) e.Clear();
        }
    }

    /// <summary>
    /// The fighting during one leg, all scheduled from the leg's seed: enemy groups warp in
    /// (head-on, crossing, or fleeing ahead), weave, shoot back, and are shot down one by one
    /// with one weapon per fight. Everything is a function of the leg's time.
    /// </summary>
    public sealed class Combat
    {
        enum Pattern { HeadOn, Cross, Flee }

        sealed class Enemy
        {
            public int type;            // 0 fighter, 1 gunship
            public Pattern pattern;
            public float appear, die;
            public float x0, y0, a0, side, phase;
            public Weapon weapon;
            public int killer;          // 0 the player, 1 or 2 a wingman
            public Transform tf;
            public TrailRenderer[] trails;
            public float[] returnFire;  // times it shoots at the ship
            public bool[] returnHits;
            public Vector3[] returnMiss;
            public bool visible, dead;
        }

        readonly Leg leg;
        readonly List<Enemy> enemies = new List<Enemy>();
        readonly List<float> deaths = new List<float>();
        float last = float.NegativeInfinity;
        readonly int seed;

        static readonly Color EnemyBolt = new Color(1f, 0.25f, 0.2f);

        public Combat(Leg leg, int seed, Transform root, TravelLook look, IList<(float from, float to)> windows)
        {
            this.leg = leg;
            this.seed = seed;
            var rng = new Random(PlanetShape.Hash(seed, 300));
            var fighter = EnemyMesh(0);
            var gunship = EnemyMesh(1);
            var hullMat = Kit.Solid(look, specular: 0.6f);
            hullMat.SetColor("_RimColor", new Color(1f, 0.35f, 0.3f));
            var eyeMat = Kit.Glow(new Color(1f, 0.15f, 0.1f), 10f, fresnel: 1f, pulse: 0.2f);
            var trailMat = Kit.Particle(Kit.Shape.Ribbon, true, 1.8f);

            Weapon lastWeapon = (Weapon)rng.NextInt(5);
            foreach (var (from, to) in windows)
            {
                for (float t = from + rng.NextFloat(0f, 2f); t < to - 4f; t += rng.NextFloat(6f, 9.5f))
                {
                    Weapon weapon;
                    do weapon = (Weapon)rng.NextInt(5); while (weapon == lastWeapon);
                    lastWeapon = weapon;
                    var pattern = (Pattern)rng.NextInt(3);
                    Debug.Log($"Lightair Travel: leg {leg.Index} fight at {t:0.0} s: {weapon}");
                    int count = weapon == Weapon.Beam || weapon == Weapon.Rail ? rng.NextInt(2, 4) : rng.NextInt(2, 5);
                    float side = rng.NextBool() ? 1f : -1f;
                    float kill = t + (pattern == Pattern.Flee ? 2.2f : 1.7f);
                    for (int k = 0; k < count; k++)
                    {
                        var e = new Enemy
                        {
                            type = k == 0 && rng.NextFloat() < 0.35f ? 1 : 0,
                            pattern = pattern,
                            appear = t + k * rng.NextFloat(0.05f, 0.25f),
                            side = side,
                            phase = rng.NextFloat(0f, 6.28f),
                            weapon = weapon,
                            x0 = rng.NextFloat(-30f, 30f) + (k - count * 0.5f) * 24f,
                            y0 = rng.NextFloat(-10f, 25f),
                            a0 = rng.NextFloat(130f, 220f),
                        };
                        e.die = kill;
                        e.killer = (weapon == Weapon.Blaster || weapon == Weapon.Pulse) && rng.NextFloat() < 0.4f ? 1 + rng.NextInt(2) : 0;
                        kill += weapon == Weapon.Pulse ? rng.NextFloat(0.9f, 1.3f) : rng.NextFloat(0.55f, 0.95f);
                        e.die = Mathf.Max(e.die, e.appear + 1.2f);

                        // Return fire: a few red bolts, most missing, some splashing on the shield.
                        int shots = pattern == Pattern.Flee ? 0 : rng.NextInt(1, 4);
                        e.returnFire = new float[shots];
                        e.returnHits = new bool[shots];
                        e.returnMiss = new Vector3[shots];
                        for (int i = 0; i < shots; i++)
                        {
                            e.returnFire[i] = e.appear + 0.5f + i * rng.NextFloat(0.25f, 0.45f);
                            e.returnHits[i] = rng.NextFloat() < 0.35f;
                            e.returnMiss[i] = (Vector3)rng.NextFloat3Direction() * rng.NextFloat(10f, 22f);
                        }

                        var go = Kit.Make($"Enemy {enemies.Count}");
                        go.transform.SetParent(root, false);
                        go.AddComponent<MeshFilter>().sharedMesh = e.type == 0 ? fighter : gunship;
                        var mr = go.AddComponent<MeshRenderer>();
                        mr.sharedMaterials = new[] { hullMat, eyeMat };
                        e.trails = new TrailRenderer[2];
                        for (int j = 0; j < 2; j++)
                        {
                            var tgo = Kit.Make("Trail");
                            tgo.transform.SetParent(go.transform, false);
                            tgo.transform.localPosition = new Vector3((j == 0 ? -1f : 1f) * (e.type == 0 ? 1.1f : 3.5f), 0f, e.type == 0 ? -3f : -6f);
                            var tr = tgo.AddComponent<TrailRenderer>();
                            tr.sharedMaterial = trailMat;
                            tr.time = 0.6f;
                            tr.minVertexDistance = 0.5f;
                            tr.widthCurve = Kit.Curve(0f, e.type == 0 ? 0.9f : 1.8f, 1f, 0f);
                            tr.colorGradient = Kit.Fade(new Color(1f, 0.45f, 0.3f), new Color(0.8f, 0.1f, 0.4f), 0f, 0.2f);
                            tr.shadowCastingMode = ShadowCastingMode.Off;
                            e.trails[j] = tr;
                        }
                        go.SetActive(false);
                        e.tf = go.transform;
                        enemies.Add(e);
                        deaths.Add(e.die);
                    }
                }
            }
        }

        // ---- Motion -----------------------------------------------------------------------

        Vector3 Relative(Enemy e, float t)
        {
            float tau = t - e.appear;
            switch (e.pattern)
            {
                case Pattern.HeadOn:
                    return new Vector3(e.x0 + 25f * Mathf.Sin(1.3f * tau + e.phase), e.y0 + 12f * Mathf.Sin(0.9f * tau + e.phase), 60f + 460f * Mathf.Exp(-tau * 200f / 460f));
                case Pattern.Cross:
                    return new Vector3(e.side * (-260f + 150f * tau) + e.x0 * 0.3f, e.y0 + 10f * Mathf.Sin(1.7f * tau + e.phase), e.a0);
                default:
                    return new Vector3(e.x0 + 40f * Mathf.Sin(0.8f * tau + e.phase), e.y0 + 18f * Mathf.Sin(1.1f * tau + e.phase), 60f + 180f * Mathf.Exp(-tau * 60f / 180f));
            }
        }

        Vector3 Position(Enemy e, float t)
        {
            var f = leg.Frame(t);
            var r = Relative(e, t);
            return f.position + f.Right * r.x + f.Up * r.y + f.Forward * r.z;
        }

        Quaternion Rotation(Enemy e, float t)
        {
            var f = leg.Frame(t);
            var r0 = Relative(e, t - 0.05f);
            var r1 = Relative(e, t + 0.05f);
            var rel = (r1 - r0) / 0.1f;
            Vector3 facing = e.pattern switch
            {
                Pattern.HeadOn => -f.Forward,
                Pattern.Cross => f.Right * e.side,
                _ => f.Forward,
            };
            var lateral = f.Right * rel.x + f.Up * rel.y;
            var dir = (facing * 200f + lateral * (e.pattern == Pattern.Cross ? 0.2f : 1f)).normalized;
            float bank = Mathf.Clamp(-Vector3.Dot(lateral, Vector3.Cross(f.Up, dir)) * 0.012f, -0.9f, 0.9f);
            return Quaternion.LookRotation(dir, f.Up) * Quaternion.AngleAxis(bank * Mathf.Rad2Deg, Vector3.forward);
        }

        // ---- Each frame -------------------------------------------------------------------

        /// <summary>
        /// Where the fight is: the enemies in play, each fading in and out of the weighting so
        /// the point moves smoothly. `weight` 0 means no fight now.
        /// </summary>
        public Vector3 Focus(float t, out float weight)
        {
            var sum = Vector3.zero;
            weight = 0f;
            foreach (var e in enemies)
            {
                if (t < e.appear || t > e.die + 0.6f) continue;
                float w = Mathf.SmoothStep(0f, 1f, (t - e.appear) / 0.4f) * (1f - Mathf.SmoothStep(0f, 1f, (t - e.die) / 0.6f));
                sum += Position(e, t) * w;
                weight += w;
            }
            return weight > 1e-4f ? sum / weight : Vector3.zero;
        }

        /// <summary>Whether a fight is on (first appearance to just after the last kill), for the camera.</summary>
        public bool InFight(float t)
        {
            foreach (var e in enemies)
                if (t >= e.appear - 0.3f && t <= e.die + 0.8f) return true;
            return false;
        }

        /// <summary>The weapon of the fight on now, if any.</summary>
        public string WeaponName(float t)
        {
            foreach (var e in enemies)
                if (t >= e.appear - 0.3f && t <= e.die + 0.8f) return e.weapon.ToString();
            return null;
        }

        /// <summary>Enemies in play now (for the cockpit display's brackets).</summary>
        public void Targets(float t, List<Vector3> into)
        {
            foreach (var e in enemies)
                if (t >= e.appear && t < e.die) into.Add(Position(e, t));
        }

        public float ShieldGlow { get; private set; }

        public float Exposure(float t)
        {
            float x = 0f;
            foreach (float d in deaths) x += Journey.Pulse(t, d, 0.22f) * 0.5f;
            return x;
        }

        bool beamOn;

        public void Update(float t)
        {
            var arsenal = Arsenal.Instance;
            var audio = AudioDirector.Instance;
            beamOn = false;
            if (t < last) Reset();
            float shieldGlow = 0f;
            Vector3 shieldFrom = Vector3.zero;
            var ship = leg.Ship(t);

            for (int i = 0; i < enemies.Count; i++)
            {
                var e = enemies[i];
                // Nothing to do outside this enemy's fight.
                if (t < e.appear - 0.05f || t > e.die + 2f)
                {
                    if (e.visible) { e.visible = false; e.tf.gameObject.SetActive(false); }
                    continue;
                }
                bool alive = t >= e.appear && t < e.die;
                if (alive != e.visible)
                {
                    e.visible = alive;
                    e.tf.gameObject.SetActive(alive);
                    if (alive) foreach (var tr in e.trails) tr.Clear();
                }
                var rng = new Random(PlanetShape.Hash(seed, 1000 + i * 31 + Mathf.FloorToInt(t * 60f)));
                if (Crossed(e.appear, t))
                {
                    arsenal.WarpIn(Position(e, e.appear), e.type == 0 ? 30f : 60f);
                    audio?.Play(Sfx.WarpIn, Position(e, e.appear));
                }
                if (alive) audio?.Track(1000 + i, Position(e, t), Time.unscaledDeltaTime);
                else audio?.Forget(1000 + i);
                if (alive)
                {
                    float grow = Mathf.Clamp01((t - e.appear) / 0.3f);
                    e.tf.localScale = Vector3.one * grow * 2.3f;
                    e.tf.SetPositionAndRotation(Position(e, t), Rotation(e, t));
                }
                if (Crossed(e.die, t))
                {
                    arsenal.Explode(Position(e, e.die));
                    audio?.Play(Sfx.Explosion, Position(e, e.die), 1f, e.type == 0 ? 1.05f : 0.85f);
                }

                PlayerFire(e, t, ship, ref rng);

                // Return fire.
                for (int k = 0; k < e.returnFire.Length; k++)
                {
                    float fire = e.returnFire[k];
                    if (fire >= e.die) continue;
                    var from = Position(e, fire) + Rotation(e, fire) * Vector3.forward * 4f;
                    float travel = Vector3.Distance(from, leg.Ship(fire + 0.4f).position) / 650f;
                    float arrive = fire + travel;
                    var target = leg.Ship(arrive).position + (e.returnHits[k] ? Vector3.zero : e.returnMiss[k]);
                    if (Crossed(fire, t))
                    {
                        arsenal.Muzzle(from, EnemyBolt, 4f);
                        audio?.Play(Sfx.EnemyFire, from);
                    }
                    if (t >= fire && t <= arrive + (e.returnHits[k] ? 0f : 0.4f))
                    {
                        float k0 = (t - fire) / travel;
                        var dir = (target - from).normalized;
                        var head = from + (target - from) * k0;
                        if (e.returnHits[k] && Vector3.Distance(head, target) < 9f) head = target - dir * 9f;
                        arsenal.Strip(head - dir * 10f, head, 0.9f, new Color(4f, 2f, 1.6f), EnemyBolt * 2.5f, 1f, t);
                    }
                    if (e.returnHits[k])
                    {
                        shieldGlow += Journey.Pulse(t, arrive, 0.3f) * 0.9f;
                        if (Mathf.Abs(t - arrive) < 0.5f) shieldFrom = from;
                        if (Crossed(arrive, t))
                        {
                            arsenal.Sparks(target - (target - from).normalized * 9f, -(target - from).normalized, new Color(0.5f, 0.9f, 1f), 14, ref rng, 40f);
                            audio?.Play(Sfx.ShieldHit);
                        }
                    }
                }
            }
            arsenal.Shield(shieldGlow, shieldFrom);
            ShieldGlow = shieldGlow;
            audio?.SetLoop(LoopSound.Beam, beamOn ? 1f : 0f);
            last = t;
        }

        bool Crossed(float at, float t) => last < at && t >= at;

        void Reset()
        {
            foreach (var e in enemies)
            {
                e.visible = false;
                e.tf.gameObject.SetActive(false);
            }
            last = float.NegativeInfinity;
        }

        Vector3 Gun(Pose ship, int i) => ship.position + ship.rotation * Ship.Guns[i];

        /// <summary>The player's weapon at work on enemy `e`, ending with the kill at `e.die`.</summary>
        void PlayerFire(Enemy e, float t, Pose ship, ref Random rng)
        {
            var arsenal = Arsenal.Instance;
            switch (e.weapon)
            {
                case Weapon.Blaster:
                {
                    // Twin blasters: a stream of alternating bolts; the last few connect.
                    var core = new Color(3f, 4f, 4f);
                    var glow = new Color(0.3f, 1.6f, 2.4f);
                    for (int j = 0; j < 12; j++)
                    {
                        float fire = e.die - 1.15f + j * 0.09f;
                        Bolt(e, t, fire, j % 2, j >= 7, 1100f, 14f, 0.9f, core, glow, 3f, j, ref rng);
                    }
                    break;
                }
                case Weapon.Pulse:
                {
                    // Heavy pulse cannon: few, fat, slow bolts.
                    var core = new Color(4f, 3f, 4f);
                    var glow = new Color(2.6f, 0.5f, 2.2f);
                    for (int j = 0; j < 4; j++)
                    {
                        float fire = e.die - 1.3f + j * 0.28f;
                        Bolt(e, t, fire, j % 2, j >= 2, 700f, 18f, 2.6f, core, glow, 6f, j, ref rng);
                    }
                    break;
                }
                case Weapon.Beam:
                {
                    // A continuous beam from the nose, sweeping onto the target, then burning it.
                    float start = e.die - 1.1f;
                    if (Crossed(start, t)) AudioDirector.Instance?.Play(Sfx.BeamStart, ship.position);
                    if (Crossed(e.die, t)) AudioDirector.Instance?.Play(Sfx.BeamStop, ship.position);
                    if (t >= start && t < e.die)
                    {
                        float k = (t - start) / 1.1f;
                        var nose = ship.position + ship.Forward * 6.5f;
                        var miss = (Vector3)new Random(PlanetShape.Hash(seed, 77 + Mathf.RoundToInt(e.die * 100f))).NextFloat3Direction() * 30f;
                        var aim = Position(e, t) + miss * Mathf.Max(0f, 1f - k / 0.35f);
                        float width = Mathf.Lerp(0.6f, 2.2f, Mathf.Clamp01(k * 3f));
                        arsenal.Strip(nose, aim, width, new Color(5f, 4.5f, 3.5f), new Color(2.8f, 1.2f, 0.5f), 1f, t);
                        beamOn = true;
                        arsenal.Muzzle(nose, new Color(1f, 0.85f, 0.5f), 3f + 1.5f * Mathf.Sin(t * 50f));
                        if (k > 0.35f) arsenal.Sparks(aim, (nose - aim).normalized, new Color(1f, 0.8f, 0.4f), 3, ref rng, 90f);
                    }
                    break;
                }
                case Weapon.Missiles:
                {
                    // Two missiles swing out from under the wings and curve in.
                    for (int j = 0; j < 2; j++)
                    {
                        float launch = e.die - 1.7f + j * 0.15f;
                        if (t < launch || t >= e.die) continue;
                        var at = leg.Ship(launch);
                        float sideSign = j == 0 ? -1f : 1f;
                        var p0 = at.position + at.rotation * new Vector3(2.2f * sideSign, -0.8f, 0f);
                        var p1 = p0 + at.Right * 40f * sideSign - at.Up * 12f + at.Forward * 50f;
                        var p3 = Position(e, e.die);
                        var p2 = p3 + (p1 - p3).normalized * 120f + at.Up * 20f;
                        float u = (t - launch) / (e.die - launch);
                        u = u * u * (3f - 2f * u) * 0.35f + u * 0.65f;
                        var pos = Bezier(p0, p1, p2, p3, u);
                        var dir = (Bezier(p0, p1, p2, p3, Mathf.Min(1f, u + 0.01f)) - pos).normalized;
                        arsenal.Missile(pos, dir.sqrMagnitude > 0f ? dir : at.Forward, t, rng);
                        if (Crossed(launch, t))
                        {
                            arsenal.Muzzle(p0, new Color(1f, 0.7f, 0.4f), 3f);
                            AudioDirector.Instance?.Play(Sfx.MissileLaunch, p0);
                        }
                    }
                    break;
                }
                case Weapon.Rail:
                {
                    // Rail gun: an instant line of light and a spiral left hanging in the air.
                    float fire = e.die - 0.04f;
                    if (Crossed(fire - 0.55f, t)) AudioDirector.Instance?.Play(Sfx.RailCharge, ship.position);
                    var nose = ship.position + ship.Forward * 6.5f;
                    var target = Position(e, e.die);
                    if (Crossed(fire, t))
                    {
                        arsenal.Spiral(nose, target, ref rng);
                        arsenal.Muzzle(nose, new Color(0.7f, 1f, 0.8f), 6f);
                        AudioDirector.Instance?.Play(Sfx.Rail, nose);
                    }
                    if (t >= fire && t < fire + 0.35f)
                    {
                        float fade = 1f - (t - fire) / 0.35f;
                        var from = leg.Ship(fire).position + leg.Ship(fire).Forward * 6.5f;
                        arsenal.Strip(from, target, 1.3f * fade + 0.2f, new Color(4f, 5f, 4.5f), new Color(0.5f, 2.6f, 1.2f), fade, t);
                    }
                    // A short charge glow at the nose first.
                    if (t >= fire - 0.5f && t < fire)
                        arsenal.Muzzle(nose, new Color(0.6f, 1f, 0.7f), 1f + 4f * (t - (fire - 0.5f)) / 0.5f);
                    break;
                }
            }
        }

        // One bolt from gun `gun` fired at `fire`; it hits the enemy or flies past it.
        void Bolt(Enemy e, float t, float fire, int gun, bool hit, float speed, float length, float width,
            Color core, Color glow, float flash, int index, ref Random rng)
        {
            if (fire < e.appear || t < fire || t > fire + 2f) return;
            var arsenal = Arsenal.Instance;
            var shooter = e.killer == 0 ? leg.Ship(fire) : leg.Wingman(e.killer - 1, fire);
            var from = Gun(shooter, gun);
            float travel = Vector3.Distance(from, Position(e, fire + 0.3f)) / speed;
            float arrive = fire + travel;
            var miss = hit ? Vector3.zero : (Vector3)new Random(PlanetShape.Hash(seed, 500 + index + Mathf.RoundToInt(e.die * 100f))).NextFloat3Direction() * 14f;
            var target = Position(e, arrive) + miss;
            if (Crossed(fire, t))
            {
                arsenal.Muzzle(from, glow * 0.4f, flash);
                AudioDirector.Instance?.Play(width > 2f ? Sfx.Pulse : Sfx.Blaster, from, 1f, 1f + 0.04f * (index % 3));
            }
            float end = hit ? arrive : arrive + 0.5f;
            if (t >= fire && t <= end)
            {
                float k = (t - fire) / travel;
                var dir = (target - from).normalized;
                var head = from + (target - from) * k;
                arsenal.Strip(head - dir * Mathf.Min(length, (head - from).magnitude), head, width, core, glow, 1f, t + index);
            }
            if (hit && Crossed(arrive, t))
                arsenal.Sparks(target, (from - target).normalized, Color.Lerp(Color.white, glow * 0.3f, 0.5f), 16, ref rng, 70f);
        }

        static Vector3 Bezier(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float u)
        {
            float v = 1f - u;
            return v * v * v * a + 3f * v * v * u * b + 3f * v * u * u * c + u * u * u * d;
        }

        // ---- Enemy ships ------------------------------------------------------------------

        static readonly Color Hull = new Color(0.55f, 0.5f, 0.62f);
        static readonly Color Plate = new Color(0.85f, 0.3f, 0.35f);
        static readonly Color Edge = new Color(0.85f, 0.55f, 0.3f);
        static readonly Color Eye = new Color(1f, 0.25f, 0.2f);

        /// <summary>0: a fighter (~9 long, forked wings, one red eye). 1: a gunship (~24 wide, flat, three eyes, a fin).</summary>
        static Mesh EnemyMesh(int type)
        {
            var hull = new MeshBuilder();
            var glow = new MeshBuilder();
            if (type == 0)
            {
                hull.Centre = new Vector3(0, 0, -0.5f);
                Diamond(hull, new Vector3(0, 0, 4.5f), new Vector3(0, 0, -3.5f), 1.1f, 0.8f, Hull, Plate);
                for (int s = -1; s <= 1; s += 2)
                {
                    hull.Centre = new Vector3(2.5f * s, 0, -0.5f);
                    // Forward-swept prong wings.
                    var root0 = new Vector3(0.8f * s, 0, -2.2f);
                    var root1 = new Vector3(0.8f * s, 0, 0.2f);
                    var tip0 = new Vector3(4.2f * s, -0.4f, 2.6f);
                    var tip1 = new Vector3(4.6f * s, -0.4f, 1.6f);
                    Slab(hull, root0, root1, tip0, tip1, 0.18f, Hull, Edge);
                }
                glow.Centre = new Vector3(0, 0.3f, 3f);
                Box(glow, new Vector3(0, 0.35f, 3.2f), new Vector3(0.7f, 0.3f, 0.5f), Eye);
                glow.Centre = new Vector3(0, 0, -3f);
                Box(glow, new Vector3(-0.5f, 0, -3.5f), new Vector3(0.4f, 0.4f, 0.2f), new Color(1f, 0.5f, 0.3f));
                Box(glow, new Vector3(0.5f, 0, -3.5f), new Vector3(0.4f, 0.4f, 0.2f), new Color(1f, 0.5f, 0.3f));
            }
            else
            {
                hull.Centre = new Vector3(0, 0, 0);
                // A flat manta: wide diamond body.
                var nose = new Vector3(0, 0, 9f);
                var tail = new Vector3(0, 0, -7f);
                var left = new Vector3(-12f, -0.5f, -3f);
                var right = new Vector3(12f, -0.5f, -3f);
                var top = new Vector3(0, 2.2f, 0f);
                var bottom = new Vector3(0, -1.6f, 0f);
                hull.Tri(nose, right, top, Hull); hull.Tri(nose, top, left, Hull);
                hull.Tri(tail, top, right, Plate); hull.Tri(tail, left, top, Plate);
                hull.Tri(nose, bottom, right, Hull); hull.Tri(nose, left, bottom, Hull);
                hull.Tri(tail, right, bottom, Hull); hull.Tri(tail, bottom, left, Hull);
                hull.Centre = new Vector3(0, 2.5f, -3f);
                Slab(hull, new Vector3(0, 1.8f, 1f), new Vector3(0, 1.8f, -4f), new Vector3(0, 5f, -5.5f), new Vector3(0, 5f, -3.5f), 0.2f, Plate, Edge);
                glow.Centre = new Vector3(0, 0.8f, 6f);
                for (int i = -1; i <= 1; i++)
                    Box(glow, new Vector3(i * 1.4f, 0.8f, 6.2f - Mathf.Abs(i) * 1.2f), new Vector3(0.6f, 0.35f, 0.5f), Eye);
                glow.Centre = new Vector3(0, 0, -6f);
                Box(glow, new Vector3(-3.5f, -0.2f, -5f), new Vector3(1.4f, 0.5f, 0.3f), new Color(1f, 0.5f, 0.3f));
                Box(glow, new Vector3(3.5f, -0.2f, -5f), new Vector3(1.4f, 0.5f, 0.3f), new Color(1f, 0.5f, 0.3f));
            }

            var mesh = new Mesh { name = type == 0 ? "Fighter" : "Gunship" };
            var verts = new List<Vector3>(hull.Verts); verts.AddRange(glow.Verts);
            var colors = new List<Color>(hull.Colors); colors.AddRange(glow.Colors);
            mesh.SetVertices(verts);
            mesh.SetColors(colors);
            mesh.subMeshCount = 2;
            var a = new int[hull.Verts.Count];
            for (int i = 0; i < a.Length; i++) a[i] = i;
            var b = new int[glow.Verts.Count];
            for (int i = 0; i < b.Length; i++) b[i] = hull.Verts.Count + i;
            mesh.SetTriangles(a, 0);
            mesh.SetTriangles(b, 1);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        static void Diamond(MeshBuilder b, Vector3 front, Vector3 back, float w, float h, Color top, Color bottom)
        {
            var mid = (front + back) * 0.5f + Vector3.forward * 0.5f;
            var l = mid + Vector3.left * w;
            var r = mid + Vector3.right * w;
            var u = mid + Vector3.up * h;
            var d = mid + Vector3.down * h * 0.7f;
            b.Tri(front, r, u, top); b.Tri(front, u, l, top);
            b.Tri(front, d, r, bottom); b.Tri(front, l, d, bottom);
            b.Tri(back, u, r, top); b.Tri(back, l, u, top);
            b.Tri(back, r, d, bottom); b.Tri(back, d, l, bottom);
        }

        static void Slab(MeshBuilder b, Vector3 r0, Vector3 r1, Vector3 t0, Vector3 t1, float thick, Color face, Color edge)
        {
            var n = Vector3.Cross(r1 - r0, t0 - r0).normalized * thick;
            b.Quad(r0 + n, r1 + n, t1 + n, t0 + n, face);
            b.Quad(r0 - n, t0 - n, t1 - n, r1 - n, face);
            b.Quad(r1 + n, r1 - n, t1 - n, t1 + n, edge);
            b.Quad(t0 + n, t0 - n, r0 - n, r0 + n, edge);
            b.Quad(t1 + n, t1 - n, t0 - n, t0 + n, edge);
        }

        static void Box(MeshBuilder b, Vector3 c, Vector3 size, Color color)
        {
            var h = size * 0.5f;
            var keep = b.Centre;
            b.Centre = c;
            Vector3 V(float x, float y, float z) => c + new Vector3(x * h.x, y * h.y, z * h.z);
            b.Quad(V(-1, 1, -1), V(-1, 1, 1), V(1, 1, 1), V(1, 1, -1), color);
            b.Quad(V(-1, -1, 1), V(-1, -1, -1), V(1, -1, -1), V(1, -1, 1), color);
            b.Quad(V(-1, -1, 1), V(-1, 1, 1), V(-1, 1, -1), V(-1, -1, -1), color);
            b.Quad(V(1, -1, -1), V(1, 1, -1), V(1, 1, 1), V(1, -1, 1), color);
            b.Quad(V(-1, -1, -1), V(-1, 1, -1), V(1, 1, -1), V(1, -1, -1), color);
            b.Quad(V(1, -1, 1), V(1, 1, 1), V(-1, 1, 1), V(-1, -1, 1), color);
            b.Centre = keep;
        }
    }
}
