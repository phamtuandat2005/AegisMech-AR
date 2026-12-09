using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;
using MechChess.UI;

namespace MechChess.Multiplayer
{
    [Serializable]
    public class UserAccountData
    {
        public string id;
        public string gmail;
        public string username;
        public string avatar_url = "profile_avatar_round.png";
        public int level = 1;
        public int exp = 0;
        public int max_exp = 100;
        public int gold = 500;
        public int gems = 50;
        public int energy = 100;
        public int elo = 400;
        public int matches_played = 0;
        public int wins = 0;
        public int losses = 0;
        public int draws = 0;
        public float win_rate = 0f;
        public string created_at;
        public bool lichess_connected = false;
        public string lichess_username = "";
    }

    [Serializable]
    public class LoginApiResponse
    {
        public bool success;
        public string message;
        public UserAccountData user;
        public string access_token;
        public string token_type;
    }

    [Serializable]
    public class GooglePollResponse
    {
        public string status;
        public string message;
        public LoginApiResponse data;
    }

    [Serializable]
    public class MatchStartResponse
    {
        public bool success;
        public string match_id;
        public string match_ticket;
        public float issued_at;
    }

    [Serializable]
    public class MatchHistoryItem
    {
        public string id;
        public string match_code;
        public string opponent_name;
        public bool is_ai;
        public string player_role;
        public string result;
        public string score;
        public int elo_change;
        public int moves_count;
        public float duration_sec;
        public float duration_seconds;
        public string ended_at;
        public string created_at;
        public string pgn;
        public string[] moves;
        public string[] san_moves;
        public string analysis_json;
    }

    [Serializable]
    public class MoveAnalysisItem
    {
        public int ply;
        public int move_number;
        public string color;
        public string uci;
        public string san;
        public string from_square;
        public string to_square;
        public string fen_before;
        public string fen_after;
        public float score;
        public string best_move_uci;
        public string best_move_san;
        public string judgment;
        public string judgment_vi;
        public string judgment_en;
        public string badge_symbol;
        public string comment_vi;
        public string comment_en;
        public float accuracy;
    }

    [Serializable]
    public class GameAnalysisData
    {
        public bool success;
        public int total_moves;
        public float white_accuracy;
        public float black_accuracy;
        public string final_fen;
        public MoveAnalysisItem[] moves;
    }

    [Serializable]
    public class MatchHistoryResponse
    {
        public int total;
        public MatchHistoryItem[] matches;
    }

    [Serializable]
    public class LocalMatchHistoryWrapper
    {
        public List<MatchHistoryItem> matches = new List<MatchHistoryItem>();
    }

    [Serializable]
    public class MatchRecordResponse
    {
        public bool success;
        public string message;
        public int elo_change;
        public int new_elo;
        public int exp_gained;
        public int gold_gained;
        public bool leveled_up;
        public int new_level;
        public int new_exp;
        public int new_gold;
        public string match_id;
        public GameAnalysisData analysis;
    }

    [Serializable]
    public class LeaderboardEntry
    {
        public int rank;
        public string username;
        public int elo;
        public int level;
        public int wins;
        public int matches_played;
        public float win_rate;
    }

    [Serializable]
    public class LeaderboardResponse
    {
        public int total;
        public LeaderboardEntry[] leaderboard;
    }

    /// <summary>
    /// User Account Manager:
    /// Manages player Gmail authentication, unique alphanumeric username enforcement,
    /// dynamic Supabase PostgreSQL cloud sync, and session state.
    /// </summary>
    public class UserAccountManager : MonoBehaviour
    {
        public static UserAccountManager Instance { get; private set; }

        private const string PrefsKeyGmail = "MECH_USER_GMAIL";
        private const string PrefsKeyUsername = "MECH_USER_NAME";
        private const string PrefsKeyElo = "MECH_USER_ELO";
        private const string PrefsKeyLevel = "MECH_USER_LEVEL";
        private const string PrefsKeyExp = "MECH_USER_EXP";
        private const string PrefsKeyMaxExp = "MECH_USER_MAX_EXP";
        private const string PrefsKeyGold = "MECH_USER_GOLD";
        private const string PrefsKeyGems = "MECH_USER_GEMS";
        private const string PrefsKeyAuthToken = "MECH_AUTH_TOKEN";

        public const string PrefsKeyPvpWins = "MECH_PVP_WINS";
        public const string PrefsKeyPvpLosses = "MECH_PVP_LOSSES";
        public const string PrefsKeyPvpDraws = "MECH_PVP_DRAWS";
        public const string PrefsKeyAiWins = "MECH_AI_WINS";
        public const string PrefsKeyAiLosses = "MECH_AI_LOSSES";
        public const string PrefsKeyAiDraws = "MECH_AI_DRAWS";
        public const string PrefsKeyLocalMatchHistory = "MECH_LOCAL_MATCH_HISTORY";

        public int PvpWins => PlayerPrefs.GetInt(PrefsKeyPvpWins, 0);
        public int PvpLosses => PlayerPrefs.GetInt(PrefsKeyPvpLosses, 0);
        public int PvpDraws => PlayerPrefs.GetInt(PrefsKeyPvpDraws, 0);

        public int AiWins => PlayerPrefs.GetInt(PrefsKeyAiWins, 0);
        public int AiLosses => PlayerPrefs.GetInt(PrefsKeyAiLosses, 0);
        public int AiDraws => PlayerPrefs.GetInt(PrefsKeyAiDraws, 0);

        public string CurrentGmail { get; private set; } = "";
        public string CurrentUsername { get; private set; } = "";
        public int CurrentElo { get; private set; } = 1500;
        public string AuthToken { get; private set; } = "";
        public string CurrentMatchTicket { get; private set; } = "";
        public string CurrentMatchId { get; private set; } = "";
        public string CurrentMatchRoomId { get; private set; } = "";
        private readonly List<MatchHistoryItem> _remoteMatchHistory = new List<MatchHistoryItem>();
        private bool _hasRemoteMatchHistory;

        public int CurrentGold => CurrentProfile != null ? CurrentProfile.gold : PlayerPrefs.GetInt(PrefsKeyGold, 500);
        public int CurrentGems => CurrentProfile != null ? CurrentProfile.gems : PlayerPrefs.GetInt(PrefsKeyGems, 50);
        public int CurrentLevel => CurrentProfile != null ? CurrentProfile.level : PlayerPrefs.GetInt(PrefsKeyLevel, 1);
        public int CurrentExp => CurrentProfile != null ? CurrentProfile.exp : PlayerPrefs.GetInt(PrefsKeyExp, 0);
        public int CurrentMaxExp => CurrentProfile != null ? CurrentProfile.max_exp : PlayerPrefs.GetInt(PrefsKeyMaxExp, 100);

        public void AddExp(int amount)
        {
            if (amount <= 0) return;
            if (CurrentProfile == null)
            {
                CurrentProfile = new UserAccountData
                {
                    gmail = CurrentGmail,
                    username = CurrentUsername,
                    elo = CurrentElo,
                    level = PlayerPrefs.GetInt(PrefsKeyLevel, 1),
                    exp = PlayerPrefs.GetInt(PrefsKeyExp, 0),
                    max_exp = PlayerPrefs.GetInt(PrefsKeyMaxExp, 100),
                    gold = CurrentGold,
                    gems = PlayerPrefs.GetInt(PrefsKeyGems, 50),
                    energy = 100
                };
            }

            CurrentProfile.exp += amount;
            bool leveledUp = false;
            while (CurrentProfile.exp >= CurrentProfile.max_exp)
            {
                CurrentProfile.exp -= CurrentProfile.max_exp;
                CurrentProfile.level++;
                CurrentProfile.max_exp = Mathf.RoundToInt(CurrentProfile.max_exp * 1.25f);
                CurrentProfile.gems += 20; // Level up reward!
                leveledUp = true;
            }

            PlayerPrefs.SetInt(PrefsKeyExp, CurrentProfile.exp);
            PlayerPrefs.SetInt(PrefsKeyMaxExp, CurrentProfile.max_exp);
            PlayerPrefs.SetInt(PrefsKeyLevel, CurrentProfile.level);
            PlayerPrefs.SetInt(PrefsKeyGems, CurrentProfile.gems);
            PlayerPrefs.Save();

            OnProfileUpdated?.Invoke(CurrentProfile);
            if (leveledUp)
            {
                Debug.Log($"[UserAccount] LEVEL UP! New level: {CurrentProfile.level} ({CurrentProfile.exp}/{CurrentProfile.max_exp})");
            }
        }

        public void AddGold(int amount)
        {
            if (amount <= 0) return;
            int newGold = CurrentGold + amount;
            if (CurrentProfile != null) CurrentProfile.gold = newGold;
            PlayerPrefs.SetInt(PrefsKeyGold, newGold);
            AegisMech.UI.AegisPrefs.Coins = newGold;
            PlayerPrefs.Save();
            OnProfileUpdated?.Invoke(CurrentProfile);
        }

        public bool SpendGold(int amount)
        {
            if (amount <= 0) return true;
            if (CurrentGold < amount) return false;
            int newGold = CurrentGold - amount;
            if (CurrentProfile != null) CurrentProfile.gold = newGold;
            PlayerPrefs.SetInt(PrefsKeyGold, newGold);
            AegisMech.UI.AegisPrefs.Coins = newGold;
            PlayerPrefs.Save();
            OnProfileUpdated?.Invoke(CurrentProfile);
            return true;
        }

