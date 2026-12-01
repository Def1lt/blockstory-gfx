// Cloud functions shared by Hidden/BlockStory/Clouds (the volumetric sky), Hidden/BlockStory/VoxelLighting
// (cloud shadows on the ground, clouds in reflections).
// The clouds live in a slab of the world between _BS_Cloud0.z and _BS_Cloud0.z + _BS_Cloud2.x (absolute heights).
// Their large shapes come from a coverage map (_BS_CloudMap, 256x256, rendered every frame around the camera from
// fbm noise drifting with the game's wind); a height profile and 3D noise make them puffy.
#ifndef BS_CLOUDS_INCLUDED
#define BS_CLOUDS_INCLUDED

float4 _BS_Cloud0;     // x = coverage 0..1, y = density, z = base height (world y), w = 1 when on
float4 _BS_Cloud1;     // xy = wind drift (metres), z = time, w = drama 0..2
float4 _BS_Cloud2;     // x = slab thickness (metres), y = march steps, z = light step (metres), w = shadow strength
float4 _BS_CloudMapP;  // xy = map centre (world xz), z = map size (metres), w = 1 / size
float4 _BS_CloudSun;   // xyz = direction towards the light (sun or moon), w = its strength
float4 _BS_CloudLit;   // rgb = sunlight on clouds
float4 _BS_CloudDark;  // rgb = light in the shaded undersides
float4 _BS_CloudAmb;   // rgb = sky light on the tops, a = lightning flash
float4 _BS_CloudHaze;  // rgb = horizon haze
float3 _BS_CloudCam;   // camera position
Texture2D<float> _BS_CloudMap;
SamplerState sampler_BS_CloudMap;

float CHash(float2 p)
{
    p = frac(p * float2(233.34, 851.73));
    p += dot(p, p + 23.45);
    return frac(p.x * p.y);
}

float CNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = CHash(i), b = CHash(i + float2(1, 0)), c = CHash(i + float2(0, 1)), d = CHash(i + 1.0);
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

float CFbm(float2 p, int oct)
{
    float s = 0, a = 0.5;
    [loop] for (int i = 0; i < oct; i++)
    {
        s += a * CNoise(p);
        p = float2(p.x * 1.6 - p.y * 1.2, p.x * 1.2 + p.y * 1.6) + 17.3;
        a *= 0.5;
    }
    return s;
}

float CHash3(float3 p)
{
    p = frac(p * 0.3183099 + 0.1);
    p *= 17.0;
    return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float CNoise3(float3 x)
{
    float3 i = floor(x), f = frac(x);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(lerp(CHash3(i), CHash3(i + float3(1, 0, 0)), f.x),
                     lerp(CHash3(i + float3(0, 1, 0)), CHash3(i + float3(1, 1, 0)), f.x), f.y),
                lerp(lerp(CHash3(i + float3(0, 0, 1)), CHash3(i + float3(1, 0, 1)), f.x),
                     lerp(CHash3(i + float3(0, 1, 1)), CHash3(i + float3(1, 1, 1)), f.x), f.y), f.z);
}

// coverage straight from the noise (used to draw the map)
float CoverageNoise(float2 xz)
{
    float2 p = (xz + _BS_Cloud1.xy) * 0.0022;
    float n = CFbm(p, 5);
    float edge = 1.0 - _BS_Cloud0.x;
    float c = saturate((n - edge * 0.82) / (0.08 + 0.22 * edge));
    return c * c * (3.0 - 2.0 * c);
}

// coverage from the map (0 outside it)
float Coverage(float2 xz)
{
    float2 uv = (xz - _BS_CloudMapP.xy) * _BS_CloudMapP.w + 0.5;
    if (any(uv < 0.002) || any(uv > 0.998)) return 0;
    return _BS_CloudMap.SampleLevel(sampler_BS_CloudMap, uv, 0);
}

// density at a world point: coverage x height profile (flat bases, rounded tops; thick clouds tower higher),
// eroded by 3D noise for the puffy look (detail = false for the cheap light rays)
float CloudDensity(float3 w, bool detail)
{
    float h = (w.y - _BS_Cloud0.z) / _BS_Cloud2.x;
    if (h <= 0.0 || h >= 1.0) return 0;
    float c = Coverage(w.xz);
    if (c <= 0.002) return 0;
    float top = 0.3 + 0.7 * c;
    float prof = saturate(h / 0.07) * saturate((top - h) / (0.45 * top));
    float d = c * prof;
    if (detail && d > 0.001)
    {
        float3 q = (w + float3(_BS_Cloud1.x, 0, _BS_Cloud1.y)) * 0.021 + float3(0, _BS_Cloud1.z * 0.015, 0);
        float n = CNoise3(q) * 0.62 + CNoise3(q * 2.4 + 5.1) * 0.38;
        d = saturate(d * 1.15 - (1.0 - d) * n * 0.75 - n * 0.12);
    }
    return d;
}

