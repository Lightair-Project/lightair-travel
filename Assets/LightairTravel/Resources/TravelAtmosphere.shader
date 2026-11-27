// The atmosphere seen against space: drawn on the inside of a shell around the planet, behind
// everything else (it depth-tests, and its far side lies behind the planet and anything
// near it). Solid surfaces add their own haze (TravelApplyAir), so here the ray only runs
// through the air to the shell: the sky from the ground, the glowing rim from orbit.
Shader "Lightair Travel/Atmosphere"
{
    Properties
    {
        _Bands ("Bands", Float) = 5
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-50" }

        Pass
        {
            Name "Atmosphere"
            Tags { "LightMode" = "UniversalForward" }
            Cull Front
            ZWrite Off
            ZTest LEqual
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "TravelCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Bands;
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
                float3 ro = _WorldSpaceCameraPos;
                float3 rd = normalize(input.positionWS - ro);

                // Rays that reach the planet end at its surface (sea level); the surface drawn
                // there adds its own haze.
                float2 ground = TravelRaySphere(ro, rd, _TravelPlanet.x);
                float maxDist = (ground.y > 0.0 && ground.x > 0.0) ? ground.x : 1e9;

                float3 inscatter;
                float transmittance;
                TravelAir(ro, rd, maxDist, inscatter, transmittance);
                float alpha = 1.0 - transmittance;
                if (alpha <= 1e-4)
                    discard;

                // Painted look: the haze settles into a few soft bands instead of a smooth ramp.
                float luma = max(dot(inscatter, float3(0.3, 0.59, 0.11)), 1e-4);
                float banded = TravelBands(saturate(luma), _Bands, 0.25);
                inscatter *= lerp(1.0, banded / luma, 0.35 * saturate(luma * 4.0));
                alpha = lerp(alpha, TravelBands(alpha, _Bands, 0.3), 0.35);

                return half4(inscatter, saturate(alpha));
            }
            ENDHLSL
        }
    }
}