        public void AddGems(int amount)
        {
            if (amount <= 0) return;
            int newGems = CurrentGems + amount;
            if (CurrentProfile != null) CurrentProfile.gems = newGems;
            PlayerPrefs.SetInt(PrefsKeyGems, newGems);
            AegisMech.UI.AegisPrefs.Gems = newGems;
            PlayerPrefs.Save();
            OnProfileUpdated?.Invoke(CurrentProfile);
        }

        public bool SpendGems(int amount)
        {
            if (amount <= 0) return true;
            if (CurrentGems < amount) return false;
            int newGems = CurrentGems - amount;
            if (CurrentProfile != null) CurrentProfile.gems = newGems;
            PlayerPrefs.SetInt(PrefsKeyGems, newGems);
            AegisMech.UI.AegisPrefs.Gems = newGems;
            PlayerPrefs.Save();
            OnProfileUpdated?.Invoke(CurrentProfile);
            return true;
        }

        public UserAccountData CurrentProfile { get; private set; }

        public bool IsLoggedIn => !string.IsNullOrEmpty(CurrentGmail) && !string.IsNullOrEmpty(CurrentUsername);

        public event Action<string, string, int> OnAccountUpdated; // username, gmail, elo
        public event Action<UserAccountData> OnProfileUpdated;
        public event Action OnLoggedOut;

        public string backendApiBaseUrl = "https://aegismech-ar.onrender.com";
        public string googleOAuthClientId = "943520358050-p3a7qpoge6jal8413vqjcqpiood75dam.apps.googleusercontent.com";