float CloudPhase(float cosA)
{
    cosA = saturate(cosA);
    return 0.6 + 0.9 * pow(cosA, 8.0) + 0.6 * pow(cosA, 48.0);       // bright silver lining towards the sun
}

// cheap clouds for reflections: the coverage where the ray crosses the middle of the slab
float4 CloudSample2D(float3 d)
{
    if (_BS_Cloud0.w < 0.5 || d.y < 0.01) return 0;
    float mid = _BS_Cloud0.z + _BS_Cloud2.x * 0.35 - _BS_CloudCam.y;
    if (mid <= 0) return 0;
    float t = mid / d.y;
    float2 xz = _BS_CloudCam.xz + d.xz * t;
    float c = Coverage(xz);
    float lightC = Coverage(xz + _BS_CloudSun.xz / max(_BS_CloudSun.y, 0.15) * 60.0);
    float3 col = lerp(_BS_CloudDark.rgb, _BS_CloudAmb.rgb, 0.5) + _BS_CloudLit.rgb * _BS_CloudSun.w * (1.0 - 0.6 * lightC) * CloudPhase(dot(d, _BS_CloudSun.xyz)) * 0.45;
    float alpha = saturate(c * 1.3) * saturate((d.y - 0.01) / 0.1);
    float haze = 1.0 - exp(-t * 0.00025);
    return float4(lerp(col, _BS_CloudHaze.rgb, haze), alpha);
}

// how much the clouds above shade a point on the ground (1 = full sun)
float CloudShadow(float3 P)
{
    float3 L = _BS_CloudSun.xyz;
    if (_BS_Cloud0.w < 0.5 || L.y < 0.05) return 1;
    float h = _BS_Cloud0.z + _BS_Cloud2.x * 0.3 - P.y;
    if (h <= 0) return 1;
    float c = Coverage(P.xz + L.xz / L.y * h);
    return 1.0 - _BS_Cloud2.w * saturate(c * 1.4);
}
#endif

// ---------------------------------------------------------------- the moon (replaces the one painted in the game's night sky)
#ifndef BS_MOON_INCLUDED
#define BS_MOON_INCLUDED
float4 _BS_Moon;       // xyz = direction to the moon, w = angular radius (radians)
float4 _BS_MoonSun;    // xyz = direction to the sun (lights the moon: phases), w = night 0..1
float4 _BS_MoonCol;    // rgb = moonlight colour x brightness, a = 1 when the shader moon is on

// rgb = light of the disc and its glow, a = how much the disc hides the stars behind it
float4 MoonSample(float3 d)
{
    if (_BS_MoonCol.a < 0.5) return 0;
    float3 M = _BS_Moon.xyz;
    float r = _BS_Moon.w;
    float cosA = dot(d, M);
    if (cosA < 0.94) return 0;
    float ang = atan2(length(cross(d, M)), cosA);
    float3 rt = normalize(cross(abs(M.y) < 0.98 ? float3(0, 1, 0) : float3(1, 0, 0), M));
    float3 up = cross(M, rt);
    float2 q = float2(dot(d, rt), dot(d, up)) / r;          // 1 at the rim
    float rr = dot(q, q);
    float horizon = saturate(M.y * 8.0 + 0.2);
    float3 tint = lerp(float3(1.0, 0.6, 0.36), float3(1.0, 1.0, 1.0), saturate(M.y * 4.0));   // low moon: warm, dim
    float illum = 0.5 - 0.5 * dot(M, _BS_MoonSun.xyz);    // lit fraction: 0 new moon .. 1 full moon
    float3 glow = _BS_MoonCol.rgb * tint * illum * 0.16 * exp(-max(ang - r, 0.0) / (r * 1.6));
    if (rr >= 1.0) return float4(glow * horizon, 0);

    float z = sqrt(1.0 - rr);
    float3 n = rt * q.x + up * q.y - M * z;                 // the side of the sphere facing us
    float lit = smoothstep(-0.04, 0.22, dot(n, _BS_MoonSun.xyz));
    // surface: dark seas, bright highlands, craters
    float maria = smoothstep(0.44, 0.6, CFbm(q * 1.5 + 7.3, 4));
    float alb = lerp(0.95, 0.52, maria) * (0.82 + 0.36 * CFbm(q * 7.0 + 1.7, 3));
    float2 cg = q * 3.5 + 11.0;
    float2 ci = floor(cg);
    float ch = CHash(ci);
    float2 cf = frac(cg) - 0.5 - (float2(CHash(ci + 3.7), CHash(ci + 8.1)) - 0.5) * 0.4;
    float cr = 0.1 + 0.16 * CHash(ci + 5.3);
    float cd = length(cf);
    if (ch < 0.55)
    {
        alb *= 1.0 - 0.22 * (1.0 - smoothstep(cr * 0.6, cr, cd));                    // crater floor
        alb += 0.12 * smoothstep(cr * 1.35, cr, cd) * smoothstep(cr * 0.75, cr, cd);  // bright rim
    }
    float limb = 0.72 + 0.28 * z;
    float edge = 1.0 - smoothstep(0.93, 1.0, sqrt(rr));
    float3 col = _BS_MoonCol.rgb * tint * alb * limb * lit + float3(0.018, 0.022, 0.032) * alb * _BS_MoonSun.w;   // earthshine
    return float4((col * edge + glow) * horizon, edge * _BS_MoonSun.w * horizon);
}

