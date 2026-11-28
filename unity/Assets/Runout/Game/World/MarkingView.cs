using System.Collections.Generic;
using Runout.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// The trail's marking in Unity: race tape on stakes, the ranch / picket fences and the checkpoint feather flags (World/Ground/TrailMarking.cs where,
    /// MarkBake.cs the per-tile mesh, baked by WorldStreamer on its workers). One material for all of it
    /// (Shaders/Marking/Resources/RunoutMarking.shadergraph: HDRP Lit + the wind on the GPU, nothing runs per span or flag
    /// on the CPU) and the wind it reads (_RunoutWind: a slowly turning direction, a speed that comes and goes).
    /// What riding into it does (tape stretching and snapping, stakes knocked over, fences smashed): MarkingPlay.
    public sealed class MarkingView : MonoBehaviour
    {
        [Tooltip("draw the tape, stakes and flags")] public bool show = true;
        [Header("Wind")]
        [Tooltip("deg: where the wind blows to (Unity, from +x towards +z)")] public float windAngle = 35f;
        [Tooltip("m/s: its mean speed")] [Range(0f, 12f)] public float windSpeed = 4f;
        [Tooltip("how much the speed comes and goes")] [Range(0f, 1f)] public float windGusts = 0.4f;
        [Tooltip("deg: how far the direction wanders")] [Range(0f, 60f)] public float windWander = 18f;

        Material _mat;
        Texture2D _flags, _wood, _woodRough, _grime;
        float _clock;
        /// the wind now (Unity xz direction, m/s, its clock): what the tape strips (TapeSim) fly in
        public Vector2 WindDir { get; private set; } = Vector2.right;
        public float WindNow { get; private set; } = 4f;
        public float Clock => _clock;

        public Material Material
        {
            get
            {
                if (_mat != null) return _mat;
                var sh = Resources.Load<Shader>("RunoutMarking");
                if (sh == null) { Debug.LogWarning("MarkingView: no RunoutMarking shader graph"); return null; }
                _mat = new Material(sh) { name = "Trail marking", enableInstancing = true };
                _mat.SetFloat("_DoubleSidedEnable", 1f);
                HDMaterial.ValidateMaterial(_mat);
                return _mat;
            }
        }

        void Update()
        {
            if (_flags == null)
            {
                _flags = Resources.Load<Texture2D>("Flags/checkpoint_flags");
                if (_flags != null) Shader.SetGlobalTexture("_RunoutFlagTex", _flags);
            }
            else Shader.SetGlobalTexture("_RunoutFlagTex", _flags);
            if (_wood == null)
            {
                _wood = Resources.Load<Texture2D>("Wood/wood_col");
                _woodRough = Resources.Load<Texture2D>("Wood/wood_rough");
                _grime = Resources.Load<Texture2D>("Wood/grime");
            }
            if (_wood != null) Shader.SetGlobalTexture("_RunoutWoodTex", _wood);
            if (_woodRough != null) Shader.SetGlobalTexture("_RunoutWoodRough", _woodRough);
            if (_grime != null) Shader.SetGlobalTexture("_RunoutGrimeTex", _grime);
            float t = Time.time;
            float sp = windSpeed * (1f + windGusts * 0.5f * (Mathf.Sin(t * 0.21f) + 0.6f * Mathf.Sin(t * 0.57f + 1.3f)));
            sp = Mathf.Max(0.5f, sp);
            // the clock runs a little faster in the gusts (the flags whip harder), never backwards
            _clock += Time.deltaTime * (0.7f + 0.3f * sp / Mathf.Max(0.5f, windSpeed));
            float a = (windAngle + windWander * (Mathf.Sin(t * 0.043f) * 0.7f + Mathf.Sin(t * 0.11f + 2f) * 0.3f)) * Mathf.Deg2Rad;
            Shader.SetGlobalVector("_RunoutWind", new Vector4(Mathf.Cos(a), _clock, Mathf.Sin(a), sp));
            WindDir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            WindNow = sp;
        }

        /// a tile's marking mesh (main thread): a child of its terrain, drawn with the marking material
        public GameObject Make(Terrain ter, MarkBake mb, float minY)
        {
            if (mb == null || mb.Vertices == 0 || !show || Material == null) return null;
            var go = new GameObject("Marking");
            go.transform.SetParent(ter.transform, false);
            go.transform.localPosition = new Vector3(0f, -minY, 0f);   // (the terrain sits at MIN_Y: these heights are absolute)
            var mesh = ToMesh(mb, "Marking", true);
            var bb = mesh.bounds;
            bb.Expand(new Vector3(14f, 4f, 14f));   // (the flags swing round their poles, the tape bows)
            mesh.bounds = bb;
            mesh.UploadMeshData(true);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = Material;
            mr.shadowCastingMode = ShadowCastingMode.On;
            Count++;
            return go;
        }

        /// a MarkBake's arrays as a Mesh (dynamic = false: uploaded and dropped from the CPU by the caller)
        public static Mesh ToMesh(MarkBake mb, string name, bool keep = false)
        {
            var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
            int n = mb.Vertices;
            var v = new Vector3[n]; var nr = new Vector3[n]; var c = new Color[n];
            var u0 = new List<Vector4>(n); var u1 = new List<Vector4>(n); var u2 = new List<Vector4>(n); var u3 = new List<Vector4>(n);
            for (int i = 0; i < n; i++)
            {
                v[i] = new Vector3(mb.pos[i * 3], mb.pos[i * 3 + 1], mb.pos[i * 3 + 2]);
                nr[i] = new Vector3(mb.nrm[i * 3], mb.nrm[i * 3 + 1], mb.nrm[i * 3 + 2]);
                c[i] = new Color(mb.col[i * 4], mb.col[i * 4 + 1], mb.col[i * 4 + 2], mb.col[i * 4 + 3]);
                u0.Add(new Vector4(mb.uv0[i * 4], mb.uv0[i * 4 + 1], mb.uv0[i * 4 + 2], mb.uv0[i * 4 + 3]));
                u1.Add(new Vector4(mb.uv1[i * 4], mb.uv1[i * 4 + 1], mb.uv1[i * 4 + 2], mb.uv1[i * 4 + 3]));
                u2.Add(new Vector4(mb.uv2[i * 4], mb.uv2[i * 4 + 1], mb.uv2[i * 4 + 2], mb.uv2[i * 4 + 3]));
                u3.Add(new Vector4(mb.uv3[i * 4], mb.uv3[i * 4 + 1], mb.uv3[i * 4 + 2], mb.uv3[i * 4 + 3]));
            }
            mesh.vertices = v; mesh.normals = nr; mesh.colors = c;
            mesh.SetUVs(0, u0); mesh.SetUVs(1, u1); mesh.SetUVs(2, u2); mesh.SetUVs(3, u3);
            mesh.SetIndices(mb.idx.ToArray(), MeshTopology.Triangles, 0);
            if (!keep) mesh.UploadMeshData(true);
            return mesh;
        }

        /// (tests) marking meshes made
        public int Count { get; private set; }
    }
}
