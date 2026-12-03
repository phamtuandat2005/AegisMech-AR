using UnityEditor;
using UnityEngine;

/// Import settings for the Gesture Run minigame art (Resources/GestureRun).
/// Scrolling parallax layers stay plain textures with Repeat wrap (drawn by RawImage.uvRect);
/// everything else becomes a sprite.
public class GestureRunImportRules : AssetPostprocessor
{
    const string Root = "Assets/Resources/GestureRun/";
    static readonly string[] Layers = { "gr_sky", "gr_clouds", "gr_far", "gr_mid", "gr_near", "gr_ground" };

    void OnPreprocessTexture()
    {
        if (!assetPath.StartsWith(Root)) return;
        var ti = (TextureImporter)assetImporter;
        string file = System.IO.Path.GetFileNameWithoutExtension(assetPath);
        bool layer = System.Array.IndexOf(Layers, file) >= 0;

        ti.alphaIsTransparency = true;
        ti.textureCompression = TextureImporterCompression.CompressedHQ;
        ti.mipmapEnabled = layer;
        ti.npotScale = TextureImporterNPOTScale.None;
        if (layer)
        {
            ti.textureType = TextureImporterType.Default;
            ti.wrapModeU = TextureWrapMode.Repeat;
            ti.wrapModeV = TextureWrapMode.Clamp;
            ti.filterMode = FilterMode.Bilinear;
            ti.maxTextureSize = 2048;
        }
        else
        {
            ti.textureType = TextureImporterType.Sprite;
            ti.spriteImportMode = SpriteImportMode.Single;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.maxTextureSize = 1024;
            if (file == "gr_panel") ti.spriteBorder = new Vector4(40, 40, 40, 40);
        }
    }
}
