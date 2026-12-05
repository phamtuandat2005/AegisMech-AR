# ⚔️ AegisMech AR (3D Mech AR Chess)

**AegisMech AR** là game cờ vua chiến thuật 3D/AR phát triển trên **Unity 6000.3.20f1 LTS (URP)**, kết hợp tạo hình quân cờ cơ khí 3D hoàn toàn bằng mã C# (*Procedural Mesh*), luật cờ vua chuẩn FIDE, thi đấu trực tuyến thời gian thực qua **FastAPI + WebSocket (Render.com)** & **Lichess.org**, cơ sở dữ liệu **Supabase PostgreSQL**, AI **Minimax / MobileNetV3 (PyTorch)** và đồng bộ IoT **Adafruit IO**.

[![Unity](https://img.shields.io/badge/Unity-6000.3.20f1%20LTS-black?logo=unity)](https://unity.com/)
[![Render](https://img.shields.io/badge/Backend-Render.com%20(FastAPI%20%2B%20WSS)-46E3B7?logo=render&logoColor=white)](https://aegismech-ar.onrender.com)
[![Supabase](https://img.shields.io/badge/Database-Supabase%20PostgreSQL-3ECF8E?logo=supabase&logoColor=white)](https://supabase.com)
[![Lichess](https://img.shields.io/badge/Online-Lichess.org%20Board%20API-lightgrey)](https://lichess.org)
[![PyTorch](https://img.shields.io/badge/AI-PyTorch%20MobileNetV3%20%2B%20Minimax-EE4C2C?logo=pytorch&logoColor=white)](https://pytorch.org)
[![Adafruit IO](https://img.shields.io/badge/IoT-Adafruit%20IO-000000?logo=adafruit)](https://io.adafruit.com)

---

## 📑 Mục lục
1. [Hạ tầng Cloud đang hoạt động](#1-hạ-tầng-cloud-đang-hoạt-động)
2. [Tính năng chính đã triển khai](#2-tính-năng-chính-đã-triển-khai)
3. [Kiến trúc hệ thống](#3-kiến-trúc-hệ-thống)
4. [Cấu trúc thư mục thực tế](#4-cấu-trúc-thư-mục-thực-tế)
5. [Giao thức API & WebSocket](#5-giao-thức-api--websocket)
6. [Hướng dẫn cài đặt & chạy](#6-hướng-dẫn-cài-đặt--chạy)
7. [Kiểm thử (Tests)](#7-kiểm-thử-tests)

---

## 1. Hạ tầng Cloud đang hoạt động

Client Unity kết nối trực tiếp tới backend đóng gói Docker trên Render.com:

- **HTTP API Base URL:** `https://aegismech-ar.onrender.com`
- **WebSocket Gateway:** `wss://aegismech-ar.onrender.com`
- **Healthcheck:** `GET https://aegismech-ar.onrender.com/health`
- **Swagger UI:** `https://aegismech-ar.onrender.com/docs`
- **Chơi trên Web (`web_play.html`):** Backend phục vụ giao diện web tối giản để ghép trận chéo giữa trình duyệt và Unity.
- **Cơ sở dữ liệu:** Supabase PostgreSQL (qua SQLAlchemy 2.0 Async + `asyncpg`), tự động fallback sang SQLite (`mech_chess.db`) nếu chạy cục bộ offline.
- **IoT Telemetry:** Adafruit IO (`turn-counter`, `ai-confidence`, `board-status`, `last-move`, `remote-command`) đọc khóa từ `adafruit_key.txt` (không commit lên Git).

---

## 2. Tính năng chính đã triển khai

### 🎮 Gameplay & Đồ họa 3D/AR
- **100% Procedural 3D Mechs (`ProceduralMechFactory.cs`, `MechPieceAnimator.cs`):** Tự dựng 6 loại quân cờ cơ khí và bàn cờ 3D trong C# bằng vật liệu URP; có hiệu ứng tấn công/ăn quân, rung giật EMP và bỏ qua animation khi chạm nhanh.
- **Luật cờ vua chuẩn FIDE (`ChessBoard3DManager.cs`):** Di chuyển hợp lệ, kiểm tra chiếu/chiếu hết, nhập thành gần/xa (`O-O`, `O-O-O`), bắt tốt qua đường (*En Passant*), phong cấp quân (`Queen`/`Rook`/`Bishop`/`Knight`), hòa cờ (*Stalemate*, thiếu quân, luật 50 nước) và xuất/nhập chuỗi **FEN** + **PGN**.
- **Hybrid AR & Webcam (`HybridARController.cs`):** Hỗ trợ bật/tắt AR Foundation (ARCore/ARKit) hoặc Webcam Fallback trong trận đấu để quét thẻ bài chiến thuật gửi về backend PyTorch MobileNetV3; tự động tắt camera khi rời trận.
- **Minigame tích hợp:**
  - **Săn Vàng / Gold Rush (`GestureRun/`):** Chế độ điều khiển bằng cử chỉ tay (Camera) kiếm vàng mua skin/bàn cờ/avatar.
  - **Rune Ward Shatter (`Combat2D/`):** Minigame 2D tương tác vật lý khi ăn quân.

### 🌐 Đấu Online & Ghép trận (Aegis Server + Lichess.org)
- **2 lựa chọn gọn trong Đấu Trường Online (`MainMenu2D.cs`):**
  1. **⚔️ Đấu Online (Ghép trận toàn cầu):** Quét đồng thời người chơi trong game trên **Aegis Server** và kỳ thủ thật trên **Lichess.org** (`LichessBridge.cs`) mà người chơi không cần nhập API key/token; kèm nút **⚡ Ghép Nhanh (Đấu Ngay)** xuất hiện sau 8 giây nếu hàng chờ chưa có người chơi thứ 2.
  2. **👥 Thách đấu bạn bè (Friend Duel):** Xem danh sách người chơi đang trực tuyến và mời đấu trực tiếp theo tên tài khoản.
- **Đồng bộ phòng đấu chuẩn xác (`OnlineMultiplayerManager.cs`, `main.py`):**
  - Xác thực JWT sau khi bắt tay WebSocket (`auth` frame), giữ kết nối bằng `ping`/`pong` mỗi 10 giây, tự động đánh thức Render Cold Start.
  - Khóa đúng màu quân Trắng/Đen (`assigned_roles`), tự xoay góc nhìn bàn cờ cho người cầm quân Đen, đồng bộ nước đi kèm quân phong cấp (`q`/`r`/`b`/`n`), đầu hàng (`resign`), thoát trận và biểu cảm (`InGameEmoteManager.cs`).

### 👤 Tài khoản, Hồ sơ & Giao diện
- **Xác thực & Chống gian lận (`UserAccountManager.cs`, `security.py`):** Đăng nhập/Đăng ký Tài khoản + Mật khẩu hoặc đăng nhập nhanh Gmail, cấp JWT HS256, vé trận đấu HMAC, tính điểm Elo xếp hạng cho chế độ Online và lưu lịch sử đấu lên Supabase.
- **Giao diện đa màn hình & Song ngữ (`MainMenu2D.cs`, `UIManager2D.cs`, `AegisLocalization.cs`):** Hỗ trợ chuyển đổi tức thì **Tiếng Việt / English**, Cửa hàng & Bộ sưu tập (Skin, Bàn cờ, Hiệu ứng, Avatar tròn), Lịch sử đấu có bộ lọc (Tất cả / Online / Đấu Máy), Phân tích ván đấu (`GameReview` + `chess_analyzer.py`), Bảng xếp hạng mùa, Hướng dẫn 20 trang (`TutorialDataModel.cs`) và Âm thanh/Nhạc nền tổng hợp (`AegisAudioManager.cs`, `AegisMusicManager.cs`).
- **Khởi tạo tự động (`MechGameBootstrapper.cs`):** Bấm Play là tự dựng toàn bộ hệ thống quản lý, tối ưu tải lười (*lazy-load*) các modal phụ và bàn cờ 3D để vào màn hình Splash nhanh.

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
│   ├── Resources/                   # Texture UI, Audio, Font, Avatar
│   ├── Scenes/
│   │   └── SampleScene.unity        # Scene chính (tự khởi tạo qua MechGameBootstrapper)
│   └── Scripts/
│       ├── MechGameBootstrapper.cs  # Runtime bootstrapper tự động gắn các manager
│       ├── AR/                      # HybridARController (ARCore/ARKit & Webcam)
│       ├── Chess3D/                 # ChessBoard3DManager, ChessPiece3D, ArenaBuilders, MapArenaManager...
│       ├── Cloud/                   # AdafruitIOCloudConnector
│       ├── Combat2D/                # CombatMinigame2D
│       ├── Editor/                  # ChessRulesAuditTest, TutorialSystemAuditTest, MobileBuildConfigurator...
│       ├── GestureRun/              # Minigame Săn Vàng điều khiển bằng cử chỉ tay
│       ├── Mobile/                  # MobileTouchInput (chạm, xoay 360°, pinch zoom)
│       ├── Multiplayer/             # UserAccountManager, OnlineMultiplayerManager, LichessBridge
│       ├── ProceduralMech/          # ProceduralMechFactory, MechPieceAnimator, HologramStandeeBillboard
│       └── UI/                      # MainMenu2D, UIManager2D, ArcaneAssetLoader, MedievalUIAssetLoader,
│                                    # AvatarCatalog, AegisAudioManager, AegisMusicManager, AegisLocalization,
│                                    # InGameEmoteManager, TutorialDataModel...
├── backend-ai-docker/
│   ├── Dockerfile
│   ├── docker-compose.yml
│   ├── requirements.txt
│   ├── start-backend.bat
│   ├── tests/                       # Bộ test mạng, CRUD & bảo mật
│   └── app/
│       ├── main.py                  # FastAPI REST + WebSocket Lobby/Chess + PyTorch MobileNetV3 + Minimax
│       ├── presence.py              # Quản lý online, hàng đợi ghép trận Elo & lời mời thách đấu
│       ├── chess_analyzer.py        # Phân tích nước đi & độ chính xác sau trận
│       ├── config.py                # Cấu hình môi trường & chuỗi kết nối DB
│       ├── database.py              # SQLAlchemy Async Engine (Supabase / SQLite)
│       ├── models.py                # Bảng players, player_stats, match_history
│       ├── crud.py                  # Truy vấn tài khoản, Elo, bảng xếp hạng, lịch sử đấu
│       ├── schemas.py               # Pydantic schemas
│       ├── security.py              # JWT HS256, PBKDF2 password hash, HMAC match ticket, rate limiter
│       └── web_play.html            # Giao diện chơi thử trực tiếp trên trình duyệt
├── Dockerfile                       # Dockerfile root cho Render.com
├── render.yaml                      # Cấu hình deploy Render
└── README.md
```

---

## 5. Giao thức API & WebSocket

### REST API chính (`backend-ai-docker/app/main.py`)
- `GET /health` — Kiểm tra trạng thái server & uptime.
- `POST /api/auth/login`, `POST /api/auth/register` — Đăng nhập / đăng ký tài khoản và cấp JWT Token.
- `GET /api/player/profile`, `GET /api/player/stats`, `GET /api/player/history` — Lấy hồ sơ, Elo và lịch sử ván đấu.
- `POST /api/match/start`, `POST /api/match/record` — Tạo vé HMAC cho ván đấu và ghi nhận kết quả, Elo, vàng, phân tích ván.
- `GET /api/leaderboard`, `GET /api/players/online`, `GET /api/players/search` — Bảng xếp hạng và tìm kiếm người chơi.
- `POST /api/ai-move`, `POST /api/recognize-card` — Nước đi AI Minimax và nhận diện thẻ bài PyTorch MobileNetV3.

### WebSocket thời gian thực
- **Lobby (`/ws/lobby/{username}`):**
  - Client gửi: `auth`, `find_match`, `cancel_match`, `invite_friend`, `respond_invite`, `ping`.
  - Server phản hồi: `online_players`, `searching`, `match_found`, `friend_invite`, `duel_start`, `invite_declined`, `session_superseded`, `pong`.
- **Phòng đấu (`/ws/chess/{room_id}?role=white|black`):**
  - Client gửi: `move` (`from`, `to`, `promotion`, `notation`), `resign`, `emote`, `reset`, `ping`.
  - Server phản hồi: `role_assigned`, `opponent_joined`, `opponent_move`, `opponent_resigned`, `opponent_emote`, `opponent_disconnected`, `game_reset`, `pong`.

---

## 6. Hướng dẫn cài đặt & chạy

> **Lưu ý Git LFS:** Dự án dùng Git LFS (`.gitattributes`) cho asset ảnh/âm thanh. Sau khi clone, chạy `git lfs pull` để tải đầy đủ tài nguyên.

### Chạy trên Unity Editor
1. Mở thư mục dự án bằng **Unity 6000.3.20f1 LTS**.
2. Mở `Assets/Scenes/SampleScene.unity` và nhấn **Play (▶)**.
3. Mặc định client kết nối tới `wss://aegismech-ar.onrender.com`. Nếu muốn bật ghép Lichess tự động ở local, đặt Personal Token (`board:play`) vào file `.env.local` ở thư mục gốc (file này không được commit lên Git).
4. Nếu dùng Adafruit IO, đặt Active Key vào `adafruit_key.txt` ở thư mục gốc.

### Chạy Backend cục bộ (tùy chọn phát triển)
```bash
cd backend-ai-docker
pip install -r requirements.txt
uvicorn app.main:app --host 0.0.0.0 --port 8000 --reload
```
Hoặc chạy `start-backend.bat` / `docker-compose up --build`.

### Build Android APK
Trong Unity Editor: menu **`MechChess` -> `Configure Android Build`** rồi **`MechChess` -> `Build Android APK (1-Click)`**.

---

## 7. Kiểm thử (Tests)

- **Unity Editor:**
  - `Assets/Scripts/Editor/ChessRulesAuditTest.cs` — Kiểm thử luật cờ FIDE (tốt, nhập thành, en passant, phong cấp, chiếu/chiếu bí, stalemate, watchdog).
  - `Assets/Scripts/Editor/TutorialSystemAuditTest.cs` — Kiểm thử dữ liệu 20 trang hướng dẫn và bản địa hóa.
- **Backend (`backend-ai-docker/tests/`):**
  - `test_database_crud.py`, `test_security_hardening.py`, `test_live_network_and_ws.py`, `test_chess_analyzer.py`.
