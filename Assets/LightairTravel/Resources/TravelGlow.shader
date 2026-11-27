// Unlit glowing parts (engines, canopy, running lights, laser bolts). HDR colour, so bloom
// picks it up. `_Pulse` adds a slow throb; `_Fresnel` brightens the edges (canopy glass).
Shader "Lightair Travel/Glow"
{
    Properties
    {
        [HDR] _Color ("Color", Color) = (1, 1, 1, 1)
        _Intensity ("Intensity", Float) = 1
        _Pulse ("Pulse", Float) = 0
        _Fresnel ("Fresnel", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _Color;
            float _Intensity;
            float _Pulse;
            float _Fresnel;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "TravelCommon.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 color : COLOR;
            };

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.color = input.color;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 v = normalize(_WorldSpaceCameraPos - input.positionWS);
                float edge = pow(1.0 - saturate(dot(normalize(input.normalWS), v)), 3.0);
                float pulse = 1.0 + _Pulse * sin(_TravelTime * 6.0);
                float3 col = _Color.rgb * input.color.rgb * _Intensity * pulse * (1.0 + edge * _Fresnel);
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

            HLSLPROGRAM
            #pragma vertex TravelDepthVert
            #pragma fragment TravelDepthFrag
            #pragma multi_compile_instancing
            #include "TravelPasses.hlsl"
            ENDHLSL
        }
    }
}
