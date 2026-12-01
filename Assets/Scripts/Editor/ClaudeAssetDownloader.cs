// Editor-only helper: downloads free (CC0) assets into the project in the background.
// Used to fetch Poly Haven models / textures / HDRIs. Safe to delete when done.
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

public static class ClaudeAssetDownloader
{
    public const string StatusFile = "Temp/claude_dl_status.txt";
    const int MaxParallel = 4;
    const string UA = "AegisMechDemo-UnityEditor/1.0";

    class Job { public string url, path, kind, arg, res; }

    static readonly Queue<Job> Queue = new Queue<Job>();
    static readonly List<KeyValuePair<Job, UnityWebRequest>> Active = new List<KeyValuePair<Job, UnityWebRequest>>();
    static readonly List<string> Failed = new List<string>();
    static int _done, _skipped;
    static bool _hooked;

    public static void Enqueue(string url, string path)
    {
        Queue.Enqueue(new Job { url = url, path = path, kind = "file" });
        Hook();
    }

    /// Fetch catalog JSON (e.g. type=models) into Temp for inspection.
    public static void FetchCatalog(string type)
    {
        Queue.Enqueue(new Job { url = "https://api.polyhaven.com/assets?type=" + type, path = "Temp/ph_" + type + ".json", kind = "file" });
        Hook();
    }

    /// Download a Poly Haven glTF model (with bin + textures) at resolution res (1k/2k) into destDir/id/.
    public static void PolyHavenModel(string id, string res, string destDir)
    {
        Queue.Enqueue(new Job { url = "https://api.polyhaven.com/files/" + id, path = "Temp/ph_files_" + id + ".json", kind = "phmodel", arg = destDir + "/" + id, res = res });
        Hook();
    }

    /// Download a Poly Haven texture set (diff, nor_gl, rough/arm) as jpg.
    public static void PolyHavenTexture(string id, string res, string destDir)
    {
        string b = "https://dl.polyhaven.org/file/ph-assets/Textures/jpg/" + res + "/" + id + "/" + id;
        string d = destDir + "/" + id + "/" + id;
        Enqueue(b + "_diff_" + res + ".jpg", d + "_diff_" + res + ".jpg");
        Enqueue(b + "_nor_gl_" + res + ".jpg", d + "_nor_gl_" + res + ".jpg");
        Enqueue(b + "_arm_" + res + ".jpg", d + "_arm_" + res + ".jpg");
    }

    public static void PolyHavenHdri(string id, string res, string destDir)
    {
        Enqueue("https://dl.polyhaven.org/file/ph-assets/HDRIs/hdr/" + res + "/" + id + "_" + res + ".hdr", destDir + "/" + id + "_" + res + ".hdr");
    }

    static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        _done = 0; _skipped = 0; Failed.Clear();
        EditorApplication.update += Tick;
        WriteStatus("running");
    }

    static void Tick()
    {
        while (Active.Count < MaxParallel && Queue.Count > 0)
        {
            var j = Queue.Dequeue();
            if (j.kind == "file" && File.Exists(j.path) && new FileInfo(j.path).Length > 0 && !j.path.StartsWith("Temp/")) { _skipped++; continue; }
            var dir = Path.GetDirectoryName(j.path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var r = UnityWebRequest.Get(j.url);
            r.SetRequestHeader("User-Agent", UA);
            r.downloadHandler = new DownloadHandlerFile(j.path) { removeFileOnAbort = true };
            r.timeout = 300;
            r.SendWebRequest();
            Active.Add(new KeyValuePair<Job, UnityWebRequest>(j, r));
        }

        for (int i = Active.Count - 1; i >= 0; i--)
        {
            var j = Active[i].Key; var r = Active[i].Value;
            if (!r.isDone) continue;
            Active.RemoveAt(i);
            if (r.result != UnityWebRequest.Result.Success)
            {
                Failed.Add(j.url + " -> " + r.error);
                if (File.Exists(j.path) && j.kind == "file") { try { File.Delete(j.path); } catch { } }
            }
            else
            {
                _done++;
                if (j.kind == "phmodel") ExpandModel(j);
            }
            r.Dispose();
        }

        if (Queue.Count == 0 && Active.Count == 0)
        {
            EditorApplication.update -= Tick;
            _hooked = false;
            WriteStatus("finished");
            AssetDatabase.Refresh();
        }
        else WriteStatus("running");
    }

    static void ExpandModel(Job j)
    {
        string json = File.ReadAllText(j.path);
        var main = Regex.Match(json, "\"url\"\\s*:\\s*\"([^\"]+_" + j.res + "\\.gltf)\"");
        if (!main.Success) { Failed.Add("no gltf " + j.res + " for " + j.arg); return; }
        string gl = main.Groups[1].Value;
        Queue.Enqueue(new Job { url = gl, path = j.arg + "/" + Path.GetFileName(gl), kind = "file" });
        var seen = new HashSet<string>();
        foreach (Match m in Regex.Matches(json, "\"([^\"]+\\.(?:bin|jpg|png))\"\\s*:\\s*\\{[^}]*?\"url\"\\s*:\\s*\"([^\"]+)\""))
        {
            string key = m.Groups[1].Value;
            bool isTex = key.EndsWith(".jpg") || key.EndsWith(".png");
            if (isTex && !key.Contains("_" + j.res + ".")) continue;
            if (!seen.Add(key)) continue;
            Queue.Enqueue(new Job { url = m.Groups[2].Value, path = j.arg + "/" + key, kind = "file" });
        }
    }

    static void WriteStatus(string state)
    {
        var sb = new StringBuilder();
        sb.AppendLine("state=" + state + " done=" + _done + " skipped=" + _skipped + " queued=" + Queue.Count + " active=" + Active.Count + " failed=" + Failed.Count);
        foreach (var f in Failed) sb.AppendLine("FAIL " + f);
        try { File.WriteAllText(StatusFile, sb.ToString()); } catch { }
    }
}
