using System;
using System.IO;
using System.Text;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;
using MechChess.Chess3D;
using MechChess.UI;

namespace MechChess.Multiplayer
{
    [Serializable]
    public class LichessPlayingResponse
    {
        public LichessNowPlaying[] nowPlaying;
        public int nbMyTurn;
    }

    [Serializable]
    public class LichessNowPlaying
    {
        public string fullId;
        public string gameId;
        public string fen;
        public string color;
        public string lastMove;
        public bool isMyTurn;
        public int secondsLeft;
        public LichessPlayer opponent;
    }

    [Serializable]
    public class LichessGameState
    {
        public string type;
        public string id;
        public string speed;
        public string moves;
        public string status; // "created", "started", "mate", "resign", "outoftime", "draw", "aborted"
        public string winner; // "white", "black"
        public LichessPlayer white;
        public LichessPlayer black;
    }

    [Serializable]
    public class LichessPlayer
    {
        public string id;
        public string name;
        public string username;
        public int rating = 1500;
    }

    [Serializable]
    public class LichessAccountProfile
    {
        public string id;
        public string username;
        public LichessAccountPerfs perfs;
    }

    [Serializable]
    public class LichessAccountPerfs
    {
        public LichessPerfItem rapid;
        public LichessPerfItem blitz;
        public LichessPerfItem classical;
    }

    [Serializable]
    public class LichessPerfItem
    {
        public int rating = 1500;
    }

    /// <summary>
    /// Lichess Online Bridge for AegisMech AR:
    /// Connects the 3D Mech AR board directly to real human players on Lichess.org via the official Lichess Board API.
    /// - Auto-bootstraps at runtime so LichessBridge.Instance is always ready in every scene.
    /// - Supports Rapid human matchmaking (10+0, 15+10), direct Lichess username challenges, and Stockfish challenges.
    /// - Synchronizes ply-by-ply UCI moves (including castling, en passant, promotion) and live server clocks.
    /// </summary>
    public class LichessBridge : MonoBehaviour
    {
        private static LichessBridge _instance;
        private static bool _isQuitting = false;

        public static LichessBridge Instance
        {
            get
            {
                if (_instance == null && !_isQuitting && Application.isPlaying)
                {
                    EnsureInstance();
                }
                return _instance;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void AutoBootstrap()
        {
            _isQuitting = false;
            EnsureInstance();
        }

        public static LichessBridge EnsureInstance()
        {
            if (_instance != null) return _instance;
            var existing = FindFirstObjectByType<LichessBridge>();
            if (existing != null)
            {
                _instance = existing;
                return _instance;
            }

            GameObject go = new GameObject("LichessBridgeController");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<LichessBridge>();
            return _instance;
        }

        private const string PrefsKeyLichessToken = "MECH_LICHESS_TOKEN_SEC";
        private const string PrefsKeyLichessTokenLegacy = "MECH_LICHESS_TOKEN";
        private const string LichessApiBase = "https://lichess.org/api";
        private static readonly byte[] ObfKey = Encoding.UTF8.GetBytes("AegisMechAR_SecKey_2026");

        [Header("State")]
        public bool IsInLichessMatch { get; private set; } = false;
        public bool IsSeekingMatch { get; private set; } = false;
        public string ActiveGameId { get; private set; } = "";
        public bool IsPlayerWhite { get; private set; } = true;
        public string OpponentName { get; private set; } = "Lichess Player";
        public int OpponentElo { get; private set; } = 1500;
        public bool IsMyTurn { get; private set; } = true;
        public string ActiveTimeControlLabel { get; private set; } = "10 + 0";
        public int LastMoveCount => _lastMoveCount;

        [Header("Linked Account")]
        public string LinkedUsername { get; private set; } = "";
        public int LinkedElo { get; private set; } = 1500;
        public bool IsProfileLoaded { get; private set; } = false;
        public event Action<bool, string, int> OnAccountProfileUpdated; // success, username, elo

        public event Action<string, int, bool> OnGameStarted; // oppName, oppElo, isWhite
        public event Action<string, string> OnOpponentMoved;   // uciMove, san
        public event Action<float, float> OnClocksUpdated;     // whiteSeconds, blackSeconds
        public event Action<string, int, int, string> OnGameEnded; // result ("win"/"loss"/"draw"/"aborted"), eloChange, goldGained, endReason

        private Coroutine _pollGameCoroutine;
        private Coroutine _streamCoroutine;
        private Coroutine _seekHttpCoroutine;

        private UnityWebRequest _activeSeekRequest;
        private UnityWebRequest _activeStreamRequest;

        private readonly List<string> _appliedMoves = new List<string>();
        private readonly HashSet<string> _ignoredExistingGameIds = new HashSet<string>();
        private int _lastMoveCount = 0;
        private float _matchStartTime = 0f;
        private bool _isEndingSession = false;

        private void Awake()
        {
            if (_instance == null)
            {
                _instance = this;
                DontDestroyOnLoad(gameObject);
                SyncLocalEnvTokenIfPresent();

                if (HasToken)
                {
                    FetchAccountProfile();
                }
                else
                {
                    StartCoroutine(FetchBridgeTokenFromServerCoroutine());
                }
            }
            else if (_instance != this)
            {
                Destroy(this);
            }
        }

        private void SyncLocalEnvTokenIfPresent()
        {
            try
            {
                string localPath = Path.Combine(Application.dataPath, "..", ".env.local");
                if (File.Exists(localPath))
                {
                    string raw = File.ReadAllText(localPath);
                    string extracted = ExtractLipToken(raw);
                    if (!string.IsNullOrEmpty(extracted))
                    {
                        SaveTokenInternal(extracted, fetchProfile: false);
                        Debug.Log("[Lichess] Local token synced from .env.local.");
                        return;
                    }
                }

                TextAsset bundled = Resources.Load<TextAsset>("lichess_bridge_key");
                if (bundled != null)
                {
                    string extracted = ExtractLipToken(bundled.text);
                    if (!string.IsNullOrEmpty(extracted))
                    {
                        SaveTokenInternal(extracted, fetchProfile: false);
                        Debug.Log("[Lichess] Token synced from bundled Resources/lichess_bridge_key.");
                    }
                }
            }
            catch { }
        }

        private IEnumerator FetchBridgeTokenFromServerCoroutine()
        {
            string host = OnlineMultiplayerManager.GetCurrentServerHost();
            if (string.IsNullOrEmpty(host)) yield break;

            string scheme = (host.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || host.StartsWith("127.0.0.1"))
                ? "http://" : "https://";
            string url = $"{scheme}{host}/api/lichess/bridge-config";

            using (UnityWebRequest req = UnityWebRequest.Get(url))
            {
                req.timeout = 45; // Tolerate Render Free cold start
                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success && req.downloadHandler != null)
                {
                    string token = ExtractStringField(req.downloadHandler.text, "token");
                    if (!string.IsNullOrEmpty(token) && token.StartsWith("lip_", StringComparison.Ordinal))
                    {
                        SaveToken(token);
                        Debug.Log("[Lichess] Bridge token synced from Render server for mobile/APK matchmaking.");
                    }
                }
            }
        }

        private static string ExtractLipToken(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string[] lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("#")) continue;
                int eq = trimmed.IndexOf('=');
                if (eq > 0) trimmed = trimmed.Substring(eq + 1).Trim().Trim('"', '\'');
                if (trimmed.StartsWith("lip_", StringComparison.Ordinal))
                {
                    return trimmed;
                }
            }
            return "";
        }

