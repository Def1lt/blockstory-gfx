// Screen-space sun shadows for Block Story (Post Processing Stack v2 custom effect).
// For every pixel, march a short ray towards the sun through the depth buffer; if the ray goes behind
// geometry (a tree, wall, roof...) the pixel is in shadow.
// Pass 0: shadow mask   Pass 1: depth-aware blur   Pass 2: composite
Shader "Hidden/BlockStory/SunShadows"
{
    HLSLINCLUDE
        #include "Packages/com.unity.postprocessing/PostProcessing/Shaders/StdLib.hlsl"

        TEXTURE2D_SAMPLER2D(_MainTex, sampler_MainTex);
        TEXTURE2D_SAMPLER2D(_CameraDepthTexture, sampler_CameraDepthTexture);
        TEXTURE2D_SAMPLER2D(_ShadowMask, sampler_ShadowMask);
        float4 _MainTex_TexelSize;

        float3 _CamPos, _CamFwd, _LightDir;
        float3 _RayBL, _RayBR, _RayTL, _RayTR;   // frustum corner rays, scaled so dot(ray, camFwd) == 1
        float4x4 _ViewProj;                      // non-GPU (OpenGL style) view-projection, matches viewport uv
        float4 _Params;                          // x = max distance, y = thickness, z = strength, w = steps
        float4 _ScreenSize;                      // xy = size, zw = 1/size

        float RawDepth(float2 uv) { return SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, sampler_CameraDepthTexture, uv, 0); }

        float3 WorldPos(float2 uv, float eye)
        {
            float3 ray = lerp(lerp(_RayBL, _RayBR, uv.x), lerp(_RayTL, _RayTR, uv.x), uv.y);
            return _CamPos + ray * eye;
        }

        float IGN(float2 p) { return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715)))); }

        float4 FragMask(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;
            float raw = RawDepth(uv);
            if (Linear01Depth(raw) > 0.5) return 1;                       // sky
            float eye = LinearEyeDepth(raw);
            float3 P = WorldPos(uv, eye);

            // surface normal from neighbouring depths
            float3 Px = WorldPos(uv + float2(_ScreenSize.z, 0), LinearEyeDepth(RawDepth(uv + float2(_ScreenSize.z, 0))));
            float3 Py = WorldPos(uv + float2(0, _ScreenSize.w), LinearEyeDepth(RawDepth(uv + float2(0, _ScreenSize.w))));
            float3 N = normalize(cross(Py - P, Px - P));
            if (dot(N, _CamPos - P) < 0) N = -N;

            float3 L = _LightDir;
            if (dot(N, L) <= 0.02) return 1;          // faces turned away from the sun: the game's own lighting handles them

            int steps = (int)_Params.w;
            float noise = IGN(uv * _ScreenSize.xy);
            float3 start = P + N * (0.03 + 0.002 * eye) + L * 0.02;
            float occ = 0;
            [loop] for (int s = 1; s <= steps; s++)
            {
                float f = (s - noise) / steps;
                float t = _Params.x * f * f;
                float3 S = start + L * t;
                float4 clip = mul(_ViewProj, float4(S, 1));
                if (clip.w <= 0) break;
                float2 suv = clip.xy / clip.w * 0.5 + 0.5;
                if (any(suv < 0) || any(suv > 1)) break;
                float sEye = dot(S - _CamPos, _CamFwd);
                float sceneEye = LinearEyeDepth(RawDepth(suv));
                float d = sEye - sceneEye;
                if (d > 0.03 + 0.003 * sEye && d < _Params.y)
                {
                    occ = 1 - f * f * 0.5;            // far occluders give slightly softer shadow
                    break;
                }
            }
            return 1 - occ;
        }

        float4 FragBlur(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;
            float centerEye = LinearEyeDepth(RawDepth(uv));
            float sum = 0, wsum = 0;
            [unroll] for (int y = -2; y <= 2; y++)
            [unroll] for (int x = -2; x <= 2; x++)
            {
                float2 o = float2(x, y) * _ScreenSize.zw * 1.5;
                float e = LinearEyeDepth(RawDepth(uv + o));
                float w = exp(-abs(e - centerEye) / (0.05 * centerEye + 0.1)) * (1.0 / (1.0 + x * x + y * y));
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + o).r * w;
                wsum += w;
            }
            return sum / max(wsum, 1e-4);
        }

        float4 FragComposite(VaryingsDefault i) : SV_Target
        {
            float4 col = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.texcoord);
            float lit = SAMPLE_TEXTURE2D(_ShadowMask, sampler_ShadowMask, i.texcoord).r;
            col.rgb *= lerp(1.0 - _Params.z, 1.0, lit);
            return col;
        }
    ENDHLSL

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragMask
            #pragma target 3.5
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
