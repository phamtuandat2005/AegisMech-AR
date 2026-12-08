# ⚔️ AegisMech AR (3D Mech AR Chess)

**AegisMech AR** là game cờ vua chiến thuật 3D/AR phát triển trên **Unity 6000.3.20f1 LTS (URP)**, kết hợp mô hình quân cờ cơ khí 3D + tạo hình *Procedural Mesh* bằng C#, bộ luật cờ vua chuẩn FIDE, thi đấu trực tuyến thời gian thực qua **FastAPI + WebSocket (Render.com)** song song với **Lichess.org Board API**, cơ sở dữ liệu **Supabase PostgreSQL**, AI **Minimax / PyTorch MobileNetV3** và đồng bộ IoT **Adafruit IO**.

[![Unity](https://img.shields.io/badge/Unity-6000.3.20f1%20LTS-black?logo=unity)](https://unity.com/)
[![Render](https://img.shields.io/badge/Backend-Render.com%20(FastAPI%20%2B%20WSS)-46E3B7?logo=render&logoColor=white)](https://aegismech-ar.onrender.com)
[![Supabase](https://img.shields.io/badge/Database-Supabase%20PostgreSQL-3ECF8E?logo=supabase&logoColor=white)](https://supabase.com)
[![Lichess](https://img.shields.io/badge/Online-Lichess.org%20Board%20API-lightgrey)](https://lichess.org)
[![PyTorch](https://img.shields.io/badge/AI-PyTorch%20MobileNetV3%20%2B%20Minimax-EE4C2C?logo=pytorch&logoColor=white)](https://pytorch.org)
[![Adafruit IO](https://img.shields.io/badge/IoT-Adafruit%20IO-000000?logo=adafruit)](https://io.adafruit.com)

---

## 📑 Mục lục
1. [Hạ tầng Cloud & Dịch vụ đang chạy](#1-hạ-tầng-cloud--dịch-vụ-đang-chạy)
2. [Tính năng chính đã triển khai](#2-tính-năng-chính-đã-triển-khai)
3. [Kiến trúc hệ thống](#3-kiến-trúc-hệ-thống)
4. [Cấu trúc thư mục thực tế](#4-cấu-trúc-thư-mục-thực-tế)
5. [Tài liệu API & Giao thức WebSocket](#5-tài-liệu-api--giao-thức-websocket)
6. [Hướng dẫn cài đặt, chạy & đóng gói Release](#6-hướng-dẫn-cài-đặt-chạy--đóng-gói-release)
7. [Kiểm thử (Tests)](#7-kiểm-thử-tests)

---

## 1. Hạ tầng Cloud & Dịch vụ đang chạy

- **API Base URL (Render.com):** `https://aegismech-ar.onrender.com`
- **WebSocket Gateway:** `wss://aegismech-ar.onrender.com`
- **Healthcheck:** [`GET https://aegismech-ar.onrender.com/health`](https://aegismech-ar.onrender.com/health)
- **Swagger UI:** [`https://aegismech-ar.onrender.com/docs`](https://aegismech-ar.onrender.com/docs)
- **Web Play Deck:** [`https://aegismech-ar.onrender.com/play`](https://aegismech-ar.onrender.com/play) — giao diện web phục vụ chơi trực tuyến chéo với Unity.
- **Cơ sở dữ liệu:** Supabase PostgreSQL (SQLAlchemy 2.0 Async + `asyncpg`), tự động fallback sang SQLite cục bộ (`mech_chess.db`) khi chạy offline.
- **Lichess Bridge:** Tự đồng bộ token từ `.env.local` (Editor/local), `Resources/lichess_bridge_key` (nếu đóng gói nội bộ) hoặc từ backend `GET /api/lichess/bridge-config` (đọc biến môi trường `LICHESS_TOKEN` trên Render).
- **IoT Telemetry:** Adafruit IO (`turn-counter`, `ai-confidence`, `board-status`, `last-move`, `remote-command`), đọc khóa từ `adafruit_key.txt` (không commit lên Git).

---

## 2. Tính năng chính đã triển khai

### 🎮 5 Chế độ chơi chính (`MainMenu2D.cs`)
1. **Đấu với máy (Vs Computer):** 4 cấp độ khó AI Minimax Alpha-Beta (kèm truy vấn backend `/api/ai-move` ở cấp cao), chọn phe Trắng/Đen và chọn thời gian thi đấu.
2. **Đấu Online (Online Match):** Mở **Đấu Trường Online** gồm **2 lựa chọn**:
   - **⚔️ Đấu Online (Ghép trận toàn cầu):** Quét **song song** hàng chờ trên **Aegis Server** và **Lichess.org** (`LichessBridge.cs`) mà người chơi không cần nhập API key/token; kèm nút **⚡ Ghép Nhanh (Đấu Ngay)** tự hiện sau 8 giây nếu hàng chờ chưa có người chơi thứ 2.
   - **👥 Thách đấu bạn bè (Friend Duel):** Xem danh sách người chơi đang trực tuyến và gửi lời mời thách đấu trực tiếp theo tên tài khoản.
3. **Hai người (Pass & Play):** Đấu luân phiên 2 người trên cùng một thiết bị.
4. **Săn Vàng (Gold Rush — `GestureRun/`):** Minigame 2D điều khiển nhân vật bằng cử chỉ tay qua Camera (`HandTracker.cs` + mô hình ONNX trong `Resources/HandTracking/`) để kiếm vàng mua skin/bàn cờ/avatar.
5. **Học cờ & Puzzle (Learn & Puzzles):** Luyện khai cuộc (như Phòng thủ Sicilian) và thế cờ chiến thuật.

### ♟️ Bàn cờ 3D, Luật FIDE, AR & Minigame
- **Quân cờ & Đấu trường 3D (`ProceduralMechFactory.cs`, `ChessBoard3DManager.cs`, `ArenaKit.cs`, `MapArenaManager.cs`, `SpiritBlossomArena.cs`):**
  - Nạp mô hình `.glb` từ `Resources/Models/Mech/` (có fallback tạo hình *Procedural Mesh* 100% bằng C#), 4 chủ đề đấu trường (*Sakura / Spirit Blossom*, *Pantheon*, *Magma*, *Crystal*).
  - Đã cấu hình `Universal Render Pipeline/Lit`, `Universal Render Pipeline/Unlit` và `Particles/Unlit` trong `ProjectSettings/GraphicsSettings.asset` (`Always Included Shaders`) kèm fallback shader an toàn để hiển thị đầy đủ trên bản Release APK Android.
- **Hoạt ảnh chiến đấu (`MechPieceAnimator.cs`):** Đòn chém năng lượng, hiệu ứng ăn quân, rung giật EMP, hỗ trợ chạm nhanh để bỏ qua animation và Watchdog chống kẹt lượt.
- **Bộ luật cờ vua chuẩn FIDE:** Chiếu, chiếu hết, nhập thành gần/xa (`O-O`, `O-O-O`), bắt tốt qua đường (*En Passant*), chọn quân phong cấp (`Queen`/`Rook`/`Bishop`/`Knight`), hòa cờ (*Stalemate*, thiếu quân, luật 50 nước), xuất/nhập **FEN** & **PGN**, hoàn tác, đầu hàng và xin hòa.
- **Hybrid AR & Camera (`HybridARController.cs`, `MobileTouchInput.cs`):** Bật/tắt AR Foundation / Webcam ngay trong trận đấu, quét thẻ bài chiến thuật gửi về backend PyTorch MobileNetV3; tự động tắt camera khi hết trận; hỗ trợ chạm chọn, xoay 360° quán tính và pinch zoom trên cảm ứng.
- **Minigame ăn quân (`CombatMinigame2D.cs`):** Minigame 2D *Rune Ward Shatter* sử dụng vật lý 2D.

### 🌐 Đồng bộ Online, Tài khoản & Tối ưu hiệu năng
- **Mạng thời gian thực (`OnlineMultiplayerManager.cs`, `LichessBridge.cs`):**
  - WebSocket theo phiên (`_lobbySessionId`, `_gameSessionId`) chống lỗi tự ngắt kết nối; xác thực JWT qua gói `auth` sau bắt tay; tự đánh thức Render Cold Start (chờ tới 45 giây); heartbeat `ping`/`pong` mỗi 10 giây.
  - Khóa màu quân Trắng/Đen (`assigned_roles`), tự xoay camera theo phe Đen/Trắng, đồng bộ nước đi kèm quân phong cấp (`q`/`r`/`b`/`n`), đầu hàng (`resign`), thoát trận và biểu cảm (`InGameEmoteManager.cs`).
  - Khi đấu Lichess, đồng bộ đồng hồ trực tiếp từ server (`wtime`/`btime` qua `UIManager2D.SyncExternalClocks`) và lọc ván cũ (`_ignoredExistingGameIds`).
- **Tài khoản, Elo & Phân tích (`UserAccountManager.cs`, `security.py`, `chess_analyzer.py`):**
  - Đăng nhập/đăng ký Tài khoản + Mật khẩu (PBKDF2), đăng nhập nhanh Gmail hoặc Google OAuth (`/api/auth/google/*`), JWT HS256, vé trận đấu HMAC, thống kê & lịch sử đấu có bộ lọc (*Tất cả / Online / Đấu Máy*), xem lại & phân tích ván đấu sau trận (`GameReview`).
- **UI, Âm thanh & Tối ưu khởi động:**
  - Giao diện đa màn hình, song ngữ **Tiếng Việt / English** (`AegisLocalization.cs`), Cửa hàng & Bộ sưu tập, Avatar tròn (`AvatarCatalog.cs`), Hướng dẫn 20 trang (`TutorialDataModel.cs`), Âm thanh/Nhạc nền đa tầng (`AegisAudioManager.cs`, `AegisMusicManager.cs`).
  - Tối ưu tốc độ vào Play Mode: nén 9-slice 2× trong `ArcaneAssetLoader.cs`, lazy-load các modal phụ trong `MainMenu2D.cs`, và trì hoãn dựng bàn cờ 3D đến khi bắt đầu ván đấu (`ChessBoard3DManager.EnsureBoardBuilt`).

---

## 3. Kiến trúc hệ thống

```mermaid
flowchart LR
    Unity["Unity 6000.3 Client<br/>(3D Board, UI, AR, GestureRun)"]
    Lichess["Lichess.org Board API<br/>(Global Human Opponents)"]
    Render["Render Cloud (Docker)<br/>FastAPI + WebSocket + PyTorch"]
    DB[("Supabase PostgreSQL<br/>/ SQLite Fallback")]
    AIO["Adafruit IO<br/>(Telemetry & Remote Cmd)"]

    Unity <-->|"WSS /ws/lobby & /ws/chess<br/>HTTPS REST"| Render
    Unity <-->|"HTTPS Stream & Move API"| Lichess
    Render <-->|"SQLAlchemy Async (asyncpg)"| DB
    Unity <-->|"HTTPS REST Telemetry"| AIO
```

---

## 4. Cấu trúc thư mục thực tế

```text
AegisMech AR/
├── Assets/
│   ├── Resources/                   # Models/Mech, Models/Environment, ArenaAssets, Textures,
│   │                                # HandTracking (.onnx), GestureRun, Audio, Fonts
│   ├── Scenes/
│   │   └── SampleScene.unity        # Scene chính (tự khởi tạo qua MechGameBootstrapper)
│   ├── Scripts/
│   │   ├── MechGameBootstrapper.cs  # [AfterSceneLoad] Tự động dựng GameController & các manager
│   │   ├── AR/                      # HybridARController (AR Foundation & Webcam fallback)
│   │   ├── Chess3D/                 # ChessBoard3DManager, ChessPiece3D, ArenaKit, ArenaBuilders,
│   │   │                            # MapArenaManager, SpiritBlossomArena
│   │   ├── Cloud/                   # AdafruitIOCloudConnector
│   │   ├── Combat2D/                # CombatMinigame2D
│   │   ├── Editor/                  # ChessRulesAuditTest, TutorialSystemAuditTest,
│   │   │                            # MobileBuildConfigurator, UIKitImportRules, AegisUIBuilder...
│   │   ├── GestureRun/              # GestureRunGame, HandTracker (minigame Săn Vàng)
│   │   ├── Mobile/                  # MobileTouchInput
│   │   ├── Multiplayer/             # UserAccountManager, OnlineMultiplayerManager, LichessBridge
│   │   ├── ProceduralMech/          # ProceduralMechFactory, MechPieceAnimator, HologramStandeeBillboard
│   │   └── UI/                      # MainMenu2D, UIManager2D, ArcaneAssetLoader, MedievalUIAssetLoader,
│   │                                # AvatarCatalog, AegisAudioManager, AegisMusicManager,
│   │                                # AegisLocalization, InGameEmoteManager, TutorialDataModel, UI/Aegis/*
│   ├── Settings/                    # URP Pipeline & Build Profiles
│   └── XR/                          # Cấu hình XR Plug-in Management / OpenXR
├── backend-ai-docker/
│   ├── Dockerfile
│   ├── docker-compose.yml
│   ├── requirements.txt
│   ├── start-backend.bat
│   ├── alembic/                     # Database migrations
│   ├── tests/                       # Bộ test mạng, CRUD, bảo mật & phân tích cờ
│   └── app/
│       ├── main.py                  # FastAPI REST + WebSocket Lobby/Chess + MobileNetV3 + Minimax
│       ├── presence.py              # Quản lý người chơi online, hàng đợi Elo & lời mời đấu
│       ├── chess_analyzer.py        # Phân tích nước đi & độ chính xác sau trận
│       ├── config.py                # Cấu hình môi trường & chuỗi kết nối DB
│       ├── database.py              # SQLAlchemy Async Engine (Supabase / SQLite)
│       ├── models.py                # ORM: players, player_stats, match_history
│       ├── crud.py                  # Truy vấn tài khoản, Elo, bảng xếp hạng, lịch sử đấu
│       ├── schemas.py               # Pydantic schemas
│       ├── security.py              # JWT HS256, PBKDF2 password hash, HMAC match ticket, rate limiter
│       └── web_play.html            # Giao diện web chơi thử trực tiếp trên trình duyệt
├── UIKit/                           # Dữ liệu 9-slice border cho UIKitImportRules
├── docs/                            # Sơ đồ kiến trúc (system_architecture.svg)
├── Dockerfile                       # Dockerfile root cho Render.com
├── render.yaml                      # Cấu hình triển khai Render
└── README.md
```

---

## 5. Tài liệu API & Giao thức WebSocket

### REST API (`backend-ai-docker/app/main.py`)
| Phương thức | Đường dẫn | Mô tả |
| :---: | :--- | :--- |
| `GET` | `/` , `/health` | Kiểm tra trạng thái container, Google OAuth & Lichess Bridge |
| `GET` | `/api/lichess/bridge-config` | Trả cấu hình Lichess Bridge từ biến môi trường `LICHESS_TOKEN` cho client APK/PC |
| `GET` | `/play` | Trang web chơi cờ trực tuyến chéo với Unity |
| `POST` | `/api/recognize-card`, `/api/recognize-card-upload` | Nhận diện thẻ bài từ ảnh Base64/upload bằng PyTorch MobileNetV3 |
| `POST` | `/api/ai-move` | Tính nước đi AI Minimax theo chuỗi FEN & độ sâu |
| `POST` | `/api/auth/login` | Đăng nhập / đăng ký tài khoản hoặc Gmail, cấp JWT |
| `GET`/`POST` | `/api/auth/google/login`, `/callback`, `/poll`, `/api/auth/google` | Luồng đăng nhập Google OAuth |
| `GET` | `/api/player/profile`, `/api/player/stats`, `/api/player/history` | Hồ sơ người chơi, chỉ số Elo và lịch sử ván đấu |
| `POST` | `/api/match/start`, `/api/match/record` | Tạo vé HMAC cho ván đấu và lưu kết quả, Elo, vàng, phân tích |
| `POST`/`GET` | `/api/match/analyze`, `/api/match/{match_id}/analysis` | Phân tích độ chính xác từng nước đi sau ván |
| `GET` | `/api/leaderboard`, `/api/players/online`, `/api/players/search`, `/api/matchmaking/status`, `/api/rooms` | Bảng xếp hạng, danh sách online, hàng chờ và phòng đấu |

### WebSocket thời gian thực
- **Lobby (`/ws/lobby/{username}`):**
  - Client gửi: `auth` (`token`), `find_match` (`time_control`), `cancel_match`, `invite_friend` (`target_username`), `respond_invite` (`invite_id`, `from_username`, `room_id`, `accepted`), `ping`.
  - Server gửi: `online_players`, `searching`, `match_found`, `friend_invite`, `duel_start`, `invite_declined`, `invite_error`, `session_superseded`, `pong`.
- **Phòng đấu (`/ws/chess/{room_id}?role=white|black`):**
  - Client gửi: `move` (`from`, `to`, `promotion`, `notation`), `resign`, `emote`, `ping`.
  - `reset` không được chấp nhận trong phòng ranked; muốn đấu lại phải ghép phòng mới.
  - Server gửi: `role_assigned`, `opponent_joined`, `opponent_move`, `opponent_resigned`, `opponent_emote`, `opponent_disconnected`, `game_reset`, `pong`.

---

## 6. Hướng dẫn cài đặt, chạy & đóng gói Release

> **Lưu ý Git LFS:** Dự án sử dụng Git LFS (`.gitattributes`) cho model/texture/audio. Sau khi clone, chạy `git lfs pull` để tải đủ tài nguyên nhị phân.

### A. Chạy trên Unity Editor
1. Mở project bằng **Unity 6000.3.20f1 LTS**.
2. Mở `Assets/Scenes/SampleScene.unity` và nhấn **Play (▶)**.
3. *(Tùy chọn local)* Đặt Lichess Personal Token (`lip_...`, quyền `board:play`) vào `.env.local` và Adafruit Active Key vào `adafruit_key.txt` ở thư mục gốc (cả hai không commit lên Git).

### B. Đóng gói Android APK (Release)
1. Trong Unity Editor:
   - Cách nhanh: chọn menu **`MechChess` → `Build Android APK (1-Click)`** (tự chuyển về **Android** chuẩn, bật `IL2CPP`, `ARM64`, `Min API 26`, nén `LZ4HC`, xuất ra `Builds/Android/MechChessAR.apk`).
   - Hoặc qua **`File` → `Build Profiles`**: chọn **`Android™`** ở cột Platforms bên trái → **Switch Profile** (không dùng `Android XR`), chọn `Compression Method: LZ4HC` rồi bấm **Build**.
2. Để APK trên điện thoại ghép được người chơi **Lichess.org** tự động như trong Editor: thêm biến môi trường **`LICHESS_TOKEN`** (`lip_...`) trên **Render Dashboard** của service `aegismech-ar`.

### C. Đóng gói Windows (.exe)
Vào **`File` → `Build Profiles`** → chọn **Windows** → kiểm tra `SampleScene.unity` đã tick → tắt *Development Build* → bấm **Build**.

### D. Chạy Backend cục bộ (tùy chọn phát triển)
```bash
cd backend-ai-docker
pip install -r requirements.txt
uvicorn app.main:app --host 0.0.0.0 --port 8000 --reload
```
Hoặc dùng `start-backend.bat` / `docker-compose up --build`.

### E. Migration cơ sở dữ liệu production

Docker chạy `alembic upgrade head` trước khi khởi động FastAPI. Chuỗi migration hiện tại là `7d5e9a3c2f88` và có hỗ trợ schema legacy đã tồn tại bảng nhưng chưa có `alembic_version`. Migration mới thêm quan hệ bạn bè (`friendships`), lời mời kết bạn (`friend_requests`) và GIN/`pg_trgm` index cho tìm kiếm username tương đối.

Nếu chạy thủ công, thực hiện trong thư mục `backend-ai-docker` sau khi kiểm tra đúng `DATABASE_URL`:

```bash
alembic upgrade head
```

Lệnh này bổ sung schema còn thiếu (`rating_deviation`, `password_hash`, dữ liệu lịch sử trận và match tickets), không xóa bảng/dữ liệu hiện hữu. Không chạy `downgrade` trên production nếu chưa có kế hoạch backup/rollback.

---

## 7. Kiểm thử (Tests)

- **Unity Editor:**
  - `Assets/Scripts/Editor/ChessRulesAuditTest.cs` — Kiểm thử luật cờ FIDE (tốt, nhập thành, en passant, phong cấp, chiếu/chiếu hết, stalemate, click/skip/watchdog).
  - `Assets/Scripts/Editor/TutorialSystemAuditTest.cs` — Kiểm thử 4 tab, 20 trang hướng dẫn và song ngữ.
- **Backend (`backend-ai-docker/tests/`):**
  - `test_database_crud.py`, `test_security_hardening.py`, `test_live_network_and_ws.py`, `test_chess_analyzer.py`.
