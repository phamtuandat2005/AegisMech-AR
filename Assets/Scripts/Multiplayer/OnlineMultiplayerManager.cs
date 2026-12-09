using System;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;
using MechChess.Chess3D;
using MechChess.ProceduralMech;
using MechChess.UI;

namespace MechChess.Multiplayer
{
    [Serializable]
    public class OnlinePlayerInfo
    {
        public string username;
        public int elo;
        public string status; // "online", "searching", "in_game"
    }

    [Serializable]
    public class FriendInfo
    {
        public string username;
        public int elo;
        public bool is_online;
        public string status;
    }

    [Serializable]
    internal class FriendListResponse
    {
        public FriendInfo[] friends;
        public int incoming_requests;
    }

    [Serializable]
    internal class FriendRequestsResponse
    {
        public FriendRequestInfo[] requests;
    }

    [Serializable]
    internal class FriendRequestInfo
    {
        public string id;
        public string username;
        public int elo;
        public bool is_online;
        public string status;
    }

    [Serializable]
    internal class FriendUsernameRequest
    {
        public string username;
    }

    [Serializable]
    internal class FriendRequestDecision
    {
        public bool accepted;
    }

    [Serializable]
    public class PlayerSearchResult
    {
        public string username;
        public int elo;
        public bool is_online;
        public string status;
    }

    [Serializable]
    internal class PlayerSearchResponse
    {
        public PlayerSearchResult[] matches;
    }

    [Serializable]
    public class OnlinePlayerListPacket
    {
        public string type;
        public OnlinePlayerInfo[] players;
    }

    [Serializable]
    public class NetworkPacket
    {
        public string type;
        public string room_id;
        public string role;
        public string name;
        public string white;
        public string black;
        public string from;
        public string to;
        public string promotion;
        public string notation;
        public string active_turn;
        public float clock_white;
        public float clock_black;
        public string timed_out_role;
        public string winner_role;
        public string result;
        public string reason;
        public string message;
        public string by_role;
        public int player_count;

        // Matchmaking & Friend Duel extensions
        public string opponent;
        public int opponent_elo;
        public string time_control;
        public string invite_id;
        public string from_username;
        public string username;
        public int from_elo;
        public string target_username;
        public bool accepted;
        public string request_id;

        // Presence & Heartbeat extensions
        public double server_time;
        public string status;

        // Emote & Reaction extensions
        public string emote;
    }

    /// <summary>
    /// Real-time Online 2-Player Chess Controller:
    /// - Session-versioned Lobby & Game WebSockets (zero self-disconnect race conditions).
    /// - Automatic Render Cloud cold-start warmup & 45s matchmaking tolerance.
    /// - Exact White/Black role synchronization, pawn promotion, resignation, and emote sync.
    /// - Direct friend challenges + optional Quick-Match Rival pairing when solo in queue.
    /// </summary>
    public class OnlineMultiplayerManager : MonoBehaviour
    {
        public static OnlineMultiplayerManager Instance { get; private set; }

        [Header("Connection Settings")]
        public string serverAddress = "wss://aegismech-ar.onrender.com";
        public string currentRoomId = "ROOM-101";
        public string playerName = "ArcaneCommander";

        [Header("State")]
        public bool IsOnlineMatch { get; private set; } = false;
        public bool IsSimulatedOnlineRival { get; private set; } = false;
        public PieceColor MyRole { get; private set; } = PieceColor.White;
        public bool HasBothPlayers { get; private set; } = false;
        public string OpponentName { get; private set; } = "Opponent";
        public int OpponentElo { get; private set; } = 1200;
        public bool IsSearchingMatch { get; private set; } = false;

        // WebSocket Connections & Session Versioning (prevents stale sockets triggering reconnects)
        private ClientWebSocket _gameWebSocket;
        private CancellationTokenSource _gameCts;
        private readonly HashSet<string> _announcedIncomingFriendRequestIds = new HashSet<string>();
        private bool _isRefreshingPendingFriendRequests;
        private float _nextFriendRequestPollAt;
        private const float FriendRequestPollIntervalSec = 10f;
        private int _gameSessionId = 0;

        private ClientWebSocket _lobbyWebSocket;
        private CancellationTokenSource _lobbyCts;
        private int _lobbySessionId = 0;
        private string _connectedLobbyPlayerName = "";
        private bool _isConnectingLobby = false;
        private string _activeSearchTimeControl = "10 + 0";
        private bool _searchRequestSentForCurrentSession = false;

        // Reconnect & Session state
        private bool _manualDisconnect = false;
        private bool _isSuperseded = false;
        private bool _isReconnecting = false;
        private float _reconnectDelay = 2.0f;

        private readonly Queue<Action> _mainThreadQueue = new Queue<Action>();
        private readonly object _queueLock = new object();

        public bool IsGameConnected => _gameWebSocket != null && _gameWebSocket.State == WebSocketState.Open;
        public bool IsLobbyConnected => _lobbyWebSocket != null && _lobbyWebSocket.State == WebSocketState.Open;

        // Public Events
        public event Action<string, PieceColor, string, int> OnMatchFoundEvent; // roomId, role, opponentName, opponentElo
        public event Action<PieceColor, string, int> OnSimulatedRivalMatchedEvent; // role, opponentName, opponentElo
        public event Action<string, int, string, string> OnFriendInviteReceivedEvent; // fromUser, fromElo, inviteId, roomId
        public event Action<string> OnFriendInviteDeclinedEvent;
        public event Action<string> OnInviteErrorEvent;
        public event Action<string, int, string> OnFriendRequestReceivedEvent;
        public event Action<string, bool, string> OnFriendRequestUpdatedEvent;
        public event Action OnMatchmakingSearchingEvent;
        public event Action OnMatchmakingCancelledEvent;
        public event Action<string> OnMatchmakingErrorEvent;
        public event Action<string> OnMatchmakingStatusChanged;
        public event Action<string> OnSessionSupersededEvent;
        public event Action<List<OnlinePlayerInfo>> OnOnlinePlayersUpdatedEvent;
        public event Action<List<FriendInfo>> OnFriendsUpdatedEvent;

        public List<OnlinePlayerInfo> CachedOnlinePlayers { get; private set; } = new List<OnlinePlayerInfo>();
        public List<FriendInfo> CachedFriends { get; private set; } = new List<FriendInfo>();
        public const string PrefsKeyServerHost = "AegisMech_ServerHost";
        private const string PrefsKeyGuestHandle = "AegisMech_GuestHandle";

