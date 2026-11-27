using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

namespace LightairTravel
{
    /// <summary>
    /// The camera's flight: orbit, dive, low flight over the ground towards a low sun, climb back
    /// out. The pose is a pure function of time, so a given time always gives the same frame.
    /// </summary>
    public sealed class FlightPath
    {
        // Keys over normalised time (0..1). Angle travelled around the planet (radians):
        static readonly float2[] AngleKeys =
        {
            float2(0f, 0f), float2(0.15f, 0.05f), float2(0.333f, 0.4f), float2(0.4f, 0.47f),
            float2(0.767f, 0.77f), float2(0.833f, 0.83f), float2(1f, 1.0f),
        };
        // Height above the ground (world units):
        static readonly float2[] AltitudeKeys =
        {
            float2(0f, 9000f), float2(0.15f, 7500f), float2(0.333f, 70f), float2(0.4f, 32f),
            float2(0.767f, 32f), float2(0.833f, 250f), float2(1f, 9000f),
        };
        // 0: look at the planet's centre; 1: look ahead along the flight.
        static readonly float2[] LookKeys =
        {
            float2(0f, 0f), float2(0.16f, 0f), float2(0.3f, 1f), float2(0.8f, 1f), float2(0.97f, 0f), float2(1f, 0f),
        };

        const float WeaveWidth = 50f;      // sideways S-curves, world units
        const float WeaveLength = 1200f;   // distance between curves, world units
        const float ProfileEnd = 1.15f;    // the ground profile covers angles 0..ProfileEnd
        const int ProfileSamples = 8192;
        const float LowStart = 0.47f, LowEnd = 0.77f;   // angles of the low flight

        readonly float weaveAmount, weaveFreq;

        readonly float3 start, ahead, side;   // the path's frame: start direction, travel direction, plane normal
        readonly float radius;
        readonly float duration;
        readonly float[] ground;
        readonly float[] angleSlopes;

        public float3 SunDirection { get; }
        public float Duration => duration;

        FlightPath(float3 start, float3 side, PlanetShape shape, float duration)
        {
            this.start = start;
            this.side = side;
            ahead = cross(side, start);
            radius = shape.radius;
            this.duration = duration;
            weaveAmount = WeaveWidth / radius;
            weaveFreq = 2f * Mathf.PI * radius / WeaveLength;
            ground = GroundProfile(shape);
            angleSlopes = MonotoneSlopes(AngleKeys);

            // Golden-hour sun ahead of the low flight, a little to one side.
            float mid = (LowStart + LowEnd) * 0.5f;
            float3 up = start * cos(mid) + ahead * sin(mid);
            float3 heading = -start * sin(mid) + ahead * cos(mid);
            SunDirection = normalize(up * sin(radians(14f)) + heading * cos(radians(14f)) + side * 0.3f);
        }

