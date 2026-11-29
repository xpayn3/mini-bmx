using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// What you see out of the garage door (user, 2026-11-29: "a nice random drop of mountains", "a high-quality
    /// landscape from Unity"): a Unity Terrain 6 x 6 km behind the door, a meadow in front of the shed rising into a
    /// random range of mountains (a new one every visit), drawn by HDRP's Terrain Lit with the ride world's own
    /// Megascans ground layers (grass, gravel, rock: Art/Megascans, local only) + snow on the high, gentler ground.
    /// Ridged noise for sharp crests, a slow noise lets valleys / passes through, so the skyline isn't one wall.
    /// The haze is the scene fog. Visual only: nothing rides it.
    static class GarageOutside
    {
        const int RES = 1025;                 // heightmap: ~5.9 m a cell over 6 km
        const float SIZE = 6000f, DEPTH = 6000f, BASE = -60f, HEIGHT = 1100f;
        const float MTN_FROM = 160f, MTN_FULL = 1600f, MTN_H = 620f;

        public static Terrain Build(Transform parent, Vector3 door, int seed, TerrainLayer grass, TerrainLayer gravel, TerrainLayer rock)
        {
            var rng = new System.Random(seed);
            float ox = (float)rng.NextDouble() * 900f, oz = (float)rng.NextDouble() * 900f;
            float tall = 0.8f + (float)rng.NextDouble() * 0.45f;           // how big this range is
            float snowAt = 0.5f + (float)rng.NextDouble() * 0.12f;         // share of the range's height the snow starts at

            var td = new TerrainData { heightmapResolution = RES, alphamapResolution = 1024, baseMapResolution = 1024 };
            td.size = new Vector3(SIZE, HEIGHT, DEPTH);
            // the terrain's corner: the door at the middle of its near edge
            Vector3 corner = new Vector3(door.x - SIZE / 2f, BASE, door.z - DEPTH);
            var h = new float[RES, RES];
            var k01 = new float[RES, RES];
            for (int zi = 0; zi < RES; zi++)
                for (int xi = 0; xi < RES; xi++)
                {
                    float x = corner.x + xi / (float)(RES - 1) * SIZE, z = corner.z + zi / (float)(RES - 1) * DEPTH;
                    float r = Mathf.Sqrt((x - door.x) * (x - door.x) + (z - door.z) * (z - door.z));
                    h[zi, xi] = (Height(x, z, r, ox, oz, tall, out float k) - BASE) / HEIGHT;
                    k01[zi, xi] = k;
                }
            td.SetHeights(0, 0, h);

            // the ground layers: grass low and flat, gravel on the slopes, rock on the steep faces and high up, snow on
            // the high gentler ground (each blended over a band, broken up by a little noise)
            var snow = new TerrainLayer
            {
                diffuseTexture = Flat(new Color(0.9f, 0.92f, 0.95f)),
                tileSize = new Vector2(8f, 8f),
                smoothness = 0.35f,
            };
            if (grass == null) grass = new TerrainLayer { diffuseTexture = Flat(new Color(0.22f, 0.28f, 0.13f)), tileSize = new Vector2(4, 4) };
            if (gravel == null) gravel = new TerrainLayer { diffuseTexture = Flat(new Color(0.42f, 0.39f, 0.34f)), tileSize = new Vector2(4, 4) };
            if (rock == null) rock = new TerrainLayer { diffuseTexture = Flat(new Color(0.36f, 0.35f, 0.33f)), tileSize = new Vector2(6, 6) };
            td.terrainLayers = new[] { grass, gravel, rock, snow };
            int A = td.alphamapResolution;
            var a = new float[A, A, 4];
            for (int zi = 0; zi < A; zi++)
                for (int xi = 0; xi < A; xi++)
                {
                    float u = xi / (float)(A - 1), v = zi / (float)(A - 1);
                    float slope = td.GetSteepness(u, v);                  // degrees
                    float y = td.GetInterpolatedHeight(u, v) + BASE;      // m above the shed floor
                    int hx = Mathf.RoundToInt(u * (RES - 1)), hz = Mathf.RoundToInt(v * (RES - 1));
                    float k = k01[hz, hx];
                    float n = Mathf.PerlinNoise(u * 90f + ox, v * 90f + oz) - 0.5f;
                    float wRock = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(28f, 40f, slope + n * 10f))
                                  + Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(140f, 320f, y + n * 80f)) * 0.8f;
                    float wGravel = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(14f, 26f, slope + n * 8f)) * (1f - Mathf.Clamp01(wRock));
                    float wSnow = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(snowAt - 0.04f, snowAt + 0.06f, k + n * 0.1f))
                                  * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(38f, 52f, slope)));
                    wRock = Mathf.Clamp01(wRock) * (1f - wSnow);
                    wGravel *= 1f - wSnow;
                    float wGrass = Mathf.Max(0f, 1f - wRock - wGravel - wSnow);
                    float sum = wGrass + wGravel + wRock + wSnow;
                    a[zi, xi, 0] = wGrass / sum; a[zi, xi, 1] = wGravel / sum; a[zi, xi, 2] = wRock / sum; a[zi, xi, 3] = wSnow / sum;
                }
            td.SetAlphamaps(0, 0, a);

            var go = Terrain.CreateTerrainGameObject(td);
            go.name = "Outside (mountains)";
            go.transform.SetParent(parent, false);
            go.transform.position = corner;
            var t = go.GetComponent<Terrain>();
            var mat = new Material(Shader.Find("HDRP/TerrainLit")) { name = "Garage Outside", hideFlags = HideFlags.DontSave };
            HDMaterial.ValidateMaterial(mat);
            t.materialTemplate = mat;
            t.drawInstanced = true;
            t.heightmapPixelError = 2f;
            t.basemapDistance = 4000f;   // the layers' detail all the way to the far range
            return t;
        }

        static Texture2D Flat(Color c)
        {
            var tx = new Texture2D(4, 4, TextureFormat.RGBA32, true) { name = "flat" };
            var px = new Color[16];
            for (int i = 0; i < 16; i++) px[i] = c;
            tx.SetPixels(px);
            tx.Apply();
            return tx;
        }

        /// metres above the shed floor; k = how far up the range's possible height this point is (0..1)
        static float Height(float x, float z, float r, float ox, float oz, float tall, out float k)
        {
            // the meadow: gentle, a few cm .. a couple of metres of roll, a step down from the shed floor at the door
            float meadow = (Mathf.PerlinNoise(x / 45f + ox, z / 45f + oz) - 0.5f) * 2.4f * Mathf.Clamp01((r - 5f) / 40f)
                           + (Mathf.PerlinNoise(x / 260f + oz, z / 260f + ox) - 0.5f) * 14f * Mathf.Clamp01((r - 30f) / 200f) - 0.08f;
            // the range: ridged multifractal (crests from |noise|), each octave damped where the ones before are low
            float rid = 0f, amp = 1f, f = 1f / 1100f, sum = 0f, wgt = 1f;
            for (int o = 0; o < 7; o++)
            {
                float n = 1f - Mathf.Abs(Mathf.PerlinNoise(x * f + ox * 3.1f + o * 17.3f, z * f + oz * 2.7f - o * 11.1f) * 2f - 1f);
                n *= n;
                n *= wgt;
                wgt = Mathf.Clamp01(n * 1.6f);
                rid += n * amp;
                sum += amp;
                amp *= 0.5f;
                f *= 2.03f;
            }
            rid /= sum;
            // where the range stands: big slow patches (valleys / passes between the massifs)
            float mass = Mathf.SmoothStep(0.2f, 0.75f, Mathf.PerlinNoise(x / 2800f + ox * 0.3f, z / 2800f + oz * 0.3f));
            float grow = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(MTN_FROM, MTN_FULL, r));
            float full = MTN_H * tall * (0.35f + 0.65f * mass);
            float mtn = full * grow * Mathf.Pow(rid, 1.3f) * 1.6f;
            k = mtn / (MTN_H * tall);
            return meadow + mtn;
        }
    }
}