float4 _BS_Aurora;     // x = strength, y = time
float4 _BS_Meteor;     // xyz = start direction, w = progress 0..1 (< 0 none)
float4 _BS_Meteor2;    // xyz = end direction, w = brightness

// curtains of light high in the north-ish sky of cold lands
float3 Aurora(float3 d)
{
    if (_BS_Aurora.x < 0.01 || d.y < 0.02) return 0;
    float2 p = d.xz / (d.y + 0.35) * 2.0;
    float t = _BS_Aurora.y;
    float3 sum = 0;
    [unroll] for (int k = 0; k < 3; k++)
    {
        float band = p.x * 0.9 + sin(p.y * 0.7 + t * 0.04 + k * 2.1) * 0.9 + CNoise(p * 0.6 + float2(t * 0.015, k * 3.7)) * 1.4;
        float f = frac(band * 0.3 + k * 0.33) - 0.5;
        float curtain = exp(-f * f * 55.0);
        float rays = 0.55 + 0.45 * CNoise(float2(band * 18.0 + k * 5.0, t * 0.25));
        float3 c = lerp(float3(0.1, 1.0, 0.45), float3(0.55, 0.2, 0.95), saturate(d.y * 2.4 - 0.35));
        sum += c * curtain * rays;
    }
    return sum * _BS_Aurora.x * saturate((d.y - 0.02) * 6.0) * 0.32;
}

float3 Meteor(float3 d)
{
    float prog = _BS_Meteor.w;
    if (prog < 0.0) return 0;
    float3 S = _BS_Meteor.xyz, E = _BS_Meteor2.xyz;
    float3 head = normalize(lerp(S, E, prog));
    float3 tail = normalize(lerp(S, E, max(prog - 0.16, 0.0)));
    float3 seg = head - tail;
    float u = saturate(dot(d - tail, seg) / max(dot(seg, seg), 1e-6));
    float dist = length(d - (tail + seg * u));
    float fade = sin(prog * 3.14159);
    return float3(0.85, 0.92, 1.0) * exp(-dist * dist / 1.6e-6) * u * u * fade * _BS_Meteor2.w;
}

// ---------------------------------------------------------------- the night sky (procedural, any resolution)
// Stars in three magnitude layers on a cube-face grid (one star at most per cell, kept inside its cell, so one lookup
// per layer), the Milky Way as a noisy band around a great circle with a dark dust lane and a brighter core, faint
// nebulae; all in "star space", which turns with the sun. Stars twinkle near the horizon, the moon washes out the faint ones.
float4 _BS_NightSky;     // x = strength 0..1, y = density, z = time, w = angular size of a pixel (radians)
float4 _BS_NightSky2;    // x = how dark the night is (0 dusk .. 1 deep night): faint stars and the Milky Way come last
float4x4 _BS_StarRot;    // world direction -> star space

