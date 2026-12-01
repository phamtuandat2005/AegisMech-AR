// Import rules + helpers for the downloaded Poly Haven arena assets (Assets/Resources/ArenaAssets).
using System.IO;
using UnityEditor;
using UnityEngine;

public class ArenaAssetImportRules : AssetPostprocessor
{
    void OnPreprocessTexture()
    {
        if (!assetPath.Contains("/ArenaAssets/")) return;
        var ti = (TextureImporter)assetImporter;
        string f = Path.GetFileName(assetPath).ToLowerInvariant();

        if (f.EndsWith(".hdr"))
        {
            ti.textureShape = TextureImporterShape.TextureCube;
            ti.generateCubemap = TextureImporterGenerateCubemap.AutoCubemap;
            ti.mipmapEnabled = true;
            ti.maxTextureSize = 2048;
            ti.textureCompression = TextureImporterCompression.CompressedHQ;
            return;
        }

        ti.maxTextureSize = 2048;
        ti.mipmapEnabled = true;
        ti.anisoLevel = 4;
        ti.textureCompression = TextureImporterCompression.CompressedHQ;
        if (f.Contains("_nor_gl")) ti.textureType = TextureImporterType.NormalMap;
        else if (f.Contains("_arm_") || f.Contains("_msao")) ti.sRGBTexture = false;
    }

    /// Converts every Poly Haven ARM map (R=AO, G=Rough, B=Metal) under ArenaAssets/Textures into a
    /// URP-friendly mask "<id>_msao.png": R=Metallic, G=Occlusion, A=Smoothness (1024px).
    [MenuItem("Tools/Arena/Bake ARM -> URP masks")]
    public static void BakeArmMasks()
    {
        string root = "Assets/Resources/ArenaAssets/Textures";
        if (!Directory.Exists(root)) return;
        int n = 0;
        foreach (var arm in Directory.GetFiles(root, "*_arm_*.jpg", SearchOption.AllDirectories))
        {
            string dir = Path.GetDirectoryName(arm);
            string id = Path.GetFileName(dir);
            string outPath = Path.Combine(dir, id + "_msao.png");
            if (File.Exists(outPath)) continue;

            var src = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            src.LoadImage(File.ReadAllBytes(arm));
            int size = Mathf.Min(1024, src.width);
            var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Graphics.Blit(src, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var small = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            small.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            small.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);

            var px = small.GetPixels32();
            for (int i = 0; i < px.Length; i++)
            {
                var c = px[i];
                px[i] = new Color32(c.b, c.r, 0, (byte)(255 - c.g));
            }
            small.SetPixels32(px);
            File.WriteAllBytes(outPath, small.EncodeToPNG());
            Object.DestroyImmediate(src);
            Object.DestroyImmediate(small);
            File.Delete(arm);
            if (File.Exists(arm + ".meta")) File.Delete(arm + ".meta");
            n++;
        }
        AssetDatabase.Refresh();
        Debug.Log("[ArenaAssets] Baked " + n + " URP mask maps.");
    }
}
