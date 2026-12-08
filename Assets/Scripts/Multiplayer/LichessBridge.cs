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

    public enum LichessLinkStatus
    {
        NotLinked = 0,
        Linking = 1,
        Connected = 2,
        Failed = 3
    }

    [Serializable]
    public class LichessOAuthStartResponse
    {
        public bool success;
        public string authorize_url;
        public string signup_url;
        public string state;
        public int expires_in;
    }

    [Serializable]
    public class LichessBackendAccountResponse
    {
        public bool connected;
        public bool requires_reauth;
        public string lichess_user_id;
        public string lichess_username;
        public int rapid_rating = 1500;
        public int blitz_rating = 1500;
        public int classical_rating = 1500;
        public string scope;
        public string token_status;
        public string linked_at;
    }

    [Serializable]
    public class LichessVerifyResponse
    {
        public bool success;
        public bool requires_reauth;
        public string message;
        public LichessBackendAccountResponse account;
    }

    [Serializable]
    public class LichessOAuthStatusResponse
    {
        public string status;
        public string message;
        public LichessBackendAccountResponse account;
    }

    [Serializable]
    public class LichessSeekProxyResponse
    {
        public bool ok;
        public int status_code;
        public string body;
        public int used_rating;
        public string rating_range;
    }

    /// <summary>
    /// Lichess Online Bridge for AegisMech AR:
    /// Connects the 3D Mech AR board to real human players on Lichess.org via the AegisMech backend OAuth2 PKCE proxy.
    /// - Never stores or distributes Lichess access tokens on the client / APK.
    /// - Uses per-player OAuth2 PKCE tokens encrypted at rest on the backend.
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
        private const string DeepLinkCallbackUri = "aegismech://lichess-callback";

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
        public LichessLinkStatus LinkStatus { get; private set; } = LichessLinkStatus.NotLinked;
        public string LinkedUsername { get; private set; } = "";
        public int LinkedElo { get; private set; } = 1500;
        public int LinkedRapidRating { get; private set; } = 1500;
        public int LinkedBlitzRating { get; private set; } = 1500;
        public int LinkedClassicalRating { get; private set; } = 1500;
        public bool RequiresReauth { get; private set; } = false;
        public string LastLinkError { get; private set; } = "";
        public bool IsProfileLoaded { get; private set; } = false;
        public bool IsOAuthInProgress => LinkStatus == LichessLinkStatus.Linking;
        public event Action<bool, string, int> OnAccountProfileUpdated; // success, username, elo
        public event Action<LichessLinkStatus, string> OnLinkStatusChanged; // status, message

        public event Action<string, int, bool> OnGameStarted; // oppName, oppElo, isWhite
        public event Action<string, string> OnOpponentMoved;   // uciMove, san
        public event Action<float, float> OnClocksUpdated;     // whiteSeconds, blackSeconds
        public event Action<string, int, int, string> OnGameEnded; // result ("win"/"loss"/"draw"/"aborted"), eloChange, goldGained, endReason

        private Coroutine _pollGameCoroutine;
        private Coroutine _streamCoroutine;
        private Coroutine _seekHttpCoroutine;
        private Coroutine _oauthPollCoroutine;
        private string _pendingOAuthState = "";
        private string _pendingAuthorizeUrl = "";
        private Action<bool, string> _pendingOAuthCallback;
        private bool _isCheckingOAuthStatus = false;
        private float _rateLimitUntil = 0f;
        private readonly StringBuilder _streamLineBuffer = new StringBuilder();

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
                PurgeLegacyClientTokens();
                Application.deepLinkActivated += OnDeepLinkActivated;
                if (!string.IsNullOrEmpty(Application.absoluteURL))
                {
                    OnDeepLinkActivated(Application.absoluteURL);
                }

                if (HasAegisAuth())
                {
                    FetchAccountProfile();
                }
            }
            else if (_instance != this)
            {
                Destroy(this);
            }
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                Application.deepLinkActivated -= OnDeepLinkActivated;
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (hasFocus && LinkStatus == LichessLinkStatus.Linking && !string.IsNullOrEmpty(_pendingOAuthState))
            {
                StartCoroutine(CheckOAuthStatusOnceRoutine(_pendingOAuthState));
            }
        }

        private void OnDeepLinkActivated(string url)
        {
            if (string.IsNullOrEmpty(url) || !url.StartsWith("aegismech://lichess-callback", StringComparison.OrdinalIgnoreCase))
                return;

            Debug.Log("[LichessOAuth] Received deep link callback from browser.");
            string stateParam = ExtractQueryParam(url, "state");
            if (!string.IsNullOrEmpty(stateParam))
            {
                _pendingOAuthState = stateParam;
            }
            if (!string.IsNullOrEmpty(_pendingOAuthState))
            {
                StartCoroutine(CheckOAuthStatusOnceRoutine(_pendingOAuthState));
            }
        }

        private static string ExtractQueryParam(string url, string key)
        {
            int q = url.IndexOf('?');
            if (q < 0) return "";
            string query = url.Substring(q + 1);
            foreach (string part in query.Split('&'))
            {
                string[] kv = part.Split('=');
                if (kv.Length == 2 && string.Equals(kv[0], key, StringComparison.OrdinalIgnoreCase))
                {
                    return UnityWebRequest.UnEscapeURL(kv[1]);
                }
            }
            return "";
        }

        private void PurgeLegacyClientTokens()
        {
            try
            {
                bool changed = false;
                if (PlayerPrefs.HasKey(PrefsKeyLichessToken))
                {
                    PlayerPrefs.DeleteKey(PrefsKeyLichessToken);
                    changed = true;
                }
                if (PlayerPrefs.HasKey(PrefsKeyLichessTokenLegacy))
                {
                    PlayerPrefs.DeleteKey(PrefsKeyLichessTokenLegacy);
                    changed = true;
                }
                if (changed) PlayerPrefs.Save();
            }
            catch { }
        }

        private static string GetBackendBaseUrl()
        {
            if (UserAccountManager.Instance != null && !string.IsNullOrEmpty(UserAccountManager.Instance.backendApiBaseUrl))
            {
                return UserAccountManager.Instance.backendApiBaseUrl.TrimEnd('/');
            }
            string host = OnlineMultiplayerManager.GetCurrentServerHost();
            if (string.IsNullOrEmpty(host)) return "https://aegismech-ar.onrender.com";
            string scheme = (host.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || host.StartsWith("127.0.0.1"))
                ? "http://" : "https://";
            return $"{scheme}{host}".TrimEnd('/');
        }

        private static string GetAegisJwt()
        {
            return UserAccountManager.Instance != null ? (UserAccountManager.Instance.AuthToken ?? "").Trim() : "";
        }

        private static bool HasAegisAuth()
        {
            return UserAccountManager.Instance != null
                && UserAccountManager.Instance.IsLoggedIn
                && !string.IsNullOrEmpty(GetAegisJwt());
        }

        public void ResetLocalSessionState()
        {
            CancelPendingOAuth(notify: false);
            AbortPendingSeekHttp();
            AbortGameStreamHttp();
            IsInLichessMatch = false;
            ActiveGameId = "";
            LinkedUsername = "";
            LinkedElo = 1500;
            LinkedRapidRating = 1500;
            LinkedBlitzRating = 1500;
            LinkedClassicalRating = 1500;
            LastLinkError = "";
            IsProfileLoaded = false;
            SetLinkStatus(LichessLinkStatus.NotLinked, "");
            OnAccountProfileUpdated?.Invoke(false, "", 1500);
        }

        private void SetLinkStatus(LichessLinkStatus newStatus, string message)
        {
            LinkStatus = newStatus;
            LastLinkError = (newStatus == LichessLinkStatus.Failed) ? (message ?? "") : "";
            OnLinkStatusChanged?.Invoke(newStatus, message ?? "");
        }

        public void StartLichessOAuth(bool openSignupPage = false, Action<bool, string> onComplete = null)
        {
            if (!HasAegisAuth())
            {
                string msg = AegisLocalization.T(
                    "Vui lòng đăng nhập tài khoản AegisMech trước khi liên kết Lichess.",
                    "Please sign in to your AegisMech account before linking Lichess."
                );
                SetLinkStatus(LichessLinkStatus.Failed, msg);
                onComplete?.Invoke(false, msg);
                return;
            }

            CancelPendingOAuth(notify: false);
            _pendingOAuthCallback = onComplete;
            SetLinkStatus(LichessLinkStatus.Linking, AegisLocalization.T(
                "Đang khởi tạo phiên OAuth2 PKCE với Lichess...",
                "Initializing Lichess OAuth2 PKCE session..."
            ));
            StartCoroutine(StartOAuthCoroutine(openSignupPage));
        }

        public void OpenPendingAuthorizeUrl()
        {
            if (!string.IsNullOrEmpty(_pendingAuthorizeUrl))
            {
                Application.OpenURL(_pendingAuthorizeUrl);
            }
            else
            {
                StartLichessOAuth(openSignupPage: false, onComplete: _pendingOAuthCallback);
            }
        }

        public void CancelPendingOAuth(bool notify = true)
        {
            if (_oauthPollCoroutine != null)
            {
                StopCoroutine(_oauthPollCoroutine);
                _oauthPollCoroutine = null;
            }
            _pendingOAuthState = "";
            _pendingAuthorizeUrl = "";
            var cb = _pendingOAuthCallback;
            _pendingOAuthCallback = null;

            if (LinkStatus == LichessLinkStatus.Linking)
            {
                string msg = AegisLocalization.T(
                    "Đã hủy liên kết Lichess. Bạn có thể tiếp tục liên kết lại bất cứ lúc nào.",
                    "Lichess linking cancelled. You can resume linking anytime."
                );
                SetLinkStatus(IsProfileLoaded ? LichessLinkStatus.Connected : LichessLinkStatus.NotLinked, msg);
                if (notify) cb?.Invoke(false, msg);
            }
        }

        private IEnumerator StartOAuthCoroutine(bool openSignupPage)
        {
            string url = $"{GetBackendBaseUrl()}/api/lichess/oauth/start";
            string dlUri = Application.isMobilePlatform ? DeepLinkCallbackUri : "";
            string safeDl = dlUri.Replace("\"", "\\\"");
            byte[] bodyRaw = Encoding.UTF8.GetBytes($"{{\"deep_link_uri\":\"{safeDl}\"}}");

            using (UnityWebRequest req = new UnityWebRequest(url, "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Authorization", "Bearer " + GetAegisJwt());
                req.timeout = 20;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success || req.downloadHandler == null)
                {
                    string err = ParseBackendError(req.downloadHandler != null ? req.downloadHandler.text : "", req.error);
                    SetLinkStatus(LichessLinkStatus.Failed, err);
                    var cb = _pendingOAuthCallback;
                    _pendingOAuthCallback = null;
                    cb?.Invoke(false, err);
                    yield break;
                }

                LichessOAuthStartResponse resp = null;
                try { resp = JsonUtility.FromJson<LichessOAuthStartResponse>(req.downloadHandler.text); } catch { }
                if (resp == null || !resp.success || string.IsNullOrEmpty(resp.authorize_url) || string.IsNullOrEmpty(resp.state))
                {
                    string err = AegisLocalization.T("Không thể khởi tạo phiên Lichess OAuth.", "Failed to start Lichess OAuth.");
                    SetLinkStatus(LichessLinkStatus.Failed, err);
                    var cb = _pendingOAuthCallback;
                    _pendingOAuthCallback = null;
                    cb?.Invoke(false, err);
                    yield break;
                }

                _pendingOAuthState = resp.state;
                _pendingAuthorizeUrl = resp.authorize_url;
                string targetBrowserUrl = (openSignupPage && !string.IsNullOrEmpty(resp.signup_url))
                    ? resp.signup_url
                    : resp.authorize_url;

                Application.OpenURL(targetBrowserUrl);
                _oauthPollCoroutine = StartCoroutine(PollOAuthStatusRoutine(resp.state, Mathf.Max(120, resp.expires_in)));
            }
        }

        private IEnumerator PollOAuthStatusRoutine(string state, int timeoutSec)
        {
            float deadline = Time.unscaledTime + timeoutSec;
            while (LinkStatus == LichessLinkStatus.Linking && _pendingOAuthState == state && Time.unscaledTime < deadline)
            {
                yield return CheckOAuthStatusOnceRoutine(state);
                if (LinkStatus != LichessLinkStatus.Linking || _pendingOAuthState != state)
                    yield break;
                yield return new WaitForSecondsRealtime(1.5f);
            }

            if (LinkStatus == LichessLinkStatus.Linking && _pendingOAuthState == state)
            {
                _pendingOAuthState = "";
                string msg = AegisLocalization.T("Hết thời gian chờ xác thực Lichess. Vui lòng thử lại.", "Lichess OAuth timed out.");
                SetLinkStatus(LichessLinkStatus.Failed, msg);
                var cb = _pendingOAuthCallback;
                _pendingOAuthCallback = null;
                cb?.Invoke(false, msg);
            }
        }

        private IEnumerator CheckOAuthStatusOnceRoutine(string state)
        {
            if (_isCheckingOAuthStatus || string.IsNullOrEmpty(state) || !HasAegisAuth()) yield break;
            _isCheckingOAuthStatus = true;
            try
            {
                string url = $"{GetBackendBaseUrl()}/api/lichess/oauth/status?state={UnityWebRequest.EscapeURL(state)}";
                using (UnityWebRequest req = UnityWebRequest.Get(url))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + GetAegisJwt());
                    req.timeout = 8;
                    yield return req.SendWebRequest();

                    if (req.result != UnityWebRequest.Result.Success || req.downloadHandler == null) yield break;
                    LichessOAuthStatusResponse st = null;
                    try { st = JsonUtility.FromJson<LichessOAuthStatusResponse>(req.downloadHandler.text); } catch { }
                    if (st == null || st.status == "pending") yield break;

                    _pendingOAuthState = "";
                    _pendingAuthorizeUrl = "";
                    if (_oauthPollCoroutine != null)
                    {
                        StopCoroutine(_oauthPollCoroutine);
                        _oauthPollCoroutine = null;
                    }
                    var cb = _pendingOAuthCallback;
                    _pendingOAuthCallback = null;

                    if (st.status == "completed" && st.account != null && st.account.connected)
                    {
                        ApplyBackendAccount(st.account);
                        string okMsg = AegisLocalization.T(
                            $"Đã liên kết Lichess: {LinkedUsername} (Rapid {LinkedRapidRating})",
                            $"Lichess linked: {LinkedUsername} (Rapid {LinkedRapidRating})"
                        );
                        cb?.Invoke(true, okMsg);
                    }
                    else
                    {
                        string errMsg = !string.IsNullOrEmpty(st.message) ? st.message : AegisLocalization.T("Liên kết Lichess không thành công.", "Lichess linking failed.");
                        SetLinkStatus(st.status == "cancelled" ? LichessLinkStatus.NotLinked : LichessLinkStatus.Failed, errMsg);
                        cb?.Invoke(false, errMsg);
                    }
                }
            }
            finally
            {
                _isCheckingOAuthStatus = false;
            }
        }

        private void ApplyBackendAccount(LichessBackendAccountResponse acc)
        {
            if (acc != null && acc.connected && !string.IsNullOrEmpty(acc.lichess_username))
            {
                LinkedUsername = acc.lichess_username;
                LinkedRapidRating = acc.rapid_rating > 0 ? acc.rapid_rating : 1500;
                LinkedBlitzRating = acc.blitz_rating > 0 ? acc.blitz_rating : 1500;
                LinkedClassicalRating = acc.classical_rating > 0 ? acc.classical_rating : 1500;
                LinkedElo = LinkedRapidRating;
                RequiresReauth = false;
                IsProfileLoaded = true;
                SetLinkStatus(LichessLinkStatus.Connected, $"Connected: {LinkedUsername}");
                OnAccountProfileUpdated?.Invoke(true, LinkedUsername, LinkedElo);
            }
            else
            {
                LinkedUsername = "";
                LinkedElo = 1500;
                LinkedRapidRating = 1500;
                LinkedBlitzRating = 1500;
                LinkedClassicalRating = 1500;
                IsProfileLoaded = false;
                bool needsReauth = acc != null && (acc.requires_reauth || acc.token_status == "requires_reauth" || acc.token_status == "revoked" || acc.token_status == "error");
                RequiresReauth = needsReauth;
                SetLinkStatus(needsReauth ? LichessLinkStatus.Failed : LichessLinkStatus.NotLinked,
                    needsReauth ? AegisLocalization.T("Phiên Lichess đã bị thu hồi (requires_reauth), vui lòng liên kết lại!", "Lichess access revoked (requires_reauth), please re-link!") : "");
                OnAccountProfileUpdated?.Invoke(false, "", 1500);
            }
        }

        public void VerifyAndSyncAccount(Action<bool, bool, string> onComplete = null)
        {
            if (!HasAegisAuth())
            {
                ApplyBackendAccount(null);
                onComplete?.Invoke(false, true, AegisLocalization.T("Chưa đăng nhập AegisMech.", "Not signed in to AegisMech."));
                return;
            }
            StartCoroutine(VerifyAndSyncRoutine(onComplete));
        }

        private IEnumerator VerifyAndSyncRoutine(Action<bool, bool, string> onComplete)
        {
            string url = $"{GetBackendBaseUrl()}/api/lichess/oauth/verify";
            using (UnityWebRequest req = UnityWebRequest.PostWwwForm(url, ""))
            {
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Authorization", "Bearer " + GetAegisJwt());
                req.timeout = 12;
                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success && req.downloadHandler != null)
                {
                    LichessVerifyResponse resp = null;
                    try { resp = JsonUtility.FromJson<LichessVerifyResponse>(req.downloadHandler.text); } catch { }
                    if (resp != null)
                    {
                        ApplyBackendAccount(resp.account);
                        onComplete?.Invoke(resp.success, resp.requires_reauth, resp.message);
                        yield break;
                    }
                }
                onComplete?.Invoke(false, false, ParseBackendError(req.downloadHandler != null ? req.downloadHandler.text : "", req.error));
            }
        }

        public void FetchAccountProfile(Action<bool, string, int> onComplete = null, bool refreshFromLichess = false)
        {
            if (!HasAegisAuth())
            {
                ApplyBackendAccount(null);
                onComplete?.Invoke(false, "", 1500);
                return;
            }
            StartCoroutine(FetchAccountProfileRoutine(refreshFromLichess, onComplete));
        }

        private IEnumerator FetchAccountProfileRoutine(bool refreshFromLichess, Action<bool, string, int> onComplete)
        {
            string url = $"{GetBackendBaseUrl()}/api/lichess/account" + (refreshFromLichess ? "?refresh=true" : "");
            using (UnityWebRequest req = UnityWebRequest.Get(url))
            {
                req.SetRequestHeader("Authorization", "Bearer " + GetAegisJwt());
                req.timeout = 12;
                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success && req.downloadHandler != null)
                {
                    try
                    {
                        var acc = JsonUtility.FromJson<LichessBackendAccountResponse>(req.downloadHandler.text);
                        ApplyBackendAccount(acc);
                        onComplete?.Invoke(IsProfileLoaded, LinkedUsername, LinkedElo);
                        yield break;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[Lichess] Error parsing backend Lichess profile: {ex.Message}");
                    }
                }

                onComplete?.Invoke(false, "", 1500);
            }
        }

        public void UnlinkLichessAccount(Action<bool, string> onComplete = null)
        {
            if (!HasAegisAuth())
            {
                onComplete?.Invoke(false, "Chưa đăng nhập.");
                return;
            }
            StartCoroutine(UnlinkLichessRoutine(onComplete));
        }

        private IEnumerator UnlinkLichessRoutine(Action<bool, string> onComplete)
        {
            string url = $"{GetBackendBaseUrl()}/api/lichess/account";
            using (UnityWebRequest req = UnityWebRequest.Delete(url))
            {
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Authorization", "Bearer " + GetAegisJwt());
                req.timeout = 10;
                yield return req.SendWebRequest();

                bool ok = req.result == UnityWebRequest.Result.Success;
                if (ok)
                {
                    ApplyBackendAccount(null);
                }
                onComplete?.Invoke(ok, ok ? AegisLocalization.T("Đã hủy liên kết Lichess.", "Lichess unlinked.") : req.error);
            }
        }

        private static string ParseBackendError(string rawJson, string fallback)
        {
            if (!string.IsNullOrEmpty(rawJson))
            {
                string detail = ExtractStringField(rawJson, "detail");
                if (!string.IsNullOrEmpty(detail)) return detail;
                string msg = ExtractStringField(rawJson, "message");
                if (!string.IsNullOrEmpty(msg)) return msg;
            }
            return string.IsNullOrEmpty(fallback) ? "Lỗi kết nối máy chủ." : fallback;
        }

        public bool HasToken => IsProfileLoaded && LinkStatus == LichessLinkStatus.Connected;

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
            string jwt = GetAegisJwt();
            string url = $"{GetBackendBaseUrl()}/api/lichess/game/{UnityWebRequest.EscapeURL(gameId)}/resign";

            using (UnityWebRequest req = UnityWebRequest.PostWwwForm(url, ""))
            {
                if (!string.IsNullOrEmpty(jwt))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + jwt);
                }
                req.timeout = 8;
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
                    string jwt = GetAegisJwt();
                    if (!string.IsNullOrEmpty(jwt))
                    {
                        string url = $"{GetBackendBaseUrl()}/api/lichess/game/{UnityWebRequest.EscapeURL(ActiveGameId)}/resign";
                        var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                        req.Method = "POST";
                        req.Headers["Authorization"] = "Bearer " + jwt;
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
            SeekHumanMatch(timeMinutes, incrementSec, rated: true, targetEloOverride: targetElo, onComplete: onComplete);
        }

        public void SeekHumanMatch(int timeMinutes, int incrementSec, bool rated, Action<bool, string> onComplete = null, int targetEloOverride = -1)
        {
            if (IsInLichessMatch)
            {
                onComplete?.Invoke(true, AegisLocalization.T("Đang trong trận đấu Lichess!", "Already in a Lichess match!"));
                return;
            }

            if (!HasToken)
            {
                onComplete?.Invoke(false, AegisLocalization.T(
                    "Chưa liên kết tài khoản Lichess! Hãy liên kết Lichess qua OAuth2 để ghép đấu với kỳ thủ Lichess.",
                    "Lichess account not linked! Link your Lichess account via OAuth2 to play on Lichess."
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
            // Let Lichess apply its own rating-based matchmaking for linked accounts.
            // Aegis Elo and the provisional/default 1500 value must not narrow the
            // global Lichess pool.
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

            if (!HasToken)
            {
                onComplete?.Invoke(false, AegisLocalization.T("Vui lòng liên kết tài khoản Lichess trước khi thách đấu!", "Please link your Lichess account first!"));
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

        private int ApplyRateLimitFromResponse(UnityWebRequest req)
        {
            int waitSec = 60;
            try
            {
                string retryHdr = req.GetResponseHeader("Retry-After");
                if (!string.IsNullOrEmpty(retryHdr) && int.TryParse(retryHdr.Trim(), out int parsedHdr) && parsedHdr > waitSec)
                {
                    waitSec = parsedHdr;
                }
                else if (req.downloadHandler != null && TryExtractIntField(req.downloadHandler.text, "retry_after", out int parsedBody) && parsedBody > waitSec)
                {
                    waitSec = parsedBody;
                }
            }
            catch { }
            _rateLimitUntil = Mathf.Max(_rateLimitUntil, Time.unscaledTime + waitSec);
            return waitSec;
        }

        private bool IsRateLimited(out int remainingSec)
        {
            float rem = _rateLimitUntil - Time.unscaledTime;
            if (rem > 0f)
            {
                remainingSec = Mathf.CeilToInt(rem);
                return true;
            }
            remainingSec = 0;
            return false;
        }

        private IEnumerator PollActiveGameRoutine(Action<bool, string> onComplete)
        {
            string jwt = GetAegisJwt();
            if (string.IsNullOrEmpty(jwt)) yield break;

            string url = $"{GetBackendBaseUrl()}/api/lichess/playing";
            _ignoredExistingGameIds.Clear();

            // Snapshot any pre-existing games on this player's Lichess account so we only join the newly matched game
            using (UnityWebRequest snapReq = UnityWebRequest.Get(url))
            {
                snapReq.SetRequestHeader("Authorization", "Bearer " + jwt);
                snapReq.timeout = 8;
                yield return snapReq.SendWebRequest();
                if (snapReq.responseCode == 401)
                {
                    AbortPendingSeekHttp();
                    FetchAccountProfile();
                    onComplete?.Invoke(false, AegisLocalization.T(
                        "Quyền truy cập Lichess đã bị thu hồi (requires_reauth). Vui lòng liên kết lại!",
                        "Lichess access revoked (requires_reauth). Please re-link your account!"
                    ));
                    yield break;
                }
                if (snapReq.responseCode == 429)
                {
                    int waitSec = ApplyRateLimitFromResponse(snapReq);
                    AbortPendingSeekHttp();
                    onComplete?.Invoke(false, AegisLocalization.T(
                        $"Lichess đang giới hạn tần suất (HTTP 429). Vui lòng chờ {waitSec} giây.",
                        $"Lichess rate limit reached (HTTP 429). Please wait {waitSec} seconds."
                    ));
                    yield break;
                }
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

            // The backend seek request can wait up to 125 seconds. Poll a bit
            // longer so a match created near the upstream timeout is not lost
            // between the polling coroutine and the seek request.
            float timeout = 140f;
            float startTime = Time.unscaledTime;

            while (!IsInLichessMatch && IsSeekingMatch && (Time.unscaledTime - startTime < timeout))
            {
                if (GetAegisJwt() != jwt)
                {
                    AbortPendingSeekHttp();
                    yield break;
                }
                if (IsRateLimited(out int waitLeft))
                {
                    yield return new WaitForSecondsRealtime(Mathf.Min(waitLeft, 5f));
                    continue;
                }

                using (UnityWebRequest req = UnityWebRequest.Get(url))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + jwt);
                    req.timeout = 8;
                    yield return req.SendWebRequest();

                    if (req.responseCode == 401)
                    {
                        AbortPendingSeekHttp();
                        FetchAccountProfile();
                        onComplete?.Invoke(false, AegisLocalization.T(
                            "Quyền truy cập Lichess đã bị thu hồi (requires_reauth). Vui lòng liên kết lại!",
                            "Lichess access revoked (requires_reauth). Please re-link your account!"
                        ));
                        yield break;
                    }
                    if (req.responseCode == 429)
                    {
                        int waitSec = ApplyRateLimitFromResponse(req);
                        AbortPendingSeekHttp();
                        onComplete?.Invoke(false, AegisLocalization.T(
                            $"Lichess đang giới hạn tần suất (HTTP 429). Vui lòng chờ {waitSec} giây.",
                            $"Lichess rate limit reached (HTTP 429). Please wait {waitSec} seconds."
                        ));
                        yield break;
                    }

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
                yield return new WaitForSecondsRealtime(1.5f);
            }

            if (!IsInLichessMatch && IsSeekingMatch && (Time.unscaledTime - startTime >= timeout))
            {
                IsSeekingMatch = false;
                AbortPendingSeekHttp();
                onComplete?.Invoke(false, AegisLocalization.T(
                    "Không tìm thấy đối thủ Lichess trong thời gian chờ. Bạn có thể thử ghép lại.",
                    "No Lichess opponent was found before the search timeout. You can try again."
                ));
            }
        }

        private IEnumerator SeekMatchRoutine(int timeMinutes, int incrementSec, bool rated, Action<bool, string> onComplete)
        {
            string jwt = GetAegisJwt();
            if (string.IsNullOrEmpty(jwt)) yield break;
            if (IsRateLimited(out int remSec))
            {
                IsSeekingMatch = false;
                onComplete?.Invoke(false, AegisLocalization.T(
                    $"Lichess đang tạm nghỉ chống quá tải (HTTP 429). Vui lòng thử lại sau {remSec} giây.",
                    $"Lichess cooldown active (HTTP 429). Retry in {remSec} seconds."
                ));
                yield break;
            }

            string url = $"{GetBackendBaseUrl()}/api/lichess/seek";
            string ratedStr = rated ? "true" : "false";
            string jsonBody = $"{{\"time\":{timeMinutes},\"increment\":{incrementSec},\"rated\":{ratedStr},\"use_rating_range\":false}}";

            Debug.Log($"[Lichess] Seeking human match via backend proxy ({timeMinutes}+{incrementSec}, rated={rated}, Lichess native rating matching)...");
            onComplete?.Invoke(true, AegisLocalization.T(
                $"Đang tìm kỳ thủ Lichess.org theo Elo Lichess ({timeMinutes}+{incrementSec})...",
                $"Seeking a Lichess opponent using native rating matching ({timeMinutes}+{incrementSec})..."
            ));

            using (UnityWebRequest req = new UnityWebRequest(url, "POST"))
            {
                _activeSeekRequest = req;
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(jsonBody));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Authorization", "Bearer " + jwt);
                req.timeout = 125;

                yield return req.SendWebRequest();

                if (_activeSeekRequest == req) _activeSeekRequest = null;
                if (GetAegisJwt() != jwt) yield break;

                if (req.result != UnityWebRequest.Result.Success && !IsInLichessMatch && IsSeekingMatch)
                {
                    IsSeekingMatch = false;
                    string rawText = req.downloadHandler != null ? req.downloadHandler.text : "";
                    string err = !string.IsNullOrEmpty(rawText) ? ExtractStringField(rawText, "body") : "";
                    if (string.IsNullOrEmpty(err)) err = ParseBackendError(rawText, req.error);
                    Debug.LogWarning($"[Lichess] Seek response ({req.responseCode}): {err}");

                    if (req.responseCode == 429)
                    {
                        int waitSec = ApplyRateLimitFromResponse(req);
                        onComplete?.Invoke(false, AegisLocalization.T(
                            $"Lichess đang giới hạn tần suất (HTTP 429). Vui lòng chờ {waitSec} giây trước khi ghép tiếp.",
                            $"Lichess rate limit reached (HTTP 429). Please wait {waitSec} seconds."
                        ));
                    }
                    else if (err != null && (err.Contains("Banned from playing") || err.Contains("Too many aborts")))
                    {
                        int mins = 15;
                        if (TryExtractIntField(err, "minutes", out int parsedMins) && parsedMins > 0) mins = parsedMins;
                        onComplete?.Invoke(false, AegisLocalization.T(
                            $"Lichess tạm khóa ghép ngẫu nhiên {mins} phút (do hủy ván trước đó). Bạn vẫn có thể Thách Đấu theo tên hoặc Đấu Stockfish!",
                            $"Lichess paused random seek for {mins}m (prior aborts). You can still Challenge by username or play Stockfish!"
                        ));
                    }
                    else if (req.responseCode == 401 || req.responseCode == 403)
                    {
                        FetchAccountProfile();
                        onComplete?.Invoke(false, AegisLocalization.T(
                            "Phiên Lichess chưa liên kết hoặc đã bị thu hồi (requires_reauth)! Hãy liên kết lại tài khoản Lichess.",
                            "Lichess account not linked or revoked (requires_reauth)! Please re-link your Lichess account."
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
            string jwt = GetAegisJwt();
            if (string.IsNullOrEmpty(jwt)) yield break;
            if (IsRateLimited(out int remSec))
            {
                IsSeekingMatch = false;
                onComplete?.Invoke(false, AegisLocalization.T(
                    $"Lichess đang tạm nghỉ chống quá tải (HTTP 429). Thử lại sau {remSec} giây.",
                    $"Lichess cooldown active (HTTP 429). Retry in {remSec} seconds."
                ));
                yield break;
            }

            string url = $"{GetBackendBaseUrl()}/api/lichess/challenge/{UnityWebRequest.EscapeURL(targetUsername)}";
            string ratedStr = rated ? "true" : "false";
            string jsonBody = $"{{\"time\":{timeMinutes},\"increment\":{incrementSec},\"rated\":{ratedStr},\"ai_level\":3}}";

            onComplete?.Invoke(true, AegisLocalization.T(
                $"Đã gửi lời mời tới '{targetUsername}' trên Lichess.org! Đang chờ đối thủ chấp nhận...",
                $"Challenge sent to '{targetUsername}' on Lichess.org! Waiting for acceptance..."
            ));

            using (UnityWebRequest req = new UnityWebRequest(url, "POST"))
            {
                _activeSeekRequest = req;
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(jsonBody));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Authorization", "Bearer " + jwt);
                req.timeout = 90;

                yield return req.SendWebRequest();

                if (_activeSeekRequest == req) _activeSeekRequest = null;
                if (GetAegisJwt() != jwt) yield break;

                if (!IsInLichessMatch && IsSeekingMatch)
                {
                    string body = req.downloadHandler != null ? req.downloadHandler.text : "";
                    if (req.responseCode == 429)
                    {
                        IsSeekingMatch = false;
                        int waitSec = ApplyRateLimitFromResponse(req);
                        onComplete?.Invoke(false, AegisLocalization.T(
                            $"Lichess đang giới hạn tần suất (HTTP 429). Vui lòng chờ {waitSec} giây.",
                            $"Lichess rate limit reached (HTTP 429). Please wait {waitSec} seconds."
                        ));
                    }
                    else if (req.responseCode == 401 || req.responseCode == 403)
                    {
                        IsSeekingMatch = false;
                        FetchAccountProfile();
                        onComplete?.Invoke(false, AegisLocalization.T(
                            "Phiên Lichess chưa liên kết hoặc đã bị thu hồi (requires_reauth)!",
                            "Lichess account not linked or revoked (requires_reauth)!"
                        ));
                    }
                    else if (req.result != UnityWebRequest.Result.Success)
                    {
                        IsSeekingMatch = false;
                        string errMsg = ParseBackendError(body, req.error);
                        onComplete?.Invoke(false, AegisLocalization.T(
                            $"Không thể mời '{targetUsername}' (kiểm tra đúng username Lichess): {errMsg}",
                            $"Could not challenge '{targetUsername}': {errMsg}"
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
            string jwt = GetAegisJwt();
            if (string.IsNullOrEmpty(jwt) || !HasToken)
            {
                onComplete?.Invoke(false, AegisLocalization.T("Vui lòng liên kết tài khoản Lichess trước!", "Please link your Lichess account first!"));
                yield break;
            }
            if (IsRateLimited(out int remSec))
            {
                onComplete?.Invoke(false, AegisLocalization.T(
                    $"Lichess đang tạm nghỉ chống quá tải (HTTP 429). Vui lòng thử lại sau {remSec} giây.",
                    $"Lichess cooldown active (HTTP 429). Retry in {remSec} seconds."
                ));
                yield break;
            }

            string url = $"{GetBackendBaseUrl()}/api/lichess/challenge/ai";
            string jsonBody = $"{{\"time\":10,\"increment\":0,\"rated\":false,\"ai_level\":{Mathf.Clamp(aiLevel, 1, 8)}}}";

            using (UnityWebRequest req = new UnityWebRequest(url, "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(jsonBody));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Authorization", "Bearer " + jwt);
                req.timeout = 15;

                yield return req.SendWebRequest();
                if (GetAegisJwt() != jwt) yield break;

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
                else if (req.responseCode == 429)
                {
                    int waitSec = ApplyRateLimitFromResponse(req);
                    onComplete?.Invoke(false, AegisLocalization.T(
                        $"Lichess đang giới hạn tần suất (HTTP 429). Vui lòng chờ {waitSec} giây.",
                        $"Lichess rate limit reached (HTTP 429). Please wait {waitSec} seconds."
                    ));
                }
                else if (req.responseCode == 401 || req.responseCode == 403)
                {
                    FetchAccountProfile();
                    onComplete?.Invoke(false, AegisLocalization.T(
                        "Phiên Lichess chưa liên kết hoặc đã bị thu hồi (requires_reauth)!",
                        "Lichess account not linked or revoked (requires_reauth)!"
                    ));
                }
                else
                {
                    string err = ParseBackendError(req.downloadHandler != null ? req.downloadHandler.text : "", req.error);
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
            _streamLineBuffer.Clear();
            _lastMoveCount = 0;
            _matchStartTime = Time.time;

            Debug.Log($"[Lichess] Game started! ID: {gameId} | PlayerWhite: {playerIsWhite} | Opponent: {OpponentName} (Elo: {OpponentElo})");
            OnGameStarted?.Invoke(OpponentName, OpponentElo, IsPlayerWhite);

            _streamCoroutine = StartCoroutine(StreamGameRoutine(gameId));
        }

        private IEnumerator StreamGameRoutine(string gameId)
        {
            string jwt = GetAegisJwt();
            string streamUrl = $"{GetBackendBaseUrl()}/api/lichess/game/{UnityWebRequest.EscapeURL(gameId)}/stream";

            while (IsInLichessMatch && ActiveGameId == gameId && !_isEndingSession && GetAegisJwt() == jwt && !string.IsNullOrEmpty(jwt))
            {
                if (IsRateLimited(out int waitLeft))
                {
                    yield return new WaitForSecondsRealtime(Mathf.Min(waitLeft, 5f));
                    continue;
                }

                float lastPollTime = 0f;
                _streamLineBuffer.Clear();

                using (UnityWebRequest req = UnityWebRequest.Get(streamUrl))
                {
                    _activeStreamRequest = req;
                    req.SetRequestHeader("Authorization", "Bearer " + jwt);
                    req.downloadHandler = new DownloadHandlerBuffer();
                    var op = req.SendWebRequest();

                    int processedBytes = 0;
                    while (!op.isDone && IsInLichessMatch && ActiveGameId == gameId && GetAegisJwt() == jwt)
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

                        if (!IsRateLimited(out _) && Time.unscaledTime - lastPollTime >= 1.5f)
                        {
                            lastPollTime = Time.unscaledTime;
                            StartCoroutine(PollGameMove(gameId, jwt));
                        }

                        yield return new WaitForSecondsRealtime(0.15f);
                    }

                    if (_activeStreamRequest == req) _activeStreamRequest = null;

                    if (req.responseCode == 401)
                    {
                        Debug.LogWarning("[Lichess] Game stream returned 401 (requires_reauth).");
                        FetchAccountProfile();
                        EndGameSession("aborted", "requires_reauth");
                        yield break;
                    }

                    if (req.responseCode == 429)
                    {
                        int waitSec = ApplyRateLimitFromResponse(req);
                        Debug.LogWarning($"[Lichess] Game stream hit 429 rate limit; pausing {waitSec}s.");
                        yield return new WaitForSecondsRealtime(Mathf.Min(waitSec, 60f));
                        continue;
                    }

                    if (IsInLichessMatch && ActiveGameId == gameId && req.downloadHandler != null && req.downloadHandler.data != null)
                    {
                        int currentLen = req.downloadHandler.data.Length;
                        if (currentLen > processedBytes)
                        {
                            string chunk = Encoding.UTF8.GetString(req.downloadHandler.data, processedBytes, currentLen - processedBytes);
                            ProcessStreamChunk(chunk);
                        }
                        FlushPendingStreamBuffer();
                    }
                }

                // If stream ended cleanly/dropped while game is still active, poll once and backoff before reconnecting
                if (IsInLichessMatch && ActiveGameId == gameId && !_isEndingSession && GetAegisJwt() == jwt)
                {
                    if (!IsRateLimited(out _))
                    {
                        yield return PollGameMove(gameId, jwt);
                    }
                    yield return new WaitForSecondsRealtime(2.0f);
                }
            }
        }

        private IEnumerator PollGameMove(string gameId, string expectedJwt)
        {
            if (string.IsNullOrEmpty(expectedJwt) || GetAegisJwt() != expectedJwt || !IsInLichessMatch || ActiveGameId != gameId) yield break;
            if (IsRateLimited(out _)) yield break;

            using (UnityWebRequest req = UnityWebRequest.Get($"{GetBackendBaseUrl()}/api/lichess/playing"))
            {
                req.SetRequestHeader("Authorization", "Bearer " + expectedJwt);
                req.timeout = 6;
                yield return req.SendWebRequest();

                if (!IsInLichessMatch || ActiveGameId != gameId || GetAegisJwt() != expectedJwt) yield break;

                if (req.responseCode == 401)
                {
                    FetchAccountProfile();
                    EndGameSession("aborted", "requires_reauth");
                    yield break;
                }
                if (req.responseCode == 429)
                {
                    ApplyRateLimitFromResponse(req);
                    yield break;
                }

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
            string jwt = GetAegisJwt();

            using (UnityWebRequest req = UnityWebRequest.Get($"{GetBackendBaseUrl()}/api/lichess/game/{UnityWebRequest.EscapeURL(gameId)}/stream"))
            {
                if (!string.IsNullOrEmpty(jwt)) req.SetRequestHeader("Authorization", "Bearer " + jwt);
                req.timeout = 6;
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

            _streamLineBuffer.Append(chunk);
            string accumulated = _streamLineBuffer.ToString();
            int lastNewline = accumulated.LastIndexOf('\n');
            if (lastNewline < 0) return;

            string completePart = accumulated.Substring(0, lastNewline + 1);
            _streamLineBuffer.Clear();
            if (lastNewline + 1 < accumulated.Length)
            {
                _streamLineBuffer.Append(accumulated.Substring(lastNewline + 1));
            }

            ProcessCompleteStreamLines(completePart);
        }

        private void FlushPendingStreamBuffer()
        {
            if (_streamLineBuffer.Length == 0 || !IsInLichessMatch) return;
            string remaining = _streamLineBuffer.ToString();
            _streamLineBuffer.Clear();
            ProcessCompleteStreamLines(remaining);
        }

        private void ProcessCompleteStreamLines(string payload)
        {
            string[] lines = payload.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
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
            string jwt = GetAegisJwt();
            string url = $"{GetBackendBaseUrl()}/api/lichess/game/{UnityWebRequest.EscapeURL(gameId)}/move/{UnityWebRequest.EscapeURL(uciMove)}";

            using (UnityWebRequest req = UnityWebRequest.PostWwwForm(url, ""))
            {
                if (!string.IsNullOrEmpty(jwt))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + jwt);
                }
                req.timeout = 8;
                yield return req.SendWebRequest();

                bool ok = (req.result == UnityWebRequest.Result.Success);
                if (ok)
                {
                    Debug.Log($"[Lichess] Move '{uciMove}' sent successfully!");
                }
                else if (req.responseCode == 401)
                {
                    Debug.LogWarning("[Lichess] Send move returned 401 (requires_reauth).");
                    FetchAccountProfile();
                }
                else if (req.responseCode == 429)
                {
                    int waitSec = ApplyRateLimitFromResponse(req);
                    Debug.LogWarning($"[Lichess] Send move hit HTTP 429; cooling down {waitSec}s.");
                }
                else
                {
                    string err = ParseBackendError(req.downloadHandler != null ? req.downloadHandler.text : "", req.error);
                    Debug.LogWarning($"[Lichess] Send move '{uciMove}' failed ({req.responseCode}): {err}");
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
