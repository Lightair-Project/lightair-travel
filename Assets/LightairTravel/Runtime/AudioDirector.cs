using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace LightairTravel
{
    /// <summary>
    /// Plays the synthesized sounds (see the sound brief): one-shots from a pool of voices,
    /// each panned, quietened and darkened by its distance from the camera (far explosions use
    /// their own far version); loops (engine, beam, tunnel, re-entry, wind) faded to targets;
    /// the atmospheric bed of the current place, crossfaded when the place changes; beds and
    /// engine ducked under big moments; and Doppler whooshes when ships pass close to the
    /// camera. Silent in lockstep runs (game time isn't real time there).
    /// </summary>
    public sealed class AudioDirector
    {
        public static AudioDirector Instance { get; private set; }

        sealed class Voice
        {
            public AudioSource source;
            public AudioLowPassFilter filter;
        }

        readonly Dictionary<Sfx, AudioClip[]> clips = new Dictionary<Sfx, AudioClip[]>();
        readonly Dictionary<LoopSound, AudioSource> loops = new Dictionary<LoopSound, AudioSource>();
        readonly Dictionary<LoopSound, (float volume, float pitch)> targets = new Dictionary<LoopSound, (float, float)>();
        readonly Voice[] pool = new Voice[32];
        readonly Dictionary<Sfx, int> played = new Dictionary<Sfx, int>();
        readonly Dictionary<int, (float distance, float closing, float lastPass)> tracked = new Dictionary<int, (float, float, float)>();
        readonly Transform listener;
        int next;
        float duck;      // 0..1: how far the beds and engine are pushed down right now
        float clock;

        static readonly Dictionary<LoopSound, float> LoopLevel = new Dictionary<LoopSound, float>
        {
            [LoopSound.Engine] = 0.45f, [LoopSound.Beam] = 0.5f, [LoopSound.Tunnel] = 0.7f, [LoopSound.Reentry] = 0.6f,
            [LoopSound.Wind] = 0.5f, [LoopSound.BedSpace] = 0.75f, [LoopSound.BedHole] = 0.8f, [LoopSound.BedPlanet] = 0.7f,
        };

        static readonly Dictionary<Sfx, float> Level = new Dictionary<Sfx, float>
        {
            [Sfx.Blaster] = 0.45f, [Sfx.Pulse] = 0.65f, [Sfx.Rail] = 0.75f, [Sfx.RailCharge] = 0.4f, [Sfx.BeamStart] = 0.5f,
            [Sfx.BeamStop] = 0.45f, [Sfx.MissileLaunch] = 0.6f, [Sfx.Explosion] = 0.85f, [Sfx.ExplosionFar] = 0.7f,
            [Sfx.EnemyFire] = 0.45f, [Sfx.ShieldHit] = 0.6f, [Sfx.WarpIn] = 0.5f, [Sfx.WarpCharge] = 0.8f, [Sfx.WarpJump] = 1f,
            [Sfx.WarpExit] = 0.85f, [Sfx.Thruster] = 0.45f, [Sfx.Boost] = 0.6f, [Sfx.Banner] = 0.5f, [Sfx.Passby] = 0.7f,
        };

        // How far each sound pushes the beds and engine down when it plays.
        static readonly Dictionary<Sfx, float> Ducks = new Dictionary<Sfx, float>
        {
            [Sfx.Explosion] = 0.45f, [Sfx.WarpJump] = 0.7f, [Sfx.WarpExit] = 0.5f, [Sfx.Rail] = 0.3f, [Sfx.Pulse] = 0.2f,
        };

        /// <summary>Renders every sound (on worker threads, waiting for them) and sets up the players.</summary>
        public AudioDirector(GameObject host, int seed, string exportDir = null)
        {
            Instance = this;
            listener = host.transform;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var bank = Task.Run(() => Sounds.Render(seed)).Result;
            Debug.Log($"Lightair Travel: sounds rendered in {watch.ElapsedMilliseconds} ms");
            if (exportDir != null) Sounds.Export(bank, exportDir);

            foreach (var kv in bank.effects)
            {
                var list = new AudioClip[kv.Value.Count];
                for (int i = 0; i < list.Length; i++) list[i] = Synth.ToClip($"{kv.Key} {i}", kv.Value[i]);
                clips[kv.Key] = list;
            }
            foreach (var kv in bank.loops)
            {
                var src = host.AddComponent<AudioSource>();
                src.clip = kv.Value.Length == 2
                    ? Synth.ToClip(kv.Key.ToString(), kv.Value[0], kv.Value[1])
                    : Synth.ToClip(kv.Key.ToString(), kv.Value[0]);
                src.loop = true;
                src.volume = 0f;
                src.playOnAwake = false;
                src.Play();
                loops[kv.Key] = src;
                targets[kv.Key] = (0f, 1f);
            }
            // Each voice on its own object, so it can have its own distance filter.
            for (int i = 0; i < pool.Length; i++)
            {
                var go = new GameObject($"Voice {i}");
                go.transform.SetParent(host.transform, false);
                var v = new Voice { source = go.AddComponent<AudioSource>(), filter = go.AddComponent<AudioLowPassFilter>() };
                v.source.playOnAwake = false;
                v.filter.lowpassResonanceQ = 0.9f;
                pool[i] = v;
            }
            AudioListener.volume = 0.85f;
        }

        /// <summary>A one-shot at a place in the world (null: right here, centred).</summary>
        public void Play(Sfx sfx, Vector3? at = null, float volume = 1f, float pitch = 1f)
        {
            float dist = 0f, pan = 0f;
            if (at.HasValue)
            {
                var d = at.Value - listener.position;
                dist = d.magnitude;
                pan = Mathf.Clamp(Vector3.Dot(d / Mathf.Max(dist, 0.01f), listener.right) * 0.85f, -0.85f, 0.85f);
            }
            if (sfx == Sfx.Explosion && dist > 600f) sfx = Sfx.ExplosionFar;
            if (!clips.TryGetValue(sfx, out var list)) return;

            played.TryGetValue(sfx, out int n);
            played[sfx] = n + 1;
            var voice = pool[next];
            next = (next + 1) % pool.Length;
            // Small changes on every play, so repeats don't grate.
            float vary = 1f + 0.035f * Mathf.Sin(n * 2.399f);
            voice.source.clip = list[n % list.Length];
            voice.source.panStereo = pan;
            voice.source.pitch = pitch * vary;
            voice.source.volume = volume * Level[sfx] / (1f + dist / 220f);
            // Distance darkens: highs go first.
            voice.filter.cutoffFrequency = Mathf.Lerp(16000f, 1400f, Mathf.Clamp01(dist / 1500f));
            voice.source.Play();

            if (Ducks.TryGetValue(sfx, out float depth))
                duck = Mathf.Max(duck, depth / (1f + dist / 400f));
        }

        public void SetLoop(LoopSound loop, float volume, float pitch = 1f) => targets[loop] = (Mathf.Clamp01(volume), pitch);

        /// <summary>The atmospheric bed for a kind of place.</summary>
        public void SetBed(LegKind kind)
        {
            SetLoop(LoopSound.BedSpace, kind == LegKind.Belt ? 1f : 0f);
            SetLoop(LoopSound.BedHole, kind == LegKind.Hole ? 1f : 0f);
            SetLoop(LoopSound.BedPlanet, kind == LegKind.Planet ? 1f : 0f);
        }

        /// <summary>
        /// Something that moves (a ship): when it passes close to the camera and starts moving
        /// away, a Doppler whoosh plays, pitched by how fast it went past.
        /// </summary>
        public void Track(int id, Vector3 position, float dt)
        {
            if (dt <= 0f) return;
            float distance = Vector3.Distance(position, listener.position);
            if (tracked.TryGetValue(id, out var was))
            {
                float closing = (was.distance - distance) / dt;
                if (was.closing > 25f && closing <= 0f && distance < 70f && clock - was.lastPass > 1.5f)
                {
                    float speed = Mathf.Clamp(was.closing / 120f, 0.75f, 1.35f);
                    Play(Sfx.Passby, position, Mathf.Clamp01(1.4f - distance / 70f), speed);
                    was.lastPass = clock;
                }
                tracked[id] = (distance, closing, was.lastPass);
            }
            else tracked[id] = (distance, 0f, -10f);
        }

        public void Forget(int id) => tracked.Remove(id);

        public void Update(float dt)
        {
            clock += dt;
            duck = Mathf.MoveTowards(duck, 0f, dt / 1.2f);
            foreach (var kv in loops)
            {
                var (volume, pitch) = targets[kv.Key];
                bool bed = kv.Key >= LoopSound.BedSpace;
                bool ducked = bed || kv.Key == LoopSound.Engine || kv.Key == LoopSound.Wind;
                float target = volume * LoopLevel[kv.Key] * (ducked ? 1f - duck : 1f);
                float rate = bed ? 0.35f : 6f;   // beds crossfade over a few seconds, the rest follow quickly
                var src = kv.Value;
                src.volume = Mathf.MoveTowards(src.volume, target, (ducked && target < src.volume ? 8f : rate) * dt);
                src.pitch = Mathf.Lerp(src.pitch, pitch, 1f - Mathf.Exp(-dt * 4f));
            }
        }
    }
}
