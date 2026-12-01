// Render Scale (the mod's "RENDER METHOD"): the main camera renders at a lower or higher resolution than the screen,
// these passes bring the image to the screen size.
//   Pass 0: AMD FidelityFX FSR 1 EASU - edge adaptive spatial upscaling (render resolution -> screen resolution)
//   Pass 1: AMD FidelityFX FSR 1 RCAS - robust contrast adaptive sharpening (after EASU)
//   Pass 2: downscale for supersampling (render scale > 100%, like DSR): 4 bilinear taps = box filter at 2x
//   Pass 3: plain bilinear (the "Bilinear" upscaler)
// FSR 1 headers: FSR/ffx_a.h, FSR/ffx_fsr1.h - Copyright (c) 2021 Advanced Micro Devices, Inc., MIT license (FSR/LICENSE.txt).
// Pixel positions come from the texture coordinate (not SV_Position), so they follow Unity's texture orientation on every API.
Shader "Hidden/BlockStory/Upscale"
{
    Properties { _MainTex ("Source", 2D) = "white" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 5.0
            #include "UnityCG.cginc"
            #define A_GPU 1
            #define A_HLSL 1
            #include "FSR/ffx_a.h"
            Texture2D _MainTex;
            SamplerState sampler_MainTex;
            float4 _EasuCon0, _EasuCon1, _EasuCon2, _EasuCon3;
            float4 _OutSize;     // xy = output size, zw = 1 / output size
            AF4 FsrEasuRF(AF2 p) { return _MainTex.GatherRed(sampler_MainTex, p); }
            AF4 FsrEasuGF(AF2 p) { return _MainTex.GatherGreen(sampler_MainTex, p); }
            AF4 FsrEasuBF(AF2 p) { return _MainTex.GatherBlue(sampler_MainTex, p); }
            #define FSR_EASU_F 1
            #include "FSR/ffx_fsr1.h"
            float4 frag(v2f_img i) : SV_Target
            {
                AU2 ip = AU2(min(floor(i.uv * _OutSize.xy), _OutSize.xy - 1.0));
                AF3 c;
                FsrEasuF(c, ip, asuint(_EasuCon0), asuint(_EasuCon1), asuint(_EasuCon2), asuint(_EasuCon3));
                return float4(saturate(c), 1);
            }
            ENDHLSL
        }

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 5.0
            #include "UnityCG.cginc"
            #define A_GPU 1
            #define A_HLSL 1
            #include "FSR/ffx_a.h"
            Texture2D _MainTex;
            SamplerState sampler_MainTex;
            float4 _RcasCon;
            float4 _OutSize;
            AF4 FsrRcasLoadF(ASU2 p) { return _MainTex.Load(int3(p, 0)); }
            void FsrRcasInputF(inout AF1 r, inout AF1 g, inout AF1 b) {}
            #define FSR_RCAS_F 1
            #include "FSR/ffx_fsr1.h"
            float4 frag(v2f_img i) : SV_Target
            {
                AU2 ip = AU2(min(floor(i.uv * _OutSize.xy), _OutSize.xy - 1.0));
                AF3 c;
                FsrRcasF(c.r, c.g, c.b, ip, asuint(_RcasCon));
                return float4(saturate(c), 1);
            }
            ENDHLSL
        }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _OutSize;
            float4 frag(v2f_img i) : SV_Target
            {
                float2 o = _OutSize.zw * 0.25;
                float3 c = tex2D(_MainTex, i.uv + float2(-o.x, -o.y)).rgb + tex2D(_MainTex, i.uv + float2(o.x, -o.y)).rgb
                         + tex2D(_MainTex, i.uv + float2(-o.x, o.y)).rgb + tex2D(_MainTex, i.uv + float2(o.x, o.y)).rgb;
                return float4(c * 0.25, 1);
            }
            ENDCG
        }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 frag(v2f_img i) : SV_Target { return float4(tex2D(_MainTex, i.uv).rgb, 1); }
            ENDCG
        }
    }
}
