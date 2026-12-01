// Editor helper (Play Mode only): builds each arena in turn and saves camera shots to Temp/.
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class ClaudeArenaPreview
{
    static readonly Queue<System.Action> Steps = new Queue<System.Action>();
    static double _until;

    public static void ShootAll(params string[] themes)
    {
        if (!Application.isPlaying) { Debug.LogWarning("Enter Play Mode first"); return; }
        var mgr = MechChess.Chess3D.ChessBoard3DManager.Instance;
        if (mgr == null) return;
        if (mgr.BoardRootContainer != null) mgr.BoardRootContainer.gameObject.SetActive(true);
        if (themes == null || themes.Length == 0) themes = new[] { "Thánh Địa Anh Đào", "Đấu Trường Hy Lạp", "Địa Ngục Dung Nham", "Cực Quang Pha Lê" };
        string[] keys = { };
        foreach (var t in themes)
        {
            string theme = t;
            string key = MechChess.Chess3D.ArenaThemes.Resolve(theme).ToString().ToLowerInvariant();
            Steps.Enqueue(() => { if (mgr.BoardRootContainer != null) mgr.BoardRootContainer.gameObject.SetActive(true); mgr.ApplyBoardTheme(theme); _until = EditorApplication.timeSinceStartup + 2.5; });
            Steps.Enqueue(() =>
            {
                if (mgr.BoardRootContainer != null) mgr.BoardRootContainer.gameObject.SetActive(true);
                var cam = Camera.main;
                Shot(cam, "Temp/shot_" + key + ".jpg");
                var p = cam.transform.position; var r = cam.transform.rotation;
                cam.transform.position = new Vector3(3.5f, 11f, -12f);
                cam.transform.LookAt(new Vector3(3.5f, 0, 5f));
                Shot(cam, "Temp/shot_" + key + "_wide.jpg");
                cam.transform.position = new Vector3(-14f, 4f, -10f);
                cam.transform.LookAt(new Vector3(3.5f, -2f, 3.5f));
                Shot(cam, "Temp/shot_" + key + "_side.jpg");
                cam.transform.position = p; cam.transform.rotation = r;
            });
        }
        Steps.Enqueue(() => File.WriteAllText("Temp/shots_done.txt", System.DateTime.Now.ToString()));
        if (File.Exists("Temp/shots_done.txt")) File.Delete("Temp/shots_done.txt");
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
    }

    /// Renders shop / collection thumbnails of every arena into Resources/Textures/ArcaneUI.
    public static void ShootThumbnails()
    {
        if (!Application.isPlaying) { Debug.LogWarning("Enter Play Mode first"); return; }
        var mgr = MechChess.Chess3D.ChessBoard3DManager.Instance;
        if (mgr == null) return;
        var jobs = new[]
        {
            new[] { "Thánh Địa Anh Đào", "shop_map_sakura", "board_spirit_blossom", "board_royal_antique" },
            new[] { "Đấu Trường Hy Lạp", "shop_map_pantheon", "board_celestial_temple", "" },
            new[] { "Địa Ngục Dung Nham", "shop_map_magma", "board_magma_core", "" },
            new[] { "Cực Quang Pha Lê", "shop_map_crystal", "board_crystal_sanctuary", "" },
        };
        foreach (var j in jobs)
        {
            var job = j;
            Steps.Enqueue(() => { if (mgr.BoardRootContainer != null) mgr.BoardRootContainer.gameObject.SetActive(true); mgr.ApplyBoardTheme(job[0]); _until = EditorApplication.timeSinceStartup + 3.0; });
            Steps.Enqueue(() =>
            {
                if (mgr.BoardRootContainer != null) mgr.BoardRootContainer.gameObject.SetActive(true);
                var cam = Camera.main;
                var p = cam.transform.position; var r = cam.transform.rotation; var fov = cam.fieldOfView;
                cam.transform.position = new Vector3(-6.5f, 8.5f, -9.5f);
                cam.transform.LookAt(new Vector3(3.5f, 0.8f, 5.0f));
                cam.fieldOfView = 52f;
                for (int k = 1; k < job.Length; k++)
                    if (!string.IsNullOrEmpty(job[k])) ShotPng(cam, "Assets/Resources/Textures/ArcaneUI/" + job[k] + ".png", 796, 616);
                cam.transform.position = p; cam.transform.rotation = r; cam.fieldOfView = fov;
            });
        }
        Steps.Enqueue(() => { File.WriteAllText("Temp/thumbs_done.txt", System.DateTime.Now.ToString()); });
        if (File.Exists("Temp/thumbs_done.txt")) File.Delete("Temp/thumbs_done.txt");
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
    }

    static void ShotPng(Camera cam, string path, int w, int h)
    {
        var rt = new RenderTexture(w * 2, h * 2, 24, RenderTextureFormat.ARGB32);
        var prev = cam.targetTexture;
        cam.targetTexture = rt; cam.Render(); cam.Render(); // first render after a rebuild can miss freshly created meshes
        RenderTexture.active = rt;
        var big = new Texture2D(w * 2, h * 2, TextureFormat.RGB24, false);
        big.ReadPixels(new Rect(0, 0, w * 2, h * 2), 0, 0); big.Apply();
        cam.targetTexture = prev; RenderTexture.active = null;
        // 2x supersample -> downscale for crisp thumbnails
        var small = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(big, small);
        RenderTexture.active = small;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply();
        RenderTexture.active = null;
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(rt); Object.DestroyImmediate(small); Object.DestroyImmediate(big); Object.DestroyImmediate(tex);
    }

    static void Tick()
    {
        if (EditorApplication.timeSinceStartup < _until) return;
        if (Steps.Count == 0) { EditorApplication.update -= Tick; return; }
        try { Steps.Dequeue()(); } catch (System.Exception e) { Debug.LogException(e); }
    }

    static void Shot(Camera cam, string path)
    {
        var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
        var prev = cam.targetTexture;
        cam.targetTexture = rt; cam.Render();
        RenderTexture.active = rt;
        var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0); tex.Apply();
        cam.targetTexture = prev; RenderTexture.active = null;
        File.WriteAllBytes(path, tex.EncodeToJPG(88));
        Object.DestroyImmediate(rt); Object.DestroyImmediate(tex);
    }
}