float SHash1(float3 p) { p = frac(p * 0.3183099 + 0.1); p *= 17.0; return frac(p.x * p.y * p.z * (p.x + p.y + p.z)); }
float3 SHash3(float3 p)
{
    p = float3(dot(p, float3(127.1, 311.7, 74.7)), dot(p, float3(269.5, 183.3, 246.1)), dot(p, float3(113.5, 271.9, 124.6)));
    return frac(sin(p) * 43758.5453123);
}
float SNoise(float3 x)
{
    float3 i = floor(x), f = frac(x);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(lerp(SHash1(i), SHash1(i + float3(1, 0, 0)), f.x), lerp(SHash1(i + float3(0, 1, 0)), SHash1(i + float3(1, 1, 0)), f.x), f.y),
                lerp(lerp(SHash1(i + float3(0, 0, 1)), SHash1(i + float3(1, 0, 1)), f.x), lerp(SHash1(i + float3(0, 1, 1)), SHash1(i + float3(1, 1, 1)), f.x), f.y), f.z);
}
float SFbm(float3 p)
{
    float s = 0, a = 0.5;
    [unroll] for (int i = 0; i < 5; i++) { s += a * SNoise(p); p = p * 2.03 + 7.1; a *= 0.5; }
    return s;
}

// one layer of stars; cells per cube face, probability of a star, base brightness
float3 StarLayer(float3 d, float cells, float prob, float bright, float pix, float seed)
{
    float3 a = abs(d);
    float m = max(a.x, max(a.y, a.z));
    float3 q = d / m;                                   // on the cube
    float2 uv; float faceId;
    if (a.x >= a.y && a.x >= a.z) { uv = q.yz; faceId = q.x > 0 ? 0 : 1; }
    else if (a.y >= a.z) { uv = q.xz; faceId = q.y > 0 ? 2 : 3; }
    else { uv = q.xy; faceId = q.z > 0 ? 4 : 5; }
    float2 g = (uv * 0.5 + 0.5) * cells;
    float2 cell = floor(g);
    float3 r = SHash3(float3(cell, faceId * 37.0 + seed));
    if (r.z > prob) return 0;
    float2 sp = cell + 0.25 + 0.5 * r.xy;               // the star stays inside its cell
    float2 dd = (g - sp) / cells * 2.0;                 // distance on the face (~ radians near the face centre)
    float dist = length(dd) * m;
    float mag = pow(frac(r.z * 7.31 + r.x * 3.7), 6.0); // few bright, many faint
    float size = pix * 0.75;
    float core = exp(-dist * dist / (size * size));
    float3 col = lerp(float3(0.62, 0.74, 1.0), float3(1.0, 0.82, 0.62), frac(r.y * 13.7));   // blue-white .. orange
    col = lerp(col, float3(1, 1, 1), 0.45);
    float tw = 0.7 + 0.3 * sin(_BS_NightSky.z * (2.5 + 4.0 * r.x) + r.y * 40.0);
    return col * core * bright * (0.08 + mag) * tw;
}

float4 _BS_Planets[4];   // the planets: xyz = direction in star space, w = brightness (0 = hidden)

// The Milky Way: a thin disc seen edge-on - a narrow band around a tilted great circle, wider and brighter towards
// the galactic centre (with its round bulge); clumpy star clouds, a crisp dark rift of dust along the middle that
// wanders and breaks up, thin dark filaments, a faint wide glow around it. density: where the band's stars crowd.
float3 MilkyWay(float3 d, out float density)
{
    float3 G = normalize(float3(0.32, 0.86, 0.39));            // the band's pole
    float3 C = normalize(float3(0.75, -0.30, -0.59));          // towards the galactic centre
    float3 c0 = normalize(C - G * dot(C, G)), c1 = cross(G, c0);
    float b = dot(d, G);                                        // galactic latitude (sine)
    float l = atan2(dot(d, c1), dot(d, c0));                    // galactic longitude, 0 at the centre
    float nearC = exp(-l * l / 0.9);
    float n1 = SFbm(d * 5.0), n2 = SFbm(d * 17.0 + 4.0);
    float w = 0.055 + 0.05 * nearC + 0.012 * (SNoise(d * 6.0) - 0.5);
    float bb = b + (n1 - 0.5) * 0.03;                           // the edges wander
    float disc = exp(-bb * bb / (w * w));
    float bulge = exp(-(b * b + l * l * 0.35) / 0.03);
    float wings = exp(-b * b / 0.06) * 0.18;
    float clouds = saturate(0.35 + 1.3 * n2 * n1);
    float lane = b - 0.004 - 0.018 * sin(l * 2.3 + 0.7) - (n1 - 0.5) * 0.025;
    float rift = smoothstep(0.017 + 0.008 * nearC, 0.011, abs(lane)) * smoothstep(0.3, 0.55, SFbm(d * 7.0 + 9.0)) * smoothstep(2.6, 0.6, abs(l));
    float fil = SNoise(d * 26.0 + 2.0);
    float veins = smoothstep(0.06, 0.0, abs(fil - 0.5)) * smoothstep(0.45, 0.7, n2);
    float I = (disc * clouds * (0.35 + 0.65 * nearC) + bulge * 0.9) * (1.0 - 0.88 * rift) * (1.0 - 0.45 * veins)
            + wings * (0.4 + 0.6 * nearC);
    density = saturate(disc * clouds) * (1.0 - 0.7 * rift);
    float3 col = lerp(float3(0.62, 0.70, 0.95), float3(1.0, 0.86, 0.66), saturate(nearC * 1.2 + bulge));
    return col * I * 0.3;
}

