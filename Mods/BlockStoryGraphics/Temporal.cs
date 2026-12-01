using UnityEngine;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Render method ("RENDER METHOD" category). Traditional computes every effect from scratch each frame.
    // The temporal methods keep the results of the previous frame in video memory (history textures), find them again
    // through the camera motion (reprojection) and reuse them:
    //   Quality      - same work per frame, but sun shadows, light shafts and clouds add up over frames: smoother,
    //                  less noise, more stable soft shadows (a strong GPU)
    //   Balanced     - the light is computed at half resolution, jittered so that it builds up to full resolution;
    //                  shafts use 7 steps; clouds march half of their pixels per frame (a mid GPU)
    //   Performance  - as Balanced with a smaller blur, shafts with 5 steps, clouds a quarter of their pixels per frame
    internal static class Temporal
    {
        internal static int Method;                      // 0 Traditional, 1 Quality, 2 Balanced, 3 Performance
        internal static int SmoothPct = 70;
        internal static bool Lighting = true, Clouds = true, Shafts = true;

        internal static readonly string[] Names = { "Traditional", "Temporal Quality", "Temporal Balanced", "Temporal Performance" };

        internal static int Mode => Gfx.Advanced ? Mathf.Clamp(Method, 0, 3) : 0;
        internal static float Weight => Mathf.Lerp(0.55f, 0.94f, SmoothPct / 100f);
        // a new noise pattern every frame (golden ratio sequence), 0 for Traditional so its look stays as it was
        internal static float Noise => Mode > 0 ? Mathf.Repeat((Time.frameCount & 1023) * 0.618034f, 1f) : 0f;
        internal static int ShaftSteps => Mode > 0 && Shafts ? (Mode == 3 ? 5 : Mode == 2 ? 7 : 10) : 10;
        internal static int CloudPattern => Mode > 0 && Clouds ? (Mode == 3 ? 4 : Mode == 2 ? 2 : 1) : 1;

        // half-resolution light: one of the four full-resolution pixels under a half-resolution texel per frame
        private static readonly Vector2[] Jit4 = { new Vector2(-0.5f, -0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, -0.5f), new Vector2(-0.5f, 0.5f) };
        internal static Vector2 HalfResJitter(int w, int h)
        {
            var j = Jit4[Time.frameCount & 3];
            return new Vector2(j.x / Mathf.Max(1, w), j.y / Mathf.Max(1, h));
        }

        private static readonly int[] Phase4 = { 0, 3, 1, 2 };
        internal static int CloudPhase(int pattern) => pattern == 4 ? Phase4[Time.frameCount & 3] : Time.frameCount & 1;

        // a history texture of the wanted size and format; true when it had to be (re)made (= its content is invalid)
        internal static bool Ensure(ref RenderTexture rt, int w, int h, RenderTextureFormat f, string name)
        {
            if (rt != null && rt.IsCreated() && rt.width == w && rt.height == h && rt.format == f) return false;
            Free(ref rt);
            rt = new RenderTexture(w, h, 0, f, RenderTextureReadWrite.Linear)
            { name = name, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            rt.Create();
            return true;
        }

        internal static void Free(ref RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Object.Destroy(rt);
            rt = null;
        }
    }
}
