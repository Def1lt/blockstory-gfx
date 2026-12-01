// Screen-space god rays ("sun shafts") for Block Story, used as a Post Processing Stack v2 custom effect.
// Pass 0: bright sky around the sun -> mask (low res)
// Pass 1: radial blur of the mask towards the sun (run several times with growing step)
// Pass 2: add the blurred shafts on top of the image
Shader "Hidden/BlockStory/SunShafts"
{
    HLSLINCLUDE
        #include "Packages/com.unity.postprocessing/PostProcessing/Shaders/StdLib.hlsl"

        TEXTURE2D_SAMPLER2D(_MainTex, sampler_MainTex);
        TEXTURE2D_SAMPLER2D(_CameraDepthTexture, sampler_CameraDepthTexture);
        TEXTURE2D_SAMPLER2D(_ShaftTex, sampler_ShaftTex);

        float4 _SunPos;        // xy = sun in viewport uv, z = visibility (0..1), w = aspect
        float4 _Params;        // x = sky depth threshold (linear01), y = brightness threshold, z = radius, w = blur step
        float4 _Tint;          // rgb tint, a = intensity

        float4 _CameraDepthTexture_TexelSize;

        // Nearest depth in a small neighbourhood: the game's block meshes have hairline cracks
        // (T-junctions) where the sky shows through for a single pixel - those must not count as sky.
        float NearestDepth01(float2 uv)
        {
            float2 t = _CameraDepthTexture_TexelSize.xy * 1.5;
            float d = 1.0;
            [unroll] for (int y = -2; y <= 2; y++)
            [unroll] for (int x = -2; x <= 2; x++)
                d = min(d, Linear01Depth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, sampler_CameraDepthTexture, uv + float2(x, y) * t)));
            return d;
        }

        float4 FragMask(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;
            float depth = NearestDepth01(uv);
            float sky = smoothstep(_Params.x, _Params.x + 0.05, depth);
            float3 col = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).rgb;
            float lum = dot(col, float3(0.299, 0.587, 0.114));
            float bright = saturate((lum - _Params.y) / max(1e-3, 1.0 - _Params.y));
            float2 d = uv - _SunPos.xy;
            d.x *= _SunPos.w;
            float radial = saturate(1.0 - length(d) / _Params.z);
            radial *= radial;
            return float4(col * sky * (0.25 + bright) * radial, 1.0);
        }

        float4 FragBlur(VaryingsDefault i) : SV_Target
        {
            const int SAMPLES = 12;
            float2 uv = i.texcoord;
            float2 delta = (_SunPos.xy - uv) * _Params.w / SAMPLES;
            float3 acc = 0;
            float weight = 1.0, total = 0;
            for (int s = 0; s < SAMPLES; s++)
            {
                acc += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).rgb * weight;
                total += weight;
                weight *= 0.93;
                uv += delta;
            }
            return float4(acc / total, 1.0);
        }

        float4 FragComposite(VaryingsDefault i) : SV_Target
        {
            float4 col = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.texcoord);
            float3 shafts = SAMPLE_TEXTURE2D(_ShaftTex, sampler_ShaftTex, i.texcoord).rgb;
            col.rgb += shafts * _Tint.rgb * _Tint.a * _SunPos.z;
            return col;
        }
    ENDHLSL

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragMask
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragBlur
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragComposite
        ENDHLSL }
    }
}
