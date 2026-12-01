// Replacement shader for the mod's helper cameras ("scene G-buffer" and the character shadow map).
// Block Story's block shaders have no ShadowCaster pass, so blocks never reach Unity's _CameraDepthTexture.
// The helper camera re-renders the scene with this shader into two targets:
//   SV_Target0 (RFloat): raw device depth (bound as _CameraDepthTexture for AO, DoF, god rays, voxel lighting)
//   SV_Target1 (ARGB32, linear): what the game itself lights blocks with, decoded exactly like UBuild/Earth does:
//       R = surface code / 255 (0 other, 1..6 block face +X -X +Y -Y +Z -Z as seen, 7 plant)
//       G = sky light (0..1), B = block (torch/lamp) light (0..1), A = luminance of the material's _SunLight
// Block vertex colours: rgb = ((normal + 1) << 6) | torch light (sum of 4 blocks, 0..60), a = sky light (0..60).
// Leaves sway and are alpha-tested exactly like UBuild/Earth_Transparent, so holes in the depth match the picture.
Shader "Hidden/BlockStory/SceneDepth"
{
    CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _MainTex;
        float4 _MainTex_ST;
        float _Cutoff;
        float4 _SunLight;
        float _InteractiveLeaves, _WindStrength, _WindSpeed, _SwayVertical, _SwayHorizontal;
        float4 _WindDirection;
        float _BS_Kind;
        float4 _BS_CutoutMode;   // x: plants/models alpha-tested (1) or left out (0); y: block faces alpha-tested (1) or solid (0)

        struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; float2 uv3 : TEXCOORD2; float4 color : COLOR; };
        struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 color : TEXCOORD1; float3 opos : TEXCOORD2; };
        // SV_Target3: depth again, but liquids keep out of it (their pass masks it): the bottom under the water
        struct FOut { float4 depth : SV_Target0; float4 gbuf : SV_Target1; float4 light : SV_Target2; float4 odepth : SV_Target3; };

        // the game's leaf sway (UBuild/Earth*, vertex program), uv3 = (sway enabled, sway strength)
        float3 Sway(float3 v, float2 uv3)
        {
            if (_InteractiveLeaves < 0.5 || uv3.x < 0.5) return v;
            float3 cell = floor(v + 0.5);
            float h = frac(sin(dot(cell, float3(12.9898, 78.233, 45.164))) * 43758.5469);
            float s = sin(_WindSpeed * _Time.y * (h * 0.4 + 0.8) + h * 6.283185);
            float f = (h * 0.6 + 0.7) * s * uv3.y;
            float2 wind = 2.0 * _WindStrength * _WindDirection.xz;
            float side = f * _SwayHorizontal;
            return v + float3(side * wind.x, f * _SwayVertical, side * wind.y);
        }

        v2f vert(appdata v)
        {
            v2f o;
            float3 p = Sway(v.vertex.xyz, v.uv3);
            o.pos = UnityObjectToClipPos(float4(p, 1));
            o.uv = v.uv;
            o.color = v.color;
            o.opos = p;
            return o;
        }

        float3 BlockNormal(float4 c) { return floor(c.rgb * 4.0 - 1.0); }

        // the block selection outline (UBuild/Outline): only its visible edges are flagged (code 15)
        // SelectorMaterial: _InnerOutline 0.956 / _OuterOutline 0.962 (the thin line the game draws), LOD3 0.54 / 1.0
        // (a thick band of a low-quality fallback) - taking LOD3 flagged most of the selected face, so it lost all shading
        float _InnerOutline, _OuterOutline, _InnerOutlineLOD3, _OuterOutlineLOD3;
        FOut fragOverlay(v2f i)
        {
            float2 a = abs(i.uv - 0.5) * 2.0;
            float inner = _InnerOutline > 0.5 ? _InnerOutline : (_InnerOutlineLOD3 > 0.01 ? _InnerOutlineLOD3 : 0.9);
            float outer = _InnerOutline > 0.5 ? max(_OuterOutline, inner + 0.004) : (_OuterOutlineLOD3 > inner + 0.001 ? _OuterOutlineLOD3 : 0.97);
            float2 t = saturate((a - inner) / (outer - inner));
            float e = max(t.x * t.x * (3.0 - 2.0 * t.x), t.y * t.y * (3.0 - 2.0 * t.y));
            if (e < 0.05) discard;
            FOut o;
            o.depth = 0;
            o.gbuf = float4(15.0 / 255.0, 0, 0, 0);
            o.light = 0;
            o.odepth = 0;
            return o;
        }

        FOut Output(v2f i, bool plant, bool back)
        {
            FOut o;
            o.depth = float4(i.pos.z, 0, 0, 0);
            o.odepth = float4(i.pos.z, 0, 0, 1);         // alpha 1: written (the transparent pass blends target 3 by it)
            o.gbuf = 0;
            o.light = 0;
            float3 n = BlockNormal(i.color);
            float3 an = abs(n);
            float sunLum = saturate(dot(_SunLight.rgb, float3(0.299, 0.587, 0.114)));
            bool block = all(an <= 1.0) && abs(an.x + an.y + an.z - 1.0) < 0.01 && sunLum > 0.0005;
            if (block)
            {
                if (back) n = -n;                          // inner side of a leaf/glass face: the side we see
                float4 l4 = frac(i.color * 4.0);          // same decode as the game's vertex shader
                float code = plant ? 7.0 : dot(an, float3(1, 3, 5)) + ((n.x + n.y + n.z) < 0 ? 1.0 : 0.0);
                o.gbuf = float4(code / 255.0, saturate(l4.a / 0.9412), saturate(max(l4.r, max(l4.g, l4.b)) / 0.9412), sunLum);
                o.light = float4(saturate(l4.rgb / 0.9412), 1);              // the game's block light, per colour channel
            }
            return o;
        }

        // the game's sky dome (Custom/SphereSkybox*, tagged 9 by the mod) is "Opaque" too: keep it out, the sky stays far
        FOut fragOpaque(v2f i)
        {
            if (round(_BS_Kind) == 9) discard;
            return Output(i, false, false);
        }

        FOut fragCutout(v2f i, float facing : VFACE)
        {
            // _BS_Kind is set on the game's materials by the mod: 1 plants (UBuild/Cross), 2 transparent blocks
            // (leaves, cactus, ice, glass), 3 solid blocks, 4 models. Block faces carry one constant UV per face, but
            // the GPU interpolates it with tiny rounding errors (bigger for higher atlas tile numbers), so a per-pixel
            // "does the UV change?" test misread random block pixels as plants - that was the leaf/cactus/ice noise.
            int kind = (int)round(_BS_Kind);
            bool plant;
            if (kind == 1 || kind == 4) plant = true;
            else if (kind == 2 || kind == 3) plant = false;
            else
            {
                float2 w = fwidth(i.uv);
                plant = any(w > 2e-5 + 1e-6 * abs(i.uv));   // fallback, tolerant of the rounding noise
            }
            float a = 1;
            if (plant)
            {
                if (_BS_CutoutMode.x < 0.5) discard;
                a = tex2D(_MainTex, i.uv * _MainTex_ST.xy + _MainTex_ST.zw).a;
            }
            else if (_BS_CutoutMode.y > 0.5)
            {
                // leaves/glass: the atlas tile comes from uv.y, the position inside the tile from the block position
                float3 n = BlockNormal(i.color);
                float t = i.uv.y * 0.03125;
                float2 tile = float2(floor(t), frac(t) * 32.0);
                float2 baseUv = tile * _MainTex_ST.xy + _MainTex_ST.zw;
                float2 r2 = float2(n.y - n.z, n.x);
                float3 r4 = float3(-n.x * n.y, n.x * n.x - n.z * (n.y - n.z), (n.y - n.z) * n.y);
                float2 c = float2(dot(r2, i.opos.xz), dot(r4, i.opos));
                float2 gx = clamp(ddx(c), -0.5, 0.5) * _MainTex_ST.xy;
                float2 gy = clamp(ddy(c), -0.5, 0.5) * _MainTex_ST.xy;
                a = tex2Dgrad(_MainTex, frac(c) * _MainTex_ST.xy + baseUv, gx, gy).a;
            }
            if (a < _Cutoff) discard;
            FOut o = Output(i, plant, !plant && facing < 0);
            if (kind == 4) { o.gbuf = 0; o.light = 0; }      // models: lit like mobs (no block data)
            return o;
        }

        // Transparent queue: water (kind 5) goes in as a surface (codes 8..13 = water face 1..6), so reflections know
        // where it is; tagged transparent blocks/models as above; everything else (particles, clouds...) stays out.
        FOut fragTransparent(v2f i, float facing : VFACE)
        {
            int kind = (int)round(_BS_Kind);
            if (kind == 2 || kind == 4) return fragCutout(i, facing);
            if (kind != 5) discard;
            FOut o = Output(i, false, false);
            o.odepth = 0;                                   // alpha 0: the liquid leaves the depth without liquids alone
            float code = round(o.gbuf.r * 255.0);
            if (code < 1 || code > 6)
            {
                float3 n = BlockNormal(i.color);
                code = 3;                                   // unknown: treat as the water's top
                float4 l4 = frac(i.color * 4.0);
                o.gbuf.gba = float3(saturate(l4.a / 0.9412), saturate(max(l4.r, max(l4.g, l4.b)) / 0.9412),
                                    saturate(dot(_SunLight.rgb, float3(0.299, 0.587, 0.114))));
                o.light = float4(saturate(l4.rgb / 0.9412), 1);
            }
            o.gbuf.r = (code + 7.0) / 255.0;
            return o;
        }
    ENDCG

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass { ZWrite On ZTest LEqual Cull Back
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragOpaque
            #pragma target 3.0
            ENDCG }
    }
    SubShader
    {
        Tags { "RenderType" = "TransparentCutout" }
        Pass { ZWrite On ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragCutout
            #pragma target 3.0
            ENDCG }
    }
    // (No "Overlay" subshader any more: the block selection outline stays out of the G-buffer, the block under it
    // keeps its own data and is lit like any other. Flagging the outline's band - its width depends on the game's
    // quality level - left a ring on the selected block without any of the mod's lighting.)
    SubShader
    {
        Tags { "RenderType" = "Transparent" }
        // Target 3 (depth without liquids) blends by the output's alpha: liquids keep what is behind them, transparent
        // blocks and models in this queue (also chunk meshes drawn here) write themselves - a mask of the whole target
        // left those out, and the caustics found no bottom under them
        Pass { ZWrite On ZTest LEqual Cull Off
            Blend 3 SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragTransparent
            #pragma target 3.0
            ENDCG }
    }
}