        public string GetSavedToken()
        {
            string enc = PlayerPrefs.GetString(PrefsKeyLichessToken, "");
            if (!string.IsNullOrEmpty(enc))
            {
                try
                {
                    byte[] cipherBytes = Convert.FromBase64String(enc);
                    byte[] plainBytes = new byte[cipherBytes.Length];
                    for (int i = 0; i < cipherBytes.Length; i++)
                    {
                        plainBytes[i] = (byte)(cipherBytes[i] ^ ObfKey[i % ObfKey.Length]);
                    }
                    string decoded = Encoding.UTF8.GetString(plainBytes).Trim();
                    if (!string.IsNullOrEmpty(decoded)) return decoded;
                }
                catch { }
            }

            // Fallback to .env.local if PlayerPrefs has no token yet
            try
            {
                string localPath = Path.Combine(Application.dataPath, "..", ".env.local");
                if (File.Exists(localPath))
                {
                    string extracted = ExtractLipToken(File.ReadAllText(localPath));
                    if (!string.IsNullOrEmpty(extracted))
                    {
                        SaveTokenInternal(extracted, fetchProfile: false);
                        return extracted;
                    }
                }
            }
            catch { }

            string legacy = PlayerPrefs.GetString(PrefsKeyLichessTokenLegacy, "");
            if (!string.IsNullOrEmpty(legacy))
            {
                SaveTokenInternal(legacy, fetchProfile: false);
                PlayerPrefs.DeleteKey(PrefsKeyLichessTokenLegacy);
                PlayerPrefs.Save();
                return legacy.Trim();
            }

            return "";
        }

        private void SaveTokenInternal(string clean, bool fetchProfile)
        {
            byte[] plainBytes = Encoding.UTF8.GetBytes(clean);
            byte[] cipherBytes = new byte[plainBytes.Length];
            for (int i = 0; i < plainBytes.Length; i++)
            {
                cipherBytes[i] = (byte)(plainBytes[i] ^ ObfKey[i % ObfKey.Length]);
            }
            PlayerPrefs.SetString(PrefsKeyLichessToken, Convert.ToBase64String(cipherBytes));
            PlayerPrefs.DeleteKey(PrefsKeyLichessTokenLegacy);
            PlayerPrefs.Save();

            if (fetchProfile)
            {
                FetchAccountProfile();
            }
        }

        public void SaveToken(string token)
        {
            string clean = (token ?? "").Trim();
            if (string.IsNullOrEmpty(clean))
            {
                ClearSavedToken();
                return;
            }
            SaveTokenInternal(clean, fetchProfile: true);
        }

        public void ClearSavedToken()
        {
            PlayerPrefs.DeleteKey(PrefsKeyLichessToken);
            PlayerPrefs.DeleteKey(PrefsKeyLichessTokenLegacy);
            PlayerPrefs.Save();
            LinkedUsername = "";
            LinkedElo = 1500;
            IsProfileLoaded = false;
            OnAccountProfileUpdated?.Invoke(false, "", 1500);
        }

        public void FetchAccountProfile(Action<bool, string, int> onComplete = null)
        {
            string token = GetSavedToken();
            if (string.IsNullOrEmpty(token))
            {
                LinkedUsername = "";
                LinkedElo = 1500;
                IsProfileLoaded = false;
                onComplete?.Invoke(false, "", 1500);
                return;
            }

            StartCoroutine(FetchAccountProfileRoutine(token, onComplete));
        }

