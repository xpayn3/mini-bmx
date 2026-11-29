using System.Collections.Generic;
using Runout.Game.Vegetation;
using Runout.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Runout.Game
{
    /// Draws the grass tufts and bushes (World/Ground/GrassScatter.cs, baked per near tile by WorldStreamer) with GPU
    /// instancing and the scans' own LODs. Unity's terrain details draw every tuft at full detail out to their distance
    /// (no LODs: 27 M triangles a frame); here the tufts are kept in `cell` m cells and, for every camera, each cell in
    /// range and in view is drawn by its distance:
    ///   within `nearTo` m the scan's LOD1 (the close-up look), to `midTo` its LOD2, to `range` its billboard card (turned
    ///   to the camera per cell) or its lightest LOD when it has none
    /// Plants come from ScanPlantSet (the Megascans import: each variant's LODs baked into one mesh each, in metres).
    /// Grass variants are picked by weight (tall grass rare: `tallGrass`); each plant is scaled to a natural size
    /// (grass <= 0.8 m, bushes <= 1.4 m) x the tuft's own 0.8-1.2 and leans part way with the ground. Grass casts no
    /// shadow (Godot: none either); bushes do within `bushShadowTo` m. Positions are absolute (the floating origin taken
    /// out) and turned into matrices again when the origin shifts. Visual only.
    [DefaultExecutionOrder(10003)]
    public sealed class GrassView : MonoBehaviour
    {
        [Tooltip("draw the scanned grass and bushes")] public bool show = true;
        [Tooltip("m: the close-up mesh (the scan's LOD1) within this")] public float nearTo = 12f;
        [Tooltip("m: the scan's LOD2 out to this, its billboard further")] public float midTo = 30f;
        [Tooltip("m: drawn out to this")] public float range = 70f;
        [Tooltip("far tufts as the scans' billboard cards (off: their lightest mesh). Off: the cards read as flat bright shapes")] public bool billboards = false;
        [Tooltip("how common the tall grass (scanned over 0.6 m) is next to a short tuft (1 = as common)")]
        [Range(0f, 1f)] public float tallGrass = 0.12f;
        [Tooltip("m: bushes cast shadows within this")] public float bushShadowTo = 25f;
        [Tooltip("m: cell size (culling + LOD unit)")] public float cell = 16f;
        [Tooltip("px: a plant shorter than this on screen (from the cell's nearest edge) isn't drawn: far tiny tufts are a pixel or two of noise")]
        public float minPixels = 2.5f;

        internal struct Inst { public Vector3 p; public Quaternion q; public float s; }

        internal sealed class Kind
        {
            public ScanPlantSet.Plant plant;
            public float k;            // scale to a natural size
            public bool bush;
            public readonly int[] band = new int[3];   // the LOD drawn in each distance band
            public int bill = -1;      // the billboard LOD, -1 none
            public int[] tris;         // per LOD (counted once: Mesh.triangles copies the whole index buffer)
        }

        internal sealed class Cell
        {
            public Vector3 centre;     // absolute
            public float ymin = float.MaxValue, ymax = float.MinValue;
            public List<Inst>[] by;    // per kind
            public Matrix4x4[][] m;    // per kind, in the current origin's frame
            public Matrix4x4[][] bm;   // per kind, the billboards turned to bmYaw
            public float bmYaw = float.NaN;
            public Vector3 builtFor = new Vector3(float.NaN, 0, 0);
        }

        Kind[] _kinds;
        int _grassN, _bushN;
        readonly int[] _pick = new int[32];   // a grass variant number -> kind, by weight
        bool _loaded;
        ScanPlantSet _set;   // (held: Resources-loaded assets nothing references are freed by the unused-asset sweep)
        readonly Dictionary<Vector2Int, List<Cell>> _tiles = new Dictionary<Vector2Int, List<Cell>>();
        readonly Dictionary<int, List<Matrix4x4>> _batch = new Dictionary<int, List<Matrix4x4>>();
        readonly Matrix4x4[] _chunk = new Matrix4x4[1023];
        readonly Plane[] _planes = new Plane[6];

        /// (tests) tufts held, and drawn for the last camera (and their triangles)
        public int Held { get; private set; }
        public int Drawn { get; private set; }
        public long DrawnTris { get; private set; }
        /// (tests) main-thread ms: the last Draw (all cameras this frame summed), its build part, and SetTile in total; cameras drawn this frame
        public double DrawMs, BuildMs, SetTileMs;
        public int Cameras;
        int _frame = -1;
        readonly System.Diagnostics.Stopwatch _sw = new System.Diagnostics.Stopwatch(), _bw = new System.Diagnostics.Stopwatch();
        /// the import has grass or bushes (set by Load on the main thread; the streamer's workers read it)
        public bool Ready { get; private set; }

        void OnEnable() => RenderPipelineManager.beginCameraRendering += Draw;
        void OnDisable() => RenderPipelineManager.beginCameraRendering -= Draw;

        /// main thread (Resources.Load); true when there's anything to draw
        public bool Load()
        {
            if (_loaded) return _kinds != null;
            _loaded = true;
            _set = Resources.Load<ScanPlantSet>(ScanPlantSet.PATH);
            if (_set == null) return false;
            var kinds = new List<Kind>();
            var weights = new List<float>();
            foreach (var p in _set.grass ?? new ScanPlantSet.Plant[0])
                if (Ok(p)) { kinds.Add(MakeKind(p, false)); weights.Add(p.height > 0.6f ? tallGrass : 1f); }
            _grassN = kinds.Count;
            foreach (var p in _set.bushes ?? new ScanPlantSet.Plant[0])
                if (Ok(p)) kinds.Add(MakeKind(p, true));
            _bushN = kinds.Count - _grassN;
            if (kinds.Count == 0) return false;
            _kinds = kinds.ToArray();
            // 32 slots shared out by weight (a rare variant may get none: the others of its kind stand in)
            float wsum = 0f;
            foreach (var w in weights) wsum += w;
            for (int slot = 0; slot < 32; slot++)
            {
                if (_grassN == 0) break;
                float at = (slot + 0.5f) / 32f * wsum, acc = 0f;
                int g = 0;
                for (; g < _grassN - 1; g++) { acc += weights[g]; if (at < acc) break; }
                _pick[slot] = g;
            }
            Debug.Log($"GRASSVIEW {_grassN} grass + {_bushN} bush plants");
            Ready = true;
            return true;
        }

        static bool Ok(ScanPlantSet.Plant p) => p != null && p.lods != null && p.lods.Length > 0 && p.materials != null && p.materials.Length == p.lods.Length && p.lods[0] != null;

        Kind MakeKind(ScanPlantSet.Plant p, bool bush)
        {
            var k = new Kind { plant = p, bush = bush, tris = new int[p.lods.Length] };
            for (int i = 0; i < p.lods.Length; i++)
                if (p.lods[i] != null) for (int sm = 0; sm < p.lods[i].subMeshCount; sm++) k.tris[i] += (int)(p.lods[i].GetIndexCount(sm) / 3);
            float h = Mathf.Max(0.05f, p.height);
            k.k = bush ? Mathf.Min(1.3f, 1.4f / h) : Mathf.Min(1.7f, 0.8f / h);
            int n = p.lods.Length, real = p.billboard ? n - 1 : n;
            if (p.billboard) k.bill = n - 1;
            if (real <= 0) { k.band[0] = k.band[1] = k.band[2] = n - 1; return k; }
            k.band[0] = Mathf.Min(1, real - 1);
            k.band[1] = Mathf.Min(2, real - 1);
            k.band[2] = p.billboard && billboards ? k.bill : real - 1;
            return k;
        }

        /// a tile's tufts sorted into cells, each turned / tilted / scaled: built on the streamer's WORKER threads
        /// (Prepare: plain struct maths, reads only what Load set up before streaming began), handed over whole to SetTile
        public sealed class TilePrep
        {
            internal List<Cell> cells;
            internal int count;
        }

        /// worker thread: needs Load() done (Ready) first
        public TilePrep Prepare(List<GrassScatter.Tuft> tufts)
        {
            if (tufts == null || tufts.Count == 0 || !Ready) return null;
            var cells = new Dictionary<Vector2Int, Cell>();
            int nk = _kinds.Length, count = 0;
            foreach (var t in tufts)
            {
                int ki;
                if (t.bush) { if (_bushN == 0) continue; ki = _grassN + t.variant % _bushN; }
                else { if (_grassN == 0) continue; ki = _pick[t.variant & 31]; }
                var kind = _kinds[ki];
                var p = new Vector3(t.x, t.y, t.z);
                var ck = new Vector2Int(Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.z / cell));
                if (!cells.TryGetValue(ck, out var c))
                    cells[ck] = c = new Cell { centre = new Vector3((ck.x + 0.5f) * cell, p.y, (ck.y + 0.5f) * cell), by = new List<Inst>[nk] };
                // leaning part way with the ground (as a tuft grows: grass half, bushes a quarter)
                var n = new Vector3(-t.gx, 1f, -t.gz).normalized;
                var up = Vector3.Slerp(Vector3.up, n, kind.bush ? 0.25f : 0.5f);
                var q = Quaternion.FromToRotation(Vector3.up, up) * Quaternion.Euler(0f, t.yaw * Mathf.Rad2Deg, 0f);
                float s = kind.k * t.size;
                (c.by[ki] ??= new List<Inst>()).Add(new Inst { p = p, q = q, s = s });
                c.ymin = Mathf.Min(c.ymin, p.y);
                c.ymax = Mathf.Max(c.ymax, p.y + kind.plant.height * s);
                count++;
            }
            return count == 0 ? null : new TilePrep { cells = new List<Cell>(cells.Values), count = count };
        }

        /// a tile's prepared tufts arrive (main thread: just stored)
        public void SetTile(Vector2Int key, TilePrep prep)
        {
            RemoveTile(key);
            if (prep == null) return;
            _sw.Restart();
            _tiles[key] = prep.cells;
            Held += prep.count;
            SetTileMs += _sw.Elapsed.TotalMilliseconds;
        }

        public void RemoveTile(Vector2Int key)
        {
            if (!_tiles.TryGetValue(key, out var cells)) return;
            foreach (var c in cells) foreach (var l in c.by) if (l != null) Held -= l.Count;
            _tiles.Remove(key);
        }

        void Build(Cell c, Vector3 origin)
        {
            c.builtFor = origin;
            c.bmYaw = float.NaN;
            c.m ??= new Matrix4x4[c.by.Length][];
            for (int k = 0; k < c.by.Length; k++)
            {
                var l = c.by[k];
                if (l == null) continue;
                var a = c.m[k] != null && c.m[k].Length == l.Count ? c.m[k] : new Matrix4x4[l.Count];
                for (int i = 0; i < l.Count; i++) a[i] = Matrix4x4.TRS(l[i].p - origin, l[i].q, Vector3.one * l[i].s);
                c.m[k] = a;
            }
        }

        /// the billboard cards of a cell, all turned to face the camera from the cell's middle (re-turned when that
        /// direction moves more than ~8 deg: far cells barely turn as the camera moves)
        void BuildBill(Cell c, Vector3 origin, float yaw)
        {
            c.bmYaw = yaw;
            c.bm ??= new Matrix4x4[c.by.Length][];
            var q = Quaternion.Euler(0f, yaw, 0f);
            for (int k = 0; k < c.by.Length; k++)
            {
                var l = c.by[k];
                if (l == null || _kinds[k].bill < 0) continue;
                var a = c.bm[k] != null && c.bm[k].Length == l.Count ? c.bm[k] : new Matrix4x4[l.Count];
                for (int i = 0; i < l.Count; i++) a[i] = Matrix4x4.TRS(l[i].p - origin, q, Vector3.one * l[i].s);
                c.bm[k] = a;
            }
        }

        void Draw(ScriptableRenderContext ctx, Camera cam)
        {
            if (!show || _tiles.Count == 0 || _kinds == null) return;
            if (cam.cameraType != CameraType.Game && cam.cameraType != CameraType.SceneView) return;
            if (Time.frameCount != _frame) { _frame = Time.frameCount; DrawMs = 0; BuildMs = 0; Cameras = 0; }
            Cameras++;
            _sw.Restart();
            // Unity = absolute - origin, absolute = (Godot x, y, -Godot z)
            Vector3 origin = new Vector3(GodotSpace.Origin.x, 0f, -GodotSpace.Origin.z);
            Vector3 camAbs = cam.transform.position + origin;
            GeometryUtility.CalculateFrustumPlanes(cam, _planes);
            foreach (var l in _batch.Values) l.Clear();
            float half = cell * 0.5f, r2 = range * range;
            // size / distance below which a plant covers fewer than minPixels (vertical fov over the screen's height)
            float minRatio = minPixels * 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, cam.pixelHeight);
            int drawn = 0;
            long tris = 0;
            foreach (var cells in _tiles.Values)
                foreach (var c in cells)
                {
                    // distance from the camera to the cell's square (xz)
                    float dx = Mathf.Max(0f, Mathf.Abs(c.centre.x - camAbs.x) - half), dz = Mathf.Max(0f, Mathf.Abs(c.centre.z - camAbs.z) - half);
                    float d2 = dx * dx + dz * dz;
                    if (d2 > r2) continue;
                    var b = new Bounds(new Vector3(c.centre.x - origin.x, (c.ymin + c.ymax) * 0.5f, c.centre.z - origin.z),
                                       new Vector3(cell + 2f, c.ymax - c.ymin + 2f, cell + 2f));
                    if (!GeometryUtility.TestPlanesAABB(_planes, b)) continue;
                    if (c.builtFor != origin) { _bw.Restart(); Build(c, origin); BuildMs += _bw.Elapsed.TotalMilliseconds; }
                    float d = Mathf.Sqrt(d2);
                    int band = d < nearTo ? 0 : d < midTo ? 1 : 2;
                    float yaw = float.NaN;
                    for (int k = 0; k < c.by.Length; k++)
                    {
                        if (c.m[k] == null) continue;
                        var kind = _kinds[k];
                        // the tallest this plant gets (x 1.2 for the biggest tufts), seen from the cell's nearest edge
                        if (kind.plant.height * kind.k * 1.2f < minRatio * d) continue;
                        int lod = kind.band[band];
                        Matrix4x4[] src = c.m[k];
                        if (lod == kind.bill)
                        {
                            if (float.IsNaN(yaw)) yaw = Mathf.Atan2(camAbs.x - c.centre.x, camAbs.z - c.centre.z) * Mathf.Rad2Deg;
                            if (float.IsNaN(c.bmYaw) || Mathf.Abs(Mathf.DeltaAngle(c.bmYaw, yaw)) > 8f) BuildBill(c, origin, yaw);
                            src = c.bm[k];
                        }
                        bool shadow = kind.bush && d < bushShadowTo;
                        int key = (k * 8 + lod) * 2 + (shadow ? 1 : 0);
                        if (!_batch.TryGetValue(key, out var list)) _batch[key] = list = new List<Matrix4x4>(1024);
                        list.AddRange(src);
                        drawn += src.Length;
                        tris += (long)src.Length * kind.tris[lod];
                    }
                }
            Drawn = drawn;
            DrawnTris = tris;
            foreach (var kv in _batch)
            {
                var list = kv.Value;
                if (list.Count == 0) continue;
                int key = kv.Key;
                bool shadow = (key & 1) != 0;
                int kl = key >> 1, k = kl / 8, lod = kl % 8;
                var plant = _kinds[k].plant;
                var rp = new RenderParams(plant.materials[lod])
                {
                    camera = cam,
                    shadowCastingMode = shadow ? ShadowCastingMode.On : ShadowCastingMode.Off,
                    receiveShadows = true,
                    layer = gameObject.layer,
                };
                for (int o = 0; o < list.Count; o += _chunk.Length)
                {
                    int n = Mathf.Min(_chunk.Length, list.Count - o);
                    list.CopyTo(o, _chunk, 0, n);
                    Graphics.RenderMeshInstanced(rp, plant.lods[lod], 0, _chunk, n);
                }
            }
            DrawMs += _sw.Elapsed.TotalMilliseconds;
        }
    }
}
