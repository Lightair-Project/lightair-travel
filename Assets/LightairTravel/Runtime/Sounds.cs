using System.Collections.Generic;
using UnityEngine;
using static LightairTravel.Synth;

namespace LightairTravel
{
    public enum Sfx
    {
        Blaster, Pulse, Rail, RailCharge, BeamStart, BeamStop, MissileLaunch, Explosion, ExplosionFar,
        EnemyFire, ShieldHit, WarpIn, WarpCharge, WarpJump, WarpExit, Thruster, Boost, Banner, Passby,
    }

    public enum LoopSound { Engine, Beam, Tunnel, Reentry, Wind, BedSpace, BedHole, BedPlanet }

    /// <summary>
    /// Every sound, rendered from code following the sound brief (lightair-docs, Lightair
    /// Travel/docs/sound.md): effects built from an onset, a body, a thump and a tail; the
    /// blaster "pew" from dispersion (a click through a chain of all-passes, like a struck
    /// wire); sci-fi energy from FM, ring modulation, flanging and struck-metal resonances;
    /// explosions from crack, body, sub, debris and tail; Doppler fly-bys; and stereo beds in
    /// three layers (foundation, texture, distant events), slowly moving. All math; runs on a
    /// worker thread.
    /// </summary>
    public static class Sounds
    {
        public sealed class Bank
        {
            public readonly Dictionary<Sfx, List<float[]>> effects = new Dictionary<Sfx, List<float[]>>();
            public readonly Dictionary<LoopSound, float[][]> loops = new Dictionary<LoopSound, float[][]>();
        }

        /// <summary>Writes every sound in the bank as 16-bit WAV files (to audition them).</summary>
        public static void Export(Bank bank, string dir)
        {
            System.IO.Directory.CreateDirectory(dir);
            foreach (var kv in bank.effects)
                for (int i = 0; i < kv.Value.Count; i++)
                    Wav(System.IO.Path.Combine(dir, $"sfx-{kv.Key}-{i}.wav"), new[] { kv.Value[i] });
            foreach (var kv in bank.loops)
                Wav(System.IO.Path.Combine(dir, $"loop-{kv.Key}.wav"), kv.Value);
        }

