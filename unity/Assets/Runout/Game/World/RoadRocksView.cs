using System.Collections.Generic;
using Runout.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// Draws the stones along the trail (World/Ground/RoadRocks.cs, baked per near tile by WorldStreamer) with GPU
    /// instancing: the Poly Haven rock scans (Art/Resources/RockScan, prepared by Tools/prep_rock_scans.py) on plain HDRP Lit
    /// materials, one per scan and country tone (warm sandstone grey in dry country, cool grey elsewhere, as Godot).
    /// Each tile's rocks are kept in 32 m cells; for every camera (also test / photo cameras) the cells near it are drawn:
    ///   stones: the full scan (~1600 tris) within `nearLod` m, the light one (~360) out to `stoneRange`, they cast shadows
    ///   pebbles: the light mesh within `pebbleRange` m (each pebble checked: no cell edge pops), no shadows
    /// Positions are absolute (floating origin taken out) and turned into matrices again when the origin shifts.
    /// Visual only: the physics doesn't know them (Godot's brink stones are dome colliders: not ported yet).
    [DefaultExecutionOrder(10002)]
    public sealed class RoadRocksView : MonoBehaviour
    {
        [Tooltip("draw the rocks along the trail")] public bool show = true;
        [Tooltip("m: the full scan mesh within this, the light one further")] public float nearLod = 25f;
        [Tooltip("m: stones drawn out to this")] public float stoneRange = 320f;
        [Tooltip("m: pebbles drawn out to this")] public float pebbleRange = 45f;
        [Tooltip("px: a pebble (or stone) smaller than this on screen isn't drawn (a 5 cm pebble 40 m off is a 1-2 px speck that reads as a dotted line)")]
        public float minPixels = 3f;
        [Tooltip("m: cell size (culling unit)")] public float cell = 32f;
        [Tooltip("rock brightness (x the scans' evened colour: Unity's photo land is darker than Godot's painted one)")]
        [Range(0.3f, 1.5f)] public float brightness = 0.62f;

        static readonly string[] TEX = { "boulder01", "nboulder02", "rock09", "nstone", "nstone", "nstone", "nstone", "nstone" };

        struct Inst { public Vector3 p; public Quaternion q; public Vector3 s; public byte kind; public bool dry; }

        sealed class Cell
        {
            public Vector3 centre;   // absolute
            public readonly List<Inst> stones = new List<Inst>(), pebbles = new List<Inst>();
            public Matrix4x4[] stoneM, pebbleM;   // in the current origin's frame
            public Vector3 builtFor = new Vector3(float.NaN, 0, 0);
        }

        readonly Dictionary<Vector2Int, List<Cell>> _tiles = new Dictionary<Vector2Int, List<Cell>>();
        Mesh[] _lod0, _lod1;
        Material[] _mat;   // [texture set * 2 + dry]
        bool _ready, _failed;

        // per draw call buffers: batch = mesh (kind, lod) x material (texture set, dry)
        readonly Dictionary<int, List<Matrix4x4>> _batch = new Dictionary<int, List<Matrix4x4>>();
        readonly Matrix4x4[] _chunk = new Matrix4x4[1023];

        /// (tests) rocks held, and drawn for the last camera
        public int Held { get; private set; }
        public int DrawnStones { get; private set; }
        public int DrawnPebbles { get; private set; }

        void OnEnable() => RenderPipelineManager.beginCameraRendering += Draw;
        void OnDisable() => RenderPipelineManager.beginCameraRendering -= Draw;

        void Load()
        {
            _ready = true;
            _lod0 = new Mesh[RoadRocks.KINDS];
            _lod1 = new Mesh[RoadRocks.KINDS];
            for (int k = 0; k < RoadRocks.KINDS; k++)
            {
                _lod0[k] = FirstMesh("RockScan/" + RoadRocks.MESH[k] + "_lod0");
                _lod1[k] = FirstMesh("RockScan/" + RoadRocks.MESH[k] + "_lod1");
                if (_lod0[k] == null || _lod1[k] == null) { Debug.LogWarning("RoadRocksView: missing rock mesh " + RoadRocks.MESH[k]); _failed = true; }
            }
            var lit = Shader.Find("HDRP/Lit");
            string[] sets = { "boulder01", "nboulder02", "rock09", "nstone" };
            _mat = new Material[sets.Length * 2];
            for (int i = 0; i < sets.Length; i++)
            {
                var col = Resources.Load<Texture2D>("RockScan/" + sets[i] + "_col");
                var nrm = Resources.Load<Texture2D>("RockScan/" + sets[i] + "_nrm");
                var mask = Resources.Load<Texture2D>("RockScan/" + sets[i] + "_mask");
                for (int dry = 0; dry < 2; dry++)
                {
                    var m = new Material(lit) { name = "Rock " + sets[i] + (dry == 1 ? " dry" : ""), enableInstancing = true };
                    m.SetTexture("_BaseColorMap", col);
                    m.SetTexture("_NormalMap", nrm);
                    m.SetTexture("_MaskMap", mask);
                    // Godot's country tones (terrain_chunk_builder.gd _brink_stone): warm sandstone grey / cool grey
                    var tone = dry == 1 ? new Color(1.04f, 0.95f, 0.83f) : new Color(0.93f, 0.94f, 0.97f);
                    m.SetColor("_BaseColor", tone * brightness);
                    m.SetFloat("_NormalScale", 1f);
                    m.SetFloat("_SmoothnessRemapMin", 0f);
                    m.SetFloat("_SmoothnessRemapMax", 0.6f);
                    m.EnableKeyword("_NORMALMAP");
                    m.EnableKeyword("_MASKMAP");
                    HDMaterial.ValidateMaterial(m);
                    _mat[i * 2 + dry] = m;
                }
            }
        }

        // (held: Resources-loaded assets nothing else references are freed by the unused-asset sweep after a scene load)
        readonly List<Object> _keep = new List<Object>();

        Mesh FirstMesh(string path)
        {
            foreach (var o in Resources.LoadAll(path))
                if (o is Mesh m) { _keep.Add(m); return m; }
            return null;
        }

        /// a tile's rocks arrive (main thread)
        public void SetTile(Vector2Int key, List<RoadRocks.Rock> rocks)
        {
            RemoveTile(key);
            if (rocks == null || rocks.Count == 0) return;
            var cells = new Dictionary<Vector2Int, Cell>();
            foreach (var r in rocks)
            {
                // Godot -> Unity absolute (no origin): x, y, -z; yaw turns the other way
                var p = new Vector3(r.x, r.y, -r.z);
                var ck = new Vector2Int(Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.z / cell));
                if (!cells.TryGetValue(ck, out var c)) cells[ck] = c = new Cell { centre = new Vector3((ck.x + 0.5f) * cell, p.y, (ck.y + 0.5f) * cell) };
                var inst = new Inst { p = p, q = Quaternion.Euler(r.tiltX * Mathf.Rad2Deg, 0f, -r.tiltZ * Mathf.Rad2Deg) * Quaternion.Euler(0f, -r.yaw * Mathf.Rad2Deg, 0f), s = new Vector3(r.sx, r.sy, r.sz), kind = r.kind, dry = r.dry };
                (r.pebble ? c.pebbles : c.stones).Add(inst);
                Held++;
            }
            _tiles[key] = new List<Cell>(cells.Values);
        }

        /// the stones (not pebbles) within r of (gx, gz) (Godot / sim coordinates): (x, z, radius, base y, top y) each, for
        /// the close pass-by sounds (RideAudio). Sizes from the scale as Godot's domes read them (radius ~ the scale, top ~0.9 x it)
        public void StonesNear(double gx, double gz, float r, List<float[]> into)
        {
            var u = new Vector3((float)gx, 0f, -(float)gz);
            int c0x = Mathf.FloorToInt((u.x - r) / cell), c1x = Mathf.FloorToInt((u.x + r) / cell);
            int c0z = Mathf.FloorToInt((u.z - r) / cell), c1z = Mathf.FloorToInt((u.z + r) / cell);
            foreach (var cells in _tiles.Values)
                foreach (var c in cells)
                {
                    int cx = Mathf.FloorToInt(c.centre.x / cell), cz = Mathf.FloorToInt(c.centre.z / cell);
                    if (cx < c0x || cx > c1x || cz < c0z || cz > c1z) continue;
                    foreach (var s in c.stones)
                    {
                        float dx = s.p.x - u.x, dz = s.p.z - u.z;
                        if (dx * dx + dz * dz > r * r) continue;
                        into.Add(new[] { s.p.x, -s.p.z, Mathf.Max(s.s.x, s.s.z) * 0.9f, s.p.y - 0.1f, s.p.y + s.s.y * 0.9f });
                    }
                }
        }

        public void RemoveTile(Vector2Int key)
        {
            if (!_tiles.TryGetValue(key, out var cells)) return;
            foreach (var c in cells) Held -= c.stones.Count + c.pebbles.Count;
            _tiles.Remove(key);
        }

        void Build(Cell c, Vector3 origin)
        {
            c.builtFor = origin;
            c.stoneM = Mats(c.stones, origin);
            c.pebbleM = Mats(c.pebbles, origin);
        }

        static Matrix4x4[] Mats(List<Inst> l, Vector3 origin)
        {
            var a = new Matrix4x4[l.Count];
            for (int i = 0; i < l.Count; i++) a[i] = Matrix4x4.TRS(l[i].p - origin, l[i].q, l[i].s);
            return a;
        }

        void Draw(ScriptableRenderContext ctx, Camera cam)
        {
            if (!show || _tiles.Count == 0) return;
            if (cam.cameraType != CameraType.Game && cam.cameraType != CameraType.SceneView) return;
            if (!_ready) Load();
            if (_failed) return;
            // Unity = absolute - origin, absolute = (Godot x, y, -Godot z) (GodotSpace.P: (x - O.x, y, O.z - z))
            Vector3 origin = new Vector3(GodotSpace.Origin.x, 0f, -GodotSpace.Origin.z);
            Vector3 camAbs = cam.transform.position + origin;
            foreach (var l in _batch.Values) l.Clear();
            int stones = 0, pebbles = 0;
            float sr2 = (stoneRange + cell) * (stoneRange + cell), pr2 = pebbleRange * pebbleRange;
            // size / distance below which a rock covers fewer than minPixels (vertical fov over the screen's height)
            float minRatio = minPixels * 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, cam.pixelHeight);
            foreach (var cells in _tiles.Values)
                foreach (var c in cells)
                {
                    float dx = c.centre.x - camAbs.x, dz = c.centre.z - camAbs.z;
                    float d2 = dx * dx + dz * dz;
                    if (d2 > sr2) continue;
                    if (c.builtFor != origin) Build(c, origin);
                    float lodNear = (nearLod + cell * 0.71f);
                    bool close = d2 < lodNear * lodNear;
                    for (int i = 0; i < c.stones.Count; i++)
                    {
                        var s = c.stones[i];
                        float sd2 = (s.p - camAbs).sqrMagnitude;
                        float ssz = Mathf.Max(s.s.x, s.s.z) * 2f;
                        if (ssz * ssz < minRatio * minRatio * sd2) continue;
                        bool full = close && sd2 < nearLod * nearLod;
                        Add(s.kind, full, s.dry, c.stoneM[i]);
                        stones++;
                    }
                    float pc = pebbleRange + cell * 0.71f;
                    if (d2 < pc * pc)
                        for (int i = 0; i < c.pebbles.Count; i++)
                        {
                            var s = c.pebbles[i];
                            float pd2 = (s.p - camAbs).sqrMagnitude;
                            if (pd2 > pr2) continue;
                            float sz = Mathf.Max(s.s.x, s.s.z) * 2f;
                            if (sz * sz < minRatio * minRatio * pd2) continue;
                            Add(s.kind + 64, false, s.dry, c.pebbleM[i]);
                            pebbles++;
                        }
                }
            DrawnStones = stones; DrawnPebbles = pebbles;
            foreach (var kv in _batch)
            {
                var list = kv.Value;
                if (list.Count == 0) continue;
                int key = kv.Key;
                bool pebble = (key & 64) != 0, full = (key & 128) != 0;
                int kind = key & 15, dry = (key >> 4) & 1;
                int set = kind >= RoadRocks.STONE_A ? 3 : kind;
                var mesh = full ? _lod0[kind] : _lod1[kind];
                var rp = new RenderParams(_mat[set * 2 + dry])
                {
                    camera = cam,
                    shadowCastingMode = pebble ? ShadowCastingMode.Off : ShadowCastingMode.On,
                    receiveShadows = true,
                    layer = gameObject.layer,
                };
                for (int o = 0; o < list.Count; o += _chunk.Length)
                {
                    int n = Mathf.Min(_chunk.Length, list.Count - o);
                    list.CopyTo(o, _chunk, 0, n);
                    Graphics.RenderMeshInstanced(rp, mesh, 0, _chunk, n);
                }
            }
        }

        void Add(int kind, bool full, bool dry, Matrix4x4 m)
        {
            int key = (kind & 15) | (dry ? 16 : 0) | (kind & 64) | (full ? 128 : 0);
            if (!_batch.TryGetValue(key, out var l)) _batch[key] = l = new List<Matrix4x4>(256);
            l.Add(m);
        }
    }
}
