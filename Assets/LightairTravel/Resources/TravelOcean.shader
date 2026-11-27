// Painterly ocean. Colour by depth (baked into the vertex colour's red channel) with light
// glowing through the wave tops; waves from three layers (long swells, chop, ripples that
// fade with distance so they never shimmer); the sky and the sun reflected (the real air
// colour along the reflected ray, space and the sun behind it), mixed in by a Fresnel term
// pulled into soft bands; a glittering path under the sun; foam on the coast and wave crests.
Shader "Lightair Travel/Ocean"
{
    Properties
    {
        _Shallow ("Shallow", Color) = (0.25, 0.82, 0.8, 1)
        _Deep ("Deep", Color) = (0.1, 0.16, 0.42, 1)
        _Foam ("Foam", Color) = (0.95, 0.97, 1, 1)
        _ShadowTint ("Shadow tint", Color) = (0.32, 0.24, 0.55, 1)
        _SkyColor ("Sky reflection", Color) = (0.55, 0.75, 1, 1)
        _WaveStrength ("Wave strength", Float) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+10" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _Shallow;
            float4 _Deep;
            float4 _Foam;
            float4 _ShadowTint;
            float4 _SkyColor;
            float _WaveStrength;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "TravelCommon.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float depth : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.depth = input.color.r;
                return o;
            }

            // A height field made of drifting value noise; returns height, and the slope via
            // finite differences (in the plane given by tangents ta, tb).
            float Layer(float3 p, float3 drift)
            {
                return TravelNoise(p + drift) * 0.65 + TravelNoise(p * 2.13 - drift * 1.3 + 5.1) * 0.35;
            }

            float2 Slope(float3 p, float3 ta, float3 tb, float scale, float3 drift)
            {
                float e = 0.12;
                float h = Layer(p * scale, drift);
                float hx = Layer((p + ta * (e / scale)) * scale, drift);
                float hy = Layer((p + tb * (e / scale)) * scale, drift);
                return float2(hx - h, hy - h) / e;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 positionWS = input.positionWS;
                float3 up = normalize(positionWS);
                float3 toCam = _WorldSpaceCameraPos - positionWS;
                float dist = length(toCam);
                float3 v = toCam / dist;
                float t = _TravelTime;

                // Tangent frame on the sphere.
                float3 ta = normalize(cross(up, abs(up.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
                float3 tb = cross(up, ta);

                // Three wave layers; the small ones fade out with distance.
                float2 swell = Slope(positionWS, ta, tb, 0.012, float3(t * 0.05, 0, t * 0.03)) * 0.55;
                float2 chop = Slope(positionWS, ta, tb, 0.06, float3(-t * 0.18, t * 0.1, 0)) * 0.35;
                float2 ripple = Slope(positionWS, ta, tb, 0.35, float3(0, -t * 0.6, t * 0.45)) * 0.2;
                float far = saturate(dist / 900.0);
                float2 slope = swell + chop * (1.0 - far * 0.7) + ripple * (1.0 - far);
                float3 n = normalize(up - (ta * slope.x + tb * slope.y) * 0.35 * _WaveStrength);

                Light sun = GetMainLight(TransformWorldToShadowCoord(positionWS));
                float3 l = sun.direction;
                float dayside = smoothstep(-0.12, 0.08, dot(up, l));
                float shadow = lerp(1.0, sun.shadowAttenuation, 0.85);

                // Body colour: deep or shallow, lit in soft bands, glowing through wave tops
                // when looking towards the sun.
                float depth = saturate(input.depth);
                float3 water = lerp(_Shallow.rgb, _Deep.rgb, smoothstep(0.0, 1.0, sqrt(depth)));
                float lit = TravelBands(saturate((dot(n, l) + 0.4) / 1.4) * shadow, 3.0, 0.2) * dayside;
                float3 body = lerp(water * _ShadowTint.rgb * 0.8, water * sun.color, lit);
                float crest = saturate(dot(slope, slope) * 0.6);
                float through = pow(saturate(dot(-v, l)), 4.0) * crest * dayside;
                body += _Shallow.rgb * sun.color * through * 0.6;

                // Reflection of the sky and sun, strongest at grazing angles.
                float3 r = reflect(-v, n);
                r = normalize(r + up * max(0.0, -dot(r, up)) * 1.05);   // never reflect the ground
                float3 sky = TravelSkyReflection(positionWS, r) * (0.35 + 0.65 * dayside);
                float fresnel = 0.03 + 0.97 * pow(1.0 - saturate(dot(n, v)), 5.0);
                fresnel = lerp(fresnel, TravelBands(fresnel, 4.0, 0.25), 0.5);
                float3 col = lerp(body, sky, saturate(fresnel * 1.2));

                // Sun glitter: sparkles where tiny facets catch the sun, along its path.
                float3 h = normalize(l + v);
                float spec = pow(saturate(dot(n, h)), 300.0);
                float glints = step(0.82, TravelNoise(positionWS * 0.9 + float3(0, t * 1.7, 0)));
                float sparkle = spec * (0.4 + 2.5 * glints * (1.0 - far * 0.6));
                col += sun.color * smoothstep(0.15, 0.6, sparkle) * 3.0 * shadow * dayside;

                // Foam: along the coast, breathing in and out, and a little on wave crests.
                float wobble = (TravelNoise(positionWS * 0.5 + float3(0, t * 0.4, 0)) - 0.5) * 0.06;
                float edge = 0.05 + 0.025 * sin(t * 1.3 + Layer(positionWS * 0.05, 0) * 6.0);
                float coast = 1.0 - smoothstep(edge * 0.6, edge, depth + wobble);
                float caps = smoothstep(0.55, 0.9, crest) * smoothstep(0.6, 0.85, TravelNoise(positionWS * 0.15 + t * 0.2)) * (1.0 - far);
                float foam = saturate(coast * 0.9 + caps * 0.5);
                col = lerp(col, _Foam.rgb * (0.35 + 0.65 * lerp(0.4, 1.0, lit)), foam);

                col = TravelApplyAir(col, positionWS);
                return half4(col, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma vertex TravelDepthVert
            #pragma fragment TravelDepthFrag
            #include "TravelPasses.hlsl"
            ENDHLSL
        }
    }
}
