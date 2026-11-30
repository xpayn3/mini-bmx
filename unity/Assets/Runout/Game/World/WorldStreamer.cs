using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Runout.World;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Runout.Game
{
    /// The procedural world in Unity. Our height field (Runout.World, engine-free) decides the land the bike rides;
    /// Unity draws it as streamed Terrain tiles (HDRP Terrain Lit, Unity's own LOD, auto-connected neighbours).
    ///
    /// Two rings of Unity Terrains:
    /// - near: `tileSize` (128 m) tiles at `resolution` (0.5 m), `radius` tiles round the camera, full splat;
    /// - far: `farSize` (1024 m) tiles at `farResolution` (4 m) out to `farRadius` tiles (~2.5 km each way), coarse
    ///   splat. Few big tiles: every Unity Terrain costs CPU each frame (culling, LOD, its draws, again for shadows), so
    ///   the far ring is ~25 tiles, not ~100. The grids line up (1024 = 8 x 128): where a near tile is drawn, the far tile has a Unity Terrain hole,
    ///   so every spot is drawn once (needs HDRP's "Terrain Hole" support, on in the HDRP asset). Far tiles sit
    ///   `farDrop` lower so the seam to the finer ring is a tiny step, never a gap.
    ///
    /// Tiles are filled from the field on worker threads (a field fork per thread: it keeps per-instance caches),
    /// arrays recycled. A finished tile reaches Unity over two frames (heights + Terrain, then splat), one stage a
    /// frame, near tiles first; each stage is timed (`log`). No PhysX colliders (nothing reads them: ride, crash and
    /// ragdoll ask WorldGround). Floating origin (WorldOrigin): tiles sit at W(godot - GodotSpace.Origin). top_height
    /// (what tyres, feet and the ragdoll touch) reads the near tile drawn there.
    [DefaultExecutionOrder(-300)]
    public sealed class WorldStreamer : MonoBehaviour
    {
        [Tooltip("the world: the same seed gives the same trail and land as Godot")]
        public long seed = 4242;
        [Tooltip("Land Lab knobs (godot/data/land_params.json format), under StreamingAssets; missing = defaults")]
        public string landFile = "World/land_params.json";
        [Header("Route style (1 = as designed)")]
        [Range(0.25f, 2.5f)] public float jumps = 1f;
        [Range(0.5f, 1.5f)] public float twist = 1f;
        [Range(0f, 2f)] public float rolling = 1f;
        [Range(0.5f, 1.7f)] public float grade = 1f;
        [Tooltip("0 any, 1 green hills, 2 rocky mountains, 3 dune sea, 4 red canyons")] [Range(0, 4)] public int biome = 0;
        [Header("Near land")]
        [Tooltip("metres per tile side")] public float tileSize = 128f;
        [Tooltip("height samples per tile side (2^n + 1): 513 over 128 m = 0.25 m (the trail's swept edge profile needs it)")] public int resolution = 513;
        [Tooltip("the trail surface's data per tile side (257 over 128 m = 0.5 m)")] public int roadResolution = 257;
        [Tooltip("splat texels per tile side (256 over 128 m = 0.5 m)")] public int splatResolution = 256;
        [Tooltip("tiles kept each side of the one under the camera (3 = 0.5 m land ~450 m out)")] public int radius = 3;
        [Tooltip("Unity terrain pixel error: lower = finer LOD further out")] public float pixelError = 3f;
        [Header("Far land (to the horizon)")]
        [Tooltip("metres per far tile side (a whole number of near tiles)")] public float farSize = 1024f;
        [Tooltip("height samples per far tile side: 257 over 1024 m = 4 m")] public int farResolution = 257;
        [Tooltip("splat texels per far tile side (256 over 1024 m = 4 m)")] public int farSplat = 256;
        [Tooltip("far tiles kept each side of the one under the camera (2 = ~2.5 km)")] public int farRadius = 2;
        [Tooltip("m the far land sits under the near land (hides the seam)")] public float farDrop = 0.4f;
        public float farPixelError = 6f;
        [Header("Grass + bushes (Megascans: placed by GrassScatter, drawn with LODs by GrassView)")]
        [Tooltip("grow the scanned grass tufts (Runout > Vegetation > Import Megascans; none imported = no grass)")] public bool grass = true;
        [Tooltip("grass cells per near tile side (256 over 128 m = 0.5 m, up to GrassScatter.MAX_PER_CELL tufts each)")] public int grassCells = 256;
        [Tooltip("x the tufts per cell (1 = up to GrassScatter.MAX_PER_CELL on the verge)")] [Range(0f, 2f)] public float grassDensity = 1f;
        [Header("Look")]
        [Tooltip("drawn terrain material (none = HDRP's default Terrain Lit)")] public Material terrainMaterial;
        public TerrainLayer[] layers;
        [Tooltip("the trail surface on near tiles (RoadBake data for Shaders/Terrain/RunoutRoad.hlsl); off = Unity's splat trail")]
        public bool roadSurface = true;
        [Tooltip("near tiles carry the drawn ground's detail (the trail's swept edge profile, grain, potholes)")] public bool drawnDetail = true;
        [Tooltip("print streaming timings (worst main-thread stage)")] public bool log = false;   // (was on: a console line every 40 stages, ~370 a session)

        public const float MIN_Y = -200f, SIZE_Y = 1000f;   // heights stored 0..1 over this range (~1.5 cm steps)
        /// the splat layers, in order (Editor/TerrainLayers.cs builds them in the same order)
        public static readonly string[] LAYERS = { "Grass", "Forest", "TrailPacked", "Gravel", "Rock", "Mud", "Desert", "Tundra" };
        const int GRASS = 0, FOREST = 1, PACKED = 2, GRAVEL = 3, ROCK = 4, MUD = 5, DESERT = 6, TUNDRA = 7;
        const int LAYERS_OLD = 6;   // (a scene still holding the first six: desert ground drawn as gravel, tundra as grass)

        public FieldTables Tables { get; private set; }
        public TrailCourse Course { get; private set; }
        public TerrainField Field { get; private set; }
        public WorldGround Ground { get; private set; }
        public TrailMarking Marking { get; private set; }
        /// what the ride has broken of it (torn tape, stakes knocked over, smashed fence panels) + the colliders it finds there
        public MarkState MarkState { get; private set; }
        /// the plank wall berms on the trail (WorldSetup.BuildWalls; their berm is in the field, this draws the planks)
        public WallView Walls { get; private set; }
        readonly HashSet<(long, long)> _redoMark = new HashSet<(long, long)>();

        sealed class Ring
        {
            public bool far;
            public float size, drop, pixelError;
            public int res, splat, radius, group;
            public readonly Dictionary<Vector2Int, Tile> tiles = new Dictionary<Vector2Int, Tile>();
            public readonly ConcurrentQueue<Tile> done = new ConcurrentQueue<Tile>();
            public readonly Queue<Tile> splatQ = new Queue<Tile>();
            public readonly Queue<Tile> objQ = new Queue<Tile>();   // heights in, Terrain object next
            public Tile uploading;          // its heights going to the GPU a band a frame (a 0.25 m tile at once was ~16 ms)
            public float[,] band;           // (main thread) one band of rows
        }

        sealed class Tile
        {
            public Ring ring;
            public Vector2Int key;          // tile index in absolute Unity xz (no floating origin)
            public Terrain terrain;
            public float[,] heights;        // worker -> stage 1
            public float[,,] alphas;        // worker -> stage 2
            public int stage;               // 0 filling, 1 heights ready, 2 drawn without splat, 3 done
            public TerrainData data;        // stage 1a: heights in, no Terrain yet
            public bool holesDirty;         // far: the near tiles over it changed
            public int upBand;              // heights upload progress (UploadStep)
            public RoadBake road;           // worker -> stage 2: the trail surface's data (near tiles)
            public Texture2D[] roadTex;     // its textures while the tile lives
            public List<RoadRocks.Rock> rocks;   // worker -> stage 2: the stones along the trail (near tiles)
            public GrassView.TilePrep tufts;   // worker -> stage 2: the grass tufts + bushes (GrassScatter), ready to draw
            public MarkBake mark;           // worker -> stage 2: the tape, stakes, fences and flags on it (near tiles)
            public GameObject markGo;       // their mesh while the tile lives
            public bool dropped;            // left the ring before its worker started it (skipped)
        }

        Ring _near, _far;
        /// (tests, HUD) loaded tiles per ring, main-thread stages done, the worst / average stage in ms
        public int NearTiles => _near == null ? 0 : CountMade(_near);
        public int FarTiles => _far == null ? 0 : CountMade(_far);
        public int Stages => _stages;
        public double WorstStageMs => _worstMs;
        public double AvgStageMs => _stages > 0 ? _sumMs / _stages : 0.0;
        static int CountMade(Ring r) { int c = 0; foreach (var t in r.tiles.Values) if (t.terrain != null) c++; return c; }
        readonly ConcurrentDictionary<long, ConcurrentBag<float[,]>> _hPool = new ConcurrentDictionary<long, ConcurrentBag<float[,]>>();
        readonly ConcurrentDictionary<long, ConcurrentBag<float[,,]>> _aPool = new ConcurrentDictionary<long, ConcurrentBag<float[,,]>>();
        ThreadLocal<TerrainField> _forks;
        Transform _root;
        double _worstMs, _sumMs;
        int _stages;
        readonly Dictionary<string, (double worst, double sum, int n)> _parts = new Dictionary<string, (double, double, int)>();
        readonly Stopwatch _psw = new Stopwatch();

        /// time one part of a stage (heights, create, link, splat, holes): the worst and average per part
        void Part(string name)
        {
            double ms = _psw.Elapsed.TotalMilliseconds;
            _parts.TryGetValue(name, out var p);
            _parts[name] = (System.Math.Max(p.worst, ms), p.sum + ms, p.n + 1);
            _psw.Restart();
        }

        /// (tests, logs) each part's worst / average main-thread ms
        public string StageReport
        {
            get
            {
                var sb = new System.Text.StringBuilder();
                foreach (var kv in _parts) sb.Append($"{kv.Key} worst {kv.Value.worst:0.0} avg {kv.Value.sum / System.Math.Max(1, kv.Value.n):0.0} ms ({kv.Value.n}x); ");
                return sb.ToString();
            }
        }

        void Awake()
        {
            if (GetComponent<WorldOrigin>() == null) gameObject.AddComponent<WorldOrigin>();   // big world: floating origin
            if (GetComponent<RoadSurface>() == null) gameObject.AddComponent<RoadSurface>();   // the trail surface's look
            _rocks = GetComponent<RoadRocksView>() ?? gameObject.AddComponent<RoadRocksView>();   // the stones along it
            _marks = GetComponent<MarkingView>() ?? gameObject.AddComponent<MarkingView>();       // tape, stakes, flags
            _grassView = GetComponent<GrassView>() ?? gameObject.AddComponent<GrassView>();   // grass + bushes
            if (grass && !debugNoGrass) _grassView.Load(); else _grassView.show = false;
            RideSetup.Apply(this);   // the world picked in the menu (seed, biome, route style), else the Inspector's
            Load();
        }

        public void Load()
        {
            if (Field != null) return;
            var sw = Stopwatch.StartNew();
            string lp = Path.Combine(Application.streamingAssetsPath, landFile);
            var knobs = LandParams.FromJson(File.Exists(lp) ? File.ReadAllText(lp) : "");
            var style = new Dictionary<string, double> { ["jumps"] = jumps, ["twist"] = twist, ["rolling"] = rolling, ["grade"] = grade, ["biome"] = biome };
            var w = WorldSetup.Build(seed, style, knobs);
            Tables = w.tables;
            Field = w.field;
            Course = w.course;
            Ground = new WorldGround(Field) { drawn = DrawnHeight };
            Ground.rocks = new RockDomes();   // the drawn brink stones / boulders as domes the tyres ride (ApplyRoad / unload)
            Marking = TrailMarking.Plan(Course, Field, tileSize);
            MarkState = new MarkState(Marking, Field) { dirty = (kx, kz) => _redoMark.Add((kx, kz)) };
            Ground.colliders = MarkState.colliders_near;
            Walls = GetComponent<WallView>() ?? gameObject.AddComponent<WallView>();   // the plank wallrides here and there
            Walls.Build(Tables, Field);   // (drawn only: the ride sees their smooth berm in the ground)
            var main = Field;
            _forks = new ThreadLocal<TerrainField>(() => { lock (main) return main.fork(); });
            Debug.Log($"WorldStreamer: world seed {seed} built in {sw.Elapsed.TotalMilliseconds:0} ms ({Course.length / 1000.0:0.0} km of trail, {Tables.route_feats.Count} route features)");
        }

        /// (sim x, sim z, heading) of the trail start, a little way down it
        public (double x, double z, double heading) Spawn() => WorldGround.TrailStart(Tables);
        /// the trail point nearest (x, z), facing down the trail (sim coordinates): the reset spot after a fall
        public (double x, double z, double heading) TrailNear(double x, double z) => WorldGround.TrailNear(Tables, x, z);

        void Start()
        {
            _near = new Ring { size = tileSize, res = resolution, splat = splatResolution, radius = radius, pixelError = pixelError, group = 7 };
            _far = new Ring { far = true, size = farSize, res = farResolution, splat = farSplat, radius = farRadius, drop = farDrop, pixelError = farPixelError, group = 8 };
            _root = new GameObject("World Tiles").transform;
            _root.SetParent(transform, false);
            // the near tiles round the start first, all at once, so the first frame has ground under the bike
            var c = TileOf(_near, FollowAbs());
            var first = new List<Tile>();
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                    first.Add(Want(_near, new Vector2Int(c.x + dx, c.y + dz), queue: false));
            Parallel.ForEach(first, Fill);
            foreach (var t in first) { MakeTerrain(t); ApplySplat(t); }
        }

        /// the camera (or the spawn) in absolute Unity xz: the floating origin taken back out
        Vector3 FollowAbs()
        {
            var cam = Camera.main;
            Vector3 u;
            if (cam != null) u = cam.transform.position;
            else { var s = Spawn(); u = GodotSpace.P(new Vector3((float)s.x, 0f, (float)s.z)); }
            var g = GodotSpace.PInv(u);
            return new Vector3(g.x, g.y, -g.z);
        }

        static Vector2Int TileOf(Ring r, Vector3 abs) => new Vector2Int(Mathf.FloorToInt(abs.x / r.size), Mathf.FloorToInt(abs.z / r.size));

        Tile Want(Ring r, Vector2Int k, bool queue = true)
        {
            if (r.tiles.TryGetValue(k, out var t)) return t;
            t = new Tile { ring = r, key = k };
            r.tiles[k] = t;
            if (queue) { Interlocked.Increment(ref _fillsWaiting); _fillQ.Add((t, r)); StartWorkers(); }
            return t;
        }

        // Tiles are built by a few low-priority threads of our own, not Task.Run: crossing a tile edge at speed asks for
        // 7+ near tiles (+ far ones) at once, each ~0.2-0.5 s of work (road bake, rocks, grass, marking) allocating a lot;
        // on the shared thread pool they all ran together at normal priority and the main thread's frame went 15 -> 50-90
        // ms for several frames in a row while no main-thread stage ran (HitchLog, ride_2026-11-30_00-22-15). Requests
        // come nearest first, so the queue keeps that order.
        readonly BlockingCollection<(Tile t, Ring r)> _fillQ = new BlockingCollection<(Tile, Ring)>();
        Thread[] _workers;
        int _fillsWaiting, _fillsBusy;
        /// (HitchLog) tiles queued / being built on the workers right now
        public int FillsWaiting => _fillsWaiting;
        public int FillsBusy => _fillsBusy;
        [Tooltip("threads building tiles (low priority; more = tiles arrive sooner but the frame has fewer cores)")] public int workerThreads = 3;

        void StartWorkers()
        {
            if (_workers != null) return;
            int n = Mathf.Clamp(workerThreads, 1, System.Math.Max(1, System.Environment.ProcessorCount - 2));
            _workers = new Thread[n];
            for (int i = 0; i < n; i++)
            {
                _workers[i] = new Thread(WorkLoop) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = $"WorldStreamer fill {i}" };
                _workers[i].Start();
            }
        }

        void WorkLoop()
        {
            try
            {
                foreach (var (t, r) in _fillQ.GetConsumingEnumerable())
                {
                    Interlocked.Decrement(ref _fillsWaiting);
                    // dropped while it waited (rode on past): don't build it at all
                    var c = TileOf(r, new Vector3(_followX, 0f, _followZ));
                    if (Mathf.Max(Mathf.Abs(t.key.x - c.x), Mathf.Abs(t.key.y - c.y)) > r.radius + 1) { t.dropped = true; r.done.Enqueue(t); continue; }
                    Interlocked.Increment(ref _fillsBusy);
                    try { Fill(t); }
                    catch (System.Exception e) { t.dropped = true; if (!_fillQ.IsAddingCompleted) Debug.LogException(e); }   // (asked again next frame)
                    finally { Interlocked.Decrement(ref _fillsBusy); }
                    r.done.Enqueue(t);
                }
            }
            catch (System.InvalidOperationException) { }   // (queue closed: OnDestroy)
        }
        volatile float _followX, _followZ;   // (workers) where the camera is, absolute: skip tiles already left behind

        // ------------------------------------------------------------------ workers
        float[,] TakeH(int n) => _hPool.GetOrAdd(n, _ => new ConcurrentBag<float[,]>()).TryTake(out var a) ? a : new float[n, n];
        float[,,] TakeA(int n, int l) => _aPool.GetOrAdd(n * 100 + l, _ => new ConcurrentBag<float[,,]>()).TryTake(out var a) ? a : new float[n, n, l];
        void GiveH(float[,] a) => _hPool.GetOrAdd(a.GetLength(0), _ => new ConcurrentBag<float[,]>()).Add(a);
        void GiveA(float[,,] a) => _aPool.GetOrAdd(a.GetLength(0) * 100 + a.GetLength(2), _ => new ConcurrentBag<float[,,]>()).Add(a);

        /// worker: heights (Unity rows = z, columns = x) and splat weights from the field
        void Fill(Tile t)
        {
            var f = _forks.Value;
            var r = t.ring;
            int n = r.res;
            var h = TakeH(n);
            double step = r.size / (n - 1);
            double ox = t.key.x * (double)r.size, oz = t.key.y * (double)r.size;
            for (int j = 0; j < n; j++)
            {
                double uz = oz + j * step;
                for (int i = 0; i < n; i++)
                {
                    double y = f.height(ox + i * step, -uz) - r.drop;
                    // near tiles: the drawn ground's detail (Godot's fine mesh: the trail's swept edge profile - shoulder, bank
                    // step, grass top, gutter - grain, potholes, rills). Drawn only: the physics rides the smooth field; the tyres
                    // read what's drawn (DrawnHeight), as Godot's tyre fit
                    if (!r.far && drawnDetail) y += f.drawn_detail(ox + i * step, -uz, noFineGrain: true, gridBank: GRID_BANK);
                    h[j, i] = Mathf.Clamp01((float)((y - MIN_Y) / SIZE_Y));
                }
            }
            t.heights = h;
            if (!r.far && grass && !debugNoGrass && _grassView != null && _grassView.Ready)
            {
                var gl = new List<GrassScatter.Tuft>();
                GrassScatter.Bake(f, ox, oz, r.size, grassCells, seed, gl, grassDensity, drawnDetail ? GRID_BANK : 0.0);
                if (gl.Count > 0) t.tufts = _grassView.Prepare(gl);
            }
            bool road = roadSurface && !r.far;
            if (layers != null && (layers.Length == LAYERS.Length || layers.Length == LAYERS_OLD)) t.alphas = Splat(f, r, ox, oz, h, step, road);
            if (road)
            {
                var rb = TakeRoad();
                rb.Bake(f, ox, oz, r.size, roadResolution);
                if (rb.any) t.road = rb; else GiveRoad(rb);
                var rl = new List<RoadRocks.Rock>();
                RoadRocks.Bake(f, ox, oz, r.size, seed, rl, Tables);
                if (rl.Count > 0) t.rocks = rl;
                if (Marking != null)
                {
                    var mb = new MarkBake();
                    mb.Bake(f, Course, Marking, ox, oz, r.size, MarkState);
                    if (mb.Vertices > 0) t.mark = mb;
                }
            }
            t.stage = 1;
        }

        static float Sm(double a, double b, double x) { double t = System.Math.Clamp((x - a) / (b - a), 0.0, 1.0); return (float)(t * t * (3 - 2 * t)); }

        /// the ground layers from the field: the trail's packed core and loose edge (trail()), rock on faces steeper than
        /// ~32-42 deg, mud at the water's edge, then the land by biome (the same TerrainField.biome weights the plants
        /// read, GrassScatter): desert = sandy hardpack with gravel patches, tundra = moss with stony gravel patches,
        /// dry country = grass and gravel, wetlands = more mud in patches, forest floor, grass elsewhere
        float[,,] Splat(TerrainField f, Ring r, double ox, double oz, float[,] hn, double hstep, bool road)
        {
            int n = r.splat, hres = r.res, L = layers.Length;
            var a = TakeA(n, L);
            double step = r.size / n;
            var w = new float[LAYERS.Length];
            for (int j = 0; j < n; j++)
            {
                double uz = oz + (j + 0.5) * step;
                for (int i = 0; i < n; i++)
                {
                    double x = ox + (i + 0.5) * step, z = -uz;
                    int hi = System.Math.Clamp((int)((i + 0.5) * step / hstep), 1, hres - 2), hj = System.Math.Clamp((int)((j + 0.5) * step / hstep), 1, hres - 2);
                    double gx = (hn[hj, hi + 1] - hn[hj, hi - 1]) * SIZE_Y / (2 * hstep), gz = (hn[hj + 1, hi] - hn[hj - 1, hi]) * SIZE_Y / (2 * hstep);
                    double slope = System.Math.Sqrt(gx * gx + gz * gz);
                    double y = hn[hj, hi] * SIZE_Y + MIN_Y + r.drop;
                    f.biome(x, z);
                    System.Array.Clear(w, 0, w.Length);
                    // (with the road surface on, the trail is drawn by the shader per pixel: the splat is the land under it)
                    float trail = road ? 0f : (float)System.Math.Max(f.trail(x, z), f.jump_mask(x, z));
                    float core = Sm(0.55, 0.92, trail);
                    w[PACKED] = core;
                    w[GRAVEL] = (trail - core) * 1.2f;
                    float off = 1f - System.Math.Min(1f, trail);
                    float rock = Sm(0.62, 0.9, slope);
                    // stony patches (~9 m) for the desert / tundra mix, wet patches (~14 m) for the marsh mud
                    float stony = Sm(-0.1, 0.4, f.n(x + 313, z - 877, 1.0 / 9.0));
                    float boggy = Sm(-0.2, 0.3, f.n(x - 1409, z + 251, 1.0 / 14.0));
                    float mud = System.Math.Min(1f, Sm(TerrainField.WATER + 0.9, TerrainField.WATER + 0.15, y) + (0.2f + 0.5f * boggy) * (float)f.b_wet);
                    float desert = Sm(0.45, 0.75, f.b_dry) * (1f - Sm(0.35, 0.6, f.b_cold));
                    float tundra = Sm(0.35, 0.65, f.b_cold);
                    float dry = Sm(0.35, 0.85, f.b_dry);
                    float forest = (float)f.b_forest;
                    w[ROCK] += off * rock;
                    float land = off * (1f - rock);
                    w[MUD] += land * mud;
                    land *= 1f - mud;
                    w[DESERT] += land * desert * (1f - 0.3f * stony);
                    w[GRAVEL] += land * desert * 0.3f * stony;
                    land *= 1f - desert;
                    w[TUNDRA] += land * tundra * (1f - 0.45f * stony);
                    w[GRAVEL] += land * tundra * 0.45f * stony;
                    land *= 1f - tundra;
                    w[GRAVEL] += land * dry * 0.6f;
                    land *= 1f - dry * 0.6f;
                    w[FOREST] += land * forest;
                    w[GRASS] += land * (1f - forest);
                    if (L == LAYERS_OLD) { w[GRAVEL] += w[DESERT]; w[GRASS] += w[TUNDRA]; }
                    float sum = 0f;
                    for (int k = 0; k < L; k++) sum += w[k];
                    for (int k = 0; k < L; k++) a[j, i, k] = sum > 0f ? w[k] / sum : (k == GRASS ? 1f : 0f);
                }
            }
            return a;
        }

        // ------------------------------------------------------------------ main thread
        /// stage 1: the Terrain with its heights, over two frames (MakeData: heights; MakeTerrain: the Terrain object)
        void MakeTerrain(Tile t)
        {
            if (t.data == null || t.upBand <= BANDS) MakeData(t);
            MakeObject(t);
        }

        void MakeData(Tile t)
        {
            while (!UploadStep(t)) { }
        }

        const int BANDS = 4;
        /// m: the trail's bank step / gutter at least this wide in the heights (RunoutRoad.hlsl ROAD_GRID_BANK: the same)
        public const double GRID_BANK = 0.5;

        /// one step of a tile's heights reaching Unity: BANDS bands of rows (SetHeightsDelayLOD), then the LOD rebuild
        /// (SyncHeightmap) as a step of its own; true once the TerrainData is ready
        bool UploadStep(Tile t)
        {
            var r = t.ring;
            _psw.Restart();
            if (t.data == null)
            {
                t.data = new TerrainData { heightmapResolution = r.res };
                t.data.size = new Vector3(r.size, SIZE_Y, r.size);
                t.upBand = 0;
            }
            var td = t.data;
            int n = r.res, rows = (n - 1) / BANDS + 1;
            if (t.upBand < BANDS)
            {
                if (r.band == null || r.band.GetLength(0) != rows || r.band.GetLength(1) != n) r.band = new float[rows, n];
                int y0 = t.upBand * (rows - 1);
                for (int j = 0; j < rows; j++)
                    for (int i = 0; i < n; i++) r.band[j, i] = t.heights[y0 + j, i];
                td.SetHeightsDelayLOD(0, y0, r.band);
                t.upBand++;
                Part(r.far ? "far heights" : "heights");
                return false;
            }
            td.SyncHeightmap();
            Part(r.far ? "far sync" : "sync");
            GiveH(t.heights);
            t.heights = null;
            if (layers != null && layers.Length > 0) td.terrainLayers = layers;
            td.baseMapResolution = 32;   // (never drawn: basemapDistance is past the far ring; keeps it free if Unity bakes one)
            t.upBand = BANDS + 1;
            return true;
        }

        void MakeObject(Tile t)
        {
            var r = t.ring;
            var td = t.data;
            t.data = null;
            _psw.Restart();
            var go = new GameObject($"{(r.far ? "Far" : "Tile")} {t.key.x},{t.key.y}");
            go.transform.SetParent(_root, false);
            go.transform.position = GodotSpace.P(new Vector3(t.key.x * r.size, MIN_Y, -t.key.y * r.size));
            var ter = go.AddComponent<Terrain>();
            ter.terrainData = td;
            ter.drawInstanced = true;
            ter.heightmapPixelError = r.pixelError;
            // no baked basemap for the far ring: Unity renders one from every layer for each new tile (a ~25 ms GPU spike
            // over several frames per far tile); the far tiles draw with the layers like the near ones
            ter.basemapDistance = 100000f;
            ter.groupingID = r.group;
            ter.allowAutoConnect = false;   // (auto-connect re-links every terrain on each change: linked by hand, locally)
            ter.drawTreesAndFoliage = false;
            if (r.far) ter.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.TwoSided;
            if (terrainMaterial != null) ter.materialTemplate = terrainMaterial;
            t.terrain = ter;
            t.stage = t.alphas != null || t.road != null ? 2 : 3;
            Part(r.far ? "far create" : "create");
            if (r.far) t.holesDirty = true;   // (its holes: a stage of their own, next frames)
            else MarkFar(t.key);
            LinkAround(r, t.key);
            Part("link");
        }

        /// the neighbour links of a tile and the 4 round it (only those change when it comes or goes)
        static void LinkAround(Ring r, Vector2Int key)
        {
            Terrain N(Vector2Int k) => r.tiles.TryGetValue(k, out var o) ? o.terrain : null;
            foreach (var d in new[] { Vector2Int.zero, Vector2Int.left, Vector2Int.right, Vector2Int.up, Vector2Int.down })
            {
                var k = key + d;
                var ter = N(k);
                if (ter == null) continue;
                ter.SetNeighbors(N(k + Vector2Int.left), N(k + Vector2Int.up), N(k + Vector2Int.right), N(k + Vector2Int.down));
            }
        }

        /// stage 2: the splat layers
        void ApplySplat(Tile t)
        {
            if (t.alphas != null && t.terrain != null)
            {
                _psw.Restart();
                var td = t.terrain.terrainData;
                td.alphamapResolution = t.ring.splat;
                td.SetAlphamaps(0, 0, t.alphas);
                Part(t.ring.far ? "far splat" : "splat");
                GiveA(t.alphas);
            }
            t.alphas = null;
            if (t.terrain != null) ApplyRoad(t);
            t.stage = 3;
        }

        readonly ConcurrentBag<RoadBake> _roadPool = new ConcurrentBag<RoadBake>();
        RoadBake TakeRoad() => _roadPool.TryTake(out var b) ? b : new RoadBake();
        void GiveRoad(RoadBake b) => _roadPool.Add(b);
        MaterialPropertyBlock _mpb;
        static readonly int RoadA = Shader.PropertyToID("_RoadA"), RoadB = Shader.PropertyToID("_RoadB"),
            RoadC = Shader.PropertyToID("_RoadC"), RoadD = Shader.PropertyToID("_RoadD"), RoadOn = Shader.PropertyToID("_RoadOn"),
            RoadE = Shader.PropertyToID("_RoadE"), RoadF = Shader.PropertyToID("_RoadF");

        /// the trail surface's textures on a near tile (one texel per heightmap vertex: bilinear, clamped, no mips)
        RoadRocksView _rocks;
        MarkingView _marks;

        void ApplyRoad(Tile t)
        {
            if (t.tufts != null && _grassView != null) { _psw.Restart(); _grassView.SetTile(t.key, t.tufts); Part("grass"); }
            t.tufts = null;
            if (t.rocks != null && Ground != null && Ground.rocks != null) Ground.rocks.SetTile(t.key.x, t.key.y, t.rocks, Field);
            if (t.rocks != null && _rocks != null) { _rocks.SetTile(t.key, t.rocks); t.rocks = null; }
            if (t.mark != null && _marks != null && t.terrain != null) { _psw.Restart(); t.markGo = _marks.Make(t.terrain, t.mark, MIN_Y); Part("marking"); }
            t.mark = null;
            var rb = t.road;
            t.road = null;
            _mpb ??= new MaterialPropertyBlock();
            _mpb.Clear();
            if (rb != null)
            {
                _psw.Restart();
                int n = rb.n;
                Texture2D Make(TextureFormat fmt, string name)
                {
                    var tx = new Texture2D(n, n, fmt, false, true) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                    return tx;
                }
                var a = Make(TextureFormat.RGBAFloat, "RoadA"); a.SetPixelData(rb.a, 0); a.Apply(false, true);
                var b = Make(TextureFormat.RGBA32, "RoadB"); b.SetPixelData(rb.b, 0); b.Apply(false, true);
                var c = Make(TextureFormat.RGBA32, "RoadC"); c.SetPixelData(rb.c, 0); c.Apply(false, true);
                var d = Make(TextureFormat.RGBA32, "RoadD"); d.SetPixelData(rb.d, 0); d.Apply(false, true);
                var e = Make(TextureFormat.RGBAFloat, "RoadE"); e.SetPixelData(rb.e, 0); e.Apply(false, true);
                var fp = Make(TextureFormat.RGBAFloat, "RoadF"); fp.SetPixelData(rb.fp, 0); fp.Apply(false, true);
                t.roadTex = new[] { a, b, c, d, e, fp };
                _mpb.SetTexture(RoadE, e); _mpb.SetTexture(RoadF, fp);
                _mpb.SetTexture(RoadA, a); _mpb.SetTexture(RoadB, b); _mpb.SetTexture(RoadC, c); _mpb.SetTexture(RoadD, d);
                _mpb.SetFloat(RoadOn, 1f);
                GiveRoad(rb);
                Part("road");
            }
            else _mpb.SetFloat(RoadOn, 0f);
            t.terrain.SetSplatMaterialPropertyBlock(_mpb);
        }

        static void DropRoad(Tile t)
        {
            if (t.roadTex == null) return;
            foreach (var tx in t.roadTex) if (tx != null) Destroy(tx);
            t.roadTex = null;
        }

        // ------------------------------------------------------------------ grass
        GrassView _grassView;
        /// (perf tests) no grass / bushes at all, whatever the Inspector says
        public static bool debugNoGrass = false;

        /// the far tile under a near tile needs its holes redone
        void MarkFar(Vector2Int nearKey)
        {
            int per = Mathf.RoundToInt(_far.size / _near.size);
            var fk = new Vector2Int(Mathf.FloorToInt((float)nearKey.x / per), Mathf.FloorToInt((float)nearKey.y / per));
            if (_far.tiles.TryGetValue(fk, out var f)) f.holesDirty = true;
        }

        bool[,] _solid;   // (Holes: reused, main thread)

        /// a far tile's holes: open where a near tile is drawn (Unity Terrain holes, one per heightmap cell)
        /// (perf experiments) skip cutting the far ring's holes
        public static bool debugNoHoles = false;

        void Holes(Tile ft)
        {
            if (ft.terrain == null) return;
            if (debugNoHoles) { ft.holesDirty = false; return; }
            ft.holesDirty = false;
            int cells = _far.res - 1, per = Mathf.RoundToInt(_far.size / _near.size), cellsPer = cells / per;
            if (_solid == null || _solid.GetLength(0) != cells) _solid = new bool[cells, cells];
            var solid = _solid;
            for (int j = 0; j < cells; j++) for (int i = 0; i < cells; i++) solid[j, i] = true;
            for (int nz = 0; nz < per; nz++)
                for (int nx = 0; nx < per; nx++)
                {
                    var nk = new Vector2Int(ft.key.x * per + nx, ft.key.y * per + nz);
                    if (!_near.tiles.TryGetValue(nk, out var n) || n.terrain == null) continue;
                    for (int j = nz * cellsPer; j < (nz + 1) * cellsPer; j++)
                        for (int i = nx * cellsPer; i < (nx + 1) * cellsPer; i++) solid[j, i] = false;
                }
            _psw.Restart();
            ft.terrain.terrainData.SetHoles(0, 0, solid);
            Part("holes");
        }

        /// the drawn surface at a sim point (the near tile's own interpolation of what it draws), NaN off the loaded
        /// near tiles. Main thread only (Unity's Terrain API).
        public double DrawnHeight(double x, double z)
        {
            if (_near == null) return double.NaN;
            var k = new Vector2Int(Mathf.FloorToInt((float)(x / _near.size)), Mathf.FloorToInt((float)(-z / _near.size)));
            if (!_near.tiles.TryGetValue(k, out var t) || t.terrain == null) return double.NaN;
            Vector3 u = GodotSpace.P(new Vector3((float)x, 0f, (float)z));
            return t.terrain.SampleHeight(u) + t.terrain.transform.position.y;
        }

        /// tiles whose marking changed (MarkState.dirty: a tape torn, a stake knocked over, a fence smashed) drawn again, here
        /// on the main thread (one tile ~1-9 ms)
        void RedoMarking()
        {
            if (_redoMark.Count == 0 || _near == null) return;
            foreach (var (kx, kz) in _redoMark)
            {
                if (!_near.tiles.TryGetValue(new Vector2Int((int)kx, (int)kz), out var t) || t.terrain == null) continue;
                var mb = new MarkBake();
                mb.Bake(Field, Course, Marking, kx * (double)_near.size, kz * (double)_near.size, _near.size, MarkState);
                if (t.markGo != null) { var mf = t.markGo.GetComponent<MeshFilter>(); if (mf != null) Destroy(mf.sharedMesh); Destroy(t.markGo); }
                t.markGo = mb.Vertices > 0 ? _marks.Make(t.terrain, mb, MIN_Y) : null;
            }
            _redoMark.Clear();
        }

        void Update()
        {
            RedoMarking();
            if (Field == null || _near == null) return;
            long a0 = AllocProbe.Mark();
            Stream();
            AllocProbe.Add("world streaming", a0);
        }

        int _farGap;
        [Tooltip("frames between two far tiles' heights reaching the GPU (a 1024 m tile's upload is a GPU spike)")] public int farEvery = 6;

        void Stream()
        {
            if (_farGap > 0) _farGap--;
            var abs = FollowAbs();
            _followX = abs.x; _followZ = abs.z;
            Request(_near, abs);
            Request(_far, abs);
            // one main-thread stage a frame: near before far, a tile's splat before a new tile
            var sw = Stopwatch.StartNew();
            bool did = Stage(_near) || Stage(_far);
            // a far tile's holes as a stage of their own (one a frame, never with a new tile)
            if (!did)
                foreach (var ft in _far.tiles.Values)
                    if (ft.holesDirty && ft.terrain != null) { Holes(ft); did = true; What("holes", ft.key); break; }
            if (did) Timed(sw.Elapsed.TotalMilliseconds);
            Drop(_near, abs);
            Drop(_far, abs);
        }

        void Request(Ring r, Vector3 abs)
        {
            var c = TileOf(r, abs);
            for (int d = 0; d <= r.radius; d++)   // nearest first
                for (int dz = -d; dz <= d; dz++)
                    for (int dx = -d; dx <= d; dx++)
                        if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) == d)
                            Want(r, new Vector2Int(c.x + dx, c.y + dz));
        }

        bool Stage(Ring r)
        {
            while (r.splatQ.Count > 0)
            {
                var s = r.splatQ.Dequeue();
                if (s.terrain != null) { ApplySplat(s); What(r.far ? "far splat" : "near splat", s.key); return true; }
            }
            if (r.objQ.Count > 0)
            {
                var o = r.objQ.Dequeue();
                if (r.tiles.TryGetValue(o.key, out var cur0) && cur0 == o)
                {
                    MakeObject(o);
                    if (o.stage == 2) r.splatQ.Enqueue(o);
                    What(r.far ? "far object" : "near object", o.key);
                    return true;
                }
                if (o.data != null) { Destroy(o.data); o.data = null; }
            }
            // a tile's heights on their way up (a band a frame, then the LOD rebuild)
            if (r.uploading != null)
            {
                var u = r.uploading;
                if (!r.tiles.TryGetValue(u.key, out var cu) || cu != u)
                {
                    r.uploading = null;
                    if (u.data != null) { Destroy(u.data); u.data = null; }
                    Recycle(u);
                    return false;
                }
                bool ready = UploadStep(u);
                What(r.far ? "far heights" : "near heights", u.key);
                if (ready) { r.uploading = null; r.objQ.Enqueue(u); if (r.far) _farGap = farEvery; }
                return true;
            }
            if (r.far && _farGap > 0) return false;   // far heights spaced out (each is a GPU upload spike)
            while (r.done.TryDequeue(out var t))
            {
                if (!r.tiles.TryGetValue(t.key, out var cur) || cur != t) { Recycle(t); continue; }   // dropped meanwhile
                if (t.dropped) { r.tiles.Remove(t.key); Recycle(t); continue; }   // left behind before it was built
                r.uploading = t;
                UploadStep(t);
                What(r.far ? "far heights" : "near heights", t.key);
                return true;
            }
            return false;
        }

        void Drop(Ring r, Vector3 abs)
        {
            var c = TileOf(r, abs);
            List<Vector2Int> drop = null;
            foreach (var kv in r.tiles)
            {
                var k = kv.Key;
                if (Mathf.Max(Mathf.Abs(k.x - c.x), Mathf.Abs(k.y - c.y)) > r.radius + 1 && kv.Value.stage >= 2)
                    (drop ??= new List<Vector2Int>()).Add(k);
            }
            if (drop == null) return;
            foreach (var k in drop)
            {
                var o = r.tiles[k];
                r.tiles.Remove(k);
                if (o.terrain != null) { Destroy(o.terrain.terrainData); Destroy(o.terrain.gameObject); o.terrain = null; }
                DropRoad(o);
                if (!r.far && _rocks != null) _rocks.RemoveTile(k);
                if (!r.far && _grassView != null) _grassView.RemoveTile(k);
                if (!r.far && Ground != null && Ground.rocks != null) Ground.rocks.RemoveTile(k.x, k.y);
                Recycle(o);
                if (!r.far) MarkFar(k);
                LinkAround(r, k);
            }
        }

        void Recycle(Tile t)
        {
            if (t.heights != null) { GiveH(t.heights); t.heights = null; }
            if (t.alphas != null) { GiveA(t.alphas); t.alphas = null; }
            if (t.road != null) { GiveRoad(t.road); t.road = null; }
            t.rocks = null;
            t.tufts = null;
            t.mark = null;
        }

        string _whatKind = "";
        Vector2Int _whatKey;
        void What(string kind, Vector2Int key) { _whatKind = kind; _whatKey = key; }
        /// (HitchLog) the last main-thread stage: the frame it ran in, what it was, how long
        public (int frame, string kind, double ms) LastStage
        {
            get { if (_histN == 0) return (-1, "", 0); var h = _hist[(_histN - 1) % _hist.Length]; return (h.frame, h.kind, h.ms); }
        }
        /// (tests, logs) every stage over SLOW_MS: what it was, when, how many tiles there were
        public readonly List<string> SlowStages = new List<string>();
        const double SLOW_MS = 10.0;

        readonly (int frame, string kind, Vector2Int key, double ms)[] _hist = new (int, string, Vector2Int, double)[64];
        int _histN;

        /// (tests) the stages run in frames f0..f1 (what, ms), "" if none
        public string StagesIn(int f0, int f1)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < System.Math.Min(_histN, _hist.Length); i++)
            {
                var h = _hist[(_histN - 1 - i) % _hist.Length];
                if (h.frame < f0) break;
                if (h.frame <= f1) sb.Insert(0, $"[f{h.frame} {h.kind} {h.key} {h.ms:0.0}] ");
            }
            return sb.ToString();
        }

        void Timed(double ms)
        {
            _hist[_histN++ % _hist.Length] = (Time.frameCount, _whatKind, _whatKey, ms);
            if (ms > SLOW_MS && SlowStages.Count < 20)
                SlowStages.Add($"{ms:0.0} ms {_whatKind} {_whatKey} (stage {_stages}, frame {Time.frameCount}, near {_near.tiles.Count} / far {_far.tiles.Count})");
            _stages++;
            _sumMs += ms;
            if (ms > _worstMs) _worstMs = ms;
            if (log && _stages % 40 == 0)
                Debug.Log($"WorldStreamer: {_stages} stages, avg {_sumMs / _stages:0.0} ms, worst {_worstMs:0.0} ms, near {_near.tiles.Count} / far {_far.tiles.Count} tiles | {StageReport}");
        }

        void OnDestroy()
        {
            foreach (var r in new[] { _near, _far })
                if (r != null)
                    foreach (var t in r.tiles.Values)
                    {
                        if (t.terrain != null) Destroy(t.terrain.terrainData);
                        DropRoad(t);
                    }
            _fillQ.CompleteAdding();
            _forks?.Dispose();
        }
    }
}