// Venus, Jupiter, Saturn, Mars: steady (no twinkle), a small disc a little bigger and brighter than any star;
// Saturn with a tiny tilted ring
float3 Planets(float3 d, float pix)
{
    static const float3 PC[4] = { float3(1.0, 0.96, 0.86), float3(1.0, 0.92, 0.78), float3(1.0, 0.85, 0.58), float3(1.0, 0.5, 0.3) };
    float3 sum = 0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float I = _BS_Planets[k].w;
        float3 P = _BS_Planets[k].xyz;
        float cp = dot(d, P);
        if (I <= 0.001 || cp < 0.995) continue;
        float3 off = d - P * cp;                                 // tangent offset (radians)
        float r = length(off) / pix;                             // in pixels
        float3 c = PC[k] * I * (exp(-r * r / 1.1) + exp(-r / 2.2) * 0.12 + exp(-r * r / 40.0) * 0.04);
        if (k == 2)
        {
            float3 t1 = cross(P, float3(0, 1, 0));
            t1 = dot(t1, t1) > 1e-4 ? normalize(t1) : float3(1, 0, 0);
            float3 t2 = cross(P, t1);
            float u = dot(off, t1) / pix, v = dot(off, t2) / pix;
            float ru = u * 0.9 + v * 0.44, rv = -u * 0.44 + v * 0.9;
            float rr = sqrt(ru * ru + rv * rv * 9.0);
            c += PC[k] * I * 0.35 * exp(-(rr - 2.6) * (rr - 2.6) / 0.5);
        }
        sum += c;
    }
    return sum;
}

float3 NightSky(float3 dw)
{
    if (_BS_NightSky.x < 0.005 || dw.y < -0.05) return 0;
    float3 d = normalize(mul((float3x3)_BS_StarRot, dw));
    float pix = max(_BS_NightSky.w, 1e-4);
    // dusk: the bright stars first, then the fainter ones, the Milky Way last (dawn: the other way round)
    float nt = saturate(_BS_NightSky2.x);
    float kMid = smoothstep(0.2, 0.55, nt), kFaint = smoothstep(0.4, 0.8, nt), kBand = smoothstep(0.5, 0.95, nt);
    float band;
    float3 sky = MilkyWay(d, band);
    // faint nebulae
    float neb = smoothstep(0.62, 0.9, SFbm(d * 2.2 + 11.0)) * (0.4 + band);
    sky += lerp(float3(0.55, 0.18, 0.45), float3(0.15, 0.32, 0.6), SNoise(d * 3.0)) * neb * 0.018;
    sky *= kBand;
    // stars (crowding in the band, with a dusting of unresolved ones there)
    float dens = _BS_NightSky.y;
    float3 stars = StarLayer(d, 420.0, saturate((0.22 + 0.5 * band) * dens), 0.55, pix, 1.0) * kFaint
                 + StarLayer(d, 800.0, saturate(0.5 * band * dens), 0.3, pix, 4.0) * kBand
                 + StarLayer(d, 170.0, saturate(0.26 * dens), 1.1, pix, 2.0) * kMid
                 + StarLayer(d, 60.0, saturate(0.30 * dens), 2.4, pix, 3.0);
    // the moon washes out the faint ones; near the horizon they dim and twinkle
    float moonWash = 0;
    if (_BS_MoonCol.a > 0.5)
    {
        float illum = 0.5 - 0.5 * dot(_BS_Moon.xyz, _BS_MoonSun.xyz);
        moonWash = illum * saturate(_BS_Moon.y * 4.0);
    }
    float horizon = saturate((dw.y + 0.02) * 5.0);
    float3 col = (sky * (1.0 - 0.45 * moonWash) + stars * (1.0 - 0.55 * moonWash) * lerp(0.35, 1.0, horizon)) * _BS_NightSky.x;
    // the planets show up early in the dusk, like the brightest stars
    float pk = min(_BS_NightSky.x * 2.5, max(_BS_NightSky.x, 1.0));
    col += Planets(d, pix) * pk * lerp(0.5, 1.0, horizon);
    return col * horizon;
}
#endif
