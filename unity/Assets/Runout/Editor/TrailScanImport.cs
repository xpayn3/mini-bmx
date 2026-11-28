using UnityEditor;

namespace Runout.EditorTools
{
    /// Import rule for the trail scans (Art/Resources/TrailScan, from Godot's assets/textures/trail_scan): they are data,
    /// not colour pictures (col = colour relative to its mean x 0.5 + height in A; nr = normal xy + roughness), so linear,
    /// mipmapped, anisotropic, repeat, high-quality compression (BC7).
    sealed class TrailScanImport : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            string path = assetPath.Replace('\\', '/');
            if (path.Contains("/Resources/RockScan/"))
            {
                // the rock scans (Tools/prep_rock_scans.py): colour sRGB, normal map, HDRP mask map linear
                var tr = (TextureImporter)assetImporter;
                tr.textureType = path.EndsWith("_nrm.png") ? TextureImporterType.NormalMap : TextureImporterType.Default;
                tr.sRGBTexture = path.EndsWith("_col.png");
                tr.mipmapEnabled = true;
                tr.anisoLevel = 4;
                tr.textureCompression = TextureImporterCompression.CompressedHQ;
                return;
            }
            if (path.Contains("/Resources/Flags/"))
            {
                // the checkpoint flag prints (Godot assets/textures/flags: the user's pixel-art designs, 2 x 1024 x 3712):
                // full size, colour, mipmapped
                var tf = (TextureImporter)assetImporter;
                tf.sRGBTexture = true;
                tf.mipmapEnabled = true;
                tf.anisoLevel = 4;
                tf.wrapMode = UnityEngine.TextureWrapMode.Clamp;
                tf.maxTextureSize = 4096;
                tf.textureCompression = TextureImporterCompression.CompressedHQ;
                return;
            }
            if (path.Contains("/Resources/Wood/"))
            {
                // the fence wood (Godot assets/textures/wood_plank = ambientCG Wood049) + the grime scan its paint flakes by
                var tw = (TextureImporter)assetImporter;
                tw.textureType = TextureImporterType.Default;
                tw.sRGBTexture = path.EndsWith("_col.jpg");
                tw.mipmapEnabled = true;
                tw.anisoLevel = 8;
                tw.wrapMode = UnityEngine.TextureWrapMode.Repeat;
                tw.maxTextureSize = 1024;
                tw.textureCompression = TextureImporterCompression.CompressedHQ;
                return;
            }
            if (!path.Contains("/Resources/TrailScan/")) return;
            var ti = (TextureImporter)assetImporter;
            ti.textureType = TextureImporterType.Default;
            ti.sRGBTexture = false;
            ti.mipmapEnabled = true;
            ti.anisoLevel = 8;
            ti.wrapMode = UnityEngine.TextureWrapMode.Repeat;
            ti.filterMode = UnityEngine.FilterMode.Trilinear;
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.textureCompression = TextureImporterCompression.CompressedHQ;
            ti.maxTextureSize = 2048;
        }
    }
}
