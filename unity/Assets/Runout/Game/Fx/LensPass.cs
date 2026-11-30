using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// Draws LensFx (HDRP custom pass, after post-processing, the lens camera only):
    ///   1 rivulet map (half res, never cleared): dried (multiplied by Keep), then this step's rivulet stretches painted in
    ///   2 drop map = the rivulet map + the drops on top (one procedural instanced draw each, Resources/Lens/LensDrop.shader)
    ///      Both premultiplied: rg = the water's slope on screen (0.5 flat), b = its height, a = cover.
    ///   3 the finished frame copied into a mip-mapped texture (a drop millimetres from the glass shows its view out of focus)
    ///   4 composite: the frame refracted through the drop map (flipped, soft view inside each drop, dark rim, glints,
    ///     dispersion), then the dust toward the corners (scattering, lit by what is behind it; water washes its path clean)
    public sealed class LensPass : CustomPass
    {
        public LensFx fx;
        Material _mat;
        Texture2D _dirt;
        RenderTexture _trail, _drop, _scene;
        MaterialPropertyBlock _mpbT, _mpbD, _mpbC;
        int _painted = -1;
        public int Drawn { get; private set; }

        static readonly int ID_INST = Shader.PropertyToID("_LensInst"), ID_ASPECT = Shader.PropertyToID("_LensAspect"),
            ID_KEEP = Shader.PropertyToID("_LensKeep"), ID_SRC = Shader.PropertyToID("_LensSrc"), ID_SCENE = Shader.PropertyToID("_LensScene"),
            ID_MAP = Shader.PropertyToID("_LensMap"), ID_DIRT = Shader.PropertyToID("_LensDirt"), ID_P = Shader.PropertyToID("_LensParams"),
            ID_DCOL = Shader.PropertyToID("_LensDustCol"), ID_SIZE = Shader.PropertyToID("_LensSize");
        const int P_DROP = 0, P_DRY = 1, P_COPY = 2, P_COMP = 3;

        protected override void Setup(ScriptableRenderContext renderContext, CommandBuffer cmd)
        {
            var sh = Resources.Load<Shader>("Lens/LensDrop");
            if (sh != null) _mat = CoreUtils.CreateEngineMaterial(sh);
            _dirt = Resources.Load<Texture2D>("Lens/lens_dirt");
            _mpbT = new MaterialPropertyBlock(); _mpbD = new MaterialPropertyBlock(); _mpbC = new MaterialPropertyBlock();
        }

        static RenderTexture RT(int w, int h, bool mips, string n)
        {
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                useMipMap = mips, autoGenerateMips = false, filterMode = mips ? FilterMode.Trilinear : FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp, name = n
            };
            rt.Create();
            return rt;
        }

        static void Free(ref RenderTexture t) { if (t != null) { t.Release(); Object.Destroy(t); t = null; } }

        void Sizes(int w, int h)
        {
            int mw = Mathf.Max(64, (int)(w * LensFx.MAP_SCALE)), mh = Mathf.Max(36, (int)(h * LensFx.MAP_SCALE));
            if (_trail == null || _trail.width != mw || _trail.height != mh)
            {
                Free(ref _trail); Free(ref _drop);
                _trail = RT(mw, mh, false, "lens_trail");
                _drop = RT(mw, mh, false, "lens_drop");
                if (fx != null) fx.ClearMap = true;
            }
            if (_scene == null || _scene.width != w || _scene.height != h) { Free(ref _scene); _scene = RT(w, h, true, "lens_scene"); }
        }

        protected override void Execute(CustomPassContext ctx)
        {
            var cam = ctx.hdCamera.camera;
            if (fx == null || _mat == null || cam.cameraType != CameraType.Game || !fx.Shows(cam)) return;
            int w = ctx.hdCamera.actualWidth, h = ctx.hdCamera.actualHeight;
            if (w < 2 || h < 2) return;
            Sizes(w, h);
            var cmd = ctx.cmd;
            bool water = fx.MapLive;
            if (water)
            {
                // 1 + 2: the maps (once a frame, even if the camera renders twice)
                if (_painted != Time.frameCount)
                {
                    _painted = Time.frameCount;
                    CoreUtils.SetRenderTarget(cmd, _trail, fx.ClearMap ? ClearFlag.Color : ClearFlag.None, Color.clear);
                    fx.ClearMap = false;
                    _mpbT.Clear();
                    _mpbT.SetFloat(ID_KEEP, fx.Keep);
                    CoreUtils.DrawFullScreen(cmd, _mat, _mpbT, P_DRY);
                    if (fx.TrailN > 0)
                    {
                        _mpbT.SetBuffer(ID_INST, fx.TrailBuf);
                        _mpbT.SetFloat(ID_ASPECT, fx.aspect);
                        cmd.DrawProcedural(Matrix4x4.identity, _mat, P_DROP, MeshTopology.Triangles, 6, fx.TrailN, _mpbT);
                    }
                    cmd.CopyTexture(_trail, _drop);
                    if (fx.DropN > 0)
                    {
                        CoreUtils.SetRenderTarget(cmd, _drop, ClearFlag.None);
                        _mpbD.Clear();
                        _mpbD.SetBuffer(ID_INST, fx.DropBuf);
                        _mpbD.SetFloat(ID_ASPECT, fx.aspect);
                        cmd.DrawProcedural(Matrix4x4.identity, _mat, P_DROP, MeshTopology.Triangles, 6, fx.DropN, _mpbD);
                    }
                }
            }
            // 3 the finished frame with mips
            cmd.SetGlobalTexture(ID_SRC, ctx.cameraColorBuffer);
            CoreUtils.SetRenderTarget(cmd, _scene, ClearFlag.None);
            CoreUtils.DrawFullScreen(cmd, _mat, shaderPassId: P_COPY);
            cmd.GenerateMips(_scene);
            // 4 composite over the frame
            _mpbC.Clear();
            _mpbC.SetTexture(ID_SCENE, _scene);
            _mpbC.SetTexture(ID_MAP, _drop);
            if (_dirt != null) _mpbC.SetTexture(ID_DIRT, _dirt);
            _mpbC.SetVector(ID_P, new Vector4(fx.aspect, water ? 1f : 0f, _dirt != null ? fx.dust : 0f, _scene.mipmapCount - 1));
            Color dc = fx.dustCol;
            _mpbC.SetVector(ID_DCOL, new Vector4(dc.r, dc.g, dc.b, 0f));
            _mpbC.SetVector(ID_SIZE, new Vector4(w, h, 1f / w, 1f / h));
            CoreUtils.SetRenderTarget(cmd, ctx.cameraColorBuffer, ClearFlag.None);
            CoreUtils.DrawFullScreen(cmd, _mat, _mpbC, P_COMP);
            Drawn++;
        }

        protected override void Cleanup()
        {
            Free(ref _trail); Free(ref _drop); Free(ref _scene);
            CoreUtils.Destroy(_mat);
        }
    }
}
