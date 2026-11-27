#ifndef LIGHTAIR_TRAVEL_COMMON_INCLUDED
#define LIGHTAIR_TRAVEL_COMMON_INCLUDED

// Shared by every Lightair Travel shader: hashing, value noise and the planet's globals.

// Set from C# once the planet is built.
float4 _TravelSunDir;      // xyz: direction towards the sun
float _TravelTime;         // seconds into the current stop (animation clock; restarts each stop)
float4 _TravelPlanet;      // x: sea-level radius, y: atmosphere radius (0: no air), z: how brightly the air glows

uint3 TravelHash3(uint3 v)
{
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    return v;
}

// One random value in [0, 1] per integer lattice cell.
float TravelHash(float3 cell)
{
    uint3 h = TravelHash3(asuint(int3(floor(cell))));
    return h.x * (1.0 / 4294967295.0);
}

// Three random values in [0, 1] per integer lattice cell.
float3 TravelHash33(float3 cell)
{
    uint3 h = TravelHash3(asuint(int3(floor(cell))));
    return float3(h) * (1.0 / 4294967295.0);
}

// Smooth value noise in [0, 1].
float TravelNoise(float3 p)
{
    float3 i = floor(p);
    float3 f = p - i;
    float3 u = f * f * (3.0 - 2.0 * f);
    float n000 = TravelHash(i);
    float n100 = TravelHash(i + float3(1, 0, 0));
    float n010 = TravelHash(i + float3(0, 1, 0));
    float n110 = TravelHash(i + float3(1, 1, 0));
    float n001 = TravelHash(i + float3(0, 0, 1));
    float n101 = TravelHash(i + float3(1, 0, 1));
    float n011 = TravelHash(i + float3(0, 1, 1));
    float n111 = TravelHash(i + float3(1, 1, 1));
    float a = lerp(lerp(n000, n100, u.x), lerp(n010, n110, u.x), u.y);
    float b = lerp(lerp(n001, n101, u.x), lerp(n011, n111, u.x), u.y);
    return lerp(a, b, u.z);
}

// Fractal value noise, roughly in [0, 1].
float TravelFbm(float3 p, int octaves)
{
    float sum = 0.0;
    float amp = 0.5;
    float norm = 0.0;
    [loop] for (int k = 0; k < octaves; k++)
    {
        sum += amp * TravelNoise(p);
        norm += amp;
        p = p * 2.03 + 17.13;
        amp *= 0.5;
    }
    return sum / norm;
}

// Soft quantisation: pulls a value towards `bands` steps, keeping a little of the gradient.
float TravelBands(float v, float bands, float softness)
{
    float scaled = v * bands;
    float stepped = floor(scaled);
    float f = scaled - stepped;
    f = smoothstep(0.5 - softness, 0.5 + softness, f);
    return (stepped + f) / bands;
}

// Ray against a sphere at the origin. Returns (near, far); far < 0 when the ray misses.
float2 TravelRaySphere(float3 origin, float3 dir, float radius)
{
    float b = dot(origin, dir);
    float c = dot(origin, origin) - radius * radius;
    float d = b * b - c;
    if (d < 0.0)
        return float2(1.0, -1.0);
    float s = sqrt(d);
    return float2(-b - s, -b + s);
}

// The space sky, shared by the skybox and anything that bends light (the black hole).
// Set per location from C#.
float4 _TravelSpace;
float4 _TravelNebulaA;
float4 _TravelNebulaB;
float4 _TravelSunColor;     // rgb; black hides the sun disc
float4 _TravelBandNormal;   // xyz: normal of the galactic band; w: seed offset

float TravelStars(float3 d, float scale, float threshold, float seed)
{
    float3 p = d * scale;
    float3 cell = floor(p);
    float3 r = TravelHash33(cell + seed);
    if (r.x < threshold)
        return 0.0;
    float3 star = cell + 0.2 + 0.6 * TravelHash33(cell + 31.7 + seed);
    float dist = length(p - star);
    float brightness = (r.x - threshold) / (1.0 - threshold);
    return smoothstep(0.09, 0.0, dist) * (0.4 + 2.5 * brightness * brightness);
}