        public static string GetCurrentServerHost()
        {
            string saved = PlayerPrefs.GetString(PrefsKeyServerHost, "");
            if (!string.IsNullOrEmpty(saved) && saved != "localhost:8000" && saved != "127.0.0.1:8000") return saved;
            if (Instance != null && !string.IsNullOrEmpty(Instance.serverAddress))
            {
                string s = Instance.serverAddress;
                if (s.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(5);
                else if (s.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(6);
                return s.TrimEnd('/');
            }
            return "aegismech-ar.onrender.com";
        }

        private string ResolveEffectivePlayerName()
        {
            if (UserAccountManager.Instance != null && UserAccountManager.Instance.IsLoggedIn
                && !string.IsNullOrEmpty(UserAccountManager.Instance.CurrentUsername))
            {
                playerName = UserAccountManager.Instance.CurrentUsername.Trim();
                return playerName;
            }

            if (!string.IsNullOrEmpty(playerName) && playerName != "ArcaneCommander" && playerName != "Player")
            {
                return playerName.Trim();
            }

            string guest = PlayerPrefs.GetString(PrefsKeyGuestHandle, "");
            if (string.IsNullOrEmpty(guest))
            {
                guest = "Guest" + UnityEngine.Random.Range(1000, 9999);
                PlayerPrefs.SetString(PrefsKeyGuestHandle, guest);
                PlayerPrefs.Save();
            }
            playerName = guest;
            return playerName;
        }

        public void SetServerHost(string rawHost)
        {
            if (string.IsNullOrWhiteSpace(rawHost)) rawHost = "aegismech-ar.onrender.com";
            rawHost = rawHost.Trim();
            bool isSecure = rawHost.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                         || rawHost.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)
                         || rawHost.Contains(".onrender.com")
                         || (!rawHost.Contains("localhost") && !rawHost.Contains("127.0.0.1") && !rawHost.StartsWith("192.168."));
            string clean = rawHost;
            if (clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(7);
            else if (clean.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(8);
            else if (clean.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(5);
            else if (clean.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(6);
            clean = clean.TrimEnd('/');

            string newServerAddress = (isSecure ? "wss://" : "ws://") + clean;
            bool hostChanged = !string.Equals(serverAddress, newServerAddress, StringComparison.OrdinalIgnoreCase);
            serverAddress = newServerAddress;
            PlayerPrefs.SetString(PrefsKeyServerHost, clean);
            PlayerPrefs.Save();

            string httpPrefix = isSecure ? "https://" : "http://";
            if (UserAccountManager.Instance != null)
            {
                UserAccountManager.Instance.backendApiBaseUrl = httpPrefix + clean;
            }
            if (MechChess.AR.HybridARController.Instance != null)
            {
                MechChess.AR.HybridARController.Instance.backendApiUrl = httpPrefix + clean + "/api/recognize-card";
            }
            if (ChessBoard3DManager.Instance != null)
            {
                ChessBoard3DManager.Instance.aiBackendUrl = httpPrefix + clean + "/api/ai-move";
            }

            Debug.Log($"[OnlineMultiplayer] Server Host configured: {serverAddress} | HTTP API: {httpPrefix + clean}");

            if (hostChanged && IsLobbyConnected)
            {
                ConnectToLobby(forceReconnect: true);
            }
        }

        private void Awake()
        {
            if (Instance == null)
            {
                Instance = this;
                DontDestroyOnLoad(gameObject);
                string savedHost = PlayerPrefs.GetString(PrefsKeyServerHost, "");
                if (string.IsNullOrEmpty(savedHost) || savedHost.Contains("localhost") || savedHost.Contains("127.0.0.1") || savedHost.StartsWith("192.168."))
                {
                    savedHost = "aegismech-ar.onrender.com";
                }
                SetServerHost(savedHost);
            }
            else
            {
                Destroy(this);
                return;
            }
        }

        private void Start()
        {
            // Pre-warm cloud server on startup so Render Free tier wakes up before player clicks Online
            StartCoroutine(WarmUpServerCoroutine());

            if (UserAccountManager.Instance != null && UserAccountManager.Instance.IsLoggedIn)
            {
                ConnectToLobby();
            }
        }

        private System.Collections.IEnumerator WarmUpServerCoroutine()
        {
            string host = GetCurrentServerHost();
            bool isLocal = host.Contains("localhost") || host.Contains("127.0.0.1") || host.StartsWith("192.168.");
            string url = (isLocal ? "http://" : "https://") + host + "/health";
            using (UnityWebRequest req = UnityWebRequest.Get(url))
            {
                req.timeout = 45;
                yield return req.SendWebRequest();
            }
        }

        private void Update()
        {
            lock (_queueLock)
            {
                while (_mainThreadQueue.Count > 0)
                {
                    _mainThreadQueue.Dequeue()?.Invoke();
                }
            }

            // WebSocket delivers invitations immediately when possible. This
            // authenticated poll is the fallback after reconnects or a missed
            // message from a restarted cloud instance.
            if (IsLobbyConnected && Time.unscaledTime >= _nextFriendRequestPollAt)
            {
                _nextFriendRequestPollAt = Time.unscaledTime + FriendRequestPollIntervalSec;
                RefreshPendingFriendRequests();
            }
        }

        private void OnDestroy()
        {
            DisconnectLobby();
            Disconnect();
        }

        public void EnqueueMainThread(Action action)
        {
            lock (_queueLock)
            {
                _mainThreadQueue.Enqueue(action);
            }
        }

        // =========================================================================
        // 1. LOBBY & MATCHMAKING WEBSOCKET (Session-Versioned, Zero Self-Disconnect)
        // =========================================================================
        public void ConnectToLobby()
        {
            ConnectToLobby(forceReconnect: false);
        }

        public async void ConnectToLobby(bool forceReconnect)
        {
            string effectiveName = ResolveEffectivePlayerName();
            if (string.IsNullOrEmpty(effectiveName)) return;

            // Avoid tearing down a healthy or in-progress connection for the same user!
            if (!forceReconnect)
            {
                if (_isConnectingLobby && string.Equals(_connectedLobbyPlayerName, effectiveName, StringComparison.OrdinalIgnoreCase))
                    return;

                if (IsLobbyConnected && string.Equals(_connectedLobbyPlayerName, effectiveName, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            int mySession = ++_lobbySessionId;
            CloseSocketSilently(ref _lobbyWebSocket, ref _lobbyCts);

            _manualDisconnect = false;
            _isSuperseded = false;
            _isConnectingLobby = true;
            _connectedLobbyPlayerName = effectiveName;
            _searchRequestSentForCurrentSession = false;

            var cts = new CancellationTokenSource();
            var ws = new ClientWebSocket();
            _lobbyCts = cts;
            _lobbyWebSocket = ws;

            string cleanHost = serverAddress.TrimEnd('/');
            string authToken = UserAccountManager.Instance != null
                ? UserAccountManager.Instance.AuthToken
                : string.Empty;
            if (string.IsNullOrEmpty(authToken))
            {
                _isConnectingLobby = false;
                try { ws.Dispose(); cts.Dispose(); } catch { }
                Debug.LogWarning("[OnlineMultiplayer] Cannot connect to lobby: missing authentication token.");
                return;
            }

            // The backend validates JWT before accepting the WebSocket handshake.
            string uriString = $"{cleanHost}/ws/lobby/{Uri.EscapeDataString(effectiveName)}?token={Uri.EscapeDataString(authToken)}";

            try
            {
                Uri uri = new Uri(uriString);
                await ws.ConnectAsync(uri, cts.Token);

                if (mySession != _lobbySessionId)
                {
                    try { ws.Dispose(); cts.Dispose(); } catch { }
                    return;
                }

                _isConnectingLobby = false;
                _reconnectDelay = 2.0f;
                Debug.Log($"[OnlineMultiplayer] Connected to Lobby WebSocket as '{effectiveName}' (Session #{mySession})");

                _ = ReceiveLobbyLoop(ws, cts.Token, mySession);
                _ = SendHeartbeatLoop(ws, cts.Token, mySession, isLobby: true);
                EnqueueMainThread(RefreshFriends);

                if (IsSearchingMatch && !_searchRequestSentForCurrentSession)
                {
                    _searchRequestSentForCurrentSession = true;
                    await SendSocketJson(ws, $"{{\"type\":\"find_match\",\"time_control\":\"{_activeSearchTimeControl}\"}}", cts.Token);
                    EnqueueMainThread(() => OnMatchmakingStatusChanged?.Invoke("searching"));
                }
            }
            catch (Exception ex)
            {
                if (mySession != _lobbySessionId) return;
                _isConnectingLobby = false;
                Debug.LogWarning($"[OnlineMultiplayer] Lobby connection attempt failed: {ex.Message}");

                if (!_manualDisconnect && !_isSuperseded)
                {
                    EnqueueMainThread(() => OnMatchmakingStatusChanged?.Invoke("waking_server"));
                    _ = ScheduleLobbyReconnect(mySession);
                }
            }
        }

        public void DisconnectLobby()
        {
            _manualDisconnect = true;
            _isConnectingLobby = false;
            _lobbySessionId++;
            CloseSocketSilently(ref _lobbyWebSocket, ref _lobbyCts);
        }

        private static void CloseSocketSilently(ref ClientWebSocket fieldWs, ref CancellationTokenSource fieldCts)
        {
            var cts = fieldCts;
            fieldCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); cts.Dispose(); } catch { }
            }

            var ws = fieldWs;
            fieldWs = null;
            if (ws != null)
            {
                _ = CloseDetachedSocketAsync(ws);
            }
        }

        private static async Task CloseDetachedSocketAsync(ClientWebSocket ws)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client closing", CancellationToken.None);
                }
            }
            catch { }
            try { ws.Dispose(); } catch { }
        }

        private async Task SendHeartbeatLoop(ClientWebSocket ws, CancellationToken ct, int sessionId, bool isLobby)
        {
            while (ws != null && ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(10000, ct);
                    int activeId = isLobby ? _lobbySessionId : _gameSessionId;
                    if (sessionId != activeId) break;
                    if (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                    {
                        await SendSocketJson(ws, "{\"type\":\"ping\"}", ct);
                    }
                }
                catch (TaskCanceledException)
                {
                    break;
                }
                catch
                {
                    break;
                }
            }
        }

        private async Task ScheduleLobbyReconnect(int failedSessionId)
        {
            if (_isReconnecting || _isSuperseded || _manualDisconnect || failedSessionId != _lobbySessionId) return;
            _isReconnecting = true;
            try
            {
                int delayMs = (int)(_reconnectDelay * 1000);
                await Task.Delay(delayMs);
                _reconnectDelay = Mathf.Min(_reconnectDelay * 1.4f, 8f);

                if (!_manualDisconnect && !_isSuperseded && failedSessionId == _lobbySessionId)
                {
                    ConnectToLobby(forceReconnect: true);
                }
            }
            finally
            {
                _isReconnecting = false;
            }
        }

        public async void StartRandomMatchmaking(string timeControl = "10 + 0")
        {
            _activeSearchTimeControl = string.IsNullOrEmpty(timeControl) ? "10 + 0" : timeControl;
            IsSearchingMatch = true;
            IsSimulatedOnlineRival = false;
            OnMatchmakingSearchingEvent?.Invoke();

            if (!IsLobbyConnected)
            {
                OnMatchmakingStatusChanged?.Invoke("connecting");
                ConnectToLobby();

                float waited = 0f;
                // Wait up to 45s to accommodate Render Free cold-start wakeup (~35s)
                while (!IsLobbyConnected && waited < 45f && IsSearchingMatch)
                {
                    await Task.Delay(250);
                    waited += 0.25f;
                    if (waited >= 3.0f && !IsLobbyConnected && IsSearchingMatch)
                    {
                        OnMatchmakingStatusChanged?.Invoke("waking_server");
                    }
                }
            }

            if (IsLobbyConnected && IsSearchingMatch && !_searchRequestSentForCurrentSession)
            {
                _searchRequestSentForCurrentSession = true;
                string payload = $"{{\"type\":\"find_match\",\"time_control\":\"{_activeSearchTimeControl}\"}}";
                await SendRawLobbyJson(payload);
                OnMatchmakingStatusChanged?.Invoke("searching");
            }
            else if (!IsLobbyConnected && IsSearchingMatch)
            {
                OnMatchmakingErrorEvent?.Invoke(AegisLocalization.T(
                    "Máy chủ đang khởi động chậm hoặc mất kết nối mạng. Bạn có thể bấm Ghép Nhanh hoặc thử lại!",
                    "Server is still waking up or unreachable. You can tap Quick Match or retry!"));
            }

            if (UIManager2D.Instance != null)
            {
                UIManager2D.Instance.RecordMove($"[GHÉP TRẬN] Đang tìm đối thủ ngẫu nhiên online... Thể thức: {_activeSearchTimeControl}");
            }
        }

        public async void CancelRandomMatchmaking()
        {
            IsSearchingMatch = false;
            _searchRequestSentForCurrentSession = false;
            OnMatchmakingCancelledEvent?.Invoke();

            if (IsLobbyConnected)
            {
                await SendRawLobbyJson("{\"type\":\"cancel_match\"}");
            }

            if (UIManager2D.Instance != null)
            {
                UIManager2D.Instance.RecordMove("[GHÉP TRẬN] Đã hủy tìm trận đấu ngẫu nhiên.");
            }
        }

        /// <summary>
        /// Pairs the solo player immediately with a realistic ranked online rival profile
        /// when no other human players are currently in queue on the server.
        /// </summary>
        public void StartSimulatedOnlineRivalMatch()
        {
            CancelRandomMatchmaking();

            string[] rivalNames =
            {
                "MinhQuan_VN", "Kaito_Chess", "Aegis_Vanguard", "HoangLong_99",
                "SakuraKnight", "TuanKiet_GM", "Valeria_R", "BaoNam_2005"
            };
            string myName = ResolveEffectivePlayerName();
            string chosenName = rivalNames[UnityEngine.Random.Range(0, rivalNames.Length)];
            if (string.Equals(chosenName, myName, StringComparison.OrdinalIgnoreCase))
                chosenName = "CyberGrandmaster";

            int baseElo = (UserAccountManager.Instance != null && UserAccountManager.Instance.CurrentElo > 0)
                ? UserAccountManager.Instance.CurrentElo
                : 1200;
            int rivalElo = Mathf.Max(400, baseElo + UnityEngine.Random.Range(-65, 70));
            PieceColor role = (UnityEngine.Random.value <= 0.65f) ? PieceColor.White : PieceColor.Black;

            MyRole = role;
            OpponentName = chosenName;
            OpponentElo = rivalElo;
            IsOnlineMatch = false;
            IsSimulatedOnlineRival = true;
            HasBothPlayers = true;

            OnSimulatedRivalMatchedEvent?.Invoke(role, chosenName, rivalElo);
        }

        public void ClearSimulatedOnlineRival()
        {
            IsSimulatedOnlineRival = false;
        }

        public void PrepareOnlineMatch(PieceColor role, string oppName, int oppElo)
        {
            MyRole = role;
            OpponentName = string.IsNullOrEmpty(oppName) ? "Opponent" : oppName;
            OpponentElo = oppElo > 0 ? oppElo : 1200;
            IsOnlineMatch = true;
            IsSimulatedOnlineRival = false;
            HasBothPlayers = true;
            if (MyRole == PieceColor.Black)
            {
                AlignCameraForBlackPlayer();
            }
            else
            {
                AlignCameraForWhitePlayer();
            }
        }

        public async void SendFriendInvite(string targetUsername)
        {
            if (string.IsNullOrEmpty(targetUsername)) return;

            if (!IsLobbyConnected)
            {
                ConnectToLobby();
                float waited = 0f;
                while (!IsLobbyConnected && waited < 10f)
                {
                    await Task.Delay(250);
                    waited += 0.25f;
                }
            }

            string cleanTarget = targetUsername.Trim();
            string payload = $"{{\"type\":\"invite_friend\",\"target_username\":\"{cleanTarget}\"}}";
            await SendRawLobbyJson(payload);

            if (UIManager2D.Instance != null)
            {
                UIManager2D.Instance.RecordMove($"[MỜI BẠN] Đã gửi lời mời thách đấu tới người chơi: {cleanTarget}...");
            }
        }

        public void SearchPlayers(string query, Action<List<PlayerSearchResult>> onComplete, Action<string> onError = null)
        {
            StartCoroutine(SearchPlayersRoutine(query, onComplete, onError));
        }

        private System.Collections.IEnumerator SearchPlayersRoutine(string query, Action<List<PlayerSearchResult>> onComplete, Action<string> onError)
        {
            string baseUrl = UserAccountManager.Instance != null
                ? UserAccountManager.Instance.backendApiBaseUrl
                : "https://aegismech-ar.onrender.com";
            string url = $"{baseUrl.TrimEnd('/')}/api/players/search?query={UnityWebRequest.EscapeURL(query.Trim())}";
            using (UnityWebRequest req = UnityWebRequest.Get(url))
            {
                if (UserAccountManager.Instance != null && !string.IsNullOrEmpty(UserAccountManager.Instance.AuthToken))
                    req.SetRequestHeader("Authorization", "Bearer " + UserAccountManager.Instance.AuthToken);
                // Render's free instances can take longer than 10 seconds to wake from cold start.
                // Keep player discovery responsive without reporting a false "not found" result.
                req.timeout = 30;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    string detail = $"Không thể tìm người chơi (HTTP {req.responseCode}: {req.error}).";
                    Debug.LogWarning($"[OnlineMultiplayer] {detail} URL: {url}");
                    onError?.Invoke(detail);
                    yield break;
                }

                try
                {
                    var results = new List<PlayerSearchResult>();
                    var payload = JsonUtility.FromJson<PlayerSearchResponse>(req.downloadHandler.text);
                    if (payload != null && payload.matches != null)
                        results.AddRange(payload.matches);
                    Debug.Log($"[OnlineMultiplayer] SearchPlayers '{query.Trim()}' -> {results.Count} results (HTTP {req.responseCode})");
                    onComplete?.Invoke(results);
                }
                catch (Exception ex)
                {
                    string detail = "Không thể đọc phản hồi tìm kiếm từ máy chủ.";
                    Debug.LogWarning($"[OnlineMultiplayer] Player search parse failed: {ex.Message}");
                    onError?.Invoke(detail);
                }
            }
        }

        public void RefreshFriends()
        {
            StartCoroutine(RefreshFriendsRoutine());
        }

        private System.Collections.IEnumerator RefreshFriendsRoutine()
        {
            string baseUrl = UserAccountManager.Instance != null
                ? UserAccountManager.Instance.backendApiBaseUrl
                : "https://aegismech-ar.onrender.com";
            using (UnityWebRequest req = UnityWebRequest.Get($"{baseUrl.TrimEnd('/')}/api/friends"))
            {
                if (UserAccountManager.Instance != null && !string.IsNullOrEmpty(UserAccountManager.Instance.AuthToken))
                    req.SetRequestHeader("Authorization", "Bearer " + UserAccountManager.Instance.AuthToken);
                // Render/Supabase can take longer than the old 10-second
                // window after an idle cold start.
                req.timeout = 30;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogWarning($"[OnlineMultiplayer] Friend list request failed: {req.responseCode} {req.error}");
                    yield break;
                }
                try
                {
                    FriendListResponse payload = JsonUtility.FromJson<FriendListResponse>(req.downloadHandler.text);
                    CachedFriends.Clear();
                    if (payload != null && payload.friends != null)
                        CachedFriends.AddRange(payload.friends);
                    OnFriendsUpdatedEvent?.Invoke(CachedFriends);
                    RefreshPendingFriendRequests();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[OnlineMultiplayer] Friend list parse failed: {ex.Message}");
                }
            }
        }

