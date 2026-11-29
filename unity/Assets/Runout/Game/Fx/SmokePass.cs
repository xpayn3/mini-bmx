using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// Draws the ride's dust + grit (Godot: fx/smoke_compositor.gd), as an HDRP custom pass before post-processing (so TAA,
    /// exposure, tonemapping, motion blur treat it like the rest of the scene):
    ///   1 the scene's eye depth into a plain texture (SmokeDraw pass 0)
    ///   2 the grit grains + clods, depth tested (GritDraw)
    ///   3 march (half resolution, SmokeMarch.compute): the sim's light volume raymarched, the sub-pixel it stands for rotates
    ///   4 temporal: blended with last frame (reprojected, clamped to the neighbourhood): no grain, a quarter of the pixels
    ///   5 composite (full resolution, depth aware, pre-exposed) over the colour buffer (SmokeDraw pass 1)
    /// Only for game cameras; the history is dropped on a floating-origin shift or a camera jump.
    public sealed class SmokePass : CustomPass
    {
        public RideDust dust;
        const float HISTORY = 0.14f;     // weight of the newest frame

        ComputeShader _march;
        int _kMarch, _kTaa;
        Material _draw, _gritMat;
        RenderTexture _eye, _dust, _dist;
        readonly RenderTexture[] _hist = new RenderTexture[2];
        int _cur, _frame;
        bool _hasPrev;
        Vector3 _pPos, _pRight, _pUp, _pFwd;
        float _pTx, _pTy;
        int _shiftSeen = -1;
        MaterialPropertyBlock _mpb;
        public int Drawn { get; private set; }

        protected override void Setup(ScriptableRenderContext renderContext, CommandBuffer cmd)
        {
            _march = Resources.Load<ComputeShader>("Smoke/SmokeMarch");
            if (_march != null) { _kMarch = _march.FindKernel("March"); _kTaa = _march.FindKernel("Taa"); }
            var sd = Resources.Load<Shader>("Smoke/SmokeDraw");
            if (sd != null) _draw = CoreUtils.CreateEngineMaterial(sd);
            var gd = Resources.Load<Shader>("Smoke/GritDraw");
            if (gd != null) _gritMat = CoreUtils.CreateEngineMaterial(gd);
            _mpb = new MaterialPropertyBlock();
        }

        static RenderTexture RT(int w, int h, RenderTextureFormat f, string n)
        {
            var rt = new RenderTexture(w, h, 0, f, RenderTextureReadWrite.Linear) { enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = n };
            rt.Create();
            return rt;
        }

        void Sizes(int w, int h)
        {
            int hw = (w + 1) / 2, hh = (h + 1) / 2;
            if (_eye != null && _eye.width == w && _eye.height == h) return;
            Free();
            _eye = RT(w, h, RenderTextureFormat.RFloat, "dust_eye");
            _dust = RT(hw, hh, RenderTextureFormat.ARGBHalf, "dust_cur");
            _dist = RT(hw, hh, RenderTextureFormat.RGHalf, "dust_dist");
            _hist[0] = RT(hw, hh, RenderTextureFormat.ARGBHalf, "dust_hist0");
            _hist[1] = RT(hw, hh, RenderTextureFormat.ARGBHalf, "dust_hist1");
            _hasPrev = false;
        }

        void Free()
        {
            foreach (var t in new[] { _eye, _dust, _dist, _hist[0], _hist[1] }) if (t != null) { t.Release(); Object.Destroy(t); }
            _eye = _dust = _dist = _hist[0] = _hist[1] = null;
        }

        protected override void Execute(CustomPassContext ctx)
        {
            var cam = ctx.hdCamera.camera;
            if (dust == null || cam.cameraType != CameraType.Game || _draw == null || _march == null) return;
            var sim = dust.Sim;
            var grit = dust.Grit;
            bool smoke = sim != null && sim.Ok && sim.Active;
            bool grits = grit != null && grit.Ok && grit.Alive && _gritMat != null;
            if (!smoke && !grits) { _hasPrev = false; return; }
            var cmd = ctx.cmd;
            int w = ctx.hdCamera.actualWidth, h = ctx.hdCamera.actualHeight;
            if (w < 2 || h < 2) return;
            Sizes(w, h);
            Transform ct = cam.transform;
            float ty = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad), tx = ty * w / h;

            if (grits)
            {
                _mpb.Clear();
                grit.SetDraw(_mpb, sim, ty * 2f / h);
                CoreUtils.SetRenderTarget(cmd, ctx.cameraColorBuffer, ctx.cameraDepthBuffer, ClearFlag.None);
                cmd.DrawProcedural(Matrix4x4.identity, _gritMat, 0, MeshTopology.Triangles, 6 * Grit.MAX, 1, _mpb);
            }
            if (!smoke) { _hasPrev = false; return; }

            // 1 the scene's eye depth
            CoreUtils.SetRenderTarget(cmd, _eye);
            CoreUtils.DrawFullScreen(cmd, _draw, shaderPassId: 0);

            float k = HISTORY;
            if (!_hasPrev || WorldOrigin.LastShiftFrame != _shiftSeen || (ct.position - _pPos).magnitude > 3f) k = 1f;
            _shiftSeen = WorldOrigin.LastShiftFrame;
            int hw = _dust.width, hh = _dust.height;
            var cs = _march;
            cmd.SetComputeVectorParam(cs, "_CamPos", new Vector4(ct.position.x, ct.position.y, ct.position.z, _frame));
            cmd.SetComputeVectorParam(cs, "_CamRight", new Vector4(ct.right.x, ct.right.y, ct.right.z, tx));
            cmd.SetComputeVectorParam(cs, "_CamUp", new Vector4(ct.up.x, ct.up.y, ct.up.z, ty));
            cmd.SetComputeVectorParam(cs, "_CamFwd", ct.forward);
            if (_hasPrev)
            {
                cmd.SetComputeVectorParam(cs, "_PrevPos", _pPos);
                cmd.SetComputeVectorParam(cs, "_PrevRight", new Vector4(_pRight.x, _pRight.y, _pRight.z, _pTx));
                cmd.SetComputeVectorParam(cs, "_PrevUp", new Vector4(_pUp.x, _pUp.y, _pUp.z, _pTy));
                cmd.SetComputeVectorParam(cs, "_PrevFwd", _pFwd);
            }
            Vector2 o = sim.OriginU;
            cmd.SetComputeVectorParam(cs, "_OriginHm", new Vector4(o.x, o.y, SmokeSim.HM, 0));
            Vector3 sm = sim.SizeM;
            cmd.SetComputeVectorParam(cs, "_SizeStep", new Vector4(sm.x, sm.y, sm.z, 0.08f));
            Vector3 bmin = sim.BoxMin, bmax = sim.BoxMax;
            cmd.SetComputeVectorParam(cs, "_BoxMin", new Vector4(bmin.x, bmin.y, bmin.z, sim.extinction));
            cmd.SetComputeVectorParam(cs, "_BoxMax", new Vector4(bmax.x, bmax.y, bmax.z, 0));
            cmd.SetComputeVectorParam(cs, "_SunDir", new Vector4(sim.SunDir.x, sim.SunDir.y, sim.SunDir.z, sim.wisps));
            cmd.SetComputeVectorParam(cs, "_SunCol", new Vector4(sim.SunCol.x, sim.SunCol.y, sim.SunCol.z, 160));
            cmd.SetComputeVectorParam(cs, "_AmbCol", new Vector4(sim.AmbCol.x, sim.AmbCol.y, sim.AmbCol.z, k));
            Color dc = sim.DustLin;
            cmd.SetComputeVectorParam(cs, "_DustCol", new Vector4(dc.r, dc.g, dc.b, 0));
            cmd.SetComputeVectorParam(cs, "_Drift", sim.Drift);
            cmd.SetComputeVectorParam(cs, "_Sizes", new Vector4(w, h, hw, hh));
            // 3 march
            cmd.SetComputeTextureParam(cs, _kMarch, "_EyeDepth", _eye);
            cmd.SetComputeTextureParam(cs, _kMarch, "_Light", sim.LightTex);
            cmd.SetComputeTextureParam(cs, _kMarch, "_ColV", sim.ColTex);
            cmd.SetComputeTextureParam(cs, _kMarch, "_OccT", sim.OccTex);
            cmd.SetComputeTextureParam(cs, _kMarch, "_Hmap", sim.HmapTex);
            cmd.SetComputeTextureParam(cs, _kMarch, "_Detail", sim.DetailTex);
            cmd.SetComputeTextureParam(cs, _kMarch, "_OutDust", _dust);
            cmd.SetComputeTextureParam(cs, _kMarch, "_OutDist", _dist);
            cmd.DispatchCompute(cs, _kMarch, (hw + 7) / 8, (hh + 7) / 8, 1);
            // 4 temporal
            var hcur = _hist[_cur];
            var hprev = _hist[1 - _cur];
            cmd.SetComputeTextureParam(cs, _kTaa, "_CurDust", _dust);
            cmd.SetComputeTextureParam(cs, _kTaa, "_CurDist", _dist);
            cmd.SetComputeTextureParam(cs, _kTaa, "_Hist", hprev);
            cmd.SetComputeTextureParam(cs, _kTaa, "_OutHist", hcur);
            cmd.DispatchCompute(cs, _kTaa, (hw + 7) / 8, (hh + 7) / 8, 1);
            // 5 composite
            _mpb.Clear();
            _mpb.SetVector("_SmCamRight", new Vector4(ct.right.x, ct.right.y, ct.right.z, tx));
            _mpb.SetVector("_SmCamUp", new Vector4(ct.up.x, ct.up.y, ct.up.z, ty));
            _mpb.SetVector("_SmCamFwd", ct.forward);
            _mpb.SetVector("_SmSizes", new Vector4(w, h, hw, hh));
            _mpb.SetVector("_SmFade", new Vector4(1f - sim.Fade, dust.brightness, 0, 0));
            _mpb.SetTexture("_SmDust", hcur);
            _mpb.SetTexture("_SmDist", _dist);
            CoreUtils.SetRenderTarget(cmd, ctx.cameraColorBuffer, ClearFlag.None);
            CoreUtils.DrawFullScreen(cmd, _draw, _mpb, 1);
            _cur = 1 - _cur;
            _frame++;
            _pPos = ct.position; _pRight = ct.right; _pUp = ct.up; _pFwd = ct.forward; _pTx = tx; _pTy = ty;
            _hasPrev = true;
            Drawn++;
        }

        protected override void Cleanup()
        {
            Free();
            CoreUtils.Destroy(_draw);
            CoreUtils.Destroy(_gritMat);
        }
    }
}
