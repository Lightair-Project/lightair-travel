using System;
using UnityEngine;

namespace LightairTravel
{
    /// <summary>
    /// A tiny offline synthesizer: every sound in Lightair Travel is rendered from code into PCM
    /// buffers (48 kHz mono) with these blocks. Pure math, safe on worker threads; only
    /// `ToClip` touches Unity.
    /// </summary>
    public static class Synth
    {
        public const int Rate = 48000;

        public static float[] Buffer(float seconds) => new float[Mathf.CeilToInt(seconds * Rate)];

        /// <summary>Exponential sweep from a to b over [0, 1].</summary>
        public static Func<float, float> Sweep(float a, float b) => u => a * Mathf.Pow(b / a, Mathf.Clamp01(u));

        /// <summary>Attack/decay envelope: linear rise over `attack` s, then exp decay with time constant `decay` s.</summary>
        public static Func<float, float> AD(float attack, float decay) =>
            t => t < attack ? t / Mathf.Max(attack, 1e-4f) : Mathf.Exp(-(t - attack) / Mathf.Max(decay, 1e-4f));

        /// <summary>Rise, hold, fall (seconds), for swells.</summary>
        public static Func<float, float> Swell(float rise, float hold, float fall) =>
            t => t < rise ? Mathf.SmoothStep(0f, 1f, t / rise)
               : t < rise + hold ? 1f
               : Mathf.SmoothStep(1f, 0f, (t - rise - hold) / Mathf.Max(fall, 1e-4f));

        public enum Wave { Sine, Saw, Square, Triangle }

        static float Osc(Wave w, double phase)
        {
            double p = phase - Math.Floor(phase);
            switch (w)
            {
                case Wave.Saw: return (float)(2.0 * p - 1.0);
                case Wave.Square: return p < 0.5 ? 1f : -1f;
                case Wave.Triangle: return (float)(4.0 * Math.Abs(p - 0.5) - 1.0);
                default: return (float)Math.Sin(2.0 * Math.PI * p);
            }
        }

        /// <summary>Adds a tone from `start` for `duration` s; `freq` and `env` take the time since its start (s).</summary>
        public static void Tone(float[] buf, float start, float duration, Wave wave, Func<float, float> freq, Func<float, float> env, float amp,
            float vibratoHz = 0f, float vibratoDepth = 0f)
        {
            int s0 = Mathf.Max(0, (int)(start * Rate));
            int n = Mathf.Min(buf.Length - s0, (int)(duration * Rate));
            double phase = 0.0;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                float u = t / duration;
                float f = freq(u);
                if (vibratoDepth > 0f) f *= 1f + vibratoDepth * Mathf.Sin(2f * Mathf.PI * vibratoHz * t);
                phase += f / Rate;
                buf[s0 + i] += Osc(wave, phase) * env(t) * amp;
            }
        }

