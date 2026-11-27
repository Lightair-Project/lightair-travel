// An energy beam on a camera-facing strip (UV x along the beam, y across). A white-hot core
// inside a coloured glow, energy rippling along it, a little flicker, soft ends.
Shader "Lightair Travel/Beam"
{
    Properties
    {
        [HDR] _Core ("Core", Color) = (4, 3.6, 3, 1)
        [HDR] _Glow ("Glow", Color) = (2.5, 0.6, 1.6, 1)
        _Intensity ("Intensity", Float) = 1
        _Length ("Length", Float) = 100
        _Phase ("Phase", Float) = 0
    }

    SubShader
    {
        Tags { "Queue" = "Transparent+30" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Blend One One
        ZWrite Off
        Cull Off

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
                float4 _Core;
                float4 _Glow;
                float _Intensity;
                float _Length;
                float _Phase;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = input.uv;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float x = input.uv.x;            // 0 at the muzzle, 1 at the target
                float y = input.uv.y * 2.0 - 1.0;
                float along = x * _Length;

                // Energy rippling outwards along the beam.
                float ripple = TravelNoise(float3(along * 0.08 - _Phase * 40.0, y * 2.0, _Phase * 3.0));
                float width = 0.55 + 0.45 * ripple;
                float core = exp(-pow(y / (0.16 * width), 2.0));
                float glow = exp(-pow(y / (0.55 * width), 2.0));
                float bands = 0.75 + 0.25 * sin(along * 0.35 - _Phase * 90.0);
                float ends = smoothstep(0.0, 0.02, x) * smoothstep(1.0, 0.97, x);
                float flicker = 0.85 + 0.15 * sin(_Phase * 230.0);

                float3 col = _Core.rgb * core + _Glow.rgb * glow * bands;
                return half4(col * ends * flicker * _Intensity, 1.0);
            }
            ENDHLSL
        }
    }
}
