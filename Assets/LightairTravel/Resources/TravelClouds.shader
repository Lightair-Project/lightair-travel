// A planet's cloud layer, on a shell above the ground: billowing, slowly drifting cloud fields
// from warped noise, lit in soft painted bands (bright tops, violet shade, a warm edge near
// the terminator), darker seen from below, and hazed by the air like everything else.
Shader "Lightair Travel/Clouds"
{
    Properties
    {
        _Coverage ("Coverage", Float) = 0.52
        _Scale ("Scale", Float) = 5
        _Seed ("Seed", Float) = 0
        _Shade ("Shade", Color) = (0.42, 0.36, 0.62, 1)
        _Sunset ("Sunset edge", Color) = (1, 0.55, 0.4, 1)
    }

    SubShader
    {
        Tags { "Queue" = "Transparent-60" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Blend One OneMinusSrcAlpha
        ZWrite Off
        ZTest LEqual
        Cull Off

        Pass
        {
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "TravelCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Coverage;
                float _Scale;
                float _Seed;
                float4 _Shade;
                float4 _Sunset;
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

            half4 Frag(Varyings input) : SV_Target
            {
                float3 positionWS = input.positionWS;
                float3 d = normalize(positionWS);
                float t = _TravelTime;

                // Warped noise: billows with curling edges, drifting slowly.
                float3 p = d * _Scale + _Seed;
                float3 warp = float3(TravelFbm(p * 1.7 + 3.1, 3), TravelFbm(p * 1.7 + 7.7, 3), TravelFbm(p * 1.7 + 11.3, 3)) - 0.5;
                float3 q = p + warp * 1.1 + float3(t * 0.004, 0.0, t * 0.002);
                float density = TravelFbm(q, 5);
                density += (TravelNoise(q * 9.0) - 0.5) * 0.06;   // ragged edges
                float alpha = smoothstep(_Coverage, _Coverage + 0.1, density);
                alpha = lerp(alpha, TravelBands(alpha, 3.0, 0.3), 0.5);
                if (alpha <= 0.003)
                    discard;

                Light sun = GetMainLight();
                float3 l = sun.direction;
                float ndl = dot(d, l);
                float day = smoothstep(-0.15, 0.2, ndl);
                float thick = saturate((density - _Coverage) * 5.0);
                float lit = TravelBands(saturate(ndl * 0.6 + 0.45 + thick * 0.25), 3.0, 0.22) * day;

                // Seen from below, the undersides are in their own shade.
                float below = step(length(_WorldSpaceCameraPos), length(positionWS));
                lit *= lerp(1.0, 0.55, below);

                float3 col = lerp(_Shade.rgb * (0.25 + 0.75 * day), sun.color * 1.05, lit);
                float edge = exp(-ndl * ndl / 0.02) * day;
                col += _Sunset.rgb * edge * 0.6;

                col = TravelApplyAir(col, positionWS);
                return half4(col * alpha, alpha);
            }
            ENDHLSL
        }
    }
}
