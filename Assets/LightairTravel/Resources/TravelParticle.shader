// Particles, trails and flashes. Shapes are drawn from the quad's UVs, so no textures:
// 0 soft dot, 1 ring, 2 hard-edged spark, 3 ribbon (falls off across the trail only).
// Output is premultiplied: additive uses Blend One One, smoke uses Blend One OneMinusSrcAlpha.
Shader "Lightair Travel/Particle"
{
    Properties
    {
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst blend", Float) = 1
        _Shape ("Shape", Float) = 0
        _Intensity ("Intensity", Float) = 1
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Blend One [_DstBlend]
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

            CBUFFER_START(UnityPerMaterial)
                float _DstBlend;
                float _Shape;
                float _Intensity;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.color = input.color;
                o.uv = input.uv;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 c = input.uv * 2.0 - 1.0;
                float d = length(c);
                float mask;
                if (_Shape < 0.5)
                {
                    mask = saturate(1.0 - d);
                    mask *= mask;
                }
                else if (_Shape < 1.5)
                    mask = smoothstep(0.6, 0.85, d) * smoothstep(1.0, 0.88, d);
                else if (_Shape < 2.5)
                    mask = smoothstep(1.0, 0.6, d);
                else
                {
                    mask = saturate(1.0 - abs(c.y));
                    mask *= mask;
                }

                float alpha = input.color.a * mask;
                return half4(input.color.rgb * _Intensity * alpha, alpha);
            }
            ENDHLSL
        }
    }
}