        private IEnumerator FetchAccountProfileRoutine(string token, Action<bool, string, int> onComplete)
        {
            string url = $"{LichessApiBase}/account";
            using (UnityWebRequest req = UnityWebRequest.Get(url))
            {
                req.SetRequestHeader("Authorization", "Bearer " + token);
                req.timeout = 8;
                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    try
                    {
                        string json = req.downloadHandler.text;
                        var profile = JsonUtility.FromJson<LichessAccountProfile>(json);
                        if (profile != null && (!string.IsNullOrEmpty(profile.username) || !string.IsNullOrEmpty(profile.id)))
                        {
                            LinkedUsername = !string.IsNullOrEmpty(profile.username) ? profile.username : profile.id;
                            if (profile.perfs != null && profile.perfs.rapid != null && profile.perfs.rapid.rating > 0)
                            {
                                LinkedElo = profile.perfs.rapid.rating;
                            }
                            else if (profile.perfs != null && profile.perfs.classical != null && profile.perfs.classical.rating > 0)
                            {
                                LinkedElo = profile.perfs.classical.rating;
                            }
                            else if (profile.perfs != null && profile.perfs.blitz != null && profile.perfs.blitz.rating > 0)
                            {
                                LinkedElo = profile.perfs.blitz.rating;
                            }
                            IsProfileLoaded = true;
                            Debug.Log($"[Lichess] Profile connected: {LinkedUsername} (Elo: {LinkedElo})");
                            OnAccountProfileUpdated?.Invoke(true, LinkedUsername, LinkedElo);
                            onComplete?.Invoke(true, LinkedUsername, LinkedElo);
                            yield break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[Lichess] Error parsing profile: {ex.Message}");
                    }
                }

                IsProfileLoaded = false;
                OnAccountProfileUpdated?.Invoke(false, "", 1500);
                onComplete?.Invoke(false, "", 1500);
            }
        }

        public bool HasToken => !string.IsNullOrEmpty(GetSavedToken());

        public void ResignMatch(Action<bool> onComplete = null)
        {
            if (!IsInLichessMatch || string.IsNullOrEmpty(ActiveGameId))
            {
                onComplete?.Invoke(false);
                return;
            }

            string gid = ActiveGameId;
            StartCoroutine(ResignMatchRoutine(gid, onComplete));
        }

        private IEnumerator ResignMatchRoutine(string gameId, Action<bool> onComplete)
        {
            string token = GetSavedToken();
            string url = $"{LichessApiBase}/board/game/{gameId}/resign";

            using (UnityWebRequest req = UnityWebRequest.PostWwwForm(url, ""))
            {
                if (!string.IsNullOrEmpty(token))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + token);
                }
                req.timeout = 5;
                yield return req.SendWebRequest();

                bool ok = (req.result == UnityWebRequest.Result.Success);
                Debug.Log($"[Lichess] Resign sent for game {gameId}: {ok} ({req.responseCode})");