        private void Awake()
        {
            if (Instance == null)
            {
                Instance = this;
                DontDestroyOnLoad(gameObject);
                string savedHost = PlayerPrefs.GetString("AegisMech_ServerHost", "");
                if (string.IsNullOrEmpty(savedHost) || savedHost.Contains("localhost") || savedHost.Contains("127.0.0.1") || savedHost.StartsWith("192.168."))
                {
                    savedHost = "aegismech-ar.onrender.com";
                }
                if (!string.IsNullOrEmpty(savedHost))
                {
                    string clean = savedHost.Trim();
                    bool isSecure = clean.StartsWith("https://", StringComparison.OrdinalIgnoreCase) 
                                 || clean.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)
                                 || clean.Contains(".onrender.com")
                                 || (!clean.Contains("localhost") && !clean.Contains("127.0.0.1") && !clean.StartsWith("192.168."));
                    if (clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(7);
                    else if (clean.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(8);
                    else if (clean.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(5);
                    else if (clean.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(6);
                    clean = clean.TrimEnd('/');
                    backendApiBaseUrl = (isSecure ? "https://" : "http://") + clean;
                }
                LoadSavedAccount();
            }
            else
            {
                Destroy(this);
            }
        }

        public void LoadSavedAccount()
        {
            CurrentGmail = PlayerPrefs.GetString(PrefsKeyGmail, "");
            CurrentUsername = PlayerPrefs.GetString(PrefsKeyUsername, "");
            // New accounts use the backend's canonical provisional rating.
            // Keep the legacy migration below for old local saves only.
            CurrentElo = PlayerPrefs.GetInt(PrefsKeyElo, 1500);
            AuthToken = PlayerPrefs.GetString(PrefsKeyAuthToken, "");

            if (IsLoggedIn)
            {
                int savedLevel = PlayerPrefs.GetInt(PrefsKeyLevel, 1);
                int savedExp = PlayerPrefs.GetInt(PrefsKeyExp, 0);
                int savedMaxExp = PlayerPrefs.GetInt(PrefsKeyMaxExp, 100);

                CurrentProfile = new UserAccountData
                {
                    gmail = CurrentGmail,
                    username = CurrentUsername,
                    elo = CurrentElo,
                    level = savedLevel,
                    exp = savedExp,
                    max_exp = savedMaxExp,
                    gold = PlayerPrefs.GetInt(PrefsKeyGold, 500),
                    gems = PlayerPrefs.GetInt(PrefsKeyGems, 50),
                    energy = 100
                };

                // Retroactive progression sync: if player already has match wins/losses but exp is 0,
                // credit their earned EXP and Elo so they don't stay at Lv. 1 0/100 or 400 Elo!
                int totalMatches = PvpWins + AiWins + PvpLosses + AiLosses + PvpDraws + AiDraws;
                if (savedLevel == 1 && savedExp == 0 && totalMatches > 0)
                {
                    int earnedExp = (PvpWins + AiWins) * 60 + (PvpLosses + AiLosses) * 25 + (PvpDraws + AiDraws) * 35;
                    AddExp(earnedExp);
                }

                if (CurrentElo <= 400 && (PvpWins > 0 || PvpLosses > 0))
                {
                    int retroactiveElo = 400 + (PvpWins * 8) - (PvpLosses * 8);
                    CurrentElo = Mathf.Max(100, retroactiveElo);
                    PlayerPrefs.SetInt(PrefsKeyElo, CurrentElo);
                    PlayerPrefs.Save();
                    if (CurrentProfile != null) CurrentProfile.elo = CurrentElo;
                }

                Debug.Log($"[UserAccount] Loaded saved user: {CurrentUsername} ({CurrentGmail}) | Level: {CurrentProfile.level} ({CurrentProfile.exp}/{CurrentProfile.max_exp}) | Elo: {CurrentElo}");
                OnAccountUpdated?.Invoke(CurrentUsername, CurrentGmail, CurrentElo);
                OnProfileUpdated?.Invoke(CurrentProfile);

                // Try fetching latest cloud data from Supabase backend in background
                FetchProfile();
            }
        }

        /// <summary>
        /// Validates username according to user specifications:
        /// Only alphanumeric characters (a-z, A-Z, 0-9), no spaces, no special characters, no accents/diacritics, continuous text.
        /// Valid examples: PhamVaA, DatIT, SiuVipPro, nhavua01, nhavua
        /// </summary>
        public static bool ValidateUsername(string username, out string error)
        {
            error = "";
            if (string.IsNullOrEmpty(username))
            {
                error = "Tên người chơi không được để trống!";
                return false;
            }

            string trimmed = username.Trim();
            if (trimmed.Length < 3 || trimmed.Length > 20)
            {
                error = "Độ dài tên người chơi phải từ 3 đến 20 ký tự!";
                return false;
            }

            if (trimmed.Contains(" "))
            {
                error = "Tên người chơi phải viết liền, không được chứa khoảng cách (space)!";
                return false;
            }

            // Regex: Letters and numbers only, continuous
            if (!Regex.IsMatch(trimmed, "^[a-zA-Z0-9]+$"))
            {
                error = "Tên chỉ được gồm chữ cái (A-Z, a-z) và chữ số (0-9), không có dấu tiếng Việt hay ký tự đặc biệt (Ví dụ: PhamVaA, DatIT, SiuVipPro, nhavua01).";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Validates Gmail format: must end with @gmail.com
        /// </summary>
        public static bool ValidateGmail(string gmail, out string error)
        {
            error = "";
            if (string.IsNullOrEmpty(gmail))
            {
                error = "Địa chỉ Gmail không được để trống!";
                return false;
            }

            string clean = gmail.Trim().ToLowerInvariant();
            if (!clean.EndsWith("@gmail.com") || clean.Length < 11)
            {
                error = "Vui lòng nhập địa chỉ Gmail hợp lệ (kết thúc bằng @gmail.com, ví dụ: nguyenvana@gmail.com)!";
                return false;
            }

            string prefix = clean.Substring(0, clean.IndexOf("@gmail.com"));
            if (string.IsNullOrEmpty(prefix))
            {
                error = "Địa chỉ Gmail không hợp lệ!";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Derives a clean default username from Gmail prefix if the player does not specify one.
        /// Example: nguyenvana@gmail.com -> nguyenvana
        /// </summary>
        public static string DeriveDefaultUsername(string gmail)
        {
            if (string.IsNullOrEmpty(gmail)) return "Player01";

            string prefix = gmail.Split('@')[0];
            string clean = Regex.Replace(prefix, "[^a-zA-Z0-9]", "");
            if (clean.Length < 3) clean += "01";
            if (clean.Length > 20) clean = clean.Substring(0, 20);
            return clean;
        }

        /// <summary>
        /// Authenticates or registers player with Gmail and optional custom username.
        /// </summary>
        public void LoginWithCredentials(string account, string password, bool isRegister, Action<bool, string> onComplete)
        {
            account = account != null ? account.Trim() : "";
            password = password != null ? password.Trim() : "";

            if (string.IsNullOrEmpty(account))
            {
                onComplete?.Invoke(false, AegisLocalization.T("Vui lòng nhập tên tài khoản hoặc email!", "Please enter account or email!"));
                return;
            }

            if (password.Length < 4)
            {
                onComplete?.Invoke(false, AegisLocalization.T("Mật khẩu phải có ít nhất 4 ký tự!", "Password must be at least 4 characters!"));
                return;
            }

            StartCoroutine(LoginWithCredentialsRoutine(account, password, isRegister, onComplete));
        }

        private IEnumerator LoginWithCredentialsRoutine(string account, string password, bool isRegister, Action<bool, string> onComplete)
        {
            string endpoint = isRegister ? "/api/auth/register" : "/api/auth/login";
            string url = $"{backendApiBaseUrl.TrimEnd('/')}{endpoint}";
            string isRegStr = isRegister ? "true" : "false";
            string safeAccount = account.Replace("\\", "\\\\").Replace("\"", "\\\"");
            string safePassword = password.Replace("\\", "\\\\").Replace("\"", "\\\"");
            string jsonBody = $"{{\"account\":\"{safeAccount}\",\"password\":\"{safePassword}\",\"is_register\":{isRegStr}}}";

            using (UnityWebRequest req = new UnityWebRequest(url, "POST"))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody);
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");

                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    try
                    {
                        LoginApiResponse res = JsonUtility.FromJson<LoginApiResponse>(req.downloadHandler.text);
                        if (res != null && res.user != null)
                        {
                            if (!string.IsNullOrEmpty(res.access_token))
                            {
                                AuthToken = res.access_token;
                                PlayerPrefs.SetString(PrefsKeyAuthToken, AuthToken);
                                PlayerPrefs.Save();
                            }
                            ApplyAccount(res.user.gmail, res.user.username, res.user.elo);
                            if (LichessBridge.Instance != null) LichessBridge.Instance.FetchAccountProfile();
                            onComplete?.Invoke(true, isRegister ? AegisLocalization.T("Đăng ký thành công!", "Registration successful!") : AegisLocalization.T("Đăng nhập thành công!", "Sign in successful!"));
                            yield break;
                        }
                    }
                    catch { }
                }

                if (req.responseCode == 400 && !string.IsNullOrEmpty(req.downloadHandler.text))
                {
                    string errText = req.downloadHandler.text;
                    try
                    {
                        int detailIdx = errText.IndexOf("\"detail\":");
                        if (detailIdx >= 0)
                        {
                            string rawDetail = errText.Substring(detailIdx + 9).Trim().Trim('}', '"');
                            errText = rawDetail;
                        }
                    }
                    catch { }
                    onComplete?.Invoke(false, errText);
                    yield break;
                }

                // Fallback offline: clear stale JWT so a previous user's session token is never reused
                AuthToken = "";
                PlayerPrefs.DeleteKey(PrefsKeyAuthToken);
                string derivedUser = account.Contains("@") ? DeriveDefaultUsername(account) : account;
                string derivedGmail = account.Contains("@") ? account : $"{account.ToLowerInvariant()}@aegismech.com";
                ApplyAccount(derivedGmail, derivedUser, 1200);
                onComplete?.Invoke(true, AegisLocalization.T("Đăng nhập thành công (Cục bộ)!", "Signed in successfully (Local)!"));
            }
        }

        public void Login(string gmail, string customUsername, Action<bool, string> onComplete)
        {
            if (!ValidateGmail(gmail, out string gmailErr))
            {
                onComplete?.Invoke(false, gmailErr);
                return;
            }

            string targetName = string.IsNullOrEmpty(customUsername) ? DeriveDefaultUsername(gmail) : customUsername.Trim();
            if (!ValidateUsername(targetName, out string nameErr))
            {
                onComplete?.Invoke(false, nameErr);
                return;
            }

            StartCoroutine(LoginRoutine(gmail.Trim().ToLowerInvariant(), targetName, onComplete));
        }

        private IEnumerator LoginRoutine(string cleanGmail, string cleanUsername, Action<bool, string> onComplete)
        {
            string url = $"{backendApiBaseUrl.TrimEnd('/')}/api/auth/login";
            string jsonBody = $"{{\"gmail\":\"{cleanGmail}\",\"username\":\"{cleanUsername}\"}}";

            using (UnityWebRequest req = new UnityWebRequest(url, "POST"))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody);
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");

                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    try
                    {
                        LoginApiResponse res = JsonUtility.FromJson<LoginApiResponse>(req.downloadHandler.text);
                        if (res != null && res.user != null)
                        {
                            if (!string.IsNullOrEmpty(res.access_token))
                            {
                                AuthToken = res.access_token;
                                PlayerPrefs.SetString(PrefsKeyAuthToken, AuthToken);
                                PlayerPrefs.Save();
                            }
                            ApplyAccount(cleanGmail, res.user.username, res.user.elo);
                            onComplete?.Invoke(true, "Đăng nhập thành công!");
                            yield break;
                        }
                    }
                    catch { }
                }

                // If backend returned error (e.g. username taken by someone else)
                if (req.responseCode == 400 && !string.IsNullOrEmpty(req.downloadHandler.text))
                {
                    string errText = req.downloadHandler.text;
                    try
                    {
                        // Parse FastAPI detail message
                        int detailIdx = errText.IndexOf("\"detail\":");
                        if (detailIdx >= 0)
                        {
                            string rawDetail = errText.Substring(detailIdx + 9).Trim().Trim('}', '"');
                            errText = rawDetail;
                        }
                    }
                    catch { }
                    onComplete?.Invoke(false, errText);
                    yield break;
                }

                // Fallback offline registration if local Docker server is not yet running
                Debug.LogWarning($"[UserAccount] Backend unavailable ({req.error}), falling back to local session validation.");
                ApplyAccount(cleanGmail, cleanUsername, 1200);
                onComplete?.Invoke(true, "Đăng nhập thành công (Chế độ Cục Bộ)!");
            }
        }

        /// <summary>
        /// Initiates 1-Click Google Sign-In. Opens player's browser for Google OAuth
        /// and polls backend session until authenticated.
        /// </summary>
        public void StartGoogleLogin(Action<bool, string> onComplete)
        {
            StartCoroutine(GoogleLoginRoutine(onComplete));
        }

        private IEnumerator GoogleLoginRoutine(Action<bool, string> onComplete)
        {
            string sessionId = Guid.NewGuid().ToString("N");
            string callbackUrl = $"{backendApiBaseUrl.TrimEnd('/')}/api/auth/google/callback";

            // Open accounts.google.com directly to avoid browser phishing heuristic on third-party cloud subdomains
            string googleOAuthUrl = $"https://accounts.google.com/o/oauth2/v2/auth?" +
                                    $"client_id={googleOAuthClientId}&" +
                                    $"redirect_uri={UnityWebRequest.EscapeURL(callbackUrl)}&" +
                                    $"response_type=code&" +
                                    $"scope=openid%20email%20profile&" +
                                    $"state={sessionId}&" +
                                    $"prompt=select_account";

            Debug.Log($"[UserAccount] Opening Google OAuth directly: {googleOAuthUrl}");
            Application.OpenURL(googleOAuthUrl);

            float elapsed = 0f;
            float timeout = 90f;
            string pollUrl = $"{backendApiBaseUrl.TrimEnd('/')}/api/auth/google/poll?session_id={sessionId}";

            while (elapsed < timeout)
            {
                yield return new WaitForSeconds(1.2f);
                elapsed += 1.2f;

                using (UnityWebRequest req = UnityWebRequest.Get(pollUrl))
                {
                    yield return req.SendWebRequest();

                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        string text = req.downloadHandler.text;
                        if (!string.IsNullOrEmpty(text) && text.Contains("\"completed\""))
                        {
                            try
                            {
                                GooglePollResponse pollRes = JsonUtility.FromJson<GooglePollResponse>(text);
                                if (pollRes != null && pollRes.data != null && pollRes.data.user != null)
                                {
                                    if (!string.IsNullOrEmpty(pollRes.data.access_token))
                                    {
                                        AuthToken = pollRes.data.access_token;
                                        PlayerPrefs.SetString(PrefsKeyAuthToken, AuthToken);
                                        PlayerPrefs.Save();
                                    }

                                    ApplyAccount(pollRes.data.user.gmail, pollRes.data.user.username, pollRes.data.user.elo, pollRes.data.user);
                                    if (LichessBridge.Instance != null) LichessBridge.Instance.FetchAccountProfile();
                                    onComplete?.Invoke(true, AegisLocalization.T("Đăng nhập Google thành công!", "Google Sign-in successful!"));
                                    yield break;
                                }
                            }
                            catch (Exception ex)
                            {
                                Debug.LogError($"[UserAccount] Failed to parse Google poll response: {ex.Message}");
                            }
                        }
                        else if (!string.IsNullOrEmpty(text) && text.Contains("\"error\""))
                        {
                            try
                            {
                                GooglePollResponse pollRes = JsonUtility.FromJson<GooglePollResponse>(text);
                                string err = pollRes != null && !string.IsNullOrEmpty(pollRes.message) 
                                    ? pollRes.message 
                                    : AegisLocalization.T("Đăng nhập Google không thành công.", "Google sign-in failed.");
                                onComplete?.Invoke(false, err);
                                yield break;
                            }
                            catch
                            {
                                onComplete?.Invoke(false, AegisLocalization.T("Đăng nhập Google thất bại.", "Google sign-in failed."));
                                yield break;
                            }
                        }
                    }
                }
            }

            onComplete?.Invoke(false, AegisLocalization.T("Quá thời gian chờ đăng nhập Google. Vui lòng thử lại!", "Google sign-in timed out. Please try again!"));
        }

