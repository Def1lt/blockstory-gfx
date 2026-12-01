// Volumetric clouds for Block Story, drawn by the mod right after the sky (CameraEvent.BeforeForwardAlpha), so rain,
// water and particles are drawn in front of them.
// Pass 0: coverage map (256x256 around the camera)   Pass 1: ray march through the cloud slab (reduced resolution)
// Pass 2: composite over the sky pixels of the camera target (premultiplied alpha)
// Pass 3: temporal resolve (render methods other than Traditional): the previous frame's clouds, found again by view
//         direction (they are far away), fill the pixels not marched this frame (1 of 2 or 1 of 4 per frame) or are
//         blended with fresh ones (more samples over time). Alpha -1 = no sky there.
Shader "Hidden/BlockStory/Clouds"
{
    CGINCLUDE
        #include "UnityCG.cginc"
        #include "Clouds.hlsl"

        float4 _BS_CRayBL, _BS_CRayBR, _BS_CRayTL, _BS_CRayTR;   // world view rays at the frustum corners
        sampler2D _BS_CloudVol;
        float4 _BS_CloudVol_TexelSize;
        sampler2D _BS_SceneDepthTex;

        float IGN(float2 p) { return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715)))); }

        float4 fragMap(v2f_img i) : SV_Target
        {
            float2 xz = _BS_CloudMapP.xy + (i.uv - 0.5) * _BS_CloudMapP.z;
            return CoverageNoise(xz);
        }

        float4 _BS_CloudVolTexel;   // xy = texel of the cloud target
        float4 _BS_CloudT;          // x = pixels per refresh (1, 2, 4), y = frame phase, z = noise offset, w = history weight
        float4x4 _BS_CloudPrevVP;   // previous frame, rotation only
        sampler2D _BS_CloudHist;      // same size as the cloud target

        // is this pixel marched in this frame?
        bool CloudTurn(int2 px)
        {
            int n = (int)_BS_CloudT.x, ph = (int)_BS_CloudT.y;
            if (n <= 1) return true;
            if (n == 2) return ((px.x + px.y) & 1) == (ph & 1);
            return ((px.x & 1) + 2 * (px.y & 1)) == (ph & 3);
        }

        bool HasSky(float2 uv)
        {
            float2 h = _BS_CloudVolTexel.xy * 0.5;
            float a = tex2Dlod(_BS_SceneDepthTex, float4(uv + float2(-h.x, -h.y), 0, 0)).r;
            float b = tex2Dlod(_BS_SceneDepthTex, float4(uv + float2(h.x, -h.y), 0, 0)).r;
            float c = tex2Dlod(_BS_SceneDepthTex, float4(uv + float2(-h.x, h.y), 0, 0)).r;
            float d = tex2Dlod(_BS_SceneDepthTex, float4(uv + float2(h.x, h.y), 0, 0)).r;
            #if UNITY_REVERSED_Z
                float farD = min(min(a, b), min(c, d));
            #else
                float farD = max(max(a, b), max(c, d));
            #endif
            return Linear01Depth(farD) >= 0.99;
        }

        float4 fragVolume(v2f_img i) : SV_Target
        {
            if (!CloudTurn((int2)i.pos.xy)) return 0;
            // the low-res pixel covers some screen pixels: skip it when none of them shows the sky
            float2 h = _BS_CloudVolTexel.xy * 0.5;
            float d4 = max(max(tex2Dlod(_BS_SceneDepthTex, float4(i.uv + float2(-h.x, -h.y), 0, 0)).r,
                               tex2Dlod(_BS_SceneDepthTex, float4(i.uv + float2(h.x, -h.y), 0, 0)).r),
                           max(tex2Dlod(_BS_SceneDepthTex, float4(i.uv + float2(-h.x, h.y), 0, 0)).r,
                               tex2Dlod(_BS_SceneDepthTex, float4(i.uv + float2(h.x, h.y), 0, 0)).r));
            float dmin = min(min(tex2Dlod(_BS_SceneDepthTex, float4(i.uv + float2(-h.x, -h.y), 0, 0)).r,
                                 tex2Dlod(_BS_SceneDepthTex, float4(i.uv + float2(h.x, -h.y), 0, 0)).r),
                             min(tex2Dlod(_BS_SceneDepthTex, float4(i.uv + float2(-h.x, h.y), 0, 0)).r,
                                 tex2Dlod(_BS_SceneDepthTex, float4(i.uv + float2(h.x, h.y), 0, 0)).r));
            #if UNITY_REVERSED_Z
                float farD = dmin;      // reversed: the sky is 0
            #else
                float farD = d4;
            #endif
            if (Linear01Depth(farD) < 0.99) return 0;
            float3 rd = normalize(lerp(lerp(_BS_CRayBL.xyz, _BS_CRayBR.xyz, i.uv.x), lerp(_BS_CRayTL.xyz, _BS_CRayTR.xyz, i.uv.x), i.uv.y));
            float3 ro = _BS_CloudCam;
            float base = _BS_Cloud0.z, top = base + _BS_Cloud2.x;
            if (abs(rd.y) < 1e-4) return 0;
            float tA = (base - ro.y) / rd.y, tB = (top - ro.y) / rd.y;
            float tNear = max(0.0, min(tA, tB)), tFar = max(tA, tB);
            if (tFar <= 0.0 || tNear > 7000.0) return 0;
            tFar = min(tFar, tNear + 3000.0);

            int steps = (int)_BS_Cloud2.y;
            float dt = (tFar - tNear) / steps;
            float t = tNear + dt * frac(IGN(i.pos.xy) + _BS_CloudT.z);
            float3 L = _BS_CloudSun.xyz;
            float phase = CloudPhase(dot(rd, L));
            float lstep = _BS_Cloud2.z;
            float T = 1.0, tSum = 0.0, wSum = 0.0;
            float3 col = 0;
            [loop] for (int k = 0; k < 48; k++)
            {
                if (k >= steps) break;
                float3 p = ro + rd * t;
                float d = CloudDensity(p, true) * _BS_Cloud0.y;
                if (d > 0.003)
                {
                    // sunlight left after crossing the cloud towards the sun
                    float od = 0;
                    [unroll] for (int j = 1; j <= 4; j++) od += CloudDensity(p + L * (lstep * j), false);
                    od *= lstep * _BS_Cloud0.y;
                    float beer = exp(-od * 0.04);
                    float powder = 1.0 - exp(-d * dt * 0.1);
                    float hf = saturate((p.y - base) / _BS_Cloud2.x);
                    float3 amb = lerp(_BS_CloudDark.rgb, _BS_CloudAmb.rgb, saturate(hf * 1.4));
                    float3 S = _BS_CloudLit.rgb * _BS_CloudSun.w * beer * phase * lerp(0.55, 1.0, powder) + amb;
                    S += _BS_CloudAmb.a * float3(0.85, 0.9, 1.0) * 1.6;          // lightning inside
                    float Ts = exp(-d * 0.04 * dt);
                    col += T * S * (1.0 - Ts);
                    tSum += T * (1.0 - Ts) * t;
                    wSum += T * (1.0 - Ts);
                    T *= Ts;
                    if (T < 0.02) break;
                }
                t += dt;
            }
            float alpha = 1.0 - T;
            float tAvg = wSum > 0 ? tSum / wSum : tNear;
            col = lerp(col, _BS_CloudHaze.rgb * alpha, 1.0 - exp(-tAvg * 0.00022));     // distance haze
            float fade = saturate((rd.y - 0.004) / 0.05);
            return float4(col, alpha) * fade;
        }

        float4 fragResolve(v2f_img i) : SV_Target
        {
            float2 uv = i.uv;
            if (!HasSky(uv)) return float4(0, 0, 0, -1);
            int2 px = (int2)i.pos.xy;
            float4 cur = tex2Dlod(_BS_CloudVol, float4(uv, 0, 0));
            bool turn = CloudTurn(px);
            // the previous frame in the same view direction; texels without sky are left out
            float4 hist = 0;
            bool hv = false;
            if (_BS_CloudT.w > 0.001)
            {
                float3 rd = normalize(lerp(lerp(_BS_CRayBL.xyz, _BS_CRayBR.xyz, uv.x), lerp(_BS_CRayTL.xyz, _BS_CRayTR.xyz, uv.x), uv.y));
                float4 pc = mul(_BS_CloudPrevVP, float4(rd, 1));
                float2 puv = pc.xy / max(pc.w, 1e-4) * 0.5 + 0.5;
                if (pc.w > 1e-3 && all(puv > 0.0) && all(puv < 1.0))
                {
                    float2 ts = _BS_CloudVolTexel.xy;
                    float2 pos = puv / ts - 0.5, b = floor(pos), f = pos - b;
                    float4 s = 0;
                    float ws = 0;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        float2 o = float2(k & 1, k >> 1);
                        float4 t = tex2Dlod(_BS_CloudHist, float4((b + o + 0.5) * ts, 0, 0));
                        float wk = (o.x > 0.5 ? f.x : 1.0 - f.x) * (o.y > 0.5 ? f.y : 1.0 - f.y);
                        if (t.a >= 0.0) { s += t * wk; ws += wk; }
                    }
                    if (ws > 0.05) { hist = s / ws; hv = true; }
                }
            }
            if (turn)
            {
                if (!hv || _BS_CloudT.x > 1.5) return cur;
                return lerp(cur, hist, _BS_CloudT.w * (1.0 - saturate(_BS_CloudAmb.a * 4.0)));   // lightning: fresh
            }
            if (hv) return hist;
            // nothing to reuse (just turned towards it): the neighbours marched in this frame
            float4 s2 = 0;
            float n = 0;
            [unroll] for (int y = -1; y <= 1; y++)
            [unroll] for (int x = -1; x <= 1; x++)
            {
                if (!CloudTurn(px + int2(x, y))) continue;
                s2 += tex2Dlod(_BS_CloudVol, float4(uv + float2(x, y) * _BS_CloudVolTexel.xy, 0, 0));
                n += 1;
            }
            return n > 0 ? s2 / n : cur;
        }

        struct v2fc { float4 pos : SV_POSITION; float4 sp : TEXCOORD0; };
        v2fc vertComp(uint id : SV_VertexID)
        {
            v2fc o;
            float2 p = float2((id << 1) & 2, id & 2);
            o.pos = float4(p * 2.0 - 1.0, 0.0, 1.0);
            o.sp = ComputeScreenPos(o.pos);
            return o;
        }

        float4 fragComp(v2fc i) : SV_Target
        {
            float2 uv = i.sp.xy / i.sp.w;
            float raw = tex2D(_BS_SceneDepthTex, uv).r;
            if (Linear01Depth(raw) < 0.99) discard;                        // only over the sky
            float2 o = _BS_CloudVol_TexelSize.xy * 0.6;
            float4 cl = (max(tex2D(_BS_CloudVol, uv + float2(o.x, o.y)), 0) + max(tex2D(_BS_CloudVol, uv + float2(-o.x, o.y)), 0) +
                         max(tex2D(_BS_CloudVol, uv + float2(o.x, -o.y)), 0) + max(tex2D(_BS_CloudVol, uv + float2(-o.x, -o.y)), 0)) * 0.25;
            // the moon behind the clouds
            float3 rd = normalize(lerp(lerp(_BS_CRayBL.xyz, _BS_CRayBR.xyz, uv.x), lerp(_BS_CRayTL.xyz, _BS_CRayTR.xyz, uv.x), uv.y));
            float4 moon = MoonSample(rd);
            float3 extra = Aurora(rd) + Meteor(rd) + NightSky(rd);
            return float4(cl.rgb + (moon.rgb + extra) * (1.0 - cl.a), 1.0 - (1.0 - moon.a) * (1.0 - cl.a));
        }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragMap
            #pragma target 3.5
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragVolume
            #pragma target 3.5
            ENDCG }
        Pass { Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vertComp
            #pragma fragment fragComp
            #pragma target 3.5
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragResolve
            #pragma target 3.5
            ENDCG }
    }
}
