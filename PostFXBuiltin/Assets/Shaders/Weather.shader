// Rain effects for Block Story (the drops themselves are world-space particles, Hidden/BlockStory/RainDrop):
// splashes on the ground and on water, and the grey veil of heavy rain.
// (old header) Shader rain for Block Story (replaces the game's rain particles while the mod's advanced graphics are on).
// Five layers of streaks on cylinders around the camera (near ones big and fast, far ones fine), slanted by the game's
// wind. A streak is drawn only if that point of the air is in front of the scene and open to the sky (the mod keeps
// a height map of the highest block in every column), so rain stops at roofs, tree crowns and walls.
// Plus: splashes on the ground and on water, and a grey veil that swallows the distance in heavy rain.
Shader "Hidden/BlockStory/Weather"
{
    HLSLINCLUDE
        #include "Packages/com.unity.postprocessing/PostProcessing/Shaders/StdLib.hlsl"

        TEXTURE2D_SAMPLER2D(_MainTex, sampler_MainTex);
        TEXTURE2D_SAMPLER2D(_CameraDepthTexture, sampler_CameraDepthTexture);
        TEXTURE2D_SAMPLER2D(_BS_GBuffer, sampler_BS_GBuffer);
        Texture2D<float> _RainHeight;        // top of the highest block per column (byte), 0 = open

        float3 _VoxelOrigin;
        float _VoxelSize;
        float3 _CamPos, _CamFwd;
        float3 _RayBL, _RayBR, _RayTL, _RayTR;
        float4 _Rain;       // x = density 0..1+, y = time, z = wind across the view (m/s, clamped), w = unused
        float4 _RainColor;  // rgb = light caught by the drops, a = lightning flash
        float4 _Rain2;      // x = radians per pixel, y = veil strength, z = splash strength, w = streak brightness

        float RawDepth(float2 uv) { return SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, sampler_CameraDepthTexture, uv, 0); }
        float3 RayDir(float2 uv) { return lerp(lerp(_RayBL, _RayBR, uv.x), lerp(_RayTL, _RayTR, uv.x), uv.y); }

        float Hash21(float2 p)
        {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }

        // world y of the top of the highest block above this column (very low when open or unknown)
        float RoofY(float2 xz)
        {
            int2 c = (int2)floor(xz - _VoxelOrigin.xz);
            if (any(c < 0) || any(c >= (int)_VoxelSize)) return -1e6;
            float v = _RainHeight.Load(int3(c, 0)) * 255.0;
            return v < 0.5 ? -1e6 : _VoxelOrigin.y + v;
        }

        // one layer of streaks on a cylinder of radius r around the camera
        float StreakLayer(float3 dir, float r, float cellW, float cellH, float fall, float sceneDist, float seed)
        {
            float hl = length(dir.xz);
            float t = r / max(hl, 1e-3);                       // along the view ray to the cylinder
            if (t > sceneDist) return 0;                        // behind a wall, the ground, a mob...
            float3 P = _CamPos + dir * t;
            if (P.y < RoofY(P.xz)) return 0;                    // under a roof or a tree

            float nCells = max(3.0, floor(6.2831853 * r / cellW));
            float az = atan2(dir.x, dir.z) / 6.2831853 + 0.5;
            float windT = _Rain.z;                              // one lean for the whole view: rain just tilts with the wind
            float s = az * nCells * cellW;                      // metres around the cylinder
            float y = P.y + _Rain.y * fall;                     // drops fall: the pattern moves up in this frame
            s += -windT * _Rain.y + y * windT / fall;           // drift with the wind, streaks lean along their motion
            float2 g = float2(s / cellW, y / cellH);
            float2 cell = floor(g);
            cell.x -= nCells * floor(cell.x / nCells);          // seamless all the way round
            float2 f = frac(g);
            float h1 = Hash21(cell + seed), h2 = Hash21(cell + seed * 1.7 + 7.31), h3 = Hash21(cell + seed * 2.3 + 3.17);
            if (h1 > saturate(_Rain.x) * 0.92 + 0.03) return 0;  // light rain: fewer drops
            float x0 = 0.12 + 0.76 * h2;
            float len = 0.3 + 0.35 * h3;
            float y0 = frac(h2 * 7.31 + h3 * 3.7) * (1.0 - len);
            float along = (f.y - y0) / len;
            if (along < 0 || along > 1) return 0;
            float width = max(_Rain2.x * t * 0.75, 0.0015) / cellW;   // under a pixel wide: fine streaks
            float dx = (f.x - x0) / width;
            return exp(-dx * dx) * sin(along * 3.14159) * (0.55 + 0.45 * h2);
        }

        float4 _BS_ScreenDrops;    // x = amount, y = aspect, z = time

        float DHash(float2 p) { p = frac(p * float2(443.897, 441.423)); p += dot(p, p.yx + 19.19); return frac((p.x + p.y) * p.x); }

        // drops sitting on the lens: each cell may hold one, it slowly slides down and dries
        float2 LensDrops(float2 uv, out float rim)
        {
            rim = 0;
            float2 off = 0;
            float amount = _BS_ScreenDrops.x;
            [unroll] for (int layer = 0; layer < 2; layer++)
            {
                float scale = layer == 0 ? 7.0 : 13.0;
                float2 p = float2(uv.x * _BS_ScreenDrops.y, uv.y) * scale + layer * 3.7;
                float2 cell = floor(p);
                float h = DHash(cell);
                if (h > amount * (layer == 0 ? 0.8 : 1.0)) continue;
                float life = frac(_BS_ScreenDrops.z * (0.03 + 0.04 * h) + h * 7.0);
                float2 c = (float2(DHash(cell + 3.1), DHash(cell + 5.7)) - 0.5) * 0.55;
                c.y += 0.25 - life * 0.45 * DHash(cell + 8.3);
                float r = (0.12 + 0.2 * DHash(cell + 1.9)) * (1.0 - 0.5 * life);
                float2 dd = frac(p) - 0.5 - c;
                dd.y *= 1.25;
                float len = length(dd) / r;
                if (len >= 1.0) continue;
                float fade = 1.0 - life * life;
                off += -dd / r * 0.045 * fade * (1.0 - len * len) / scale * 7.0;
                rim = max(rim, smoothstep(0.7, 1.0, len) * fade);
            }
            return off;
        }

        float4 FragRain(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;
            float4 col = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv);
            float k = _Rain.x;
            float raw = RawDepth(uv);
            float3 rd = RayDir(uv);
            float rl = length(rd);
            float3 dir = rd / rl;
            bool sky = Linear01Depth(raw) > 0.99;

            if (_BS_ScreenDrops.x > 0.01)
            {
                float rim;
                float2 off = LensDrops(uv, rim);
                if (dot(off, off) > 0) col = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + off);
                col.rgb *= 1.0 - 0.18 * rim;
            }
            if (k < 0.003) return col;
            float sceneDist = sky ? 1e6 : LinearEyeDepth(raw) * rl;
            float3 dropLight = _RainColor.rgb * (1.0 + 5.0 * _RainColor.a);

            // grey veil: heavy rain swallows the distance (only where the camera is out in the open)
            float open = _CamPos.y >= RoofY(_CamPos.xz) ? 1.0 : 0.4;
            if (!sky)
            {
                float veil = (1.0 - exp(-sceneDist * 0.01 * _Rain2.y * saturate(k))) * 0.55 * open;
                col.rgb = lerp(col.rgb, dropLight * 0.6, veil);
            }

            // splashes on the ground and on water
            float4 gb = SAMPLE_TEXTURE2D_LOD(_BS_GBuffer, sampler_BS_GBuffer, uv, 0);
            int code = (int)round(gb.r * 255.0);
            if ((code == 3 || code == 10) && gb.g > 0.8 && sceneDist < 30.0 && _Rain2.z > 0.001)
            {
                float3 P = _CamPos + dir * sceneDist;
                if (P.y >= RoofY(P.xz) - 0.05)
                {
                    float2 xz = (P.xz - floor(P.xz / 512.0) * 512.0) * 3.0;
                    float2 cell = floor(xz);
                    float h = Hash21(cell), h2 = Hash21(cell + 5.3), h3 = Hash21(cell + 9.1);
                    float period = lerp(1.4, 0.45, saturate(k));
                    float ph = frac(_Rain.y / period + h);
                    if (h2 < saturate(k) && ph < 0.3)
                    {
                        float2 c = frac(xz) - (0.25 + 0.5 * float2(h2, h3));
                        float r = length(c);
                        float x = (r - ph * 0.9) * 30.0;
                        float spl = exp(-x * x) * (1.0 - ph / 0.3) + exp(-r * r * 900.0) * (1.0 - ph / 0.3) * 0.6;
                        col.rgb += dropLight * spl * 0.35 * _Rain2.z * (1.0 - sceneDist / 30.0);
                    }
                }
            }

            return col;
        }
    ENDHLSL

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragRain
            #pragma target 4.5
        ENDHLSL }
    }
}