        /// <summary>Picks the path (from a few seeded candidates) whose low flight crosses the most interesting ground.</summary>
        public static FlightPath Create(PlanetShape shape, int seed, float duration)
        {
            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 4));
            float bestScore = float.MinValue;
            float3 bestStart = float3(1, 0, 0), bestSide = float3(0, 1, 0);
            for (int c = 0; c < 24; c++)
            {
                float3 s = rng.NextFloat3Direction();
                float3 n = normalize(cross(s, rng.NextFloat3Direction()));
                float3 a = cross(n, s);
                int land = 0;
                float high = 0f;
                const int samples = 160;
                for (int i = 0; i < samples; i++)
                {
                    float angle = lerp(LowStart, LowEnd, i / (samples - 1f));
                    float3 dir = normalize(s * cos(angle) + a * sin(angle));
                    float h = PlanetNoise.Height(dir, shape);
                    if (h > 0f) land++;
                    high = max(high, h);
                }
                float landShare = land / (float)samples;
                float score = -abs(landShare - 0.72f) + 0.004f * min(high / shape.scale, 60f);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestStart = s;
                    bestSide = n;
                }
            }
            return new FlightPath(bestStart, bestSide, shape, duration);
        }

        float3 DirAt(float angle)
        {
            float weave = weaveAmount * sin(angle * weaveFreq);
            return normalize(start * cos(angle) + ahead * sin(angle) + side * weave);
        }

        float[] GroundProfile(PlanetShape shape)
        {
            var raw = new float[ProfileSamples];
            for (int i = 0; i < ProfileSamples; i++)
            {
                float angle = i * ProfileEnd / (ProfileSamples - 1);
                // Coarse ground plus a margin for the fine bumps: smooth, so the flight is too.
                raw[i] = max(PlanetNoise.CoarseHeight(DirAt(angle), shape), 0f) + PlanetNoise.FineRelief;
            }

            // Keep clear of the ground just ahead and behind, then smooth it into a glide.
            int reach = Mathf.CeilToInt(40f / radius / ProfileEnd * (ProfileSamples - 1));
            int clear = reach * 2;   // keep clear of anything within 80 units ahead or behind
            var peaks = new float[ProfileSamples];
            for (int i = 0; i < ProfileSamples; i++)
            {
                float m = 0f;
                for (int k = -clear; k <= clear; k++)
                    m = max(m, raw[clamp(i + k, 0, ProfileSamples - 1)]);
                peaks[i] = m;
            }
            var smooth = peaks;
            for (int pass = 0; pass < 3; pass++)
            {
                var next = new float[ProfileSamples];
                for (int i = 0; i < ProfileSamples; i++)
                {
                    float sum = 0f;
                    for (int k = -reach; k <= reach; k++)
                        sum += smooth[clamp(i + k, 0, ProfileSamples - 1)];
                    next[i] = sum / (2 * reach + 1);
                }
                smooth = next;
            }
            return smooth;
        }

        float GroundAt(float angle)
        {
            float f = clamp(angle / ProfileEnd, 0f, 1f) * (ProfileSamples - 1);
            int i = (int)f;
            int j = min(i + 1, ProfileSamples - 1);
            return lerp(ground[i], ground[j], f - i);
        }

        /// <summary>Where the flight is at `time` (the ship's position).</summary>
        public Vector3 PositionAt(float time)
        {
            float u = clamp(time / duration, 0f, 1f);
            float angle = Monotone(AngleKeys, angleSlopes, u);
            float altitude = exp(Eased(AltitudeKeys, u, true));
            float3 up = DirAt(angle);
            return up * (radius + GroundAt(angle) + altitude);
        }

        /// <summary>"Up" for the ship at `time`: away from the planet's centre.</summary>
        public Vector3 UpAt(float time) => ((Vector3)PositionAt(time)).normalized;

        public void Evaluate(float time, out Vector3 position, out Quaternion rotation)
        {
            float u = clamp(time / duration, 0f, 1f);
            float angle = Monotone(AngleKeys, angleSlopes, u);
            float altitude = exp(Eased(AltitudeKeys, u, true));
            float look = Eased(LookKeys, u, false);

            float3 up = DirAt(angle);
            float3 pos = up * (radius + GroundAt(angle) + altitude);

            float3 heading = normalize(DirAt(angle + 0.002f) - DirAt(angle - 0.002f));
            float pitch = radians(9f);
            float3 lookAhead = normalize(heading * cos(pitch) - up * sin(pitch));
            float3 forward = normalize(lerp(-up, lookAhead, look));
            float3 camUp = normalize(lerp(side, up, look));

            // Bank into the S-curves while flying low.
            float bank = -radians(10f) * sin(angle * weaveFreq + 1.2f) * look;
            Unity.Mathematics.quaternion q = Unity.Mathematics.quaternion.LookRotationSafe(forward, camUp);
            q = mul(q, Unity.Mathematics.quaternion.RotateZ(bank));

            position = pos;
            rotation = q;
        }

        static float Eased(float2[] keys, float u, bool logSpace)
        {
            if (u <= keys[0].x) return Value(keys[0].y, logSpace);
            for (int i = 0; i < keys.Length - 1; i++)
            {
                if (u <= keys[i + 1].x)
                {
                    float t = (u - keys[i].x) / (keys[i + 1].x - keys[i].x);
                    t = t * t * (3f - 2f * t);
                    return lerp(Value(keys[i].y, logSpace), Value(keys[i + 1].y, logSpace), t);
                }
            }
            return Value(keys[keys.Length - 1].y, logSpace);
        }

        static float Value(float v, bool logSpace) => logSpace ? log(v) : v;

        // Monotone cubic interpolation: smooth speed changes, never runs backwards.
        static float[] MonotoneSlopes(float2[] k)
        {
            int n = k.Length;
            var d = new float[n - 1];
            for (int i = 0; i < n - 1; i++)
                d[i] = (k[i + 1].y - k[i].y) / (k[i + 1].x - k[i].x);
            var m = new float[n];
            m[0] = d[0];
            m[n - 1] = d[n - 2];
            for (int i = 1; i < n - 1; i++)
                m[i] = d[i - 1] * d[i] <= 0f ? 0f : (d[i - 1] + d[i]) * 0.5f;
            for (int i = 0; i < n - 1; i++)
            {
                if (d[i] == 0f) { m[i] = 0f; m[i + 1] = 0f; continue; }
                float a = m[i] / d[i], b = m[i + 1] / d[i];
                float s = a * a + b * b;
                if (s > 9f)
                {
                    float t = 3f / sqrt(s);
                    m[i] = t * a * d[i];
                    m[i + 1] = t * b * d[i];
                }
            }
            return m;
        }

        static float Monotone(float2[] k, float[] m, float u)
        {
            for (int i = 0; i < k.Length - 1; i++)
            {
                if (u <= k[i + 1].x)
                {
                    float h = k[i + 1].x - k[i].x;
                    float t = (u - k[i].x) / h;
                    float t2 = t * t, t3 = t2 * t;
                    return (2 * t3 - 3 * t2 + 1) * k[i].y + (t3 - 2 * t2 + t) * h * m[i]
                         + (-2 * t3 + 3 * t2) * k[i + 1].y + (t3 - t2) * h * m[i + 1];
                }
            }
            return k[k.Length - 1].y;
        }
    }
}
