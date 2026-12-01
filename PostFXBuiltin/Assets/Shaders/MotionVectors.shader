// Motion vectors for the temporal upscaler (FSR 3): Unity's own camera motion vectors come from its depth texture,
// which has no blocks in this game (their shader has no ShadowCaster pass). Here the world position of every pixel is
// rebuilt from the mod's scene depth (raw device depth, rendered with the jittered projection) and projected with this
// and the previous frame's non-jittered view-projection: camera motion only, without the jitter.
// Output: (uv now - uv before) in Unity's texture convention, like _CameraMotionVectorsTexture.
Shader "Hidden/BlockStory/MotionVectors"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _BS_MVDepth;
            float4 _BS_MVZ;                      // the world camera's _ZBufferParams
            float4x4 _BS_MVCurVP, _BS_MVPrevVP;  // non-jittered view-projection (GL convention), now / previous frame
            float4 _BS_MVCam;
            float4 _BS_MVRayBL, _BS_MVRayBR, _BS_MVRayTL, _BS_MVRayTR;   // view rays with dot(ray, forward) = 1

            float4 frag(v2f_img i) : SV_Target
            {
                float raw = tex2Dlod(_BS_MVDepth, float4(i.uv, 0, 0)).r;
                float eye = 1.0 / (_BS_MVZ.z * raw + _BS_MVZ.w);
                float3 ray = lerp(lerp(_BS_MVRayBL.xyz, _BS_MVRayBR.xyz, i.uv.x), lerp(_BS_MVRayTL.xyz, _BS_MVRayTR.xyz, i.uv.x), i.uv.y);
                float3 P = _BS_MVCam.xyz + ray * eye;
                float4 c = mul(_BS_MVCurVP, float4(P, 1));
                float4 p = mul(_BS_MVPrevVP, float4(P, 1));
                if (p.w <= 1e-4 || c.w <= 1e-4) return 0;
                float2 cu = c.xy / c.w * 0.5 + 0.5;
                float2 pu = p.xy / p.w * 0.5 + 0.5;
                return float4(cu - pu, 0, 1);
            }
            ENDCG
        }
    }
}