float3 TravelSkyColor(float3 d)
{
    float seed = _TravelBandNormal.w;
    float3 l = normalize(_TravelSunDir.xyz);

    float3 sp = d + seed;
    float clouds = TravelFbm(sp * 3.2, 5);
    float tint = TravelFbm(sp * 4.5 + 4.1, 4);
    float bandDist = dot(d, normalize(_TravelBandNormal.xyz));
    float band = exp(-bandDist * bandDist / 0.06);

    float nebula = saturate((clouds - 0.42) * 3.0) * (0.25 + 0.75 * band);
    nebula = lerp(nebula, TravelBands(nebula, 4.0, 0.4), 0.5);

    float3 col = _TravelSpace.rgb;
    col += lerp(_TravelNebulaA.rgb, _TravelNebulaB.rgb, saturate(tint * 1.8 - 0.4)) * nebula * 0.32;
    col += _TravelNebulaA.rgb * band * 0.05;

    float stars = TravelStars(d, 260.0, 0.92, seed) + TravelStars(d, 110.0, 0.97, seed) * 1.5 + TravelStars(d, 520.0, 0.9, seed) * 0.6;
    col += stars * lerp(float3(0.8, 0.85, 1.0), float3(1.0, 0.85, 0.7), tint);

    float sd = saturate(dot(d, l));
    col += _TravelSunColor.rgb * (smoothstep(0.9993, 0.9996, sd) * 30.0 + pow(sd, 400.0) * 3.0 + pow(sd, 14.0) * 0.18);
    return col;
}

// The planet's air, shared by the atmosphere shell (sky and rim seen against space) and every
// solid surface (haze between the camera and the surface). Colours set per planet from C#.
float4 _TravelAirDay;
float4 _TravelAirSunset;
float4 _TravelAirNight;
float4 _TravelAirParams;    // x: density per unit (at the ground), y: falloff, z: extinction, w: sun glow

// Light scattered towards the camera along the ray (0..maxDist), and how much of what lies
// behind still shows through.
void TravelAir(float3 ro, float3 rd, float maxDist, out float3 inscatter, out float transmittance)
{
    inscatter = 0;
    transmittance = 1;
    float planetRadius = _TravelPlanet.x;
    float airRadius = _TravelPlanet.y;
    if (airRadius <= planetRadius)
        return;
    float2 air = TravelRaySphere(ro, rd, airRadius);
    float t0 = max(air.x, 0.0);
    float t1 = min(air.y, maxDist);
    if (t1 <= t0)
        return;

    float3 l = normalize(_TravelSunDir.xyz);
    const int STEPS = 12;
    float seg = (t1 - t0) / STEPS;
    float thickness = airRadius - planetRadius;
    float mu = dot(rd, l);
    float glow = 1.0 + _TravelAirParams.w * pow(saturate(mu), 6.0);
    float extinction = _TravelAirParams.z;

    float optical = 0;
    [loop] for (int i = 0; i < STEPS; i++)
    {
        float3 p = ro + rd * (t0 + seg * (i + 0.5));
        float r = length(p);
        float hn = saturate((r - planetRadius) / thickness);
        float density = exp(-hn * _TravelAirParams.y) * (1.0 - hn);
        float3 up = p / r;
        float sunHeight = dot(up, l);
        float day = smoothstep(-0.2, 0.35, sunHeight);
        float sunset = exp(-(sunHeight - 0.02) * (sunHeight - 0.02) / 0.012);
        float3 c = lerp(_TravelAirNight.rgb, _TravelAirDay.rgb, day) + _TravelAirSunset.rgb * sunset * 0.5;
        float d = density * seg * _TravelAirParams.x;
        inscatter += c * glow * d * _TravelPlanet.z * exp(-optical * extinction);
        optical += d;
    }
    transmittance = exp(-optical * extinction);
}

// What a mirror at `positionWS` facing direction `dir` sees of the sky: the air's glow along
// the ray, space behind it, and the sun's glare. Cheaper than the full sky (no nebula, stars).
float3 TravelSkyReflection(float3 positionWS, float3 dir)
{
    float3 inscatter;
    float transmittance;
    TravelAir(positionWS, dir, 1e9, inscatter, transmittance);
    float3 l = normalize(_TravelSunDir.xyz);
    float sd = saturate(dot(dir, l));
    float3 sun = _TravelSunColor.rgb * (pow(sd, 900.0) * 40.0 + pow(sd, 60.0) * 1.2);
    return inscatter + (_TravelSpace.rgb + sun) * transmittance;
}

// Haze over an opaque surface at world position `positionWS`.
float3 TravelApplyAir(float3 color, float3 positionWS)
{
    float3 ro = _WorldSpaceCameraPos;
    float3 delta = positionWS - ro;
    float dist = length(delta);
    float3 inscatter;
    float transmittance;
    TravelAir(ro, delta / max(dist, 1e-4), dist, inscatter, transmittance);
    return color * transmittance + inscatter;
}

#endif