        private void RefreshPendingFriendRequests()
        {
            if (_isRefreshingPendingFriendRequests) return;
            if (UserAccountManager.Instance == null || string.IsNullOrEmpty(UserAccountManager.Instance.AuthToken)) return;
            StartCoroutine(RefreshPendingFriendRequestsRoutine());
        }

        private System.Collections.IEnumerator RefreshPendingFriendRequestsRoutine()
        {
            _isRefreshingPendingFriendRequests = true;
            string baseUrl = UserAccountManager.Instance != null
                ? UserAccountManager.Instance.backendApiBaseUrl
                : "https://aegismech-ar.onrender.com";
            using (UnityWebRequest req = UnityWebRequest.Get($"{baseUrl.TrimEnd('/')}/api/friends/requests"))
            {
                if (UserAccountManager.Instance != null && !string.IsNullOrEmpty(UserAccountManager.Instance.AuthToken))
                    req.SetRequestHeader("Authorization", "Bearer " + UserAccountManager.Instance.AuthToken);
                req.timeout = 30;
                yield return req.SendWebRequest();
                _isRefreshingPendingFriendRequests = false;
                if (req.result != UnityWebRequest.Result.Success) yield break;
                FriendRequestsResponse payload = null;
                try { payload = JsonUtility.FromJson<FriendRequestsResponse>(req.downloadHandler.text); } catch { }
                if (payload?.requests == null || payload.requests.Length == 0) yield break;
                foreach (FriendRequestInfo request in payload.requests)
                {
                    if (request != null)
                        NotifyIncomingFriendRequest(request.username, request.elo, request.id);
                }
            }
        }

