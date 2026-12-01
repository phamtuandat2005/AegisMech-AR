using UnityEngine;
using TMPro;

namespace MechChess.UI
{
    /// Shared UI fonts with full Vietnamese coverage (Google Fonts, SIL OFL):
    /// Be Vietnam Pro for UI text, Playfair Display for display titles.
    public static class AegisFonts
    {
        static Font _body, _bold, _title;
        static TMP_FontAsset _tmp;

        static Font Builtin()
        {
            return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        /// Regular UI text (legacy uGUI Text). Bold styles are synthesised from Medium.
        public static Font Body => _body != null ? _body : (_body = Resources.Load<Font>("Fonts/BeVietnamPro-Medium") ?? Builtin());
        public static Font Bold => _bold != null ? _bold : (_bold = Resources.Load<Font>("Fonts/BeVietnamPro-Bold") ?? Body);
        public static Font Title => _title != null ? _title : (_title = Resources.Load<Font>("Fonts/PlayfairDisplay-ExtraBold") ?? Bold);

        /// Dynamic TextMeshPro asset built from Be Vietnam Pro Bold (covers Vietnamese diacritics).
        public static TMP_FontAsset Tmp
        {
            get
            {
                if (_tmp != null) return _tmp;
                var f = Resources.Load<Font>("Fonts/BeVietnamPro-Bold");
                if (f != null)
                {
                    try
                    {
                        _tmp = TMP_FontAsset.CreateFontAsset(f);
                        if (_tmp != null)
                        {
                            _tmp.name = "BeVietnamPro-Bold (Dynamic)";
                            var fallback = TMP_Settings.defaultFontAsset;
                            if (fallback != null)
                            {
                                if (_tmp.fallbackFontAssetTable == null) _tmp.fallbackFontAssetTable = new System.Collections.Generic.List<TMP_FontAsset>();
                                _tmp.fallbackFontAssetTable.Add(fallback);
                            }
                        }
                    }
                    catch (System.Exception e) { Debug.LogWarning("[AegisFonts] TMP font creation failed: " + e.Message); }
                }
                if (_tmp == null) _tmp = TMP_Settings.defaultFontAsset;
                return _tmp;
            }
        }
    }
}
