// build 4.29.2b
// Voxel lighting for Block Story (Post Processing Stack v2 custom effect).
//
// The game lights blocks only with "sky light" (Minecraft-like, flood-filled per block) + torch light:
//     colour = albedo * (torch + sky * _SunLight)          (no sun direction at all)
// so faces turned away from the sun look as bright as lit ones, and the game's own "shadows" fall straight down
// under overhangs. This effect re-lights the frame:
//     wanted = torch * ao + sun * (sky * ao * (1 - k) + k * direct)
//     direct = N.L * (voxel ray towards the sun reaches the sky) * (no character in the way)
// and multiplies every block pixel by wanted / game.
//
// Inputs: _CameraDepthTexture (full scene depth), _BS_GBuffer (surface code, sky, torch, sun luminance, written by
// Hidden/BlockStory/SceneDepth), _VoxelTex (3D occupancy around the player: 0 empty, 0.25 plant, 0.38 fence post,
// 0.5 leaves, 1 solid), _CharShadowTex (depth of mobs/NPCs/player seen from the sun), _CapsA/_CapsB (capsules of
// the nearest characters: soft contact shadow under them, sun shadow fallback outside the character shadow map).
// Pass 0: compute (R = direct light, G = AO, B = surface code, A = character contact shadow)
// Pass 1: depth/surface-aware blur of R and A          Pass 2: composite
// Pass 6: temporal resolve of the light (previous frame reprojected, full resolution: r direct, g AO, b eye depth, a contact)
// Pass 7: temporal resolve of the light shafts (quarter resolution: r shafts, g eye depth)
Shader "Hidden/BlockStory/VoxelLighting"
{
    HLSLINCLUDE
        #include "Packages/com.unity.postprocessing/PostProcessing/Shaders/StdLib.hlsl"
        #include "Clouds.hlsl"

        TEXTURE2D_SAMPLER2D(_MainTex, sampler_MainTex);
        TEXTURE2D_SAMPLER2D(_CameraDepthTexture, sampler_CameraDepthTexture);
        TEXTURE2D_SAMPLER2D(_VoxelLightTex, sampler_VoxelLightTex);
        TEXTURE2D_SAMPLER2D(_BS_GBuffer, sampler_BS_GBuffer);
        Texture3D<float> _VoxelTex;
        Texture2D<float> _CharShadowTex;

        float3 _VoxelOrigin;
        float _VoxelSize;
        float3 _CamPos, _CamFwd, _LightDir;
        float3 _RayBL, _RayBR, _RayTL, _RayTR;
        float4 _Params;      // x = sun share k, y = AO strength, z = max shadow steps, w = character shadow strength
        float4 _Params2;     // x = pixel (blocky) shadows
        float4 _ScreenSize;  // xy = size, zw = 1/size
        float4 _LightTexel;  // xy = texel of the light texture, z = 1 full / 2 half resolution
        float4 _CapsA[16];   // xyz = end A, w = radius
        float4 _CapsB[16];   // xyz = end B
        float _CapsCount;
        float4x4 _CharShadowMatrix;
        float4 _CharShadowParams;   // x = map resolution, y = depth bias, z = ready, w = filter radius (texels)
        float4 _BS_TJit;     // xy = uv offset of this frame's light samples, z = temporal noise offset, w = blur radius
        float _BS_LightFull; // global: 1 = _VoxelLightTex is the full-resolution temporal result
        float4x4 _BS_PrevVP; // previous frame's view-projection
        float4 _BS_TAcc;     // x = history weight, y = light history valid, z = shaft history valid

        float RawDepth(float2 uv) { return SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, sampler_CameraDepthTexture, uv, 0); }
        float3 WorldPos(float2 uv, float eye)
        {
            float3 ray = lerp(lerp(_RayBL, _RayBR, uv.x), lerp(_RayTL, _RayTR, uv.x), uv.y);
            return _CamPos + ray * eye;
        }
        float IGN(float2 p) { return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715)))); }
        float Hash3(float3 c) { return frac(sin(dot(c, float3(12.9898, 78.233, 45.164))) * 43758.5469); }

        // surface data written by the helper camera
        struct Surf { int code; float sky; float blk; float sunLum; };
        Surf ReadSurf(float2 uv)
        {
            float4 g = SAMPLE_TEXTURE2D_LOD(_BS_GBuffer, sampler_BS_GBuffer, uv, 0);
            Surf s;
            s.code = (int)round(g.r * 255.0);
            if (s.code > 15) s.code = 0;               // 8..13 = water, 15 = selection outline
            s.sky = g.g; s.blk = g.b; s.sunLum = g.a;
            return s;
        }
        float3 FaceNormal(int code)
        {
            if (code == 1) return float3(1, 0, 0);
            if (code == 2) return float3(-1, 0, 0);
            if (code == 3) return float3(0, 1, 0);
            if (code == 4) return float3(0, -1, 0);
            if (code == 5) return float3(0, 0, 1);
            return float3(0, 0, -1);
        }

        // occupancy of one voxel; -1 outside the volume
        float Occ(int3 c)
        {
            if (any(c < 0) || any(c >= (int)_VoxelSize)) return -1;
            return _VoxelTex.Load(int4(c, 0));
        }
        float Solid(int3 c) { return Occ(c) > 0.75 ? 1 : 0; }

        Texture3D<float> _VoxelColorTex;     // palette slot of the block (/255)
        Texture2D<float4> _VoxelPalette;     // 256 slots: rgb = average block colour, a = surface class * 36 / 255
        float4 VoxelColorAt(int3 c)
        {
            if (any(c < 0) || any(c >= (int)_VoxelSize)) return 0;
            int idx = (int)round(_VoxelColorTex.Load(int4(c, 0)) * 255.0);
            return idx == 0 ? 0 : _VoxelPalette.Load(int3(idx, 0, 0));
        }
        int SurfaceClass(float4 vc) { return (int)round(vc.a * 255.0 / 36.0); }

        // light let through by a partly filled cell, for the ray segment a..b (cell-local coordinates)
        float Partial(float o, float3 a, float3 b, int3 c)
        {
            if (o > 0.44) return exp(-0.5 * length(b - a));                 // leaves: by path length (smooth)
            float2 ab = b.xz - a.xz;
            float s = saturate(dot(0.5 - a.xz, ab) / max(dot(ab, ab), 1e-6));
            float3 q = lerp(a, b, s);
            float dist = length(q.xz - 0.5);
            if (o > 0.31) return 1 - 0.95 * (1 - smoothstep(0.1, 0.17, dist));   // fence post
            // plants (grass, flowers, bushes): a soft, not quite round tuft
            float h = Hash3((float3)c + _VoxelOrigin);
            float att = (0.32 + 0.3 * h) * (1 - smoothstep(0.06, 0.42 + 0.06 * h, dist)) * (1 - smoothstep(0.65, 0.95, q.y));
            return 1 - att;
        }

        // Empty air above the land (VoxelVolume tile map): per 8x8 columns the top of the highest filled cell (y + 1).
        // A ray that goes up and is above that top stays above it as long as it is over those columns, so it jumps to
        // where it leaves them. The cells it jumps over are counted as steps: the result is the same as cell by cell.
        Texture2D<float> _VoxelTopMax;
        float _BS_TopMaxOn, _BS_VoxTopAll;

        // fraction of light that gets through along a ray
        float March(float3 p, float3 d, int maxSteps, bool testStart)
        {
            float3 g = p - _VoxelOrigin;
            int3 c = (int3)floor(g);
            int3 st = int3(d.x >= 0 ? 1 : -1, d.y >= 0 ? 1 : -1, d.z >= 0 ? 1 : -1);
            float3 tDelta = abs(1.0 / max(abs(d), 1e-5));
            float3 tMax = float3(
                (st.x > 0 ? (c.x + 1 - g.x) : (g.x - c.x)) * tDelta.x,
                (st.y > 0 ? (c.y + 1 - g.y) : (g.y - c.y)) * tDelta.y,
                (st.z > 0 ? (c.z + 1 - g.z) : (g.z - c.z)) * tDelta.z);
            float T = 1;
            if (testStart)
            {
                // the cell the ray starts in: grass growing on this very block shades the ground under it
                float o0 = Occ(c);
                if (o0 > 0.02 && o0 < 0.75)
                    T *= Partial(o0, g - c, g + d * min(tMax.x, min(tMax.y, tMax.z)) - c, c);
            }
            bool up = _BS_TopMaxOn > 0.5 && d.y > 0.02;
            float3 invD = (float3)st * tDelta;                 // 1 / d (|d| at least 1e-5)
            float3 bnd = step(0.0, (float3)st);                // 1 where the ray goes the positive way
            int tiles = max(1, (int)_VoxelSize / 8);
            int used = 0;                                      // cell borders crossed so far
            [loop] for (int i = 0; i < maxSteps; i++)
            {
                if (used >= maxSteps) break;
                if (up && (float)c.y >= _BS_VoxTopAll) break;  // above all of the land: nothing more in the way
                float tEnter = 0;
                bool jumped = false;
                if (up)
                {
                    int2 tc = clamp(c.xz / 8, 0, tiles - 1);
                    float h = round(_VoxelTopMax.Load(int3(tc, 0)) * 255.0);
                    if ((float)c.y >= h)
                    {
                        float2 tt = ((float2)(tc * 8) + bnd.xz * 8.0 - g.xz) * invD.xz;
                        bool exitX = tt.x < tt.y;
                        tEnter = exitX ? tt.x : tt.y;
                        int3 cn = (int3)floor(g + d * tEnter);
                        if (exitX) cn.x = tc.x * 8 + (st.x > 0 ? 8 : -1);
                        else       cn.z = tc.y * 8 + (st.z > 0 ? 8 : -1);
                        cn.y = max(cn.y, c.y);
                        used += abs(cn.x - c.x) + abs(cn.y - c.y) + abs(cn.z - c.z);
                        c = cn;
                        tMax = ((float3)c + bnd - g) * invD;
                        jumped = true;
                    }
                }
                if (!jumped)
                {
                    if (tMax.x < tMax.y && tMax.x < tMax.z) { tEnter = tMax.x; c.x += st.x; tMax.x += tDelta.x; }
                    else if (tMax.y < tMax.z)               { tEnter = tMax.y; c.y += st.y; tMax.y += tDelta.y; }
                    else                                    { tEnter = tMax.z; c.z += st.z; tMax.z += tDelta.z; }
                    used++;
                }
                if (used > maxSteps) break;
                float o = Occ(c);
                if (o < 0) break;                 // left the volume: assume open
                if (o > 0.75) return 0;           // solid block
                if (o > 0.02)
                {
                    float tExit = min(tMax.x, min(tMax.y, tMax.z));
                    T *= Partial(o, g + d * tEnter - c, g + d * tExit - c, c);
                    if (T < 0.03) return 0;
                }
            }
            return T;
        }

        // Light let through on the way from p to the point q. It stops at q (and in the light's own cell): a glowing
        // block never shades its own light. (The light blocks used March with a step count, and whether the ray got as
        // far as the light's own - solid - block depended on the angle: torn, hard-edged patches of light.)
        float MarchTo(float3 p, float3 q, int3 lightCell)
        {
            float3 dv = q - p;
            float len = length(dv);
            if (len < 1e-3) return 1;
            float3 d = dv / len;
            float3 g = p - _VoxelOrigin;
            int3 c = (int3)floor(g);
            int3 st = int3(d.x >= 0 ? 1 : -1, d.y >= 0 ? 1 : -1, d.z >= 0 ? 1 : -1);
            float3 tDelta = abs(1.0 / max(abs(d), 1e-5));
            float3 tMax = float3(
                (st.x > 0 ? (c.x + 1 - g.x) : (g.x - c.x)) * tDelta.x,
                (st.y > 0 ? (c.y + 1 - g.y) : (g.y - c.y)) * tDelta.y,
                (st.z > 0 ? (c.z + 1 - g.z) : (g.z - c.z)) * tDelta.z);
            float T = 1;
            [loop] for (int i = 0; i < 24; i++)
            {
                float tEnter;
                if (tMax.x < tMax.y && tMax.x < tMax.z) { tEnter = tMax.x; c.x += st.x; tMax.x += tDelta.x; }
                else if (tMax.y < tMax.z)               { tEnter = tMax.y; c.y += st.y; tMax.y += tDelta.y; }
                else                                    { tEnter = tMax.z; c.z += st.z; tMax.z += tDelta.z; }
                if (tEnter >= len - 1e-3 || all(c == lightCell)) break;      // reached the light
                float o = Occ(c);
                if (o < 0) break;
                if (o > 0.75) return 0;
                if (o > 0.02)
                {
                    float tExit = min(min(tMax.x, tMax.y), tMax.z);
                    T *= Partial(o, g + d * tEnter - c, g + d * min(tExit, len) - c, c);
                    if (T < 0.03) return 0;
                }
            }
            return T;
        }

        // Normal from depth for things that are not blocks (mobs, models): smaller-difference neighbour on each axis.
        float3 NormalAt(float2 uv, float3 P)
        {
            float2 dx = float2(_ScreenSize.z, 0), dy = float2(0, _ScreenSize.w);
            float3 pr = WorldPos(uv + dx, LinearEyeDepth(RawDepth(uv + dx)));
            float3 pl = WorldPos(uv - dx, LinearEyeDepth(RawDepth(uv - dx)));
            float3 pu = WorldPos(uv + dy, LinearEyeDepth(RawDepth(uv + dy)));
            float3 pd = WorldPos(uv - dy, LinearEyeDepth(RawDepth(uv - dy)));
            float3 ex = (length(pr - P) < length(P - pl)) ? (pr - P) : (P - pl);
            float3 ey = (length(pu - P) < length(P - pd)) ? (pu - P) : (P - pd);
            float3 n = normalize(cross(ey, ex));
            if (dot(n, _CamPos - P) < 0) n = -n;
            return n;
        }

        float CornerAO(float s1, float s2, float c) { return (s1 > 0.5 && s2 > 0.5) ? 0 : (3 - s1 - s2 - c) / 3.0; }

        // Smooth voxel AO on a block face (like Minecraft's smooth lighting, per pixel)
        float VoxelAO(float3 P, float3 N)
        {
            float3 a = abs(N);
            int3 n = (int3)round(N);
            int3 t1 = a.x > 0.5 ? int3(0, 1, 0) : int3(1, 0, 0);
            int3 t2 = a.z > 0.5 ? int3(0, 1, 0) : int3(0, 0, 1);
            if (a.y > 0.5) { t1 = int3(1, 0, 0); t2 = int3(0, 0, 1); }
            float3 g = P - _VoxelOrigin + (float3)n * 0.5;
            int3 cell = (int3)floor(g);
            float f1 = frac(dot(g, (float3)t1));
            float f2 = frac(dot(g, (float3)t2));
            float sx0 = Solid(cell - t1), sx1 = Solid(cell + t1);
            float sy0 = Solid(cell - t2), sy1 = Solid(cell + t2);
            float c00 = Solid(cell - t1 - t2), c10 = Solid(cell + t1 - t2);
            float c01 = Solid(cell - t1 + t2), c11 = Solid(cell + t1 + t2);
            float a00 = CornerAO(sx0, sy0, c00), a10 = CornerAO(sx1, sy0, c10);
            float a01 = CornerAO(sx0, sy1, c01), a11 = CornerAO(sx1, sy1, c11);
            float ao = lerp(lerp(a00, a10, f1), lerp(a01, a11, f1), f2);
            return lerp(0.45, 1.0, ao);
        }

        // Characters as capsules: soft directional shadow (x, used where the character shadow map does not reach)
        // and soft contact darkening under them (y).
        float2 Characters(float3 P, float3 N, float3 L)
        {
            float sun = 1, contact = 1;
            int count = (int)_CapsCount;
            [loop] for (int k = 0; k < 16; k++)
            {
                if (k >= count) break;
                float3 A = _CapsA[k].xyz, B = _CapsB[k].xyz;
                float r = _CapsA[k].w;
                float3 ba = B - A;
                float baba = max(dot(ba, ba), 1e-5);
                float u0 = saturate(dot(P - A, ba) / baba);
                float3 v = A + ba * u0 - P;
                float d = length(v);
                if (d > 18.0) continue;
                float cosT = dot(N, v / max(d, 1e-4));
                float rr = r * 1.2;
                contact *= 1 - 0.7 * saturate((rr * rr) / max(d * d, 1e-4)) * saturate(cosT * 0.6 + 0.4) * saturate(2.0 - d);
                float3 w0 = P - A;
                float b = dot(L, ba), dd = dot(L, w0), e = dot(ba, w0);
                float den = baba - b * b;
                float u = den > 1e-5 ? saturate((e - b * dd) / den) : 0;
                float t = max(dot(A + ba * u - P, L), 0);
                u = saturate(dot(P + L * t - A, ba) / baba);
                t = max(dot(A + ba * u - P, L), 0);
                float dist = length(P + L * t - (A + ba * u));
                float occ = 1 - smoothstep(r * 0.45, r * 1.05 + t * 0.03, dist);
                occ *= smoothstep(0.05, 0.3, t) * saturate(1.2 - t / 7.0);
                sun *= 1 - 0.7 * occ;
            }
            return float2(sun, contact);
        }

        // Sun shadow of mobs/NPCs/player from their real shapes (-1 = point outside the map)
        float CharMap(float3 P, float3 N, bool pixel)
        {
            if (_CharShadowParams.z < 0.5) return -1;
            float4 c = mul(_CharShadowMatrix, float4(P + N * 0.04, 1));
            float3 ndc = c.xyz / c.w;
            float2 uv = ndc.xy * 0.5 + 0.5;
            if (any(uv < 0.003) || any(uv > 0.997)) return -1;
            float res = _CharShadowParams.x;
            float2 texel = uv * res;
            int taps = pixel ? 0 : 1;
            float lit = 0, n = 0;
            [unroll] for (int y = -1; y <= 1; y++)
            [unroll] for (int x = -1; x <= 1; x++)
            {
                if (abs(x) > taps || abs(y) > taps) continue;
                float d = _CharShadowTex.Load(int3(texel + float2(x, y) * _CharShadowParams.w, 0));
            #if UNITY_REVERSED_Z
                lit += d > ndc.z + _CharShadowParams.y ? 0 : 1;
            #else
                lit += d < ndc.z - _CharShadowParams.y ? 0 : 1;
            #endif
                n += 1;
            }
            return lit / n;
        }

        // sun shadows beyond the voxel volume: a march over the height map of the land (FarShadows.cs)
        Texture2D<float> _BS_FarH;
        float4 _BS_FarParams;   // xy = world x/z of the map's corner, z = 1 / its size in blocks, w = shadow distance
        float _BS_FarOn, _BS_FarTop;
        // (written without early returns and any(): the first version crashed FXC, the D3D shader compiler)
        float FarShadow(float3 P, float3 L)
        {
            float lit = 1;
            if (_BS_FarOn > 0.5 && L.y > 0.02)
            {
                float t = 1.5;
                [loop] for (int i = 0; i < 40; i++)
                {
                    float3 X = P + L * t;
                    float2 u = (X.xz - _BS_FarParams.xy) * _BS_FarParams.z;
                    float inside = step(0.0, u.x) * step(0.0, u.y) * step(u.x, 1.0) * step(u.y, 1.0) * step(X.y, _BS_FarTop);
                    if (inside < 0.5) break;
                    int2 c = clamp((int2)(u * 256.0), 0, 255);
                    float h = _BS_FarH.Load(int3(c, 0));
                    lit = X.y < h - 0.6 ? 0.0 : lit;
                    if (lit < 0.5) break;
                    t += 1.2 + t * 0.06;
                }
            }
            return lit;
        }

        float4 FragCompute(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord + _BS_TJit.xy;
            float raw = RawDepth(uv);
            if (Linear01Depth(raw) > 0.5) return float4(1, 1, 0, 1);    // sky
            float eye = LinearEyeDepth(raw);
            float3 P = WorldPos(uv, eye);
            Surf s = ReadSurf(uv);
            bool face = s.code >= 1 && s.code <= 6;
            bool plant = s.code == 7;
            bool water = s.code >= 8;
            bool pixel = _Params2.x > 0.5;
            float3 N = face ? FaceNormal(s.code) : (water ? FaceNormal(s.code - 7) : (plant ? float3(0, 1, 0) : NormalAt(uv, P)));
            float3 L = _LightDir;

            // blocky shadows: shade the face in squares of 1/8 block
            if (pixel && face)
            {
                float3 q = (floor(P * 8.0) + 0.5) / 8.0;
                float3 an = abs(N);
                P = an.x > 0.5 ? float3(P.x, q.y, q.z) : (an.y > 0.5 ? float3(q.x, P.y, q.z) : float3(q.x, q.y, P.z));
            }

            float3 g = P - _VoxelOrigin;
            float edge = min(min(min(g.x, g.y), g.z), min(min(_VoxelSize - g.x, _VoxelSize - g.y), _VoxelSize - g.z));
            float fade = saturate((edge - 3.0) / 14.0);                 // voxel shadows fade out before the volume ends
            bool inVolume = edge > 1.0;

            float facing = 1;
            bool leaf = false;
            if (water) facing = smoothstep(-0.02, 0.2, dot(N, L));
            if (face)
            {
                facing = smoothstep(-0.02, 0.35, dot(N, L));            // faces turned away from the sun
                if (inVolume)
                {
                    float o1 = Occ((int3)floor(g - N * 0.5)), o2 = Occ((int3)floor(g + N * 0.5));
                    leaf = (o1 > 0.44 && o1 < 0.75) || (o2 > 0.44 && o2 < 0.75);
                    if (leaf) facing = lerp(0.4, 1.0, facing);           // leaves let light through
                }
            }

            float direct = facing, ao = 1;
            // beyond the voxels (and blending into them at their edge): the height map, up to the shadow distance
            float farV = 1;
            if (_BS_FarOn > 0.5 && _Params.x > 0.001 && facing > 0.001 && fade < 0.999 && !pixel)
            {
                float far = saturate((_BS_FarParams.w - eye) / 24.0);
                if (far > 0.001)
                    farV = lerp(1.0, FarShadow(P + N * 0.3 + float3(0, 0.05, 0), L) * CloudShadow(P), far);
                direct = facing * farV;
            }
            if (inVolume)
            {
                if (_Params.x > 0.001 && facing > 0.001)
                {
                    float3 Lj = L;
                    if (!pixel)
                    {
                        // a little jitter of the light direction -> soft penumbra after the blur, softer far away
                        float j = frac(IGN(uv * _ScreenSize.xy) + _BS_TJit.z) - 0.5;
                        Lj = normalize(L + float3(j, -j * 0.5, j * 0.7) * (0.02 + 0.0006 * eye));
                    }
                    int steps = (int)_Params.z;
                    float3 start = (face || water) ? P + N * (0.02 + 0.001 * eye) : (plant ? P + float3(0, 0.05, 0) : P + N * 0.05 + L * 0.15);
                    float vis = March(start, Lj, steps, !plant) * CloudShadow(P);
                    direct = facing * lerp(farV, vis, fade);
                }
                if (face && !leaf && _Params.y > 0.001) ao = VoxelAO(P, N);
            }

            float contact = 1;
            if (s.code >= 1)
            {
                float2 ch = _CapsCount > 0.5 ? Characters(P, N, L) : float2(1, 1);
                float cm = _Params.x > 0.001 ? CharMap(P, N, pixel) : -1;
                direct *= cm >= 0 ? cm : ch.x;
                contact = ch.y;
            }
            return float4(direct, ao, s.code / 255.0, contact);
        }

        float4 FragBlur(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;
            float4 center = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv);
            if (_Params2.x > 0.5) return center;                        // blocky shadows stay sharp
            float ce = LinearEyeDepth(RawDepth(uv + _BS_TJit.xy));
            float spread = 1.0 + saturate(ce / 70.0);                   // wider (softer) far away
            float sumD = 0, sumC = 0, wsum = 0;
            int rad = (int)_BS_TJit.w;
            [unroll] for (int y = -2; y <= 2; y++)
            [unroll] for (int x = -2; x <= 2; x++)
            {
                if (abs(x) > rad || abs(y) > rad) continue;
                float2 o = float2(x, y) * _LightTexel.xy * spread;
                float4 t = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + o);
                float e = LinearEyeDepth(RawDepth(uv + o + _BS_TJit.xy));
                float w = exp(-abs(e - ce) / (0.02 * ce + 0.05)) / (1.0 + x * x + y * y);
                w *= abs(t.b - center.b) < 0.002 ? 1.0 : 0.0;          // never blur across different faces
                sumD += t.r * w;
                sumC += t.a * w;
                wsum += w;
            }
            wsum = max(wsum, 1e-4);
            return float4(sumD / wsum, center.g, center.b, sumC / wsum);
        }

        // the light texture may be half resolution: sample it with depth- and face-aware weights
        float4 LightSample(float2 uv)
        {
            if (_LightTexel.z < 1.5 || _BS_LightFull > 0.5) return SAMPLE_TEXTURE2D_LOD(_VoxelLightTex, sampler_VoxelLightTex, uv, 0);
            float d0 = LinearEyeDepth(RawDepth(uv));
            float c0 = ReadSurf(uv).code / 255.0;
            float2 pos = (uv - _BS_TJit.xy) / _LightTexel.xy - 0.5;
            float2 b = floor(pos), f = pos - b;
            float4 sum = 0;
            float wsum = 0;
            [unroll] for (int k = 0; k < 4; k++)
            {
                float2 o = float2(k & 1, k >> 1);
                float2 uk = (b + o + 0.5) * _LightTexel.xy;
                float4 vk = SAMPLE_TEXTURE2D_LOD(_VoxelLightTex, sampler_VoxelLightTex, uk, 0);
                float dk = LinearEyeDepth(RawDepth(uk + _BS_TJit.xy));
                float w = (o.x > 0.5 ? f.x : 1.0 - f.x) * (o.y > 0.5 ? f.y : 1.0 - f.y) + 1e-3;
                w *= exp(-abs(dk - d0) / (0.02 * d0 + 0.05));
                w *= abs(vk.b - c0) < 0.002 ? 1.0 : 0.04;
                sum += vk * w;
                wsum += w;
            }
            float4 r = sum / max(wsum, 1e-5);
            r.b = c0;
            return r;
        }

        // ---------------------------------------------------------------- block seams
        // The game tiles block textures out of one atlas (uv = frac(block coord) * tile + tile base), so at every
        // block edge the texture filter reaches into the neighbouring atlas tile (thin coloured lines), and merged
        // faces meet in T-junctions that leave pixel cracks. A pixel on such a line takes its colour from the
        // nearest pixel of the same face that is clear of the edge; a crack takes the colour of the faces around it.
        float EyeAt(float2 uv) { return LinearEyeDepth(RawDepth(uv)); }
        float EdgeDist(float x) { return abs(frac(x + 0.5) - 0.5); }

        bool OffSeam(float3 Pn, float3 t1, float3 t2, float f1, float f2)
        {
            return EdgeDist(dot(Pn, t1)) >= f1 && EdgeDist(dot(Pn, t2)) >= f2;
        }

        float2 HealUV(float2 uv)
        {
            float2 dx = float2(_ScreenSize.z, 0), dy = float2(0, _ScreenSize.w);
            float ec = EyeAt(uv);
            float el = EyeAt(uv - dx), er = EyeAt(uv + dx), ed = EyeAt(uv - dy), eu = EyeAt(uv + dy);

            // 1) cracks: this pixel sees far behind, both opposite neighbours are the same block surface
            if (ReadSurf(uv).code != 15)
            {
                int cl = ReadSurf(uv - dx).code, cr = ReadSurf(uv + dx).code;
                float near = max(el, er);
                if (cl >= 1 && cl <= 6 && cl == cr && ec > near * 1.04 + 0.08 && abs(el - er) < 0.02 * near + 0.05)
                    return el < er ? uv - dx : uv + dx;
                int cd = ReadSurf(uv - dy).code, cu = ReadSurf(uv + dy).code;
                near = max(ed, eu);
                if (cd >= 1 && cd <= 6 && cd == cu && ec > near * 1.04 + 0.08 && abs(ed - eu) < 0.02 * near + 0.05)
                    return ed < eu ? uv - dy : uv + dy;
            }

            // 2) texture bleeding along block edges (never next to the selection outline: it sits on the edges)
            Surf s = ReadSurf(uv);
            if (ReadSurf(uv + dx).code == 15 || ReadSurf(uv - dx).code == 15 ||
                ReadSurf(uv + dy).code == 15 || ReadSurf(uv - dy).code == 15) return uv;
            if (s.code < 1 || s.code > 6) return uv;
            float3 N = FaceNormal(s.code);
            float3 an = abs(N);
            float3 t1 = an.x > 0.5 ? float3(0, 1, 0) : float3(1, 0, 0);
            float3 t2 = an.z > 0.5 ? float3(0, 1, 0) : float3(0, 0, 1);
            if (an.y > 0.5) { t1 = float3(1, 0, 0); t2 = float3(0, 0, 1); }
            float3 P = WorldPos(uv, ec);
            float3 pr = WorldPos(uv + dx, er), pl = WorldPos(uv - dx, el);
            float3 pu = WorldPos(uv + dy, eu), pd = WorldPos(uv - dy, ed);
            float3 ex = (length(pr - P) < length(P - pl)) ? (pr - P) : (P - pl);
            float3 ey = (length(pu - P) < length(P - pd)) ? (pu - P) : (P - pd);
            // how much of a block one pixel covers along each edge direction; the filter reaches about that far
            float f1 = 0.9 * max(abs(dot(ex, t1)), abs(dot(ey, t1))) + 1e-4;
            float f2 = 0.9 * max(abs(dot(ex, t2)), abs(dot(ey, t2))) + 1e-4;
            if (f1 > 0.3 || f2 > 0.3) return uv;                     // far away: blocks are only a few pixels big
            if (OffSeam(P, t1, t2, f1, f2)) return uv;

            float planeTol = 0.01 + 0.002 * ec;
            static const float2 offs[12] = {
                float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1),
                float2(1, 1), float2(-1, 1), float2(1, -1), float2(-1, -1),
                float2(2, 0), float2(-2, 0), float2(0, 2), float2(0, -2) };
            [unroll] for (int k = 0; k < 12; k++)
            {
                float2 un = uv + offs[k] * _ScreenSize.zw;
                float en = EyeAt(un);
                float3 Pn = WorldPos(un, en);
                if (abs(dot(Pn - P, N)) > planeTol) continue;          // another surface
                if (ReadSurf(un).code != s.code) continue;
                if (OffSeam(Pn, t1, t2, f1, f2)) return un;
            }
            return uv;
        }

        // ---------------------------------------------------------------- lights
        // The game floods light from light blocks through the world (per colour channel, linear falloff) and bakes it
        // into the vertices. The mod re-lights that: richer colours and a more natural falloff for the flood light,
        // real point lights with block shadows for the light blocks next to the player (torch, candle, lamp, crystal,
        // lava... each with its own strength and colour), short flashes (shots, impacts), and halos in the air.
        float4 _BS_DynLights[8];   // flashes: xyz = position, w = radius
        float4 _BS_DynColors[8];   // rgb = colour x intensity
        float _BS_DynCount;
        float4 _BS_PL[16];         // light blocks near the player: xyz = position, w = radius (< 0: a glowing cube)
        float4 _BS_PLS[16];        // x = how much its block shadows count (they fade in / out)
        float4 _BS_PLC[16];        // rgb = colour x intensity, a = halo strength (0 when hidden behind blocks)
        float _BS_PLCount;
        float4 _BS_Light;          // x = light block strength, y = colour boost, z = halo strength, w = flood light falloff
        float4 _BS_Snow;           // x = snow cover 0..1
        Texture2D<float> _ColdMask;  // per column: snow / ice around (0..1)
        Texture3D<float> _VoxelSky;  // the mod's own sky light per cell (0..15 / 255)
        SamplerState sampler_VoxelSky;
        float _BS_VoxelSkyOn;
        float4 _BS_PlayerTorch;    // rgb = the game's held light (colour x intensity), w = its extra distance
        float4 _BS_SunColor;       // rgb = the game's sun/sky light colour (material _SunLight)
        TEXTURE2D_SAMPLER2D(_BS_GLight, sampler_BS_GLight);

        // the open face of a glowing block that looks most towards P (just outside it): its shadows are cast from
        // there, so the blocks around it in a wall do not shade its light on the floor in front
        float3 CubeShadowTarget(float3 P, float3 Lp, int3 lc)
        {
            float3 dlt = normalize(P - Lp);
            float best = -2.0;
            float3 T = Lp;
            [unroll] for (int f = 0; f < 6; f++)
            {
                int3 dn = f == 0 ? int3(1, 0, 0) : f == 1 ? int3(-1, 0, 0) : f == 2 ? int3(0, 1, 0) : f == 3 ? int3(0, -1, 0) : f == 4 ? int3(0, 0, 1) : int3(0, 0, -1);
                if (Occ(lc + dn) > 0.75) continue;                     // covered face: no light comes out of it
                float sc = dot(dlt, (float3)dn);
                if (sc > best) { best = sc; T = Lp + (float3)dn * 0.52; }
            }
            return T;
        }

        // cheap wall test for the lights without exact shadows: samples less than a block apart (they shone through
        // walls into the next room)
        // ---------------------------------------------------------------- light visibility cache (LightVis.cs)
        // Per light block a box of 24^3 cells around it, in an atlas of 576 x 384 (R8; atlas row k = 24 texel rows:
        // texel (y * 24 + x, k * 24 + z)): how much of that light reaches the centre of each cell, x 0.98; 1 = a solid
        // cell. Made once when the light appears and again when blocks change; the lighting reads 4 cells per light
        // and pixel instead of marching through the voxels (20..45 reads per light and pixel).
        Texture2D<float> _BS_LightVis;
        float4 _BS_PLBox[16];       // per shown light: x = atlas row (-1: not in the cache), yzw = world corner of its box
        float _BS_LVOn;
        float4 _BS_LVBoxes[16];     // pass 10, per atlas row: xyz = world corner, w = 0 keep, 1 point light, 2 glowing cube
        float4 _BS_LVLights[16];    // pass 10, per atlas row: xyz = light position

        // a block face at P lit by the light of cache row bx: the 4 open cells in front of the face around P,
        // bilinear; false when they disagree (a shadow edge runs there: computed exactly) or P is outside the box
        // Box origins lie on integer cells. All lights on a face share the same four
        // world cells and interpolation weights; only the atlas address changes.
        struct VisFootprint
        {
            int3 cell, extent;
            int2 step1, step2;
            float2 f;
        };

        VisFootprint FaceFootprint(float3 P, float3 N)
        {
            VisFootprint fp;
            float3 a = abs(N);
            float3 t1 = a.x > 0.5 ? float3(0, 1, 0) : float3(1, 0, 0);
            float3 t2 = a.z > 0.5 ? float3(0, 1, 0) : float3(0, 0, 1);
            if (a.y > 0.5) { t1 = float3(1, 0, 0); t2 = float3(0, 0, 1); }
            // Keep the fractional part local even at large world coordinates.
            float3 q = frac(P) + N * 0.5;
            fp.f = frac(float2(dot(q, t1), dot(q, t2)) - 0.5);
            fp.cell = (int3)floor(P) + (int3)floor(q - (t1 + t2) * 0.5);
            fp.extent = (int3)(t1 + t2);
            fp.step1 = int2(t1.x + 24 * t1.y, t1.z);
            fp.step2 = int2(t2.x + 24 * t2.y, t2.z);
            return fp;
        }

        bool CachedVis(VisFootprint fp, float4 bx, out float vis)
        {
            vis = 1;
            int3 cell = fp.cell - (int3)bx.yzw;
            if (any(cell < 0) || any(cell + fp.extent > 23)) return false;
            int2 first = int2(cell.y * 24 + cell.x, (int)bx.x * 24 + cell.z);
            float2 f = fp.f;
            float wsum = 0, sum = 0, mn = 1, mx = 0;
            [unroll] for (int k = 0; k < 4; k++)
            {
                int2 addr = first + fp.step1 * (k & 1) + fp.step2 * (k >> 1);
                float val = _BS_LightVis.Load(int3(addr, 0));
                float w = ((k & 1) ? f.x : 1.0 - f.x) * ((k >> 1) ? f.y : 1.0 - f.y);
                w = val > 0.99 ? 0.0 : w;                         // a solid cell is not in front of the face
                sum += val * w;
                wsum += w;
                mn = val > 0.99 ? mn : min(mn, val);
                mx = val > 0.99 ? mx : max(mx, val);
            }
            vis = saturate(sum / max(wsum, 1e-4) / 0.98);
            return wsum > 1e-3 && mx - mn < 0.3;
        }

        float CoarseVis(float3 p, float3 q, int3 lc)
        {
            float3 dv = q - p;
            int ns = clamp((int)ceil(length(dv) / 0.85), 1, 14);
            [loop] for (int i = 1; i < ns; i++)
            {
                int3 c = (int3)floor(p + dv * (i / (float)ns) - _VoxelOrigin);
                if (all(c == lc)) break;
                if (Occ(c) > 0.75) return 0;
            }
            return 1;
        }

        float3 PointLights(float3 P, float3 N, bool hasN, bool inVolume)
        {
            float3 sum = 0;
            VisFootprint fp = FaceFootprint(P, N);
            int count = (int)_BS_PLCount;
            [loop] for (int k = 0; k < 16; k++)
            {
                if (k >= count) break;
                float3 Lp = _BS_PL[k].xyz;
                float r = abs(_BS_PL[k].w);
                bool cube = _BS_PL[k].w < 0.0;
                // a glowing block lights from its nearest surface point; a torch or a lamp from its centre
                float3 Q = cube ? clamp(P, Lp - 0.5, Lp + 0.5) : Lp;
                float3 d = Q - P;
                float dist = length(d);
                if (dist >= r) continue;
                if (cube && dist < 0.02) continue;                          // the glowing block itself
                float3 dir = d / max(dist, 1e-3);
                float ndl = hasN ? saturate(dot(N, dir) * 0.9 + 0.1) : 1.0;
                if (ndl <= 0.001) continue;
                float att = 1.0 - dist / r;
                att = att * att / (1.0 + 0.06 * dist * dist);
                float vis = 1;
                float sw = _BS_PLS[k].x;
                if (inVolume && hasN && dist > 0.05)
                {
                    float4 bx = _BS_PLBox[k];
                    bool cached = false;                          // (HLSL's && does not short-circuit)
                    if (_BS_LVOn > 0.5 && bx.x > -0.5) cached = CachedVis(fp, bx, vis);
                    if (!cached)
                    {
                        int3 lc = (int3)floor(Lp - _VoxelOrigin);
                        float3 T = cube ? CubeShadowTarget(P, Lp, lc) : Lp;
                        float3 P0 = P + N * 0.04;
                        // Only fading lights need both shadow rays.
                        [branch] if (sw >= 1.0) vis = MarchTo(P0, T, lc);
                        else
                        {
                            vis = CoarseVis(P0, T, lc);
                            [branch] if (sw > 0.01) vis = lerp(vis, MarchTo(P0, T, lc), sw);
                        }
                    }
                }
                sum += _BS_PLC[k].rgb * att * ndl * vis;
            }
            sum *= _BS_Light.x;
            int dc = (int)_BS_DynCount;
            [loop] for (int j = 0; j < 8; j++)
            {
                if (j >= dc) break;
                float3 d = _BS_DynLights[j].xyz - P;
                float dist = length(d);
                float r = _BS_DynLights[j].w;
                if (dist >= r) continue;
                float3 dir = d / max(dist, 1e-3);
                float att = 1.0 - dist / r;
                att *= att;
                float ndl = hasN ? saturate(dot(N, dir) * 0.85 + 0.15) : 1.0;
                float vis = 1;
                if (j < 2 && inVolume && hasN) vis = March(P + N * 0.03, dir, (int)min(dist, 14.0) + 1, false);
                sum += _BS_DynColors[j].rgb * att * ndl * vis;
            }
            return sum;
        }

        // light scattered in the air around light blocks and flashes: closed-form integral of 1/r^2 along the view ray
        float3 Halos(float3 dir, float sceneDist)
        {
            float3 sum = 0;
            float D = min(sceneDist, 300.0);
            int count = (int)_BS_PLCount;
            [loop] for (int k = 0; k < 16; k++)
            {
                if (k >= count) break;
                if (_BS_PLC[k].a < 0.01) continue;
                float3 Lp = _BS_PL[k].xyz - _CamPos;
                float t0 = dot(Lp, dir);
                float h = sqrt(max(dot(Lp, Lp) - t0 * t0, 0.03));
                sum += _BS_PLC[k].rgb * _BS_PLC[k].a * (atan((D - t0) / h) - atan(-t0 / h)) / h;
            }
            int dc = (int)_BS_DynCount;
            [loop] for (int j = 0; j < 8; j++)
            {
                if (j >= dc) break;
                float3 Lp = _BS_DynLights[j].xyz - _CamPos;
                float t0 = dot(Lp, dir);
                float h = sqrt(max(dot(Lp, Lp) - t0 * t0, 0.03));
                sum += _BS_DynColors[j].rgb * 0.5 * (atan((D - t0) / h) - atan(-t0 / h)) / h;
            }
            return sum;
        }

        // the game's flood light: brighter next to the source, dying faster, more colourful
        float3 FloodLight(float3 L)
        {
            float e = _BS_Light.w;
            float3 c = pow(max(L, 0.0), e) * (0.55 + 0.6 * e) / 1.36;
            float lum = dot(c, float3(0.3, 0.59, 0.11));
            return max(lum + (c - lum) * (1.0 + _BS_Light.y), 0.0);
        }

        // ---------------------------------------------------------------- caustics
        // Sunlight (or a clear full moon) focused by the waves of the water above: the light pattern on the bottom and
        // the walls is the focusing of a wave height field, 1 / det(I + f * Hessian(h)), seen through the refraction.
        float4 _BS_Caustic;     // xyz = direction to the light (refracted in the shader), w = strength (> 0 sun, < 0 moon)
        float4 _BS_CausticCol;  // rgb = light colour
        float4 _BS_Caustic2;    // x = time, y = 1 when the camera is under water

        bool IsWater(int3 c) { return SurfaceClass(VoxelColorAt(c)) == 5; }

        // world height of the water surface above a water cell
        float WaterTop(int3 c)
        {
            [loop] for (int k = 1; k <= 20; k++)
                if (!IsWater(c + int3(0, k, 0))) return _VoxelOrigin.y + c.y + k;
            return _VoxelOrigin.y + c.y + 21;
        }

        float CausticPattern(float2 xz, float t, float depth);

        // the direction towards the light, as seen under the water: refracted at the surface (Snell, 1 / 1.33), so it
        // never comes in flatter than ~49 degrees from the vertical (the old guess let a low sun stretch the pattern
        // over the walls into big dark blobs)
        float3 RefractedLight(float3 L)
        {
            float3 t = refract(-normalize(float3(L.x, max(L.y, 0.02), L.z)), float3(0, 1, 0), 0.75);
            return dot(t, t) > 1e-4 ? -normalize(t) : float3(0, 1, 0);
        }
        // caustics brighten in thin lines more than they darken in between (the water lets the sky light through too)
        float CausticMul(float I, float K)
        {
            return max(1.0 + K * (0.7 * max(min(I, 4.0) - 1.0, 0.0) - 0.3 * saturate(1.0 - I)), 0.3);
        }
        // a finer net than the raw pattern (1.4 x; the focus depth scaled to match)
        float CausticAt(float3 P, float3 Lw, float depth, float t)
        {
            return CausticPattern((P.xz + Lw.xz / Lw.y * depth) * 1.4, t, max(depth, 1.5) * 0.55);
        }

        // 1 when no solid block lies between p and q (sea grass and other plants under water do not count)
        float SolidFree(float3 p, float3 q)
        {
            float3 dv = q - p;
            float len = length(dv);
            if (len < 1e-3) return 1;
            float3 d = dv / len;
            float3 g = p - _VoxelOrigin;
            int3 c = (int3)floor(g);
            int3 st = int3(d.x >= 0 ? 1 : -1, d.y >= 0 ? 1 : -1, d.z >= 0 ? 1 : -1);
            float3 tDelta = abs(1.0 / max(abs(d), 1e-5));
            float3 tMax = float3(
                (st.x > 0 ? (c.x + 1 - g.x) : (g.x - c.x)) * tDelta.x,
                (st.y > 0 ? (c.y + 1 - g.y) : (g.y - c.y)) * tDelta.y,
                (st.z > 0 ? (c.z + 1 - g.z) : (g.z - c.z)) * tDelta.z);
            [loop] for (int i = 0; i < 32; i++)
            {
                float tEnter;
                if (tMax.x < tMax.y && tMax.x < tMax.z) { tEnter = tMax.x; c.x += st.x; tMax.x += tDelta.x; }
                else if (tMax.y < tMax.z)               { tEnter = tMax.y; c.y += st.y; tMax.y += tDelta.y; }
                else                                    { tEnter = tMax.z; c.z += st.z; tMax.z += tDelta.z; }
                if (tEnter >= len - 1e-3) break;
                float o = Occ(c);
                if (o < 0) break;
                if (o > 0.75) return 0;
            }
            return 1;
        }

        // Sun- or moonlight reaching a point under the water: steeply (refracted) up to the surface, then straight to
        // the light; blocks on either part shade it. (Marching straight towards a low sun from a deep bottom ran into
        // the banks: the deep bottom never got caustics, only the shallow slopes.)
        float LightUnderWater(float3 P, float3 N, float3 Lc, float3 Lw, float depth)
        {
            float3 Ps = P + Lw * (depth / max(Lw.y, 0.05));
            float v1 = SolidFree(P + N * 0.03, Ps);
            if (v1 <= 0.0) return 0.0;
            // above the water: three rays a little apart - a soft edge instead of the voxels' staircase (the shadows of
            // the shore cut the caustics into blocky pieces); the light scattered in the water lightens them with depth
            float3 t1 = abs(Lc.y) > 0.98 ? float3(1, 0, 0) : normalize(cross(Lc, float3(0, 1, 0)));
            float3 t2 = cross(Lc, t1);
            float3 Pa = Ps + float3(0, 0.05, 0);
            float v2 = (March(Pa, Lc, 32, false) + March(Pa + t1 * 0.45, Lc, 32, false) + March(Pa + t2 * 0.45, Lc, 32, false)) * (1.0 / 3.0);
            float v = v1 * v2;
            v = lerp(v, 1.0, 0.35 * (1.0 - exp(-depth * 0.25)));
            return v * CloudShadow(P);
        }

        float CausticPattern(float2 xz, float t, float depth)
        {
            float2 w = xz + 0.35 * float2(sin(xz.y * 0.9 + t * 0.3), sin(xz.x * 0.8 - t * 0.25))
                          + 0.2 * float2(sin(xz.x * 1.7 - t * 0.2), sin(xz.y * 1.9 + t * 0.15));
            float hxx = 0, hxz = 0, hzz = 0;
            static const float4 W[6] = {
                float4(0.35, 2.9, 0.050, 1.10), float4(1.45, 2.2, 0.040, 1.35), float4(2.35, 1.7, 0.032, 1.6),
                float4(3.55, 1.35, 0.026, 1.9), float4(4.45, 1.05, 0.020, 2.3), float4(5.65, 0.85, 0.016, 2.7) };
            [unroll] for (int i = 0; i < 6; i++)
            {
                float k = 6.2831853 / W[i].y;
                float2 dd = float2(cos(W[i].x), sin(W[i].x));
                float s = -W[i].z * k * k * cos(k * dot(dd, w) + W[i].w * t * 2.0 + W[i].x * 3.1);
                hxx += s * dd.x * dd.x; hxz += s * dd.x * dd.y; hzz += s * dd.y * dd.y;
            }
            float f = min(depth, 4.0) * 0.32;
            float det = (1.0 + f * hxx) * (1.0 + f * hzz) - f * f * hxz * hxz;
            return 1.0 / max(abs(det), 0.06);
        }

        // first solid block along a ray through the voxel volume (-1 = none)
        float TraceSolid(float3 p, float3 d, int maxSteps, out int3 hitCell)
        {
            float3 g = p - _VoxelOrigin;
            int3 c = (int3)floor(g);
            hitCell = c;
            int3 st = int3(d.x >= 0 ? 1 : -1, d.y >= 0 ? 1 : -1, d.z >= 0 ? 1 : -1);
            float3 tDelta = abs(1.0 / max(abs(d), 1e-5));
            float3 tMax = float3(
                (st.x > 0 ? (c.x + 1 - g.x) : (g.x - c.x)) * tDelta.x,
                (st.y > 0 ? (c.y + 1 - g.y) : (g.y - c.y)) * tDelta.y,
                (st.z > 0 ? (c.z + 1 - g.z) : (g.z - c.z)) * tDelta.z);
            [loop] for (int i = 0; i < maxSteps; i++)
            {
                float t;
                if (tMax.x < tMax.y && tMax.x < tMax.z) { t = tMax.x; c.x += st.x; tMax.x += tDelta.x; }
                else if (tMax.y < tMax.z)               { t = tMax.y; c.y += st.y; tMax.y += tDelta.y; }
                else                                    { t = tMax.z; c.z += st.z; tMax.z += tDelta.z; }
                float o = Occ(c);
                if (o < 0) return -1;
                if (o > 0.3) { hitCell = c; return t; }
            }
            return -1;
        }

        // ---------------------------------------------------------------- valley fog
        // density(y) = d0 * exp(-(y - floor) / H), integrated in closed form along the view ray; wisps from 2D noise;
        // sunlight scattered forward gives the golden morning glow
        float4 _BS_ValleyFog;       // x = d0, y = floor (world y), z = H, w = time
        float4 _BS_ValleyFogCol;    // rgb = fog colour
        float4 _BS_ValleyFogSunCol; // rgb = sun colour, a = how much sun reaches the fog
        float4 _BS_ValleyFogSun;    // xyz = direction to the sun

        float3 ValleyFogApply(float3 col, float3 rd, float dist)
        {
            // density 1 below the floor, exp(-y/H) above it: F(y) = y below 0, H(1 - exp(-y/H)) above, F' = density
            float H = _BS_ValleyFog.z;
            float y0 = _CamPos.y - _BS_ValleyFog.y;
            float y1 = y0 + rd.y * dist;
            float F0 = y0 < 0.0 ? y0 : H * (1.0 - exp(-min(y0, 80.0) / H));
            float F1 = y1 < 0.0 ? y1 : H * (1.0 - exp(-min(y1, 80.0) / H));
            float dens0 = y0 < 0.0 ? 1.0 : exp(-min(y0, 80.0) / H);
            float od = abs(rd.y) < 1e-4 ? dist * dens0 : (F1 - F0) / rd.y;
            od = max(od, 0.0) * _BS_ValleyFog.x;
            float2 mid = _CamPos.xz + rd.xz * min(dist, 80.0) * 0.5;
            float2 drift = float2(0.7, 0.3) * _BS_ValleyFog.w * 0.25;
            od *= 0.55 + 0.9 * CNoise((mid + drift) * 0.035) * (0.6 + 0.4 * CNoise((mid - drift) * 0.11));
            float f = 1.0 - exp(-od);
            if (f < 0.001) return col;
            float cosS = saturate(dot(rd, _BS_ValleyFogSun.xyz));
            float3 fc = _BS_ValleyFogCol.rgb + _BS_ValleyFogSunCol.rgb * _BS_ValleyFogSunCol.a * (0.12 + 0.9 * pow(cosS, 8.0));
            return lerp(col, fc, f);
        }

        // ---------------------------------------------------------------- volumetric light shafts
        // Quarter resolution: 10 points along the view ray, each tested for sunlight through the voxel volume (coarse
        // steps towards the sun) and the cloud layer, weighted by the haze / valley fog density there and a forward
        // scattering phase. Light through tree crowns, windows, cave mouths, and strong shafts in morning fog.
        float4 _BS_Shaft;       // xyz = direction to the light (sun or moon), w = strength
        float4 _BS_ShaftCol;    // rgb = light colour, a = haze density per block
        float4 _BS_ShaftTexel;  // xy = texel of the shaft texture, z = steps, w = temporal noise offset
        float _BS_ShaftOn;
        TEXTURE2D_SAMPLER2D(_BS_ShaftTex, sampler_BS_ShaftTex);

        float4 _BS_Looks;          // x = autumn, y = block relief, z = wet mobs, w = camera under water
        float4x4 _BS_VP2;          // view-projection (screen position of world points)

        float ShaftDensity(float3 X)
        {
            if (_BS_Looks.w > 0.5)
            {
                int3 wc = (int3)floor(X - _VoxelOrigin);
                if (IsWater(wc))
                {
                    float dpt = max(WaterTop(wc) - X.y, 0.5);
                    return 0.03 * (0.3 + 0.7 * saturate(CausticPattern(X.xz, _BS_Caustic2.x, dpt) * 0.45));   // streaks from the waves
                }
            }
            float d = _BS_ShaftCol.a;
            if (_BS_ValleyFog.x > 0.00005)
            {
                float y = X.y - _BS_ValleyFog.y;
                d += _BS_ValleyFog.x * (y < 0.0 ? 1.0 : exp(-y / _BS_ValleyFog.z)) * 1.5;
            }
            return d;
        }

        float SunVisCoarse(float3 X, float3 L)
        {
            float T = 1;
            [loop] for (int j = 1; j <= 12; j++)
            {
                int3 c = (int3)floor(X + L * (1.6 * j) - _VoxelOrigin);
                float o = Occ(c);
                if (o < 0) break;
                if (o > 0.75) return 0;
                if (o > 0.44) T *= 0.55;
            }
            return T;
        }

        float4 FragVolumetric(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;
            float3 L = _BS_Shaft.xyz;
            if (_BS_Shaft.w <= 0.001 || L.y <= 0.01) return 0;
            float raw = RawDepth(uv);
            bool sky = Linear01Depth(raw) > 0.99;
            float3 P = WorldPos(uv, LinearEyeDepth(raw));
            float3 rd = normalize(WorldPos(uv, 1.0) - _CamPos);
            float dist = sky ? 56.0 : min(length(P - _CamPos), 56.0);
            float jit = frac(IGN(uv / max(_BS_ShaftTexel.xy, 1e-5)) + _BS_ShaftTexel.w);
            int ns = clamp((int)_BS_ShaftTexel.z, 3, 10);
            float dt = dist / ns;
            float sum = 0;
            [loop] for (int k = 0; k < 10; k++)
            {
                if (k >= ns) break;
                float3 X = _CamPos + rd * (dt * (k + jit));
                sum += ShaftDensity(X) * SunVisCoarse(X, L) * CloudShadow(X) * dt;
            }
            float cosA = dot(rd, L);
            const float g = 0.55;
            float hg = (1.0 - g * g) / pow(max(1.0 + g * g - 2.0 * g * cosA, 1e-3), 1.5) / 12.566;
            return float4(min(sum * (hg * 4.0 + 0.06) * _BS_Shaft.w, 2.0), 0, 0, 1);
        }

        float4 FragShaftBlur(VaryingsDefault i) : SV_Target
        {
            float2 t = _BS_ShaftTexel.xy * 1.5;
            float s = 0, w = 0;
            [unroll] for (int y = -2; y <= 2; y++)
            [unroll] for (int x = -2; x <= 2; x++)
            {
                float wt = 1.0 / (1.0 + x * x + y * y);
                s += SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, i.texcoord + float2(x, y) * t, 0).r * wt;
                w += wt;
            }
            return float4(s / w, 0, 0, 1);
        }

        // ---------------------------------------------------------------- temporal reuse
        // The light of the previous frame is found again through the world position of the pixel (camera motion),
        // kept only where the surface is the same (depth) and limited to the range of the fresh light around the
        // pixel, so moving shadows do not leave trails. Soft shadows get many more samples over time, and the half
        // resolution light (jittered every frame) builds up to full resolution.
        TEXTURE2D_SAMPLER2D(_BS_LightHist, sampler_BS_LightHist);
        TEXTURE2D_SAMPLER2D(_BS_ShaftHist, sampler_BS_ShaftHist);

        bool PrevUV(float3 P, out float2 puv, out float pw)
        {
            float4 pc = mul(_BS_PrevVP, float4(P, 1));
            pw = pc.w;
            puv = pc.xy / max(pc.w, 1e-4) * 0.5 + 0.5;
            return pc.w > 0.05 && all(puv > 0.0) && all(puv < 1.0);
        }

        float4 FragLightResolve(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;
            float raw = RawDepth(uv);
            if (Linear01Depth(raw) > 0.5) return float4(1, 1, 0, 1);        // sky
            float eye = LinearEyeDepth(raw);
            float4 cur = LightSample(uv);
            float4 o = float4(cur.r, cur.g, eye, cur.a);
            if (_BS_TAcc.y < 0.5) return o;
            float2 puv; float pw;
            if (!PrevUV(WorldPos(uv, eye), puv, pw)) return o;
            float4 h = SAMPLE_TEXTURE2D_LOD(_BS_LightHist, sampler_BS_LightHist, puv, 0);
            float w = _BS_TAcc.x * saturate(1.0 - abs(h.b - pw) / max(pw, 0.05) * 30.0);   // another surface: drop it
            // range of the fresh light around the pixel (same face only)
            float code = ReadSurf(uv).code / 255.0;
            float2 b = floor((uv - _BS_TJit.xy) / _LightTexel.xy);
            float2 mn = 1e4, mx = -1e4;
            [unroll] for (int y = -1; y <= 1; y++)
            [unroll] for (int x = -1; x <= 1; x++)
            {
                float4 t = SAMPLE_TEXTURE2D_LOD(_VoxelLightTex, sampler_VoxelLightTex, (b + float2(x, y) + 0.5) * _LightTexel.xy, 0);
                if (abs(t.b - code) > 0.002) continue;
                mn = min(mn, t.ra);
                mx = max(mx, t.ra);
            }
            if (mn.x > mx.x) return o;
            float2 hv = clamp(h.ra, mn - 0.04, mx + 0.04);
            o.r = lerp(cur.r, hv.x, w);
            o.a = lerp(cur.a, hv.y, w);
            return o;
        }

        float4 FragShaftResolve(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;
            float cur = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv, 0).r;
            float raw = RawDepth(uv);
            float eye = Linear01Depth(raw) > 0.99 ? 500.0 : LinearEyeDepth(raw);
            if (_BS_TAcc.z < 0.5) return float4(cur, eye, 0, 1);
            float2 puv; float pw;
            if (!PrevUV(WorldPos(uv, eye), puv, pw)) return float4(cur, eye, 0, 1);
            float2 h = SAMPLE_TEXTURE2D_LOD(_BS_ShaftHist, sampler_BS_ShaftHist, puv, 0).rg;
            float w = _BS_TAcc.x * saturate(1.0 - abs(h.y - pw) / max(pw, 0.05) * 15.0);
            float mn = cur, mx = cur;
            float2 t = _BS_ShaftTexel.xy;
            [unroll] for (int y = -1; y <= 1; y++)
            [unroll] for (int x = -1; x <= 1; x++)
            {
                float s = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv + float2(x, y) * t, 0).r;
                mn = min(mn, s);
                mx = max(mx, s);
            }
            float hv = clamp(h.x, mn * 0.9 - 0.01, mx * 1.1 + 0.01);
            return float4(lerp(cur, hv, w), eye, 0, 1);
        }

        // ---------------------------------------------------------------- EXPERIMENTAL ground looks
        // Soft borders: where two different ground blocks (grass, dirt, sand, gravel, snow, ash) meet on top, the border
        // wanders off the block edge along a noise curve in world space (both blocks see the same curve). The other
        // block's texture comes from its own top face one block further (same texel position, its light divided out,
        // this pixel's light applied), so the texture is the real one and continues seamlessly.
        // Wet ground: darker and a little more saturated near open water; more water = wetter and further (_WetMask).
        float4 _BS_Ground;                  // x = border width 0..1, y = wet strength 0..2, z = style (0 pixel, 1 soft)
        Texture2D<float4> _VoxelGround;     // per palette slot: r = darkening when wet, g = ground group * 16 / 255
        Texture2D<float4> _VoxelEmit;       // per palette slot: rgb = light colour x strength of a light block, a = 1 if it is one
        TEXTURE2D_SAMPLER2D(_WetMask, sampler_WetMask);   // per column: r = wetness, g = water level - origin, b = water body size

        float4 GroundInfo(int3 c, out int pal)
        {
            pal = 0;
            if (any(c < 0) || any(c >= (int)_VoxelSize)) return 0;
            pal = (int)round(_VoxelColorTex.Load(int4(c, 0)) * 255.0);
            return pal == 0 ? 0 : _VoxelGround.Load(int3(pal, 0, 0));
        }

        // the albedo of a top face elsewhere on the screen; false when that point is hidden or off screen
        bool TopAlbedoAt(float3 Q, out float3 alb)
        {
            alb = 0;
            float4 cq = mul(_BS_VP2, float4(Q, 1));
            if (cq.w < 0.05) return false;
            float2 uq = cq.xy / cq.w * 0.5 + 0.5;
            if (any(uq < 0.002) || any(uq > 0.998)) return false;
            float eq = LinearEyeDepth(RawDepth(uq));
            float3 Pq = WorldPos(uq, eq);
            if (length(Pq - Q) > 0.06 + eq * 0.004) return false;
            Surf sq = ReadSurf(uq);
            if (sq.code != 3) return false;
            float3 blkq = SAMPLE_TEXTURE2D_LOD(_BS_GLight, sampler_BS_GLight, uq, 0).rgb * 0.9412;
            float3 gameq = blkq + sq.sky * 0.9412 * _BS_SunColor.rgb + _BS_PlayerTorch.rgb / (eq * eq + max(_BS_PlayerTorch.w, 0.5));
            alb = min(SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uq, 0).rgb / max(gameq, 0.05), 2.0);
            return true;
        }

        // Integer hashes: the two blocks of an edge are drawn by different pixels, and float hashes of big world
        // coordinates came out a little different for each of them (the borders overlapped or left a straight gap).
        uint GHash(uint x)
        {
            x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16;
            return x;
        }
        float GRand(int a, int b, int c)
        {
            return GHash((uint)a * 73856093u ^ GHash((uint)b * 19349663u ^ GHash((uint)c + 0x9e3779b9u))) * (1.0 / 4294967296.0);
        }
        // smooth value noise along a block edge (e = its integer world coordinate), control points every 1/f blocks
        float EdgeNoise(int e, int axis, float s, float f, int seed)
        {
            float x = s * f;
            float fl = floor(x);
            int i = (int)fl;
            float t = x - fl;
            t = t * t * (3.0 - 2.0 * t);
            return lerp(GRand(e, i, axis * 16 + seed), GRand(e, i + 1, axis * 16 + seed), t);
        }
        float GNoise2(float2 p, int seed)
        {
            float2 fl = floor(p);
            int2 i = (int2)fl;
            float2 f = p - fl;
            f = f * f * (3.0 - 2.0 * f);
            return lerp(lerp(GRand(i.x, i.y, seed), GRand(i.x + 1, i.y, seed), f.x),
                        lerp(GRand(i.x, i.y + 1, seed), GRand(i.x + 1, i.y + 1, seed), f.x), f.y);
        }
        // the border line off the block edge e at s along it: -1..1 (pixel style: in texel steps, crisp)
        float BorderOffset(int e, int axis, float s, bool pixel)
        {
            if (pixel) s = (floor(s * 16.0) + 0.5) / 16.0;
            float nz = EdgeNoise(e, axis, s, 2.2, 1) * 0.62 + EdgeNoise(e, axis, s, 6.5, 2) * 0.38;
            return saturate((nz - 0.5) * 2.4 + 0.5) * 2.0 - 1.0;
        }

        void GroundLooks(float3 P, float3 g, Surf s, float3 game, float eye, inout float3 col, inout float3 albedo)
        {
            float3 N = FaceNormal(s.code);
            int3 bc = (int3)floor(g - N * 0.5);
            int palA;
            float4 gi = GroundInfo(bc, palA);
            int grpA = (int)round(gi.g * 255.0 / 16.0);
            if (_BS_Ground.x > 0.001 && s.code == 3 && grpA > 0)
            {
                bool pixel = _BS_Ground.z < 0.5;
                float amp = 0.45 * _BS_Ground.x;
                // soft style: a smooth curve, a noisy gradient across it (h = its half width)
                float h = pixel ? 0.0 : 0.05 + 0.25 * amp;
                float grain = pixel ? 0.0 : (GNoise2(P.xz * 7.0, 5) - 0.5) * 0.5 * amp + (GNoise2(P.xz * 23.0, 6) - 0.5) * 1.2 * h;
                float reach = pixel ? amp : amp + 1.7 * h;
                float2 f = frac(g.xz);
                int3 org = (int3)round(_VoxelOrigin);
                float best = pixel ? 0.0 : -h, bestDist = 0;
                int3 dirB = 0;
                int palB = 0;
                float4 giB = 0;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    int3 d = k == 0 ? int3(-1, 0, 0) : k == 1 ? int3(1, 0, 0) : k == 2 ? int3(0, 0, -1) : int3(0, 0, 1);
                    float dist = k == 0 ? f.x : k == 1 ? 1.0 - f.x : k == 2 ? f.y : 1.0 - f.y;
                    if (dist >= reach) continue;
                    int3 nc = bc + d;
                    int pn;
                    float4 gn = GroundInfo(nc, pn);
                    int grpN = (int)round(gn.g * 255.0 / 16.0);
                    if (grpN == 0 || pn == palA) continue;
                    if (Occ(nc + int3(0, 1, 0)) > 0.3) continue;            // the neighbour's top is covered
                    bool ax = k < 2;
                    int e = ax ? (org.x + bc.x + (k == 1 ? 1 : 0)) : (org.z + bc.z + (k == 3 ? 1 : 0));
                    float off = BorderOffset(e, ax ? 0 : 1, ax ? P.z : P.x, pixel) * amp * (pixel ? 1.0 : 0.75) + grain;   // border at e + off
                    float over = ((k == 1 || k == 3) ? -off : off) - dist;               // > 0: this pixel is past it
                    if (over > best) { best = over; bestDist = dist; dirB = d; palB = pn; giB = gn; }
                }
                float w = pixel ? (best > 0 ? saturate(best / (0.004 + eye * 0.0015)) : 0.0) : smoothstep(-h, h, best);
                if (w > 0.001)
                {
                    float3 albB;
                    // mirrored across the edge: the other block's texture right at the edge, so it continues without a seam
                    if (!TopAlbedoAt(P + (float3)dirB * max(2.0 * bestDist, 0.02), albB))
                    {
                        // hidden there: this texture's detail in the other block's colour
                        float3 cA = _VoxelPalette.Load(int3(palA, 0, 0)).rgb, cB = _VoxelPalette.Load(int3(palB, 0, 0)).rgb;
                        albB = min(albedo * (cB + 0.02) / (cA + 0.02), 2.0);
                    }
                    col = lerp(col, albB * game, w);
                    albedo = lerp(albedo, albB, w);
                    if (w > 0.5) gi = giB;
                }
            }
            if (_BS_Ground.y > 0.001 && gi.r > 0.01)
            {
                float4 wm = SAMPLE_TEXTURE2D_LOD(_WetMask, sampler_WetMask, (g.xz) / _VoxelSize, 0);
                float4 wp = _WetMask.Load(int3((int2)floor(g.xz), 0));
                float h = P.y - (_VoxelOrigin.y + round(wp.g * 255.0));            // height above that water
                float capH = 0.5 + 2.0 * wp.b;
                float vert = h > 0.0 ? saturate(1.0 - (h - 0.15) / capH) : saturate((h + 5.0) * 0.5);
                float edgeV = saturate(min(min(g.x, g.z), _VoxelSize - max(g.x, g.z)) / 8.0);
                float wet = saturate(wm.r * vert * (0.8 + 0.4 * CNoise(P.xz * 0.8)) * _BS_Ground.y) * gi.r * edgeV;
                if (wet > 0.002)
                {
                    float3 a2 = albedo * (1.0 - 0.45 * wet);
                    float l = dot(a2, float3(0.3, 0.59, 0.11));
                    a2 = max(l + (a2 - l) * (1.0 + 0.3 * wet), 0.0);
                    col *= clamp(a2 / max(albedo, 1e-4), 0.0, 1.5);
                    albedo = a2;
                }
            }
        }

        // ---------------------------------------------------------------- EXPERIMENTAL living liquids
        // Lava flows (the tops drift, the falls run down) under a crust of plates with glowing seams that breathes and
        // stays lit in the dark; acid and the other liquids swirl and bubble (acid glows a little); water foams along
        // the shore (lines running in) and its falls carry streaks downward. Kinds from _VoxelGround.b.
        float4 _BS_Liquids;      // x = on, y = time (seconds, wraps)
        float _BS_DebugView;     // Debug tab: 0 off, 1 caustics, 2 block light raw | smoothed, 3 point lights, 4 surfaces, 5 liquids
        float _BS_UnderOn;       // 1 = Liquids.cs draws the caustics under the water before the water

        float2 Voronoi2(float2 p, int seed)
        {
            float2 fl = floor(p);
            int2 i = (int2)fl;
            float2 f = p - fl;
            float d1 = 8.0, d2 = 8.0;
            [unroll] for (int y = -1; y <= 1; y++)
            [unroll] for (int x = -1; x <= 1; x++)
            {
                int2 c = i + int2(x, y);
                float2 d = float2(x, y) + float2(GRand(c.x, c.y, seed), GRand(c.x, c.y, seed + 1)) - f;
                float dd = dot(d, d);
                if (dd < d1) { d2 = d1; d1 = dd; } else if (dd < d2) d2 = dd;
            }
            return sqrt(float2(d1, d2));
        }

        float3 LavaLook(float3 P, float3 N, float t)
        {
            float2 q;
            if (abs(N.y) > 0.5) q = P.xz + float2(0.11, 0.07) * t;
            else { float h = abs(N.x) > 0.5 ? P.z : P.x; q = float2(h * 1.3, P.y * 0.6 + t * 0.45); }
            float2 w = q * 0.8 + 0.7 * float2(GNoise2(q * 0.45 + t * 0.03, 11), GNoise2(q * 0.45 - t * 0.025, 12));
            float2 c = Voronoi2(w * 1.6, 21);
            float seam = 1.0 - smoothstep(0.0, 0.1, c.y - c.x);
            float heat = GNoise2(w * 0.7 + t * 0.05, 13);
            float pulse = 0.85 + 0.15 * sin(t * 1.3 + heat * 6.0);
            float crust = smoothstep(0.3, 0.75, GNoise2(w * 2.3, 14)) * (1.0 - 0.7 * heat);
            float3 molten = float3(1.5, 0.36, 0.06) * (0.8 + 0.4 * heat);
            float3 col = lerp(molten, float3(0.11, 0.03, 0.015), crust * 0.9);
            return lerp(col, float3(3.0, 0.95, 0.18) * pulse, seam * (0.55 + 0.45 * heat) * (1.0 - 0.5 * crust));
        }

        // bubbles that grow and pop (a 3 x 3 grid per block, not every cell): bright rings
        float Bubbles(float2 p, float t, float rate)
        {
            p *= 3.0;
            float2 fl = floor(p);
            int2 i = (int2)fl;
            float2 f = p - fl;
            if (GRand(i.x, i.y, 32) > 0.55) return 0.0;
            float h = GRand(i.x, i.y, 31);
            float ph = frac(t * rate * (0.5 + h) + h * 7.0);
            float2 cp = 0.25 + 0.5 * float2(GRand(i.x, i.y, 33), GRand(i.x, i.y, 34));
            float r = 0.05 + 0.2 * ph;
            return smoothstep(0.05, 0.0, abs(length(f - cp) - r)) * (1.0 - ph) * step(ph, 0.92);
        }

        // foam along the shore of a water surface cell: distance to the nearest solid neighbour (sides and corners)
        float ShoreFoam(float3 P, float3 g, int3 wc, float t)
        {
            float2 f = frac(g.xz);
            float d = 2.0;
            if (Occ(wc + int3(-1, 0, 0)) > 0.3) d = min(d, f.x);
            if (Occ(wc + int3(1, 0, 0)) > 0.3) d = min(d, 1.0 - f.x);
            if (Occ(wc + int3(0, 0, -1)) > 0.3) d = min(d, f.y);
            if (Occ(wc + int3(0, 0, 1)) > 0.3) d = min(d, 1.0 - f.y);
            if (Occ(wc + int3(-1, 0, -1)) > 0.3) d = min(d, length(f));
            if (Occ(wc + int3(1, 0, -1)) > 0.3) d = min(d, length(float2(1.0 - f.x, f.y)));
            if (Occ(wc + int3(-1, 0, 1)) > 0.3) d = min(d, length(float2(f.x, 1.0 - f.y)));
            if (Occ(wc + int3(1, 0, 1)) > 0.3) d = min(d, length(1.0 - f));
            if (d > 1.0) return 0.0;
            float n = GNoise2(P.xz * 5.0 + t * 0.25, 41);
            float band = 1.0 - smoothstep(0.05, 0.42, d + (n - 0.5) * 0.18);
            float waves = 0.55 + 0.45 * sin(d * 16.0 - t * 2.4 + n * 4.0);
            float breakup = smoothstep(0.35, 0.65, GNoise2(P.xz * 9.0 - t * 0.4, 42));
            return saturate(band * waves * (0.4 + 0.6 * breakup));
        }

        // returns the kind of the liquid (0 none, 1 water, 2 lava, 3 acid, 4 other)
        int LiquidLooks(float3 P, float3 g, Surf s, float3 game, inout float3 col)
        {
            float3 N = FaceNormal(s.code - 7);
            int3 wc = (int3)floor(g - N * 0.5);
            int pal;
            float4 gi = GroundInfo(wc, pal);
            int kind = (int)round(gi.b * 255.0 / 32.0);
            float t = _BS_Liquids.y;
            if (kind == 2) { col = lerp(col, LavaLook(P, N, t), 0.93); return 2; }
            if (kind == 1)
            {
                if (s.code == 10) col = lerp(col, float3(0.85, 0.9, 0.95) * game, ShoreFoam(P, g, wc, t) * 0.65);
                else if (abs(N.y) < 0.5)
                {
                    float h = abs(N.x) > 0.5 ? P.z : P.x;
                    float st = smoothstep(0.45, 0.85, GNoise2(float2(h * 5.0, P.y * 0.9 + t * 2.6), 43));
                    col = lerp(col, col * 1.25 + float3(0.8, 0.88, 0.95) * game * 0.25, st * 0.6);
                }
                return 1;
            }
            if (kind >= 3)
            {
                float2 q = abs(N.y) > 0.5 ? P.xz : float2(abs(N.x) > 0.5 ? P.z : P.x, P.y + t * 0.3);
                float sw = GNoise2(q * 1.3 + float2(t * 0.08, -t * 0.05), 51) * 0.6 + GNoise2(q * 3.1 - t * 0.12, 52) * 0.4;
                float b = abs(N.y) > 0.5 ? Bubbles(P.xz, t, kind == 3 ? 0.5 : 0.25) : 0.0;
                float3 base = col * (0.78 + 0.45 * sw);
                col = kind == 3 ? base + col * 0.35 + b * float3(0.6, 1.2, 0.3) : base + b * col * 0.8;
                return kind;
            }
            return 0;
        }

        // ---------------------------------------------------------------- under the water, before it is drawn
        // Passes 8 / 9 run on the camera at BeforeForwardAlpha (Liquids.cs): the opaque picture is there, the game's
        // water not yet. The bottom and the walls behind a water surface get the sun's caustics (blocks above and the
        // clouds shade them; faces turned away get none), multiplied onto them - the water is then drawn over it as
        // usual. Living liquids: deep water dims red first, then green (pass 8), and adds its own blue-green (pass 9).
        TEXTURE2D_SAMPLER2D(_BS_UDepth, sampler_BS_UDepth);     // the helper camera's depth, with the water
        TEXTURE2D_SAMPLER2D(_BS_ODepth, sampler_BS_ODepth);     // the same without liquids
        float4 _BS_WRayBL, _BS_WRayBR, _BS_WRayTL, _BS_WRayTR, _BS_WCam;
        static const float3 WaterAbsorb = float3(0.16, 0.06, 0.045);

        struct v2fu { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        v2fu VertUnder(uint id : SV_VertexID)
        {
            v2fu o;
            float2 p = float2((id << 1) & 2, id & 2);
            o.pos = float4(p * 2.0 - 1.0, 0.0, 1.0);
            o.uv = float2(o.pos.x * 0.5 + 0.5, o.pos.y * _ProjectionParams.x * 0.5 + 0.5);
            return o;
        }

        // pass 10: fills the rows of the light visibility cache marked in _BS_LVBoxes (w > 0); the other rows keep
        // what they hold (discard, no clear). The row comes from the pixel itself, so writing and reading use the
        // same texel whatever way up the render target is.
        float4 FragLightVis(v2fu i) : SV_Target
        {
            int2 px = (int2)i.pos.xy;
            int row = clamp(px.y / 24, 0, 15);
            float4 bx = _BS_LVBoxes[row];
            if (bx.w < 0.5) discard;
            int x = px.x % 24, y = px.x / 24, z = px.y - row * 24;
            float3 C = bx.xyz + float3(x, y, z) + 0.5;          // world centre of the cell
            int3 cc = (int3)floor(C - _VoxelOrigin);
            if (Occ(cc) > 0.75) return 1.0;                     // solid
            float3 Lp = _BS_LVLights[row].xyz;
            int3 lc = (int3)floor(Lp - _VoxelOrigin);
            if (all(cc == lc)) return 0.98;
            float3 T = bx.w > 1.5 ? CubeShadowTarget(C, Lp, lc) : Lp;
            return MarchTo(C, T, lc) * 0.98;
        }

        // why the last UnderSetup found nothing (Debug View: Caustics): 1 no water surface, 2 no bottom in the depth
        // without liquids (found by tracing the voxels instead), 3 outside the voxel volume, 4 the cell is not water,
        // 5 no bottom at all
        static int _underWhy;
        static bool _underFar;      // beyond the voxel volume: depth from the view ray, light from the height map
        bool UnderSetup(float2 uv, out float3 P, out float3 V, out float thick, out float depth, out int3 wc, out float skyL)
        {
            P = 0; V = float3(0, 0, 1); thick = 0; depth = 0; wc = 0; skyL = 1;
            _underWhy = 0;
            _underFar = false;
            if (_BS_Caustic2.y > 0.5) return false;                  // camera under water: the composite does it
            Surf s = ReadSurf(uv);
            if (s.code < 8 || s.code > 13) { _underWhy = 1; return false; }   // no water surface in front of it
            float3 ray = lerp(lerp(_BS_WRayBL.xyz, _BS_WRayBR.xyz, uv.x), lerp(_BS_WRayTL.xyz, _BS_WRayTR.xyz, uv.x), uv.y);
            V = normalize(ray);
            float eyeW = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_BS_UDepth, sampler_BS_UDepth, uv, 0));
            float rawO = SAMPLE_DEPTH_TEXTURE_LOD(_BS_ODepth, sampler_BS_ODepth, uv, 0);
            float eyeO = LinearEyeDepth(rawO);
            if (Linear01Depth(rawO) > 0.99 || eyeO <= eyeW + 0.02)
            {
                // the bottom is missing from the depth without liquids (some chunk meshes - fading in, far copies -
                // are not drawn there): find it in the voxels along the view ray from the water surface
                float3 Pw = _BS_WCam.xyz + ray * eyeW;
                int3 hc;
                float tb = TraceSolid(Pw + V * 0.02, V, 48, hc);
                if (tb <= 0)
                {
                    // seen at a low angle the ray needs more steps than that: the bottom straight under the surface
                    // point instead (down the column), the view ray meeting that height - fine for a seabed
                    int3 cc = (int3)floor(Pw - _VoxelOrigin - float3(0, 0.05, 0));
                    float yb = -1;
                    [loop] for (int k = 0; k < 48; k++)
                    {
                        float o = Occ(cc - int3(0, k, 0));
                        if (o < 0) break;
                        if (o > 0.75) { yb = _VoxelOrigin.y + cc.y - k + 1; break; }
                    }
                    if (yb < 0 || V.y > -0.02) { _underWhy = 5; return false; }
                    tb = (Pw.y - yb) / -V.y;
                }
                _underWhy = 2;
                eyeO = eyeW + (tb + 0.02) / max(length(ray), 1e-4);
            }
            P = _BS_WCam.xyz + ray * eyeO;
            thick = length(ray) * (eyeO - eyeW);
            float3 g = P - _VoxelOrigin;
            if (any(g < 1) || any(g > _VoxelSize - 1))
            {
                if (_underWhy == 2) { _underWhy = 3; return false; }    // the bottom came from the voxels: none here
                _underFar = true;
                depth = thick * max(-V.y, 0.05);
                skyL = s.sky;
                return true;
            }
            wc = (int3)floor(g - V * 0.05);
            // sea plants (kelp, kombu - not every one is an "underwater block" in the game) fill the cell above the
            // bottom: the water is above them
            [unroll] for (int up = 0; up < 3; up++)
            {
                if (IsWater(wc)) break;
                float oc = Occ(wc);
                if (oc < 0.02 || oc > 0.3) break;
                wc.y += 1;
            }
            if (!IsWater(wc)) { _underWhy = 4; return false; }      // lava, acid...: nothing to see through
            depth = max(WaterTop(wc) - P.y, 0.0);
            skyL = s.sky;
            return true;
        }

        // the caustic gain on the opaque pixel behind a water surface (1 = none); hit: water bottom there
        float UnderCaustic(float2 uv, out bool hit, out float thick, out float visOut)
        {
            float3 P, V; float depth, skyL; int3 wc;
            visOut = 1;
            hit = UnderSetup(uv, P, V, thick, depth, wc, skyL);
            if (!hit) return 1;
            float m = 1;
            float cK = abs(_BS_Caustic.w);
            float dist = length(P - _BS_WCam.xyz);
            if (cK > 0.002 && dist < 300.0)
            {
                float3 Lc = _BS_Caustic.xyz;
                float3 Lw = RefractedLight(Lc);                                                  // refracted into the water
                int3 cb = (int3)floor(P - _VoxelOrigin + V * 0.05);                              // the block behind
                int3 dn = wc - cb;
                float3 N = _underFar ? float3(0, 1, 0) : ((abs(dn.x) + abs(dn.y) + abs(dn.z)) == 1 ? (float3)dn : -V);
                float ndl = saturate(dot(N, Lw) * 1.5 + 0.15);
                float vis = ndl > 0.01 ? (_underFar ? FarShadow(P + Lw * (depth / max(Lw.y, 0.05)), Lc) * CloudShadow(P)
                                                    : LightUnderWater(P, N, Lc, Lw, depth)) : 0.0;
                if (_BS_Caustic.w < 0) vis *= smoothstep(0.6, 0.95, skyL);
                visOut = ndl > 0.01 ? vis : 1.0;          // the debug view marks real shadows only, not faces turned away
                // deeper: the net goes soft and faint (the light spreads), farther: it fades out (no fine net far away)
                float I = CausticAt(P, Lw, depth, _BS_Caustic2.x);
                I = lerp(I, 1.0, min(saturate((depth - 3.0) / 14.0) * 0.85 + saturate((dist - 70.0) / 140.0) * 0.6, 0.92));
                float K = cK * vis * ndl * smoothstep(0.05, 0.6, depth) * exp(-depth * 0.09) * saturate((300.0 - dist) / 100.0);
                m *= CausticMul(I, K);
            }
            return m;
        }

        float4 FragUnderMul(v2fu i) : SV_Target
        {
            bool hit; float thick;
            float visO;
            float m = UnderCaustic(i.uv, hit, thick, visO);
            if (!hit) return 1;
            float3 mm = m;
            if (_BS_Liquids.x > 0.5) mm *= exp(-WaterAbsorb * thick);
            if (_BS_DebugView > 0.5) mm = 1;                         // the debug views show it on their own
            return float4(mm, 1);
        }

        float4 FragUnderAdd(v2fu i) : SV_Target
        {
            float3 P, V; float thick, depth, skyL; int3 wc;
            if (_BS_Liquids.x < 0.5 || !UnderSetup(i.uv, P, V, thick, depth, wc, skyL)) return 0;
            float3 lightIn = _BS_SunColor.rgb * (0.15 + 0.85 * skyL) + 0.02;
            return float4(float3(0.02, 0.085, 0.095) * lightIn * (1.0 - exp(-WaterAbsorb * thick)), 0);
        }

        // The game's block light smoothed over the face (and a little over the block edges): the game spreads its
        // corner light over two triangles per face, which shows as a diagonal crease and hard steps at the block
        // edges once the light is coloured and strong (the mod's colour and falloff settings make it so).
        float3 SmoothBlockLight(float3 P, float3 N, int code, float3 blk0)
        {
            float3 an = abs(N);
            float3 t1 = an.x > 0.5 ? float3(0, 1, 0) : float3(1, 0, 0);
            float3 t2 = an.z > 0.5 ? float3(0, 1, 0) : float3(0, 0, 1);
            if (an.y > 0.5) { t1 = float3(1, 0, 0); t2 = float3(0, 0, 1); }
            float3 sum = blk0 * 2.0;
            float w = 2.0;
            [unroll] for (int q = 0; q < 8; q++)
            {
                float a = q * 0.785398 + 0.39;
                float r = (q & 1) ? 0.42 : 0.24;
                float3 Q = P + (t1 * cos(a) + t2 * sin(a)) * r;
                float4 cq = mul(_BS_VP2, float4(Q, 1));
                if (cq.w < 0.05) continue;
                float2 uq = cq.xy / cq.w * 0.5 + 0.5;
                if (any(uq < 0.0) || any(uq > 1.0)) continue;
                if (ReadSurf(uq).code != code) continue;
                float3 Pq = WorldPos(uq, LinearEyeDepth(RawDepth(uq)));
                if (abs(dot(Pq - Q, N)) > 0.03) continue;                   // another surface there
                sum += SAMPLE_TEXTURE2D_LOD(_BS_GLight, sampler_BS_GLight, uq, 0).rgb * 0.9412;
                w += 1.0;
            }
            return sum / w;
        }

        // Debug views (Debug tab): 1 caustics (yellow = brighter, blue = darker, grey = none), 2 the game's block light
        // left raw | right smoothed, 3 light of light blocks and flashes, 4 surface codes of the G-buffer (faces +X red,
        // -X dark red, top green, bottom dark green, +Z blue, -Z dark blue, plants light green, water cyan, selection
        // white, others grey), 5 kinds of liquid (water blue, lava orange, acid green, other purple)
        float3 DebugView(float2 uv, float3 col, Surf s, bool sky, float3 g, float3 add, float3 cMul, float3 rawL, float3 smoothL, float4 lv, float3 gameL)
        {
            int v = (int)round(_BS_DebugView);
            float3 grey = dot(col, float3(0.299, 0.587, 0.114)) * 0.25;
            if (v == 1)
            {
                float gain = cMul.g;
                bool hit = false;
                float thick = 0, visO = 1;
                if (_BS_UnderOn > 0.5 && s.code >= 8 && s.code <= 13) gain = UnderCaustic(uv, hit, thick, visO);
                bool touched = hit || abs(cMul.g - 1.0) > 1e-3;
                // why nothing: dark red outside the voxels, orange the cell is not water, dark blue no bottom found
                if (!touched && s.code >= 8 && s.code <= 13 && _BS_UnderOn > 0.5)
                    return _underWhy == 3 ? float3(0.35, 0.05, 0.05) : _underWhy == 4 ? float3(1.0, 0.45, 0.0) : _underWhy == 5 ? float3(0.05, 0.05, 0.4) : grey;
                if (!touched) return grey;
                if (hit && _underWhy == 2) grey += float3(0.0, 0.1, 0.25);     // bottom found in the voxels (not in the depth)
                if (hit && visO < 0.05 && abs(_BS_Caustic.w) > 0.002) return grey + float3(0.3, 0.0, 0.4);   // under water, in shadow
                return grey + float3(0, 0.06, 0) + (gain >= 1.0 ? float3(1.0, 0.9, 0.2) * (gain - 1.0) : float3(0.1, 0.3, 1.0) * (1.0 - gain) * 2.0);
            }
            if (v == 2) return uv.x < 0.5 ? rawL : smoothL;
            if (v == 6) return sky ? 0 : lv.r;          // sun shadows (white = sunlit)
            if (v == 7) return sky ? 0 : lv.g;          // ambient occlusion
            if (v == 8) return sky ? 0 : gameL;         // the game's own light (sky + block light)
            if (v == 3) return grey * 0.5 + add * 1.5;
            if (v == 4)
            {
                if (sky) return 0;
                int c = s.code;
                return c == 0 ? float3(0.3, 0.3, 0.3) : c == 1 ? float3(1, 0.2, 0.2) : c == 2 ? float3(0.5, 0.1, 0.1) : c == 3 ? float3(0.2, 1, 0.2)
                     : c == 4 ? float3(0.1, 0.5, 0.1) : c == 5 ? float3(0.2, 0.4, 1) : c == 6 ? float3(0.1, 0.2, 0.5) : c == 7 ? float3(0.6, 1, 0.3)
                     : (c >= 8 && c <= 13) ? float3(0, 0.9, 0.9) : c == 15 ? float3(1, 1, 1) : float3(1, 0, 1);
            }
            if (v == 5)
            {
                if (s.code < 8 || s.code > 13) return grey;
                float3 Nl = FaceNormal(s.code - 7);
                int pal;
                float4 gi = GroundInfo((int3)floor(g - Nl * 0.5), pal);
                int kind = (int)round(gi.b * 255.0 / 32.0);
                return kind == 1 ? float3(0.1, 0.4, 1) : kind == 2 ? float3(1, 0.4, 0) : kind == 3 ? float3(0.3, 1, 0.1) : kind == 4 ? float3(0.7, 0.2, 1) : float3(1, 0, 0);
            }
            return col;
        }

        // pass 11: the light of the light blocks and flashes on every pixel (PointLights), on its own: inside the
        // composite this loop alone made the whole shader hold 47 registers instead of 29 (fewer pixels in flight).
        // The composite reads it back (PointLightTex) at the same pixel. Water gets 0.6 of it, lava none (the
        // composite decides that, as before).
        TEXTURE2D_SAMPLER2D(_BS_PLTex, sampler_BS_PLTex);
        float _BS_PLTexOn;
        float3 PointLightTex(float2 uv) { return SAMPLE_TEXTURE2D_LOD(_BS_PLTex, sampler_BS_PLTex, uv, 0).rgb; }

        float4 FragPointLights(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;            // the composite reads this texel at its (seam-healed) uv: the same pixel's light
            float raw = RawDepth(uv);
            if (Linear01Depth(raw) > 0.99) return 0;
            Surf s = ReadSurf(uv);
            if (s.code == 15) return 0;
            float eye = LinearEyeDepth(raw);
            float3 P = WorldPos(uv, eye);
            float3 g = P - _VoxelOrigin;
            bool inVolume = all(g >= 1) && all(g <= _VoxelSize - 1);
            float3 add;
            if (s.code == 0) add = PointLights(P, float3(0, 0, 0), false, false);              // mobs, items
            else if (s.code >= 8) add = PointLights(P, FaceNormal(s.code - 7), true, inVolume) * 0.6;   // liquids
            else
            {
                bool face = s.code <= 6;
                add = PointLights(P, face ? FaceNormal(s.code) : float3(0, 1, 0), face, inVolume);
            }
            return float4(add, 1);
        }

        float4 FragComposite(VaryingsDefault i) : SV_Target
        {
            // The sky (a third to a half of the picture outdoors) only gets the halos, the light shafts, the fog and the
            // under-water tint - unless it shows through a crack between blocks (the seam fix fills those from the
            // blocks around: they have blocks next to them). Same result as the full path below, much less work.
            if (_BS_DebugView < 0.5 && Linear01Depth(RawDepth(i.texcoord)) > 0.99)
            {
                float2 sdx = float2(_ScreenSize.z, 0), sdy = float2(0, _ScreenSize.w);
                bool open = _Params2.y < 0.5 ||
                    (Linear01Depth(RawDepth(i.texcoord - sdx)) > 0.99 && Linear01Depth(RawDepth(i.texcoord + sdx)) > 0.99 &&
                     Linear01Depth(RawDepth(i.texcoord - sdy)) > 0.99 && Linear01Depth(RawDepth(i.texcoord + sdy)) > 0.99);
                if (open)
                {
                    float4 sc = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.texcoord);
                    float3 srd = normalize(WorldPos(i.texcoord, 1.0) - _CamPos);
                    if (_BS_Light.z > 0.001) sc.rgb += Halos(srd, 1e5) * _BS_Light.z * 0.012;
                    if (_BS_ShaftOn > 0.5) sc.rgb += _BS_ShaftCol.rgb * SAMPLE_TEXTURE2D_LOD(_BS_ShaftTex, sampler_BS_ShaftTex, i.texcoord, 0).r;
                    if (_BS_ValleyFog.x > 0.00005) sc.rgb = ValleyFogApply(sc.rgb, srd, 600.0);
                    if (_BS_Looks.w > 0.5)
                    {
                        float3 str = exp(-float3(0.07, 0.022, 0.014) * 40.0);
                        sc.rgb = sc.rgb * str + float3(0.015, 0.07, 0.085) * (1.0 - str.g);
                    }
                    return sc;
                }
            }
            if (ReadSurf(i.texcoord).code == 15) return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.texcoord);   // selection outline
            float2 uvc = _Params2.y > 0.5 ? HealUV(i.texcoord) : i.texcoord;
            float4 col = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvc);
            float4 v = LightSample(uvc);
            Surf s = ReadSurf(uvc);
            if (s.code == 15) return col;                               // the block selection outline: untouched
            float k = _Params.x;
            float raw = RawDepth(uvc);
            bool sky = Linear01Depth(raw) > 0.99;
            float eye = LinearEyeDepth(raw);
            float3 P = WorldPos(uvc, eye);
            float3 g = P - _VoxelOrigin;
            bool inVolume = all(g >= 1) && all(g <= _VoxelSize - 1);
            bool lights = _BS_PLTexOn > 0.5;                    // pass 11 ran (light blocks or flashes around)
            float3 torchP = _BS_PlayerTorch.rgb / (eye * eye + max(_BS_PlayerTorch.w, 0.5));

            float3 ratio3 = 1, add = 0, albedo = 0;
            float3 dbgRaw = 0, dbgSmooth = 0, dbgGame = 0;
            if (sky) { }
            else if (s.code == 0)
            {
                // mobs, NPCs, items: shadows of blocks, and the light of light blocks and flashes
                ratio3 = lerp(1.0 - 0.8 * k, 1.0, v.r);
                albedo = col.rgb / 0.65;
                if (_BS_Looks.z > 0.01)
                {
                    // wet fur and armour after rain: a little darker, a cool sheen on the edges
                    float3 Nm = NormalAt(uvc, P);
                    float rim = pow(1.0 - saturate(dot(Nm, normalize(_CamPos - P))), 3.0);
                    col.rgb = col.rgb * (1.0 - 0.15 * _BS_Looks.z) + _BS_SunColor.rgb * rim * 0.22 * _BS_Looks.z;
                }
                if (lights) add = PointLightTex(uvc);
            }
            else
            {
                bool water = s.code >= 8;
                bool face = s.code <= 6;
                float3 N = water ? FaceNormal(s.code - 7) : (face ? FaceNormal(s.code) : float3(0, 1, 0));
                float3 blk = SAMPLE_TEXTURE2D_LOD(_BS_GLight, sampler_BS_GLight, uvc, 0).rgb * 0.9412;
                float sk = s.sky * 0.9412;
                float3 sunC = _BS_SunColor.rgb;
                float3 game = blk + sk * sunC + torchP;                         // what the game lit this pixel with
                dbgGame = game;
                albedo = min(col.rgb / max(game, 0.05), 2.0);
                if ((_BS_Ground.x > 0.001 || _BS_Ground.y > 0.001) && face && inVolume && eye < 90.0)
                {
                    float3 c3 = col.rgb;
                    GroundLooks(P, g, s, game, eye, c3, albedo);
                    col.rgb = c3;
                }
                // snow settling on the tops of blocks under the open sky (patchy at first)
                if (_BS_Snow.x > 0.001 && s.code == 3)
                {
                    int2 cc = (int2)floor(P.xz - _VoxelOrigin.xz);
                    float coldK = (any(cc < 0) || any(cc >= (int)_VoxelSize)) ? 0.0 : _ColdMask.Load(int3(cc, 0));
                    float pn = CFbm(P.xz * 0.3 + 3.7, 3) + 0.15 * CNoise(P.xz * 2.3);
                    float m = saturate((pn + _BS_Snow.x * 1.35 - 1.0) * 5.0) * smoothstep(0.6, 0.95, s.sky) * saturate(coldK * 1.5);
                    if (m > 0.001)
                    {
                        // snow is not a flat carpet: soft drifts, a little of the ground's relief, sparkles in the sun
                        float tl = saturate(dot(albedo, float3(0.3, 0.59, 0.11)));
                        float drift = CNoise(P.xz * 1.7) * 0.6 + CNoise(P.xz * 5.3) * 0.4;
                        float3 snowAlb = float3(0.9, 0.93, 0.98) * (0.8 + 0.12 * drift + 0.16 * (tl - 0.35));
                        float2 sc = floor(P.xz * 24.0);
                        float sp = step(0.994, frac(sin(dot(sc, float2(12.9898, 78.233))) * 43758.5453));
                        snowAlb += sp * 0.8 * v.r;
                        m *= lerp(0.75, 1.0, saturate(m * 2.0 - drift * 0.4));      // thinner at the edges of patches
                        col.rgb = lerp(col.rgb, snowAlb * game, m);
                        albedo = lerp(albedo, snowAlb, m);
                    }
                }
                // autumn: green leaves turn orange, red and yellow (each tree a little different), grass goes straw-yellow
                if (_BS_Looks.x > 0.01 && s.code <= 7 && inVolume)
                {
                    if (albedo.g > albedo.r * 1.08 && albedo.g > albedo.b * 1.1)
                    {
                        int3 bc = (int3)floor(s.code == 7 ? g : g - FaceNormal(s.code) * 0.5);
                        float oc = Occ(bc);
                        bool leafB = oc > 0.44 && oc < 0.75;
                        float hh = CHash(float2(bc.x * 1.31 + bc.y * 0.71, bc.z * 1.73 + bc.y * 0.37));
                        float ht = CHash(float2(floor(bc.x / 5.0), floor(bc.z / 5.0)));            // one tree, one mood
                        float3 tint = leafB ? (hh < 0.45 ? float3(0.95, 0.45, 0.1) : hh < 0.7 ? float3(0.82, 0.2, 0.07) : float3(0.95, 0.75, 0.15))
                                            : float3(0.72, 0.62, 0.26);
                        float l0 = dot(albedo, float3(0.3, 0.59, 0.11));
                        float3 na = tint * l0 / max(dot(tint, float3(0.3, 0.59, 0.11)), 0.05);
                        float kA = _BS_Looks.x * (leafB ? smoothstep(0.15, 0.6, ht + _BS_Looks.x * 0.45) : 0.5)
                                 * saturate((albedo.g - max(albedo.r, albedo.b)) * 6.0);
                        col.rgb = lerp(col.rgb, na * game, kA);
                        albedo = lerp(albedo, na, kA);
                    }
                }
                if (water)
                {
                    int lk = 0;
                    if (_BS_Liquids.x > 0.5 && inVolume && eye < 150.0)
                    {
                        float3 c3 = col.rgb;
                        lk = LiquidLooks(P, g, s, game, c3);
                        col.rgb = c3;
                    }
                    if (lk == 2) ratio3 = 1.0;                                  // lava glows by itself
                    else
                    {
                        ratio3 = lerp(1.0 - 0.55 * k, 1.0, v.r);
                        if (lk == 3) ratio3 = max(ratio3, 0.8);
                        if (lights) add = PointLightTex(uvc);
                    }
                }
                else
                {
                    float ao = lerp(1.0, v.g, _Params.y);
                    // the sky light where the sky really reaches (the game's stays full in rooms built under open sky)
                    float skyW = s.sky;
                    if (_BS_VoxelSkyOn > 0.5 && face && inVolume)
                    {
                        float3 gp = P + N * 0.5 - _VoxelOrigin;
                        float edgeS = saturate(min(min(min(gp.x, gp.y), gp.z), _VoxelSize - max(max(gp.x, gp.y), gp.z)) / 10.0 - 0.2);
                        float vs = saturate(_VoxelSky.SampleLevel(sampler_VoxelSky, gp / _VoxelSize, 0) * 17.0) + 0.03;
                        skyW = lerp(s.sky, min(s.sky, vs), edgeS);
                    }
                    float skW = skyW * 0.9412;
                    float kk = k * lerp(0.5, 1.0, skyW);                        // less re-lighting deep inside
                    float3 blkS = (face && eye < 45.0 && max(blk.r, max(blk.g, blk.b)) > 0.02) ? SmoothBlockLight(P, N, s.code, blk) : blk;
                    // a light block's own faces: without the light it puts there itself (it lit the whole face, stone
                    // and all; only its glowing inclusions shine, added below)
                    if (face && inVolume)
                    {
                        int3 ob = (int3)floor(g - N * 0.5);
                        int po = (int)round(_VoxelColorTex.Load(int4(ob, 0)) * 255.0);
                        float4 own = po > 0 ? _VoxelEmit.Load(int3(po, 3, 0)) : float4(0, 0, 0, 0);
                        if (own.a > 0.5) blkS = max(blkS - own.rgb * 0.95, 0.0);
                    }
                    float3 flood = FloodLight(blkS) * ao * (1.0 - 0.35 * saturate(_BS_Light.x));
                    dbgRaw = FloodLight(blk); dbgSmooth = FloodLight(blkS);
                    float3 wanted = flood + sunC * (skW * ao * (1.0 - kk) + 0.9412 * kk * v.r) + torchP;
                    ratio3 = clamp((wanted + 0.015) / (game + 0.015), 0.15, 3.0);
                    ratio3 *= lerp(1.0, v.a, _Params.w);
                    if (lights) add = PointLightTex(uvc);
                    // a light block (crystal, ore, lantern) shines on its own faces: its light came from inside it, so
                    // its faces got none of it and looked like the block shaded itself
                    if (face && inVolume && _BS_Light.z > 0.001)
                    {
                        int3 eb = (int3)floor(g - N * 0.5);
                        int pe = (int)round(_VoxelColorTex.Load(int4(eb, 0)) * 255.0);
                        float4 em = pe > 0 ? _VoxelEmit.Load(int3(pe, 0, 0)) : float4(0, 0, 0, 0);
                        if (em.a > 0.5)
                        {
                            // only the part of the texture that holds the light glows (the inclusions of an ore, the
                            // crystal itself): the pixel goes with the nearer of the texture's two colours
                            float4 stC = _VoxelEmit.Load(int3(pe, 1, 0)), inC = _VoxelEmit.Load(int3(pe, 2, 0));
                            float m = 1.0, k = 0.8;
                            if (stC.a > 0.25)
                            {
                                // the texel's hue (r/sum, g/sum) and its brightness against the block's average, as the
                                // mod measured the two colour groups of the texture
                                float3 avgC = _VoxelPalette.Load(int3(pe, 0, 0)).rgb;
                                float sA = albedo.r + albedo.g + albedo.b + 0.003;
                                float lA = dot(albedo, float3(0.299, 0.587, 0.114)) / max(dot(avgC, float3(0.299, 0.587, 0.114)), 0.02);
                                float3 q = float3(albedo.r / sA, albedo.g / sA, 0.25 * saturate(lA * 0.5));
                                float3 qs = float3(stC.r, stC.g, stC.b * 0.25), qi = float3(inC.r, inC.g, inC.b * 0.25);
                                float w = smoothstep(-0.01, 0.01, distance(q, qs) - distance(q, qi));
                                m = lerp(stC.a > 0.75 ? 1.0 : 0.0, inC.a > 0.75 ? 1.0 : 0.0, w);
                                k = 1.4;
                            }
                            add += em.rgb * k * m * _BS_Light.z;
                        }
                    }
                }
            }
            // block relief: crevices of bricks, cobbles, planks look deeper (darker), and texels shade each other from the sun
            if (_BS_Looks.y > 0.5 && s.code >= 1 && s.code <= 6 && inVolume && eye < 22.0)
            {
                float3 Nf = FaceNormal(s.code);
                int clsR = SurfaceClass(VoxelColorAt((int3)floor(g - Nf * 0.5)));
                float dk = clsR == 3 ? 1.0 : clsR == 2 ? 0.55 : clsR == 1 ? 0.3 : 0.0;
                if (dk > 0)
                {
                    float3 an = abs(Nf);
                    float3 t1 = an.x > 0.5 ? float3(0, 1, 0) : float3(1, 0, 0);
                    float3 t2 = an.z > 0.5 ? float3(0, 1, 0) : float3(0, 0, 1);
                    if (an.y > 0.5) { t1 = float3(1, 0, 0); t2 = float3(0, 0, 1); }
                    float l0 = dot(col.rgb, float3(0.3, 0.59, 0.11));
                    float ls = 0;
                    [unroll] for (int q = 0; q < 4; q++)
                    {
                        float3 Q = P + (q < 2 ? t1 : t2) * ((q & 1) ? 0.05 : -0.05);
                        float4 cq = mul(_BS_VP2, float4(Q, 1));
                        float2 uq = cq.xy / cq.w * 0.5 + 0.5;
                        ls += dot(SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uq, 0).rgb, float3(0.3, 0.59, 0.11));
                    }
                    float cav = saturate((ls * 0.25 - l0) / max(ls * 0.25, 0.02) * 2.5);
                    float shadowR = 0;
                    float3 Ls = _LightDir - Nf * dot(_LightDir, Nf);
                    if (dot(Ls, Ls) > 0.01 && v.r > 0.1)
                    {
                        Ls = normalize(Ls);
                        [unroll] for (int k2 = 1; k2 <= 3; k2++)
                        {
                            float4 cq = mul(_BS_VP2, float4(P + Ls * (0.025 * k2), 1));
                            float2 uq = cq.xy / cq.w * 0.5 + 0.5;
                            float hq = dot(SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uq, 0).rgb, float3(0.3, 0.59, 0.11));
                            shadowR = max(shadowR, (hq - l0) / max(hq, 0.02) - 0.08 * k2);
                        }
                        shadowR = saturate(shadowR * 2.0) * v.r;
                    }
                    float fadeR = saturate((22.0 - eye) / 8.0) * dk;
                    ratio3 *= 1.0 - fadeR * (0.3 * cav + 0.28 * shadowR);
                }
            }
            // caustics on the bottom and the walls under sunlit water
            float3 cMul = 1, cAdd = 0;
            float cK = abs(_BS_Caustic.w);
            // only in the variant for the camera under water / no under-water pass (above the water the pass before
            // the water draws them): this block alone held a good part of the composite's registers
        #if BS_COMP_CAUSTICS
            if (cK > 0.002 && !sky && inVolume && eye < 160.0)
            {
                float3 Lc = _BS_Caustic.xyz;
                float3 Lw = RefractedLight(Lc);                                                  // refracted into the water
                float tc = _BS_Caustic2.x;
                float fadeD = saturate((160.0 - eye) / 70.0);
                // above the water the caustics are drawn onto the bottom before the water (Liquids.cs, passes 8/9)
                bool underPass = _BS_UnderOn > 0.5 && _BS_Caustic2.y < 0.5;
                if (s.code >= 1 && s.code <= 6 && !underPass)
                {
                    float3 Nc = FaceNormal(s.code);
                    int3 cell = (int3)floor(g + Nc * 0.5);
                    if (IsWater(cell))
                    {
                        float depth = max(WaterTop(cell) - P.y, 0.0);
                        // light reaching the face through the voxels (sun or moon; the game's sky light fell off
                        // block by block under water, so the moon's caustics showed only in bands on the shallows)
                        float I = CausticAt(P, Lw, depth, tc);
                        I = lerp(I, 1.0, min(saturate((depth - 3.0) / 14.0) * 0.85 + saturate((eye - 25.0) / 60.0) * 0.6, 0.92));
                        float ndl = saturate(dot(Nc, Lw) * 1.5 + 0.15);
                        float vis = ndl > 0.01 ? LightUnderWater(P, Nc, Lc, Lw, depth) : 0.0;
                        // seen through the water the far bottom fades: the camera's own water swallows the light
                        float K = cK * vis * ndl * fadeD * smoothstep(0.05, 0.5, depth) * exp(-depth * 0.09)
                                * (_BS_Caustic2.y > 0.5 ? exp(-eye * 0.035) : 1.0);
                        cMul = CausticMul(I, K);
                    }
                }
                else if (s.code == 10 && _BS_Caustic2.y < 0.5 && !underPass)
                {
                    // the bottom seen through the water surface
                    float3 Vd = normalize(P - _CamPos);
                    float3 Vr = refract(Vd, float3(0, 1, 0), 0.75);
                    int3 hc;
                    float tb = TraceSolid(P + Vr * 0.02, Vr, 24, hc);
                    if (tb > 0)
                    {
                        float3 Pb = P + Vr * tb;
                        float depth = max(P.y - Pb.y, 0.0);
                        float I = CausticPattern(Pb.xz + Lw.xz / Lw.y * depth, tc, depth);
                        float vis = _BS_Caustic.w > 0 ? v.r : smoothstep(0.6, 0.95, s.sky);
                        float trans = exp(-(tb + depth) * 0.16);
                        float K = cK * vis * fadeD * trans * smoothstep(0.05, 0.5, depth);
                        float3 alb = VoxelColorAt(hc).rgb;
                        cAdd = alb * _BS_CausticCol.rgb * K * max(min(I, 5.0) - 0.75, 0.0) * 0.4;
                        cMul = lerp(1.0, 0.9 + 0.1 * saturate(I), K);
                    }
                }
            }
        #endif
            // the effect runs after transparent objects: keep glowing things (flames, sparks) bright
            float lum = dot(col.rgb, float3(0.299, 0.587, 0.114));
            ratio3 = lerp(ratio3, max(ratio3, 1.0), saturate(lum - 1.0));
            col.rgb = col.rgb * ratio3 * cMul + albedo * add + cAdd;
            if (_BS_Light.z > 0.001)
            {
                float3 rd = normalize(WorldPos(uvc, 1.0) - _CamPos);
                col.rgb += Halos(rd, sky ? 1e5 : length(P - _CamPos)) * _BS_Light.z * 0.012;
            }
            if (_BS_ShaftOn > 0.5) col.rgb += _BS_ShaftCol.rgb * SAMPLE_TEXTURE2D_LOD(_BS_ShaftTex, sampler_BS_ShaftTex, uvc, 0).r;
            if (_BS_ValleyFog.x > 0.00005) col.rgb = ValleyFogApply(col.rgb, normalize(WorldPos(uvc, 1.0) - _CamPos), sky ? 600.0 : length(P - _CamPos));
            if (_BS_Looks.w > 0.5)
            {
                // under water red fades first, then green: the distance turns blue-green
                float dW = sky ? 40.0 : min(length(P - _CamPos), 60.0);
                float3 tr = exp(-float3(0.07, 0.022, 0.014) * dW);
                col.rgb = col.rgb * tr + float3(0.015, 0.07, 0.085) * (1.0 - tr.g);
            }
            // the debug views only in their own shader variant: their code (the under-water caustics trace among it)
            // made the normal composite hold ~50 registers - fewer pixels in flight on the GPU
        #if BS_DEBUG_VIEW
            if (_BS_DebugView > 0.5) col.rgb = DebugView(uvc, col.rgb, s, sky, g, add, cMul, dbgRaw, dbgSmooth, v, dbgGame);
        #endif
            return col;
        }
        // ---------------------------------------------------------------- reflections
        // Water (and, while it rains, wet blocks and puddles) reflect the world: a ray is traced over the screen
        // first (exact colours of everything visible), then through the voxel volume (blocks behind the camera or off
        // screen, coloured by the average colour of their texture), then the sky (a cubemap of the game's own sky).
        TextureCube _BS_SkyCube;
        SamplerState sampler_BS_SkyCube;
        float4x4 _BS_ViewProj;
        float4 _BS_Refl;       // x = strength, y = wetness, z = time, w = 1 when the camera is under water
        float4 _BS_FogColor;   // rgb = fog colour, a = fog density
        float _BS_HasSky;
        float4 _BS_Glint;      // xyz = direction to the sun (w > 0) or the moon (w < 0), |w| = strength (0 = none)
        float4 _BS_GlintColor;

        float Hash21(float2 p)
        {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }
        float VNoise(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            float a = Hash21(i), b = Hash21(i + float2(1, 0)), c = Hash21(i + float2(0, 1)), d = Hash21(i + 1.0);
            return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
        }

        // slope of gentle water waves
        float2 Waves(float2 xz, float t)
        {
            float2 g = 0;
            g += float2(0.8, 0.6)   * cos(dot(xz, float2(0.8, 0.6)) * 1.9 + t * 1.1);
            g += float2(-0.5, 0.86) * cos(dot(xz, float2(-0.5, 0.86)) * 2.9 + t * 1.6) * 0.6;
            g += float2(0.3, -0.95) * cos(dot(xz, float2(0.3, -0.95)) * 5.3 + t * 2.4) * 0.35;
            g += float2(-0.9, -0.4) * cos(dot(xz, float2(-0.9, -0.4)) * 8.7 + t * 3.3) * 0.2;
            return g;
        }

        // slope of expanding rings from rain drops
        float2 Ripples(float2 xz, float t)
        {
            float2 g = 0;
            [unroll] for (int k = 0; k < 2; k++)
            {
                float2 p = xz * 1.7 + k * float2(0.37, 0.71);
                float2 cell = floor(p);
                float h = Hash21(cell + k * 17.13);
                float2 d = frac(p) - 0.5 - (float2(Hash21(cell + 3.1), Hash21(cell + 7.7)) - 0.5) * 0.4;
                float r = length(d);
                float ph = frac(t * 0.8 + h);
                float x = (r - ph * 0.45) * 28.0;
                g += d / max(r, 1e-3) * (1.0 - ph) * exp(-x * x * 0.35) * sin(x);
            }
            return g;
        }


        float3 SkyColor(float3 R, float lod)
        {
            float3 c = _BS_HasSky > 0.5 ? _BS_SkyCube.SampleLevel(sampler_BS_SkyCube, R, lod).rgb
                                        : lerp(_BS_FogColor.rgb, _BS_FogColor.rgb * 0.75 + float3(0.04, 0.08, 0.16), saturate(R.y * 2.0));
            float4 mo = MoonSample(R);
            c = c * (1.0 - mo.a) + mo.rgb;
            float4 cl = CloudSample2D(R);
            return lerp(c, cl.rgb, cl.a);
        }

        // first block along a ray through the voxel volume: rgb = roughly lit colour, a = 1 on a hit
        float4 TraceVoxels(float3 p, float3 d, int maxSteps)
        {
            float3 g = p - _VoxelOrigin;
            int3 c = (int3)floor(g);
            int3 st = int3(d.x >= 0 ? 1 : -1, d.y >= 0 ? 1 : -1, d.z >= 0 ? 1 : -1);
            float3 tDelta = abs(1.0 / max(abs(d), 1e-5));
            float3 tMax = float3(
                (st.x > 0 ? (c.x + 1 - g.x) : (g.x - c.x)) * tDelta.x,
                (st.y > 0 ? (c.y + 1 - g.y) : (g.y - c.y)) * tDelta.y,
                (st.z > 0 ? (c.z + 1 - g.z) : (g.z - c.z)) * tDelta.z);
            [loop] for (int i = 0; i < maxSteps; i++)
            {
                float t; float3 n;
                if (tMax.x < tMax.y && tMax.x < tMax.z) { t = tMax.x; c.x += st.x; tMax.x += tDelta.x; n = float3(-st.x, 0, 0); }
                else if (tMax.y < tMax.z)               { t = tMax.y; c.y += st.y; tMax.y += tDelta.y; n = float3(0, -st.y, 0); }
                else                                    { t = tMax.z; c.z += st.z; tMax.z += tDelta.z; n = float3(0, 0, -st.z); }
                float o = Occ(c);
                if (o < 0) break;
                if (o > 0.44)
                {
                    float3 albedo = VoxelColorAt(c).rgb;
                    float ndl = saturate(dot(n, _LightDir));
                    float sky = n.y > 0.5 ? 1.0 : (n.y < -0.5 ? 0.45 : 0.75);
                    float3 lit = albedo * _BS_SunColor.rgb * (0.7 * sky + 0.45 * ndl);
                    float fog = 1.0 - exp(-pow(_BS_FogColor.a * t, 2.0));
                    return float4(lerp(lit, _BS_FogColor.rgb, fog), 1);
                }
            }
            return 0;
        }

        // ray march over the screen against the scene depth: xy = hit uv, z = confidence (0 = miss)
        float3 TraceScreen(float3 P, float3 R)
        {
            float3 Q = P, prevQ = P;
            float stepLen = 0.12 + 0.004 * dot(P - _CamPos, _CamFwd);
            [loop] for (int k = 0; k < 40; k++)
            {
                prevQ = Q;
                Q += R * stepLen;
                stepLen *= 1.12;
                float4 c = mul(_BS_ViewProj, float4(Q, 1));
                if (c.w < 0.05) break;
                float2 q = c.xy / c.w * 0.5 + 0.5;
                if (any(q < 0) || any(q > 1)) break;
                float qe = dot(Q - _CamPos, _CamFwd);
                float diff = qe - LinearEyeDepth(RawDepth(q));
                if (diff <= 0) continue;
                if (diff > stepLen * 1.5 + 0.25 + 0.02 * qe) continue;     // went behind something: keep looking
                float3 a = prevQ, b = Q;
                [unroll] for (int r = 0; r < 5; r++)
                {
                    float3 m = (a + b) * 0.5;
                    float4 cm = mul(_BS_ViewProj, float4(m, 1));
                    float2 qm = cm.xy / cm.w * 0.5 + 0.5;
                    if (dot(m - _CamPos, _CamFwd) > LinearEyeDepth(RawDepth(qm))) b = m; else a = m;
                }
                float4 cb = mul(_BS_ViewProj, float4(b, 1));
                float2 qb = cb.xy / cb.w * 0.5 + 0.5;
                float2 e = min(qb, 1.0 - qb);
                return float3(qb, saturate(min(e.x, e.y) * 12.0));
            }
            return 0;
        }

        float4 FragReflect(VaryingsDefault i) : SV_Target
        {
            float2 uv = i.texcoord;
            float4 col = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv);
            float strength = _BS_Refl.x, wet = _BS_Refl.y, t = _BS_Refl.z;
            if (strength < 0.001) return col;
            Surf s = ReadSurf(uv);
            bool water = s.code == 10 && _BS_Refl.w < 0.5;               // water surface seen from above
            bool face = s.code >= 1 && s.code <= 6;
            if (!water && !(face && wet > 0.005)) return col;

            float eye = LinearEyeDepth(RawDepth(uv));
            float3 P = WorldPos(uv, eye);
            float3 V = normalize(P - _CamPos);
            float3 N = water ? float3(0, 1, 0) : FaceNormal(s.code);
            float2 xzw = P.xz - floor(P.xz / 1024.0) * 1024.0;
            float distFade = saturate(1.0 - eye / 90.0);
            float rainHere = wet * smoothstep(0.55, 0.9, s.sky);           // open sky above: the rain reaches it

            float F0 = 0.02, amount = 0, lod = 0, darken = 1;
            bool mirror = false;
            if (water)
            {
                float3 g0 = P - _VoxelOrigin - float3(0, 0.5, 0);
                bool inside = all(g0 >= 0) && all(g0 < _VoxelSize);
                int wcls = SurfaceClass(VoxelColorAt((int3)floor(g0)));
                if (inside && wcls != 5) return col;                        // lava, acid, mud: no mirror
                float2 g = (Waves(P.xz, t) * 0.045 + Ripples(xzw, t) * 0.12 * saturate(wet * 2.0)) * distFade;
                N = normalize(float3(-g.x, 1, -g.y));
                amount = strength;
                mirror = true;
            }
            else
            {
                int3 cell = (int3)floor(P - _VoxelOrigin - N * 0.5);
                int cls = SurfaceClass(VoxelColorAt(cell));
                if (rainHere < 0.005 || cls < 1 || cls > 4) return col;
                if (cls == 1)      { darken = 0.8;  amount = 0.18; lod = 5; F0 = 0.02; }    // grass, dirt, sand: damp
                else if (cls == 2) { darken = 0.72; amount = 0.4;  lod = 4; F0 = 0.03; }    // wood
                else               { darken = 0.7;  amount = 0.6;  lod = 3; F0 = 0.04; }    // stone, brick, metal, ice
                if (N.y < 0.5) { amount *= 0.35; lod += 1; }                // walls: a damp sheen only
                else if (cls >= 3)
                {
                    // puddles on stone, cobble, brick... grow while it rains
                    float n = VNoise(xzw * 0.22) * 0.65 + VNoise(xzw * 0.61 + 13.7) * 0.35;
                    float th = lerp(0.92, 0.5, rainHere);
                    float puddle = smoothstep(th, th + 0.05, n);
                    if (puddle > 0.01)
                    {
                        float2 g = Ripples(xzw, t) * 0.12 * distFade;
                        N = normalize(lerp(N, normalize(float3(-g.x, 1, -g.y)), puddle));
                        amount = lerp(amount, 1.0, puddle);
                        lod = lerp(lod, 0.0, puddle);
                        F0 = lerp(F0, 0.03, puddle);
                        darken = lerp(darken, 0.6, puddle);
                        mirror = puddle > 0.5;
                    }
                }
                darken = lerp(1.0, darken, rainHere);
                amount *= rainHere * strength;
            }

            float3 R = reflect(V, N);
            if (R.y < 0.02) R = normalize(float3(R.x, 0.02, R.z));          // waves never reflect below the surface
            float F = F0 + (1.0 - F0) * pow(1.0 - saturate(dot(-V, N)), 5.0);

            float3 refl = SkyColor(R, lod);
            if (mirror)
            {
                float3 hit = TraceScreen(P + float3(0, 0.03, 0), R);
                if (hit.z < 0.999)
                {
                    float4 vh = TraceVoxels(P + float3(0, 0.03, 0), R, 72);
                    if (vh.a > 0.5) refl = vh.rgb;
                }
                if (hit.z > 0.001) refl = lerp(refl, SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, hit.xy, 0).rgb, hit.z);
            }

            // sun glitter on water and puddles, only where the sun really shines
            float3 GL = _BS_Glint.xyz;
            float gStrength = abs(_BS_Glint.w);
            float sunVis = _BS_Glint.w > 0 ? SAMPLE_TEXTURE2D(_VoxelLightTex, sampler_VoxelLightTex, uv).r : 1.0;
            float3 glint = mirror ? pow(saturate(dot(R, GL)), 900.0) * 6.0 * _BS_GlintColor.rgb
                                  : pow(saturate(dot(R, GL)), 120.0) * 0.3 * _BS_GlintColor.rgb;
            glint *= gStrength * sunVis * saturate(GL.y * 4.0) * CloudShadow(P);

            col.rgb *= darken;
            col.rgb = lerp(col.rgb, refl, saturate(F * amount)) + glint * amount;
            return col;
        }
    ENDHLSL

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragCompute
            #pragma target 4.5
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragBlur
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragComposite
            #pragma multi_compile_local __ BS_DEBUG_VIEW
            #pragma multi_compile_local __ BS_COMP_CAUSTICS
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragReflect
            #pragma target 4.5
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragVolumetric
            #pragma target 4.5
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragShaftBlur
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragLightResolve
            #pragma target 4.5
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragShaftResolve
        ENDHLSL }
        Pass { Blend DstColor Zero
            HLSLPROGRAM
            #pragma vertex VertUnder
            #pragma fragment FragUnderMul
            #pragma target 4.5
        ENDHLSL }
        Pass { Blend One One
            HLSLPROGRAM
            #pragma vertex VertUnder
            #pragma fragment FragUnderAdd
            #pragma target 4.5
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex VertUnder
            #pragma fragment FragLightVis
            #pragma target 4.5
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex VertDefault
            #pragma fragment FragPointLights
            #pragma target 4.5
        ENDHLSL }
    }
}
