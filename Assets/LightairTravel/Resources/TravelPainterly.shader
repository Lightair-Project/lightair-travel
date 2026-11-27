// Full-screen painted look. Pass 0 is a weighted four-sector Kuwahara filter (flattens detail
// into strokes while keeping edges). Pass 1 adds thin ink edges and a static canvas grain.
Shader "Hidden/Lightair Travel/Painterly"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off
        ZTest Always
        Cull Off
        Blend Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
        #include "TravelCommon.hlsl"

        float4 _SrcTexel;     // 1/width, 1/height, width, height
        float _Radius;
        float _Strength;
        float _Sharpness;
        float _InkStrength;
        float4 _InkColor;
        float _Grain;

        float3 Fetch(float2 uv)
        {
            return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0).rgb;
        }
        ENDHLSL

        Pass
        {
            Name "Kuwahara"

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment FragKuwahara

            half4 FragKuwahara(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                float3 original = Fetch(uv);
                int r = (int)_Radius;

                float3 sum0 = 0, sum1 = 0, sum2 = 0, sum3 = 0;
                float sq0 = 0, sq1 = 0, sq2 = 0, sq3 = 0;
                [loop] for (int y = -r; y <= r; y++)
                {
                    [loop] for (int x = -r; x <= r; x++)
                    {
                        float3 c = Fetch(uv + float2(x, y) * _SrcTexel.xy);
                        float lum = dot(c, float3(0.3, 0.59, 0.11));
                        float lum2 = lum * lum;
                        float w0 = (x <= 0 && y <= 0) ? 1.0 : 0.0;
                        float w1 = (x >= 0 && y <= 0) ? 1.0 : 0.0;
                        float w2 = (x <= 0 && y >= 0) ? 1.0 : 0.0;
                        float w3 = (x >= 0 && y >= 0) ? 1.0 : 0.0;
                        sum0 += c * w0; sq0 += lum2 * w0;
                        sum1 += c * w1; sq1 += lum2 * w1;
                        sum2 += c * w2; sq2 += lum2 * w2;
                        sum3 += c * w3; sq3 += lum2 * w3;
                    }
                }

                float n = (r + 1) * (r + 1);
                float3 m0 = sum0 / n, m1 = sum1 / n, m2 = sum2 / n, m3 = sum3 / n;
                float l0 = dot(m0, float3(0.3, 0.59, 0.11));
                float l1 = dot(m1, float3(0.3, 0.59, 0.11));
                float l2 = dot(m2, float3(0.3, 0.59, 0.11));
                float l3 = dot(m3, float3(0.3, 0.59, 0.11));
                // Relative spread, so bright and dark areas are treated alike in HDR.
                float s0 = sqrt(max(sq0 / n - l0 * l0, 0.0)) / (l0 + 0.08);
                float s1 = sqrt(max(sq1 / n - l1 * l1, 0.0)) / (l1 + 0.08);
                float s2 = sqrt(max(sq2 / n - l2 * l2, 0.0)) / (l2 + 0.08);
                float s3 = sqrt(max(sq3 / n - l3 * l3, 0.0)) / (l3 + 0.08);
                float w0 = 1.0 / (1.0 + pow(s0 * _Sharpness, 8.0));
                float w1 = 1.0 / (1.0 + pow(s1 * _Sharpness, 8.0));
                float w2 = 1.0 / (1.0 + pow(s2 * _Sharpness, 8.0));
                float w3 = 1.0 / (1.0 + pow(s3 * _Sharpness, 8.0));
                float3 painted = (m0 * w0 + m1 * w1 + m2 * w2 + m3 * w3) / max(w0 + w1 + w2 + w3, 1e-4);

                return half4(lerp(original, painted, _Strength), 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Ink"

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment FragInk

            float Luma(float2 uv)
            {
                return dot(Fetch(uv), float3(0.3, 0.59, 0.11));
            }

            half4 FragInk(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                float2 px = _SrcTexel.xy * max(1.0, _SrcTexel.w / 1080.0);
                float3 c = Fetch(uv);

                float tl = Luma(uv + px * float2(-1, -1));
                float tc = Luma(uv + px * float2(0, -1));
                float tr = Luma(uv + px * float2(1, -1));
                float ml = Luma(uv + px * float2(-1, 0));
                float mr = Luma(uv + px * float2(1, 0));
                float bl = Luma(uv + px * float2(-1, 1));
                float bc = Luma(uv + px * float2(0, 1));
                float br = Luma(uv + px * float2(1, 1));
                float gx = (tr + 2.0 * mr + br) - (tl + 2.0 * ml + bl);
                float gy = (bl + 2.0 * bc + br) - (tl + 2.0 * tc + tr);
                float centre = dot(c, float3(0.3, 0.59, 0.11));
                float edge = sqrt(gx * gx + gy * gy) / (centre + 0.25);
                edge = smoothstep(0.35, 0.9, edge) * _InkStrength;
                c = lerp(c, c * _InkColor.rgb, edge);

                // Static canvas grain: weave at two scales, fixed to the screen.
                float2 pixel = uv * _SrcTexel.zw;
                float weave = TravelNoise(float3(pixel * 0.55, 0.0)) * 0.6 + TravelNoise(float3(pixel * 0.12, 3.0)) * 0.4;
                c *= 1.0 + (weave - 0.5) * _Grain;

                return half4(c, 1.0);
            }
            ENDHLSL
        }
    }
}
