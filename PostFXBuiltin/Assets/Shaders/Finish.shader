// Final touches after the colour grading (PPv2 AfterStack): contrast-adaptive sharpening and vibrance.
Shader "Hidden/BlockStory/Finish"
{
    HLSLINCLUDE
        #include "Packages/com.unity.postprocessing/PostProcessing/Shaders/StdLib.hlsl"
        TEXTURE2D_SAMPLER2D(_MainTex, sampler_MainTex);
        float4 _FinishTexel;   // xy = 1 / screen size
        float4 _Finish;    // x = sharpness 0..1, y = vibrance -1..1

        float4 Frag(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;
            float2 t = _FinishTexel.xy;
            float4 c4 = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv);
            float3 c = c4.rgb;
            if (_Finish.x > 0.001)
            {
                // contrast-adaptive sharpening: strong on soft detail, gentle on edges that are already hard
                float3 a = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(0, -t.y)).rgb;
                float3 b = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(-t.x, 0)).rgb;
                float3 d = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(t.x, 0)).rgb;
                float3 e = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(0, t.y)).rgb;
                float3 mn = min(c, min(min(a, b), min(d, e)));
                float3 mx = max(c, max(max(a, b), max(d, e)));
                float3 amp = sqrt(saturate(min(mn, 2.0 - mx) / max(mx, 1e-4)));
                float3 w = -amp / lerp(8.0, 4.5, saturate(_Finish.x));
                c = max((c + (a + b + d + e) * w) / (1.0 + 4.0 * w), 0.0);
            }
            if (abs(_Finish.y) > 0.001)
            {
                // vibrance: lifts muted colours more than already strong ones
                float mxc = max(c.r, max(c.g, c.b)), mnc = min(c.r, min(c.g, c.b));
                float sat = mxc - mnc;
                float l = dot(c, float3(0.299, 0.587, 0.114));
                float k = _Finish.y * (1.0 - saturate(sat * 1.5));
                c = max(lerp(l.xxx, c, 1.0 + k), 0.0);
            }
            return float4(c, c4.a);
        }
    ENDHLSL

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment Frag
        ENDHLSL }
    }
}