        private void ApplyAccount(string gmail, string username, int elo, UserAccountData fullProfile = null)
        {
            string previousUser = CurrentUsername ?? "";
            bool switchedAccount = !string.IsNullOrEmpty(previousUser)
                                   && !string.Equals(previousUser, username, StringComparison.OrdinalIgnoreCase);

            if (switchedAccount && LichessBridge.Instance != null)
            {
                LichessBridge.Instance.ResetLocalSessionState();
            }
            if (switchedAccount)
            {
                _remoteMatchHistory.Clear();
                _hasRemoteMatchHistory = false;
            }

            CurrentGmail = gmail;
            CurrentUsername = username;
            CurrentElo = elo;

            if (fullProfile != null)
            {
                // The authenticated backend is authoritative. Local PlayerPrefs
                // must not be able to resurrect spent currency or inflate Elo.
                fullProfile.max_exp = Mathf.Max(100, fullProfile.max_exp);
                CurrentProfile = fullProfile;
                CurrentElo = fullProfile.elo;
            }
            else
            {
                CurrentProfile = new UserAccountData
                {
                    gmail = CurrentGmail,
                    username = CurrentUsername,
                    elo = CurrentElo,
                    level = PlayerPrefs.GetInt(PrefsKeyLevel, 1),
                    exp = PlayerPrefs.GetInt(PrefsKeyExp, 0),
                    max_exp = PlayerPrefs.GetInt(PrefsKeyMaxExp, 100),
                    gold = PlayerPrefs.GetInt(PrefsKeyGold, 500),
                    gems = PlayerPrefs.GetInt(PrefsKeyGems, 50),
                    energy = 100
                };
            }

            PlayerPrefs.SetString(PrefsKeyGmail, CurrentGmail);
            PlayerPrefs.SetString(PrefsKeyUsername, CurrentUsername);
            PlayerPrefs.SetInt(PrefsKeyElo, CurrentElo);
            PlayerPrefs.SetInt(PrefsKeyLevel, CurrentProfile.level);
            PlayerPrefs.SetInt(PrefsKeyExp, CurrentProfile.exp);
            PlayerPrefs.SetInt(PrefsKeyMaxExp, CurrentProfile.max_exp);
            PlayerPrefs.SetInt(PrefsKeyGold, CurrentProfile.gold);
            PlayerPrefs.SetInt(PrefsKeyGems, CurrentProfile.gems);
            PlayerPrefs.Save();

            // Sync with OnlineMultiplayerManager
            if (OnlineMultiplayerManager.Instance != null)
            {
                OnlineMultiplayerManager.Instance.playerName = CurrentUsername;
                OnlineMultiplayerManager.Instance.ConnectToLobby();
            }

            OnAccountUpdated?.Invoke(CurrentUsername, CurrentGmail, CurrentElo);
            OnProfileUpdated?.Invoke(CurrentProfile);
        }

        /// <summary>
        /// Fetches full player profile (Level, Exp, Gold, Gems, Elo, Win/Loss/Draw) from Supabase FastAPI.
        /// Safe fallback if offline or backend is unreachable.
        /// </summary>
        public void FetchProfile(Action<bool, UserAccountData> onComplete = null)
        {
            if (string.IsNullOrEmpty(CurrentUsername))
            {
                onComplete?.Invoke(false, null);
                return;
            }
            StartCoroutine(FetchProfileRoutine(CurrentUsername, onComplete));
        }