                EndGameSession("loss", "resign");
                onComplete?.Invoke(ok);
            }
        }

        private void AbortPendingSeekHttp()
        {
            IsSeekingMatch = false;
            if (_activeSeekRequest != null)
            {
                try { _activeSeekRequest.Abort(); } catch { }
                _activeSeekRequest = null;
            }
            if (_seekHttpCoroutine != null)
            {
                StopCoroutine(_seekHttpCoroutine);
                _seekHttpCoroutine = null;
            }
            if (_pollGameCoroutine != null)
            {
                StopCoroutine(_pollGameCoroutine);
                _pollGameCoroutine = null;
            }
        }

        private void AbortGameStreamHttp()
        {
            if (_activeStreamRequest != null)
            {
                try { _activeStreamRequest.Abort(); } catch { }
                _activeStreamRequest = null;
            }
            if (_streamCoroutine != null)
            {
                StopCoroutine(_streamCoroutine);
                _streamCoroutine = null;
            }
        }

        public void CancelMatch()
        {
            if (IsInLichessMatch && !string.IsNullOrEmpty(ActiveGameId))
            {
                ResignMatch();
                return;
            }

            AbortPendingSeekHttp();
            AbortGameStreamHttp();
            IsInLichessMatch = false;
            ActiveGameId = "";
        }

        private void OnApplicationQuit()
        {
            _isQuitting = true;
            AbortPendingSeekHttp();

            if (IsInLichessMatch && !string.IsNullOrEmpty(ActiveGameId))
            {
                try
                {
                    string token = GetSavedToken();
                    if (!string.IsNullOrEmpty(token))
                    {
                        string url = $"{LichessApiBase}/board/game/{ActiveGameId}/resign";
                        var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                        req.Method = "POST";
                        req.Headers["Authorization"] = "Bearer " + token;
                        req.ContentLength = 0;
                        req.Timeout = 1500;
                        using (var resp = req.GetResponse()) { }
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// Seeks a live match against a real human player on Lichess.org.
        /// Note: Lichess Board API requires Rapid/Classical time controls (>= 8+0, e.g. 10+0 or 15+10).
        /// </summary>
        public void SeekHumanMatch(int timeMinutes, int incrementSec, Action<bool, string> onComplete)
        {
            SeekHumanMatch(timeMinutes, incrementSec, rated: true, onComplete: onComplete);
        }

        public void SeekHumanMatch(int timeMinutes = 10, int incrementSec = 0, int targetElo = 1500, Action<bool, string> onComplete = null)
        {
            SeekHumanMatch(timeMinutes, incrementSec, rated: true, onComplete: onComplete);
        }

        public void SeekHumanMatch(int timeMinutes, int incrementSec, bool rated, Action<bool, string> onComplete = null)
        {
            if (IsInLichessMatch)
            {
                onComplete?.Invoke(true, AegisLocalization.T("Đang trong trận đấu Lichess!", "Already in a Lichess match!"));
                return;
            }

            string token = GetSavedToken();
            if (string.IsNullOrEmpty(token))
            {
                onComplete?.Invoke(false, AegisLocalization.T(
                    "Chưa có Lichess Token! Hãy dán Personal Token (quyền board:play) để ghép đấu với kỳ thủ Lichess.",
                    "Missing Lichess Token! Paste a Personal Token (board:play scope) to play on Lichess."
                ));
                return;
            }

            // Ensure valid Board API Rapid minimum (time*60 + increment*40 >= 480)
            int safeMinutes = Mathf.Max(8, timeMinutes);
            int safeInc = Mathf.Max(0, incrementSec);
            ActiveTimeControlLabel = $"{safeMinutes} + {safeInc}";

            AbortPendingSeekHttp();
            AbortGameStreamHttp();
            IsSeekingMatch = true;

            _pollGameCoroutine = StartCoroutine(PollActiveGameRoutine(onComplete));
            _seekHttpCoroutine = StartCoroutine(SeekMatchRoutine(safeMinutes, safeInc, rated, onComplete));
        }

        /// <summary>
        /// Sends a direct real-time challenge to a specific Lichess.org username!
        /// </summary>
        public void ChallengeLichessUser(string targetUsername, int timeMinutes = 10, int incrementSec = 0, bool rated = false, Action<bool, string> onComplete = null)
        {
            string cleanUser = (targetUsername ?? "").Trim();
            if (string.IsNullOrEmpty(cleanUser))
            {
                onComplete?.Invoke(false, AegisLocalization.T("Vui lòng nhập username Lichess cần thách đấu!", "Please enter a Lichess username to challenge!"));
                return;
            }

            string token = GetSavedToken();
            if (string.IsNullOrEmpty(token))
            {
                onComplete?.Invoke(false, AegisLocalization.T("Vui lòng kết nối Lichess Token trước khi thách đấu!", "Please connect your Lichess Token first!"));
                return;
            }

            int safeMinutes = Mathf.Max(10, timeMinutes);
            int safeInc = Mathf.Max(0, incrementSec);
            ActiveTimeControlLabel = $"{safeMinutes} + {safeInc}";

            AbortPendingSeekHttp();
            AbortGameStreamHttp();
            IsSeekingMatch = true;

            _pollGameCoroutine = StartCoroutine(PollActiveGameRoutine(onComplete));
            _seekHttpCoroutine = StartCoroutine(ChallengeUserRoutine(cleanUser, safeMinutes, safeInc, rated, onComplete));
        }

        public void ChallengeLichessAI(int aiLevel = 3, Action<bool, string> onComplete = null)
        {
            ActiveTimeControlLabel = "10 + 0";
            AbortPendingSeekHttp();
            AbortGameStreamHttp();
            StartCoroutine(ChallengeAiRoutine(aiLevel, onComplete));
        }

        private IEnumerator PollActiveGameRoutine(Action<bool, string> onComplete)
        {
            string token = GetSavedToken();
            if (string.IsNullOrEmpty(token)) yield break;

            string url = $"{LichessApiBase}/account/playing";
            _ignoredExistingGameIds.Clear();

            // Snapshot any pre-existing games on this bridge account so we only join the newly matched game
            using (UnityWebRequest snapReq = UnityWebRequest.Get(url))
            {
                snapReq.SetRequestHeader("Authorization", "Bearer " + token);
                snapReq.timeout = 4;
                yield return snapReq.SendWebRequest();
                if (snapReq.result == UnityWebRequest.Result.Success && snapReq.downloadHandler != null)
                {
                    try
                    {
                        var existing = JsonUtility.FromJson<LichessPlayingResponse>(snapReq.downloadHandler.text);
                        if (existing != null && existing.nowPlaying != null)
                        {
                            foreach (var g in existing.nowPlaying)
                            {
                                if (g != null && !string.IsNullOrEmpty(g.gameId))
                                    _ignoredExistingGameIds.Add(g.gameId);
                            }
                        }
                    }
                    catch { }
                }
            }

            float timeout = 120f;
            float startTime = Time.unscaledTime;

            while (!IsInLichessMatch && IsSeekingMatch && (Time.unscaledTime - startTime < timeout))
            {
                using (UnityWebRequest req = UnityWebRequest.Get(url))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + token);
                    req.timeout = 5;
                    yield return req.SendWebRequest();

                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        string json = req.downloadHandler.text;
                        if (!string.IsNullOrEmpty(json) && json.Contains("\"gameId\":"))
                        {
                            bool ok = ParseAndStartFromNowPlaying(json);
                            if (ok && IsInLichessMatch)
                            {
                                onComplete?.Invoke(true, AegisLocalization.T(
                                    $"Đã ghép trận Lichess với {OpponentName} (Elo {OpponentElo})!",
                                    $"Matched on Lichess vs {OpponentName} (Elo {OpponentElo})!"
                                ));
                                yield break;
                            }
                        }
                    }
                }
                yield return new WaitForSecondsRealtime(1.0f);
            }
        }

        private IEnumerator SeekMatchRoutine(int timeMinutes, int incrementSec, bool rated, Action<bool, string> onComplete)
        {
            string token = GetSavedToken();
            if (string.IsNullOrEmpty(token)) yield break;

            string url = $"{LichessApiBase}/board/seek";
            WWWForm form = new WWWForm();
            form.AddField("time", timeMinutes);
            form.AddField("increment", incrementSec);
            form.AddField("rated", rated ? "true" : "false");

            Debug.Log($"[Lichess] Seeking human match on Lichess ({timeMinutes}+{incrementSec}, rated={rated})...");
            onComplete?.Invoke(true, AegisLocalization.T(
                $"Đang tìm kỳ thủ thực trên Lichess.org ({timeMinutes}+{incrementSec})...",
                $"Seeking human opponent on Lichess.org ({timeMinutes}+{incrementSec})..."
            ));

            using (UnityWebRequest req = UnityWebRequest.Post(url, form))
            {
                _activeSeekRequest = req;
                req.SetRequestHeader("Authorization", "Bearer " + token);
                req.timeout = 120;

                yield return req.SendWebRequest();

                if (_activeSeekRequest == req) _activeSeekRequest = null;

                if (req.result != UnityWebRequest.Result.Success && !IsInLichessMatch && IsSeekingMatch)
                {
                    IsSeekingMatch = false;
                    string err = (req.downloadHandler != null && !string.IsNullOrEmpty(req.downloadHandler.text))
                        ? req.downloadHandler.text
                        : req.error;
                    Debug.LogWarning($"[Lichess] Seek response: {err}");

                    if (err != null && (err.Contains("Banned from playing") || err.Contains("Too many aborts")))
                    {
                        int mins = 15;
                        if (TryExtractIntField(err, "minutes", out int parsedMins) && parsedMins > 0) mins = parsedMins;
                        onComplete?.Invoke(false, AegisLocalization.T(
                            $"Lichess tạm khóa ghép ngẫu nhiên {mins} phút (do hủy ván trước đó). Bạn vẫn có thể Thách Đấu theo tên hoặc Đấu Stockfish!",
                            $"Lichess paused random seek for {mins}m (prior aborts). You can still Challenge by username or play Stockfish!"
                        ));
                    }
                    else if (req.responseCode == 401)
                    {
                        onComplete?.Invoke(false, AegisLocalization.T(
                            "Token Lichess không hợp lệ hoặc đã hết hạn! Hãy kiểm tra lại Personal Token.",
                            "Invalid or expired Lichess Token! Please check your Personal Token."
                        ));
                    }
                    else
                    {
                        onComplete?.Invoke(false, $"Lichess: {err}");
                    }
                }
            }
        }

        private IEnumerator ChallengeUserRoutine(string targetUsername, int timeMinutes, int incrementSec, bool rated, Action<bool, string> onComplete)
        {
            string token = GetSavedToken();
            if (string.IsNullOrEmpty(token)) yield break;

            string url = $"{LichessApiBase}/challenge/{UnityWebRequest.EscapeURL(targetUsername)}";
            WWWForm form = new WWWForm();
            form.AddField("rated", rated ? "true" : "false");
            form.AddField("clock.limit", timeMinutes * 60);
            form.AddField("clock.increment", incrementSec);
            form.AddField("keepAliveStream", "true");

            onComplete?.Invoke(true, AegisLocalization.T(
                $"Đã gửi lời mời tới '{targetUsername}' trên Lichess.org! Đang chờ đối thủ chấp nhận...",
                $"Challenge sent to '{targetUsername}' on Lichess.org! Waiting for acceptance..."
            ));

            using (UnityWebRequest req = UnityWebRequest.Post(url, form))
            {
                _activeSeekRequest = req;
                req.SetRequestHeader("Authorization", "Bearer " + token);
                req.timeout = 90;

                yield return req.SendWebRequest();

                if (_activeSeekRequest == req) _activeSeekRequest = null;

                if (!IsInLichessMatch && IsSeekingMatch)
                {
                    string body = req.downloadHandler != null ? req.downloadHandler.text : "";
                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        IsSeekingMatch = false;
                        onComplete?.Invoke(false, AegisLocalization.T(
                            $"Không thể mời '{targetUsername}' (kiểm tra đúng username Lichess): {(string.IsNullOrEmpty(body) ? req.error : body)}",
                            $"Could not challenge '{targetUsername}': {(string.IsNullOrEmpty(body) ? req.error : body)}"
                        ));
                    }
                    else if (body.Contains("declined"))
                    {
                        IsSeekingMatch = false;
                        onComplete?.Invoke(false, AegisLocalization.T(
                            $"Kỳ thủ '{targetUsername}' đã từ chối lời mời trên Lichess.",
                            $"'{targetUsername}' declined the Lichess challenge."
                        ));
                    }
                }
            }
        }

        private bool ParseAndStartFromNowPlaying(string json)
        {
            try
            {
                var resp = JsonUtility.FromJson<LichessPlayingResponse>(json);
                if (resp != null && resp.nowPlaying != null && resp.nowPlaying.Length > 0)
                {
                    LichessNowPlaying game = null;
                    foreach (var candidate in resp.nowPlaying)
                    {
                        if (candidate != null && !string.IsNullOrEmpty(candidate.gameId) && !_ignoredExistingGameIds.Contains(candidate.gameId))
                        {
                            game = candidate;
                            break;
                        }
                    }
                    if (game == null) return false;
                    string gid = game.gameId;
                    bool isWhite = (game.color == "white");
                    string oppName = "Lichess Player";
                    int oppElo = 1500;

                    if (game.opponent != null)
                    {
                        if (!string.IsNullOrEmpty(game.opponent.username)) oppName = game.opponent.username;
                        else if (!string.IsNullOrEmpty(game.opponent.name)) oppName = game.opponent.name;
                        if (game.opponent.rating > 0) oppElo = game.opponent.rating;
                    }

                    if (!string.IsNullOrEmpty(gid))
                    {
                        StartGameSession(gid, isWhite, oppName, oppElo);
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Lichess] JsonUtility parse error: {ex.Message}. Trying fallback parser...");
            }

            try
            {
                string gid = ExtractStringField(json, "gameId");
                string colorStr = ExtractStringField(json, "color");
                string oppName = ExtractStringField(json, "username");
                if (string.IsNullOrEmpty(oppName)) oppName = ExtractStringField(json, "name");
                if (string.IsNullOrEmpty(oppName)) oppName = "Lichess Player";

                int oppElo = 1500;
                if (TryExtractIntField(json, "rating", out int r) && r > 0) oppElo = r;

                if (!string.IsNullOrEmpty(gid))
                {
                    bool isWhite = string.IsNullOrEmpty(colorStr) || colorStr.Equals("white", StringComparison.OrdinalIgnoreCase);
                    StartGameSession(gid, isWhite, oppName, oppElo);
                    return true;
                }
            }
            catch { }

            return false;
        }

        private IEnumerator ChallengeAiRoutine(int aiLevel, Action<bool, string> onComplete)
        {
            string token = GetSavedToken();
            if (string.IsNullOrEmpty(token))
            {
                onComplete?.Invoke(false, AegisLocalization.T("Vui lòng nhập Lichess Token trước!", "Please enter your Lichess Token first!"));
                yield break;
            }

            string url = $"{LichessApiBase}/challenge/ai";
            WWWForm form = new WWWForm();
            form.AddField("level", Mathf.Clamp(aiLevel, 1, 8));
            form.AddField("clock.limit", 600);
            form.AddField("clock.increment", 0);

            using (UnityWebRequest req = UnityWebRequest.Post(url, form))
            {
                req.SetRequestHeader("Authorization", "Bearer " + token);
                req.timeout = 15;

                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    string json = req.downloadHandler.text;
                    string gid = "";
                    try
                    {
                        var state = JsonUtility.FromJson<LichessGameState>(json);
                        if (state != null && !string.IsNullOrEmpty(state.id)) gid = state.id;
                    }
                    catch { }

                    if (string.IsNullOrEmpty(gid)) gid = ExtractStringField(json, "id");

                    bool isWhite = true;
                    string playerObjColor = ExtractStringField(json, "player");
                    if (!string.IsNullOrEmpty(playerObjColor))
                        isWhite = playerObjColor.Equals("white", StringComparison.OrdinalIgnoreCase);

                    if (!string.IsNullOrEmpty(gid))
                    {
                        StartGameSession(gid, isWhite, $"Stockfish Lichess (Lv.{aiLevel})", 1000 + aiLevel * 180);
                        onComplete?.Invoke(true, $"Đã vào ván đấu với Lichess Stockfish Lv.{aiLevel}!");
                    }
                    else
                    {
                        onComplete?.Invoke(false, "Không đọc được mã trận từ Lichess.");
                    }
                }
                else
                {
                    string err = req.downloadHandler != null ? req.downloadHandler.text : req.error;
                    onComplete?.Invoke(false, $"Lỗi tạo trận Lichess AI: {err}");
                }
            }
        }

        public void StartGameSession(string gameId, bool playerIsWhite, string oppName, int oppElo)
        {
            AbortPendingSeekHttp();
            AbortGameStreamHttp();

            ActiveGameId = gameId;
            IsPlayerWhite = playerIsWhite;
            OpponentName = string.IsNullOrEmpty(oppName) ? "Lichess Opponent" : oppName;
            OpponentElo = oppElo > 0 ? oppElo : 1500;
            IsInLichessMatch = true;
            IsMyTurn = playerIsWhite;
            _isEndingSession = false;
            _appliedMoves.Clear();
            _lastMoveCount = 0;
            _matchStartTime = Time.time;

            Debug.Log($"[Lichess] Game started! ID: {gameId} | PlayerWhite: {playerIsWhite} | Opponent: {OpponentName} (Elo: {OpponentElo})");
            OnGameStarted?.Invoke(OpponentName, OpponentElo, IsPlayerWhite);

            _streamCoroutine = StartCoroutine(StreamGameRoutine(gameId));
        }

        private IEnumerator StreamGameRoutine(string gameId)
        {
            string token = GetSavedToken();
            string streamUrl = $"{LichessApiBase}/board/game/stream/{gameId}";
            float lastPollTime = 0f;

            using (UnityWebRequest req = UnityWebRequest.Get(streamUrl))
            {
                _activeStreamRequest = req;
                if (!string.IsNullOrEmpty(token))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + token);
                }
                req.downloadHandler = new DownloadHandlerBuffer();
                var op = req.SendWebRequest();

                int processedBytes = 0;
                while (!op.isDone && IsInLichessMatch && ActiveGameId == gameId)
                {
                    if (req.downloadHandler != null && req.downloadHandler.data != null)
                    {
                        int currentLen = req.downloadHandler.data.Length;
                        if (currentLen > processedBytes)
                        {
                            string chunk = Encoding.UTF8.GetString(req.downloadHandler.data, processedBytes, currentLen - processedBytes);
                            processedBytes = currentLen;
                            ProcessStreamChunk(chunk);
                        }
                    }

                    if (Time.unscaledTime - lastPollTime >= 1.2f)
                    {
                        lastPollTime = Time.unscaledTime;
                        StartCoroutine(PollGameMove(gameId));
                    }

                    yield return new WaitForSecondsRealtime(0.15f);
                }

                if (_activeStreamRequest == req) _activeStreamRequest = null;

                if (IsInLichessMatch && ActiveGameId == gameId && req.downloadHandler != null && req.downloadHandler.data != null)
                {
                    int currentLen = req.downloadHandler.data.Length;
                    if (currentLen > processedBytes)
                    {
                        string chunk = Encoding.UTF8.GetString(req.downloadHandler.data, processedBytes, currentLen - processedBytes);
                        ProcessStreamChunk(chunk);
                    }
                }
            }
        }

        private IEnumerator PollGameMove(string gameId)
        {
            string token = GetSavedToken();
            if (string.IsNullOrEmpty(token) || !IsInLichessMatch || ActiveGameId != gameId) yield break;

            using (UnityWebRequest req = UnityWebRequest.Get($"{LichessApiBase}/account/playing"))
            {
                req.SetRequestHeader("Authorization", "Bearer " + token);
                req.timeout = 4;
                yield return req.SendWebRequest();

                if (!IsInLichessMatch || ActiveGameId != gameId) yield break;

                if (req.result == UnityWebRequest.Result.Success)
                {
                    string json = req.downloadHandler.text;
                    if (!string.IsNullOrEmpty(json))
                    {
                        if (!json.Contains(gameId))
                        {
                            StartCoroutine(FetchGameResult(gameId));
                            yield break;
                        }

                        try
                        {
                            var resp = JsonUtility.FromJson<LichessPlayingResponse>(json);
                            if (resp != null && resp.nowPlaying != null)
                            {
                                foreach (var p in resp.nowPlaying)
                                {
                                    if (p.gameId == gameId && !string.IsNullOrEmpty(p.lastMove))
                                    {
                                        string cleanLast = p.lastMove.Trim().ToLowerInvariant();
                                        IsMyTurn = p.isMyTurn;
                                        bool alreadyApplied = (_appliedMoves.Count > 0 && _appliedMoves[_appliedMoves.Count - 1] == cleanLast);
                                        if (p.isMyTurn && !alreadyApplied)
                                        {
                                            _appliedMoves.Add(cleanLast);
                                            _lastMoveCount = _appliedMoves.Count;
                                            Debug.Log($"[Lichess] Polled opponent move: {cleanLast}");
                                            OnOpponentMoved?.Invoke(cleanLast, cleanLast);
                                        }
                                        break;
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
        }

        private IEnumerator FetchGameResult(string gameId)
        {
            if (!IsInLichessMatch || _isEndingSession) yield break;
            string token = GetSavedToken();

            using (UnityWebRequest req = UnityWebRequest.Get($"{LichessApiBase}/board/game/stream/{gameId}"))
            {
                if (!string.IsNullOrEmpty(token)) req.SetRequestHeader("Authorization", "Bearer " + token);
                req.timeout = 5;
                yield return req.SendWebRequest();

                string result = "draw";
                string endReason = "outoftime";
                if (req.result == UnityWebRequest.Result.Success && req.downloadHandler != null)
                {
                    ParseConclusionFromJson(req.downloadHandler.text, out result, out endReason);
                }
                EndGameSession(result, endReason);
            }
        }

        private void ParseConclusionFromJson(string text, out string result, out string endReason)
        {
            result = "draw";
            endReason = "draw";
            if (string.IsNullOrEmpty(text)) return;

            if (text.Contains("\"winner\":\"white\""))
            {
                result = IsPlayerWhite ? "win" : "loss";
            }
            else if (text.Contains("\"winner\":\"black\""))
            {
                result = !IsPlayerWhite ? "win" : "loss";
            }

            if (text.Contains("\"status\":\"mate\"")) endReason = "mate";
            else if (text.Contains("\"status\":\"resign\"")) endReason = "resign";
            else if (text.Contains("\"status\":\"outoftime\"")) endReason = "outoftime";
            else if (text.Contains("\"status\":\"stalemate\"") || text.Contains("\"status\":\"draw\"")) endReason = "draw";
            else if (text.Contains("\"status\":\"aborted\""))
            {
                endReason = "aborted";
                result = "aborted";
            }
        }

        private void ProcessStreamChunk(string chunk)
        {
            if (string.IsNullOrEmpty(chunk) || !IsInLichessMatch) return;

            string[] lines = chunk.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                string trimmed = line.Trim();
                if (!trimmed.StartsWith("{")) continue;

                try
                {
                    // 1. Synchronize UCI move list ply-by-ply
                    string movesStr = ExtractStringField(trimmed, "moves");
                    if (!string.IsNullOrEmpty(movesStr))
                    {
                        string[] moveList = movesStr.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (moveList.Length > _appliedMoves.Count)
                        {
                            for (int ply = _appliedMoves.Count; ply < moveList.Length; ply++)
                            {
                                string mv = moveList[ply].Trim().ToLowerInvariant();
                                _appliedMoves.Add(mv);
                                _lastMoveCount = _appliedMoves.Count;

                                bool isWhitePly = (ply % 2 == 0);
                                bool isOpponentPly = (isWhitePly != IsPlayerWhite);
                                if (isOpponentPly)
                                {
                                    Debug.Log($"[Lichess] Stream opponent move #{ply + 1}: {mv}");
                                    OnOpponentMoved?.Invoke(mv, mv);
                                }
                            }
                        }
                        _lastMoveCount = Mathf.Max(_lastMoveCount, moveList.Length);
                        IsMyTurn = (moveList.Length % 2 == 0) ? IsPlayerWhite : !IsPlayerWhite;
                    }

                    // 2. Synchronize live server clocks (wtime & btime in milliseconds)
                    if (TryExtractIntField(trimmed, "wtime", out int wMs) && TryExtractIntField(trimmed, "btime", out int bMs))
                    {
                        // Ignore gigantic correspondence dummy values (> 24h)
                        if (wMs >= 0 && wMs <= 10800000 && bMs >= 0 && bMs <= 10800000)
                        {
                            OnClocksUpdated?.Invoke(wMs / 1000f, bMs / 1000f);
                        }
                    }

                    // 3. Detect game conclusion
                    if (trimmed.Contains("\"winner\":") || trimmed.Contains("\"status\":\"mate\"") ||
                        trimmed.Contains("\"status\":\"resign\"") || trimmed.Contains("\"status\":\"outoftime\"") ||
                        trimmed.Contains("\"status\":\"stalemate\"") || trimmed.Contains("\"status\":\"draw\"") ||
                        trimmed.Contains("\"status\":\"aborted\""))
                    {
                        ParseConclusionFromJson(trimmed, out string result, out string streamReason);
                        EndGameSession(result, streamReason);
                        break;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[Lichess] Error processing stream chunk: {e.Message}");
                }
            }
        }

        private static string ExtractStringField(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return "";
            string needle = $"\"{key}\":\"";
            int idx = json.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            int start = idx + needle.Length;
            int end = json.IndexOf('"', start);
            if (end < start) return "";
            return json.Substring(start, end - start);
        }

        private static bool TryExtractIntField(string json, string key, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(json)) return false;
            string needle = $"\"{key}\":";
            int idx = json.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            int pos = idx + needle.Length;
            while (pos < json.Length && char.IsWhiteSpace(json[pos])) pos++;
            int start = pos;
            while (pos < json.Length && (char.IsDigit(json[pos]) || json[pos] == '-')) pos++;
            if (pos <= start) return false;
            return int.TryParse(json.Substring(start, pos - start), out value);
        }

        /// <summary>
        /// Sends local player's move to Lichess server (e.g. "e2e4", "e1g1", "e7e8q").
        /// </summary>
        public void SendMove(string uciMove, Action<bool> onComplete = null)
        {
            if (!IsInLichessMatch || string.IsNullOrEmpty(ActiveGameId) || string.IsNullOrEmpty(uciMove))
            {
                onComplete?.Invoke(false);
                return;
            }

            string clean = uciMove.Trim().ToLowerInvariant();
            if (_appliedMoves.Count == 0 || _appliedMoves[_appliedMoves.Count - 1] != clean)
            {
                _appliedMoves.Add(clean);
                _lastMoveCount = _appliedMoves.Count;
            }
            IsMyTurn = false;

            StartCoroutine(SendMoveRoutine(ActiveGameId, clean, onComplete));
        }

        private IEnumerator SendMoveRoutine(string gameId, string uciMove, Action<bool> onComplete)
        {
            string token = GetSavedToken();
            string url = $"{LichessApiBase}/board/game/{gameId}/move/{uciMove}";

            using (UnityWebRequest req = UnityWebRequest.PostWwwForm(url, ""))
            {
                if (!string.IsNullOrEmpty(token))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + token);
                }
                req.timeout = 8;
                yield return req.SendWebRequest();

                bool ok = (req.result == UnityWebRequest.Result.Success);
                if (ok)
                {
                    Debug.Log($"[Lichess] Move '{uciMove}' sent successfully!");
                }
                else
                {
                    string err = req.downloadHandler != null ? req.downloadHandler.text : req.error;
                    Debug.LogWarning($"[Lichess] Send move '{uciMove}' failed: {err}");
                }
                onComplete?.Invoke(ok);
            }
        }

        private void EndGameSession(string result, string endReason = "outoftime")
        {
            if (!IsInLichessMatch || _isEndingSession) return;
            _isEndingSession = true;

            AbortPendingSeekHttp();
            AbortGameStreamHttp();

            int eloDelta = (result == "win") ? 8 : (result == "loss" ? -8 : 0);
            int goldGain = (result == "win") ? 100 : 20;

            try
            {
                // Keep IsInLichessMatch = true during OnGameEnded so UIManager2D & MainMenu2D
                // resolve exact IsPlayerWhite, OpponentName, OpponentElo, and record match once.
                OnGameEnded?.Invoke(result, eloDelta, goldGain, endReason);
            }
            finally
            {
                IsInLichessMatch = false;
                ActiveGameId = "";
                _isEndingSession = false;
            }
        }
    }
}