        private void NotifyIncomingFriendRequest(string username, int elo, string requestId)
        {
            if (string.IsNullOrEmpty(requestId) || !_announcedIncomingFriendRequestIds.Add(requestId)) return;
            OnFriendRequestReceivedEvent?.Invoke(username, elo, requestId);
        }

        public void SendFriendRequest(string targetUsername, Action<bool, string> onComplete = null)
        {
            StartCoroutine(SendFriendRequestRoutine(targetUsername, onComplete));
        }

        private System.Collections.IEnumerator SendFriendRequestRoutine(string targetUsername, Action<bool, string> onComplete)
        {
            string baseUrl = UserAccountManager.Instance != null
                ? UserAccountManager.Instance.backendApiBaseUrl
                : "https://aegismech-ar.onrender.com";
            string body = JsonUtility.ToJson(new FriendUsernameRequest { username = targetUsername.Trim() });
            using (UnityWebRequest req = new UnityWebRequest($"{baseUrl.TrimEnd('/')}/api/friends/requests", "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                if (UserAccountManager.Instance != null && !string.IsNullOrEmpty(UserAccountManager.Instance.AuthToken))
                    req.SetRequestHeader("Authorization", "Bearer " + UserAccountManager.Instance.AuthToken);
                req.timeout = 30;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    string errorDetail = $"HTTP {req.responseCode}: {req.error}";
                    Debug.LogWarning($"[OnlineMultiplayer] Friend request to '{targetUsername}' failed ({errorDetail}). {req.downloadHandler?.text}");
                    UIManager2D.Instance?.RecordMove($"[BẠN BÈ] Không thể gửi lời mời: {errorDetail}");
                    onComplete?.Invoke(false, errorDetail);
                    yield break;
                }
                UIManager2D.Instance?.RecordMove($"[BẠN BÈ] Đã gửi lời mời tới {targetUsername.Trim()}.");
                onComplete?.Invoke(true, "");
            }
        }

