using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

namespace LightairTravel
{
    /// <summary>The shape of one planet. Blittable, so the mesh jobs can use it.</summary>
    public struct PlanetShape
    {
        public float radius;          // sea level
        public float airRadius;       // top of the atmosphere
        public float3 offset;         // seed offset into the noise
        public float3 moistureOffset;
        public float seaBias;         // higher: more land
        public float continentFreq;
        public float continentAmp;
        public float hillFreq;
        public float hillAmp;
        public float mountainFreq;
        public float mountainAmp;
        public float scale;           // height scale: the shape was designed at radius 500, heights x scale

        public const float Radius = 8000f;
        public const float AirRadius = 9400f;

        public static PlanetShape FromSeed(int seed)
        {
            var rng = new Unity.Mathematics.Random(Hash(seed, 1));
            // Heights grow less than the radius: small mountains on a big sphere read as a big planet.
            const float k = 6f;
            return new PlanetShape
            {
                radius = Radius,
                airRadius = AirRadius,
                scale = k,
                offset = rng.NextFloat3(-100f, 100f),
                moistureOffset = rng.NextFloat3(-100f, 100f),
                seaBias = rng.NextFloat(0.02f, 0.1f),
                continentFreq = rng.NextFloat(1.3f, 1.9f),
                continentAmp = 38f * k,
                hillFreq = rng.NextFloat(10f, 14f),
                hillAmp = 5f * k,
                mountainFreq = rng.NextFloat(3.8f, 5.2f),
                mountainAmp = rng.NextFloat(38f, 52f) * k,
            };
        }

        public static uint Hash(int seed, int salt)
        {
            uint h = (uint)seed * 0x9E3779B1u ^ (uint)salt * 0x85EBCA77u;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            return h == 0 ? 1u : h;
        }
    }

    /// <summary>Linear-space biome colours, for the mesh jobs.</summary>
    public struct PlanetPalette
    {
        public float3 sand, grass, grassDry, forest, rock, rockDark, snow;
    }

    /// <summary>The planet's height field and biomes. Same results in jobs and on the main thread.</summary>
    public static class PlanetNoise
    {
        public static float Fbm(float3 p, int octaves)
        {
            float sum = 0f, amp = 0.5f;
            for (int i = 0; i < octaves; i++)
            {
                sum += amp * noise.snoise(p);
                p = p * 2.03f + 13.7f;
                amp *= 0.5f;
            }
            return sum;
        }

        public static float Ridged(float3 p, int octaves)
        {
            float sum = 0f, amp = 0.5f, weight = 1f;
            for (int i = 0; i < octaves; i++)
            {
                float n = 1f - abs(noise.snoise(p));
                n *= n * weight;
                weight = saturate(n * 2f);
                sum += n * amp;
                p = p * 2.1f + 7.3f;
                amp *= 0.5f;
            }
            return sum;
        }

        /// <summary>Height above sea level, in world units, for a unit direction from the centre.</summary>
        public static float Height(float3 dir, in PlanetShape s)
        {
            float h = CoarseHeight(dir, s);
            float3 p = dir + s.offset;
            // Fine relief in world units, for flying low: bumps, knolls and ridgelines.
            float fine = Fbm(p * 140f + 5.5f, 3) * 14f + Fbm(p * 520f + 9.1f, 2) * 3f;
            return h + fine * smoothstep(-2f, 6f, h);
        }

        /// <summary>The fine relief reaches at most this far above the coarse height.</summary>
        public const float FineRelief = 18f;

        /// <summary>The height without the fine relief: smooth over tens of units (for keeping the camera clear).</summary>
        public static float CoarseHeight(float3 dir, in PlanetShape s)
        {
            float3 p = dir + s.offset;
            float continent = Fbm(p * s.continentFreq, 5) + s.seaBias;
            float land = smoothstep(-0.05f, 0.25f, continent);
            float hills = Fbm(p * s.hillFreq + 11.1f, 4);
            float ridges = Ridged(p * s.mountainFreq + 37.7f, 5);
            float mountainMask = smoothstep(0.12f, 0.4f, continent);

            float h = continent * s.continentAmp;
            h += hills * s.hillAmp * (0.3f + land);
            h += ridges * ridges * s.mountainAmp * mountainMask;
            if (h < 0f)
                h *= 0.6f;
            return h;
        }

        public static float Moisture(float3 dir, in PlanetShape s)
        {
            return Fbm((dir + s.moistureOffset) * 2.4f, 3) * 0.7f + 0.5f;
        }

        public static float3 Biome(float3 dir, float worldHeight, float slope, in PlanetShape s, in PlanetPalette c)
        {
            // Thresholds below are in the units the shape was designed in (radius 500).
            float h = worldHeight / s.scale;
            float detail = noise.snoise(dir * 90f + s.offset) * 0.6f + noise.snoise(dir * 900f + s.offset) * 0.4f;
            if (h < 0f)
                return lerp(c.sand, c.rockDark, saturate(-h / 15f));

            float moisture = Moisture(dir, s);
            float patches = noise.snoise(dir * 28f + s.moistureOffset);
            float3 col = lerp(c.grassDry, c.grass, smoothstep(0.38f, 0.58f, moisture + detail * 0.06f + patches * 0.14f));
            col = lerp(col, c.forest, smoothstep(0.6f, 0.72f, moisture + detail * 0.08f) * (1f - smoothstep(22f, 34f, h)));
            col = lerp(c.sand, col, smoothstep(0.25f, 1.1f, h + detail * 0.5f));

            float rock = saturate(smoothstep(0.28f, 0.45f, slope) + smoothstep(30f, 42f, h + detail * 5f));
            col = lerp(col, lerp(c.rock, c.rockDark, saturate(detail * 0.5f + 0.5f)), rock);

            float latitude = abs(dir.y);
            float snowLine = 46f - latitude * 26f;
            float snow = smoothstep(snowLine, snowLine + 5f, h + detail * 4f) * (1f - smoothstep(0.55f, 0.75f, slope));
            return lerp(col, c.snow, snow);
        }

