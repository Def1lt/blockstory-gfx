// Screen distortion for Block Story: heat haze in Hell (rising shimmer, stronger low on the screen)
// and gentle wobble under water. Used as a Post Processing Stack v2 custom effect.
Shader "Hidden/BlockStory/ScreenWaves"
{
    HLSLINCLUDE
        #include "Packages/com.unity.postprocessing/PostProcessing/Shaders/StdLib.hlsl"

        TEXTURE2D_SAMPLER2D(_MainTex, sampler_MainTex);
        float4 _Waves;     // x = amplitude (uv), y = frequency, z = speed, w = mode (0 = heat haze, 1 = underwater)
        float _WaveTime;

        float4 Frag(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;
            float t = _WaveTime * _Waves.z;
            float f = _Waves.y;
            float2 offset;
            if (_Waves.w < 0.5)
            {
                // heat: fine, fast, rising ripples; strongest at the bottom of the screen
                float w = sin(uv.y * f * 1.7 - t * 2.3) * 0.6 + sin((uv.x * 1.3 + uv.y) * f * 2.9 - t * 3.1) * 0.4;
                float h = sin(uv.x * f * 2.1 + t * 1.7) * 0.5;
                float weight = lerp(1.0, 0.35, uv.y);
                offset = float2(w, h * 0.6) * _Waves.x * weight;
            }
            else
            {
                // water: slow, broad sway
                offset = float2(sin(uv.y * f + t), cos(uv.x * f * 0.8 + t * 0.9)) * _Waves.x;
            }
            return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + offset);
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
