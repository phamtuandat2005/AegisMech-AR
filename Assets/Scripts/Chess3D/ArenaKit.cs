using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace MechChess.Chess3D
{
    public enum ArenaTheme { Sakura, Pantheon, Magma, Crystal }

    public static class ArenaThemes
    {
        /// Maps a shop / PlayerPrefs board name (VN or EN) to an arena theme.
        public static ArenaTheme Resolve(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("dung nham") || n.Contains("magma") || n.Contains("địa ngục")) return ArenaTheme.Magma;
            if (n.Contains("pha lê") || n.Contains("crystal") || n.Contains("cực quang") || n.Contains("băng")) return ArenaTheme.Crystal;
            if (n.Contains("hoàng gia")) return ArenaTheme.Sakura;
            if (n.Contains("hy lạp") || n.Contains("classic") || n.Contains("cổ điển") || n.Contains("pantheon") || n.Contains("greek")) return ArenaTheme.Pantheon;
            return ArenaTheme.Sakura;
        }
    }

    /// Shared building blocks for the arenas: PBR materials from the downloaded Poly Haven
    /// textures, HDRI sky + lighting, URP post FX, procedural meshes and particle FX.
    public static class ArenaKit
    {
        public const string Root = "ArenaAssets/";
        static readonly Dictionary<string, Material> MatCache = new Dictionary<string, Material>();
        static readonly Dictionary<string, Texture2D> TexCache = new Dictionary<string, Texture2D>();

        public static bool AssetsAvailable => Resources.Load<Texture2D>(Root + "Textures/marble_01/marble_01_diff_2k") != null;

        // ------------------------------------------------------------------ shaders / materials
        public static Shader Lit => Shader.Find("Universal Render Pipeline/Lit")
                                 ?? Shader.Find("Standard")
                                 ?? Shader.Find("Diffuse")
                                 ?? Shader.Find("Sprites/Default");
        public static Shader Unlit => Shader.Find("Universal Render Pipeline/Unlit")
                                   ?? Shader.Find("Unlit/Texture")
                                   ?? Shader.Find("Sprites/Default");
        public static Shader ParticleUnlit => Shader.Find("Universal Render Pipeline/Particles/Unlit")
                                           ?? Shader.Find("Particles/Standard Unlit")
                                           ?? Shader.Find("Sprites/Default");

        static Texture2D Tex(string path)
        {
            if (TexCache.TryGetValue(path, out var t) && t != null) return t;
            t = Resources.Load<Texture2D>(path);
            TexCache[path] = t;
            return t;
        }

        /// PBR material from a Poly Haven texture set in ArenaAssets/Textures/<id>/.
        public static Material Pbr(string id, Color tint, float tile = 1f, float smoothness = 1f, float metallic = 0f, float normalStrength = 1f)
        {
            string key = id + tint + tile + smoothness + metallic + normalStrength;
            if (MatCache.TryGetValue(key, out var cached) && cached != null) return cached;

            var m = new Material(Lit) { name = "Arena_" + id, enableInstancing = true };
            string b = Root + "Textures/" + id + "/" + id;
            var diff = Tex(b + "_diff_2k");
            var nor = Tex(b + "_nor_gl_2k");
            var mask = Tex(b + "_msao");
            m.SetColor("_BaseColor", tint);
            if (diff != null) m.SetTexture("_BaseMap", diff);
            if (nor != null)
            {
                m.SetTexture("_BumpMap", nor);
                m.SetFloat("_BumpScale", normalStrength);
                m.EnableKeyword("_NORMALMAP");
            }
            if (mask != null)
            {
                m.SetTexture("_MetallicGlossMap", mask);
                m.EnableKeyword("_METALLICSPECGLOSSMAP");
                m.SetTexture("_OcclusionMap", mask);
                m.SetFloat("_OcclusionStrength", 1f);
                m.EnableKeyword("_OCCLUSIONMAP");
            }
            m.SetFloat("_Smoothness", mask != null ? smoothness : smoothness * 0.35f);
            m.SetFloat("_Metallic", metallic);
            m.mainTextureScale = new Vector2(tile, tile);
            MatCache[key] = m;
            return m;
        }

        public static Material Solid(Color c, float smooth = 0.4f, float metal = 0f, Color? emission = null)
        {
            var m = new Material(Lit) { enableInstancing = true };
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Smoothness", smooth);
            m.SetFloat("_Metallic", metal);
            if (emission.HasValue) SetEmission(m, emission.Value);
            return m;
        }

        public static void SetEmission(Material m, Color e, Texture map = null)
        {
            m.EnableKeyword("_EMISSION");
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            m.SetColor("_EmissionColor", e);
            if (map != null) m.SetTexture("_EmissionMap", map);
        }

        /// Transparent URP Lit (glass / ice / crystal).
        public static Material Glass(Color c, Color emission, float smooth = 0.95f)
        {
            var m = new Material(Lit);
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", 0f);
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.renderQueue = (int)RenderQueue.Transparent;
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Smoothness", smooth);
            m.SetFloat("_Metallic", 0.1f);
            SetEmission(m, emission);
            return m;
        }

        /// Unlit particle material; additive for glows/embers, alpha for petals/snow/ash.
        public static Material ParticleMat(Texture2D tex, bool additive, Color tint)
        {
            var m = new Material(ParticleUnlit ?? Shader.Find("Sprites/Default"));
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", additive ? 2f : 0f);
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", additive ? (float)BlendMode.One : (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.renderQueue = (int)RenderQueue.Transparent;
            m.SetTexture("_BaseMap", tex);
            m.SetColor("_BaseColor", tint);
            return m;
        }

        // ------------------------------------------------------------------ generated textures
        static Texture2D _soft, _lava;

        public static Texture2D SoftDot()
        {
            if (_soft != null) return _soft;
            const int s = 64;
            _soft = new Texture2D(s, s, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    float d = Vector2.Distance(new Vector2(x, y), new Vector2(s / 2f, s / 2f)) / (s / 2f);
                    float a = Mathf.Clamp01(1f - d);
                    a = a * a * (3f - 2f * a);
                    _soft.SetPixel(x, y, new Color(1, 1, 1, a));
                }
            _soft.Apply();
            return _soft;
        }

        static float Fbm(float x, float y, int oct)
        {
            float v = 0, a = 0.5f, f = 1;
            for (int i = 0; i < oct; i++) { v += a * Mathf.PerlinNoise(x * f + 17.3f * i, y * f + 9.1f * i); f *= 2.03f; a *= 0.5f; }
            return v;
        }

        /// Tileable-ish molten lava texture (dark crust with bright veins), used as base + emission.
        public static Texture2D LavaTexture()
        {
            if (_lava != null) return _lava;
            const int s = 512;
            _lava = new Texture2D(s, s, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat };
            var crust = new Color(0.05f, 0.015f, 0.01f);
            var red = new Color(0.75f, 0.08f, 0.01f);
            var orange = new Color(1f, 0.42f, 0.04f);
            var yellow = new Color(1f, 0.85f, 0.35f);
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    // sample on a torus so it tiles
                    float ax = x / (float)s * Mathf.PI * 2f, ay = y / (float)s * Mathf.PI * 2f;
                    float nx = Mathf.Cos(ax) * 1.6f + 3f, ny = Mathf.Sin(ax) * 1.6f + 3f;
                    float mx = Mathf.Cos(ay) * 1.6f + 7f, my = Mathf.Sin(ay) * 1.6f + 7f;
                    float w = Fbm(nx + mx * 0.5f, ny + my * 0.5f, 3);
                    float v = Fbm(nx * 1.4f + w * 1.2f + mx, ny * 1.4f + w * 1.2f + my, 4);
                    // thin bright cracks between dark crust plates + a few molten pools
                    float crack = Mathf.Clamp01(1f - Mathf.Abs(v - 0.5f) * 11f);
                    crack = crack * crack;
                    float pool = Mathf.SmoothStep(0.60f, 0.72f, w);
                    float grain = Mathf.PerlinNoise(nx * 9f + mx * 4f, ny * 9f + my * 4f) * 0.08f;
                    float heat = Mathf.Clamp01(Mathf.Max(crack * 0.95f, pool * 0.85f) + grain);
                    Color c = heat < 0.25f ? Color.Lerp(crust, red, heat / 0.25f)
                            : heat < 0.6f ? Color.Lerp(red, orange, (heat - 0.25f) / 0.35f)
                            : Color.Lerp(orange, yellow, (heat - 0.6f) / 0.4f);
                    _lava.SetPixel(x, y, c);
                }
            _lava.Apply(true);
            return _lava;
        }

        public static Material LavaMaterial(float tile, float glow)
        {
            var tex = LavaTexture();
            var m = new Material(Lit);
            m.SetTexture("_BaseMap", tex);
            m.SetColor("_BaseColor", Color.white);
            m.SetFloat("_Smoothness", 0.55f);
            SetEmission(m, Color.white * glow, tex);
            m.mainTextureScale = new Vector2(tile, tile);
            m.SetTextureScale("_EmissionMap", new Vector2(tile, tile));
            return m;
        }

        // ------------------------------------------------------------------ environment
        public struct Env
        {
            public string hdri; public float exposure, rotation; public Color skyTint;
            public float ambient; public Color sunColor; public float sunIntensity; public Vector3 sunEuler;
            public Color fogColor; public float fogDensity;
            public float bloom, bloomThreshold, postExposure, contrast, saturation, vignette;
            public Color colorFilter;
            public Color cloudColor; public bool lavaSea;
        }

        static Texture2D _cloud;
        static Texture2D CloudTexture()
        {
            if (_cloud != null) return _cloud;
            const int s = 256;
            _cloud = new Texture2D(s, s, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat };
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    float ax = x / (float)s * Mathf.PI * 2f, ay = y / (float)s * Mathf.PI * 2f;
                    float v = Fbm(Mathf.Cos(ax) * 1.3f + 5f + Mathf.Cos(ay) * 1.3f, Mathf.Sin(ax) * 1.3f + 5f + Mathf.Sin(ay) * 1.3f, 5);
                    float c = Mathf.SmoothStep(0.25f, 0.75f, v);
                    _cloud.SetPixel(x, y, new Color(0.62f + 0.45f * c, 0.62f + 0.45f * c, 0.66f + 0.42f * c, 1));
                }
            _cloud.Apply(true);
            return _cloud;
        }

        /// Huge sea of clouds (or lava) far below the floating island; hides the empty lower hemisphere of the HDRI.
        static void BuildSea(Transform root, Env e)
        {
            Material m;
            if (e.lavaSea)
            {
                m = LavaMaterial(1f, 1.4f);
            }
            else
            {
                m = new Material(Unlit);
                m.SetTexture("_BaseMap", CloudTexture());
                m.SetColor("_BaseColor", e.cloudColor);
            }
            float texSize = e.lavaSea ? 38f : 110f;
            var go = MeshObject("Sea", root, Ring(0, 600f, 96, texSize), m, new Vector3(0, -45f, 0), false);
            go.GetComponent<MeshRenderer>().receiveShadows = false;
            go.AddComponent<ArenaUVScroll>().speed = e.lavaSea ? new Vector2(0.004f, 0.002f) : new Vector2(0.006f, 0.003f);
        }

        public static void ApplyEnvironment(Transform arenaRoot, Env e)
        {
            var cube = Resources.Load<Cubemap>(Root + "HDRI/" + e.hdri + "_2k");
            var skyShader = Shader.Find("Skybox/Cubemap");
            if (cube != null && skyShader != null)
            {
                var sky = new Material(skyShader) { name = "ArenaSky_" + e.hdri };
                sky.SetTexture("_Tex", cube);
                sky.SetFloat("_Exposure", e.exposure);
                sky.SetFloat("_Rotation", e.rotation);
                sky.SetColor("_Tint", e.skyTint);
                RenderSettings.skybox = sky;
                RenderSettings.ambientMode = AmbientMode.Skybox;
                RenderSettings.ambientIntensity = e.ambient;
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
                RenderSettings.reflectionIntensity = 1f;
            }

            RenderSettings.fog = e.fogDensity > 0f;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = e.fogColor;
            RenderSettings.fogDensity = e.fogDensity;

            var cam = Camera.main;
            if (cam != null)
            {
                cam.clearFlags = CameraClearFlags.Skybox;
                cam.farClipPlane = Mathf.Max(cam.farClipPlane, 700f);
                var data = cam.GetComponent<UniversalAdditionalCameraData>();
                if (data != null) { data.renderPostProcessing = true; data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing; }
            }

            // Re-use the scene's main directional light as the sun (disable any old arena suns).
            Light sun = RenderSettings.sun;
            if (sun == null)
                foreach (var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                    if (l.type == LightType.Directional && !l.transform.IsChildOf(arenaRoot.root)) { sun = l; break; }
            if (sun == null)
            {
                sun = new GameObject("Arena_Sun").AddComponent<Light>();
                sun.type = LightType.Directional;
            }
            sun.gameObject.SetActive(true);
            sun.enabled = true;
            sun.color = e.sunColor;
            sun.intensity = e.sunIntensity;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.85f;
            sun.transform.rotation = Quaternion.Euler(e.sunEuler);
            RenderSettings.sun = sun;

            BuildPostFx(arenaRoot, e);
            BuildSea(arenaRoot, e);
            DynamicGI.UpdateEnvironment();
        }

        static void BuildPostFx(Transform root, Env e)
        {
            var go = new GameObject("Arena_PostFX");
            go.transform.SetParent(root, false);
            var vol = go.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.priority = 50;
            var p = ScriptableObject.CreateInstance<VolumeProfile>();
            vol.sharedProfile = p;

            var tm = p.Add<Tonemapping>(true);
            tm.mode.Override(TonemappingMode.ACES);

            var bl = p.Add<Bloom>(true);
            bl.intensity.Override(e.bloom);
            bl.threshold.Override(e.bloomThreshold);
            bl.scatter.Override(0.72f);
            bl.highQualityFiltering.Override(true);

            var ca = p.Add<ColorAdjustments>(true);
            ca.postExposure.Override(e.postExposure);
            ca.contrast.Override(e.contrast);
            ca.saturation.Override(e.saturation);
            ca.colorFilter.Override(e.colorFilter == default ? Color.white : e.colorFilter);

            var vg = p.Add<Vignette>(true);
            vg.intensity.Override(e.vignette);
            vg.smoothness.Override(0.45f);

            var lgg = p.Add<WhiteBalance>(true);
            lgg.temperature.Override(0f);
        }

        // ------------------------------------------------------------------ models
        public static GameObject Model(string id)
        {
            return Resources.Load<GameObject>(Root + "Models/" + id + "/" + id + "_1k");
        }

        /// Instantiates a downloaded model. size = target largest dimension (meters, world).
        public static GameObject Place(string id, Transform parent, Vector3 pos, float rotY, float size, Color? tint = null, bool groundIt = true)
        {
            var prefab = Model(id);
            if (prefab == null) return null;
            var go = Object.Instantiate(prefab, parent);
            go.name = id;
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.Euler(0, rotY, 0);
            go.transform.localScale = Vector3.one;

            go.transform.localPosition = pos;
            var b = WorldBounds(go);
            float max = Mathf.Max(b.size.x, b.size.y, b.size.z);
            float k = max > 0.0001f ? size / max : 1f;
            go.transform.localScale = Vector3.one * k;
            if (groundIt)
            {
                b = WorldBounds(go);
                float targetY = parent != null ? parent.TransformPoint(pos).y : pos.y;
                go.transform.position += Vector3.up * (targetY - b.min.y);
            }

            foreach (var c in go.GetComponentsInChildren<Collider>(true)) Object.Destroy(c);
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                r.shadowCastingMode = ShadowCastingMode.On;
                r.receiveShadows = true;
                if (tint.HasValue)
                {
                    var mats = r.materials;
                    foreach (var m in mats)
                    {
                        if (m.HasProperty("baseColorFactor")) m.SetColor("baseColorFactor", m.GetColor("baseColorFactor") * tint.Value);
                        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", m.GetColor("_BaseColor") * tint.Value);
                    }
                    r.materials = mats;
                }
            }
            return go;
        }

        /// World-space bounds of all active renderers (handles MeshRenderer and SkinnedMeshRenderer).
        public static Bounds WorldBounds(GameObject go)
        {
            bool first = true; Bounds b = new Bounds(go.transform.position, Vector3.zero);
            foreach (var r in go.GetComponentsInChildren<Renderer>(false))
            {
                if (r is ParticleSystemRenderer) continue;
                Bounds rb;
                if (r is SkinnedMeshRenderer smr && smr.sharedMesh != null)
                {
                    // localBounds is relative to the root bone / transform; transform its corners.
                    var lb = smr.sharedMesh.bounds; var t = smr.transform;
                    rb = new Bounds(t.TransformPoint(lb.center), Vector3.zero);
                    for (int i = 0; i < 8; i++)
                        rb.Encapsulate(t.TransformPoint(lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
                }
                else
                {
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) { rb = r.bounds; }
                    else
                    {
                        var lb = mf.sharedMesh.bounds; var t = r.transform;
                        rb = new Bounds(t.TransformPoint(lb.center), Vector3.zero);
                        for (int i = 0; i < 8; i++)
                            rb.Encapsulate(t.TransformPoint(lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
                    }
                }
                if (first) { b = rb; first = false; } else b.Encapsulate(rb);
            }
            return b;
        }

        // ------------------------------------------------------------------ procedural meshes
        public static GameObject MeshObject(string name, Transform parent, Mesh mesh, Material mat, Vector3 pos, bool shadows = true)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            r.receiveShadows = true;
            return go;
        }

        static float SeamlessNoise(float angle, float y, float freq, float seed)
        {
            float cx = Mathf.Cos(angle) * freq, cz = Mathf.Sin(angle) * freq;
            return (Mathf.PerlinNoise(cx + seed, y * freq + seed * 0.37f) + Mathf.PerlinNoise(cz + seed * 1.7f, y * freq * 1.3f + seed)) - 1f;
        }

        /// Surface of revolution. profile = (radius, y) points from top to bottom.
        /// Hard edges between profile segments; horizontal segments get planar UVs, others cylindrical (world-scaled).
        /// flutes/fluteDepth carve column grooves; noise displaces radially (rocky shapes).
        public static Mesh Lathe(Vector2[] profile, int seg, float texSize, int flutes = 0, float fluteDepth = 0f,
                                 float noise = 0f, float noiseFreq = 1f, int seed = 0, bool smooth = false)
        {
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>();
            float sd = seed * 13.37f;

            System.Func<int, int, Vector3> P = (pi, j) =>
            {
                float a = j / (float)seg * Mathf.PI * 2f;
                float r = profile[pi].x, y = profile[pi].y;
                if (flutes > 0 && r > 0.001f) r -= fluteDepth * Mathf.Pow(0.5f + 0.5f * Mathf.Cos(a * flutes), 2f);
                if (noise > 0 && r > 0.001f) r *= 1f + noise * SeamlessNoise(a, y, noiseFreq, sd);
                return new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r);
            };

            if (smooth)
            {
                float vAcc = 0;
                for (int i = 0; i < profile.Length; i++)
                {
                    if (i > 0) vAcc += Vector2.Distance(profile[i], profile[i - 1]);
                    float rr = Mathf.Max(profile[i].x, 0.5f);
                    int uRep = Mathf.Max(1, Mathf.RoundToInt(2f * Mathf.PI * rr / texSize));
                    for (int j = 0; j <= seg; j++)
                    {
                        v.Add(P(i, j % seg));
                        uv.Add(new Vector2(j / (float)seg * uRep, vAcc / texSize));
                    }
                }
                int row = seg + 1;
                for (int i = 0; i < profile.Length - 1; i++)
                    for (int j = 0; j < seg; j++)
                    {
                        int a0 = i * row + j, a1 = a0 + 1, b0 = a0 + row, b1 = b0 + 1;
                        tri.Add(a0); tri.Add(a1); tri.Add(b0);
                        tri.Add(a1); tri.Add(b1); tri.Add(b0);
                    }
            }
            else
            {
                for (int i = 0; i < profile.Length - 1; i++)
                {
                    Vector2 p0 = profile[i], p1 = profile[i + 1];
                    bool horizontal = Mathf.Abs(p1.y - p0.y) < 0.15f * Mathf.Abs(p1.x - p0.x);
                    float rr = Mathf.Max((p0.x + p1.x) * 0.5f, 0.3f);
                    int uRep = Mathf.Max(1, Mathf.RoundToInt(2f * Mathf.PI * rr / texSize));
                    float len = Vector2.Distance(p0, p1);
                    int baseIdx = v.Count;
                    for (int j = 0; j <= seg; j++)
                    {
                        var a = P(i, j % seg); var b = P(i + 1, j % seg);
                        v.Add(a); v.Add(b);
                        if (horizontal)
                        {
                            uv.Add(new Vector2(a.x, a.z) / texSize); uv.Add(new Vector2(b.x, b.z) / texSize);
                        }
                        else
                        {
                            float u = j / (float)seg * uRep;
                            uv.Add(new Vector2(u, p0.y / texSize)); uv.Add(new Vector2(u, (p0.y - len) / texSize));
                        }
                    }
                    for (int j = 0; j < seg; j++)
                    {
                        int a0 = baseIdx + j * 2, b0 = a0 + 1, a1 = a0 + 2, b1 = a0 + 3;
                        tri.Add(a0); tri.Add(a1); tri.Add(b0);
                        tri.Add(a1); tri.Add(b1); tri.Add(b0);
                    }
                }
            }

            var m = new Mesh { indexFormat = IndexFormat.UInt32 };
            m.SetVertices(v); m.SetUVs(0, uv); m.SetTriangles(tri, 0);
            m.RecalculateNormals();
            FixSeamNormals(m, seg, smooth ? profile.Length : (profile.Length - 1) * 2, smooth);
            m.RecalculateTangents();
            m.RecalculateBounds();
            return m;
        }

        static void FixSeamNormals(Mesh m, int seg, int rows, bool smooth)
        {
            var n = m.normals;
            if (smooth)
            {
                int row = seg + 1;
                for (int i = 0; i < rows; i++)
                {
                    int a = i * row, b = i * row + seg;
                    var avg = (n[a] + n[b]).normalized; n[a] = avg; n[b] = avg;
                }
            }
            else
            {
                int strips = rows / 2;
                for (int s = 0; s < strips; s++)
                {
                    int baseIdx = s * (seg + 1) * 2;
                    for (int k = 0; k < 2; k++)
                    {
                        int a = baseIdx + k, b = baseIdx + seg * 2 + k;
                        var avg = (n[a] + n[b]).normalized; n[a] = avg; n[b] = avg;
                    }
                }
            }
            m.normals = n;
        }

        /// Flat disc / annulus at y=0 with planar UVs (for ground surfaces, lava rivers, rune rings).
        public static Mesh Ring(float inner, float outer, int seg, float texSize, float edgeNoise = 0f, int seed = 0)
        {
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>();
            int rings = inner <= 0.001f ? 1 : 0;
            if (rings == 1) { v.Add(Vector3.zero); uv.Add(Vector2.zero); }
            for (int j = 0; j <= seg; j++)
            {
                float a = j / (float)seg * Mathf.PI * 2f;
                float no = 1f + edgeNoise * SeamlessNoise(a, 0, 2.2f, seed);
                var pIn = new Vector3(Mathf.Cos(a) * inner, 0, Mathf.Sin(a) * inner);
                var pOut = new Vector3(Mathf.Cos(a) * outer * no, 0, Mathf.Sin(a) * outer * no);
                if (rings == 0) { v.Add(pIn); uv.Add(new Vector2(pIn.x, pIn.z) / texSize); }
                v.Add(pOut); uv.Add(new Vector2(pOut.x, pOut.z) / texSize);
            }
            if (rings == 1)
                for (int j = 0; j < seg; j++) { tri.Add(0); tri.Add(j + 2); tri.Add(j + 1); }
            else
                for (int j = 0; j < seg; j++)
                {
                    int a0 = j * 2, b0 = a0 + 1, a1 = a0 + 2, b1 = a0 + 3;
                    tri.Add(a0); tri.Add(a1); tri.Add(b0); tri.Add(a1); tri.Add(b1); tri.Add(b0);
                }
            var m = new Mesh { indexFormat = IndexFormat.UInt32 };
            m.SetVertices(v); m.SetUVs(0, uv); m.SetTriangles(tri, 0);
            m.RecalculateNormals(); m.RecalculateTangents(); m.RecalculateBounds();
            return m;
        }

        /// Faceted crystal: n-sided prism with pointed tip (flat shaded).
        public static Mesh Crystal(int sides, float radius, float height, float tip, int seed)
        {
            var rnd = new System.Random(seed);
            var ring0 = new Vector3[sides]; var ring1 = new Vector3[sides];
            for (int i = 0; i < sides; i++)
            {
                float a = i / (float)sides * Mathf.PI * 2f + (float)rnd.NextDouble() * 0.25f;
                float r = radius * (0.8f + (float)rnd.NextDouble() * 0.35f);
                ring0[i] = new Vector3(Mathf.Cos(a) * r, -0.2f, Mathf.Sin(a) * r);
                ring1[i] = new Vector3(Mathf.Cos(a) * r * 0.92f, height, Mathf.Sin(a) * r * 0.92f);
            }
            var apex = new Vector3((float)(rnd.NextDouble() - 0.5) * radius * 0.4f, height + tip, (float)(rnd.NextDouble() - 0.5) * radius * 0.4f);
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>();
            System.Action<Vector3, Vector3, Vector3> T = (a, b, c) =>
            {
                int k = v.Count; v.Add(a); v.Add(b); v.Add(c);
                uv.Add(new Vector2(0, a.y)); uv.Add(new Vector2(1, b.y)); uv.Add(new Vector2(0.5f, c.y));
                tri.Add(k); tri.Add(k + 1); tri.Add(k + 2);
            };
            for (int i = 0; i < sides; i++)
            {
                int n = (i + 1) % sides;
                T(ring0[i], ring1[i], ring0[n]); T(ring0[n], ring1[i], ring1[n]);
                T(ring1[i], apex, ring1[n]);
            }
            var m = new Mesh();
            m.SetVertices(v); m.SetUVs(0, uv); m.SetTriangles(tri, 0);
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }

        /// Arc segment of a box ring (entablature beams over a colonnade).
        public static Mesh Arc(float inner, float outer, float height, float a0Deg, float a1Deg, int seg, float texSize)
        {
            var prof = new[] { new Vector2(inner, height), new Vector2(outer, height), new Vector2(outer, 0), new Vector2(inner, 0), new Vector2(inner, height) };
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>();
            for (int s = 0; s < 4; s++)
            {
                int baseIdx = v.Count;
                for (int j = 0; j <= seg; j++)
                {
                    float a = Mathf.Lerp(a0Deg, a1Deg, j / (float)seg) * Mathf.Deg2Rad;
                    for (int k = 0; k < 2; k++)
                    {
                        var p = prof[s + k];
                        v.Add(new Vector3(Mathf.Cos(a) * p.x, p.y, Mathf.Sin(a) * p.x));
                        uv.Add(new Vector2(a * outer / texSize, (k == 0 ? 0 : 1) * Mathf.Max(height, outer - inner) / texSize));
                    }
                }
                for (int j = 0; j < seg; j++)
                {
                    int a0 = baseIdx + j * 2, b0 = a0 + 1, a1 = a0 + 2, b1 = a0 + 3;
                    tri.Add(a0); tri.Add(a1); tri.Add(b0); tri.Add(a1); tri.Add(b1); tri.Add(b0);
                }
            }
            var m = new Mesh();
            m.SetVertices(v); m.SetUVs(0, uv); m.SetTriangles(tri, 0);
            m.RecalculateNormals(); m.RecalculateTangents(); m.RecalculateBounds();
            return m;
        }

        /// Floating-island underside: a noisy inverted cone of rock below a ground disc.
        public static GameObject IslandUnderside(Transform parent, float topRadius, float depth, Material rock, int seed)
        {
            var prof = new List<Vector2>();
            int steps = 18;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float r = topRadius * Mathf.Pow(1f - t, 0.75f) * (1f - 0.08f * Mathf.Sin(t * 9f + seed));
                prof.Add(new Vector2(Mathf.Max(r, 0.0f), -t * depth));
            }
            var mesh = Lathe(prof.ToArray(), 72, 6f, 0, 0, 0.18f, 0.55f, seed, true);
            return MeshObject("Island_Underside", parent, mesh, rock, new Vector3(0, -0.42f, 0), false);
        }

        // ------------------------------------------------------------------ lights & particles
        public static Light PointLight(Transform parent, Vector3 pos, Color c, float intensity, float range, bool flicker = false)
        {
            var go = new GameObject("Light");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point; l.color = c; l.intensity = intensity; l.range = range; l.shadows = LightShadows.None;
            if (flicker) go.AddComponent<ArenaFlicker>();
            return l;
        }

        public struct Fx
        {
            public Color colorA, colorB; public float sizeMin, sizeMax, lifeMin, lifeMax, rate;
            public Vector3 boxSize, velMin, velMax; public bool additive; public int max; public float noise;
            public Texture2D texture; public bool fadeIn;
        }

        public static ParticleSystem Particles(string name, Transform parent, Vector3 pos, Fx f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = true; main.playOnAwake = true; main.duration = 5f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(f.lifeMin, f.lifeMax);
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(f.sizeMin, f.sizeMax);
            main.startColor = new ParticleSystem.MinMaxGradient(f.colorA, f.colorB);
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = f.max > 0 ? f.max : 300;
            main.prewarm = true;
            var em = ps.emission; em.rateOverTime = f.rate;
            var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = f.boxSize;
            var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(f.velMin.x, f.velMax.x);
            vel.y = new ParticleSystem.MinMaxCurve(f.velMin.y, f.velMax.y);
            vel.z = new ParticleSystem.MinMaxCurve(f.velMin.z, f.velMax.z);
            if (f.noise > 0) { var n = ps.noise; n.enabled = true; n.strength = f.noise; n.frequency = 0.4f; }
            var col = ps.colorOverLifetime; col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                      new[] { new GradientAlphaKey(0, 0), new GradientAlphaKey(1, f.fadeIn ? 0.25f : 0.08f), new GradientAlphaKey(1, 0.7f), new GradientAlphaKey(0, 1) });
            col.color = g;
            var rot = ps.rotationOverLifetime; rot.enabled = true; rot.z = new ParticleSystem.MinMaxCurve(-1f, 1f);
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.sharedMaterial = ParticleMat(f.texture != null ? f.texture : SoftDot(), f.additive, Color.white);
            r.shadowCastingMode = ShadowCastingMode.Off;
            ps.Play();
            return ps;
        }
    }

    // ---------------------------------------------------------------------- tiny behaviours
    public class ArenaFlicker : MonoBehaviour
    {
        Light _l; float _base; float _seed;
        void Awake() { _l = GetComponent<Light>(); _base = _l != null ? _l.intensity : 1f; _seed = Random.value * 100f; }
        void Update()
        {
            if (_l == null) return;
            float n = Mathf.PerlinNoise(_seed, Time.time * 6f);
            _l.intensity = _base * (0.75f + 0.5f * n);
        }
    }

    public class ArenaFloat : MonoBehaviour
    {
        public float amplitude = 0.25f, speed = 1f, spin = 10f;
        Vector3 _p; float _o;
        void Start() { _p = transform.localPosition; _o = Random.value * 10f; }
        void Update()
        {
            transform.localPosition = _p + Vector3.up * Mathf.Sin(Time.time * speed + _o) * amplitude;
            transform.Rotate(0, spin * Time.deltaTime, 0, Space.Self);
        }
    }

    public class ArenaUVScroll : MonoBehaviour
    {
        public Vector2 speed = new Vector2(0.01f, 0.006f);
        Renderer _r; Vector2 _o;
        void Awake() { _r = GetComponent<Renderer>(); }
        void Update()
        {
            if (_r == null) return;
            _o += speed * Time.deltaTime;
            var m = _r.material;
            m.SetTextureOffset("_BaseMap", _o);
            if (m.HasProperty("_EmissionMap")) m.SetTextureOffset("_EmissionMap", _o);
        }
    }

    /// Pulsing emission (runes, lava, crystals).
    public class ArenaPulse : MonoBehaviour
    {
        public Color baseEmission = Color.white; public float amount = 0.35f, speed = 1.2f;
        Material _m; float _o;
        void Start() { var r = GetComponent<Renderer>(); if (r != null) _m = r.material; _o = Random.value * 6f; }
        void Update() { if (_m != null) _m.SetColor("_EmissionColor", baseEmission * (1f + Mathf.Sin(Time.time * speed + _o) * amount)); }
    }
}
