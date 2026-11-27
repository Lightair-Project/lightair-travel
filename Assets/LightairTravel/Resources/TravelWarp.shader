// The light-speed tunnel: the inside of a long cylinder around the ship. Twisting lanes of
// light rush backwards, bright rings sweep past, colours shift along the tunnel and its far
// end burns white. UV x runs around the cylinder, y along it (0 behind, 1 ahead).
Shader "Lightair Travel/Warp"
{
    Properties
    {
        [HDR] _ColorA ("Color A", Color) = (0.3, 0.6, 2, 1)
        [HDR] _ColorB ("Color B", Color) = (1.6, 0.4, 1.8, 1)
        [HDR] _ColorC ("Rings", Color) = (2.5, 2.2, 3, 1)
        _Intensity ("Intensity", Float) = 0
        _Speed ("Speed", Float) = 1
        _Lanes ("Lanes", Float) = 64
        _Twist ("Twist", Float) = 2
        _Rings ("Ring strength", Float) = 1
        _Seed ("Seed", Float) = 0
        _WarpTime ("Warp time", Float) = 0
    }

    SubShader
    {
        Tags { "Queue" = "Transparent+20" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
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
                float4 _ColorA;
                float4 _ColorB;
                float4 _ColorC;
                float _Intensity;
                float _Speed;
                float _Lanes;
                float _Twist;
                float _Rings;
                float _Seed;
                float _WarpTime;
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
                float t = _WarpTime;
                float y = input.uv.y;

                // Lanes spiral along the tunnel and turn slowly.
                float a = (input.uv.x + y * _Twist * 0.15 + t * 0.05 * _Twist) * _Lanes;
                float lane = floor(a);
                float across = abs(frac(a) - 0.5) * 2.0;
                float r = TravelHash(float3(lane, 3.0, 7.0 + _Seed));
                float r2 = TravelHash(float3(lane, 11.0, 2.0 + _Seed));

                // Dashes of light moving backwards, each lane at its own speed.
                float z = y * (3.0 + 5.0 * r) - t * _Speed * (1.5 + 2.5 * r2) + r * 17.0;
                float dash = frac(z);
                float streak = smoothstep(0.0, 0.03, dash) * smoothstep(0.6, 0.05, dash);
                streak *= smoothstep(1.0, 0.15, across) * step(0.3, r2);

                // Bright rings sweeping past.
                float ringZ = frac(y * 6.0 - t * _Speed * 0.9);
                float ring = smoothstep(0.0, 0.015, ringZ) * smoothstep(0.07, 0.015, ringZ) * _Rings;

                // Colour drifts along the tunnel and over time.
                float hue = 0.5 + 0.5 * sin(y * 6.0 - t * 1.7 + r * 3.0);
                float3 col = lerp(_ColorA.rgb, _ColorB.rgb, hue) * streak * 1.6;
                col += _ColorC.rgb * ring;
                col += lerp(_ColorA.rgb, _ColorB.rgb, 0.5 + 0.5 * sin(t * 2.3)) * 0.08;

                // The far end burns white; the near end (behind the camera) fades out.
                float ahead = smoothstep(0.55, 1.0, y);
                col += _ColorC.rgb * ahead * ahead * 0.9;
                float ends = smoothstep(0.0, 0.3, y) * smoothstep(1.0, 0.92, y);
                return half4(col * ends * _Intensity, 1.0);
            }
            ENDHLSL
        }
    }
}