        /// <summary>FM: a sine carrier modulated by a sine at `ratio` times its frequency, with index `index(u)`.</summary>
        public static void FM(float[] buf, float start, float duration, Func<float, float> freq, float ratio, Func<float, float> index,
            Func<float, float> env, float amp)
        {
            int s0 = Mathf.Max(0, (int)(start * Rate));
            int n = Mathf.Min(buf.Length - s0, (int)(duration * Rate));
            double pc = 0.0, pm = 0.0;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                float u = t / duration;
                float f = freq(u);
                pm += f * ratio / Rate;
                pc += f / Rate;
                float mod = (float)Math.Sin(2.0 * Math.PI * pm) * index(u);
                buf[s0 + i] += (float)Math.Sin(2.0 * Math.PI * pc + mod) * env(t) * amp;
            }
        }

        public enum Color { White, Pink, Brown }

        /// <summary>Adds noise, optionally low-passed by `cutoff(u)` (Hz; null = none).</summary>
        public static void Noise(float[] buf, float start, float duration, Color color, Func<float, float> env, float amp,
            Func<float, float> cutoff, uint seed)
        {
            var rng = new Unity.Mathematics.Random(seed == 0 ? 1u : seed);
            int s0 = Mathf.Max(0, (int)(start * Rate));
            int n = Mathf.Min(buf.Length - s0, (int)(duration * Rate));
            float b0 = 0, b1 = 0, b2 = 0, brown = 0, lp = 0;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                float u = t / duration;
                float w = rng.NextFloat(-1f, 1f);
                float x;
                switch (color)
                {
                    case Color.Pink:
                        b0 = 0.99765f * b0 + w * 0.099046f;
                        b1 = 0.963f * b1 + w * 0.2965164f;
                        b2 = 0.57f * b2 + w * 1.0526913f;
                        x = (b0 + b1 + b2 + w * 0.1848f) * 0.25f;
                        break;
                    case Color.Brown:
                        brown = (brown + 0.02f * w) / 1.02f;
                        x = brown * 3.5f;
                        break;
                    default:
                        x = w;
                        break;
                }
                if (cutoff != null)
                {
                    float a = 1f - Mathf.Exp(-2f * Mathf.PI * cutoff(u) / Rate);
                    lp += a * (x - lp);
                    x = lp;
                }
                buf[s0 + i] += x * env(t) * amp;
            }
        }

        /// <summary>A resonant band-pass (state-variable filter) over the whole buffer, centre `centre(u)` Hz.</summary>
        public static void BandPass(float[] buf, Func<float, float> centre, float q)
        {
            float low = 0, band = 0;
            for (int i = 0; i < buf.Length; i++)
            {
                float u = i / (float)buf.Length;
                float f = 2f * Mathf.Sin(Mathf.PI * Mathf.Min(centre(u), Rate / 6f) / Rate);
                low += f * band;
                float high = buf[i] - low - band / q;
                band += f * high;
                buf[i] = band;
            }
        }

        public static void LowPass(float[] buf, Func<float, float> cutoff)
        {
            float lp = 0;
            for (int i = 0; i < buf.Length; i++)
            {
                float u = i / (float)buf.Length;
                float a = 1f - Mathf.Exp(-2f * Mathf.PI * cutoff(u) / Rate);
                lp += a * (buf[i] - lp);
                buf[i] = lp;
            }
        }

        public static void HighPass(float[] buf, float cutoff)
        {
            float lp = 0;
            float a = 1f - Mathf.Exp(-2f * Mathf.PI * cutoff / Rate);
            for (int i = 0; i < buf.Length; i++)
            {
                lp += a * (buf[i] - lp);
                buf[i] -= lp;
            }
        }

        public static void Drive(float[] buf, float drive)
        {
            float norm = 1f / (float)Math.Tanh(drive);
            for (int i = 0; i < buf.Length; i++) buf[i] = (float)Math.Tanh(buf[i] * drive) * norm;
        }

        /// <summary>A small room/space reverb: four feedback combs into two all-passes, mixed in.</summary>
        public static void Reverb(float[] buf, float mix, float size, float damp = 0.3f)
        {
            int[] combs = { 1557, 1617, 1491, 1422 };
            int[] alls = { 225, 556 };
            var wet = new float[buf.Length];
            foreach (int c in combs)
            {
                int len = Mathf.Max(1, (int)(c * size));
                var line = new float[len];
                int pos = 0;
                float store = 0f;
                for (int i = 0; i < buf.Length; i++)
                {
                    float y = line[pos];
                    store = y * (1f - damp) + store * damp;
                    line[pos] = buf[i] + store * 0.84f;
                    pos = (pos + 1) % len;
                    wet[i] += y * 0.25f;
                }
            }
            foreach (int a in alls)
            {
                int len = Mathf.Max(1, (int)(a * size));
                var line = new float[len];
                int pos = 0;
                for (int i = 0; i < buf.Length; i++)
                {
                    float y = line[pos];
                    float x = wet[i];
                    line[pos] = x + y * 0.5f;
                    wet[i] = y - x * 0.5f;
                    pos = (pos + 1) % len;
                }
            }
            for (int i = 0; i < buf.Length; i++) buf[i] = buf[i] * (1f - mix) + wet[i] * mix;
        }

        /// <summary>Scales to a peak level.</summary>
        public static void Normalize(float[] buf, float peak)
        {
            float max = 1e-6f;
            foreach (float x in buf) max = Mathf.Max(max, Mathf.Abs(x));
            float k = peak / max;
            for (int i = 0; i < buf.Length; i++) buf[i] *= k;
        }

        /// <summary>Makes a seamless loop: the last `seconds` fade into the start, and the buffer is shortened by that much.</summary>
        public static float[] Loop(float[] buf, float seconds)
        {
            int x = Mathf.Min(buf.Length / 2, (int)(seconds * Rate));
            var outBuf = new float[buf.Length - x];
            Array.Copy(buf, outBuf, outBuf.Length);
            for (int i = 0; i < x; i++)
            {
                float k = i / (float)x;
                float a = Mathf.Sqrt(1f - k), b = Mathf.Sqrt(k);
                outBuf[i] = buf[buf.Length - x + i] * a + buf[i] * b;
            }
            return outBuf;
        }

        public static AudioClip ToClip(string name, float[] data)
        {
            var clip = AudioClip.Create(name, data.Length, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        /// <summary>A stereo clip from left and right buffers of the same length.</summary>
        public static AudioClip ToClip(string name, float[] left, float[] right)
        {
            int n = Mathf.Min(left.Length, right.Length);
            var data = new float[n * 2];
            for (int i = 0; i < n; i++)
            {
                data[i * 2] = left[i];
                data[i * 2 + 1] = right[i];
            }
            var clip = AudioClip.Create(name, n, 2, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        // ---- Sound-design blocks --------------------------------------------------------------

        /// <summary>Adds `src` into `dst` from `start` seconds, scaled.</summary>
        public static void Mix(float[] dst, float[] src, float start, float gain)
        {
            int s0 = Mathf.Max(0, (int)(start * Rate));
            int n = Mathf.Min(src.Length, dst.Length - s0);
            for (int i = 0; i < n; i++) dst[s0 + i] += src[i] * gain;
        }

        /// <summary>
        /// Dispersion: a chain of first-order all-pass filters delays low frequencies more than
        /// high ones, so a click comes out as a falling chirp, the sound of a struck tensioned
        /// wire or a Slinky (the classic blaster "pew"). More stages and a larger coefficient
        /// stretch the chirp.
        /// </summary>
        public static void Disperse(float[] buf, int stages, float a)
        {
            var x1 = new float[stages];
            var y1 = new float[stages];
            for (int i = 0; i < buf.Length; i++)
            {
                float x = buf[i];
                for (int s = 0; s < stages; s++)
                {
                    float y = -a * x + x1[s] + a * y1[s];
                    x1[s] = x;
                    y1[s] = y;
                    x = y;
                }
                buf[i] = x;
            }
        }

        /// <summary>A click (a few samples of a sharp pulse) at `start`, for dispersion or as an onset.</summary>
        public static void Click(float[] buf, float start, float amp)
        {
            int s0 = Mathf.Max(0, (int)(start * Rate));
            for (int i = 0; i < 6 && s0 + i < buf.Length; i++) buf[s0 + i] += amp * (1f - i / 6f);
        }

        /// <summary>Struck-metal resonances: decaying sines at `f0` times each ratio.</summary>
        public static void Modal(float[] buf, float start, float f0, float[] ratios, float[] decays, float[] amps, float glide = 0f)
        {
            for (int m = 0; m < ratios.Length; m++)
            {
                float f = f0 * ratios[m];
                float d = decays[m];
                Tone(buf, start, Mathf.Min(d * 4f, buf.Length / (float)Rate - start), Wave.Sine,
                    u => f * (1f - glide * u), AD(0.0015f, d), amps[m]);
            }
        }

        public static readonly float[] MetalRatios = { 1f, 2.756f, 5.404f, 8.933f, 13.34f };

        /// <summary>Ring modulation: multiplies by a sine (mix 0..1), giving sum and difference tones.</summary>
        public static void RingMod(float[] buf, Func<float, float> freq, float mix)
        {
            double phase = 0;
            for (int i = 0; i < buf.Length; i++)
            {
                float u = i / (float)buf.Length;
                phase += freq(u) / Rate;
                float m = (float)Math.Sin(2.0 * Math.PI * phase);
                buf[i] = buf[i] * (1f - mix) + buf[i] * m * mix;
            }
        }

        /// <summary>
        /// A granular cloud: many short, windowed grains scattered over [start, start+duration]
        /// with `density(u)` grains per second; each a sine (or noise band when `noisy`) at a
        /// random pitch in [fMin, fMax].
        /// </summary>
        public static void Grains(float[] buf, float start, float duration, Func<float, float> density, float lenMin, float lenMax,
            float fMin, float fMax, float amp, uint seed, bool noisy = false)
        {
            var rng = new Unity.Mathematics.Random(seed == 0 ? 1u : seed);
            float t = 0f;
            while (t < duration)
            {
                float d = Mathf.Max(0.01f, density(t / duration));
                t += -Mathf.Log(Mathf.Max(1e-4f, rng.NextFloat())) / d;
                if (t >= duration) break;
                float len = rng.NextFloat(lenMin, lenMax);
                float f = Mathf.Exp(rng.NextFloat(Mathf.Log(fMin), Mathf.Log(fMax)));
                float a = amp * rng.NextFloat(0.3f, 1f);
                int s0 = (int)((start + t) * Rate);
                int n = (int)(len * Rate);
                double ph = rng.NextFloat();
                float lp = 0f, bp = 0f;
                float coef = 2f * Mathf.Sin(Mathf.PI * Mathf.Min(f, Rate / 6f) / Rate);
                for (int i = 0; i < n && s0 + i < buf.Length; i++)
                {
                    if (s0 + i < 0) continue;
                    float w = 0.5f - 0.5f * Mathf.Cos(2f * Mathf.PI * i / n);   // Hann window
                    float x;
                    if (noisy)
                    {
                        float input = rng.NextFloat(-1f, 1f);
                        lp += coef * bp;
                        float hp = input - lp - bp * 0.25f;
                        bp += coef * hp;
                        x = bp * 0.5f;
                    }
                    else
                    {
                        ph += f / Rate;
                        x = (float)Math.Sin(2.0 * Math.PI * ph);
                    }
                    buf[s0 + i] += x * w * a;
                }
            }
        }

        /// <summary>Flanger: a short delay swept by an LFO, fed back, mixed in (the "energy field" whoosh).</summary>
        public static void Flange(float[] buf, float rateHz, float baseMs, float depthMs, float feedback, float mix)
        {
            int max = (int)((baseMs + depthMs) * Rate / 1000f) + 4;
            var line = new float[max];
            int w = 0;
            for (int i = 0; i < buf.Length; i++)
            {
                float t = i / (float)Rate;
                float delay = (baseMs + depthMs * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * rateHz * t))) * Rate / 1000f;
                float rp = w - delay;
                while (rp < 0) rp += max;
                int i0 = (int)rp;
                float frac = rp - i0;
                float d = line[i0 % max] * (1f - frac) + line[(i0 + 1) % max] * frac;
                line[w] = buf[i] + d * feedback;
                w = (w + 1) % max;
                buf[i] = buf[i] * (1f - mix) + d * mix;
            }
        }

        /// <summary>Gentle saturation for glue (drive near 1 is subtle).</summary>
        public static void Warm(float[] buf, float drive) => Drive(buf, drive);

        /// <summary>A copy of the buffer reversed in time (for reverse swells).</summary>
        public static float[] Reverse(float[] buf)
        {
            var r = new float[buf.Length];
            for (int i = 0; i < buf.Length; i++) r[i] = buf[buf.Length - 1 - i];
            return r;
        }
    }
}