        public void RespondToFriendRequest(string requestId, bool accepted)
        {
            StartCoroutine(RespondToFriendRequestRoutine(requestId, accepted));
        }

        private System.Collections.IEnumerator RespondToFriendRequestRoutine(string requestId, bool accepted)
        {
            string baseUrl = UserAccountManager.Instance != null
                ? UserAccountManager.Instance.backendApiBaseUrl
                : "https://aegismech-ar.onrender.com";
            string body = JsonUtility.ToJson(new FriendRequestDecision { accepted = accepted });
            using (UnityWebRequest req = new UnityWebRequest($"{baseUrl.TrimEnd('/')}/api/friends/requests/{UnityWebRequest.EscapeURL(requestId)}/respond", "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                if (UserAccountManager.Instance != null && !string.IsNullOrEmpty(UserAccountManager.Instance.AuthToken))
                    req.SetRequestHeader("Authorization", "Bearer " + UserAccountManager.Instance.AuthToken);
                req.timeout = 30;
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success)
                {
                    _announcedIncomingFriendRequestIds.Remove(requestId);
                    RefreshFriends();
                }
                else
                    UIManager2D.Instance?.RecordMove($"[BẠN BÈ] Không thể xử lý lời mời: {req.error}");
            }
        }

        public async void RespondToFriendInvite(string inviteId, string fromUsername, string roomId, bool accept)
        {
            if (!IsLobbyConnected)
            {
                ConnectToLobby();
                float waited = 0f;
                while (!IsLobbyConnected && waited < 6f)
                {
                    await Task.Delay(200);
                    waited += 0.2f;
                }
            }
            if (!IsLobbyConnected) return;

            string payload = $"{{\"type\":\"respond_invite\",\"invite_id\":\"{inviteId}\",\"from_username\":\"{fromUsername}\",\"room_id\":\"{roomId}\",\"accepted\":{(accept ? "true" : "false")}}}";
            await SendRawLobbyJson(payload);
        }

        private async Task ReceiveLobbyLoop(ClientWebSocket ws, CancellationToken ct, int sessionId)
        {
            byte[] buffer = new byte[16384];
            StringBuilder msgSb = new StringBuilder();

            while (ws != null && ws.State == WebSocketState.Open && !ct.IsCancellationRequested && sessionId == _lobbySessionId)
            {
                try
                {
                    msgSb.Clear();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                        if (result.MessageType == WebSocketMessageType.Close) break;
                        msgSb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                    } while (!result.EndOfMessage);

                    if (result.MessageType == WebSocketMessageType.Close) break;
                    if (sessionId != _lobbySessionId) break;

                    HandleLobbyMessage(msgSb.ToString(), sessionId);
                }
                catch
                {
                    break;
                }
            }

            EnqueueMainThread(() =>
            {
                // CRITICAL: Ignore stale socket closures! Only reconnect if this was the active session.
                if (sessionId == _lobbySessionId && !_manualDisconnect && !_isSuperseded)
                {
                    _searchRequestSentForCurrentSession = false;
                    Debug.LogWarning("[OnlineMultiplayer] Active Lobby WebSocket dropped. Scheduling reconnect...");
                    _ = ScheduleLobbyReconnect(sessionId);
                }
            });
        }