        static void Wav(string path, float[][] channels)
        {
            int ch = channels.Length, n = channels[0].Length;
            using var w = new System.IO.BinaryWriter(System.IO.File.Create(path));
            int bytes = n * ch * 2;
            w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes);
            w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16); w.Write((short)1); w.Write((short)ch);
            w.Write(Rate); w.Write(Rate * 2 * ch); w.Write((short)(2 * ch)); w.Write((short)16);
            w.Write(System.Text.Encoding.ASCII.GetBytes("data")); w.Write(bytes);
            for (int i = 0; i < n; i++)
                for (int c = 0; c < ch; c++)
                    w.Write((short)Mathf.Clamp(Mathf.RoundToInt(channels[c][i] * 32767f), -32768, 32767));
        }

        /// <summary>Renders every sound, many at once on worker threads.</summary>
        public static Bank Render(int seed)
        {
            var bank = new Bank();
            var jobs = new List<(Sfx? sfx, LoopSound? loop, int channel, System.Func<float[]> make)>();
            void Add(Sfx s, System.Func<float[]> make) => jobs.Add((s, null, 0, make));
            void Loop(LoopSound l, int ch, System.Func<float[]> make) => jobs.Add((null, l, ch, make));

            for (int v = 0; v < 3; v++) { int k = v; Add(Sfx.Blaster, () => Blaster(1f + k * 0.06f, 0.66f + k * 0.04f, (uint)(11 + k))); }
            for (int v = 0; v < 2; v++) { int k = v; Add(Sfx.EnemyFire, () => EnemyFire(1f + k * 0.1f, (uint)(21 + k))); }
            Add(Sfx.Pulse, Pulse);
            Add(Sfx.RailCharge, RailCharge);
            Add(Sfx.Rail, Rail);
            Add(Sfx.BeamStart, BeamStart);
            Add(Sfx.BeamStop, BeamStop);
            Add(Sfx.MissileLaunch, () => Missile(81));
            Add(Sfx.MissileLaunch, () => Missile(82));
            for (int v = 0; v < 3; v++) { int k = v; Add(Sfx.Explosion, () => Explosion((uint)(31 + k), 1f - k * 0.1f, near: true)); }
            for (int v = 0; v < 2; v++) { int k = v; Add(Sfx.ExplosionFar, () => Explosion((uint)(36 + k), 1f, near: false)); }
            Add(Sfx.ShieldHit, ShieldHit);
            Add(Sfx.WarpIn, WarpIn);
            Add(Sfx.WarpCharge, WarpCharge);
            Add(Sfx.WarpJump, WarpJump);
            Add(Sfx.WarpExit, WarpExit);
            for (int v = 0; v < 2; v++) { int k = v; Add(Sfx.Thruster, () => Thruster((uint)(41 + k))); }
            Add(Sfx.Boost, Boost);
            Add(Sfx.Banner, Banner);
            for (int v = 0; v < 3; v++) { int k = v; Add(Sfx.Passby, () => Passby(140f + k * 35f, (uint)(51 + k))); }

            Loop(LoopSound.Engine, 0, Engine);
            Loop(LoopSound.Beam, 0, BeamLoop);
            Loop(LoopSound.Reentry, 0, Reentry);
            Loop(LoopSound.Tunnel, 0, () => Tunnel(141, 0.23f));
            Loop(LoopSound.Tunnel, 1, () => Tunnel(142, 0.29f));
            Loop(LoopSound.Wind, 0, () => Wind(181, 0f));
            Loop(LoopSound.Wind, 1, () => Wind(182, 1.7f));
            for (int c = 0; c < 2; c++)
            {
                int ch = c;
                Loop(LoopSound.BedSpace, ch, () => BedSpace((uint)seed, ch));
                Loop(LoopSound.BedHole, ch, () => BedHole((uint)seed + 7, ch));
                Loop(LoopSound.BedPlanet, ch, () => BedPlanet((uint)seed + 13, ch));
            }

            var results = new float[jobs.Count][];
            System.Threading.Tasks.Parallel.For(0, jobs.Count, i => results[i] = jobs[i].make());
            for (int i = 0; i < jobs.Count; i++)
            {
                var (sfx, loop, channel, _) = jobs[i];
                if (sfx.HasValue)
                {
                    if (!bank.effects.TryGetValue(sfx.Value, out var list)) bank.effects[sfx.Value] = list = new List<float[]>();
                    list.Add(results[i]);
                }
                else
                {
                    if (!bank.loops.TryGetValue(loop.Value, out var chans)) bank.loops[loop.Value] = chans = new float[channel + 1][];
                    if (chans.Length <= channel)
                    {
                        System.Array.Resize(ref chans, channel + 1);
                        bank.loops[loop.Value] = chans;
                    }
                    chans[channel] = results[i];
                }
            }
            return bank;
        }

        /// <summary>A short burst of noise (an onset).</summary>
        static void Crack(float[] b, float start, float length, float amp, float cutoff, uint seed)
        {
            Noise(b, start, length, Synth.Color.Pink, AD(0.0005f, length * 0.35f), amp, u => cutoff, seed);
            Click(b, start, amp * 0.6f);
        }

        /// <summary>The struck-wire "pew": a click dispersed into a falling chirp.</summary>
        static float[] Pew(float seconds, int stages, float coefficient, float lowCut = 0f)
        {
            var d = Buffer(seconds);
            Click(d, 0f, 1f);
            if (lowCut > 0f) HighPass(d, lowCut);
            Disperse(d, stages, coefficient);
            Normalize(d, 1f);
            return d;
        }

        // ---- Weapons --------------------------------------------------------------------------

        static float[] Blaster(float pitch, float spring, uint seed)
        {
            var b = Buffer(0.6f);
            Crack(b, 0f, 0.006f, 0.25f, 4500f, seed);                                  // onset
            var pew = Pew(0.35f, 80, spring);
            LowPass(pew, u => 4500f);                                                   // keep the sweep, lose the sizzle
            LowPass(pew, u => 4500f);
            Normalize(pew, 1f);
            Mix(b, pew, 0.001f, 0.55f);                                                 // body: the pew
            FM(b, 0f, 0.2f, Sweep(900f * pitch, 220f * pitch), 1.41f, u => 3f * (1f - u),  // body: energy
               AD(0.002f, 0.05f), 0.4f);
            Tone(b, 0f, 0.1f, Wave.Sine, Sweep(140f, 60f), AD(0.002f, 0.025f), 0.45f);  // thump
            LowPass(b, u => 6500f);
            Reverb(b, 0.18f, 0.7f, 0.4f);                                               // tail
            Warm(b, 1.2f);
            Normalize(b, 0.6f);
            return b;
        }

        static float[] EnemyFire(float pitch, uint seed)
        {
            var b = Buffer(0.7f);
            Crack(b, 0f, 0.006f, 0.3f, 4000f, seed);
            var body = Buffer(0.4f);
            FM(body, 0f, 0.3f, Sweep(600f * pitch, 200f * pitch), 0.78f, u => 4f * (1f - u), AD(0.003f, 0.07f), 0.8f);
            RingMod(body, u => 90f, 0.6f);                                              // alien edge
            Mix(b, body, 0f, 0.7f);
            Mix(b, Pew(0.25f, 50, 0.6f), 0.002f, 0.3f);
            LowPass(b, u => 5000f);
            Reverb(b, 0.22f, 0.9f, 0.5f);
            Normalize(b, 0.5f);
            return b;
        }

        static float[] Pulse()
        {
            var b = Buffer(1.4f);
            Noise(b, 0f, 0.02f, Synth.Color.Pink, AD(0.001f, 0.008f), 0.6f, u => 3000f, 51);    // onset: chunk
            var growl = Buffer(0.6f);
            FM(growl, 0f, 0.5f, Sweep(220f, 90f), 0.5f, u => 6f * (1f - u) * (1f - u), AD(0.003f, 0.15f), 0.8f);
            RingMod(growl, u => 37f, 0.5f);                                             // wobble
            Mix(b, growl, 0f, 0.8f);
            Tone(b, 0f, 0.6f, Wave.Sine, Sweep(70f, 35f), AD(0.003f, 0.18f), 0.9f);     // thump
            var wub = Pew(0.7f, 160, 0.86f);
            LowPass(wub, u => 700f);
            Normalize(wub, 1f);
            Mix(b, wub, 0.01f, 0.35f);                                                  // dispersed "wub"
            LowPass(b, u => 7000f);
            Reverb(b, 0.3f, 1.2f, 0.6f);
            Warm(b, 1.3f);
            Normalize(b, 0.7f);
            return b;
        }

        static float[] BeamStart()
        {
            var b = Buffer(0.8f);
            FM(b, 0f, 0.5f, Sweep(200f, 800f), 2.01f, u => 2f, Swell(0.15f, 0.2f, 0.15f), 0.4f);
            Grains(b, 0f, 0.4f, u => 120f * u, 0.004f, 0.012f, 1200f, 3500f, 0.18f, 61, noisy: true);
            Crack(b, 0.4f, 0.01f, 0.4f, 5000f, 62);
            LowPass(b, u => 7000f);
            Reverb(b, 0.3f, 1f, 0.5f);
            Normalize(b, 0.5f);
            return b;
        }

        public static float[] BeamLoop()
        {
            var b = Buffer(2.4f);
            foreach (var (f, a) in new[] { (98f, 0.35f), (98.3f, 0.25f), (147f, 0.2f), (196f, 0.15f), (294f, 0.08f) })
                Tone(b, 0f, 2.4f, Wave.Sine, u => f, t => 1f, a);                       // hum chord
            Grains(b, 0f, 2.4f, u => 45f, 0.004f, 0.014f, 1500f, 4000f, 0.22f, 63, noisy: true);   // crackle
            Tone(b, 0f, 2.4f, Wave.Sine, u => 1180f, t => 0.5f + 0.5f * Mathf.Sin(t * 9f), 0.04f, 6f, 0.01f); // shimmer
            Flange(b, 0.3f, 1f, 3f, 0.5f, 0.4f);
            LowPass(b, u => 7000f);
            b = Synth.Loop(b, 0.4f);
            Normalize(b, 0.5f);
            return b;
        }

        static float[] BeamStop()
        {
            var b = Buffer(0.9f);
            FM(b, 0f, 0.5f, Sweep(800f, 150f), 1.5f, u => 2.5f * (1f - u), AD(0.004f, 0.12f), 0.5f);
            Noise(b, 0f, 0.3f, Synth.Color.Pink, AD(0.004f, 0.06f), 0.25f, u => 3000f, 64);
            LowPass(b, u => 7000f);
            Reverb(b, 0.35f, 1.1f, 0.5f);
            Normalize(b, 0.45f);
            return b;
        }

        static float[] RailCharge()
        {
            var b = Buffer(0.6f);
            Tone(b, 0f, 0.55f, Wave.Sine, Sweep(300f, 2400f), Swell(0.45f, 0.05f, 0.05f), 0.35f);
            Tone(b, 0f, 0.55f, Wave.Sine, Sweep(300f * 2.756f, 2400f * 2.756f), Swell(0.45f, 0.05f, 0.05f), 0.06f);
            Grains(b, 0f, 0.5f, u => 30f + 200f * u, 0.003f, 0.01f, 1000f, 3000f, 0.08f, 65);
            LowPass(b, u => 8000f);
            Normalize(b, 0.4f);
            return b;
        }

        static float[] Rail()
        {
            var b = Buffer(2.4f);
            Crack(b, 0f, 0.008f, 0.7f, 7000f, 71);                                     // onset
            Mix(b, Pew(0.9f, 260, 0.82f), 0.001f, 0.6f);                              // long dispersion
            Modal(b, 0f, 410f, MetalRatios, new[] { 0.9f, 0.6f, 0.4f, 0.25f, 0.15f },   // struck metal
                new[] { 0.3f, 0.2f, 0.12f, 0.08f, 0.05f });
            FM(b, 0f, 0.15f, Sweep(2500f, 600f), 1f, u => 1.5f * (1f - u), AD(0.002f, 0.04f), 0.3f);
            LowPass(b, u => 9000f);
            Reverb(b, 0.38f, 1.5f, 0.5f);                                               // tail
            Normalize(b, 0.7f);
            return b;
        }

        static float[] Missile(uint seed)
        {
            var b = Buffer(1.8f);
            Tone(b, 0f, 0.2f, Wave.Sine, Sweep(90f, 50f), AD(0.002f, 0.06f), 0.7f);    // thunk
            Noise(b, 0f, 0.02f, Synth.Color.Pink, AD(0.001f, 0.008f), 0.4f, u => 1500f, seed);
            var ignition = Buffer(1.6f);
            Noise(ignition, 0f, 1.5f, Synth.Color.Pink, Swell(0.05f, 0.35f, 1f), 1f, null, seed + 1);
            BandPass(ignition, u => 400f + 2100f * Mathf.Sqrt(u), 2f);
            // Flutter: the rocket's burn isn't steady.
            var rng = new Unity.Mathematics.Random(seed * 3 + 1);
            float level = 1f;
            for (int i = 0; i < ignition.Length; i++)
            {
                if (i % (Rate / 33) == 0) level = rng.NextFloat(0.7f, 1f);
                ignition[i] *= level;
            }
            Mix(b, ignition, 0.03f, 0.8f);
            LowPass(b, u => 7000f);
            Reverb(b, 0.2f, 0.9f, 0.5f);
            Normalize(b, 0.6f);
            return b;
        }

        // ---- Hits and blasts ------------------------------------------------------------------

        static float[] Explosion(uint seed, float size, bool near)
        {
            var b = Buffer(4.5f);
            if (near) Crack(b, 0f, 0.015f, 1f, 6000f, seed);                            // crack
            Noise(b, 0f, 1.2f, Synth.Color.Pink, AD(0.004f, 0.35f * size), 0.9f,        // body
                u => near ? 300f + 3700f * Mathf.Pow(1f - u, 3f) : 200f + 1000f * Mathf.Pow(1f - u, 3f), seed + 1);
            Tone(b, 0f, 1.4f, Wave.Sine, Sweep(55f, 25f), AD(0.004f, 0.45f), near ? 1f : 0.6f);   // sub
            if (near)
            {
                Grains(b, 0.02f, 1.6f, u => 140f * (1f - u) * (1f - u), 0.004f, 0.02f, 800f, 4000f, 0.22f, seed + 2, noisy: true); // debris
                Grains(b, 0.05f, 1.5f, u => 9f * (1f - u), 0.05f, 0.2f, 1200f, 3500f, 0.05f, seed + 3);   // metal pings
            }
            Noise(b, 0.05f, 4f, Synth.Color.Brown, AD(0.05f, 1.2f * size), near ? 0.6f : 0.8f, u => 250f, seed + 4);   // tail
            LowPass(b, u => near ? 9000f : 2500f);
            Reverb(b, near ? 0.35f : 0.5f, 1.6f, 0.6f);
            Warm(b, 1.4f);
            Normalize(b, near ? 0.85f : 0.6f);
            return b;
        }

        static float[] ShieldHit()
        {
            var b = Buffer(1.2f);
            Grains(b, 0f, 0.06f, u => 300f, 0.002f, 0.006f, 1400f, 3500f, 0.25f, 91, noisy: true);   // crackle onset
            var field = Buffer(0.8f);
            FM(field, 0f, 0.7f, Sweep(520f, 300f), 1.4f, u => 4f * (1f - u), AD(0.004f, 0.2f), 0.7f);
            Flange(field, 0.8f, 2f, 4f, 0.6f, 0.5f);                                    // energy field
            Mix(b, field, 0.004f, 0.8f);
            Grains(b, 0.05f, 0.5f, u => 60f * (1f - u), 0.03f, 0.08f, 1500f, 3000f, 0.07f, 92);       // shimmer
            LowPass(b, u => 7000f);
            Reverb(b, 0.35f, 1.2f, 0.5f);
            Normalize(b, 0.55f);
            return b;
        }

        static float[] WarpIn()
        {
            var b = Buffer(1.6f);
            Noise(b, 0f, 0.42f, Synth.Color.Pink, Swell(0.38f, 0.02f, 0.02f), 0.5f, u => 200f + 3000f * u * u, 101);  // riser
            FM(b, 0.4f, 0.5f, Sweep(900f, 180f), 1.5f, u => 3f * (1f - u), AD(0.003f, 0.12f), 0.5f);              // bloop
            Grains(b, 0.4f, 0.7f, u => 50f * (1f - u), 0.03f, 0.09f, 1400f, 3200f, 0.06f, 102);                     // shimmer
            LowPass(b, u => 8000f);
            Reverb(b, 0.4f, 1.3f, 0.5f);
            Normalize(b, 0.5f);
            return b;
        }

        // ---- The jump -------------------------------------------------------------------------

        static float[] WarpCharge()
        {
            const float len = 2.6f;
            var b = Buffer(len);
            // Rising octave-stacked tones (a Shepard-like climb): each partial fades in at the
            // bottom and out at the top, so it keeps rising without getting shrill.
            for (int k = 0; k < 5; k++)
            {
                float f0 = 55f * Mathf.Pow(2f, k);
                Tone(b, 0f, 2.45f, Wave.Sine, u => f0 * Mathf.Pow(2f, 1.6f * u),
                    t =>
                    {
                        float oct = Mathf.Log(f0 * Mathf.Pow(2f, 1.6f * t / 2.45f) / 55f, 2f);
                        return Mathf.Exp(-Mathf.Pow((oct - 2.5f) / 1.4f, 2f)) * Mathf.Clamp01(t / 1.8f);
                    }, 0.3f);
            }
            var riser = Buffer(len);
            Noise(riser, 0f, 2.4f, Synth.Color.Pink, Swell(2.1f, 0.2f, 0.1f), 1f, null, 111);
            BandPass(riser, u => 300f + 2700f * u * u, 1.5f);
            Mix(b, riser, 0f, 0.4f);
            Tone(b, 0f, 2.45f, Wave.Sine, u => 41f, Swell(1.8f, 0.5f, 0.15f), 0.5f);   // sub swell
            double ph = 0;
            for (int i = 0; i < b.Length; i++)
            {
                float u = i / (float)b.Length;
                ph += (3f + 13f * u * u) / Rate;
                b[i] *= 0.75f + 0.25f * Mathf.Sin((float)(2.0 * System.Math.PI * ph));    // tremolo speeding up
            }
            // The world sucked in just before the jump: a reversed swell ending at 2.4 s.
            var suck = Buffer(0.6f);
            Noise(suck, 0f, 0.05f, Synth.Color.Pink, AD(0.001f, 0.02f), 1f, u => 4000f, 113);
            Reverb(suck, 0.8f, 1.4f, 0.4f);
            suck = Reverse(suck);
            Mix(b, suck, 2.4f - 0.6f, 0.35f);
            LowPass(b, u => 8000f);
            Normalize(b, 0.7f);
            return b;
        }

        static float[] WarpJump()
        {
            var b = Buffer(4.6f);
            Crack(b, 0f, 0.02f, 1f, 7000f, 121);                                        // onset
            var whoom = Buffer(1.6f);
            Noise(whoom, 0f, 0.06f, Synth.Color.Pink, AD(0.001f, 0.02f), 1f, null, 122);
            Disperse(whoom, 300, 0.9f);                                                 // huge dispersion
            Normalize(whoom, 1f);
            Mix(b, whoom, 0.002f, 0.7f);
            FM(b, 0f, 1f, Sweep(110f, 40f), 0.5f, u => 5f * (1f - u), AD(0.005f, 0.4f), 0.5f);   // growl
            Tone(b, 0f, 2.2f, Wave.Sine, Sweep(90f, 20f), AD(0.005f, 0.8f), 1f);        // sub drop
            Noise(b, 0.05f, 2.4f, Synth.Color.Pink, Swell(0.05f, 0.3f, 1.8f), 0.5f, u => 5000f * (1f - u) + 200f, 123);  // whoosh
            LowPass(b, u => 9000f);
            Reverb(b, 0.45f, 2f, 0.6f);                                                 // tail
            Warm(b, 1.3f);
            Normalize(b, 0.9f);
            return b;
        }

        static float[] WarpExit()
        {
            var b = Buffer(2.8f);
            var whoosh = Buffer(0.9f);
            Noise(whoosh, 0f, 0.6f, Synth.Color.Pink, AD(0.002f, 0.2f), 1f, u => 5000f * (1f - u) + 300f, 131);
            Reverb(whoosh, 0.6f, 1.4f, 0.5f);
            Mix(b, Reverse(whoosh), 0f, 0.6f);                                          // reverse whoosh into...
            Crack(b, 0.9f, 0.01f, 0.6f, 6000f, 132);
            Tone(b, 0.9f, 1.2f, Wave.Sine, Sweep(100f, 35f), AD(0.004f, 0.35f), 0.9f); // ...the thump
            Noise(b, 0.9f, 1.6f, Synth.Color.Pink, AD(0.01f, 0.6f), 0.25f, u => 2500f, 133);    // settling hiss
            LowPass(b, u => 8000f);
            Reverb(b, 0.4f, 1.5f, 0.6f);
            Normalize(b, 0.8f);
            return b;
        }

        static float[] Tunnel(uint seed, float rate)
        {
            var b = Buffer(6.5f);
            Noise(b, 0f, 6.5f, Synth.Color.Pink, t => 0.8f + 0.2f * Mathf.Sin(t * 2.1f + seed), 0.7f, u => 1800f, seed);   // roar
            Flange(b, rate, 1.5f, 5f, 0.6f, 0.6f);
            foreach (var (f, a) in new[] { (55f, 0.35f), (82.6f, 0.22f), (110.3f, 0.12f) })
                Tone(b, 0f, 6.5f, Wave.Sine, u => f + (seed % 2) * 0.2f, t => 1f, a);   // drone
            FM(b, 0f, 6.5f, u => 440f, 1.5f, u => 0.8f + 0.5f * Mathf.Sin(u * 20f), t => 1f, 0.04f);
            Grains(b, 0f, 6.5f, u => 25f, 0.02f, 0.06f, 2000f, 5000f, 0.05f, seed + 5);   // sparkle
            LowPass(b, u => 8000f);
            b = Synth.Loop(b, 1f);
            Normalize(b, 0.6f);
            return b;
        }

        // ---- Ships ----------------------------------------------------------------------------

        public static float[] Engine()
        {
            var b = Buffer(4.4f);
            Noise(b, 0f, 4.4f, Synth.Color.Brown, t => 1f, 0.6f, u => 90f, 151);        // sub rumble
            Tone(b, 0f, 4.4f, Wave.Sine, u => 41f, t => 1f, 0.3f);
            foreach (var (f, a) in new[] { (330f, 0.08f), (495f, 0.05f), (660f, 0.03f) })   // turbine whine
                Tone(b, 0f, 4.4f, Wave.Sine, u => f, t => 1f, a, 5f, 0.003f);
            var exhaust = Buffer(4.4f);
            Noise(exhaust, 0f, 4.4f, Synth.Color.Pink, t => 0.85f + 0.15f * Mathf.Sin(t * 2f * Mathf.PI * 11f), 1f, null, 152);
            BandPass(exhaust, u => 600f, 0.8f);
            Mix(b, exhaust, 0f, 0.25f);
            LowPass(b, u => 5000f);
            b = Synth.Loop(b, 0.6f);
            Normalize(b, 0.6f);
            return b;
        }

        /// <summary>A ship passing close: tone and noise band falling through the pass (Doppler), loudest in the middle.</summary>
        static float[] Passby(float f0, uint seed)
        {
            const float len = 1.6f, pass = 0.55f;
            var b = Buffer(len);
            System.Func<float, float> bell = t => Mathf.Exp(-Mathf.Pow((t - pass) / 0.2f, 2f));
            System.Func<float, float> doppler = u => 1f + 0.16f * -(float)System.Math.Tanh((u * len - pass) / 0.08f);
            Tone(b, 0f, len, Wave.Sine, u => f0 * doppler(u), bell, 0.4f, 7f, 0.004f);
            Tone(b, 0f, len, Wave.Sine, u => f0 * 2.01f * doppler(u), bell, 0.12f);
            var air = Buffer(len);
            Noise(air, 0f, len, Synth.Color.Pink, bell, 1f, null, seed);
            BandPass(air, u => 1400f * doppler(u) - 600f * u, 1.2f);
            Mix(b, air, 0f, 0.6f);
            LowPass(b, u => 7000f);
            Normalize(b, 0.6f);
            return b;
        }

        static float[] Thruster(uint seed)
        {
            var b = Buffer(0.4f);
            Click(b, 0f, 0.15f);                                                        // valve tick
            var psst = Buffer(0.35f);
            Noise(psst, 0f, 0.3f, Synth.Color.Pink, AD(0.002f, 0.05f), 1f, u => 6000f, seed);
            BandPass(psst, u => 1500f, 0.7f);
            Mix(b, psst, 0.002f, 0.8f);
            LowPass(b, u => 4500f);
            Normalize(b, 0.35f);
            return b;
        }

        static float[] Boost()
        {
            var b = Buffer(2.2f);
            Noise(b, 0f, 2f, Synth.Color.Pink, Swell(0.15f, 0.4f, 1.3f), 0.6f, u => 500f + 2000f * Mathf.Sin(u * Mathf.PI), 161);
            Tone(b, 0f, 2f, Wave.Sine, Sweep(330f, 660f), Swell(0.15f, 0.4f, 1.2f), 0.15f);    // whine rising
            Tone(b, 0f, 2f, Wave.Sine, Sweep(50f, 70f), Swell(0.15f, 0.4f, 1.2f), 0.4f);       // low swell
            Flange(b, 0.6f, 1f, 4f, 0.5f, 0.4f);
            LowPass(b, u => 7000f);
            Normalize(b, 0.6f);
            return b;
        }

        static float[] Banner()
        {
            var b = Buffer(1.8f);
            FM(b, 0f, 0.06f, u => 1200f, 2f, u => 1f, AD(0.002f, 0.03f), 0.3f);         // data chirps
            FM(b, 0.08f, 0.06f, u => 1600f, 2f, u => 1f, AD(0.002f, 0.03f), 0.25f);
            Tone(b, 0f, 1.6f, Wave.Sine, u => 82.4f, Swell(0.3f, 0.2f, 0.9f), 0.3f);     // low swell
            Tone(b, 0f, 1.6f, Wave.Sine, u => 123.5f, Swell(0.3f, 0.2f, 0.9f), 0.15f);
            Reverb(b, 0.4f, 1.3f, 0.5f);
            Normalize(b, 0.35f);
            return b;
        }

        public static float[] Reentry()
        {
            var b = Buffer(4f);
            Noise(b, 0f, 4f, Synth.Color.Brown, t => 1f, 0.8f, u => 700f, 171);
            var band = Buffer(4f);
            Noise(band, 0f, 4f, Synth.Color.Pink, t => 0.85f + 0.15f * Mathf.Sin(t * 2f * Mathf.PI * 7f), 1f, null, 172);
            BandPass(band, u => 400f, 1f);
            Mix(b, band, 0f, 0.4f);
            Grains(b, 0f, 4f, u => 60f, 0.003f, 0.012f, 800f, 2500f, 0.15f, 173, noisy: true);   // crackle
            LowPass(b, u => 4000f);
            Warm(b, 1.2f);
            b = Synth.Loop(b, 0.6f);
            Normalize(b, 0.6f);
            return b;
        }

        static float[] Wind(uint seed, float phase)
        {
            var b = Buffer(9f);
            Noise(b, 0f, 9f, Synth.Color.Pink, t => 0.55f + 0.45f * Mathf.Sin(t * 0.9f + phase) * Mathf.Sin(t * 0.37f + phase * 0.5f), 1f, null, seed);
            BandPass(b, u => 450f + 300f * Mathf.Sin(u * Mathf.PI * 2f * 2f + phase), 1.6f);
            LowPass(b, u => 3000f);
            b = Synth.Loop(b, 1.5f);
            Normalize(b, 0.5f);
            return b;
        }

        // ---- Atmospheric beds: foundation, texture, distant events; one channel per call ----------

        static float[] BedSpace(uint seed, int ch)
        {
            const float len = 46f;
            var b = Buffer(len);
            float det = ch == 0 ? -0.12f : 0.12f;
            foreach (var (f, a) in new[] { (55f, 0.3f), (82.4f, 0.18f), (110.2f, 0.1f), (164.8f, 0.04f) })     // foundation
                Tone(b, 0f, len, Wave.Sine, u => f + det, t => 0.6f + 0.4f * Mathf.Sin(t * 0.13f + f + ch), a);
            Noise(b, 0f, len, Synth.Color.Pink, t => 0.5f + 0.5f * Mathf.Sin(t * 0.21f + ch * 1.3f), 0.2f, u => 800f, seed + (uint)ch);   // air
            var rng = new Unity.Mathematics.Random(seed * 3 + 1);
            // Texture: distant metal creaking, each creak placed more left or right.
            for (int k = 0; k < 14; k++)
            {
                float at = rng.NextFloat(0.5f, len - 5f);
                float f0 = rng.NextFloat(90f, 300f);
                float pan = rng.NextFloat();
                float gain = ch == 0 ? 1f - pan : pan;
                Modal(b, at, f0, MetalRatios, new[] { 2.5f, 1.8f, 1.2f, 0.8f, 0.5f }, new[] { 0.03f, 0.02f, 0.012f, 0.008f, 0.005f }.Scale(gain), 0.02f);
            }
            // Faint telemetry blips.
            for (int k = 0; k < 7; k++)
            {
                float at = rng.NextFloat(1f, len - 2f);
                float f = rng.NextFloat(1500f, 2600f);
                float gain = ch == (k % 2) ? 1f : 0.4f;
                FM(b, at, 0.05f, u => f, 2f, u => 1f, AD(0.002f, 0.015f), 0.012f * gain);
                FM(b, at + 0.09f, 0.05f, u => f * 1.25f, 2f, u => 1f, AD(0.002f, 0.015f), 0.01f * gain);
            }
            // Rare far rumbles.
            for (int k = 0; k < 3; k++)
                Noise(b, rng.NextFloat(2f, len - 8f), 7f, Synth.Color.Brown, Swell(2f, 1f, 3.5f), 0.25f, u => 120f, seed + 50 + (uint)k);
            LowPass(b, u => 6000f);
            Reverb(b, 0.5f, 1.8f, 0.6f);
            b = Synth.Loop(b, 6f);
            Normalize(b, 0.5f);
            return b;
        }

        static float[] BedHole(uint seed, int ch)
        {
            const float len = 46f;
            var b = Buffer(len);
            Tone(b, 0f, len, Wave.Sine, u => 30.9f, t => 0.6f + 0.4f * Mathf.Sin(t * 2.5f), 0.6f);                 // pulsing sub
            FM(b, 0f, len, u => 61.7f + (ch == 0 ? -0.1f : 0.1f), 1.414f, u => 0.6f + 0.4f * Mathf.Sin(u * 6f + ch), t => 1f, 0.25f);  // eerie drone
            var rng = new Unity.Mathematics.Random(seed * 5 + 2 + (uint)ch);
            Grains(b, 0f, len, u => 0.6f, 0.8f, 2.5f, 120f, 600f, 0.05f, seed + 9 + (uint)ch);                     // stretched grains
            // Deep groans: dispersed low thumps (space-time straining).
            for (int k = 0; k < 6; k++)
            {
                var groan = Buffer(2f);
                Noise(groan, 0f, 0.15f, Synth.Color.Brown, AD(0.005f, 0.05f), 1f, u => 200f, seed + 30 + (uint)k);
                Disperse(groan, 160, 0.88f);
                Normalize(groan, 1f);
                float pan = rng.NextFloat();
                Mix(b, groan, rng.NextFloat(1f, len - 4f), 0.3f * (ch == 0 ? 1f - pan : pan));
            }
            LowPass(b, u => 3000f);
            Reverb(b, 0.6f, 2f, 0.7f);
            b = Synth.Loop(b, 6f);
            Normalize(b, 0.55f);
            return b;
        }

        static float[] BedPlanet(uint seed, int ch)
        {
            const float len = 46f;
            var b = Wind(seed + (uint)ch, ch * 1.7f);                                    // wind, 9 s loop...
            var bed = Buffer(len);
            for (int i = 0; i < bed.Length; i++) bed[i] = b[i % b.Length] * 0.6f;        // ...tiled
            foreach (var (f, a) in new[] { (73.4f, 0.12f), (110f, 0.09f), (146.8f, 0.06f), (220f, 0.03f) })      // warm pad
                FM(bed, 0f, len, u => f + (ch == 0 ? -0.08f : 0.08f), 1f, u => 0.3f + 0.2f * Mathf.Sin(u * 5f + f), t => 0.6f + 0.4f * Mathf.Sin(t * 0.11f + f * 0.1f), a);
            var rng = new Unity.Mathematics.Random(seed * 7 + 3);
            for (int k = 0; k < 3; k++)                                                  // distant thunder
                Noise(bed, rng.NextFloat(2f, len - 8f), 6f, Synth.Color.Brown, Swell(0.3f, 0.5f, 4f), 0.3f, u => 150f, seed + 60 + (uint)k);
            for (int k = 0; k < 8; k++)                                                  // far-off alien calls
            {
                float at = rng.NextFloat(1f, len - 2f);
                float f = rng.NextFloat(500f, 900f);
                float gain = ch == (k % 2) ? 1f : 0.35f;
                FM(bed, at, 0.25f, Sweep(f, f * 1.5f), 2.5f, u => 1.5f, AD(0.02f, 0.08f), 0.02f * gain);
                FM(bed, at + 0.35f, 0.2f, Sweep(f * 1.4f, f), 2.5f, u => 1.5f, AD(0.02f, 0.06f), 0.015f * gain);
            }
            LowPass(bed, u => 5000f);
            Reverb(bed, 0.45f, 1.6f, 0.6f);
            bed = Synth.Loop(bed, 6f);
            Normalize(bed, 0.5f);
            return bed;
        }

        static float[] Scale(this float[] a, float k)
        {
            var r = new float[a.Length];
            for (int i = 0; i < a.Length; i++) r[i] = a[i] * k;
            return r;
        }
    }
}
