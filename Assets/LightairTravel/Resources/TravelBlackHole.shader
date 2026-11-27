// The black hole: drawn on the inside of a large shell around it. Each pixel traces its view
// ray in small steps, bending it towards the centre (light bending around a non-spinning
// black hole), and collects what it meets: the accretion disk (in the plane y = 0, possibly
// several times, which gives the arcs over and under the hole), the glowing photon ring, the
// horizon (black) or, if it escapes, the sky in its final direction. The bending fades out
// towards the shell so its edge never shows. The shell depth-tests, so anything nearer than
// its far side (the ship) stays in front.
Shader "Lightair Travel/Black Hole"
{
    Properties
    {
        _Horizon ("Horizon radius", Float) = 1200
        _DiskInner ("Disk inner radius", Float) = 150
        _DiskOuter ("Disk outer radius", Float) = 700
        _Shell ("Shell radius", Float) = 2400
        [HDR] _HotColor ("Disk hot", Color) = (3, 2.6, 2.2, 1)
        [HDR] _WarmColor ("Disk warm", Color) = (2.4, 0.9, 0.35, 1)
        [HDR] _CoolColor ("Disk outer", Color) = (0.7, 0.15, 0.5, 1)
        [HDR] _RingColor ("Photon ring", Color) = (2, 1.4, 1, 1)
        _Steps ("Steps", Float) = 140
    }

    SubShader
    {
        Tags { "Queue" = "Transparent-10" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Blend One OneMinusSrcAlpha
        ZWrite Off
        ZTest LEqual
        Cull Front

        Pass
        {
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "TravelCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Horizon;
                float _DiskInner;
                float _DiskOuter;
                float _Shell;
                float4 _HotColor;
                float4 _WarmColor;
                float4 _CoolColor;
                float4 _RingColor;
                float _Steps;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            float4 Disk(float3 x, float3 rayDir)
            {
                float rr = length(x.xz);
                float u = (rr - _DiskInner) / (_DiskOuter - _DiskInner);
                if (u < 0.0 || u > 1.0)
                    return 0;

                // Inner rings turn faster; the pattern is sampled in a frame turning with them.
                float angle = atan2(x.z, x.x);
                float spin = _TravelTime * 2.2 * pow(_DiskInner / rr, 1.5);
                float a = angle - spin;
                float3 q = float3(cos(a) * rr, sin(a) * rr, rr * 2.0) * (1.8 / _DiskInner);
                float gas = TravelFbm(q, 4);
                float lanes = TravelNoise(float3(rr * (6.75 / _DiskInner), 0.0, 0.0) + a * 0.15);
                float density = smoothstep(0.0, 0.06, u) * (1.0 - smoothstep(0.55, 1.0, u));
                density *= saturate(0.25 + 1.2 * gas * (0.6 + 0.8 * lanes));

                float heat = TravelBands(saturate(1.0 - u), 5.0, 0.3);
                float3 col = heat > 0.6 ? lerp(_WarmColor.rgb, _HotColor.rgb, (heat - 0.6) / 0.4)
                                        : lerp(_CoolColor.rgb, _WarmColor.rgb, heat / 0.6);

                // The side turning towards the viewer is brighter.
                float3 orbit = normalize(float3(-x.z, 0.0, x.x));
                float doppler = saturate(1.0 + 0.65 * dot(orbit, -rayDir));
                col *= doppler * doppler * doppler * (0.6 + gas);
                return float4(col, saturate(density * 1.4));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                // Work in the hole's own frame (the disk lies in its y = 0 plane, however it's tilted).
                float3 centre = TransformObjectToWorld(float3(0, 0, 0));
                float3x3 toLocal = (float3x3)GetWorldToObjectMatrix();
                float3 ro = mul(toLocal, _WorldSpaceCameraPos - centre);
                float3 rd = normalize(mul(toLocal, input.positionWS - _WorldSpaceCameraPos));

                float2 shell = TravelRaySphere(ro, rd, _Shell);
                if (shell.y <= 0.0)
                    discard;

                float travelled = max(shell.x, 0.0);
                float3 p = ro + rd * travelled;
                float3 v = rd;
                float h2 = dot(cross(p, v), cross(p, v));

                float3 col = 0;
                float alpha = 0;
                bool captured = false;
                int steps = (int)_Steps;

                [loop] for (int i = 0; i < steps; i++)
                {
                    float r = length(p);
                    if (r < _Horizon)
                    {
                        captured = true;
                        break;
                    }
                    float dt = clamp(r * 0.07, _Horizon * 0.03, _Horizon * 1.8);

                    float bend = smoothstep(_Shell, _Shell * 0.45, r);
                    float3 acc = -1.5 * _Horizon * h2 * p / pow(r, 5.0) * bend;
                    float3 prev = p;
                    v = normalize(v + acc * dt);
                    p += v * dt;
                    travelled += dt;

                    // Glow of the photon ring, just outside the horizon.
                    float ring = exp(-abs(r - 1.55 * _Horizon) / (0.12 * _Horizon));
                    col += (1.0 - alpha) * _RingColor.rgb * ring * dt / _Horizon * 0.12;

                    if (prev.y * p.y < 0.0)
                    {
                        float f = prev.y / (prev.y - p.y);
                        float4 disk = Disk(lerp(prev, p, f), v);
                        col += (1.0 - alpha) * disk.rgb * disk.a;
                        alpha += (1.0 - alpha) * disk.a;
                        if (alpha > 0.98)
                            break;
                    }

                    if (r > _Shell && dot(p, v) > 0.0)
                        break;
                }

                if (captured)
                    return half4(col, 1.0);
                col += (1.0 - alpha) * TravelSkyColor(normalize(mul((float3x3)GetObjectToWorldMatrix(), v)));
                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }
}
