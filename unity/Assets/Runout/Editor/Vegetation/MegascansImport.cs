using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.EditorTools
{
    /// Megascans downloads (Fab) -> HDRP materials + one LOD-grouped prefab per variant.
    ///
    /// Pipeline (the Unity side of godot/tools/make_scan_plants.py + pack_scan_plant_textures.py):
    ///   1. unzip each download into unity/MegascansSrc/<asset>/ (outside Assets: Unity never imports the raw maps)
    ///   2. python unity/Tools/pack_megascans.py unity/MegascansSrc unity/Assets/Runout/Art/Megascans
    ///      (HDRP texture layout + the meshes, see that script)
    ///   3. menu Runout > Vegetation > Import Megascans (or -executeMethod Runout.EditorTools.MegascansImport.Run)
    /// Output per asset, in Art/Megascans/<asset>/: <asset>.mat (+ <asset>_Billboard.mat), and
    /// Art/Megascans/_Prefabs/<asset>_<Var>.prefab; surface-only downloads (moss, gravel...) get a material and a
    /// TerrainLayer. Everything there is gitignored (Fab licence: ship it in the game, never redistribute the files).
    /// Re-runnable: materials / prefabs are rebuilt in place (their GUIDs stay).
    public static class MegascansImport
    {
        public const string Root = "Assets/Runout/Art/Megascans";
        public const string PrefabDir = Root + "/_Prefabs";
        const string FoliageProfile = "FoliageDiffusionProfile";

        /// what an asset is, from its name (Godot's ScanPlants families)
        public enum Kind { Grass, Shrub, Cactus, Rock, Stump, GroundPatch, Surface, Tree }

        public static Kind KindOf(string asset)
        {
            string a = asset.ToLowerInvariant();
            if (a.Contains("ground")) return a.Contains("icelandic") ? Kind.Surface : Kind.GroundPatch;
            if (a.Contains("rock") || a.Contains("boulder") || a.Contains("stone")) return Kind.Rock;
            if (a.Contains("moss") || a.Contains("gravel")) return Kind.Surface;
            if (a.Contains("grass")) return Kind.Grass;
            if (a.Contains("cactus")) return Kind.Cactus;
            if (a.Contains("stump")) return Kind.Stump;
            return Kind.Shrub;
        }

        [MenuItem("Runout/Vegetation/Import Megascans")]
        public static void Run()
        {
            if (!AssetDatabase.IsValidFolder(Root)) { Debug.LogError("MEGASCANS no " + Root + ": run unity/Tools/pack_megascans.py first"); return; }
            // only what pack_megascans.py made (a col.png): the land's own terrain layers live here too (Grass, Forest,
            // Mud...: Editor/TerrainLayers.cs) and must keep their import settings
            var assets = AssetDatabase.GetSubFolders(Root).Where(f => !Path.GetFileName(f).StartsWith("_") && File.Exists(f + "/col.png")).ToList();
            SetImporters(assets);
            if (!AssetDatabase.IsValidFolder(PrefabDir)) AssetDatabase.CreateFolder(Root, "_Prefabs");
            int prefabs = 0;
            _made.Clear(); _grass.Clear(); _bushes.Clear();
            foreach (var dir in assets)
            {
                try { prefabs += ImportAsset(dir); }
                catch (Exception e) { Debug.LogError("MEGASCANS " + dir + ": " + e); }
            }
            WriteSet();
            AssetDatabase.SaveAssets();
            Debug.Log($"MEGASCANS done: {assets.Count} assets, {prefabs} prefabs, {_grass.Count} grass + {_bushes.Count} bush plants");
        }

        static readonly List<string> _made = new List<string>();
        static readonly List<Runout.Game.Vegetation.ScanPlantSet.Plant> _grass = new List<Runout.Game.Vegetation.ScanPlantSet.Plant>(),
            _bushes = new List<Runout.Game.Vegetation.ScanPlantSet.Plant>();

        /// the runtime list (Resources: the world loads it; gitignored with the scans)
        static void WriteSet()
        {
            string dir = PrefabDir + "/Resources";
            if (!AssetDatabase.IsValidFolder(dir)) AssetDatabase.CreateFolder(PrefabDir, "Resources");
            string path = dir + "/" + Runout.Game.Vegetation.ScanPlantSet.PATH + ".asset";
            var set = AssetDatabase.LoadAssetAtPath<Runout.Game.Vegetation.ScanPlantSet>(path);
            if (set == null) { set = ScriptableObject.CreateInstance<Runout.Game.Vegetation.ScanPlantSet>(); AssetDatabase.CreateAsset(set, path); }
            set.prefabs = _made.Select(AssetDatabase.LoadAssetAtPath<GameObject>).Where(g => g != null).ToArray();
            set.grass = _grass.ToArray();
            set.bushes = _bushes.ToArray();
            EditorUtility.SetDirty(set);
        }

        // ---------------------------------------------------------------- import settings

        static void SetImporters(List<string> assets)
        {
            var changed = new List<AssetImporter>();
            foreach (var dir in assets)
            {
                foreach (var path in Directory.GetFiles(dir).Select(p => p.Replace('\\', '/')))
                {
                    var imp = AssetImporter.GetAtPath(path);
                    if (imp is TextureImporter ti && SetTexture(ti, Path.GetFileNameWithoutExtension(path))) changed.Add(ti);
                    else if (imp is ModelImporter mi && SetModel(mi)) changed.Add(mi);
                }
            }
            if (changed.Count == 0) return;
            AssetDatabase.StartAssetEditing();
            try { foreach (var i in changed) i.SaveAndReimport(); }
            finally { AssetDatabase.StopAssetEditing(); }
            Debug.Log("MEGASCANS reimported " + changed.Count + " files with new settings");
        }

        static bool SetTexture(TextureImporter ti, string name)
        {
            bool normal = name.EndsWith("nrm");
            bool colour = name.EndsWith("col");
            var want = new { type = normal ? TextureImporterType.NormalMap : TextureImporterType.Default, srgb = colour };
            bool dirty = ti.textureType != want.type || ti.sRGBTexture != want.srgb || ti.maxTextureSize != 2048
                         || ti.textureCompression != TextureImporterCompression.CompressedHQ || !ti.mipmapEnabled
                         || (colour && !ti.mipMapsPreserveCoverage);
            if (!dirty) return false;
            ti.textureType = want.type;
            ti.sRGBTexture = want.srgb;
            ti.maxTextureSize = 2048;
            ti.textureCompression = TextureImporterCompression.CompressedHQ;
            ti.mipmapEnabled = true;
            ti.alphaSource = colour ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
            if (colour)
            {
                // leaves / grass are alpha-tested: keep their coverage in the small mips (no thinning out with distance)
                ti.alphaIsTransparency = true;
                ti.mipMapsPreserveCoverage = true;
                ti.alphaTestReferenceValue = 0.5f;
            }
            return true;
        }

        static bool SetModel(ModelImporter mi)
        {
            if (mi.materialImportMode == ModelImporterMaterialImportMode.None && !mi.importAnimation && !mi.importCameras
                && !mi.importLights) return false;
            mi.materialImportMode = ModelImporterMaterialImportMode.None;
            mi.importAnimation = false;
            mi.importCameras = false;
            mi.importLights = false;
            mi.importBlendShapes = false;
            mi.animationType = ModelImporterAnimationType.None;
            return true;
        }

        // ---------------------------------------------------------------- one download

        static int ImportAsset(string dir)
        {
            string asset = Path.GetFileName(dir);
            var kind = KindOf(asset);
            Texture2D T(string n) => AssetDatabase.LoadAssetAtPath<Texture2D>($"{dir}/{n}.png");
            var col = T("col");
            if (col == null) { Debug.LogWarning("MEGASCANS skip " + asset + ": no col.png"); return 0; }
            bool foliage = kind == Kind.Grass || kind == Kind.Shrub;
            var main = MakeMaterial($"{dir}/{asset}.mat", col, T("nrm"), T("mask"), T("thick"), foliage, kind == Kind.Grass);
            Material bill = null;
            if (T("bcol") != null)
                bill = MakeMaterial($"{dir}/{asset}_Billboard.mat", T("bcol"), T("bnrm"), null, T("bthick"), true, kind == Kind.Grass);

            if (kind == Kind.Surface)
            {
                MakeTerrainLayer($"{dir}/{asset}.terrainlayer", col, T("nrm"), T("mask"));
                Debug.Log($"MEGASCANS {asset} surface: material + terrain layer");
                return 0;
            }

            // every mesh of every model file in the folder, sorted into (variant, lod)
            var parts = new List<Part>();
            foreach (var path in Directory.GetFiles(dir).Select(p => p.Replace('\\', '/'))
                         .Where(p => Regex.IsMatch(p, @"\.(fbx|gltf|glb)$", RegexOptions.IgnoreCase)))
            {
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (model == null) { Debug.LogWarning("MEGASCANS can't load " + path); continue; }
                foreach (var mf in model.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh == null) continue;
                    var r = mf.GetComponent<Renderer>();
                    string names = Path.GetFileNameWithoutExtension(path) + "/" + PathTo(mf.transform);
                    string mat = r != null && r.sharedMaterial != null ? r.sharedMaterial.name : "";
                    parts.Add(new Part
                    {
                        mesh = mf.sharedMesh,
                        // the whole path from the asset root down, the root included: glTFast folds a single scaled root
                        // node (the cm -> m 0.01 of the UE packs) into the asset root's own transform
                        local = mf.transform.localToWorldMatrix,
                        variant = Match(names, @"Var([A-Z])\b|Var([A-Z])_", "A"),
                        lod = int.Parse(Match(names, @"LOD(\d)", "0")),
                        billboard = mat.IndexOf("Billboard", StringComparison.OrdinalIgnoreCase) >= 0,
                    });
                }
            }
            if (parts.Count == 0) { Debug.LogWarning("MEGASCANS " + asset + ": no meshes"); return 0; }
            // the classic FBX packs' last LOD (LOD3) is the billboard: a few camera-facing cards
            if (bill != null && !parts.Any(p => p.billboard))
            {
                int top = parts.Max(p => p.lod);
                if (top >= 3) foreach (var p in parts) if (p.lod == top) p.billboard = true;
            }

            int made = 0;
            foreach (var g in parts.GroupBy(p => p.variant).OrderBy(g => g.Key))
            {
                MakePrefab($"{PrefabDir}/{asset}_{g.Key}.prefab", asset, kind, g.ToList(), main, bill);
                _made.Add($"{PrefabDir}/{asset}_{g.Key}.prefab");
                if (kind == Kind.Grass) _grass.Add(MakePlant(dir, $"{asset}_{g.Key}", g.ToList(), main, bill));
                else if (kind == Kind.Shrub || kind == Kind.Cactus) _bushes.Add(MakePlant(dir, $"{asset}_{g.Key}", g.ToList(), main, bill));   // (cacti grow as desert bushes: GrassView's families)
                made++;
            }
            Debug.Log($"MEGASCANS {asset} ({kind}): {made} variants, LODs {string.Join(",", parts.Select(p => p.lod).Distinct().OrderBy(x => x))}" +
                      (bill != null ? ", billboard" : ""));
            return made;
        }

        class Part
        {
            public Mesh mesh;
            public Matrix4x4 local;
            public string variant;
            public int lod;
            public bool billboard;
        }

        static string PathTo(Transform t)
        {
            var s = t.name;
            for (var p = t.parent; p != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

        static string Match(string s, string pattern, string none)
        {
            var m = Regex.Match(s, pattern);
            if (!m.Success) return none;
            for (int i = m.Groups.Count - 1; i >= 1; i--) if (m.Groups[i].Success) return m.Groups[i].Value;
            return none;
        }

        // ---------------------------------------------------------------- materials

        static Material MakeMaterial(string path, Texture2D col, Texture2D nrm, Texture2D mask, Texture2D thick,
                                     bool cutout, bool grass)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                // saved first: HDRP's diffusion-profile setter needs the material to be an asset already
                mat = new Material(Shader.Find("HDRP/Lit"));
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.SetTexture("_BaseColorMap", col);
            mat.SetColor("_BaseColor", Color.white);
            mat.SetTexture("_NormalMap", nrm);
            mat.SetFloat("_NormalScale", 1f);
            mat.SetTexture("_MaskMap", mask);
            mat.SetFloat("_Metallic", 0f);
            mat.SetFloat("_Smoothness", mask != null ? 1f : 0.25f);
            mat.SetFloat("_SmoothnessRemapMin", 0f);
            mat.SetFloat("_SmoothnessRemapMax", 1f);
            mat.SetFloat("_AORemapMin", 0f);
            mat.SetFloat("_AORemapMax", 1f);
            HDMaterial.SetAlphaClipping(mat, cutout);
            HDMaterial.SetAlphaCutoff(mat, grass ? 0.4f : 0.5f);
            mat.SetFloat("_DoubleSidedEnable", cutout ? 1f : 0f);
            mat.SetFloat("_DoubleSidedNormalMode", 0f); // flip: the back of a leaf card is lit as its own side
            if (thick != null)
            {
                // leaves / grass let light through: HDRP's translucent Lit + its foliage diffusion profile
                mat.SetMaterialType(MaterialId.LitTranslucent);
                var profile = FindFoliageProfile();
                if (profile != null) HDMaterial.SetDiffusionProfile(mat, profile);
                mat.SetTexture("_ThicknessMap", thick);
                mat.SetVector("_ThicknessRemap", new Vector4(0f, 1f, 0f, 0f));
            }
            else mat.SetMaterialType(MaterialId.LitStandard);
            mat.enableInstancing = true;
            HDMaterial.ValidateMaterial(mat);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        static DiffusionProfileSettings _foliage;

        static DiffusionProfileSettings FindFoliageProfile()
        {
            if (_foliage != null) return _foliage;
            foreach (var g in AssetDatabase.FindAssets(FoliageProfile + " t:DiffusionProfileSettings"))
            {
                _foliage = AssetDatabase.LoadAssetAtPath<DiffusionProfileSettings>(AssetDatabase.GUIDToAssetPath(g));
                if (_foliage != null) break;
            }
            if (_foliage == null) Debug.LogWarning("MEGASCANS no " + FoliageProfile + " found: leaves without transmission");
            return _foliage;
        }

        static void MakeTerrainLayer(string path, Texture2D col, Texture2D nrm, Texture2D mask)
        {
            var tl = AssetDatabase.LoadAssetAtPath<TerrainLayer>(path);
            bool fresh = tl == null;
            if (fresh) tl = new TerrainLayer();
            tl.diffuseTexture = col;
            tl.normalMapTexture = nrm;
            tl.maskMapTexture = mask;
            tl.tileSize = new Vector2(2f, 2f); // Megascans surfaces are 2 x 2 m scans
            tl.smoothness = 1f;
            if (fresh) AssetDatabase.CreateAsset(tl, path);
            else EditorUtility.SetDirty(tl);
        }

        // ---------------------------------------------------------------- prefabs

        static void MakePrefab(string path, string asset, Kind kind, List<Part> parts, Material main, Material bill)
        {
            var root = new GameObject(Path.GetFileNameWithoutExtension(path));
            try
            {
                var lods = parts.Where(p => !(p.billboard && bill == null)).GroupBy(p => p.lod).OrderBy(g => g.Key).ToList();
                // variants laid out side by side in one model file: centre each on its own base
                var b0 = Bounds(lods[0]);
                var shift = new Vector3(-b0.center.x, 0f, -b0.center.z);
                if (new Vector2(shift.x, shift.z).magnitude < 0.25f) shift = Vector3.zero;
                bool grass = kind == Kind.Grass;
                var lodArr = new List<LOD>();
                for (int i = 0; i < lods.Count; i++)
                {
                    var go = new GameObject("LOD" + lods[i].Key);
                    go.transform.SetParent(root.transform, false);
                    var rs = new List<Renderer>();
                    foreach (var p in lods[i])
                    {
                        var m = new GameObject(p.mesh.name);
                        m.transform.SetParent(go.transform, false);
                        var mm = Matrix4x4.Translate(shift) * p.local;
                        m.transform.localPosition = mm.GetColumn(3);
                        m.transform.localRotation = mm.rotation;
                        m.transform.localScale = mm.lossyScale;
                        m.AddComponent<MeshFilter>().sharedMesh = p.mesh;
                        var r = m.AddComponent<MeshRenderer>();
                        r.sharedMaterial = p.billboard ? bill : main;
                        // Godot: grass / ground patches cast no shadow; shrubs only near; rocks always
                        r.shadowCastingMode = grass || kind == Kind.GroundPatch || p.billboard || (kind == Kind.Shrub && i > 1)
                            ? ShadowCastingMode.Off : ShadowCastingMode.On;
                        rs.Add(r);
                    }
                    lodArr.Add(new LOD(LodHeight(kind, i, lods.Count), rs.ToArray()));
                }
                if (lodArr.Count > 1 || kind != Kind.GroundPatch)
                {
                    var lg = root.AddComponent<LODGroup>();
                    lg.SetLODs(lodArr.ToArray());
                    lg.fadeMode = LODFadeMode.CrossFade;
                    lg.animateCrossFading = true;
                    lg.RecalculateBounds();
                }
                // rocks and stumps are solid (Godot: dome colliders / stump colliders): collider from the lightest real LOD
                if (kind == Kind.Rock || kind == Kind.Stump || kind == Kind.Cactus)
                {
                    var solid = lods.Last(g => !g.Any(p => p.billboard)).First();
                    var col = root.AddComponent<MeshCollider>();
                    col.sharedMesh = solid.mesh;
                    // collider lives on the root: bake the part's transform into nothing (parts sit at the root's origin)
                    if (solid.local != Matrix4x4.identity || shift != Vector3.zero)
                    {
                        UnityEngine.Object.DestroyImmediate(col);
                        var cgo = new GameObject("Collider");
                        cgo.transform.SetParent(root.transform, false);
                        var mm = Matrix4x4.Translate(shift) * solid.local;
                        cgo.transform.localPosition = mm.GetColumn(3);
                        cgo.transform.localRotation = mm.rotation;
                        cgo.transform.localScale = mm.lossyScale;
                        cgo.AddComponent<MeshCollider>().sharedMesh = solid.mesh;
                    }
                }
                var tag = root.AddComponent<Runout.Game.Vegetation.ScanPlant>();
                tag.asset = asset;
                tag.kind = (Runout.Game.Vegetation.ScanPlant.Kind)(int)kind;
                PrefabUtility.SaveAsPrefabAsset(root, path);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        /// a grass / bush variant for the instanced view (Game/World/GrassView): every LOD baked into ONE mesh in metres,
        /// pivot on the base's centre (variants laid out side by side in one file are centred like the prefabs), finest
        /// first; the billboard LOD last with its own material. Saved as <dir>/<name>_lod<n>.asset (re-runs keep the GUIDs).
        static Runout.Game.Vegetation.ScanPlantSet.Plant MakePlant(string dir, string name, List<Part> parts, Material main, Material bill)
        {
            var plant = new Runout.Game.Vegetation.ScanPlantSet.Plant { name = name };
            var groups = parts.Where(p => !(p.billboard && bill == null)).GroupBy(p => p.lod).OrderBy(g => g.Key).ToList();
            if (groups.Count == 0) return plant;
            var b0 = Bounds(groups[0].Where(p => !p.billboard));
            var shift = new Vector3(-b0.center.x, 0f, -b0.center.z);
            if (new Vector2(shift.x, shift.z).magnitude < 0.25f) shift = Vector3.zero;
            var meshes = new List<Mesh>();
            var mats = new List<Material>();
            int tris = 0;
            var sb = new System.Text.StringBuilder();
            foreach (var g in groups)
            {
                bool bb = g.Any(p => p.billboard);
                if (bb && g.Key != groups.Last().Key) continue;   // (a billboard only as the last step)
                var ci = g.Select(p => new CombineInstance { mesh = p.mesh, transform = Matrix4x4.Translate(shift) * p.local }).ToArray();
                string mpath = $"{dir}/{name}_lod{g.Key}.asset";
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(mpath);
                bool fresh = mesh == null;
                if (fresh) mesh = new Mesh();
                mesh.Clear();
                mesh.indexFormat = IndexFormat.UInt32;
                mesh.CombineMeshes(ci, true, true);
                mesh.name = $"{name}_lod{g.Key}";
                mesh.RecalculateBounds();
                if (fresh) AssetDatabase.CreateAsset(mesh, mpath); else EditorUtility.SetDirty(mesh);
                meshes.Add(mesh);
                mats.Add(bb ? bill : main);
                plant.billboard = bb;
                int t = mesh.triangles.Length / 3;
                if (meshes.Count == 1) tris = t;
                sb.Append($" lod{g.Key}{(bb ? "(bb)" : "")} {t}");
            }
            plant.lods = meshes.ToArray();
            plant.materials = mats.ToArray();
            plant.height = meshes.Count > 0 ? meshes[0].bounds.size.y : 0.5f;
            // (old Unity-terrain-detail meshes / prefabs from the earlier import: gone)
            AssetDatabase.DeleteAsset($"{dir}/{name}_detail.asset");
            AssetDatabase.DeleteAsset($"{PrefabDir}/{name}_Detail.prefab");
            Debug.Log($"MEGASCANS {name} plant: {plant.height:0.00} m tall, tris{sb}");
            return plant;
        }

        static Bounds Bounds(IEnumerable<Part> parts)
        {
            Bounds b = default;
            bool any = false;
            foreach (var p in parts)
            {
                var mb = p.mesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var c = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2f - 1));
                    var w = p.local.MultiplyPoint3x4(c);
                    if (!any) { b = new Bounds(w, Vector3.zero); any = true; } else b.Encapsulate(w);
                }
            }
            return b;
        }

        /// screen-height share where each LOD hands over; the last one culls. Small things go sooner.
        static float LodHeight(Kind kind, int i, int n)
        {
            float first = kind switch
            {
                Kind.Grass => 0.18f,
                Kind.GroundPatch => 0.12f,
                Kind.Shrub => 0.3f,
                _ => 0.4f,
            };
            float cull = kind switch
            {
                Kind.Grass => 0.012f,
                Kind.GroundPatch => 0.01f,
                Kind.Shrub => 0.008f,
                _ => 0.004f,
            };
            if (i == n - 1) return cull;
            float h = first * Mathf.Pow(0.45f, i);
            return Mathf.Max(h, cull * (n - i));
        }
    }
}