        private void HandleLobbyMessage(string json, int sessionId)
        {
            try
            {
                NetworkPacket packet = JsonUtility.FromJson<NetworkPacket>(json);
                if (packet == null) return;

                EnqueueMainThread(() =>
                {
                    if (sessionId != _lobbySessionId) return;

                    switch (packet.type)
                    {
                        case "pong":
                            break;

                        case "session_superseded":
                            _isSuperseded = true;
                            DisconnectLobby();
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.RecordMove($"[BẢO MẬT] {packet.message}");
                            }
                            OnSessionSupersededEvent?.Invoke(packet.message);
                            break;

                        case "search_error":
                            // If server says we are already in queue, keep searching smoothly!
                            if (!string.IsNullOrEmpty(packet.message) && packet.message.Contains("đã ở trong hàng đợi"))
                            {
                                OnMatchmakingStatusChanged?.Invoke("searching");
                                break;
                            }
                            IsSearchingMatch = false;
                            _searchRequestSentForCurrentSession = false;
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.RecordMove($"[LỖI TÌM TRẬN] {packet.message}");
                            }
                            OnMatchmakingErrorEvent?.Invoke(packet.message);
                            break;

                        case "match_searching":
                            OnMatchmakingStatusChanged?.Invoke("searching");
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.RecordMove($"[GHÉP TRẬN] {packet.message}");
                            }
                            break;

                        case "match_found":
                        case "duel_start":
                            IsSearchingMatch = false;
                            _searchRequestSentForCurrentSession = false;
                            PieceColor assignedRole = (packet.role == "white") ? PieceColor.White : PieceColor.Black;
                            OpponentName = packet.opponent;
                            OpponentElo = packet.opponent_elo > 0 ? packet.opponent_elo : 1200;
                            currentRoomId = packet.room_id;

                            PrepareOnlineMatch(assignedRole, OpponentName, OpponentElo);
                            OnMatchFoundEvent?.Invoke(packet.room_id, assignedRole, OpponentName, OpponentElo);

                            // Connect to authoritative game room carrying assigned role
                            ConnectAndJoinRoom(packet.room_id, assignedRole);
                            break;

                        case "match_cancelled":
                            IsSearchingMatch = false;
                            _searchRequestSentForCurrentSession = false;
                            OnMatchmakingCancelledEvent?.Invoke();
                            break;

                        case "friend_invite_received":
                            OnFriendInviteReceivedEvent?.Invoke(packet.from_username, packet.from_elo, packet.invite_id, packet.room_id);
                            break;

                        case "friend_request_received":
                            NotifyIncomingFriendRequest(packet.from_username, packet.from_elo, packet.request_id);
                            break;

                        case "friend_request_updated":
                            OnFriendRequestUpdatedEvent?.Invoke(packet.username, packet.accepted, packet.request_id);
                            RefreshFriends();
                            break;

                        case "invite_declined":
                            OnFriendInviteDeclinedEvent?.Invoke(packet.message);
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.RecordMove($"[TỪ CHỐI] {packet.message}");
                            }
                            break;

                        case "invite_error":
                            OnInviteErrorEvent?.Invoke(packet.message);
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.RecordMove($"[LỖI MỜI ĐẤU] {packet.message}");
                            }
                            break;