        /// <summary>A point on the cube's face, moved onto the unit sphere with even spacing.</summary>
        public static float3 CubeToSphere(float3 p)
        {
            float x2 = p.x * p.x, y2 = p.y * p.y, z2 = p.z * p.z;
            float3 s = float3(
                p.x * sqrt(max(1f - y2 / 2f - z2 / 2f + y2 * z2 / 3f, 0f)),
                p.y * sqrt(max(1f - z2 / 2f - x2 / 2f + z2 * x2 / 3f, 0f)),
                p.z * sqrt(max(1f - x2 / 2f - y2 / 2f + x2 * y2 / 3f, 0f)));
            return normalize(s);
        }
    }

    /// <summary>The colours of one planet: biome colours for the mesh and colours for every material.</summary>
    public sealed class TravelLook
    {
        public Color sand, grass, grassDry, forest, rock, rockDark, snow;
        public Color oceanShallow, oceanDeep, foam;
        public Color shadowTint, ambient, rim;
        public Color airDay, airSunset, airNight;
        public Color space, nebulaA, nebulaB, sun;
        public Color ink;

        public PlanetPalette Palette => new PlanetPalette
        {
            sand = Lin(sand), grass = Lin(grass), grassDry = Lin(grassDry), forest = Lin(forest),
            rock = Lin(rock), rockDark = Lin(rockDark), snow = Lin(snow),
        };

        static float3 Lin(Color c)
        {
            var l = c.linear;
            return new float3(l.r, l.g, l.b);
        }

        static Color Hex(string hex)
        {
            ColorUtility.TryParseHtmlString(hex, out var c);
            return c;
        }

        /// <summary>One of the hand-made palettes, picked and nudged by the seed.</summary>
        public static TravelLook FromSeed(int seed)
        {
            var looks = new[] { Teal(), Violet(), Ember() };
            var look = looks[(int)(PlanetShape.Hash(seed, 2) % (uint)looks.Length)];
            var rng = new Unity.Mathematics.Random(PlanetShape.Hash(seed, 3));
            float shift = rng.NextFloat(-0.025f, 0.025f);
            look.grass = Shift(look.grass, shift);
            look.forest = Shift(look.forest, shift);
            look.grassDry = Shift(look.grassDry, shift * 0.5f);
            look.oceanShallow = Shift(look.oceanShallow, shift);
            return look;
        }

        static Color Shift(Color c, float hue)
        {
            Color.RGBToHSV(c, out var h, out var s, out var v);
            return Color.HSVToRGB(Mathf.Repeat(h + hue, 1f), s, v);
        }

        static TravelLook Teal() => new TravelLook
        {
            sand = Hex("#E9C27D"), grass = Hex("#3FA48F"), grassDry = Hex("#C8B25A"), forest = Hex("#1D6A67"),
            rock = Hex("#75629A"), rockDark = Hex("#40355E"), snow = Hex("#F6E9F2"),
            oceanShallow = Hex("#3ED3C8"), oceanDeep = Hex("#1A2A6C"), foam = Hex("#F2FBFF"),
            shadowTint = Hex("#5A45A0"), ambient = Hex("#5A86B8"), rim = Hex("#FFB46A"),
            airDay = Hex("#5EB4FF"), airSunset = Hex("#FF7A55"), airNight = Hex("#1C1347"),
            space = Hex("#07051A"), nebulaA = Hex("#C2408F"), nebulaB = Hex("#2DB3B0"), sun = Hex("#FFE3B4"),
            ink = Hex("#3A2850"),
        };

        static TravelLook Violet() => new TravelLook
        {
            sand = Hex("#F0C9A0"), grass = Hex("#8C6CC4"), grassDry = Hex("#D79A6A"), forest = Hex("#4B3488"),
            rock = Hex("#4F6A8C"), rockDark = Hex("#2A3552"), snow = Hex("#EAF2FF"),
            oceanShallow = Hex("#FF8FB5"), oceanDeep = Hex("#3A1858"), foam = Hex("#FFF1F7"),
            shadowTint = Hex("#3F4FA8"), ambient = Hex("#8E7AD0"), rim = Hex("#FFC27A"),
            airDay = Hex("#9FA8FF"), airSunset = Hex("#FF6F8E"), airNight = Hex("#170F3A"),
            space = Hex("#0A0518"), nebulaA = Hex("#5B6CFF"), nebulaB = Hex("#FF5FA2"), sun = Hex("#FFE9C9"),
            ink = Hex("#2A1C48"),
        };

        static TravelLook Ember() => new TravelLook
        {
            sand = Hex("#F3D08A"), grass = Hex("#D9873C"), grassDry = Hex("#E8B85A"), forest = Hex("#9A3B2E"),
            rock = Hex("#5D4A6E"), rockDark = Hex("#2F2440"), snow = Hex("#FFF2DF"),
            oceanShallow = Hex("#45C7D6"), oceanDeep = Hex("#132E5A"), foam = Hex("#FFF8EC"),
            shadowTint = Hex("#4A3A8A"), ambient = Hex("#6C8FB0"), rim = Hex("#FFD08A"),
            airDay = Hex("#7CC4FF"), airSunset = Hex("#FF5C3A"), airNight = Hex("#1A1036"),
            space = Hex("#0B0614"), nebulaA = Hex("#FF7A3A"), nebulaB = Hex("#6A4CFF"), sun = Hex("#FFE0A0"),
            ink = Hex("#3B2236"),
        };
    }
}