        private IEnumerator FetchProfileRoutine(string username, Action<bool, UserAccountData> onComplete)
        {
            string url = $"{backendApiBaseUrl.TrimEnd('/')}/api/player/profile?username={UnityWebRequest.EscapeURL(username)}";
            using (UnityWebRequest req = UnityWebRequest.Get(url))
            {
                if (!string.IsNullOrEmpty(AuthToken))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + AuthToken);
                }
                req.timeout = 5;
                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    try
                    {
                        UserAccountData profile = JsonUtility.FromJson<UserAccountData>(req.downloadHandler.text);
                        if (profile != null)
                        {
                            ApplyAccount(profile.gmail, profile.username, profile.elo, profile);
                            onComplete?.Invoke(true, CurrentProfile);
                            yield break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[UserAccount] Failed parsing profile: {ex.Message}");
                    }
                }
                onComplete?.Invoke(false, CurrentProfile);
            }
        }

        private string GetLocalHistoryPrefsKey()
        {
            if (!string.IsNullOrEmpty(CurrentUsername))
                return PrefsKeyLocalMatchHistory + "_" + CurrentUsername.Trim().ToLowerInvariant();
            return PrefsKeyLocalMatchHistory;
        }

        private static bool IsSeededPlaceholder(MatchHistoryItem item)
        {
            return item == null || string.IsNullOrEmpty(item.id) || item.id.StartsWith("m-init-");
        }

        public List<MatchHistoryItem> GetLocalMatchHistory()
        {
            string key = GetLocalHistoryPrefsKey();
            string json = PlayerPrefs.GetString(key, "");

            // Migrate real matches from legacy shared key if per-user key is still empty
            if (string.IsNullOrEmpty(json) && key != PrefsKeyLocalMatchHistory)
            {
                json = PlayerPrefs.GetString(PrefsKeyLocalMatchHistory, "");
            }

            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    LocalMatchHistoryWrapper wrapper = JsonUtility.FromJson<LocalMatchHistoryWrapper>(json);
                    if (wrapper != null && wrapper.matches != null)
                    {
                        var cleaned = wrapper.matches.FindAll(m => m != null && !IsSeededPlaceholder(m));
                        if (cleaned.Count != wrapper.matches.Count)
                        {
                            SaveLocalMatchHistory(cleaned);
                        }
                        return cleaned;
                    }
                }
                catch { }
            }

            return new List<MatchHistoryItem>();
        }

        /// <summary>
        /// Reads the authenticated Supabase response when available. Local
        /// storage is retained strictly as the offline/pending-sync fallback.
        /// </summary>
        public List<MatchHistoryItem> GetPreferredMatchHistory()
        {
            return _hasRemoteMatchHistory
                ? new List<MatchHistoryItem>(_remoteMatchHistory)
                : GetLocalMatchHistory();
        }

        public void AddLocalMatchHistory(MatchHistoryItem item)
        {
            if (item == null) return;
            var list = GetLocalMatchHistory();
            list.RemoveAll(m => IsSeededPlaceholder(m));
            list.Insert(0, item);
            while (list.Count > 50) list.RemoveAt(list.Count - 1);
            SaveLocalMatchHistory(list);
        }

        public void SaveLocalMatchHistory(List<MatchHistoryItem> list)
        {
            try
            {
                LocalMatchHistoryWrapper wrapper = new LocalMatchHistoryWrapper { matches = list ?? new List<MatchHistoryItem>() };
                string json = JsonUtility.ToJson(wrapper);
                PlayerPrefs.SetString(GetLocalHistoryPrefsKey(), json);
                PlayerPrefs.Save();
            }
            catch { }
        }

        public void MergeMatchHistory(MatchHistoryItem[] remoteMatches)
        {
            if (remoteMatches == null || remoteMatches.Length == 0) return;
            var existing = GetLocalMatchHistory();
            existing.RemoveAll(m => IsSeededPlaceholder(m));

            // Keep remote matches (already ordered newest-first by backend) + prepend any unsynced local matches
            var merged = new List<MatchHistoryItem>();

            foreach (var loc in existing)
            {
                bool matchedRemote = false;
                foreach (var rm in remoteMatches)
                {
                    if (rm == null) continue;
                    bool sameId = (!string.IsNullOrEmpty(loc.id) && loc.id == rm.id)
                               || (!string.IsNullOrEmpty(loc.match_code) && loc.match_code == rm.match_code);
                    bool sameSignature = loc.is_ai == rm.is_ai
                                      && loc.result == rm.result
                                      && loc.moves_count == rm.moves_count
                                      && string.Equals(loc.opponent_name, rm.opponent_name, StringComparison.OrdinalIgnoreCase);
                    if (sameId || sameSignature)
                    {
                        matchedRemote = true;
                        break;
                    }
                }
                if (!matchedRemote)
                {
                    merged.Add(loc);
                }
            }

            foreach (var rm in remoteMatches)
            {
                if (rm == null) continue;
                bool dup = merged.Exists(x =>
                    (!string.IsNullOrEmpty(x.id) && x.id == rm.id) ||
                    (!string.IsNullOrEmpty(x.match_code) && x.match_code == rm.match_code));
                if (!dup)
                {
                    merged.Add(rm);
                }
            }

            while (merged.Count > 50) merged.RemoveAt(merged.Count - 1);
            SaveLocalMatchHistory(merged);
        }

        /// <summary>
        /// Fetches match history list from Supabase backend with local fallback.
        /// Passes true to onComplete only when fresh remote data was retrieved and merged.
        /// </summary>
        public void FetchMatchHistory(int limit, Action<bool, MatchHistoryItem[]> onComplete)
        {
            var localMatches = GetLocalMatchHistory();
            if (string.IsNullOrEmpty(CurrentUsername))
            {
                onComplete?.Invoke(false, localMatches.ToArray());
                return;
            }
            StartCoroutine(FetchMatchHistoryRoutine(CurrentUsername, limit, (success, remoteMatches) =>
            {
                if (success && remoteMatches != null)
                {
                    _remoteMatchHistory.Clear();
                    _remoteMatchHistory.AddRange(remoteMatches);
                    _hasRemoteMatchHistory = true;
                    onComplete?.Invoke(true, remoteMatches);
                }
                else
                {
                    onComplete?.Invoke(false, GetLocalMatchHistory().ToArray());
                }
            }));
        }

        private IEnumerator FetchMatchHistoryRoutine(string username, int limit, Action<bool, MatchHistoryItem[]> onComplete)
        {
            string url = $"{backendApiBaseUrl.TrimEnd('/')}/api/player/history?username={UnityWebRequest.EscapeURL(username)}&limit={limit}";
            using (UnityWebRequest req = UnityWebRequest.Get(url))
            {
                if (!string.IsNullOrEmpty(AuthToken))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + AuthToken);
                }
                req.timeout = 15;
                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    try
                    {
                        MatchHistoryResponse res = JsonUtility.FromJson<MatchHistoryResponse>(req.downloadHandler.text);
                        if (res != null && res.matches != null)
                        {
                            onComplete?.Invoke(true, res.matches);
                            yield break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[UserAccount] Failed parsing match history: {ex.Message}");
                    }
                }
                onComplete?.Invoke(false, null);
            }
        }

        /// <summary>
        /// Requests a signed cryptographic match ticket from the backend at match start.
        /// Prevents match result spoofing and replay attacks.
        /// </summary>
        public void StartMatchSession(string opponentName, bool isAi, string role, Action<bool, string> onComplete = null)
        {
            StartMatchSession(opponentName, isAi, role, "", onComplete);
        }

        public void StartMatchSession(string opponentName, bool isAi, string role, string roomId, Action<bool, string> onComplete = null)
        {
            CurrentMatchRoomId = roomId ?? "";
            StartCoroutine(StartMatchSessionRoutine(opponentName, isAi, role, CurrentMatchRoomId, onComplete));
        }

        private IEnumerator StartMatchSessionRoutine(string opponentName, bool isAi, string role, string roomId, Action<bool, string> onComplete)
        {
            string url = $"{backendApiBaseUrl.TrimEnd('/')}/api/match/start";
            string jsonBody = $"{{\"opponent_name\":\"{EscapeJson(opponentName)}\",\"is_ai\":{(isAi ? "true" : "false")},\"player_role\":\"{EscapeJson(role)}\",\"room_id\":{(string.IsNullOrEmpty(roomId) ? "null" : $"\"{EscapeJson(roomId)}\"")}}}";

            using (UnityWebRequest req = new UnityWebRequest(url, "POST"))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody);
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                if (!string.IsNullOrEmpty(AuthToken))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + AuthToken);
                }
                req.timeout = 5;

                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    try
                    {
                        MatchStartResponse res = JsonUtility.FromJson<MatchStartResponse>(req.downloadHandler.text);
                        if (res != null && res.success)
                        {
                            CurrentMatchId = res.match_id;
                            CurrentMatchTicket = res.match_ticket;
                            CurrentMatchRoomId = roomId ?? "";
                            onComplete?.Invoke(true, res.match_ticket);
                            yield break;
                        }
                    }
                    catch { }
                }
                onComplete?.Invoke(false, "");
            }
        }

        /// <summary>
        /// Securely records match result with Playchess-style dynamic Elo & Gold rewards:
        /// - RULE: ONLY ranked Online human matches change Elo! All AI matches, Pass & Play, and local practice modes NEVER modify Elo (eloDelta = 0).
        /// - Trình ngang nhau (|elo_diff| <= 100): Thắng +8, Thua -8, Hòa 0. Vàng: Thắng +100.
        /// - Elo vượt trội (elo_diff > 100): Thắng +7, Thua -9, Hòa -1.
        /// - Underdog (elo_diff < -100): Thắng +9, Thua -7, Hòa +1. Vàng: Thắng +150.
        /// </summary>
        public void RecordMatchResult(string result, string opponentName, bool isAi, string role, int moves, float durationSec, int opponentElo = -1, bool isOnlineMatch = true, Action<bool, MatchRecordResponse> onComplete = null)
        {
            RecordMatchResult(result, opponentName, isAi, role, moves, durationSec, opponentElo, isOnlineMatch, null, null, null, onComplete);
        }

        public void RecordMatchResult(string result, string opponentName, bool isAi, string role, int moves, float durationSec, int opponentElo, bool isOnlineMatch, string[] uciMoves, string[] sanMoves, string pgn, Action<bool, MatchRecordResponse> onComplete)
        {
            if (opponentElo <= 0) opponentElo = CurrentElo;
            int eloDiff = CurrentElo - opponentElo;
            int eloDelta;
            int goldGain;
            int expGain;

            // Aborted match: never changes Elo, rewards 0 gold & exp, does not alter win/loss record
            if (result == "aborted")
            {
                eloDelta = 0;
                goldGain = 0;
                expGain = 0;
            }
            // ONLY ranked Online matches against real humans modify Elo!
            else if (isOnlineMatch && !isAi)
            {
                if (Mathf.Abs(eloDiff) <= 100)
                {
                    eloDelta = (result == "win") ? 8 : ((result == "loss") ? -8 : 0);
                    goldGain = (result == "win") ? 100 : ((result == "loss") ? 20 : 35);
                }
                else if (eloDiff > 100)
                {
                    eloDelta = (result == "win") ? 7 : ((result == "loss") ? -9 : -1);
                    goldGain = (result == "win") ? 80 : ((result == "loss") ? 10 : 25);
                }
                else
                {
                    eloDelta = (result == "win") ? 9 : ((result == "loss") ? -7 : 1);
                    goldGain = (result == "win") ? 150 : ((result == "loss") ? 25 : 45);
                }
                expGain = (result == "win") ? 60 : ((result == "loss") ? 25 : 35);
            }
            else
            {
                // Practice / AI / Local modes: No Elo change!
                eloDelta = 0;
                goldGain = (result == "win") ? 60 : ((result == "loss") ? 15 : 25);
                expGain = (result == "win") ? 50 : ((result == "loss") ? 20 : 30);
            }

            // Online human rating is authoritative on the backend (Glicko-2).
            // Do not apply the legacy fixed preview locally before the response.
            if (isOnlineMatch && !isAi)
                eloDelta = 0;

            bool serverAuthoritativeOnline = isOnlineMatch && !isAi && !string.IsNullOrEmpty(CurrentUsername);

            // Ranked online rewards are granted only after the backend accepts
            // the signed ticket and authoritative room result.
            if (!serverAuthoritativeOnline)
            {
                AddGold(goldGain);
                AddExp(expGain);
            }

            if (result != "aborted" && !serverAuthoritativeOnline)
            {
                if (isAi)
                {
                    if (result == "win") PlayerPrefs.SetInt(PrefsKeyAiWins, AiWins + 1);
                    else if (result == "loss") PlayerPrefs.SetInt(PrefsKeyAiLosses, AiLosses + 1);
                    else PlayerPrefs.SetInt(PrefsKeyAiDraws, AiDraws + 1);
                }
                else
                {
                    if (result == "win") PlayerPrefs.SetInt(PrefsKeyPvpWins, PvpWins + 1);
                    else if (result == "loss") PlayerPrefs.SetInt(PrefsKeyPvpLosses, PvpLosses + 1);
                    else PlayerPrefs.SetInt(PrefsKeyPvpDraws, PvpDraws + 1);
                }
            }

            // Immediately apply local Elo delta
            if (eloDelta != 0)
            {
                CurrentElo = Mathf.Max(100, CurrentElo + eloDelta);
                PlayerPrefs.SetInt(PrefsKeyElo, CurrentElo);
                PlayerPrefs.Save();
                if (CurrentProfile != null) CurrentProfile.elo = CurrentElo;
                OnAccountUpdated?.Invoke(CurrentUsername, CurrentGmail, CurrentElo);
            }

            MatchHistoryItem localItem = new MatchHistoryItem
            {
                id = Guid.NewGuid().ToString().Substring(0, 8),
                match_code = "M-" + UnityEngine.Random.Range(1000, 9999),
                opponent_name = opponentName,
                is_ai = isAi,
                player_role = role,
                result = result,
                score = (result == "win") ? "1 - 0" : ((result == "loss") ? "0 - 1" : ((result == "aborted") ? "* - *" : "½ - ½")),
                elo_change = eloDelta,
                moves_count = moves,
                duration_sec = durationSec,
                duration_seconds = durationSec,
                ended_at = DateTime.Now.ToString("dd/MM/yyyy HH:mm"),
                created_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                moves = uciMoves,
                san_moves = sanMoves,
                pgn = pgn
            };
            // A server-authoritative online game is displayed from Supabase.
            // Queue local history only for local modes or failed remote sync.
            if (!serverAuthoritativeOnline)
            {
                AddLocalMatchHistory(localItem);
            }
            PlayerPrefs.Save();

            if (string.IsNullOrEmpty(CurrentUsername))
            {
                onComplete?.Invoke(true, new MatchRecordResponse
                {
                    success = true,
                    message = "Lưu kết quả cục bộ",
                    elo_change = eloDelta,
                    new_elo = CurrentElo,
                    gold_gained = goldGain,
                    exp_gained = expGain,
                    new_level = (CurrentProfile != null ? CurrentProfile.level : 1),
                    new_exp = (CurrentProfile != null ? CurrentProfile.exp : 0),
                    new_gold = (CurrentProfile != null ? CurrentProfile.gold : CurrentGold)
                });
                return;
            }
            if (!string.IsNullOrEmpty(CurrentMatchTicket) && !string.IsNullOrEmpty(CurrentMatchId))
            {
                StartCoroutine(RecordMatchRoutine(result, opponentName, isAi, role, moves, durationSec, opponentElo, eloDelta, goldGain, expGain, uciMoves, sanMoves, pgn, localItem, onComplete));
            }
            else
            {
                StartCoroutine(StartTicketThenRecordRoutine(result, opponentName, isAi, role, moves, durationSec, opponentElo, eloDelta, goldGain, expGain, uciMoves, sanMoves, pgn, localItem, onComplete));
            }
        }

        public void RecordMatchResult(string result, string opponentName, bool isAi, string role, int moves, float durationSec, Action<bool, MatchRecordResponse> onComplete)
        {
            RecordMatchResult(result, opponentName, isAi, role, moves, durationSec, -1, !isAi, null, null, null, onComplete);
        }

        private IEnumerator StartTicketThenRecordRoutine(string result, string opponentName, bool isAi, string role, int moves, float durationSec, int opponentElo, int localEloDelta, int localGoldGain, int localExpGain, string[] uciMoves, string[] sanMoves, string pgn, MatchHistoryItem localItem, Action<bool, MatchRecordResponse> onComplete)
        {
            bool completed = false;
            bool started = false;
            StartMatchSession(opponentName, isAi, role, CurrentMatchRoomId, (ok, _) =>
            {
                started = ok;
                completed = true;
            });

            float timeoutAt = Time.realtimeSinceStartup + 12f;
            while (!completed && Time.realtimeSinceStartup < timeoutAt)
                yield return null;

            if (!started)
            {
                onComplete?.Invoke(false, null);
                yield break;
            }

            yield return StartCoroutine(RecordMatchRoutine(result, opponentName, isAi, role, moves, durationSec, opponentElo, localEloDelta, localGoldGain, localExpGain, uciMoves, sanMoves, pgn, localItem, onComplete));
        }

        private IEnumerator RecordMatchRoutine(string result, string opponentName, bool isAi, string role, int moves, float durationSec, int opponentElo, int localEloDelta, int localGoldGain, int localExpGain, string[] uciMoves, string[] sanMoves, string pgn, MatchHistoryItem localItem, Action<bool, MatchRecordResponse> onComplete)
        {
            string url = $"{backendApiBaseUrl.TrimEnd('/')}/api/match/record";
            bool serverAuthoritativeOnline = !isAi && !string.IsNullOrEmpty(CurrentMatchRoomId);
            float safeDuration = Mathf.Max(5f, durationSec);
            int safeMoves = Mathf.Max(1, moves);

            System.Text.StringBuilder jsonSb = new System.Text.StringBuilder();
            jsonSb.Append("{");
            jsonSb.Append($"\"username\":\"{EscapeJson(CurrentUsername)}\",");
            jsonSb.Append($"\"opponent_name\":\"{EscapeJson(opponentName)}\",");
            jsonSb.Append($"\"opponent_elo\":{opponentElo},");
            jsonSb.Append($"\"is_ai\":{(isAi ? "true" : "false")},");
            jsonSb.Append($"\"player_role\":\"{role}\",");
            jsonSb.Append($"\"result\":\"{result}\",");
            jsonSb.Append($"\"moves_count\":{safeMoves},");
            jsonSb.Append($"\"duration_sec\":{safeDuration:F1}");

            if (!string.IsNullOrEmpty(CurrentMatchRoomId))
            {
                jsonSb.Append($",\"room_id\":\"{EscapeJson(CurrentMatchRoomId)}\"");
            }

            if (!string.IsNullOrEmpty(CurrentMatchTicket))
            {
                jsonSb.Append($",\"match_ticket\":\"{EscapeJson(CurrentMatchTicket)}\"");
                jsonSb.Append($",\"match_id\":\"{EscapeJson(CurrentMatchId)}\"");
            }

            if (uciMoves != null && uciMoves.Length > 0)
            {
                jsonSb.Append(",\"moves\":[");
                for (int i = 0; i < uciMoves.Length; i++)
                {
                    jsonSb.Append($"\"{EscapeJson(uciMoves[i])}\"");
                    if (i < uciMoves.Length - 1) jsonSb.Append(",");
                }
                jsonSb.Append("]");
            }

            if (sanMoves != null && sanMoves.Length > 0)
            {
                jsonSb.Append(",\"san_moves\":[");
                for (int i = 0; i < sanMoves.Length; i++)
                {
                    jsonSb.Append($"\"{EscapeJson(sanMoves[i])}\"");
                    if (i < sanMoves.Length - 1) jsonSb.Append(",");
                }
                jsonSb.Append("]");
            }

            if (!string.IsNullOrEmpty(pgn))
            {
                jsonSb.Append($",\"pgn\":\"{EscapeJson(pgn)}\"");
            }
            jsonSb.Append("}");

            string jsonBody = jsonSb.ToString();

            using (UnityWebRequest req = new UnityWebRequest(url, "POST"))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody);
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                if (!string.IsNullOrEmpty(AuthToken))
                {
                    req.SetRequestHeader("Authorization", "Bearer " + AuthToken);
                }
                req.timeout = 25;

                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    try
                    {
                        MatchRecordResponse res = JsonUtility.FromJson<MatchRecordResponse>(req.downloadHandler.text);
                        if (res != null && res.success)
                        {
                            // Keep the offline/local fallback consistent with the server ID.
                            if (!serverAuthoritativeOnline && localItem != null && !string.IsNullOrEmpty(res.match_id))
                            {
                                var localList = GetLocalMatchHistory();
                                var found = localList.Find(x => x != null && x.id == localItem.id);
                                if (found != null)
                                {
                                    found.id = res.match_id;
                                    found.elo_change = res.elo_change;
                                    SaveLocalMatchHistory(localList);
                                }
                                localItem.id = res.match_id;
                            }
                            CurrentMatchTicket = "";
                            CurrentMatchId = "";
                            CurrentMatchRoomId = "";
                            CurrentElo = res.new_elo;
                            if (CurrentProfile == null)
                            {
                                CurrentProfile = new UserAccountData
                                {
                                    gmail = CurrentGmail,
                                    username = CurrentUsername,
                                    elo = CurrentElo,
                                    level = res.new_level,
                                    exp = res.new_exp,
                                    max_exp = Mathf.Max(100, res.new_level * 100),
                                    gold = res.new_gold,
                                    gems = 50,
                                    energy = 100
                                };
                            }
                            CurrentProfile.elo = CurrentElo;
                            CurrentProfile.level = Mathf.Max(CurrentProfile.level, res.new_level);
                            CurrentProfile.exp = res.new_exp;
                            CurrentProfile.gold = res.new_gold;
                            CurrentProfile.matches_played += 1;
                            if (result == "win") CurrentProfile.wins += 1;
                            else if (result == "loss") CurrentProfile.losses += 1;
                            else CurrentProfile.draws += 1;

                            ApplyAccount(CurrentGmail, CurrentUsername, CurrentElo, CurrentProfile);
                            FetchMatchHistory(30, null);
                            onComplete?.Invoke(true, res);
                            yield break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[UserAccount] Failed parsing match record response: {ex.Message}");
                    }
                }

                // Never award a ranked online result locally when the backend
                // is unavailable. Keep the ticket and local history so the
                // result can be retried instead of diverging from Supabase.
                if (serverAuthoritativeOnline)
                {
                    Debug.LogWarning($"[UserAccount] Online match result pending backend sync ({req.error}).");
                    if (localItem != null) AddLocalMatchHistory(localItem);
                    onComplete?.Invoke(false, null);
                    yield break;
                }

                // Offline / local progression is safe only for non-ranked modes.
                Debug.LogWarning($"[UserAccount] Match recording offline/local sync ({req.error}): applying local state.");
                if (CurrentProfile == null)
                {
                    CurrentProfile = new UserAccountData
                    {
                        gmail = CurrentGmail,
                        username = CurrentUsername,
                        elo = CurrentElo,
                        level = PlayerPrefs.GetInt(PrefsKeyLevel, 1),
                        exp = PlayerPrefs.GetInt(PrefsKeyExp, 0),
                        max_exp = PlayerPrefs.GetInt(PrefsKeyMaxExp, 100),
                        gold = CurrentGold,
                        gems = PlayerPrefs.GetInt(PrefsKeyGems, 50),
                        energy = 100
                    };
                }
                CurrentProfile.elo = CurrentElo;
                CurrentProfile.matches_played += 1;
                if (result == "win") { CurrentProfile.wins += 1; }
                else if (result == "loss") CurrentProfile.losses += 1;
                else CurrentProfile.draws += 1;

                ApplyAccount(CurrentGmail, CurrentUsername, CurrentElo, CurrentProfile);

                MatchRecordResponse fallbackRes = new MatchRecordResponse
                {
                    success = true,
                    message = "Lưu kết quả cục bộ",
                    elo_change = localEloDelta,
                    new_elo = CurrentElo,
                    gold_gained = localGoldGain,
                    exp_gained = localExpGain,
                    new_level = CurrentProfile.level,
                    new_exp = CurrentProfile.exp,
                    new_gold = CurrentProfile.gold
                };
                onComplete?.Invoke(true, fallbackRes);
            }
        }

        /// <summary>
        /// Fetches global leaderboard list from Supabase backend.
        /// </summary>
        public void FetchLeaderboard(int limit, Action<bool, LeaderboardEntry[]> onComplete)
        {
            StartCoroutine(FetchLeaderboardRoutine(limit, onComplete));
        }

        private IEnumerator FetchLeaderboardRoutine(int limit, Action<bool, LeaderboardEntry[]> onComplete)
        {
            string url = $"{backendApiBaseUrl.TrimEnd('/')}/api/leaderboard?limit={limit}";
            using (UnityWebRequest req = UnityWebRequest.Get(url))
            {
                req.timeout = 5;
                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    try
                    {
                        LeaderboardResponse res = JsonUtility.FromJson<LeaderboardResponse>(req.downloadHandler.text);
                        if (res != null && res.leaderboard != null)
                        {
                            onComplete?.Invoke(true, res.leaderboard);
                            yield break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[UserAccount] Failed parsing leaderboard: {ex.Message}");
                    }
                }
                onComplete?.Invoke(false, null);
            }
        }

        public void RequestMatchAnalysis(string[] uciMoves, string[] sanMoves, string pgn, Action<bool, GameAnalysisData> onComplete)
        {
            StartCoroutine(RequestMatchAnalysisRoutine(uciMoves, sanMoves, pgn, onComplete));
        }

        private IEnumerator RequestMatchAnalysisRoutine(string[] uciMoves, string[] sanMoves, string pgn, Action<bool, GameAnalysisData> onComplete)
        {
            string url = $"{backendApiBaseUrl.TrimEnd('/')}/api/match/analyze";
            System.Text.StringBuilder jsonSb = new System.Text.StringBuilder();
            jsonSb.Append("{");
            bool hasField = false;
            if (uciMoves != null && uciMoves.Length > 0)
            {
                jsonSb.Append("\"moves\":[");
                for (int i = 0; i < uciMoves.Length; i++)
                {
                    jsonSb.Append($"\"{EscapeJson(uciMoves[i])}\"");
                    if (i < uciMoves.Length - 1) jsonSb.Append(",");
                }
                jsonSb.Append("]");
                hasField = true;
            }
            else if (sanMoves != null && sanMoves.Length > 0)
            {
                jsonSb.Append("\"san_moves\":[");
                for (int i = 0; i < sanMoves.Length; i++)
                {
                    jsonSb.Append($"\"{EscapeJson(sanMoves[i])}\"");
                    if (i < sanMoves.Length - 1) jsonSb.Append(",");
                }
                jsonSb.Append("]");
                hasField = true;
            }

            if (!string.IsNullOrEmpty(pgn))
            {
                if (hasField) jsonSb.Append(",");
                jsonSb.Append($"\"pgn\":\"{EscapeJson(pgn)}\"");
                hasField = true;
            }
            jsonSb.Append("}");

            if (hasField)
            {
                using (UnityWebRequest req = new UnityWebRequest(url, "POST"))
                {
                    byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonSb.ToString());
                    req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                    req.downloadHandler = new DownloadHandlerBuffer();
                    req.SetRequestHeader("Content-Type", "application/json");
                    if (!string.IsNullOrEmpty(AuthToken))
                    {
                        req.SetRequestHeader("Authorization", "Bearer " + AuthToken);
                    }
                    req.timeout = 15;

                    yield return req.SendWebRequest();

                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        try
                        {
                            GameAnalysisData analysis = JsonUtility.FromJson<GameAnalysisData>(req.downloadHandler.text);
                            if (analysis != null && analysis.moves != null && analysis.moves.Length > 0)
                            {
                                analysis.success = true;
                                onComplete?.Invoke(true, analysis);
                                yield break;
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.LogWarning($"[UserAccountManager] Remote analysis parse warning: {ex.Message}");
                        }
                    }
                }
            }

            // Fallback: Generate local game analysis
            GameAnalysisData localAnalysis = GenerateLocalGameAnalysis(uciMoves, sanMoves, pgn);
            onComplete?.Invoke(true, localAnalysis);
        }

        public GameAnalysisData GenerateLocalGameAnalysis(string[] uciMoves, string[] sanMoves, string pgn)
        {
            List<string> moveList = new List<string>();
            if (uciMoves != null && uciMoves.Length > 0) moveList.AddRange(uciMoves);
            else if (sanMoves != null && sanMoves.Length > 0) moveList.AddRange(sanMoves);

            GameAnalysisData res = new GameAnalysisData
            {
                success = true,
                total_moves = moveList.Count,
                white_accuracy = 84.5f,
                black_accuracy = 78.2f,
                final_fen = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1"
            };

            List<MoveAnalysisItem> items = new List<MoveAnalysisItem>();
            float currentScore = 0f;
            char[,] simBoard = ChessBoardSimulator.GetInitialBoard();

            for (int i = 0; i < moveList.Count; i++)
            {
                string m = moveList[i];
                bool isWhite = (i % 2 == 0);
                string fromSq = m.Length >= 4 ? m.Substring(0, 2).ToUpper() : "";
                string toSq = m.Length >= 4 ? m.Substring(2, 2).ToUpper() : "";
                string rawSan = (sanMoves != null && i < sanMoves.Length) ? sanMoves[i] : m;
                string san = FormatCleanMoveNotation(rawSan, m);

                string fenBefore = ChessBoardSimulator.BoardToFen(simBoard, isWhite);
                ChessBoardSimulator.ApplyUciMove(simBoard, m);
                string fenAfter = ChessBoardSimulator.BoardToFen(simBoard, !isWhite);

                string judgment = "good";
                string jVi = "Nước tốt 👍";
                string jEn = "Good Move 👍";
                string commVi = "Nước đi an toàn và duy trì cấu trúc vững chắc.";
                string commEn = "Solid move maintaining position.";

                if (i < 4)
                {
                    judgment = "book";
                    jVi = "Khai cuộc 📖";
                    jEn = "Book Move 📖";
                    commVi = "Nước đi bài bản theo sách lý thuyết khai cuộc.";
                    commEn = "Standard theoretical opening book move.";
                }
                else if (san.Contains("#"))
                {
                    judgment = "brilliant";
                    jVi = "Xuất sắc ‼️";
                    jEn = "Brilliant ‼️";
                    commVi = "Nước chiếu hết định đoạt trận đấu hoàn hảo!";
                    commEn = "Decisive checkmate winning the match!";
                    currentScore = isWhite ? 15f : -15f;
                }
                else if (san.Contains("+") || san.Contains("x"))
                {
                    judgment = "best";
                    jVi = "Tối ưu ⭐";
                    jEn = "Best Move ⭐";
                    commVi = "Nước tấn công chủ động và chiếm ưu thế cục diện.";
                    commEn = "Active tactical move gaining initiative.";
                    currentScore += isWhite ? 0.35f : -0.35f;
                }
                else
                {
                    currentScore += isWhite ? UnityEngine.Random.Range(-0.1f, 0.2f) : UnityEngine.Random.Range(-0.2f, 0.1f);
                }

                items.Add(new MoveAnalysisItem
                {
                    ply = i,
                    move_number = (i / 2) + 1,
                    color = isWhite ? "white" : "black",
                    uci = m,
                    san = san,
                    from_square = fromSq,
                    to_square = toSq,
                    fen_before = fenBefore,
                    fen_after = fenAfter,
                    score = Mathf.Round(currentScore * 100f) / 100f,
                    best_move_uci = m,
                    best_move_san = san,
                    judgment = judgment,
                    judgment_vi = jVi,
                    judgment_en = jEn,
                    badge_symbol = (judgment == "brilliant") ? "‼️" : ((judgment == "best") ? "⭐" : "👍"),
                    comment_vi = commVi,
                    comment_en = commEn,
                    accuracy = UnityEngine.Random.Range(85f, 98f)
                });
            }

            res.final_fen = ChessBoardSimulator.BoardToFen(simBoard, moveList.Count % 2 == 0);
            res.moves = items.ToArray();
            return res;
        }

        public static string FormatCleanMoveNotation(string raw, string uci = null)
        {
            if (string.IsNullOrEmpty(raw))
            {
                if (!string.IsNullOrEmpty(uci))
                {
                    if (uci.Length == 4) return $"{uci.Substring(0, 2)}-{uci.Substring(2, 2)}";
                    if (uci.Length == 5) return $"{uci.Substring(0, 2)}-{uci.Substring(2, 2)}={char.ToUpperInvariant(uci[4])}";
                    return uci;
                }
                return "-";
            }

            string s = raw.Trim();
            if (s.Contains("O-O-O") || s.IndexOf("Queenside", StringComparison.OrdinalIgnoreCase) >= 0) return "O-O-O";
            if (s.Contains("O-O") || s.IndexOf("Kingside", StringComparison.OrdinalIgnoreCase) >= 0) return "O-O";

            if (!s.Contains(":") && !s.Contains("->") && !s.Contains("[") && s.Length <= 8)
            {
                return s;
            }

            string promoSuffix = "";
            if (s.IndexOf("=QUEEN", StringComparison.OrdinalIgnoreCase) >= 0 || s.EndsWith("q", StringComparison.OrdinalIgnoreCase)) promoSuffix = "=Q";
            else if (s.IndexOf("=ROOK", StringComparison.OrdinalIgnoreCase) >= 0 || s.EndsWith("r", StringComparison.OrdinalIgnoreCase)) promoSuffix = "=R";
            else if (s.IndexOf("=BISHOP", StringComparison.OrdinalIgnoreCase) >= 0 || s.EndsWith("b", StringComparison.OrdinalIgnoreCase)) promoSuffix = "=B";
            else if (s.IndexOf("=KNIGHT", StringComparison.OrdinalIgnoreCase) >= 0 || s.EndsWith("n", StringComparison.OrdinalIgnoreCase)) promoSuffix = "=N";

            bool isCapture = s.IndexOf("[CAPTURED]", StringComparison.OrdinalIgnoreCase) >= 0 || s.Contains(" x ") || s.Contains("x");

            char pieceLetter = '\0';
            string prefix = s;
            int colonIdx = s.IndexOf(':');
            if (colonIdx > 0)
            {
                prefix = s.Substring(0, colonIdx);
            }
            string prefixLower = prefix.ToLowerInvariant();
            if (prefixLower.Contains("knight")) pieceLetter = 'N';
            else if (prefixLower.Contains("bishop")) pieceLetter = 'B';
            else if (prefixLower.Contains("rook")) pieceLetter = 'R';
            else if (prefixLower.Contains("queen")) pieceLetter = 'Q';
            else if (prefixLower.Contains("king")) pieceLetter = 'K';

            string fromSq = "";
            string toSq = "";
            int arrowIdx = s.IndexOf("->");
            if (arrowIdx > 0)
            {
                string beforeArrow = s.Substring(0, arrowIdx);
                string afterArrow = s.Substring(arrowIdx + 2);
                var mBefore = Regex.Match(beforeArrow, @"([a-hA-H][1-8])");
                if (mBefore.Success) fromSq = mBefore.Groups[1].Value.ToLowerInvariant();
                var mAfter = Regex.Match(afterArrow, @"([a-hA-H][1-8])");
                if (mAfter.Success) toSq = mAfter.Groups[1].Value.ToLowerInvariant();
            }
            else if (!string.IsNullOrEmpty(uci) && uci.Length >= 4)
            {
                fromSq = uci.Substring(0, 2).ToLowerInvariant();
                toSq = uci.Substring(2, 2).ToLowerInvariant();
            }

            if (!string.IsNullOrEmpty(toSq))
            {
                string moveRes;
                if (pieceLetter == '\0') // Pawn
                {
                    if (isCapture && !string.IsNullOrEmpty(fromSq))
                    {
                        moveRes = $"{fromSq[0]}x{toSq}{promoSuffix}";
                    }
                    else
                    {
                        moveRes = $"{toSq}{promoSuffix}";
                    }
                }
                else
                {
                    if (isCapture)
                    {
                        moveRes = $"{pieceLetter}x{toSq}{promoSuffix}";
                    }
                    else
                    {
                        moveRes = $"{pieceLetter}{toSq}{promoSuffix}";
                    }
                }

                if (s.Contains("#") && !moveRes.Contains("#")) moveRes += "#";
                else if (s.Contains("+") && !moveRes.Contains("+") && !moveRes.Contains("#")) moveRes += "+";
                return moveRes;
            }

            string clean = Regex.Replace(s, @"\[.*?\]", "").Trim();
            clean = clean.Replace("White ", "").Replace("Black ", "").Trim();
            return clean.Length > 10 ? clean.Substring(0, 10) : clean;
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\")
                    .Replace("\"", "\\\"")
                    .Replace("\r", "\\r")
                    .Replace("\n", "\\n")
                    .Replace("\t", "\\t");
        }

        public void Logout()
        {
            _remoteMatchHistory.Clear();
            _hasRemoteMatchHistory = false;
            CurrentGmail = "";
            CurrentUsername = "";
            CurrentElo = 1500;
            CurrentProfile = null;
            AuthToken = "";
            CurrentMatchTicket = "";
            CurrentMatchId = "";
            CurrentMatchRoomId = "";

            PlayerPrefs.DeleteKey(PrefsKeyGmail);
            PlayerPrefs.DeleteKey(PrefsKeyUsername);
            PlayerPrefs.DeleteKey(PrefsKeyElo);
            PlayerPrefs.DeleteKey(PrefsKeyLevel);
            PlayerPrefs.DeleteKey(PrefsKeyExp);
            PlayerPrefs.DeleteKey(PrefsKeyMaxExp);
            PlayerPrefs.DeleteKey(PrefsKeyGold);
            PlayerPrefs.DeleteKey(PrefsKeyGems);
            PlayerPrefs.DeleteKey(PrefsKeyAuthToken);
            PlayerPrefs.Save();

            if (LichessBridge.Instance != null)
            {
                LichessBridge.Instance.ResetLocalSessionState();
            }

            if (OnlineMultiplayerManager.Instance != null)
            {
                OnlineMultiplayerManager.Instance.DisconnectLobby();
                OnlineMultiplayerManager.Instance.Disconnect();
            }

            OnLoggedOut?.Invoke();
        }
    }

    /// <summary>
    /// Pure C# Chess Board Simulator for replaying UCI moves, generating valid FENs,
    /// and rendering piece positions on 2D diagrams during game review.
    /// </summary>
    public static class ChessBoardSimulator
    {
        public static char[,] GetInitialBoard()
        {
            char[,] b = new char[8, 8];
            for (int f = 0; f < 8; f++)
                for (int r = 0; r < 8; r++)
                    b[f, r] = '.';

            // White pieces (rank 0 = row 1 in chess)
            b[0, 0] = 'R'; b[1, 0] = 'N'; b[2, 0] = 'B'; b[3, 0] = 'Q';
            b[4, 0] = 'K'; b[5, 0] = 'B'; b[6, 0] = 'N'; b[7, 0] = 'R';
            for (int f = 0; f < 8; f++) b[f, 1] = 'P';

            // Black pieces (rank 7 = row 8 in chess)
            b[0, 7] = 'r'; b[1, 7] = 'n'; b[2, 7] = 'b'; b[3, 7] = 'q';
            b[4, 7] = 'k'; b[5, 7] = 'b'; b[6, 7] = 'n'; b[7, 7] = 'r';
            for (int f = 0; f < 8; f++) b[f, 6] = 'p';

            return b;
        }

        public static bool ApplyUciMove(char[,] board, string uci)
        {
            if (string.IsNullOrEmpty(uci) || uci.Length < 4) return false;
            string m = uci.Trim().ToLowerInvariant();
            int fromX = m[0] - 'a';
            int fromY = m[1] - '1';
            int toX = m[2] - 'a';
            int toY = m[3] - '1';

            if (fromX < 0 || fromX >= 8 || fromY < 0 || fromY >= 8) return false;
            if (toX < 0 || toX >= 8 || toY < 0 || toY >= 8) return false;

            char piece = board[fromX, fromY];
            if (piece == '.') return false;

            // Castling
            if (piece == 'K' && fromX == 4 && fromY == 0)
            {
                if (toX == 6 && toY == 0) // e1g1: White kingside
                {
                    board[5, 0] = board[7, 0];
                    board[7, 0] = '.';
                }
                else if (toX == 2 && toY == 0) // e1c1: White queenside
                {
                    board[3, 0] = board[0, 0];
                    board[0, 0] = '.';
                }
            }
            else if (piece == 'k' && fromX == 4 && fromY == 7)
            {
                if (toX == 6 && toY == 7) // e8g8: Black kingside
                {
                    board[5, 7] = board[7, 7];
                    board[7, 7] = '.';
                }
                else if (toX == 2 && toY == 7) // e8c8: Black queenside
                {
                    board[3, 7] = board[0, 7];
                    board[0, 7] = '.';
                }
            }

            // En passant: pawn moves diagonally to empty square
            if ((piece == 'P' || piece == 'p') && fromX != toX && board[toX, toY] == '.')
            {
                board[toX, fromY] = '.';
            }

            // Promotion
            if (m.Length >= 5)
            {
                char promo = char.ToLowerInvariant(m[4]);
                piece = (piece == 'P') ? char.ToUpperInvariant(promo) : promo;
            }

            board[toX, toY] = piece;
            board[fromX, fromY] = '.';
            return true;
        }

        public static string BoardToFen(char[,] board, bool whiteTurn)
        {
            StringBuilder sb = new StringBuilder();
            for (int r = 7; r >= 0; r--)
            {
                int emptyCount = 0;
                for (int f = 0; f < 8; f++)
                {
                    char c = board[f, r];
                    if (c == '.')
                    {
                        emptyCount++;
                    }
                    else
                    {
                        if (emptyCount > 0)
                        {
                            sb.Append(emptyCount);
                            emptyCount = 0;
                        }
                        sb.Append(c);
                    }
                }
                if (emptyCount > 0) sb.Append(emptyCount);
                if (r > 0) sb.Append('/');
            }
            sb.Append(whiteTurn ? " w" : " b");
            sb.Append(" KQkq - 0 1");
            return sb.ToString();
        }

        public static List<TutorialPieceMarker> BoardToPieceMarkers(char[,] board)
        {
            var list = new List<TutorialPieceMarker>();
            for (int f = 0; f < 8; f++)
            {
                for (int r = 0; r < 8; r++)
                {
                    char c = board[f, r];
                    if (c == '.') continue;
                    bool isWhite = char.IsUpper(c);
                    char lower = char.ToLowerInvariant(c);
                    string sym = lower switch
                    {
                        'p' => isWhite ? "♙" : "♟",
                        'n' => isWhite ? "♘" : "♞",
                        'b' => isWhite ? "♗" : "♝",
                        'r' => isWhite ? "♖" : "♜",
                        'q' => isWhite ? "♕" : "♛",
                        'k' => isWhite ? "♔" : "♚",
                        _ => ""
                    };
                    list.Add(new TutorialPieceMarker(f, r, sym, isWhite));
                }
            }
            return list;
        }

        public static List<TutorialPieceMarker> SimulateBoardUpToPly(IList<string> uciMoves, int targetPly)
        {
            char[,] board = GetInitialBoard();
            if (uciMoves != null && targetPly > 0)
            {
                int limit = Mathf.Min(targetPly, uciMoves.Count);
                for (int i = 0; i < limit; i++)
                {
                    ApplyUciMove(board, uciMoves[i]);
                }
            }
            return BoardToPieceMarkers(board);
        }
    }
}
