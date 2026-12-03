// Import rules for the regenerated "Royal Noir" UI kit (Resources/Textures/MedievalUI) and UI fonts.
// 9-slice borders come from UIKit/ui_borders*.json (written by the sprite generator).
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

public class UIKitImportRules : AssetPostprocessor
{
    static Dictionary<string, Vector4> _borders;

    static Dictionary<string, Vector4> Borders
    {
        get
        {
            if (_borders != null) return _borders;
            _borders = new Dictionary<string, Vector4>();
            foreach (var f in new[] { "UIKit/ui_borders.json", "UIKit/ui_borders_hud.json" })
            {
                if (!File.Exists(f)) continue;
                foreach (Match m in Regex.Matches(File.ReadAllText(f), "\"([^\"]+)\"\\s*:\\s*\\[\\s*(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)\\s*\\]"))
                    _borders[m.Groups[1].Value] = new Vector4(int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value), int.Parse(m.Groups[5].Value));
            }
            return _borders;
        }
    }

    void OnPreprocessTexture()
    {
        if (assetPath.Contains("/Textures/ArcaneUI/") && assetPath.Contains("shop_map_") || assetPath.EndsWith("commander_portrait.png") || assetPath.EndsWith("victory_knight.png") || assetPath.EndsWith("profile_vs_ai_round.png") || assetPath.EndsWith("ArcaneUI/profile_avatar_round.png") || assetPath.EndsWith("ArcaneUI/mode_card_gesture.png"))
        {
            var ai = (TextureImporter)assetImporter;
            ai.textureType = TextureImporterType.Sprite;
            ai.spriteImportMode = SpriteImportMode.Single;
            ai.mipmapEnabled = false;
            ai.alphaIsTransparency = true;
            ai.maxTextureSize = 1024;
            ai.textureCompression = TextureImporterCompression.CompressedHQ;
            return;
        }
        if (!assetPath.Contains("/Textures/MedievalUI/")) return;
        var ti = (TextureImporter)assetImporter;
        ti.textureType = TextureImporterType.Sprite;
        ti.spriteImportMode = SpriteImportMode.Single;
        ti.mipmapEnabled = false;
        ti.alphaIsTransparency = true;
        ti.wrapMode = TextureWrapMode.Clamp;
        ti.filterMode = FilterMode.Bilinear;
        ti.maxTextureSize = 2048;
        ti.textureCompression = TextureImporterCompression.CompressedHQ;
        string name = Path.GetFileNameWithoutExtension(assetPath);
        if (Borders.TryGetValue(name, out var b)) ti.spriteBorder = b;
    }

    void OnPreprocessAsset()
    {
        if (assetImporter is TrueTypeFontImporter fi && assetPath.Contains("/Resources/Fonts/"))
        {
            fi.includeFontData = true;
            fi.fontTextureCase = FontTextureCase.Dynamic;
            // Fallbacks for glyphs the font lacks (emoji / symbols used in HUD strings).
            fi.fontNames = new[] { Path.GetFileNameWithoutExtension(assetPath), "Segoe UI Emoji", "Segoe UI Symbol", "Arial Unicode MS", "Arial" };
        }
    }

    [MenuItem("Tools/UI Kit/Reimport UI Sprites")]
    public static void ReimportAll()
    {
        _borders = null;
        AssetDatabase.ImportAsset("Assets/Resources/Textures/MedievalUI", ImportAssetOptions.ImportRecursive | ImportAssetOptions.ForceUpdate);
        AssetDatabase.ImportAsset("Assets/Resources/Fonts", ImportAssetOptions.ImportRecursive | ImportAssetOptions.ForceUpdate);
    }
}
