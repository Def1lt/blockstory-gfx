using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Under the water, before the water is drawn (CameraEvent.BeforeForwardAlpha): the opaque picture is ready, the
    // game's water is not drawn yet. Bottoms and walls under a water surface get the sun's caustics there (shadowed by
    // the blocks above and the clouds), so the light pattern lies on the blocks and the water goes over it - it used
    // to be added to the water surface afterwards and looked like a texture on the water.
    // EXPERIMENTAL "living liquids" (On): deep water dims and turns blue-green with its thickness (pass 9 adds the
    // light scattered in it); in the lighting composite lava flows with a cracking crust and glows, acid and mud swirl
    // and bubble, water foams along the shore and runs down its falls (VoxelLighting.shader LiquidLooks).
    // Both passes only multiply / add onto the camera target (no copy of it), so MSAA edges stay intact and the camera
    // never switches render targets (that broke depth / MSAA on D3D12).
    internal static class Liquids
    {
        internal static bool On;                       // living liquids (EXPERIMENTAL)
        internal static bool Attached => _cb != null;
        internal static string Why = "";
        private const int PassMul = 8, PassAdd = 9;    // Hidden/BlockStory/VoxelLighting

        private static Camera _cam;
        private static CommandBuffer _cb;
        private static Material _mat;
        private static Texture _depthRef;
        private static bool _builtOn, _hooked, _logged;
        private static readonly Vector3[] Corners = new Vector3[4];

        internal static void Update(Camera main)
        {
            bool adv = Gfx.Advanced;
            Shader.SetGlobalVector("_BS_Liquids", new Vector4(adv && On ? 1f : 0f, Time.time % 600f, 0f, 0f));
            bool want = adv && main != null && (Sky.CausticsOn || On) && SceneDepth.Active && SceneDepth.HasGBuffer
                        && SceneDepth.OpaqueDepthTex != null && PostFx.VoxelShader != null && PostFx.VoxelShader.isSupported
                        && VoxelVolume.Ready && (VoxelVolume.HasWater || Atmos.Current.underwater);
            if (!want)
            {
                Why = !adv ? "advanced graphics off" : !(Sky.CausticsOn || On) ? "caustics off" : !SceneDepth.Active ? "no scene depth"
                    : !SceneDepth.HasGBuffer || SceneDepth.OpaqueDepthTex == null ? "no G-buffer" : !VoxelVolume.Ready ? "voxels not ready"
                    : !(VoxelVolume.HasWater || Atmos.Current.underwater) ? "no water around" : "shader missing";
                Detach();
                return;
            }
            Why = "";
            try
            {
                if (!_hooked) { Camera.onPreCull += OnPreCull; _hooked = true; }
                if (_mat == null) _mat = new Material(PostFx.VoxelShader) { hideFlags = HideFlags.HideAndDontSave };
                if (_cam != main || _cb == null || _depthRef != SceneDepth.DepthTex || _builtOn != On)
                {
                    Detach();
                    _cb = new CommandBuffer { name = "BlockStory Under Water" };
                    _cb.SetGlobalTexture("_BS_UDepth", SceneDepth.DepthTex);
                    _cb.SetGlobalTexture("_BS_ODepth", SceneDepth.OpaqueDepthTex);
                    _cb.BeginSample("BS UnderWater");
                    _cb.DrawProcedural(Matrix4x4.identity, _mat, PassMul, MeshTopology.Triangles, 3);
                    if (On) _cb.DrawProcedural(Matrix4x4.identity, _mat, PassAdd, MeshTopology.Triangles, 3);
                    _cb.EndSample("BS UnderWater");
                    main.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, _cb);
                    _cam = main;
                    _depthRef = SceneDepth.DepthTex;
                    _builtOn = On;
                    if (!_logged) { _logged = true; Plugin.Log.LogInfo("Under water: caustics on the blocks under the water surface" + (On ? " + living liquids" : "")); }
                }
                Shader.SetGlobalFloat("_BS_UnderOn", 1f);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Under water: " + e.Message + " - turned off");
                On = false;
                Detach();
            }
        }

        internal static void Detach()
        {
            if (_cam != null && _cb != null) _cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, _cb);
            _cb = null;
            _cam = null;
            Shader.SetGlobalFloat("_BS_UnderOn", 0f);
        }

        // the view rays (forward component 1) and the camera of exactly the frame being rendered
        private static void OnPreCull(Camera cam)
        {
            if (cam != _cam || _cb == null) return;
            RenderScale.PrepareCamera(cam, "underwater");
            Frustum.Corners(cam, 1f, Corners);
            var t = cam.transform;
            Shader.SetGlobalVector("_BS_WRayBL", t.TransformVector(Corners[0]));
            Shader.SetGlobalVector("_BS_WRayTL", t.TransformVector(Corners[1]));
            Shader.SetGlobalVector("_BS_WRayTR", t.TransformVector(Corners[2]));
            Shader.SetGlobalVector("_BS_WRayBR", t.TransformVector(Corners[3]));
            Shader.SetGlobalVector("_BS_WCam", t.position);
        }
    }
}
