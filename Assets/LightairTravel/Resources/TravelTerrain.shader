// Painterly lit surface for everything solid: terrain, asteroids, debris and the ship's hull.
// Soft bands of light, cool tinted shadows, brush-stroke texture and a warm rim towards the
// sun. Colours come from the vertex colours. `_PlanetLit` 1 = planet ground (fades out on the
// night side), 0 = objects in space.
Shader "Lightair Travel/Terrain"
{
    Properties
    {
        _ShadowTint ("Shadow tint", Color) = (0.32, 0.24, 0.55, 1)
        _AmbientColor ("Sky ambient", Color) = (0.35, 0.5, 0.7, 1)
        _RimColor ("Rim", Color) = (1, 0.72, 0.45, 1)
        _BrushScale ("Brush scale", Float) = 0.3
        _BrushStrength ("Brush strength", Float) = 0.38
        _Bands ("Light bands", Float) = 3
        _BandSoftness ("Band softness", Float) = 0.18
        _PlanetLit ("Planet ground", Float) = 1
        _Specular ("Specular", Float) = 0
        _Tint ("Tint", Color) = (1, 1, 1, 1)
        _TintAmount ("Tint amount", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _ShadowTint;
            float4 _AmbientColor;
            float4 _RimColor;
            float _BrushScale;
            float _BrushStrength;
            float _Bands;
            float _BandSoftness;
            float _PlanetLit;
            float _Specular;
            float4 _Tint;
            float _TintAmount;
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
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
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
                float3 positionOS : TEXCOORD2;
                float4 color : COLOR;
            };

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.positionOS = input.positionOS.xyz;
                o.color = input.color;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 positionWS = input.positionWS;
                float3 n = normalize(input.normalWS);
                bool planet = _PlanetLit > 0.5;
                float3 up = planet ? normalize(positionWS) : n;
                float3 v = normalize(_WorldSpaceCameraPos - positionWS);

                Light sun = GetMainLight(TransformWorldToShadowCoord(positionWS));
                float3 l = sun.direction;

                // Brush strokes: streaky noise at two scales, plus slow colour drift between
                // patches. Objects in space use their own coordinates so strokes stick to them.
                float3 bp = (planet ? positionWS : input.positionOS * 4.0) * _BrushScale;
                float strokes = TravelFbm(bp * float3(1.0, 2.6, 1.0), 3);
                float dabs = TravelNoise(bp * 0.12 + 7.7);
                float3 albedo = lerp(input.color.rgb, _Tint.rgb, _TintAmount);
                albedo *= 1.0 + (strokes - 0.5) * 2.0 * _BrushStrength;
                albedo *= lerp(0.9, 1.1, dabs);

                // Wrapped diffuse, pulled into soft painted bands. The band edges wobble with the
                // strokes so they read as brushwork, not as a toon ramp.
                float ndl = dot(n, l);
                float wrapped = saturate((ndl + 0.25) / 1.25);
                float lit = wrapped * lerp(1.0, sun.shadowAttenuation, 0.92);
                lit = TravelBands(saturate(lit + (strokes - 0.5) * 0.12), _Bands, _BandSoftness);

                // Planet ground facing away from the sun (night side) fades out.
                float dayside = planet ? smoothstep(-0.12, 0.08, dot(up, l)) : 1.0;
                lit *= dayside;

                float3 shadowCol = albedo * _ShadowTint.rgb;
                float3 litCol = albedo * sun.color;
                float3 col = lerp(shadowCol, litCol, lit);

                // Sky fill from above, stronger on the day side.
                col += albedo * _AmbientColor.rgb * (0.25 + 0.35 * dayside) * saturate(dot(n, up) * 0.5 + 0.5);

                // Warm rim where the camera looks towards the sun across the surface.
                float rim = pow(1.0 - saturate(dot(n, v)), 3.0);
                float towardsSun = saturate(dot(-v, l) * 0.5 + 0.5);
                col += _RimColor.rgb * rim * towardsSun * dayside * 0.6;

                // Painted highlight for polished surfaces (the ship's hull).
                float3 h = normalize(l + v);
                float spec = smoothstep(0.55, 0.6, pow(saturate(dot(n, h)), 60.0)) * sun.shadowAttenuation;
                col += sun.color * spec * _Specular;

                col = TravelApplyAir(col, positionWS);
                return half4(col, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex TravelShadowVert
            #pragma fragment TravelShadowFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "TravelPasses.hlsl"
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
            #pragma multi_compile_instancing
            #include "TravelPasses.hlsl"
            ENDHLSL
        }
    }
}
