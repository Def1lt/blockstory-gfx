// Glow of the item in the player's hand (drawn into the camera that renders it - usually the game's weapon camera,
// which has no post-processing, so the glow brings its own small bloom).
// Pass 0: the item into a glow buffer   Pass 1: the item's bright core onto the camera (depth-tested)
// Pass 2: separable blur                Pass 3: the blurred halo added onto the camera
// The glow comes from: the bright parts of the item's texture (tinted by the item's magic), its emission map, and a
// sharp sun glint computed from the mesh normals (metal blades flash when they catch the sun).
Shader "Hidden/BlockStory/ItemGlow"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _EmissionMap ("Emission", 2D) = "black" {}
        _EmissionColor ("Emission colour", Color) = (0, 0, 0, 0)
        _BS_GlowTint ("Glow tint", Vector) = (0, 0, 0, 1)
        _BS_GlowParams ("Glow params", Vector) = (0, 0, 70, 0)
    }
    CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _MainTex;
        float4 _MainTex_ST;
        sampler2D _EmissionMap;
        float4 _EmissionColor;
        float4 _BS_GlowTint;     // rgb = magic tint x strength, a = texture brightness threshold
        float4 _BS_GlowParams;   // x = emission map weight, y = glint strength, z = glint sharpness, w = keep texture colour
        float4 _BS_SpecDir;      // xyz = direction towards the sun / moon
        float4 _BS_SpecCol;      // rgb = its colour
        float _BS_Core;          // strength of the sharp core on the item itself
        float _BS_HaloK;         // strength of the blurred halo
        float4 _BS_BlurDir;      // xy = blur step (uv)
        sampler2D _BS_GlowSrc;

        struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 n : TEXCOORD1; float3 w : TEXCOORD2; };

        v2f vert(appdata_base v)
        {
            v2f o;
            o.pos = UnityObjectToClipPos(v.vertex);
            o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
            o.n = UnityObjectToWorldNormal(v.normal);
            o.w = mul(unity_ObjectToWorld, v.vertex).xyz;
            return o;
        }

        float3 Glow(v2f i)
        {
            float4 t = tex2D(_MainTex, i.uv);
            if (t.a < 0.3) discard;
            float lum = dot(t.rgb, float3(0.3, 0.59, 0.11));
            float th = _BS_GlowTint.a;
            float b = saturate((lum - th) / max(1.0 - th, 0.05));
            float strength = max(_BS_GlowTint.r, max(_BS_GlowTint.g, _BS_GlowTint.b));
            float3 c = b * b * lerp(_BS_GlowTint.rgb, t.rgb / max(lum, 0.05) * 0.6 * strength, _BS_GlowParams.w);
            c += tex2D(_EmissionMap, i.uv).rgb * _EmissionColor.rgb * _BS_GlowParams.x;
            // sun glint
            float3 N = normalize(i.n);
            float3 V = normalize(_WorldSpaceCameraPos - i.w);
            if (dot(N, V) < 0) N = -N;                                   // thin two-sided blades
            float3 R = reflect(-_BS_SpecDir.xyz, N);
            float s = pow(saturate(dot(R, V)), _BS_GlowParams.z) * _BS_GlowParams.y;
            return c + s * _BS_SpecCol.rgb * (0.4 + 0.6 * lum);
        }

        float4 fragMask(v2f i) : SV_Target { return float4(Glow(i), 1); }
        float4 fragCore(v2f i) : SV_Target { return float4(Glow(i) * _BS_Core, 0); }

        float4 fragBlur(v2f_img i) : SV_Target
        {
            float2 d = _BS_BlurDir.xy;
            float4 s = tex2D(_MainTex, i.uv) * 0.2270;
            s += (tex2D(_MainTex, i.uv + d * 1.3846) + tex2D(_MainTex, i.uv - d * 1.3846)) * 0.3162;
            s += (tex2D(_MainTex, i.uv + d * 3.2308) + tex2D(_MainTex, i.uv - d * 3.2308)) * 0.0703;
            return s;
        }

        float4 fragHalo(v2f_img i) : SV_Target
        {
            return float4(tex2D(_MainTex, i.uv).rgb * _BS_HaloK, 0);
        }
    ENDCG

    SubShader
    {
        Pass { ZTest Always ZWrite Off Cull Off Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragMask
            ENDCG }
        Pass { ZTest LEqual ZWrite Off Cull Off Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragCore
            ENDCG }
        Pass { ZTest Always ZWrite Off Cull Off
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragBlur
            ENDCG }
        Pass { ZTest Always ZWrite Off Cull Off Blend One One
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragHalo
            ENDCG }
    }
}
