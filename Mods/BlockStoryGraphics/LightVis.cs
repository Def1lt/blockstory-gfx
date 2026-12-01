using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Light visibility cache (4.29): the shadows of the light blocks (torches, ores, lava, crystals) kept in video
    // memory instead of being worked out again for every pixel and every frame. The tour of 4.28.4 showed the point
    // lights as the most expensive effect where there are many (the cave 2.3 ms of 11, the ore wall the slowest place):
    // per pixel up to 16 lights x 20..45 reads of the voxels.
    // Each shown light gets an atlas row: a box of 24^3 cells around it with how much of its light reaches each cell
    // (shader pass 10, run here before the cameras render; only rows that are new or touched by a block edit / new
    // voxel data are made again). The lighting reads the 4 open cells in front of a face and only marches exactly
    // where they disagree (a shadow edge) - the same picture, mostly without the marching.
    internal static class LightVis
    {
        internal static bool Enabled = true;
        internal const int Box = 24, Rows = 16;
        private const int PassFill = 10;               // Hidden/BlockStory/VoxelLighting
        private static RenderTexture _rt;
        private static Material _mat;
        private static CommandBuffer _cb;
        private static readonly Vector3[] RowLight = new Vector3[Rows];
        private static readonly Vector3Int[] RowCorner = new Vector3Int[Rows];
        private static readonly bool[] RowValid = new bool[Rows], RowHas = new bool[Rows], RowCube = new bool[Rows], RowTaken = new bool[Rows];
        private static readonly int[] RowLastUsed = new int[Rows];
        private static readonly Vector4[] Boxes = new Vector4[Rows], Lights = new Vector4[Rows], PLBox = new Vector4[LightSources.Max];
        private static readonly int[] SlotRow = new int[LightSources.Max];
        private static int _uploadSeen = -1;
        private static bool _logged;
        internal static int Updates, RowsMade;            // for the status readout

        internal static void Update()
        {
            bool on = Enabled && Gfx.Advanced && LightSources.Enabled && VoxelVolume.Ready && PostFx.VoxelShader != null && PostFx.VoxelShader.isSupported;
            int count = on ? LightSources.Count : 0;
            if (!on || count == 0)
            {
                Shader.SetGlobalFloat("_BS_LVOn", 0f);
                return;
            }
            try
            {
                if (_rt == null || !_rt.IsCreated())
                {
                    if (_rt != null) Object.Destroy(_rt);
                    _rt = new RenderTexture(Box * Box, Box * Rows, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear)
                    { name = "BlockStory LightVis", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, useMipMap = false };
                    _rt.Create();
                    for (int r = 0; r < Rows; r++) { RowHas[r] = false; RowValid[r] = false; }
                }
                if (_mat == null) _mat = new Material(PostFx.VoxelShader) { hideFlags = HideFlags.HideAndDontSave };

                // new voxel data (moved, chunks loaded, edits read again): every box is made again (cheap: ~0.1 ms all 16)
                if (VoxelVolume.UploadCount != _uploadSeen) { _uploadSeen = VoxelVolume.UploadCount; for (int r = 0; r < Rows; r++) RowValid[r] = false; }

                for (int r = 0; r < Rows; r++) RowTaken[r] = false;
                int frame = Time.frameCount;
                for (int k = 0; k < LightSources.Max; k++)
                {
                    SlotRow[k] = -1;
                    if (k >= count) continue;
                    Vector4 p = LightSources.PosOf(k);
                    var pos = new Vector3(p.x, p.y, p.z);
                    bool cube = p.w < 0f;
                    int row = -1;
                    for (int r = 0; r < Rows; r++) if (RowHas[r] && !RowTaken[r] && RowLight[r] == pos && RowCube[r] == cube) { row = r; break; }
                    if (row < 0)
                    {
                        // the row unused for the longest time
                        int best = -1;
                        for (int r = 0; r < Rows; r++)
                        {
                            if (RowTaken[r]) continue;
                            if (!RowHas[r]) { best = r; break; }
                            if (best < 0 || RowLastUsed[r] < RowLastUsed[best]) best = r;
                        }
                        row = best;
                        if (row < 0) continue;
                        RowHas[row] = true; RowValid[row] = false; RowLight[row] = pos; RowCube[row] = cube;
                        RowCorner[row] = new Vector3Int(Mathf.FloorToInt(pos.x) - Box / 2, Mathf.FloorToInt(pos.y) - Box / 2, Mathf.FloorToInt(pos.z) - Box / 2);
                    }
                    RowTaken[row] = true;
                    RowLastUsed[row] = frame;
                    SlotRow[k] = row;
                }

                bool any = false;
                for (int r = 0; r < Rows; r++)
                {
                    bool make = RowHas[r] && RowTaken[r] && !RowValid[r];
                    var c = RowCorner[r];
                    Boxes[r] = new Vector4(c.x, c.y, c.z, make ? (RowCube[r] ? 2f : 1f) : 0f);
                    Lights[r] = new Vector4(RowLight[r].x, RowLight[r].y, RowLight[r].z, 0f);
                    any |= make;
                }
                if (any)
                {
                    if (_cb == null) _cb = new CommandBuffer { name = "BlockStory LightVis" };
                    _cb.Clear();
                    _cb.SetRenderTarget(_rt, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    _cb.SetGlobalVectorArray("_BS_LVBoxes", Boxes);
                    _cb.SetGlobalVectorArray("_BS_LVLights", Lights);
                    _cb.DrawProcedural(Matrix4x4.identity, _mat, PassFill, MeshTopology.Triangles, 3);
                    Graphics.ExecuteCommandBuffer(_cb);
                    Updates++;
                    for (int r = 0; r < Rows; r++)
                        if (Boxes[r].w > 0.5f) { RowValid[r] = true; RowsMade++; }
                    if (!_logged) { _logged = true; Plugin.Log.LogInfo("Light visibility cache: on (atlas 576x384, a 24^3 box per light block)"); }
                }
                for (int k = 0; k < LightSources.Max; k++)
                {
                    int row = SlotRow[k];
                    var c = row >= 0 ? RowCorner[row] : Vector3Int.zero;
                    PLBox[k] = row >= 0 && RowValid[row] ? new Vector4(row, c.x, c.y, c.z) : new Vector4(-1f, 0f, 0f, 0f);
                }
                Shader.SetGlobalTexture("_BS_LightVis", _rt);
                Shader.SetGlobalVectorArray("_BS_PLBox", PLBox);
                Shader.SetGlobalFloat("_BS_LVOn", 1f);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Light visibility cache: " + e.Message + " - turned off");
                Enabled = false;
                Shader.SetGlobalFloat("_BS_LVOn", 0f);
            }
        }

        // a block placed / broken: the boxes around it are made again next frame (the voxels are patched at once)
        internal static void Edited(int x, int y, int z)
        {
            for (int r = 0; r < Rows; r++)
            {
                if (!RowHas[r]) continue;
                var c = RowCorner[r];
                if (x >= c.x && x < c.x + Box && y >= c.y && y < c.y + Box && z >= c.z && z < c.z + Box) RowValid[r] = false;
            }
        }

        internal static string Describe()
            => !Enabled ? "light cache: off" : $"light cache: {RowsMade} boxes made in {Updates} updates";
    }
}
