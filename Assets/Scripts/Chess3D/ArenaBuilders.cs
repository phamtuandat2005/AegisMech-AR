using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MechChess.Chess3D
{
    /// The four shop maps, rebuilt with real CC0 assets (Poly Haven) + procedural architecture.
    /// Local space: origin = board centre, y=0 = tile level. The camera sits on the -Z side,
    /// so tall scenery goes to the back (+Z) and sides; the front arc is kept low.
    public static class ArenaBuilders
    {
        const float GroundY = -0.40f;
        const float IslandR = 16f;

        public static void Build(ArenaTheme theme, Transform root)
        {
            switch (theme)
            {
                case ArenaTheme.Pantheon: Pantheon(root); break;
                case ArenaTheme.Magma: Magma(root); break;
                case ArenaTheme.Crystal: Crystal(root); break;
                default: Sakura(root); break;
            }
        }

        // ================================================================== helpers
        static Vector3 Polar(float r, float deg, float y = GroundY)
        {
            float a = deg * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r);
        }

        /// True if the angle is in the front arc (towards the camera, -Z = 270deg).
        static bool InFront(float deg, float halfWidth)
        {
            float d = Mathf.DeltaAngle(deg, 270f);
            return Mathf.Abs(d) < halfWidth;
        }

        static void Island(Transform root, Material ground, Material rock, Material dais, int seed, float groundTex = 5f)
        {
            ArenaKit.MeshObject("Ground", root, ArenaKit.Ring(0, IslandR, 160, groundTex, 0.035f, seed), ground, new Vector3(0, GroundY, 0), false);
            // Rim band so the island edge has thickness before the underside rock.
            var rim = ArenaKit.Lathe(new[] { new Vector2(IslandR, GroundY), new Vector2(IslandR * 1.01f, GroundY - 0.6f), new Vector2(IslandR * 0.99f, GroundY - 1.4f) },
                                     160, 3f, 0, 0, 0.035f, 2.2f, seed, true);
            ArenaKit.MeshObject("Rim", root, rim, rock, Vector3.zero, false);
            ArenaKit.IslandUnderside(root, IslandR * 0.99f, 13f, rock, seed).transform.localPosition = new Vector3(0, GroundY - 1.35f, 0);

            var daisProfile = new[]
            {
                new Vector2(0, -0.22f), new Vector2(6.0f, -0.22f), new Vector2(6.0f, -0.29f),
                new Vector2(6.6f, -0.29f), new Vector2(6.6f, -0.35f), new Vector2(7.2f, -0.35f), new Vector2(7.2f, GroundY - 0.05f)
            };
            ArenaKit.MeshObject("Dais", root, ArenaKit.Lathe(daisProfile, 128, 2.5f), dais, Vector3.zero);
        }

        static void Scatter(Transform root, string[] ids, int count, float rMin, float rMax, float sizeMin, float sizeMax,
                            Color? tint, int seed, float frontClear = 40f, float frontMaxSize = 0.8f)
        {
            var rnd = new System.Random(seed);
            for (int i = 0; i < count; i++)
            {
                float deg = (float)rnd.NextDouble() * 360f;
                float r = Mathf.Lerp(rMin, rMax, (float)rnd.NextDouble());
                float s = Mathf.Lerp(sizeMin, sizeMax, (float)rnd.NextDouble());
                if (InFront(deg, frontClear)) s = Mathf.Min(s, frontMaxSize);
                string id = ids[rnd.Next(ids.Length)];
                ArenaKit.Place(id, root, Polar(r, deg, GroundY - 0.05f), (float)rnd.NextDouble() * 360f, s, tint);
            }
        }

        static GameObject Flame(Transform parent, Vector3 pos, Color light, float scale = 1f)
        {
            var holder = new GameObject("Flame");
            holder.transform.SetParent(parent, false);
            holder.transform.localPosition = pos;
            ArenaKit.Particles("Fire", holder.transform, Vector3.zero, new ArenaKit.Fx
            {
                colorA = new Color(1f, 0.55f, 0.12f), colorB = new Color(1f, 0.85f, 0.4f),
                sizeMin = 0.25f * scale, sizeMax = 0.55f * scale, lifeMin = 0.4f, lifeMax = 0.9f, rate = 40,
                boxSize = new Vector3(0.35f, 0.05f, 0.35f) * scale, velMin = new Vector3(-0.1f, 0.9f, -0.1f) * scale, velMax = new Vector3(0.1f, 1.8f, 0.1f) * scale,
                additive = true, max = 80, noise = 0.3f
            });
            ArenaKit.Particles("Sparks", holder.transform, Vector3.up * 0.2f, new ArenaKit.Fx
            {
                colorA = new Color(1f, 0.6f, 0.2f), colorB = new Color(1f, 0.9f, 0.5f),
                sizeMin = 0.03f, sizeMax = 0.07f, lifeMin = 0.8f, lifeMax = 1.6f, rate = 8,
                boxSize = new Vector3(0.3f, 0.05f, 0.3f), velMin = new Vector3(-0.3f, 1.2f, -0.3f), velMax = new Vector3(0.3f, 2.5f, 0.3f),
                additive = true, max = 30, noise = 0.8f
            });
            ArenaKit.PointLight(holder.transform, Vector3.up * 0.6f, light, 4f * scale, 7f * scale, true);
            return holder;
        }

        // ================================================================== 1. SAKURA SANCTUARY
        static void Sakura(Transform root)
        {
            ArenaKit.ApplyEnvironment(root, new ArenaKit.Env
            {
                hdri = "belfast_sunset_puresky", exposure = 0.95f, rotation = 200f, skyTint = new Color(1f, 0.93f, 0.95f), ambient = 0.9f,
                sunColor = new Color(1f, 0.84f, 0.70f), sunIntensity = 1.35f, sunEuler = new Vector3(36f, -35f, 0),
                fogColor = new Color(0.86f, 0.70f, 0.74f), fogDensity = 0.0045f,
                bloom = 0.5f, bloomThreshold = 1.0f, postExposure = -0.25f, contrast = 14f, saturation = 14f, vignette = 0.26f,
                colorFilter = new Color(1f, 0.98f, 0.98f), cloudColor = new Color(1.0f, 0.86f, 0.88f)
            });

            var grass = ArenaKit.Pbr("leafy_grass", new Color(0.62f, 0.82f, 0.52f), 1f, 0.45f);
            var rock = ArenaKit.Pbr("rock_face_03", new Color(0.78f, 0.74f, 0.72f));
            var tiles = ArenaKit.Pbr("stone_tiles_02", new Color(0.96f, 0.93f, 0.90f), 1f, 0.8f);
            Island(root, grass, rock, tiles, 11, 4f);

            // Stone pavement ring around the dais
            ArenaKit.MeshObject("PathRing", root, ArenaKit.Ring(7.2f, 8.6f, 128, 2.2f, 0.02f, 3),
                ArenaKit.Pbr("japanese_stone_wall", new Color(0.85f, 0.83f, 0.80f), 1f, 0.6f), new Vector3(0, GroundY + 0.012f, 0), false);

            // Sakura trees (existing photogrammetry asset)
            var tree = Resources.Load<GameObject>("Models/Environment/SakuraTree");
            // Trees only on the far half so their canopies never hang over the board in the player's view.
            float[] treeAngles = { 28, 62, 118, 152 };
            for (int i = 0; i < treeAngles.Length; i++)
            {
                float a = treeAngles[i];
                if (tree != null) PlaceRaw(tree, root, Polar(14.6f, a), a + 90f, 6.5f);
            }

            // Torii gate at the back
            Torii(root, Polar(13.8f, 90f), 0f);

            // Koi pond to the right
            var pondPos = Polar(11.2f, 345f, GroundY + 0.015f);
            var water = ArenaKit.Solid(new Color(0.04f, 0.16f, 0.20f), 0.92f, 0.05f, new Color(0.01f, 0.05f, 0.06f));
            ArenaKit.MeshObject("Pond", root, ArenaKit.Ring(0, 2.6f, 64, 2f, 0.12f, 9), water, pondPos, false);
            var rnd = new System.Random(5);
            for (int i = 0; i < 9; i++)
            {
                float a = i / 9f * 360f;
                var p = pondPos + new Vector3(Mathf.Cos(a * Mathf.Deg2Rad) * 2.8f, -0.05f, Mathf.Sin(a * Mathf.Deg2Rad) * 2.8f);
                ArenaKit.Place(i % 2 == 0 ? "rock_moss_set_01" : "stone_01", root, p, (float)rnd.NextDouble() * 360f, 0.7f + (float)rnd.NextDouble() * 0.6f);
            }

            // Lanterns on the diagonals
            float[] lanternAngles = { 45, 135, 225, 315 };
            foreach (var a in lanternAngles)
            {
                var p = Polar(8.9f, a);
                var l = ArenaKit.Place("wooden_lantern_01", root, p, a + 90f, 1.7f);
                ArenaKit.PointLight(root, p + Vector3.up * 1.2f, new Color(1f, 0.7f, 0.4f), 2.6f, 6f, true);
            }

            Scatter(root, new[] { "rock_moss_set_01", "rock_moss_set_02", "rock_07" }, 10, 10f, 15f, 1.2f, 3.2f, null, 21);
            Scatter(root, new[] { "fern_02", "shrub_04" }, 26, 9f, 15.2f, 0.7f, 1.6f, null, 22, 35f, 0.9f);

            // Petals + spirit wisps
            ArenaKit.Particles("Petals", root, new Vector3(0, 8f, 0), new ArenaKit.Fx
            {
                colorA = new Color(1f, 0.70f, 0.82f), colorB = new Color(1f, 0.86f, 0.92f), sizeMin = 0.07f, sizeMax = 0.14f,
                lifeMin = 8f, lifeMax = 12f, rate = 22, boxSize = new Vector3(26f, 2f, 26f),
                velMin = new Vector3(0.2f, -0.8f, -0.2f), velMax = new Vector3(0.6f, -0.45f, 0.2f), max = 260, noise = 0.25f, texture = PetalTex()
            });
            ArenaKit.Particles("Wisps", root, new Vector3(0, 1.5f, 0), new ArenaKit.Fx
            {
                colorA = new Color(0.5f, 1f, 0.95f), colorB = new Color(0.9f, 0.6f, 1f), sizeMin = 0.08f, sizeMax = 0.2f,
                lifeMin = 5f, lifeMax = 9f, rate = 6, boxSize = new Vector3(24f, 2.5f, 24f),
                velMin = new Vector3(-0.1f, 0.05f, -0.1f), velMax = new Vector3(0.1f, 0.25f, 0.1f), additive = true, max = 60, noise = 0.4f, fadeIn = true
            });
        }

        static void Torii(Transform root, Vector3 pos, float rotY)
        {
            var gate = new GameObject("ToriiGate");
            gate.transform.SetParent(root, false);
            gate.transform.localPosition = pos;
            gate.transform.localRotation = Quaternion.Euler(0, rotY, 0);
            var red = ArenaKit.Solid(new Color(0.72f, 0.09f, 0.05f), 0.55f);
            var dark = ArenaKit.Solid(new Color(0.08f, 0.06f, 0.06f), 0.4f);
            var pillar = ArenaKit.Lathe(new[] { new Vector2(0.30f, 6.2f), new Vector2(0.34f, 0.5f), new Vector2(0.42f, 0.5f), new Vector2(0.42f, 0f) }, 32, 1f);
            for (int s = -1; s <= 1; s += 2)
                ArenaKit.MeshObject("Pillar", gate.transform, pillar, red, new Vector3(s * 2.8f, 0, 0));
            Box(gate.transform, "Nuki", new Vector3(0, 4.9f, 0), new Vector3(7.2f, 0.32f, 0.32f), red);
            Box(gate.transform, "Shimaki", new Vector3(0, 6.15f, 0), new Vector3(8.2f, 0.35f, 0.55f), red);
            Box(gate.transform, "Kasagi", new Vector3(0, 6.5f, 0), new Vector3(9.2f, 0.32f, 0.75f), dark);
            Box(gate.transform, "Gakuzuka", new Vector3(0, 5.55f, 0), new Vector3(0.35f, 0.9f, 0.3f), red);
        }

        static GameObject Box(Transform parent, string name, Vector3 pos, Vector3 size, Material m, float rotY = 0)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = size;
            go.transform.localRotation = Quaternion.Euler(0, rotY, 0);
            Object.Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().sharedMaterial = m;
            return go;
        }

        static GameObject PlaceRaw(GameObject prefab, Transform parent, Vector3 pos, float rotY, float size)
        {
            var go = Object.Instantiate(prefab, parent);
            go.transform.localPosition = pos;
            // keep the asset's own root orientation (GLB imports may be authored Z-up)
            go.transform.localRotation = Quaternion.Euler(0, rotY, 0) * prefab.transform.localRotation;
            foreach (var c in go.GetComponentsInChildren<Camera>(true)) { c.gameObject.SetActive(false); Object.Destroy(c.gameObject); }
            foreach (var l in go.GetComponentsInChildren<Light>(true)) { l.gameObject.SetActive(false); Object.Destroy(l.gameObject); }
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                if (r.name.Contains("Box") || r.name.Contains("Sandals") || r.name.Contains("Light") || r.name.Contains("Camera"))
                { r.gameObject.SetActive(false); Object.Destroy(r.gameObject); }
            var b = ArenaKit.WorldBounds(go);
            float k = size / Mathf.Max(b.size.y, 0.001f);
            go.transform.localScale *= k;
            b = ArenaKit.WorldBounds(go);
            go.transform.position += Vector3.up * (parent.TransformPoint(pos).y - b.min.y - 0.05f);
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) Object.Destroy(c);
            return go;
        }

        static Texture2D _petal;
        static Texture2D PetalTex()
        {
            if (_petal != null) return _petal;
            const int s = 64;
            _petal = new Texture2D(s, s, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    float nx = (x - s * 0.5f) / (s * 0.5f), ny = (y - s * 0.45f) / (s * 0.5f);
                    float r = Mathf.Sqrt(nx * nx + ny * ny), ang = Mathf.Atan2(nx, ny);
                    float shape = 0.72f + 0.12f * Mathf.Cos(2f * ang) - 0.25f * Mathf.Abs(nx);
                    float a = Mathf.Clamp01((shape - r) * 5f);
                    _petal.SetPixel(x, y, new Color(1f, 1f - 0.15f * ny, 1f - 0.08f * ny, a));
                }
            _petal.Apply();
            return _petal;
        }

        // ================================================================== 2. GREEK PANTHEON
        static void Pantheon(Transform root)
        {
            ArenaKit.ApplyEnvironment(root, new ArenaKit.Env
            {
                hdri = "kloofendal_48d_partly_cloudy_puresky", exposure = 1.0f, rotation = 120f, skyTint = Color.white, ambient = 0.85f,
                sunColor = new Color(1f, 0.93f, 0.82f), sunIntensity = 1.45f, sunEuler = new Vector3(42f, -32f, 0),
                fogColor = new Color(0.70f, 0.79f, 0.90f), fogDensity = 0.0035f,
                bloom = 0.35f, bloomThreshold = 1.1f, postExposure = -0.45f, contrast = 18f, saturation = 8f, vignette = 0.25f,
                colorFilter = Color.white, cloudColor = new Color(0.84f, 0.89f, 0.97f)
            });

            var marble = ArenaKit.Pbr("marble_01", new Color(0.93f, 0.93f, 0.92f), 1f, 1f);
            var mosaic = ArenaKit.Pbr("marble_mosaic_tiles", new Color(0.78f, 0.74f, 0.68f), 1f, 0.9f);
            var cliff = ArenaKit.Pbr("marble_cliff_02", new Color(0.92f, 0.90f, 0.86f));
            var bronze = ArenaKit.Solid(new Color(0.78f, 0.55f, 0.25f), 0.7f, 1f);
            var gold = ArenaKit.Solid(new Color(0.95f, 0.72f, 0.32f), 0.75f, 0.85f, new Color(0.10f, 0.07f, 0.02f));
            Island(root, mosaic, cliff, marble, 7, 10f);

            // Golden inlay ring on the dais
            ArenaKit.MeshObject("GoldInlay", root, ArenaKit.Ring(6.15f, 6.45f, 128, 1f), gold, new Vector3(0, -0.285f, 0), false);

            // Colonnade (skip the front arc so the board stays visible)
            const float colR = 12.2f;
            var shaft = ArenaKit.Lathe(new[] { new Vector2(0.40f, 5.80f), new Vector2(0.47f, 0.62f) }, 64, 1.2f, 20, 0.045f);
            var capital = ArenaKit.Lathe(new[] { new Vector2(0, 6.10f), new Vector2(0.64f, 6.10f), new Vector2(0.64f, 5.98f), new Vector2(0.56f, 5.92f), new Vector2(0.46f, 5.84f), new Vector2(0.40f, 5.78f) }, 48, 1.2f);
            var baseM = ArenaKit.Lathe(new[] { new Vector2(0.47f, 0.64f), new Vector2(0.52f, 0.58f), new Vector2(0.60f, 0.46f), new Vector2(0.60f, 0.34f), new Vector2(0.70f, 0.28f), new Vector2(0.72f, 0.18f), new Vector2(0.72f, 0f) }, 48, 1.2f);
            for (float a = 0; a < 360f; a += 20f)
            {
                if (InFront(a, 52f)) continue;
                var col = new GameObject("Column");
                col.transform.SetParent(root, false);
                col.transform.localPosition = Polar(colR, a);
                Box(col.transform, "Plinth", new Vector3(0, 0.1f, 0), new Vector3(1.6f, 0.2f, 1.6f), marble, -a);
                ArenaKit.MeshObject("Base", col.transform, baseM, marble, new Vector3(0, 0.2f, 0));
                ArenaKit.MeshObject("Shaft", col.transform, shaft, marble, new Vector3(0, 0.2f, 0));
                ArenaKit.MeshObject("Capital", col.transform, capital, marble, new Vector3(0, 0.2f, 0));
                Box(col.transform, "Abacus", new Vector3(0, 6.42f, 0), new Vector3(1.45f, 0.22f, 1.45f), marble, -a);
            }
            // Entablature over the back arc
            float a0 = 270f + 48f - 360f, a1 = 270f - 48f;
            var ent = new GameObject("Entablature"); ent.transform.SetParent(root, false); ent.transform.localPosition = new Vector3(0, GroundY, 0);
            ArenaKit.MeshObject("Architrave", ent.transform, ArenaKit.Arc(colR - 0.75f, colR + 0.75f, 0.75f, a0, a1, 96, 1.5f), marble, new Vector3(0, 6.53f, 0));
            ArenaKit.MeshObject("Frieze", ent.transform, ArenaKit.Arc(colR - 0.68f, colR + 0.68f, 0.7f, a0, a1, 96, 1.5f), mosaic, new Vector3(0, 7.28f, 0));
            ArenaKit.MeshObject("GoldBand", ent.transform, ArenaKit.Arc(colR - 0.7f, colR + 0.7f, 0.08f, a0, a1, 96, 1f), gold, new Vector3(0, 7.25f, 0));
            ArenaKit.MeshObject("Cornice", ent.transform, ArenaKit.Arc(colR - 0.95f, colR + 0.95f, 0.28f, a0, a1, 96, 1.5f), marble, new Vector3(0, 7.98f, 0));

            // Royal banners between back columns (medieval touch)
            var cloth = ArenaKit.Solid(new Color(0.55f, 0.05f, 0.06f), 0.25f);
            foreach (var a in new[] { 70f, 110f, 30f, 150f })
            {
                var p = Polar(colR - 0.62f, a, GroundY + 4.3f);
                var ban = Box(root, "Banner", p, new Vector3(1.1f, 3.0f, 0.04f), cloth, 90f - a);
                Box(ban.transform, "Trim", new Vector3(0, -0.47f, 0.6f), new Vector3(1.04f, 0.04f, 0.4f), gold);
                Box(ban.transform, "Emblem", new Vector3(0, 0.12f, -0.8f), new Vector3(0.35f, 0.12f, 0.6f), gold);
            }

            // Statues on pedestals
            var pedestal = ArenaKit.Lathe(new[] { new Vector2(0, 1.4f), new Vector2(0.55f, 1.4f), new Vector2(0.55f, 1.28f), new Vector2(0.45f, 1.2f), new Vector2(0.42f, 0.25f), new Vector2(0.58f, 0.15f), new Vector2(0.6f, 0f) }, 40, 1f);
            foreach (var a in new[] { 35f, 145f, 215f, 325f })
            {
                var p = Polar(9.2f, a);
                ArenaKit.MeshObject("Pedestal", root, pedestal, marble, p);
                ArenaKit.Place("marble_bust_01", root, p + Vector3.up * 1.4f, a + 90f, 0.95f);
            }
            foreach (var a in new[] { 72f, 108f })
            {
                var p = Polar(9.8f, a);
                ArenaKit.MeshObject("HorsePlinth", root, ArenaKit.Lathe(new[] { new Vector2(0, 1.0f), new Vector2(1.45f, 1.0f), new Vector2(1.45f, 0.88f), new Vector2(1.3f, 0.8f), new Vector2(1.3f, 0.15f), new Vector2(1.5f, 0.08f), new Vector2(1.5f, 0f) }, 48, 1.5f), marble, p);
                ArenaKit.Place("horse_statue_01", root, p + Vector3.up * 1.0f, a + 180f, 2.8f, new Color(0.95f, 0.93f, 0.9f));
            }

            // Bronze braziers on the diagonals
            var bowl = ArenaKit.Lathe(new[] { new Vector2(0, 1.38f), new Vector2(0.62f, 1.38f), new Vector2(0.66f, 1.42f), new Vector2(0.55f, 1.18f), new Vector2(0.25f, 1.02f), new Vector2(0.10f, 0.98f) }, 40, 1f);
            var stand = ArenaKit.Lathe(new[] { new Vector2(0.10f, 1.0f), new Vector2(0.08f, 0.3f), new Vector2(0.32f, 0.12f), new Vector2(0.36f, 0f) }, 24, 1f);
            foreach (var a in new[] { 45f, 135f, 225f, 315f })
            {
                var p = Polar(7.9f, a);
                ArenaKit.MeshObject("BrazierStand", root, stand, bronze, p);
                ArenaKit.MeshObject("BrazierBowl", root, bowl, bronze, p);
                Flame(root, p + Vector3.up * 1.35f, new Color(1f, 0.7f, 0.35f));
            }

            Scatter(root, new[] { "shrub_04" }, 12, 13.5f, 15.3f, 1.0f, 2.0f, null, 31, 45f, 0.9f);
            Scatter(root, new[] { "rock_07", "stone_01" }, 6, 13.8f, 15.5f, 0.8f, 1.6f, new Color(0.95f, 0.93f, 0.9f), 32);

            ArenaKit.Particles("Dust", root, new Vector3(0, 3f, 0), new ArenaKit.Fx
            {
                colorA = new Color(1f, 0.9f, 0.65f, 0.6f), colorB = new Color(1f, 1f, 0.9f, 0.4f), sizeMin = 0.03f, sizeMax = 0.07f,
                lifeMin = 6f, lifeMax = 10f, rate = 14, boxSize = new Vector3(24f, 5f, 24f),
                velMin = new Vector3(-0.05f, -0.02f, -0.05f), velMax = new Vector3(0.08f, 0.06f, 0.05f), additive = true, max = 120, noise = 0.2f, fadeIn = true
            });
        }

        // ================================================================== 3. MAGMA HELLFIRE
        static void Magma(Transform root)
        {
            ArenaKit.ApplyEnvironment(root, new ArenaKit.Env
            {
                hdri = "wasteland_clouds_puresky", exposure = 0.32f, rotation = 40f, skyTint = new Color(1f, 0.36f, 0.26f), ambient = 1.1f,
                sunColor = new Color(1f, 0.55f, 0.32f), sunIntensity = 1.9f, sunEuler = new Vector3(34f, 50f, 0),
                fogColor = new Color(0.30f, 0.08f, 0.03f), fogDensity = 0.008f,
                bloom = 1.0f, bloomThreshold = 1.0f, postExposure = 0.1f, contrast = 20f, saturation = 6f, vignette = 0.38f,
                colorFilter = new Color(1f, 0.94f, 0.9f), lavaSea = true
            });

            var ground = ArenaKit.Pbr("aerial_rocks_02", new Color(0.62f, 0.52f, 0.48f), 1f, 0.6f);
            var basalt = ArenaKit.Pbr("dark_rock", new Color(0.62f, 0.56f, 0.54f), 1f, 0.8f);
            // Same rock with faint molten veins for the spires
            var basaltHot = new Material(basalt);
            ArenaKit.SetEmission(basaltHot, new Color(1f, 0.35f, 0.08f) * 0.9f, ArenaKit.LavaTexture());
            var tiles = ArenaKit.Pbr("volcanic_rock_tiles", new Color(0.62f, 0.56f, 0.54f), 1f, 0.9f);
            Island(root, ground, basalt, tiles, 13, 6f);

            // Lava moat around the dais + glow
            var lava = ArenaKit.LavaMaterial(1f, 1.25f);
            var moat = ArenaKit.MeshObject("LavaMoat", root, ArenaKit.Ring(7.5f, 9.8f, 128, 3.2f, 0.04f, 4), lava, new Vector3(0, GroundY + 0.02f, 0), false);
            moat.AddComponent<ArenaUVScroll>().speed = new Vector2(0.012f, 0.007f);
            for (int i = 0; i < 6; i++)
                ArenaKit.PointLight(root, Polar(8.6f, i * 60f + 30f, 0.6f), new Color(1f, 0.38f, 0.1f), 3.2f, 6.5f, true);
            // Lava glow from beneath the island
            ArenaKit.PointLight(root, new Vector3(0, -9f, 0), new Color(1f, 0.25f, 0.05f), 8f, 30f);

            // Basalt spires behind the board
            var rnd = new System.Random(77);
            for (int i = 0; i < 11; i++)
            {
                float a = Mathf.Lerp(-10f, 190f, i / 10f) + (float)rnd.NextDouble() * 8f;
                float h = 3.5f + (float)rnd.NextDouble() * 6.5f;
                if (a < 15f || a > 165f) h *= 0.6f;
                float rad = 0.8f + h * 0.12f;
                var spire = ArenaKit.Lathe(new[] { new Vector2(0, h), new Vector2(rad * 0.15f, h * 0.92f), new Vector2(rad * 0.55f, h * 0.55f), new Vector2(rad * 0.85f, h * 0.2f), new Vector2(rad, 0f), new Vector2(rad * 1.05f, -0.6f) },
                                           11, 2f, 0, 0, 0.38f, 2.3f, i * 7, false);
                var go = ArenaKit.MeshObject("Spire", root, spire, basaltHot, Polar(12.5f + (float)rnd.NextDouble() * 2.5f, a));
                go.transform.localRotation = Quaternion.Euler((float)rnd.NextDouble() * 8f - 4f, (float)rnd.NextDouble() * 360f, (float)rnd.NextDouble() * 8f - 4f);
            }

            // Obelisks with floating molten shards
            var obsidian = ArenaKit.Pbr("dark_rock", new Color(0.16f, 0.13f, 0.14f), 1f, 1.6f, 0.2f);
            var shardMat = ArenaKit.LavaMaterial(0.6f, 3.5f);
            foreach (var a in new[] { 45f, 135f, 225f, 315f })
            {
                bool front = InFront(a, 60f);
                float h = front ? 2.0f : 3.6f;
                var p = Polar(11.2f, a);
                var pillar = ArenaKit.Lathe(new[] { new Vector2(0, h), new Vector2(0.42f, h), new Vector2(0.5f, h - 0.3f), new Vector2(0.55f, 0.4f), new Vector2(0.8f, 0.3f), new Vector2(0.85f, 0f) }, 6, 1.5f);
                ArenaKit.MeshObject("Obelisk", root, pillar, obsidian, p);
                var shard = ArenaKit.MeshObject("MoltenShard", root, ArenaKit.Crystal(5, 0.32f, 0.9f, 0.6f, (int)a), shardMat, p + Vector3.up * (h + 0.6f));
                var f = shard.AddComponent<ArenaFloat>(); f.amplitude = 0.2f; f.spin = 25f;
                ArenaKit.PointLight(root, p + Vector3.up * (h + 1f), new Color(1f, 0.42f, 0.12f), 4f, 8f, true);
            }

            var charcoal = new Color(0.28f, 0.24f, 0.23f);
            Scatter(root, new[] { "moon_rock_01", "moon_rock_03", "moon_rock_05", "moon_rock_06" }, 22, 10.2f, 15.3f, 0.6f, 2.4f, charcoal, 41, 45f, 0.9f);
            ArenaKit.Place("dead_quiver_trunk", root, Polar(13.8f, 60f), 30f, 4.5f, new Color(0.3f, 0.26f, 0.25f));
            ArenaKit.Place("dead_quiver_trunk", root, Polar(14.2f, 128f), 200f, 3.8f, new Color(0.3f, 0.26f, 0.25f));

            // Fallen-knight relics
            var sh = ArenaKit.Place("kite_shield", root, Polar(10.4f, 250f), 30f, 0.9f, new Color(0.7f, 0.6f, 0.55f));
            if (sh != null) sh.transform.localRotation *= Quaternion.Euler(-65f, 0, 0);
            var hm = ArenaKit.Place("ornate_war_hammer", root, Polar(10.6f, 292f), 0f, 1.1f, new Color(0.7f, 0.6f, 0.55f), false);
            if (hm != null) { hm.transform.localRotation = Quaternion.Euler(12f, 40f, 160f); hm.transform.localPosition = Polar(10.6f, 292f, GroundY + 0.75f); }

            ArenaKit.Particles("Embers", root, new Vector3(0, -0.3f, 0), new ArenaKit.Fx
            {
                colorA = new Color(1f, 0.45f, 0.1f), colorB = new Color(1f, 0.8f, 0.35f), sizeMin = 0.03f, sizeMax = 0.09f,
                lifeMin = 3f, lifeMax = 6f, rate = 70, boxSize = new Vector3(30f, 0.5f, 30f),
                velMin = new Vector3(-0.2f, 0.5f, -0.2f), velMax = new Vector3(0.3f, 1.5f, 0.3f), additive = true, max = 400, noise = 0.7f
            });
            ArenaKit.Particles("Ash", root, new Vector3(0, 9f, 0), new ArenaKit.Fx
            {
                colorA = new Color(0.35f, 0.3f, 0.3f, 0.8f), colorB = new Color(0.55f, 0.5f, 0.48f, 0.6f), sizeMin = 0.04f, sizeMax = 0.1f,
                lifeMin = 8f, lifeMax = 12f, rate = 24, boxSize = new Vector3(28f, 2f, 28f),
                velMin = new Vector3(0.1f, -0.7f, -0.1f), velMax = new Vector3(0.4f, -0.4f, 0.1f), max = 260, noise = 0.3f
            });
            Flame(root, Polar(15f, 100f, GroundY + 0.1f), new Color(1f, 0.4f, 0.1f), 2.2f);
            Flame(root, Polar(14.5f, 30f, GroundY + 0.1f), new Color(1f, 0.4f, 0.1f), 1.6f);
            Flame(root, Polar(14.5f, 160f, GroundY + 0.1f), new Color(1f, 0.4f, 0.1f), 1.6f);
        }

        // ================================================================== 4. CRYSTAL AURORA
        static void Crystal(Transform root)
        {
            ArenaKit.ApplyEnvironment(root, new ArenaKit.Env
            {
                hdri = "kloppenheim_02_puresky", exposure = 1.1f, rotation = 0f, skyTint = new Color(0.72f, 0.82f, 1f), ambient = 1.1f,
                sunColor = new Color(0.62f, 0.76f, 1f), sunIntensity = 0.9f, sunEuler = new Vector3(42f, 150f, 0),
                fogColor = new Color(0.07f, 0.11f, 0.22f), fogDensity = 0.0055f,
                bloom = 0.9f, bloomThreshold = 1.0f, postExposure = 0.0f, contrast = 16f, saturation = 12f, vignette = 0.32f,
                colorFilter = new Color(0.95f, 0.98f, 1f), cloudColor = new Color(0.16f, 0.22f, 0.38f)
            });

            var snow = ArenaKit.Pbr("snow_01", new Color(0.86f, 0.92f, 1f), 1f, 0.75f);
            var rock = ArenaKit.Pbr("rock_face_03", new Color(0.52f, 0.6f, 0.75f));
            var floor = ArenaKit.Pbr("monastery_stone_floor", new Color(0.72f, 0.80f, 0.95f), 1f, 1.1f);
            Island(root, snow, rock, floor, 17);

            // Glowing rune rings
            var runeMat = ArenaKit.Solid(new Color(0.2f, 0.8f, 1f), 0.8f, 0f, new Color(0.2f, 1.2f, 2.4f));
            var r1 = ArenaKit.MeshObject("RuneRing", root, ArenaKit.Ring(6.18f, 6.42f, 128, 1f), runeMat, new Vector3(0, -0.285f, 0), false);
            r1.AddComponent<ArenaPulse>().baseEmission = new Color(0.2f, 1.2f, 2.4f);
            var r2 = ArenaKit.MeshObject("RuneRing2", root, ArenaKit.Ring(7.45f, 7.6f, 128, 1f), runeMat, new Vector3(0, GroundY + 0.015f, 0), false);
            r2.AddComponent<ArenaPulse>().baseEmission = new Color(0.2f, 1.2f, 2.4f);

            var ice = ArenaKit.Glass(new Color(0.55f, 0.85f, 1f, 0.6f), new Color(0.12f, 0.5f, 1.2f));
            var amethyst = ArenaKit.Glass(new Color(0.75f, 0.55f, 1f, 0.6f), new Color(0.5f, 0.2f, 1.1f));
            var rnd = new System.Random(99);
            // Big clusters at the back, small ones elsewhere
            for (int i = 0; i < 16; i++)
            {
                float a = (float)rnd.NextDouble() * 360f;
                bool front = InFront(a, 55f);
                float scale = front ? 0.45f + (float)rnd.NextDouble() * 0.4f : 1.2f + (float)rnd.NextDouble() * (Mathf.Sin(a * Mathf.Deg2Rad) > 0.4f ? 2.6f : 1.2f);
                float r = front ? 10.5f + (float)rnd.NextDouble() * 4f : 11f + (float)rnd.NextDouble() * 4f;
                CrystalCluster(root, Polar(r, a), scale, rnd.Next(), (i % 3 == 0) ? amethyst : ice);
            }
            // Floating crystals
            for (int i = 0; i < 7; i++)
            {
                float a = 25f + i * 22f;
                var p = Polar(10f + (i % 2) * 3f, a, 4.5f + (float)rnd.NextDouble() * 3f);
                var c = ArenaKit.MeshObject("FloatingCrystal", root, ArenaKit.Crystal(6, 0.35f, 1.1f, 0.7f, i * 11), i % 2 == 0 ? ice : amethyst, p);
                c.transform.localRotation = Quaternion.Euler(180f * (i % 2), 0, 15f);
                var f = c.AddComponent<ArenaFloat>(); f.amplitude = 0.35f; f.spin = 18f; f.speed = 0.8f;
                ArenaKit.PointLight(root, p, i % 2 == 0 ? new Color(0.35f, 0.75f, 1f) : new Color(0.7f, 0.45f, 1f), 2.2f, 7f);
            }

            Scatter(root, new[] { "moon_rock_01", "moon_rock_03", "moon_rock_05", "moon_rock_06" }, 16, 9f, 15.3f, 0.6f, 2.0f, new Color(0.8f, 0.88f, 1f), 51, 45f, 0.8f);

            BuildAurora(root);

            ArenaKit.Particles("Snow", root, new Vector3(0, 10f, 0), new ArenaKit.Fx
            {
                colorA = new Color(1f, 1f, 1f, 0.9f), colorB = new Color(0.85f, 0.92f, 1f, 0.7f), sizeMin = 0.04f, sizeMax = 0.11f,
                lifeMin = 10f, lifeMax = 14f, rate = 45, boxSize = new Vector3(30f, 2f, 30f),
                velMin = new Vector3(-0.15f, -0.9f, -0.1f), velMax = new Vector3(0.2f, -0.6f, 0.15f), max = 600, noise = 0.25f
            });
            ArenaKit.Particles("Sparkles", root, new Vector3(0, 1.5f, 0), new ArenaKit.Fx
            {
                colorA = new Color(0.4f, 0.9f, 1f), colorB = new Color(0.8f, 0.6f, 1f), sizeMin = 0.04f, sizeMax = 0.1f,
                lifeMin = 2f, lifeMax = 4f, rate = 20, boxSize = new Vector3(26f, 3f, 26f),
                velMin = new Vector3(-0.05f, 0.05f, -0.05f), velMax = new Vector3(0.05f, 0.3f, 0.05f), additive = true, max = 120, noise = 0.3f, fadeIn = true
            });
        }

        static void CrystalCluster(Transform root, Vector3 pos, float scale, int seed, Material mat)
        {
            var rnd = new System.Random(seed);
            var cl = new GameObject("CrystalCluster");
            cl.transform.SetParent(root, false);
            cl.transform.localPosition = pos;
            int n = 4 + rnd.Next(4);
            for (int i = 0; i < n; i++)
            {
                float h = scale * (i == 0 ? 2.2f : 0.7f + (float)rnd.NextDouble() * 1.3f);
                float rad = scale * (i == 0 ? 0.42f : 0.18f + (float)rnd.NextDouble() * 0.2f);
                var m = ArenaKit.Crystal(6, rad, h, rad * 1.6f, seed + i);
                var go = ArenaKit.MeshObject("Shard", cl.transform, m, mat, i == 0 ? Vector3.zero : new Vector3((float)rnd.NextDouble() - 0.5f, 0, (float)rnd.NextDouble() - 0.5f) * scale * 1.1f, false);
                go.transform.localRotation = Quaternion.Euler((float)rnd.NextDouble() * 40f - 20f, (float)rnd.NextDouble() * 360f, (float)rnd.NextDouble() * 40f - 20f);
            }
            ArenaKit.PointLight(cl.transform, Vector3.up * scale * 1.2f, new Color(0.3f, 0.7f, 1f), 1.6f * scale, 3.5f * scale);
        }

        static void BuildAurora(Transform root)
        {
            var tex = new Texture2D(4, 64, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < 64; y++)
            {
                float t = y / 63f;
                Color c = Color.Lerp(new Color(0.15f, 1f, 0.6f), new Color(0.55f, 0.3f, 1f), Mathf.SmoothStep(0.3f, 1f, t));
                c.a = Mathf.Pow(Mathf.Sin(t * Mathf.PI), 1.5f) * (1f - t * 0.4f);
                for (int x = 0; x < 4; x++) tex.SetPixel(x, y, c);
            }
            tex.Apply();
            var mat = ArenaKit.ParticleMat(tex, true, new Color(1f, 1f, 1f, 0.55f));
            for (int k = 0; k < 3; k++)
            {
                var go = new GameObject("Aurora");
                go.transform.SetParent(root, false);
                var mf = go.AddComponent<MeshFilter>();
                go.AddComponent<MeshRenderer>().sharedMaterial = mat;
                var au = go.AddComponent<ArenaAurora>();
                au.radius = 62f + k * 14f; au.baseHeight = -10f + k * 4f; au.height = 34f - k * 4f;
                au.startDeg = 15f + k * 20f; au.endDeg = 165f - k * 15f; au.phase = k * 2.1f;
            }
        }
    }

    /// Animated aurora curtain (vertical ribbon on a sky arc).
    public class ArenaAurora : MonoBehaviour
    {
        public float radius = 90f, baseHeight = 25f, height = 25f, startDeg = 20f, endDeg = 160f, phase;
        const int Seg = 80;
        Mesh _m; Vector3[] _v;

        void Start()
        {
            _m = new Mesh();
            _v = new Vector3[(Seg + 1) * 2];
            var uv = new Vector2[_v.Length];
            var tri = new List<int>();
            for (int i = 0; i <= Seg; i++)
            {
                uv[i * 2] = new Vector2(i / (float)Seg, 0); uv[i * 2 + 1] = new Vector2(i / (float)Seg, 1);
                if (i < Seg)
                {
                    int a = i * 2;
                    tri.AddRange(new[] { a, a + 1, a + 2, a + 2, a + 1, a + 3, a, a + 2, a + 1, a + 2, a + 3, a + 1 });
                }
            }
            Fill(0);
            _m.vertices = _v; _m.uv = uv; _m.SetTriangles(tri, 0);
            _m.bounds = new Bounds(Vector3.zero, Vector3.one * 400f);
            GetComponent<MeshFilter>().sharedMesh = _m;
            GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        void Fill(float t)
        {
            for (int i = 0; i <= Seg; i++)
            {
                float u = i / (float)Seg;
                float a = Mathf.Lerp(startDeg, endDeg, u) * Mathf.Deg2Rad;
                float wave = Mathf.Sin(u * 9f + t * 0.35f + phase) * 6f + Mathf.Sin(u * 23f - t * 0.6f) * 2f;
                float r = radius + wave;
                var p = new Vector3(Mathf.Cos(a) * r, baseHeight, Mathf.Sin(a) * r);
                float h = height * (0.7f + 0.3f * Mathf.Sin(u * 7f + t * 0.5f + phase));
                _v[i * 2] = p;
                _v[i * 2 + 1] = p + new Vector3(0, h, 0);
            }
        }

        void Update()
        {
            if (_m == null) return;
            Fill(Time.time);
            _m.vertices = _v;
        }
    }
}
