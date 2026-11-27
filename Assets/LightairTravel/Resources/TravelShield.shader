// The ship's shield: invisible until hit, then a bubble of glowing hexagons flashes, brightest
// around the impact point and at the bubble's edge, and fades.
Shader "Lightair Travel/Shield"
{
    Properties
    {
        [HDR] _Color ("Color", Color) = (0.4, 1.2, 2.2, 1)
        _Intensity ("Intensity", Float) = 0
        _Impact ("Impact point (object space)", Vector) = (0, 0, 1, 0)
    }

    SubShader
    {
        Tags { "Queue" = "Transparent+10" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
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
                float4 _Color;
                float _Intensity;
                float4 _Impact;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 positionOS : TEXCOORD2;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.positionOS = input.positionOS.xyz;
                return o;
            }

            // Distance to the nearest hexagon edge on a flattened grid.
            float Hex(float2 p)
            {
                const float2 s = float2(1.0, 1.7320508);
                float2 a = fmod(abs(p), s) - s * 0.5;
                float2 b = fmod(abs(p - s * 0.5), s) - s * 0.5;
                float2 g = dot(a, a) < dot(b, b) ? a : b;
                float2 q = abs(g);
                return 0.5 - max(dot(q, s * 0.5), q.x);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                if (_Intensity <= 0.001)
                    discard;
                float3 n = normalize(input.normalWS);
                float3 v = normalize(_WorldSpaceCameraPos - input.positionWS);
                float rim = pow(1.0 - abs(dot(n, v)), 2.5);
                float3 d = normalize(input.positionOS);
                float2 uv = float2(atan2(d.z, d.x) * 3.0, d.y * 5.0);
                float lines = smoothstep(0.07, 0.0, Hex(uv * 2.0));
                float near = exp(-pow(distance(d, normalize(_Impact.xyz)) / 0.5, 2.0));
                float a = (rim * 0.12 + near * (0.3 + lines * 1.4)) * _Intensity;
                return half4(_Color.rgb * a, 1.0);
            }
            ENDHLSL
        }
    }
}