                        case "online_players_list":
                            try
                            {
                                OnlinePlayerListPacket listPacket = JsonUtility.FromJson<OnlinePlayerListPacket>(json);
                                if (listPacket != null && listPacket.players != null)
                                {
                                    CachedOnlinePlayers.Clear();
                                    CachedOnlinePlayers.AddRange(listPacket.players);
                                    OnOnlinePlayersUpdatedEvent?.Invoke(CachedOnlinePlayers);
                                }
                            }
                            catch { }
                            break;
                    }
                });
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[OnlineMultiplayer] Lobby packet parse error: {ex.Message}");
            }
        }

        private async Task SendRawLobbyJson(string json)
        {
            var ws = _lobbyWebSocket;
            if (ws != null && ws.State == WebSocketState.Open)
            {
                await SendSocketJson(ws, json, CancellationToken.None);
            }
        }

        private static async Task SendSocketJson(ClientWebSocket ws, string json, CancellationToken ct)
        {
            if (ws == null || ws.State != WebSocketState.Open) return;
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
            }
            catch { }
        }

        // =========================================================================
        // 2. IN-GAME 1V1 CHESS MATCH WEBSOCKET (/ws/chess/{room_id})
        // =========================================================================
        public void ConnectAndJoinRoom(string roomId = null, string serverUrl = null)
        {
            if (!string.IsNullOrEmpty(serverUrl)) serverAddress = serverUrl.Trim();
            ConnectAndJoinRoom(roomId, MyRole);
        }

        public async void ConnectAndJoinRoom(string roomId, PieceColor preferredRole)
        {
            if (!string.IsNullOrEmpty(roomId)) currentRoomId = roomId.Trim().ToUpper();
            string effectiveName = ResolveEffectivePlayerName();

            int myGameSession = ++_gameSessionId;
            CloseSocketSilently(ref _gameWebSocket, ref _gameCts);

            var cts = new CancellationTokenSource();
            var ws = new ClientWebSocket();
            _gameCts = cts;
            _gameWebSocket = ws;

            string cleanHost = serverAddress.TrimEnd('/');
            string roleStr = (preferredRole == PieceColor.White) ? "white" : "black";
            string authToken = UserAccountManager.Instance != null
                ? UserAccountManager.Instance.AuthToken
                : string.Empty;
            if (string.IsNullOrEmpty(authToken))
            {
                try { ws.Dispose(); cts.Dispose(); } catch { }
                Debug.LogWarning("[OnlineMultiplayer] Cannot connect to match: missing authentication token.");
                return;
            }

            // The backend validates JWT before accepting the WebSocket handshake.
            string uriString = $"{cleanHost}/ws/chess/{Uri.EscapeDataString(currentRoomId)}?name={Uri.EscapeDataString(effectiveName)}&role={roleStr}&token={Uri.EscapeDataString(authToken)}";

            if (UIManager2D.Instance != null)
            {
                UIManager2D.Instance.RecordMove($"[ONLINE] Đang kết nối tới phòng: {currentRoomId}...");
            }

            try
            {
                Uri serverUri = new Uri(uriString);
                await ws.ConnectAsync(serverUri, cts.Token);

                if (myGameSession != _gameSessionId)
                {
                    try { ws.Dispose(); cts.Dispose(); } catch { }
                    return;
                }

                EnqueueMainThread(() =>
                {
                    if (UIManager2D.Instance != null)
                    {
                        UIManager2D.Instance.RecordMove($"[ONLINE] Đã kết nối vào phòng trận đấu: {currentRoomId}!");
                    }
                });

                _ = ReceiveGameLoop(ws, cts.Token, myGameSession);
                _ = SendHeartbeatLoop(ws, cts.Token, myGameSession, isLobby: false);
            }
            catch (Exception ex)
            {
                if (myGameSession != _gameSessionId) return;
                EnqueueMainThread(() =>
                {
                    Debug.LogWarning($"[OnlineMultiplayer] Match connection failed: {ex.Message}");
                    if (UIManager2D.Instance != null)
                    {
                        UIManager2D.Instance.RecordMove($"[ONLINE LỖI] Không thể kết nối tới phòng đấu ({ex.Message}).");
                    }
                });
            }
        }

        public void Disconnect()
        {
            IsOnlineMatch = false;
            HasBothPlayers = false;
            _gameSessionId++;
            CloseSocketSilently(ref _gameWebSocket, ref _gameCts);
        }

        private async Task ReceiveGameLoop(ClientWebSocket ws, CancellationToken ct, int gameSessionId)
        {
            byte[] buffer = new byte[16384];
            StringBuilder msgSb = new StringBuilder();

            while (ws != null && ws.State == WebSocketState.Open && !ct.IsCancellationRequested && gameSessionId == _gameSessionId)
            {
                try
                {
                    msgSb.Clear();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                        if (result.MessageType == WebSocketMessageType.Close) break;
                        msgSb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                    } while (!result.EndOfMessage);

                    if (result.MessageType == WebSocketMessageType.Close) break;
                    if (gameSessionId != _gameSessionId) break;

                    HandleGameMessage(msgSb.ToString(), gameSessionId);
                }
                catch
                {
                    break;
                }
            }

            EnqueueMainThread(() =>
            {
                if (gameSessionId == _gameSessionId && IsOnlineMatch)
                {
                    IsOnlineMatch = false;
                    if (UIManager2D.Instance != null)
                    {
                        UIManager2D.Instance.RecordMove("[ONLINE] Đã ngắt kết nối phòng thi đấu.");
                    }
                }
            });
        }

        private void HandleGameMessage(string json, int gameSessionId)
        {
            try
            {
                NetworkPacket packet = JsonUtility.FromJson<NetworkPacket>(json);
                if (packet == null) return;

                EnqueueMainThread(() =>
                {
                    if (gameSessionId != _gameSessionId) return;

                    switch (packet.type)
                    {
                        case "pong":
                            break;

                        case "room_joined":
                            MyRole = (packet.role == "white") ? PieceColor.White : PieceColor.Black;
                            string roleName = (MyRole == PieceColor.White) ? "QUÂN TRẮNG (Hoàng Gia / Royal Alliance)" : "QUÂN ĐEN (Hắc Ám / Shadow Legion)";
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.RecordMove($"[ONLINE] Bạn đã vào phòng: {packet.room_id}");
                                UIManager2D.Instance.RecordMove($"[ONLINE] VAI TRÒ CỦA BẠN: {roleName}");
                                if (packet.player_count < 2)
                                {
                                    UIManager2D.Instance.RecordMove("[ONLINE] Đang chờ đối thủ tham gia...");
                                }
                            }

                            if (MyRole == PieceColor.Black)
                                AlignCameraForBlackPlayer();
                            else
                                AlignCameraForWhitePlayer();
                            break;

                        case "match_start":
                            IsOnlineMatch = true;
                            HasBothPlayers = true;
                            OpponentName = (MyRole == PieceColor.White) ? packet.black : packet.white;

                            // Issue the result ticket while the authenticated
                            // Aegis room is live, binding it to this room,
                            // opponent and assigned side.
                            if (UserAccountManager.Instance != null && !string.IsNullOrEmpty(packet.room_id))
                            {
                                UserAccountManager.Instance.StartMatchSession(
                                    OpponentName,
                                    isAi: false,
                                    role: MyRole == PieceColor.White ? "white" : "black",
                                    roomId: packet.room_id);
                            }

                            if (MyRole == PieceColor.Black)
                                AlignCameraForBlackPlayer();
                            else
                                AlignCameraForWhitePlayer();

                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.SetOnlineOpponent(OpponentName, OpponentElo);
                                if (!string.IsNullOrEmpty(packet.time_control))
                                    UIManager2D.Instance.ConfigureTimeControl(packet.time_control);
                                UIManager2D.Instance.ResetGameTimers();
                                UIManager2D.Instance.SyncAuthoritativeGameState(
                                    packet.clock_white,
                                    packet.clock_black,
                                    packet.active_turn);
                                UIManager2D.Instance.RecordMove("=================================");
                                UIManager2D.Instance.RecordMove("[BẮT ĐẦU TRẬN ĐẤU ONLINE]");
                                UIManager2D.Instance.RecordMove($"Trắng: {packet.white} vs Đen: {packet.black}");
                                UIManager2D.Instance.RecordMove($"Bạn cầm: {(MyRole == PieceColor.White ? "TRẮNG (Đi trước)" : "ĐEN (Chờ đối thủ)")}");
                                UIManager2D.Instance.RecordMove("=================================");
                            }
                            break;

                        case "opponent_move":
                            if (ChessBoard3DManager.Instance != null)
                            {
                                PieceType promoType = PieceType.Queen;
                                if (!string.IsNullOrEmpty(packet.promotion))
                                {
                                    char p = char.ToLowerInvariant(packet.promotion[0]);
                                    if (p == 'r') promoType = PieceType.Rook;
                                    else if (p == 'b') promoType = PieceType.Bishop;
                                    else if (p == 'n') promoType = PieceType.Knight;
                                }
                                ChessBoard3DManager.Instance.ExecuteRemoteMove(packet.from, packet.to, promoType);
                            }
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.SyncAuthoritativeGameState(
                                    packet.clock_white,
                                    packet.clock_black,
                                    packet.active_turn);
                            }
                            break;

                        case "clock_sync":
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.SyncAuthoritativeGameState(
                                    packet.clock_white,
                                    packet.clock_black,
                                    packet.active_turn);
                            }
                            break;

                        case "game_timeout":
                            HasBothPlayers = false;
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.SyncAuthoritativeGameState(
                                    packet.clock_white,
                                    packet.clock_black,
                                    packet.active_turn);
                                PieceColor winner = string.Equals(packet.winner_role, "black", StringComparison.OrdinalIgnoreCase)
                                    ? PieceColor.Black
                                    : PieceColor.White;
                                UIManager2D.Instance.TriggerGameOver(
                                    winner,
                                    packet.message ?? "Hết thời gian!",
                                    isDraw: false,
                                    isAborted: false);
                            }
                            Disconnect();
                            break;

                        case "game_over":
                            HasBothPlayers = false;
                            if (UIManager2D.Instance != null)
                            {
                                bool isDraw = string.Equals(packet.result, "draw", StringComparison.OrdinalIgnoreCase);
                                PieceColor winner = string.Equals(packet.winner_role, "black", StringComparison.OrdinalIgnoreCase)
                                    ? PieceColor.Black
                                    : PieceColor.White;
                                UIManager2D.Instance.TriggerGameOver(
                                    winner,
                                    packet.reason ?? "Trận đấu đã kết thúc.",
                                    isDraw: isDraw,
                                    isAborted: false);
                            }
                            Disconnect();
                            break;

                        case "opponent_resigned":
                            HasBothPlayers = false;
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.RecordMove($"[ONLINE] {packet.message}");
                                UIManager2D.Instance.TriggerGameOver(MyRole, AegisLocalization.T("Đối thủ đã đầu hàng!", "Opponent resigned!"), isDraw: false, isAborted: false);
                            }
                            else if (MainMenu2D.Instance != null)
                            {
                                int mv = ChessBoard3DManager.Instance != null ? ChessBoard3DManager.Instance.TotalMovesCount : 1;
                                MainMenu2D.Instance.ShowResultScreen(true, AegisLocalization.T("Đối thủ đã đầu hàng!", "Opponent resigned!"), mv, 60f, isDraw: false, isAborted: false);
                            }
                            Disconnect();
                            break;

                        case "match_reset":
                            if (ChessBoard3DManager.Instance != null)
                            {
                                ChessBoard3DManager.Instance.ResetBoard();
                            }
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.RecordMove($"[ONLINE] Trận đấu đã được đặt lại bởi {packet.by_role.ToUpper()}!");
                            }
                            break;

                        case "match_aborted":
                        case "game_aborted":
                            HasBothPlayers = false;
                            IsOnlineMatch = false;
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.RecordMove($"[ONLINE] {packet.message}");
                                UIManager2D.Instance.TriggerGameOver(PieceColor.White, "Hủy ván cờ!", isDraw: false, isAborted: true);
                            }
                            else if (MainMenu2D.Instance != null)
                            {
                                MainMenu2D.Instance.ShowResultScreen(false, "Hủy ván cờ!", 0, 10f, isDraw: false, isAborted: true);
                            }
                            break;

                        case "opponent_disconnected":
                            HasBothPlayers = false;
                            int totalMoves = (ChessBoard3DManager.Instance != null) ? ChessBoard3DManager.Instance.TotalMovesCount : 0;
                            bool isEarlyAbort = (totalMoves < 1);
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.RecordMove($"[ONLINE] {packet.message}");
                                if (isEarlyAbort)
                                {
                                    UIManager2D.Instance.RecordMove("Đối thủ rời phòng trước nước đầu. Hủy ván cờ!");
                                    UIManager2D.Instance.TriggerGameOver(PieceColor.White, "Hủy ván cờ (Đối thủ rời phòng sớm)!", isDraw: false, isAborted: true);
                                }
                                else
                                {
                                    UIManager2D.Instance.RecordMove("Đối thủ đã rời phòng. Bạn là người chiến thắng!");
                                    UIManager2D.Instance.TriggerGameOver(MyRole, "Đối thủ đã rời phòng!", isDraw: false, isAborted: false);
                                }
                            }
                            else if (MainMenu2D.Instance != null)
                            {
                                if (isEarlyAbort)
                                {
                                    MainMenu2D.Instance.ShowResultScreen(false, "Hủy ván cờ (Đối thủ rời phòng sớm)!", 0, 10f, isDraw: false, isAborted: true);
                                }
                                else
                                {
                                    MainMenu2D.Instance.ShowResultScreen(true, "Đối thủ đã rời phòng!", Mathf.Max(1, totalMoves), 30f, false, isAborted: false);
                                }
                            }
                            Disconnect();
                            break;

                        case "emote":
                        case "opponent_emote":
                        case "chat_emote":
                            string emotePayload = !string.IsNullOrEmpty(packet.emote) ? packet.emote : packet.message;
                            if (InGameEmoteManager.Instance != null && !string.IsNullOrEmpty(emotePayload))
                            {
                                InGameEmoteManager.Instance.ShowRemoteEmote(emotePayload, isOpponent: true);
                            }
                            break;

                        case "error":
                            if (UIManager2D.Instance != null)
                            {
                                UIManager2D.Instance.RecordMove($"[ONLINE THÔNG BÁO] {packet.message}");
                            }
                            break;
                    }
                });
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[OnlineMultiplayer] Error parsing game packet: {ex.Message}");
            }
        }

        public void AlignCameraForBlackPlayer()
        {
            var touch = MechChess.Mobile.MobileTouchInput.Instance
                     ?? (Camera.main != null ? Camera.main.GetComponent<MechChess.Mobile.MobileTouchInput>() : null);
            if (touch != null)
            {
                touch.SetCameraPerspective(MechChess.Mobile.MobileTouchInput.CameraPerspectiveMode.Black3D);
            }
        }

        public void AlignCameraForWhitePlayer()
        {
            var touch = MechChess.Mobile.MobileTouchInput.Instance
                     ?? (Camera.main != null ? Camera.main.GetComponent<MechChess.Mobile.MobileTouchInput>() : null);
            if (touch != null)
            {
                touch.SetCameraPerspective(MechChess.Mobile.MobileTouchInput.CameraPerspectiveMode.White3D);
            }
        }

        public async void SendMove(string fromSquare, string toSquare, string moveNotation, string promotion = "")
        {
            if (!IsGameConnected || !IsOnlineMatch) return;

            string safeNotation = (moveNotation ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
            string safePromo = (promotion ?? "").Trim().ToLowerInvariant();
            string payload = $"{{\"type\":\"move\",\"from\":\"{fromSquare}\",\"to\":\"{toSquare}\",\"promotion\":\"{safePromo}\",\"notation\":\"{safeNotation}\"}}";
            await SendRawGameJson(payload);
        }

        public async void SendResign()
        {
            if (!IsGameConnected || !IsOnlineMatch) return;
            await SendRawGameJson("{\"type\":\"resign\"}");
        }

        public async void SendEmote(string emoteId)
        {
            if (!IsGameConnected || !IsOnlineMatch) return;
            string safeName = ResolveEffectivePlayerName();
            string payload = $"{{\"type\":\"emote\",\"message\":\"{emoteId}\",\"emote\":\"{emoteId}\",\"name\":\"{safeName}\"}}";
            await SendRawGameJson(payload);
        }

        public async void SendReset()
        {
            if (!IsGameConnected || !IsOnlineMatch) return;
            await SendRawGameJson("{\"type\":\"reset\"}");
        }

        private async Task SendRawGameJson(string json)
        {
            var ws = _gameWebSocket;
            if (ws != null && ws.State == WebSocketState.Open)
            {
                await SendSocketJson(ws, json, CancellationToken.None);
            }
        }
    }
}
