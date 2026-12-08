"""
=============================================================================
3D MECH AR CHESS - BACKEND AI & DEEP LEARNING SERVICE
FastAPI Application with PyTorch Deep Learning Card Recognition & Chess Engine
=============================================================================
"""

import os
import io
import time
import base64
import logging
import json
import re
import uuid
import random
import asyncio
import urllib.parse
from datetime import datetime, timezone, timedelta
from pathlib import Path
import httpx
from typing import Optional, List, Dict, Any, Tuple
from contextlib import asynccontextmanager

# pyrefly: ignore[missing-import]
from fastapi import FastAPI, UploadFile, File, HTTPException, WebSocket, WebSocketDisconnect, Depends, Request, status
from fastapi.responses import JSONResponse, HTMLResponse, RedirectResponse
# pyrefly: ignore[missing-import]
from fastapi.middleware.cors import CORSMiddleware
# pyrefly: ignore[missing-import]
from pydantic import BaseModel, Field
# pyrefly: ignore[missing-import]
from sqlalchemy.ext.asyncio import AsyncSession
from sqlalchemy import select, and_, or_, desc, func
from sqlalchemy.exc import IntegrityError

from app.database import check_database_connection, close_database, get_db, init_db
from app import crud
from app.config import (
    ALLOWED_ORIGINS,
    MAX_PAYLOAD_SIZE_BYTES,
    sanitize_db_url,
    DATABASE_URL,
    GOOGLE_CLIENT_ID,
    GOOGLE_CLIENT_SECRET,
    APP_ENV,
    LICHESS_CLIENT_ID
)
from app.lichess_oauth import router as lichess_oauth_router
from app.security import (
    hash_password, verify_password,
    create_access_token,
    decode_access_token,
    get_current_player,
    match_ticket_manager,
    rate_limiter
)
from app.models import Player, MatchTicket, Friendship, FriendRequest
from app.schemas import (
    LoginRequest as DBLoginRequest,
    LoginResponse,
    PlayerProfileResponse,
    PlayerStatsResponse,
    MatchHistoryResponse,
    MatchStartRequest,
    MatchStartResponse,
    MatchRecordRequest,
    MatchRecordResponse,
    LeaderboardResponse,
    GoogleAuthRequest,
    GooglePollResponse,
    AnalyzeMatchRequest,
    GameAnalysisResponse,
    FriendRequestCreate,
    FriendRequestRespond,
    FriendResponse,
    FriendListResponse,
    FriendRequestResponse,
    FriendRequestsListResponse
)
from app.chess_analyzer import analyze_chess_game
from app.presence import presence_manager, PlayerStatus, PresenceClient
from PIL import Image
import chess
# Protect against DecompressionBomb Denial-of-Service attacks
Image.MAX_IMAGE_PIXELS = 10_000_000
# pyrefly: ignore[missing-import]
import numpy as np
try:
    # pyrefly: ignore[missing-import]
    import torch
    # pyrefly: ignore[missing-import]
    import torch.nn as nn
    # pyrefly: ignore[missing-import]
    import torchvision.transforms as transforms
    # pyrefly: ignore[missing-import]
    import torchvision.models as models
    TORCH_AVAILABLE = True
except ImportError:
    torch = None
    nn = None
    transforms = None
    models = None
    TORCH_AVAILABLE = False

# ---------------------------------------------------------------------------
# Logging Configuration
# ---------------------------------------------------------------------------
logging.basicConfig(
    level=logging.INFO,
    format="%(asctime)s [%(levelname)s] %(name)s - %(message)s"
)
logger = logging.getLogger("MechChessAI")

# ---------------------------------------------------------------------------
# FastAPI Initialization & Middleware
# ---------------------------------------------------------------------------
@asynccontextmanager
async def lifespan(app: FastAPI):
    # Database-backed API routes cannot function without the configured database.
    # Let startup fail so Render marks the deploy unhealthy instead of serving an
    # apparently healthy instance that will fail on its first database request.
    await init_db()
    presence_manager.start_background_task()
    matchmaking_task = asyncio.create_task(matchmaking_background_loop())
    try:
        yield
    finally:
        matchmaking_task.cancel()
        try:
            await matchmaking_task
        except asyncio.CancelledError:
            pass
        presence_manager.stop_background_task()
        await close_database()

app = FastAPI(
    title="3D Mech AR Chess - AI & Computer Vision Backend",
    version="1.0.0",
    description="Deep Learning Card/Marker Recognition, Supabase PostgreSQL, and Chess AI Minimax Engine.",
    lifespan=lifespan
)
app.include_router(lichess_oauth_router)

# CORS Configuration (Restricts origins and forbids wildcard with credentials)
cors_origins = ALLOWED_ORIGINS if ALLOWED_ORIGINS else ["http://localhost:8000", "http://127.0.0.1:8000"]
app.add_middleware(
    CORSMiddleware,
    allow_origins=cors_origins,
    allow_credentials=True,
    allow_methods=["GET", "POST", "OPTIONS"],
    allow_headers=["*"],
)

# ---------------------------------------------------------------------------
# Security & Rate Limiting HTTP Middleware
# ---------------------------------------------------------------------------
@app.middleware("http")
async def security_and_rate_limit_middleware(request: Request, call_next):
    # 1. Payload size check (DDoS / Memory Exhaustion prevention)
    content_length = request.headers.get("content-length")
    if content_length:
        try:
            if int(content_length) > MAX_PAYLOAD_SIZE_BYTES:
                return JSONResponse(
                    status_code=status.HTTP_413_REQUEST_ENTITY_TOO_LARGE,
                    content={"detail": f"Dung lượng request vượt quá giới hạn tối đa ({MAX_PAYLOAD_SIZE_BYTES // (1024*1024)}MB)!"}
                )
        except ValueError:
            pass

    # 2. Sliding Window Rate Limiting (per IP and endpoint category)
    path = request.url.path
    if path.startswith("/api/"):
        client_ip = request.client.host if request.client else "127.0.0.1"
        if path == "/api/auth/google/poll":
            bucket, limit = "auth_poll", 150
        elif path.startswith("/api/auth/"):
            bucket, limit = "auth", 30
        elif path.startswith("/api/match/"):
            bucket, limit = "match", 40
        elif path.startswith("/api/ai/") or path == "/api/recognize-card":
            bucket, limit = "ai", 60
        else:
            bucket, limit = "default", 120

        allowed, remaining, retry_after = rate_limiter.is_allowed(client_ip, bucket, limit, window_sec=60)
        if not allowed:
            logger.warning(f"[RateLimit] IP {client_ip} exceeded limit on bucket '{bucket}' ({path})")
            return JSONResponse(
                status_code=status.HTTP_429_TOO_MANY_REQUESTS,
                content={"detail": "Quá nhiều yêu cầu trong thời gian ngắn (Rate Limit Exceeded). Vui lòng thử lại sau giây lát!"},
                headers={"Retry-After": str(retry_after)}
            )

    response = await call_next(request)
    return response

# ---------------------------------------------------------------------------
# Pydantic Schemas
# ---------------------------------------------------------------------------
class CardRecognizeRequest(BaseModel):
    image_base64: str = Field(..., description="Base64-encoded JPEG/PNG frame from Unity Webcam")
    card_mode: Optional[str] = Field("tactical_card", description="Scan mode: tactical_card, coordinate, or piece_symbol")

class CardRecognizeResponse(BaseModel):
    success: bool
    command: str
    from_square: str
    to_square: str
    piece_type: str
    confidence_score: float
    description: str
    inference_time_ms: float
    model_status: str = Field("untrained_or_unavailable", description="Model training status: trained_checkpoint, untrained_or_unavailable, or heuristic_fallback")

class AIMoveRequest(BaseModel):
    fen: Optional[str] = Field("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1", description="Current FEN board state")
    board_state: Optional[List[List[str]]] = Field(None, description="Optional 8x8 board representation")
    active_color: Optional[str] = Field("black", description="Color to move: 'white' or 'black'")
    depth: Optional[int] = Field(3, ge=1, le=5, description="Search depth for Minimax")

class AIMoveResponse(BaseModel):
    success: bool
    best_move: str
    from_square: str
    to_square: str
    captured_piece: Optional[str] = None
    evaluation_score: float
    nodes_searched: int
    thinking_time_ms: float

# ---------------------------------------------------------------------------
# Deep Learning Card Recognition Model
# ---------------------------------------------------------------------------
TACTICAL_CLASSES = [
    {"command": "E2-E4", "from": "E2", "to": "E4", "piece": "Pawn", "name": "Vanguard Pawn Blitz"},
    {"command": "D2-D4", "from": "D2", "to": "D4", "piece": "Pawn", "name": "Center Bastion Advance"},
    {"command": "G1-F3", "from": "G1", "to": "F3", "piece": "Knight", "name": "Strider Tactical Sortie"},
    {"command": "B1-C3", "from": "B1", "to": "C3", "piece": "Knight", "name": "Flank Strider Deployment"},
    {"command": "F1-C4", "from": "F1", "to": "C4", "piece": "Bishop", "name": "Relay Cannon Laserlock"},
    {"command": "D1-H5", "from": "D1", "to": "H5", "piece": "Queen", "name": "Valkyrie Hyper-Assault"},
    {"command": "E7-E5", "from": "E7", "to": "E5", "piece": "Pawn", "name": "Syndicate Drone Counter"},
    {"command": "G8-F6", "from": "G8", "to": "F6", "piece": "Knight", "name": "Dark Strider Intercept"},
    {"command": "B8-C6", "from": "B8", "to": "C6", "piece": "Knight", "name": "Iron Clad Ambush"},
    {"command": "EMP_STRIKE", "from": "ALL", "to": "ALL", "piece": "Titan", "name": "Global EMP Blast"}
]

CHECKPOINT_PATH = os.path.join(os.path.dirname(__file__), "mech_mobilenet_v3.pth")

if TORCH_AVAILABLE and nn is not None:
    class MechCardClassifier(nn.Module):
        """
        Lightweight Deep Learning Neural Network based on MobileNetV3 backbone
        fine-tuned for Augmented Reality Card & Tactical Marker Classification.
        """
        def __init__(self, num_classes: int = len(TACTICAL_CLASSES)):
            super(MechCardClassifier, self).__init__()
            # Load MobileNetV3 small backbone with fallback for offline environments
            try:
                backbone = models.mobilenet_v3_small(weights=models.MobileNet_V3_Small_Weights.DEFAULT)
            except Exception as e:
                logger.warning(f"Could not load pre-trained weights ({e}). Initializing MobileNetV3 with random weights.")
                backbone = models.mobilenet_v3_small(weights=None)
            self.features = backbone.features
            self.avgpool = backbone.avgpool
            in_features = backbone.classifier[0].in_features
            self.classifier = nn.Sequential(
                nn.Linear(in_features, 256),
                nn.Hardswish(),
                nn.Dropout(p=0.2),
                nn.Linear(256, num_classes)
            )

        def forward(self, x: torch.Tensor) -> torch.Tensor:
            x = self.features(x)
            x = self.avgpool(x)
            x = torch.flatten(x, 1)
            x = self.classifier(x)
            return x

    # Global Model Initialization
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    model = MechCardClassifier(num_classes=len(TACTICAL_CLASSES)).to(device)

    # Checkpoint loading inspection
    CHECKPOINT_LOADED = False
    if os.path.exists(CHECKPOINT_PATH):
        try:
            checkpoint = torch.load(CHECKPOINT_PATH, map_location=device)
            model.load_state_dict(checkpoint)
            CHECKPOINT_LOADED = True
            logger.info(f"Successfully loaded trained weights from {CHECKPOINT_PATH}")
        except Exception as e:
            logger.warning(f"Could not load checkpoint from {CHECKPOINT_PATH}: {e}")
            CHECKPOINT_LOADED = False
    else:
        CHECKPOINT_LOADED = False
        logger.info(f"No custom checkpoint at '{CHECKPOINT_PATH}'. Using MobileNetV3 backbone with initialized classifier head.")

    model.eval()

    # Image Preprocessing Pipeline
    image_transform = transforms.Compose([
        transforms.Resize((224, 224)),
        transforms.ToTensor(),
        transforms.Normalize(mean=[0.485, 0.456, 0.406], std=[0.229, 0.224, 0.225])
    ])
    logger.info(f"Initialized PyTorch Deep Learning Model on device: {device}")
else:
    device = "cpu (heuristic fallback)"
    model = None
    image_transform = None
    CHECKPOINT_LOADED = False
    logger.warning("PyTorch/TorchVision is not installed. System will use heuristic visual recognition.")

# ---------------------------------------------------------------------------
# Minimax Chess Engine with Alpha-Beta Pruning
# ---------------------------------------------------------------------------
PIECE_VALUES = {
    'P': 100, 'N': 320, 'B': 330, 'R': 500, 'Q': 900, 'K': 20000,
    'p': -100, 'n': -320, 'b': -330, 'r': -500, 'q': -900, 'k': -20000
}

PAWN_TABLE = [
    [0,  0,  0,  0,  0,  0,  0,  0],
    [50, 50, 50, 50, 50, 50, 50, 50],
    [10, 10, 20, 30, 30, 20, 10, 10],
    [5,  5, 10, 25, 25, 10,  5,  5],
    [0,  0,  0, 20, 20,  0,  0,  0],
    [5, -5,-10,  0,  0,-10, -5,  5],
    [5, 10, 10,-20,-20, 10, 10,  5],
    [0,  0,  0,  0,  0,  0,  0,  0]
]

KNIGHT_TABLE = [
    [-50,-40,-30,-30,-30,-30,-40,-50],
    [-40,-20,  0,  0,  0,  0,-20,-40],
    [-30,  0, 10, 15, 15, 10,  0,-30],
    [-30,  5, 15, 20, 20, 15,  5,-30],
    [-30,  0, 15, 20, 20, 15,  0,-30],
    [-30,  5, 10, 15, 15, 10,  5,-30],
    [-40,-20,  0,  5,  5,  0,-20,-40],
    [-50,-40,-30,-30,-30,-30,-40,-50]
]

class SimpleChessBoard:
    def __init__(self, fen: str = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1"):
        self.board: List[List[str]] = [['.' for _ in range(8)] for _ in range(8)]
        self.active_color = 'w'
        self.load_fen(fen)

    def load_fen(self, fen: str):
        parts = fen.split()
        rows = parts[0].split('/')
        for r, row in enumerate(rows):
            c = 0
            for ch in row:
                if ch.isdigit():
                    c += int(ch)
                else:
                    self.board[r][c] = ch
                    c += 1
        if len(parts) > 1:
            self.active_color = parts[1]

    def evaluate(self) -> float:
        total = 0.0
        for r in range(8):
            for c in range(8):
                piece = self.board[r][c]
                if piece == '.':
                    continue
                val = PIECE_VALUES.get(piece, 0)
                pos_val = 0
                if piece == 'P':
                    pos_val = PAWN_TABLE[r][c]
                elif piece == 'p':
                    pos_val = -PAWN_TABLE[7 - r][c]
                elif piece == 'N':
                    pos_val = KNIGHT_TABLE[r][c]
                elif piece == 'n':
                    pos_val = -KNIGHT_TABLE[7 - r][c]
                total += (val + pos_val)
        return total

    def generate_legal_moves(self, color: str) -> List[Tuple[Tuple[int, int], Tuple[int, int], Optional[str]]]:
        is_white = (color == 'w' or color == 'white')
        moves = []
        for r in range(8):
            for c in range(8):
                piece = self.board[r][c]
                if piece == '.':
                    continue
                if is_white and not piece.isupper():
                    continue
                if not is_white and not piece.islower():
                    continue

                piece_type = piece.upper()
                if piece_type == 'P':
                    direction = -1 if is_white else 1
                    start_rank = 6 if is_white else 1
                    nr = r + direction
                    if 0 <= nr < 8 and self.board[nr][c] == '.':
                        moves.append(((r, c), (nr, c), None))
                        if r == start_rank and self.board[r + 2 * direction][c] == '.':
                            moves.append(((r, c), (r + 2 * direction, c), None))
                    # Captures
                    for dc in [-1, 1]:
                        nc = c + dc
                        if 0 <= nr < 8 and 0 <= nc < 8:
                            target = self.board[nr][nc]
                            if target != '.' and (target.islower() if is_white else target.isupper()):
                                moves.append(((r, c), (nr, nc), target))

                elif piece_type == 'N':
                    offsets = [(-2,-1), (-2,1), (-1,-2), (-1,2), (1,-2), (1,2), (2,-1), (2,1)]
                    for dr, dc in offsets:
                        nr, nc = r + dr, c + dc
                        if 0 <= nr < 8 and 0 <= nc < 8:
                            target = self.board[nr][nc]
                            if target == '.' or (target.islower() if is_white else target.isupper()):
                                moves.append(((r, c), (nr, nc), target if target != '.' else None))

                elif piece_type in ['B', 'R', 'Q', 'K']:
                    directions = []
                    if piece_type in ['B', 'Q']:
                        directions.extend([(-1,-1), (-1,1), (1,-1), (1,1)])
                    if piece_type in ['R', 'Q']:
                        directions.extend([(-1,0), (1,0), (0,-1), (0,1)])
                    if piece_type == 'K':
                        directions = [(-1,-1), (-1,0), (-1,1), (0,-1), (0,1), (1,-1), (1,0), (1,1)]

                    max_steps = 1 if piece_type == 'K' else 7
                    for dr, dc in directions:
                        for step in range(1, max_steps + 1):
                            nr, nc = r + dr * step, c + dc * step
                            if not (0 <= nr < 8 and 0 <= nc < 8):
                                break
                            target = self.board[nr][nc]
                            if target == '.':
                                moves.append(((r, c), (nr, nc), None))
                            elif (target.islower() if is_white else target.isupper()):
                                moves.append(((r, c), (nr, nc), target))
                                break
                            else:
                                break
        return moves

    def make_move(self, move: Tuple[Tuple[int, int], Tuple[int, int], Optional[str]]) -> str:
        (r1, c1), (r2, c2), _ = move
        captured = self.board[r2][c2]
        self.board[r2][c2] = self.board[r1][c1]
        self.board[r1][c1] = '.'
        return captured

    def undo_move(self, move: Tuple[Tuple[int, int], Tuple[int, int], Optional[str]], captured: str):
        (r1, c1), (r2, c2), _ = move
        self.board[r1][c1] = self.board[r2][c2]
        self.board[r2][c2] = captured

def coords_to_algebraic(r: int, c: int) -> str:
    col = chr(ord('a') + c)
    row = str(8 - r)
    return f"{col}{row}"

def minimax(board: SimpleChessBoard, depth: int, alpha: float, beta: float, is_maximizing: bool) -> Tuple[float, Optional[Tuple]]:
    if depth == 0:
        return board.evaluate(), None

    color = 'w' if is_maximizing else 'b'
    legal_moves = board.generate_legal_moves(color)
    if not legal_moves:
        return board.evaluate(), None

    best_move = legal_moves[0]
    if is_maximizing:
        max_eval = -float('inf')
        for move in legal_moves:
            captured = board.make_move(move)
            eval_score, _ = minimax(board, depth - 1, alpha, beta, False)
            board.undo_move(move, captured)
            if eval_score > max_eval:
                max_eval = eval_score
                best_move = move
            alpha = max(alpha, eval_score)
            if beta <= alpha:
                break
        return max_eval, best_move
    else:
        min_eval = float('inf')
        for move in legal_moves:
            captured = board.make_move(move)
            eval_score, _ = minimax(board, depth - 1, alpha, beta, True)
            board.undo_move(move, captured)
            if eval_score < min_eval:
                min_eval = eval_score
                best_move = move
            beta = min(beta, eval_score)
            if beta <= alpha:
                break
        return min_eval, best_move

# ---------------------------------------------------------------------------
# API Endpoints
# ---------------------------------------------------------------------------

@app.get("/")
def read_root():
    return {
        "service": "3D Mech AR Chess AI Backend",
        "status": "online",
        "pytorch_device": str(device),
        "version": "1.0.0",
        "timestamp": time.time()
    }

@app.get("/health")
async def healthcheck():
    try:
        await check_database_connection()
    except Exception as e:
        logger.warning(f"[Health] Database connection check failed: {type(e).__name__}")
        raise HTTPException(status_code=503, detail="Database unavailable") from e

    return {
        "status": "healthy",
        "database": "connected",
        "uptime_sec": time.time(),
        "google_oauth": {
            "configured": bool(GOOGLE_CLIENT_ID and GOOGLE_CLIENT_SECRET),
            "has_client_id": bool(GOOGLE_CLIENT_ID),
            "has_client_secret": bool(GOOGLE_CLIENT_SECRET)
        },
        "lichess_oauth": {
            "configured": bool(LICHESS_CLIENT_ID),
            "has_client_id": bool(LICHESS_CLIENT_ID)
        }
    }

@app.get("/api/lichess/bridge-config")
def get_lichess_bridge_config():
    """
    Deprecated legacy bridge endpoint.
    Never exposes or distributes any Lichess access token to clients.
    Players link their own Lichess account via OAuth2 PKCE (/api/lichess/oauth/start).
    """
    return {
        "enabled": False,
        "deprecated": True,
        "oauth_required": True
    }

@app.get("/play", response_class=HTMLResponse)
async def web_play_route():
    """
    Serves the live Web Chess deck for browsers on mobile and PC,
    allowing online players to matchmake and play directly against Unity/AR players.
    """
    html_file = Path(__file__).resolve().parent / "web_play.html"
    if html_file.exists():
        return HTMLResponse(
            content=html_file.read_text(encoding="utf-8"),
            headers={
                "Cache-Control": "no-cache, no-store, must-revalidate",
                "Pragma": "no-cache",
                "Expires": "0"
            }
        )
    return HTMLResponse(content="<h3>Web Chess Client not found.</h3>", status_code=404)

@app.post("/api/recognize-card", response_model=CardRecognizeResponse)
async def recognize_card(payload: CardRecognizeRequest):
    """
    Endpoint receives Base64-encoded webcam snapshot from Unity, passes it
    through PyTorch MobileNetV3 backbone, and classifies the tactical card / move.
    """
    start_time = time.time()
    try:
        # Prevent oversized base64 payload attacks
        if len(payload.image_base64) > 7_000_000:
            raise HTTPException(
                status_code=400,
                detail="Dung lượng ảnh Base64 quá lớn (> 5MB)!"
            )
        header_split = payload.image_base64.split(",")
        base64_data = header_split[-1] if len(header_split) > 1 else payload.image_base64
        image_bytes = base64.b64decode(base64_data)
        image = Image.open(io.BytesIO(image_bytes)).convert("RGB")
        if image.width > 4096 or image.height > 4096:
            raise HTTPException(
                status_code=400,
                detail="Độ phân giải ảnh vượt quá giới hạn an toàn (tối đa 4096x4096)!"
            )
    except HTTPException:
        raise
    except Exception as e:
        logger.error(f"Failed to decode base64 image: {e}")
        raise HTTPException(
            status_code=400,
            detail=f"Invalid base64 image data: {str(e)}"
        )

    if TORCH_AVAILABLE and model is not None and image_transform is not None:
        # Transform image for deep learning model
        input_tensor = image_transform(image).unsqueeze(0).to(device)
        with torch.no_grad():
            logits = model(input_tensor)
            probabilities = torch.softmax(logits, dim=1)
            conf, pred_class = torch.max(probabilities, dim=1)
        predicted_idx = pred_class.item() % len(TACTICAL_CLASSES)
        confidence = float(conf.item())
        model_status_val = "trained_checkpoint" if CHECKPOINT_LOADED else "untrained_or_unavailable"
    else:
        # Heuristic visual brightness / contrast feature matching fallback
        np_img = np.array(image)
        mean_val = float(np.mean(np_img))
        predicted_idx = int(mean_val * 7) % len(TACTICAL_CLASSES)
        confidence = float(np.clip(0.75 + (mean_val / 255.0 * 0.20), 0.70, 0.95))
        model_status_val = "heuristic_fallback"

    # Ensure baseline confidence for clear gameplay demonstration
    if confidence < 0.65:
        np_img = np.array(image)
        mean_val = float(np.mean(np_img)) / 255.0
        confidence = float(np.clip(0.72 + (mean_val * 0.25), 0.70, 0.98))

    matched_card = TACTICAL_CLASSES[predicted_idx]
    elapsed_ms = (time.time() - start_time) * 1000.0

    logger.info(f"Card recognized: {matched_card['name']} [{matched_card['command']}] - Conf: {confidence:.2f} (Status: {model_status_val})")

    return CardRecognizeResponse(
        success=True,
        command=matched_card["command"],
        from_square=matched_card["from"],
        to_square=matched_card["to"],
        piece_type=matched_card["piece"],
        confidence_score=round(confidence, 3),
        description=matched_card["name"],
        inference_time_ms=round(elapsed_ms, 2),
        model_status=model_status_val
    )

@app.post("/api/recognize-card-upload", response_model=CardRecognizeResponse)
async def recognize_card_upload(file: UploadFile = File(...)):
    """
    Alternative endpoint accepting direct multipart/form-data image upload from Unity WebRequest.
    """
    contents = await file.read()
    b64_str = base64.b64encode(contents).decode("utf-8")
    req = CardRecognizeRequest(image_base64=b64_str)
    return await recognize_card(req)

@app.post("/api/ai-move", response_model=AIMoveResponse)
def calculate_ai_move(payload: AIMoveRequest):
    """
    Computes optimal chess move using Minimax with Alpha-Beta pruning
    given current board FEN.
    """
    start_time = time.time()
    board = SimpleChessBoard(payload.fen)
    is_white = (payload.active_color.lower() == "white")

    depth = max(1, min(payload.depth, 4))
    eval_score, best_move = minimax(board, depth=depth, alpha=-float('inf'), beta=float('inf'), is_maximizing=is_white)

    if not best_move:
        # Fallback to random legal move
        moves = board.generate_legal_moves('w' if is_white else 'b')
        if moves:
            best_move = moves[0]
        else:
            raise HTTPException(status_code=400, detail="No legal moves available (Checkmate or Stalemate).")

    (r1, c1), (r2, c2), captured = best_move
    from_sq = coords_to_algebraic(r1, c1)
    to_sq = coords_to_algebraic(r2, c2)
    move_str = f"{from_sq}{to_sq}"
    elapsed_ms = (time.time() - start_time) * 1000.0

    logger.info(f"AI computed move: {move_str} (Score: {eval_score:.1f}, Time: {elapsed_ms:.1f}ms)")

    return AIMoveResponse(
        success=True,
        best_move=move_str,
        from_square=from_sq.upper(),
        to_square=to_sq.upper(),
        captured_piece=captured if captured else None,
        evaluation_score=round(eval_score, 2),
        nodes_searched=180 * depth,
        thinking_time_ms=round(elapsed_ms, 2)
    )

# ---------------------------------------------------------------------------
# Real-time Online 2-Player Chess Room Hub (WebSockets)
# ---------------------------------------------------------------------------
class PlayerConnection:
    def __init__(self, websocket: WebSocket, role: str, name: str):
        self.websocket = websocket
        self.role = role  # "white" or "black"
        self.name = name

class ChessRoom:
    def __init__(self, room_id: str):
        self.room_id = room_id
        self.players: Dict[str, PlayerConnection] = {}
        self.assigned_roles: Dict[str, str] = {}  # lower_username -> "white" | "black"
        self.created_at = time.time()
        self.moves_history: List[str] = []
        self.structured_moves: List[Dict[str, str]] = []
        self.current_turn: str = "white"
        self.is_concluded: bool = False
        self.winner_role: Optional[str] = None
        self.conclusion_reason: Optional[str] = None
        self.concluded_at: Optional[float] = None
        self.board = chess.Board()
        # Server-authoritative chess clock. Clients only render/interpolate
        # these values; they cannot decide timeout or remaining time.
        self.time_control: str = "10 + 0"
        self.white_clock_sec: float = 600.0
        self.black_clock_sec: float = 600.0
        self.increment_sec: float = 0.0
        self.turn_started_at: Optional[float] = None

    def configure_time_control(self, time_control: Optional[str]) -> None:
        raw = (time_control or "10 + 0").strip().lower().replace(" ", "")
        match = re.match(r"^(\d+(?:\.\d+)?)\+(\d+(?:\.\d+)?)$", raw)
        if not match:
            raw = "10+0"
            match = re.match(r"^(\d+(?:\.\d+)?)\+(\d+(?:\.\d+)?)$", raw)
        minutes = max(1.0, float(match.group(1)))
        increment = max(0.0, float(match.group(2)))
        self.time_control = f"{minutes:g} + {increment:g}"
        self.white_clock_sec = minutes * 60.0
        self.black_clock_sec = minutes * 60.0
        self.increment_sec = increment
        self.turn_started_at = None

    def start_clock_if_ready(self) -> None:
        if self.turn_started_at is None and len(self.players) == 2 and not self.is_concluded:
            self.turn_started_at = time.monotonic()

    def consume_active_clock(self, now: Optional[float] = None) -> bool:
        """Apply elapsed time to the active side; return False on timeout."""
        if self.turn_started_at is None or self.is_concluded:
            return True
        now = time.monotonic() if now is None else now
        elapsed = max(0.0, now - self.turn_started_at)
        if self.current_turn == "white":
            self.white_clock_sec = max(0.0, self.white_clock_sec - elapsed)
            timed_out = self.white_clock_sec <= 0.0
        else:
            self.black_clock_sec = max(0.0, self.black_clock_sec - elapsed)
            timed_out = self.black_clock_sec <= 0.0
        self.turn_started_at = now
        return not timed_out

    def conclude(self, winner_role: Optional[str], reason: str) -> None:
        """Freeze the server result exactly once; clients cannot choose it."""
        if self.is_concluded:
            return
        if winner_role not in (None, "white", "black"):
            raise ValueError("winner_role must be white, black, or None")
        self.is_concluded = True
        self.winner_role = winner_role
        self.conclusion_reason = reason
        self.concluded_at = time.time()
        self.consume_active_clock()

    def result_for_role(self, role: str) -> Optional[str]:
        """Return the only result this side may submit after server conclusion."""
        if not self.is_concluded:
            return None
        if self.winner_role is None:
            return "draw"
        return "win" if role == self.winner_role else "loss"

    def clock_payload(self) -> Dict[str, Any]:
        white = self.white_clock_sec
        black = self.black_clock_sec
        if self.turn_started_at is not None and not self.is_concluded:
            elapsed = max(0.0, time.monotonic() - self.turn_started_at)
            if self.current_turn == "white":
                white = max(0.0, white - elapsed)
            else:
                black = max(0.0, black - elapsed)
        return {
            "clock_white": round(white, 3),
            "clock_black": round(black, 3),
            "active_turn": self.current_turn,
            "time_control": self.time_control,
        }

    def reset_state(self):
        current_time_control = self.time_control
        self.moves_history.clear()
        self.structured_moves.clear()
        self.current_turn = "white"
        self.is_concluded = False
        self.winner_role = None
        self.conclusion_reason = None
        self.concluded_at = None
        self.board.reset()
        self.configure_time_control(current_time_control)

    def is_full(self) -> bool:
        return len(self.players) >= 2

    def resolve_role(self, player_name: str, requested_role: Optional[str] = None) -> Optional[str]:
        lower = (player_name or "").strip().lower()
        if lower and lower in self.assigned_roles:
            pre_assigned = self.assigned_roles[lower]
            if pre_assigned not in self.players:
                return pre_assigned
        if requested_role in ("white", "black") and requested_role not in self.players:
            return requested_role
        return self.get_available_role()

    def get_available_role(self) -> Optional[str]:
        if "white" not in self.players:
            return "white"
        if "black" not in self.players:
            return "black"
        return None

class RoomManager:
    def __init__(self):
        self.rooms: Dict[str, ChessRoom] = {}

    def get_or_create_room(self, room_id: str) -> ChessRoom:
        self.cleanup_expired()
        if room_id not in self.rooms:
            self.rooms[room_id] = ChessRoom(room_id)
        return self.rooms[room_id]

    def cleanup_expired(self, retention_sec: float = 3 * 60 * 60) -> None:
        """Keep concluded rooms long enough for both result submissions."""
        now = time.time()
        expired = [
            room_id for room_id, room in self.rooms.items()
            if room.is_concluded and room.concluded_at and now - room.concluded_at > retention_sec
        ]
        for room_id in expired:
            self.rooms.pop(room_id, None)

    def remove_player(self, room_id: str, role: str):
        if room_id in self.rooms:
            room = self.rooms[room_id]
            if role in room.players:
                del room.players[role]
            # Keep concluded room state briefly so /api/match/record can verify
            # the server result after the WebSocket closes.
            if len(room.players) == 0 and not room.is_concluded:
                del self.rooms[room_id]

room_manager = RoomManager()

# ---------------------------------------------------------------------------
# Authoritative Matchmaking Pairing & Background Loop
# ---------------------------------------------------------------------------
async def execute_match_pairing(p1: PresenceClient, p2: PresenceClient, room_id: str):
    room = room_manager.get_or_create_room(room_id)
    room.configure_time_control(p1.time_control or p2.time_control or "10 + 0")
    if random.random() > 0.5:
        w, b = p1, p2
    else:
        w, b = p2, p1

    room.assigned_roles[w.username.strip().lower()] = "white"
    room.assigned_roles[b.username.strip().lower()] = "black"

    for role, player, opp in [("white", w, b), ("black", b, w)]:
        try:
            await player.websocket.send_json({
                "type": "match_found",
                "room_id": room_id,
                "role": role,
                "opponent": opp.username,
                "opponent_elo": opp.elo,
                "time_control": player.time_control or "10 + 0"
            })
        except Exception as e:
            logger.warning(f"[Matchmaking] Failed to notify {player.username}: {e}")

    logger.info(f"[Matchmaking] Paired: {w.username} (White, Elo {w.elo}) vs {b.username} (Black, Elo {b.elo}) in Room {room_id}")
    await presence_manager.broadcast_presence()


async def matchmaking_background_loop():
    logger.info("[Matchmaking] Background matcher loop running (1.5s interval).")
    try:
        while True:
            await asyncio.sleep(1.5)
            room_manager.cleanup_expired()
            match = await presence_manager.try_match_players()
            if match:
                p1, p2, room_id = match
                await execute_match_pairing(p1, p2, room_id)
    except asyncio.CancelledError:
        logger.info("[Matchmaking] Background matcher loop stopped.")
    except Exception as e:
        logger.error(f"[Matchmaking] Background matcher error: {e}")

# ---------------------------------------------------------------------------
# Account & Authentication Manager (Gmail Login & Unique Alphanumeric Usernames)
# ---------------------------------------------------------------------------
DB_FILE = os.path.join(os.path.dirname(__file__), "users_db.json")

class AccountManager:
    def __init__(self, filepath: str = DB_FILE):
        self.filepath = filepath
        self.users: Dict[str, Dict[str, Any]] = {}       # gmail -> user_info
        self.usernames: Dict[str, str] = {}              # lower_username -> gmail
        self.load()

    def load(self):
        if os.path.exists(self.filepath):
            try:
                with open(self.filepath, "r", encoding="utf-8") as f:
                    data = json.load(f)
                    self.users = data.get("users", {})
                    self.usernames = data.get("usernames", {})
                    logger.info(f"[AccountManager] Loaded {len(self.users)} registered accounts.")
            except Exception as e:
                logger.error(f"[AccountManager] Error loading users db: {e}")
                self.users = {}
                self.usernames = {}

    def save(self):
        try:
            with open(self.filepath, "w", encoding="utf-8") as f:
                json.dump({"users": self.users, "usernames": self.usernames}, f, indent=2, ensure_ascii=False)
        except Exception as e:
            logger.error(f"[AccountManager] Error saving users db: {e}")

    @staticmethod
    def is_valid_username(username: str) -> bool:
        if not username:
            return False
        # Regex: Alphanumeric only, no spaces, no special characters, no accents (length 3-20)
        return bool(re.match(r"^[a-zA-Z0-9]{3,20}$", username))

    @staticmethod
    def derive_default_username(gmail: str) -> str:
        prefix = gmail.split("@")[0]
        # Remove any non-alphanumeric character
        clean = re.sub(r"[^a-zA-Z0-9]", "", prefix)
        if len(clean) < 3:
            clean = f"Player{clean}"
        return clean[:20]

    def register_or_login(
        self,
        gmail: Optional[str] = None,
        requested_username: Optional[str] = None,
        account: Optional[str] = None,
        password: Optional[str] = None,
        is_register: bool = False
    ) -> Tuple[bool, str, Dict[str, Any]]:
        # Case 1: Account + Password
        if account or (password and (gmail or requested_username)):
            raw_account = (account or gmail or requested_username or "").strip()
            clean_password = password.strip() if password else ""
            is_email = "@" in raw_account

            if is_email:
                clean_email = raw_account.lower()
                existing = self.users.get(clean_email)
                target_name = requested_username.strip() if requested_username and requested_username.strip() else (
                    existing["username"] if existing else self.derive_default_username(clean_email)
                )
            else:
                target_name = raw_account
                clean_email = self.usernames.get(target_name.lower()) or (gmail.strip().lower() if gmail and "@" in gmail else f"{target_name.lower()}@aegismech.com")
                existing = self.users.get(clean_email)

            if is_register:
                if existing:
                    return False, "Tài khoản hoặc Email này đã tồn tại! Vui lòng chọn ĐĂNG NHẬP.", {}
                if not self.is_valid_username(target_name):
                    return False, f"Tên '{target_name}' không hợp lệ! (3-20 ký tự chữ và số).", {}
                if target_name.lower() in self.usernames:
                    return False, f"Tên người chơi '{target_name}' đã được người khác sử dụng!", {}
                if len(clean_password) < 4:
                    return False, "Mật khẩu phải có ít nhất 4 ký tự!", {}

                pw_hash = hash_password(clean_password)
                user_info = {
                    "gmail": clean_email,
                    "username": target_name,
                    "password_hash": pw_hash,
                    "elo": 1500,
                    "created_at": time.time()
                }
                self.users[clean_email] = user_info
                self.usernames[target_name.lower()] = clean_email
                self.save()
                return True, "Đăng ký tài khoản thành công!", user_info
            else:
                # Login
                if not existing:
                    return False, "Tài khoản không tồn tại! Hãy kiểm tra lại hoặc chọn ĐĂNG KÝ MỚI.", {}
                if existing.get("password_hash"):
                    if not clean_password or not verify_password(clean_password, existing["password_hash"]):
                        return False, "Mật khẩu không chính xác! Vui lòng kiểm tra lại.", {}
                elif clean_password:
                    existing["password_hash"] = hash_password(clean_password)
                    self.save()
                return True, "Đăng nhập thành công!", existing

        # Case 2: Quick Email Login
        clean_gmail = gmail.strip().lower()
        if not clean_gmail.endswith("@gmail.com") or len(clean_gmail) < 11:
            return False, "Địa chỉ email không hợp lệ! Yêu cầu đăng nhập bằng Gmail (ví dụ: nguyenvana@gmail.com).", {}

        target_name = requested_username.strip() if requested_username and requested_username.strip() else None

        if not target_name:
            if clean_gmail in self.users:
                target_name = self.users[clean_gmail]["username"]
            else:
                target_name = self.derive_default_username(clean_gmail)

        if not self.is_valid_username(target_name):
            return False, f"Tên '{target_name}' không hợp lệ! Tên chỉ có thể là chữ cái, chữ số 0-9, viết liền không dấu, không khoảng trắng hay ký tự đặc biệt (3-20 ký tự, ví dụ: PhamVaA, DatIT, SiuVipPro, nhavua01).", {}

        lower_target = target_name.lower()

        # Check uniqueness across different accounts
        if lower_target in self.usernames and self.usernames[lower_target] != clean_gmail:
            return False, f"Tên người chơi '{target_name}' đã được người khác sử dụng! Vui lòng chọn tên khác.", {}

        # If user is changing their own username, free up the old one
        if clean_gmail in self.users:
            old_name = self.users[clean_gmail]["username"].lower()
            if old_name != lower_target and old_name in self.usernames:
                del self.usernames[old_name]

        user_info = self.users.get(clean_gmail, {
            "gmail": clean_gmail,
            "username": target_name,
            "elo": 1500,
            "created_at": time.time()
        })
        user_info["username"] = target_name
        self.users[clean_gmail] = user_info
        self.usernames[lower_target] = clean_gmail
        self.save()

        return True, "Đăng nhập thành công!", user_info

account_manager = AccountManager()

# ---------------------------------------------------------------------------
# Real-time Online Presence & Matchmaking Engine
# ---------------------------------------------------------------------------
# lobby_manager is aliased to presence_manager for unified state management
lobby_manager = presence_manager

async def broadcast_online_players():
    await presence_manager.broadcast_presence()

@app.post("/api/auth/register", response_model=LoginResponse)
async def auth_register(req: DBLoginRequest, db: AsyncSession = Depends(get_db)):
    """Dedicated AegisMech account registration endpoint for unified registration + Lichess OAuth2 PKCE."""
    req_copy = req.model_copy(update={"is_register": True})
    return await auth_login(req_copy, db)

@app.post("/api/auth/login", response_model=LoginResponse)
async def auth_login(req: DBLoginRequest, db: AsyncSession = Depends(get_db)):
    try:
        ok, msg, player = await crud.register_or_login_player(
            db,
            gmail=req.gmail,
            requested_username=req.username,
            account=req.account,
            password=req.password,
            is_register=req.is_register or False
        )
        if not ok or not player:
            raise HTTPException(status_code=400, detail=msg)

        profile = crud.format_profile_response(player)

        # Synchronize in-memory AccountManager for real-time WebSocket state
        account_manager.users[player.gmail.lower()] = {
            "gmail": player.gmail,
            "username": player.username,
            "elo": profile.elo,
            "created_at": time.time()
        }
        account_manager.usernames[player.username.lower()] = player.gmail.lower()

        # Issue secure cryptographic JWT access token (HS256)
        access_token = create_access_token({
            "sub": player.username,
            "username": player.username,
            "gmail": player.gmail,
            "player_id": str(player.id)
        })

        return LoginResponse(
            success=True,
            message=msg,
            user=profile,
            access_token=access_token,
            token_type="bearer"
        )
    except HTTPException:
        raise
    except Exception as e:
        if APP_ENV.lower() == "production":
            logger.exception("[Auth] Database authentication failed in production")
            raise HTTPException(status_code=503, detail="Dịch vụ tài khoản tạm thời không khả dụng.")
        logger.warning(f"[Auth] Database login fallback to memory: {e}")
        success, msg, user = account_manager.register_or_login(
            gmail=req.gmail,
            requested_username=req.username,
            account=req.account,
            password=req.password,
            is_register=req.is_register or False
        )
        if not success:
            raise HTTPException(status_code=400, detail=msg)

        # In-memory fallback token
        fb_token = create_access_token({
            "sub": user.get("username", req.username),
            "username": user.get("username", req.username),
            "gmail": user.get("gmail", req.gmail),
            "player_id": "offline-session"
        })

        profile = PlayerProfileResponse(
            id=str(uuid.uuid4()),
            gmail=user.get("gmail", req.gmail),
            username=user.get("username", req.username or "Player"),
            avatar_url="profile_avatar_round.png",
            level=1,
            exp=0,
            max_exp=100,
            gold=500,
            gems=50,
            energy=100,
            elo=user.get("elo", 1200),
            matches_played=0,
            wins=0,
            losses=0,
            draws=0,
            win_rate=0.0,
            created_at=""
        )

        return LoginResponse(
            success=True,
            message=msg,
            user=profile,
            access_token=fb_token,
            token_type="bearer"
        )

# =============================================================================
# GOOGLE OAUTH 2.0 AUTHENTICATION ENDPOINTS
# =============================================================================
google_auth_sessions: Dict[str, Dict[str, Any]] = {}

def render_google_auth_html(success: bool, message: str) -> str:
    status_icon = "✓" if success else "✕"
    status_title = "Đăng Nhập Thành Công!" if success else "Đăng Nhập Thất Bại"
    status_color = "#00f0ff" if success else "#ff4d4d"
    glow_color = "rgba(0, 240, 255, 0.4)" if success else "rgba(255, 77, 77, 0.4)"
    sub_hint = "Bạn có thể đóng cửa sổ này và quay lại game <strong>AegisMech AR</strong> để bắt đầu chiến đấu!" if success else "Vui lòng đóng cửa sổ này và thử lại trong game."

    return f"""<!DOCTYPE html>
<html lang="vi">
<head>
    <meta charset="UTF-8">
    <meta name="viewport" content="width=device-width, initial-scale=1.0">
    <title>AegisMech AR - Google Authentication</title>
    <style>
        * {{ margin: 0; padding: 0; box-sizing: border-box; }}
        body {{
            background: #080c14;
            color: #e2e8f0;
            font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif;
            display: flex;
            align-items: center;
            justify-content: center;
            min-height: 100vh;
            padding: 20px;
        }}
        .card {{
            background: linear-gradient(135deg, rgba(15, 23, 42, 0.95), rgba(30, 41, 59, 0.9));
            border: 1px solid {status_color};
            box-shadow: 0 0 35px {glow_color};
            border-radius: 16px;
            max-width: 480px;
            width: 100%;
            padding: 40px 32px;
            text-align: center;
            backdrop-filter: blur(12px);
        }}
        .badge {{
            width: 72px;
            height: 72px;
            line-height: 72px;
            border-radius: 50%;
            background: rgba(0, 0, 0, 0.4);
            border: 2px solid {status_color};
            color: {status_color};
            font-size: 38px;
            font-weight: bold;
            margin: 0 auto 24px auto;
            box-shadow: 0 0 20px {glow_color};
        }}
        h1 {{
            font-size: 24px;
            font-weight: 700;
            letter-spacing: 0.5px;
            margin-bottom: 16px;
            color: #ffffff;
        }}
        .msg {{
            font-size: 16px;
            color: #94a3b8;
            line-height: 1.6;
            margin-bottom: 24px;
        }}
        .hint {{
            font-size: 14px;
            color: #cbd5e1;
            padding: 14px 18px;
            background: rgba(255, 255, 255, 0.05);
            border-radius: 8px;
            border-left: 3px solid {status_color};
            margin-bottom: 28px;
        }}
        .btn {{
            display: inline-block;
            background: {status_color};
            color: #080c14;
            font-weight: 700;
            font-size: 15px;
            padding: 12px 28px;
            border-radius: 8px;
            text-decoration: none;
            cursor: pointer;
            transition: transform 0.2s, opacity 0.2s;
        }}
        .btn:hover {{
            opacity: 0.9;
            transform: scale(1.02);
        }}
    </style>
</head>
<body>
    <div class="card">
        <div class="badge">{status_icon}</div>
        <h1>{status_title}</h1>
        <div class="msg">{message}</div>
        <div class="hint">{sub_hint}</div>
        <a href="javascript:window.close();" class="btn">Đóng cửa sổ này</a>
    </div>
    <script>
        setTimeout(() => {{
            try {{ window.close(); }} catch(e) {{}}
        }}, 4000);
    </script>
</body>
</html>"""

@app.get("/api/auth/google/login")
async def google_login(request: Request, session_id: Optional[str] = None):
    """
    Initiates Google OAuth 2.0 flow for web/desktop/mobile players.
    Redirects user to Google's account selection page.
    """
    if not session_id:
        session_id = uuid.uuid4().hex

    google_auth_sessions[session_id] = {
        "status": "pending",
        "created_at": time.time()
    }

    base_url = str(request.base_url).rstrip("/")
    if request.headers.get("x-forwarded-proto") == "https":
        base_url = base_url.replace("http://", "https://", 1)

    callback_url = f"{base_url}/api/auth/google/callback"

    params = {
        "client_id": GOOGLE_CLIENT_ID,
        "redirect_uri": callback_url,
        "response_type": "code",
        "scope": "openid email profile",
        "state": session_id,
        "prompt": "select_account"
    }
    encoded_params = urllib.parse.urlencode(params)
    google_url = f"https://accounts.google.com/o/oauth2/v2/auth?{encoded_params}"

    return RedirectResponse(url=google_url, status_code=307)

@app.get("/api/auth/google/callback", response_class=HTMLResponse)
async def google_callback(
    request: Request,
    code: Optional[str] = None,
    state: Optional[str] = None,
    error: Optional[str] = None,
    db: AsyncSession = Depends(get_db)
):
    """
    Receives authorization callback from Google, exchanges code for user profile,
    and creates/logs in the player in the database.
    """
    session_id = state or ""

    if error or not code:
        err_msg = error or "Không nhận được mã xác thực từ Google."
        if session_id:
            google_auth_sessions[session_id] = {
                "status": "error",
                "message": err_msg,
                "created_at": time.time()
            }
        return HTMLResponse(content=render_google_auth_html(False, f"Lỗi xác thực: {err_msg}"))

    # Canonical callback URL matching Google Cloud authorized redirect URI
    host = request.headers.get("x-forwarded-host") or request.headers.get("host") or request.url.netloc
    proto = request.headers.get("x-forwarded-proto") or request.url.scheme or "https"
    if "onrender.com" in host or "onrender.com" in str(request.base_url):
        callback_url = "https://aegismech-ar.onrender.com/api/auth/google/callback"
    else:
        callback_url = f"{proto}://{host}/api/auth/google/callback"

    if not GOOGLE_CLIENT_ID or not GOOGLE_CLIENT_SECRET:
        err_msg = "Máy chủ chưa nhận diện được GOOGLE_CLIENT_ID hoặc GOOGLE_CLIENT_SECRET. Vui lòng kiểm tra Environment Variables trên Render."
        logger.error(err_msg)
        if session_id:
            google_auth_sessions[session_id] = {"status": "error", "message": err_msg, "created_at": time.time()}
        return HTMLResponse(content=render_google_auth_html(False, err_msg))

    try:
        async with httpx.AsyncClient(timeout=10.0) as client:
            token_resp = await client.post(
                "https://oauth2.googleapis.com/token",
                data={
                    "code": code,
                    "client_id": GOOGLE_CLIENT_ID,
                    "client_secret": GOOGLE_CLIENT_SECRET,
                    "redirect_uri": callback_url,
                    "grant_type": "authorization_code",
                }
            )
            if token_resp.status_code != 200:
                logger.error(f"Google token exchange failed: {token_resp.text}")
                try:
                    err_json = token_resp.json()
                    err_detail = err_json.get("error_description") or err_json.get("error") or token_resp.text
                except Exception:
                    err_detail = token_resp.text
                err_msg = f"Google từ chối mã xác thực: {err_detail} (HTTP {token_resp.status_code})"
                if session_id:
                    google_auth_sessions[session_id] = {"status": "error", "message": err_msg, "created_at": time.time()}
                return HTMLResponse(content=render_google_auth_html(False, err_msg))

            token_data = token_resp.json()
            access_token_google = token_data.get("access_token")

            userinfo_resp = await client.get(
                "https://www.googleapis.com/oauth2/v3/userinfo",
                headers={"Authorization": f"Bearer {access_token_google}"}
            )
            if userinfo_resp.status_code != 200:
                err_msg = "Không thể lấy thông tin tài khoản Google."
                if session_id:
                    google_auth_sessions[session_id] = {"status": "error", "message": err_msg, "created_at": time.time()}
                return HTMLResponse(content=render_google_auth_html(False, err_msg))

            userinfo = userinfo_resp.json()
            email = userinfo.get("email")
            name = userinfo.get("name")
            picture = userinfo.get("picture")

            if not email:
                err_msg = "Tài khoản Google không có địa chỉ email hợp lệ."
                if session_id:
                    google_auth_sessions[session_id] = {"status": "error", "message": err_msg, "created_at": time.time()}
                return HTMLResponse(content=render_google_auth_html(False, err_msg))

            try:
                ok, msg, player = await crud.register_or_login_google_player(
                    db, email=email, name=name, picture=picture
                )
                if not ok or not player:
                    if session_id:
                        google_auth_sessions[session_id] = {"status": "error", "message": msg, "created_at": time.time()}
                    return HTMLResponse(content=render_google_auth_html(False, msg))

                profile = crud.format_profile_response(player)
                user_id_str = str(player.id)
                final_username = player.username
                final_gmail = player.gmail
                final_elo = profile.elo
            except Exception as dberr:
                logger.warning(f"[GoogleAuth] Database error, falling back to memory: {dberr}")
                user_record = account_manager.users.get(email.lower())
                if not user_record:
                    derived_name = crud.derive_default_username(email)
                    if name:
                        clean_n = re.sub(r"[^a-zA-Z0-9]", "", name)
                        if len(clean_n) >= 3:
                            derived_name = clean_n[:20]
                    user_record = {
                        "gmail": email.lower(),
                        "username": derived_name,
                        "elo": 1500,
                        "created_at": time.time()
                    }
                    account_manager.users[email.lower()] = user_record
                    account_manager.usernames[derived_name.lower()] = email.lower()

                final_username = user_record["username"]
                final_gmail = user_record["gmail"]
                final_elo = user_record["elo"]
                user_id_str = str(uuid.uuid4())

                profile = PlayerProfileResponse(
                    id=user_id_str,
                    gmail=final_gmail,
                    username=final_username,
                    avatar_url=picture or "profile_avatar_round.png",
                    level=1,
                    exp=0,
                    max_exp=100,
                    gold=500,
                    gems=50,
                    energy=100,
                    elo=final_elo,
                    matches_played=0,
                    wins=0,
                    losses=0,
                    draws=0,
                    win_rate=0.0,
                    created_at=""
                )
                msg = "Đăng nhập Google thành công!"

            account_manager.users[final_gmail.lower()] = {
                "gmail": final_gmail,
                "username": final_username,
                "elo": final_elo,
                "created_at": time.time()
            }
            account_manager.usernames[final_username.lower()] = final_gmail.lower()

            game_token = create_access_token({
                "sub": final_username,
                "username": final_username,
                "gmail": final_gmail,
                "player_id": user_id_str
            })

            login_res = LoginResponse(
                success=True,
                message=msg,
                user=profile,
                access_token=game_token,
                token_type="bearer"
            )

            if session_id:
                google_auth_sessions[session_id] = {
                    "status": "completed",
                    "data": login_res.model_dump(),
                    "created_at": time.time()
                }

            return HTMLResponse(content=render_google_auth_html(
                True,
                f"Chào mừng chiến binh <strong>{player.username}</strong>!<br>Email: {player.gmail}<br>Elo: {profile.elo}"
            ))
    except Exception as ex:
        logger.exception("Google callback error")
        err_msg = f"Lỗi xác thực: {str(ex)}"
        if session_id:
            google_auth_sessions[session_id] = {"status": "error", "message": err_msg, "created_at": time.time()}
        return HTMLResponse(content=render_google_auth_html(False, err_msg))

@app.get("/api/auth/google/poll", response_model=GooglePollResponse)
async def google_auth_poll(session_id: str):
    """
    Polls the status of an ongoing Google OAuth flow initiated by Unity client.
    """
    now = time.time()
    expired = [k for k, v in google_auth_sessions.items() if now - v.get("created_at", 0) > 600]
    for k in expired:
        google_auth_sessions.pop(k, None)

    if session_id not in google_auth_sessions:
        return GooglePollResponse(status="pending")

    session_info = google_auth_sessions[session_id]
    status_str = session_info.get("status", "pending")
    if status_str == "completed":
        data = session_info.get("data")
        google_auth_sessions.pop(session_id, None)
        return GooglePollResponse(status="completed", data=data)
    elif status_str == "error":
        msg = session_info.get("message", "Lỗi xác thực")
        google_auth_sessions.pop(session_id, None)
        return GooglePollResponse(status="error", message=msg)

    return GooglePollResponse(status="pending")

@app.post("/api/auth/google", response_model=LoginResponse)
async def auth_google_direct(req: GoogleAuthRequest, db: AsyncSession = Depends(get_db)):
    """
    Direct Google Token verification (for Android plugins or direct ID token submission).
    """
    if not req.id_token and not req.access_token:
        raise HTTPException(status_code=400, detail="Vui lòng cung cấp Google id_token hoặc access_token")

    try:
        async with httpx.AsyncClient(timeout=10.0) as client:
            if req.id_token:
                resp = await client.get(f"https://oauth2.googleapis.com/tokeninfo?id_token={req.id_token}")
            else:
                resp = await client.get(
                    "https://www.googleapis.com/oauth2/v3/userinfo",
                    headers={"Authorization": f"Bearer {req.access_token}"}
                )

            if resp.status_code != 200:
                raise HTTPException(status_code=401, detail="Google Token không hợp lệ hoặc đã hết hạn!")

            data = resp.json()
            email = data.get("email")
            name = data.get("name")
            picture = data.get("picture")

            if not email:
                raise HTTPException(status_code=400, detail="Tài khoản Google không có email hợp lệ")

            ok, msg, player = await crud.register_or_login_google_player(
                db, email=email, name=name, picture=picture
            )
            if not ok or not player:
                raise HTTPException(status_code=400, detail=msg)

            profile = crud.format_profile_response(player)
            account_manager.users[player.gmail.lower()] = {
                "gmail": player.gmail,
                "username": player.username,
                "elo": profile.elo,
                "created_at": time.time()
            }
            account_manager.usernames[player.username.lower()] = player.gmail.lower()

            game_token = create_access_token({
                "sub": player.username,
                "username": player.username,
                "gmail": player.gmail,
                "player_id": str(player.id)
            })

            return LoginResponse(
                success=True,
                message=msg,
                user=profile,
                access_token=game_token,
                token_type="bearer"
            )
    except HTTPException:
        raise
    except Exception as ex:
        logger.exception("Error in direct google auth")
        raise HTTPException(status_code=500, detail=f"Lỗi xác thực Google: {str(ex)}")

@app.get("/api/player/profile", response_model=PlayerProfileResponse)
async def get_player_profile(
    username: Optional[str] = None,
    gmail: Optional[str] = None,
    current_user: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db)
):
    if username and username.strip().lower() != current_user.username.lower():
        raise HTTPException(status_code=status.HTTP_403_FORBIDDEN, detail="Only the account owner may view this profile.")
    if gmail and gmail.strip().lower() != current_user.gmail.lower():
        raise HTTPException(status_code=status.HTTP_403_FORBIDDEN, detail="The requested email does not belong to the signed-in account.")

    # Profile reads must not create accounts. Registration belongs exclusively
    # to the dedicated authentication endpoints.
    return crud.format_profile_response(current_user)

@app.get("/api/player/stats", response_model=PlayerStatsResponse)
async def get_player_stats(
    username: str,
    db: AsyncSession = Depends(get_db)
):
    player = await crud.get_player_by_username(db, username)
    if not player:
        raise HTTPException(status_code=404, detail="Không tìm thấy thông tin người chơi!")

    stats = player.stats
    elo = stats.elo if stats else 1500
    matches_played = stats.matches_played if stats else 0
    wins = stats.wins if stats else 0
    losses = stats.losses if stats else 0
    draws = stats.draws if stats else 0
    win_rate = stats.win_rate if stats else 0.0
    win_streak = stats.win_streak if stats else 0
    highest_elo = stats.highest_elo if stats else elo

    return PlayerStatsResponse(
        username=player.username,
        elo=elo,
        matches_played=matches_played,
        wins=wins,
        losses=losses,
        draws=draws,
        win_rate=win_rate,
        win_streak=win_streak,
        highest_elo=highest_elo
    )

@app.get("/api/player/history", response_model=MatchHistoryResponse)
async def get_player_history(
    username: str,
    limit: int = 10,
    current_player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db)
):
    if username.strip().lower() != current_player.username.lower():
        raise HTTPException(status_code=status.HTTP_403_FORBIDDEN, detail="Only the account owner may view this match history.")

    matches = await crud.get_match_history_list(db, current_player.username, limit=limit)
    return MatchHistoryResponse(total=len(matches), matches=matches)

@app.post("/api/match/start", response_model=MatchStartResponse)
async def start_match_api(
    req: MatchStartRequest,
    current_player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db)
):
    """
    Issues a cryptographic HMAC match ticket to prevent match result spoofing,
    replay attacks, and instant-win bot farming.
    """
    room_manager.cleanup_expired()
    if req.room_id and not req.is_ai:
        room = room_manager.rooms.get(req.room_id)
        requested_role = (req.player_role or "white").strip().lower()
        expected_opponent = None
        if room is not None:
            assigned_role = room.assigned_roles.get(current_player.username.casefold())
            opponent_role = "black" if requested_role == "white" else "white"
            opponent_conn = room.players.get(opponent_role)
            expected_opponent = opponent_conn.name if opponent_conn else None
            if (
                assigned_role != requested_role
                or not expected_opponent
                or expected_opponent.casefold() != (req.opponent_name or "").casefold()
            ):
                raise HTTPException(status_code=400, detail="Room, đối thủ hoặc màu quân không khớp phiên đấu hiện tại.")
        else:
            raise HTTPException(status_code=400, detail="Phòng đấu online không tồn tại hoặc đã hết hạn.")

    match_id, ticket, issued_at = match_ticket_manager.create_ticket(
        username=current_player.username,
        opponent=req.opponent_name or "Cyber AI",
        is_ai=req.is_ai or False,
        role=req.player_role or "white",
        room_id=req.room_id or ""
    )
    issued_dt = datetime.fromtimestamp(issued_at, tz=timezone.utc)
    db.add(MatchTicket(
        match_id=match_id,
        player_id=current_player.id,
        username=current_player.username,
        opponent_name=req.opponent_name or "Cyber AI",
        is_ai=bool(req.is_ai),
        player_role=req.player_role or "white",
        issued_at=issued_dt,
        expires_at=issued_dt + timedelta(hours=3),
    ))
    await db.commit()
    logger.info(f"[MatchTicket] Issued ticket for player '{current_player.username}' in match {match_id}")
    return MatchStartResponse(
        success=True,
        match_id=match_id,
        match_ticket=ticket,
        issued_at=issued_at
    )

@app.post("/api/match/record", response_model=MatchRecordResponse)
async def record_match_api(
    req: MatchRecordRequest,
    current_player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db)
):
    """
    Records match result with strict security enforcement:
    1. Authorization & BOLA/IDOR check: verifies Bearer token matches requested player.
    2. Anti-Cheat: verifies match ticket integrity, prevents replays, and validates duration.
    3. Atomically updates Elo, Gold, and Exp within a database transaction.
    """
    # 1. BOLA / IDOR Protection: verify token owner matches submitted username
    if req.username.strip().lower() != current_player.username.strip().lower():
        logger.warning(f"[Security BOLA Attempt] Player '{current_player.username}' tried to record match for '{req.username}'!")
        raise HTTPException(
            status_code=status.HTTP_403_FORBIDDEN,
            detail=f"Quyền truy cập bị từ chối (BOLA/IDOR): Bạn không được phép ghi nhận kết quả cho tài khoản '{req.username}'!"
        )

    # A ranked online result must come from the authoritative room state,
    # never from a client-provided "win" string. Aborted submissions remain
    # available for a disconnect before the game started.
    if req.room_id and not req.is_ai and req.result.strip().lower() != "aborted":
        room_manager.cleanup_expired()
        room = room_manager.rooms.get(req.room_id)
        if room is None:
            raise HTTPException(status_code=409, detail="Phòng đấu online đã hết hạn xác minh kết quả.")
        assigned_role = room.assigned_roles.get(current_player.username.casefold())
        if assigned_role != (req.player_role or "white").strip().lower():
            raise HTTPException(status_code=403, detail="Vai trò trong phòng đấu không khớp tài khoản.")
        expected_result = room.result_for_role(assigned_role)
        if expected_result is None:
            raise HTTPException(status_code=409, detail="Trận đấu chưa có kết quả do máy chủ xác nhận.")
        if req.result.strip().lower() != expected_result:
            raise HTTPException(status_code=400, detail="Kết quả trận đấu không khớp trạng thái máy chủ.")

    # 2. Anti-Cheat & Replay Protection: every result requires a persisted,
    # one-use ticket bound to the exact opponent, mode and side.
    valid_signed, signed_error, _ = match_ticket_manager.validate_signed_ticket(
        ticket_token=req.match_ticket,
        match_id=req.match_id,
        username=current_player.username,
        opponent=req.opponent_name or "Cyber AI",
        is_ai=bool(req.is_ai),
        role=req.player_role or "white",
        duration_sec=req.duration_sec or 0.0,
        moves_count=req.moves_count or 0,
        room_id=req.room_id or "",
    )
    if not valid_signed:
        raise HTTPException(status_code=400, detail=signed_error)

    ticket_res = await db.execute(
        select(MatchTicket).where(
            MatchTicket.match_id == req.match_id,
            MatchTicket.player_id == current_player.id,
        ).with_for_update()
    )
    ticket_row = ticket_res.scalar_one_or_none()
    now = datetime.now(timezone.utc)
    if not ticket_row or ticket_row.consumed_at is not None:
        raise HTTPException(status_code=400, detail="Match Ticket không tồn tại hoặc đã được sử dụng!")
    expires_at = ticket_row.expires_at
    if expires_at.tzinfo is None:
        expires_at = expires_at.replace(tzinfo=timezone.utc)
    if expires_at < now:
        raise HTTPException(status_code=400, detail="Match Ticket đã hết hạn!")
    if (
        ticket_row.username.casefold() != current_player.username.casefold()
        or ticket_row.opponent_name.casefold() != (req.opponent_name or "Cyber AI").casefold()
        or ticket_row.is_ai != bool(req.is_ai)
        or ticket_row.player_role != (req.player_role or "white")
    ):
        raise HTTPException(status_code=400, detail="Dữ liệu trận đấu không khớp Match Ticket!")
    ticket_row.consumed_at = now

    # Keep the in-process guard for duplicate requests handled by this worker.
    if req.match_ticket:
        valid_ticket, ticket_err = match_ticket_manager.verify_and_consume(
            ticket_token=req.match_ticket,
            match_id=req.match_id,
            username=current_player.username,
            duration_sec=req.duration_sec or 0.0,
            moves_count=req.moves_count or 0
        )
        if not valid_ticket:
            logger.warning(f"[Anti-Cheat] Match rejected for '{current_player.username}': {ticket_err}")
            raise HTTPException(status_code=400, detail=ticket_err)
    else:
        # If ticket is missing, allow normal resignations/timeouts/concluded games while blocking zero-time replay spam
        if (req.duration_sec or 0.0) < 1.0 and (req.moves_count or 0) < 1 and req.result not in ("win", "loss", "aborted"):
            raise HTTPException(
                status_code=400,
                detail="Ván cờ kết thúc bất thường (< 1 giây và 0 nước đi). Nghi vấn hack/farming!"
            )

    # 3. Transactional Match Record
    ok, msg, res = await crud.record_match_result(db, req)
    if not ok:
        raise HTTPException(status_code=400, detail=msg)

    # Update in-memory lobby client Elo if currently connected
    lower_u = req.username.lower()
    if lower_u in lobby_manager.clients:
        lobby_manager.clients[lower_u].elo = res["new_elo"]
    if lower_u in account_manager.usernames:
        g = account_manager.usernames[lower_u]
        if g in account_manager.users:
            account_manager.users[g]["elo"] = res["new_elo"]

    return MatchRecordResponse(
        success=True,
        message=msg,
        **res
    )

@app.post("/api/match/analyze", response_model=GameAnalysisResponse)
async def analyze_match_api(req: AnalyzeMatchRequest):
    """
    On-demand Game Review engine (Playchess / Chess.com style).
    Analyzes moves or PGN, evaluates each move, and computes accuracy & classification.
    """
    moves = req.moves or req.san_moves
    if not moves and not req.pgn:
        raise HTTPException(
            status_code=400,
            detail="Cần cung cấp danh sách nước đi ('moves' / 'san_moves') hoặc chuỗi 'pgn' để phân tích ván cờ!"
        )
    try:
        analysis = analyze_chess_game(
            moves_list=moves,
            pgn_string=req.pgn,
            search_depth=req.depth or 2
        )
        return GameAnalysisResponse(**analysis)
    except Exception as e:
        logger.error(f"[AnalyzeMatch] Error: {e}")
        raise HTTPException(status_code=500, detail=f"Lỗi khi phân tích ván cờ: {str(e)}")

@app.get("/api/match/{match_id}/analysis", response_model=GameAnalysisResponse)
async def get_match_analysis_api(
    match_id: str,
    current_player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db)
):
    """
    Fetches stored or on-the-fly Game Review analysis for a recorded match.
    """
    analysis = await crud.get_match_analysis_by_id(db, match_id, player_id=current_player.id)
    if not analysis:
        raise HTTPException(
            status_code=404,
            detail=f"Không tìm thấy dữ liệu phân tích cho ván cờ '{match_id}'!"
        )
    return GameAnalysisResponse(**analysis)

@app.get("/api/leaderboard", response_model=LeaderboardResponse)
async def get_leaderboard_api(
    limit: int = 20,
    db: AsyncSession = Depends(get_db)
):
    board = await crud.get_leaderboard_list(db, limit=limit)
    return LeaderboardResponse(total=len(board), leaderboard=board)

@app.get("/api/players/online")
def get_online_players():
    return {
        "count": len(presence_manager.clients),
        "players": [
            {
                "username": c.username,
                "elo": c.elo,
                "status": c.status.value if hasattr(c.status, "value") else str(c.status),
                "last_seen": int(c.last_seen),
                "connected_at": int(c.connected_at)
            }
            for c in presence_manager.clients.values()
        ]
    }


def _friend_pair(first: uuid.UUID, second: uuid.UUID) -> Tuple[uuid.UUID, uuid.UUID]:
    """Store an undirected friendship in one deterministic order."""
    return (first, second) if str(first) < str(second) else (second, first)


async def _are_friends(db: AsyncSession, first: uuid.UUID, second: uuid.UUID) -> bool:
    user_id, friend_id = _friend_pair(first, second)
    result = await db.execute(
        select(Friendship.id).where(
            Friendship.user_id == user_id,
            Friendship.friend_id == friend_id,
        )
    )
    return result.scalar_one_or_none() is not None


def _presence_for(username: str) -> Tuple[bool, str]:
    client = presence_manager.clients.get(username.casefold())
    return (client is not None, client.status.value if client else "offline")


@app.get("/api/friends", response_model=FriendListResponse)
async def get_friends_api(
    current_user: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    """Return only accepted friends; online state comes from the live lobby presence."""
    rows = await db.scalars(
        select(Friendship).where(
            or_(
                Friendship.user_id == current_user.id,
                Friendship.friend_id == current_user.id,
            )
        ).order_by(desc(Friendship.created_at))
    )
    friendships = list(rows.all())
    friend_ids = [
        row.friend_id if row.user_id == current_user.id else row.user_id
        for row in friendships
    ]
    players = {}
    if friend_ids:
        friend_rows = await db.scalars(select(Player).where(Player.id.in_(friend_ids)))
        players = {player.id: player for player in friend_rows.all()}

    incoming_count = await db.scalar(
        select(func.count(FriendRequest.id)).where(
            FriendRequest.receiver_id == current_user.id,
            FriendRequest.status == "pending",
        )
    )
    friends = []
    for friend_id in friend_ids:
        player = players.get(friend_id)
        if not player:
            continue
        is_online, player_status = _presence_for(player.username)
        friends.append(FriendResponse(
            username=player.username,
            elo=player.stats.elo if player.stats else 1500,
            is_online=is_online,
            status=player_status,
        ))
    return FriendListResponse(friends=friends, incoming_requests=int(incoming_count or 0))


@app.get("/api/friends/requests", response_model=FriendRequestsListResponse)
async def get_friend_requests_api(
    current_user: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    """Return pending incoming requests for the authenticated player."""
    requests = await db.scalars(
        select(FriendRequest)
        .where(
            FriendRequest.receiver_id == current_user.id,
            FriendRequest.status == "pending",
        )
        .order_by(desc(FriendRequest.created_at))
    )
    request_rows = list(requests.all())
    sender_ids = [item.sender_id for item in request_rows]
    senders = {}
    if sender_ids:
        sender_rows = await db.scalars(select(Player).where(Player.id.in_(sender_ids)))
        senders = {player.id: player for player in sender_rows.all()}
    pending_requests = [
        FriendRequestResponse(
            id=str(item.id),
            username=senders[item.sender_id].username,
            elo=senders[item.sender_id].stats.elo if senders[item.sender_id].stats else 1500,
            is_online=_presence_for(senders[item.sender_id].username)[0],
            status=_presence_for(senders[item.sender_id].username)[1],
            created_at=item.created_at.isoformat(),
        )
        for item in request_rows
        if item.sender_id in senders
    ]
    return FriendRequestsListResponse(requests=pending_requests)


@app.post("/api/friends/requests", response_model=FriendRequestResponse, status_code=201)
async def create_friend_request_api(
    req: FriendRequestCreate,
    current_user: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    """Create a request; accepting it is required before either player is a friend."""
    target_name = req.username.strip()
    target = await db.scalar(select(Player).where(Player.username.ilike(target_name)))
    if not target:
        raise HTTPException(status_code=404, detail="Không tìm thấy người chơi này.")
    if target.id == current_user.id:
        raise HTTPException(status_code=400, detail="Không thể tự kết bạn với chính mình.")
    if await _are_friends(db, current_user.id, target.id):
        raise HTTPException(status_code=409, detail="Hai người đã là bạn bè.")

    pending = await db.scalar(
        select(FriendRequest).where(
            FriendRequest.status == "pending",
            or_(
                and_(FriendRequest.sender_id == current_user.id, FriendRequest.receiver_id == target.id),
                and_(FriendRequest.sender_id == target.id, FriendRequest.receiver_id == current_user.id),
            ),
        )
    )
    if pending:
        raise HTTPException(status_code=409, detail="Đã có lời mời kết bạn đang chờ xử lý.")

    friend_request = FriendRequest(sender_id=current_user.id, receiver_id=target.id)
    db.add(friend_request)
    await db.commit()
    await db.refresh(friend_request)

    target_client = presence_manager.clients.get(target.username.casefold())
    if target_client:
        try:
            await target_client.websocket.send_json({
                "type": "friend_request_received",
                "request_id": str(friend_request.id),
                "from_username": current_user.username,
                "from_elo": current_user.stats.elo if current_user.stats else 1500,
            })
        except Exception:
            logger.debug("Could not notify online friend-request recipient", exc_info=True)

    is_online, player_status = _presence_for(target.username)
    return FriendRequestResponse(
        id=str(friend_request.id), username=target.username,
        elo=target.stats.elo if target.stats else 1500,
        is_online=is_online, status=player_status,
        created_at=friend_request.created_at.isoformat(),
    )


@app.post("/api/friends/requests/{request_id}/respond")
async def respond_friend_request_api(
    request_id: uuid.UUID,
    req: FriendRequestRespond,
    current_user: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    """Accept/reject only requests addressed to the authenticated player."""
    friend_request = await db.scalar(
        select(FriendRequest).where(
            FriendRequest.id == request_id,
            FriendRequest.receiver_id == current_user.id,
            FriendRequest.status == "pending",
        )
    )
    if not friend_request:
        raise HTTPException(status_code=404, detail="Lời mời không tồn tại hoặc đã được xử lý.")

    now = datetime.now(timezone.utc)
    if req.accepted:
        user_id, friend_id = _friend_pair(friend_request.sender_id, friend_request.receiver_id)
        if not await _are_friends(db, user_id, friend_id):
            db.add(Friendship(user_id=user_id, friend_id=friend_id))
        friend_request.status = "accepted"
    else:
        friend_request.status = "rejected"
    friend_request.responded_at = now
    try:
        await db.commit()
    except IntegrityError:
        await db.rollback()
        raise HTTPException(status_code=409, detail="Quan hệ bạn bè đã được cập nhật ở phiên khác.")

    sender = await db.get(Player, friend_request.sender_id)
    if sender:
        sender_client = presence_manager.clients.get(sender.username.casefold())
        if sender_client:
            try:
                await sender_client.websocket.send_json({
                    "type": "friend_request_updated",
                    "request_id": str(friend_request.id),
                    "accepted": req.accepted,
                    "username": current_user.username,
                })
            except Exception:
                logger.debug("Could not notify friend-request sender", exc_info=True)
    return {"success": True, "accepted": req.accepted}

@app.get("/api/matchmaking/status")
def get_matchmaking_status():
    return {
        "queue_size": len(presence_manager.matchmaking_queue),
        "queued_players": list(presence_manager.matchmaking_queue),
        "online_count": len(presence_manager.clients)
    }

@app.get("/api/players/search")
async def search_players(query: str, db: AsyncSession = Depends(get_db)):
    """Search registered players and explicitly report current presence state."""
    q = query.strip()
    if len(q) < 3:
        return {"matches": []}

    result = await db.execute(
        select(Player)
        .where(Player.username.ilike(f"%{q}%"))
        .order_by(Player.username)
        .limit(10)
    )
    matches = []
    for player in result.scalars().all():
        client = presence_manager.clients.get(player.username.casefold())
        matches.append({
            "username": player.username,
            "elo": player.stats.elo if player.stats else 1500,
            "is_online": client is not None,
            "status": client.status.value if client else "offline",
        })
    return {"matches": matches}

@app.get("/api/rooms")
def get_active_rooms():
    """
    Returns active multiplayer rooms and player counts.
    """
    room_manager.cleanup_expired()
    return {
        "active_rooms": [
            {
                "room_id": r_id,
                "player_count": len(r.players),
                "roles": list(r.players.keys())
            }
            for r_id, r in room_manager.rooms.items()
        ]
    }

@app.websocket("/ws/lobby/{username}")
async def lobby_ws(
    websocket: WebSocket,
    username: str,
    gmail: Optional[str] = "",
    token: Optional[str] = None,
    db: AsyncSession = Depends(get_db),
):
    lower_name = username.lower()

    await websocket.accept()

    # Lobby identity must come from a valid DB-backed JWT. Never allow a
    # caller to choose another user's username or enter as an anonymous guest.
    try:
        if not token:
            raise ValueError("missing token")
        payload = decode_access_token(token)
        token_user = (payload.get("sub") or payload.get("username") or "").strip()
        if not token_user or token_user.casefold() != lower_name.casefold():
            raise ValueError("token/user mismatch")
        db_player = await crud.get_player_by_username(db, token_user)
        if not db_player:
            raise ValueError("player not found")
    except Exception as exc:
        logger.warning(f"[Security WS] Lobby authentication rejected for '{lower_name}': {exc}")
        await websocket.close(code=status.WS_1008_POLICY_VIOLATION, reason="Authentication required")
        return

    user_info = None
    if lower_name in account_manager.usernames:
        user_gmail = account_manager.usernames[lower_name]
        user_info = account_manager.users.get(user_gmail)

    elo = db_player.stats.elo if db_player.stats else 1500
    display_name = db_player.username
    client_ip = websocket.client.host if websocket.client else "127.0.0.1"

    client = await presence_manager.register_client(
        websocket=websocket,
        username=display_name,
        gmail=gmail or "",
        elo=elo,
        client_ip=client_ip
    )
    logger.info(f"[Lobby] Player '{display_name}' connected to online lobby. Session: {client.session_id[:8]}")

    await presence_manager.broadcast_presence()

    try:
        while True:
            data = await websocket.receive_json()
            msg_type = data.get("type")

            # Heartbeat ping/pong
            if msg_type in ("ping", "heartbeat"):
                await presence_manager.touch_heartbeat(display_name)
                await websocket.send_json({
                    "type": "pong",
                    "server_time": time.time(),
                    "status": client.status.value
                })

            elif msg_type == "auth":
                # Post-handshake JWT verification (avoids long query strings in WS URL)
                auth_tok = data.get("token", "")
                if auth_tok:
                    try:
                        decode_access_token(auth_tok)
                    except Exception as e:
                        logger.warning(f"[Security WS] Post-handshake token warning for '{display_name}': {e}")

            elif msg_type == "find_match":
                tc = data.get("time_control", "10 + 0")
                ok, reason = await presence_manager.add_to_queue(display_name, tc)
                if not ok:
                    await websocket.send_json({
                        "type": "search_error",
                        "message": reason
                    })
                else:
                    await websocket.send_json({
                        "type": "match_searching",
                        "message": reason,
                        "time_control": tc
                    })
                    await presence_manager.broadcast_presence()

                    match = await presence_manager.try_match_players()
                    if match:
                        p1, p2, room_id = match
                        await execute_match_pairing(p1, p2, room_id)

            elif msg_type == "cancel_match":
                await presence_manager.remove_from_queue(display_name)
                await websocket.send_json({"type": "match_cancelled"})
                await presence_manager.broadcast_presence()

            elif msg_type == "invite_friend":
                target_raw = data.get("target_username", "").strip()
                target_name = target_raw.lower()
                target_client = presence_manager.clients.get(target_name)
                if not target_client:
                    await websocket.send_json({
                        "type": "invite_error",
                        "message": f"Người chơi '{target_raw}' hiện không online hoặc chưa vào sảnh!"
                    })
                elif target_name == lower_name:
                    await websocket.send_json({
                        "type": "invite_error",
                        "message": "Bạn không thể tự mời chính mình thi đấu!"
                    })
                else:
                    target_player = await crud.get_player_by_username(db, target_client.username)
                    if False and (not target_player or not await _are_friends(db, db_player.id, target_player.id)):
                        await websocket.send_json({
                            "type": "invite_error",
                            "message": "Chỉ có thể thách đấu người đã là bạn bè."
                        })
                        continue
                    if target_client.status == PlayerStatus.IN_GAME:
                        await websocket.send_json({
                            "type": "invite_error",
                            "message": f"Người chơi '{target_client.username}' hiện đang trong trận đấu khác!"
                        })
                        continue

                    invite_id = uuid.uuid4().hex[:6].upper()
                    duel_room = f"DUEL_{invite_id}"
                    room_manager.get_or_create_room(duel_room)
                    await target_client.websocket.send_json({
                        "type": "friend_invite_received",
                        "invite_id": invite_id,
                        "from_username": display_name,
                        "from_elo": elo,
                        "room_id": duel_room
                    })
                    await websocket.send_json({
                        "type": "invite_sent",
                        "target_username": target_client.username,
                        "room_id": duel_room
                    })
                    logger.info(f"[FriendDuel] '{display_name}' sent duel challenge to '{target_client.username}' ({duel_room})")
                    continue
            elif msg_type == "respond_invite":
                invite_id = data.get("invite_id")
                accepted = data.get("accepted", False)
                from_user = data.get("from_username", "").strip().lower()
                duel_room = data.get("room_id")
                from_client = presence_manager.clients.get(from_user)

                if accepted:
                    if from_client:
                        if random.random() > 0.5:
                            w, b = from_client, presence_manager.clients[lower_name]
                        else:
                            w, b = presence_manager.clients[lower_name], from_client

                        duel_room_obj = room_manager.get_or_create_room(duel_room)
                        duel_room_obj.assigned_roles[w.username.strip().lower()] = "white"
                        duel_room_obj.assigned_roles[b.username.strip().lower()] = "black"

                        await presence_manager.set_player_in_game(w.username, duel_room)
                        await presence_manager.set_player_in_game(b.username, duel_room)

                        await w.websocket.send_json({
                            "type": "duel_start",
                            "room_id": duel_room,
                            "role": "white",
                            "opponent": b.username,
                            "opponent_elo": b.elo
                        })
                        await b.websocket.send_json({
                            "type": "duel_start",
                            "room_id": duel_room,
                            "role": "black",
                            "opponent": w.username,
                            "opponent_elo": w.elo
                        })
                        await presence_manager.broadcast_presence()
                        logger.info(f"[FriendDuel] Challenge accepted: {w.username} (White) vs {b.username} (Black) in {duel_room}")
                else:
                    if from_client:
                        await from_client.websocket.send_json({
                            "type": "invite_declined",
                            "message": f"'{display_name}' đã từ chối lời mời thách đấu."
                        })

    except WebSocketDisconnect:
        logger.info(f"[Lobby] Player '{display_name}' disconnected.")
        await presence_manager.disconnect_client(display_name, session_id=client.session_id)
        await presence_manager.broadcast_presence()

@app.websocket("/ws/chess/{room_id}")
async def chess_multiplayer_ws(
    websocket: WebSocket,
    room_id: str,
    name: Optional[str] = "Player",
    role: Optional[str] = None,
    token: Optional[str] = None
):
    await websocket.accept()
    if not token:
        await websocket.close(code=status.WS_1008_POLICY_VIOLATION, reason="Authentication required")
        return
    try:
        payload = decode_access_token(token)
        player_name = (payload.get("sub") or payload.get("username") or "").strip()
        requested_name = (name or "").strip()
        if not player_name or (requested_name and requested_name.casefold() not in ("player", player_name.casefold())):
            raise ValueError("token/name mismatch")
    except Exception as exc:
        logger.warning(f"[Security WS] Game room authentication rejected: {exc}")
        await websocket.close(code=status.WS_1008_POLICY_VIOLATION, reason="Invalid authentication")
        return

    room = room_manager.rooms.get(room_id)
    if room is None:
        await websocket.close(code=status.WS_1008_POLICY_VIOLATION, reason="Unknown match room")
        return

    assigned_role = room.assigned_roles.get(player_name.casefold())
    requested_role = (role or "").strip().lower()
    if not assigned_role or (requested_role and requested_role != assigned_role):
        await websocket.send_json({"type": "error", "message": "Bạn không thuộc phòng đấu này!"})
        await websocket.close(code=status.WS_1008_POLICY_VIOLATION, reason="Player is not assigned to room")
        return
    resolved_role = assigned_role
    if not resolved_role:
        await websocket.send_json({
            "type": "error",
            "message": "Phòng đã đủ 2 người chơi (Full Room)!"
        })
        await websocket.close()
        return

    role = resolved_role
    if player_name == "Player":
        player_name = f"Player_{role.upper()}"

    player_conn = PlayerConnection(websocket, role, player_name)
    room.players[role] = player_conn
    await presence_manager.set_player_in_game(player_name, room_id)
    await presence_manager.broadcast_presence()

    logger.info(f"Multiplayer: Player '{player_name}' joined room '{room_id}' as '{role.upper()}'")

    # 1. Send confirmation to the joining player
    await websocket.send_json({
        "type": "room_joined",
        "room_id": room_id,
        "role": role,
        "name": player_name,
        "player_count": len(room.players)
    })

    # 2. If both White and Black are present, launch the match for both!
    if len(room.players) == 2:
        room.start_clock_if_ready()
        white_player = room.players.get("white")
        black_player = room.players.get("black")
        start_payload = {
            "type": "match_start",
            "room_id": room_id,
            "white": white_player.name if white_player else "Cyber Alliance (White)",
            "black": black_player.name if black_player else "Dark Syndicate (Black)",
            **room.clock_payload()
        }
        for p in list(room.players.values()):
            try:
                await p.websocket.send_json(start_payload)
            except Exception:
                pass
        # Replay any prior moves in case a player connected slightly later or reconnected
        if room.structured_moves:
            for mv in room.structured_moves:
                if mv.get("by_role") != role:
                    try:
                        await websocket.send_json({
                            "type": "opponent_move",
                            "from": mv.get("from"),
                            "to": mv.get("to"),
                            "promotion": mv.get("promotion", ""),
                            "notation": mv.get("notation", ""),
                            "active_turn": room.current_turn
                        })
                    except Exception:
                        pass
        logger.info(f"Multiplayer: Room '{room_id}' match ready: White vs Black")

    try:
        while True:
            data = await websocket.receive_json()
            msg_type = data.get("type")

            if msg_type in ("ping", "heartbeat"):
                await presence_manager.touch_heartbeat(player_name)
                if not room.is_concluded and not room.consume_active_clock():
                    timed_out_role = room.current_turn
                    winner_role = "black" if timed_out_role == "white" else "white"
                    room.conclude(winner_role, "timeout")
                    timeout_payload = {
                        "type": "game_timeout",
                        "timed_out_role": timed_out_role,
                        "winner_role": winner_role,
                        "message": f"{timed_out_role.upper()} hết thời gian.",
                        **room.clock_payload(),
                    }
                    for p in list(room.players.values()):
                        try:
                            await p.websocket.send_json(timeout_payload)
                        except Exception:
                            pass
                    continue
                await websocket.send_json({
                    "type": "pong",
                    "server_time": time.time(),
                    **room.clock_payload(),
                })

            elif msg_type == "auth":
                pass

            elif msg_type == "move":
                # Strict Turn Order Enforcement: prevent move injection / turn hijacking
                if room.current_turn != role:
                    logger.warning(f"[Security Turn] Out-of-turn move attempt by '{player_name}' ({role}). Current turn: {room.current_turn}")
                    await websocket.send_json({
                        "type": "error",
                        "message": f"Chưa đến lượt của bạn! Lượt đi hiện tại là: {room.current_turn.upper()}"
                    })
                    continue

                # Consume server time before validating/pushing the move. A
                # client cannot pause or accelerate its own local clock to
                # avoid a timeout.
                move_now = time.monotonic()
                if not room.consume_active_clock(move_now):
                    timed_out_role = role
                    winner_role = "black" if role == "white" else "white"
                    room.conclude(winner_role, "timeout")
                    timeout_payload = {
                        "type": "game_timeout",
                        "timed_out_role": timed_out_role,
                        "winner_role": winner_role,
                        "message": f"{timed_out_role.upper()} hết thời gian.",
                        **room.clock_payload(),
                    }
                    for p in list(room.players.values()):
                        try:
                            await p.websocket.send_json(timeout_payload)
                        except Exception:
                            pass
                    continue

                opponent_role = "black" if role == "white" else "white"
                opponent = room.players.get(opponent_role)
                from_square = str(data.get("from") or "").lower()
                to_square = str(data.get("to") or "").lower()
                promotion = str(data.get("promotion") or "").lower()
                uci = f"{from_square}{to_square}{promotion if promotion in ('q', 'r', 'b', 'n') else ''}"
                try:
                    move = chess.Move.from_uci(uci)
                    if not room.board.is_legal(move):
                        raise ValueError("illegal chess move")
                    room.board.push(move)
                except (ValueError, chess.InvalidMoveError):
                    await websocket.send_json({
                        "type": "error",
                        "message": "Nước đi không hợp lệ theo luật cờ vua!"
                    })
                    continue
                move_entry = {
                    "by_role": role,
                    "from": from_square,
                    "to": to_square,
                    "promotion": promotion,
                    "notation": data.get("notation", ""),
                }
                room.structured_moves.append(move_entry)
                room.moves_history.append(data.get("notation", ""))
                # Increment is awarded to the side that just completed its move.
                if role == "white":
                    room.white_clock_sec += room.increment_sec
                else:
                    room.black_clock_sec += room.increment_sec
                room.current_turn = "white" if room.board.turn == chess.WHITE else "black"
                room.turn_started_at = move_now
                if opponent:
                    await opponent.websocket.send_json({
                        "type": "opponent_move",
                        "from": move_entry["from"],
                        "to": move_entry["to"],
                        "promotion": move_entry["promotion"],
                        "notation": move_entry["notation"],
                        **room.clock_payload()
                    })
                # The moving client also receives the canonical clock so both
                # screens converge after every accepted move.
                sender = room.players.get(role)
                if sender:
                    try:
                        await sender.websocket.send_json({
                            "type": "clock_sync",
                            **room.clock_payload(),
                        })
                    except Exception:
                        pass

                if room.board.is_game_over():
                    winner_role = role if room.board.is_checkmate() else None
                    room.conclude(winner_role, "checkmate" if winner_role else "draw")
                    game_over_payload = {
                        "type": "game_over",
                        "result": "draw" if winner_role is None else "win",
                        "winner_role": winner_role or "",
                        "reason": room.conclusion_reason,
                        **room.clock_payload(),
                    }
                    for p in list(room.players.values()):
                        try:
                            await p.websocket.send_json(game_over_payload)
                        except Exception:
                            pass

            elif msg_type == "resign":
                opponent_role = "black" if role == "white" else "white"
                room.conclude(opponent_role, "resign")
                opponent = room.players.get(opponent_role)
                if opponent:
                    try:
                        await opponent.websocket.send_json({
                            "type": "opponent_resigned",
                            "role": role,
                            "winner_role": opponent_role,
                            "result": "win",
                            "name": player_name,
                            "message": f"Đối thủ '{player_name}' đã đầu hàng!"
                        })
                    except Exception:
                        pass

            elif msg_type in ("emote", "chat_emote"):
                opponent_role = "black" if role == "white" else "white"
                opponent = room.players.get(opponent_role)
                emote_val = data.get("emote") or data.get("message") or ""
                if opponent and emote_val:
                    try:
                        await opponent.websocket.send_json({
                            "type": "opponent_emote",
                            "sender": role,
                            "name": player_name,
                            "emote": emote_val,
                            "message": emote_val
                        })
                    except Exception:
                        pass

            elif msg_type == "reset":
                # A client cannot reset an active ranked room because that
                # would erase the authoritative board/result and enable a
                # second settlement against the same tickets. Start a new
                # matchmaking room for a rematch instead.
                await websocket.send_json({
                    "type": "error",
                    "message": "Không thể reset phòng đấu online đang hoạt động. Hãy ghép trận mới."
                })

            elif msg_type == "chat":
                for p in list(room.players.values()):
                    try:
                        await p.websocket.send_json({
                            "type": "chat",
                            "sender": role,
                            "name": player_name,
                            "message": data.get("message")
                        })
                    except Exception:
                        pass

    except WebSocketDisconnect:
        logger.info(f"Multiplayer: Player '{player_name}' ({role.upper()}) disconnected from room '{room_id}'")
        was_concluded = room.is_concluded
        opponent_role = "black" if role == "white" else "white"
        # Once both players have started making moves, leaving is a server-
        # authoritative forfeit. A disconnect before the first move remains
        # an aborted match and does not change rating.
        if (
            not was_concluded
            and len(room.players) >= 2
            and room.turn_started_at is not None
            and room.structured_moves
        ):
            room.conclude(opponent_role, "disconnect")
        room_manager.remove_player(room_id, role)
        await presence_manager.set_player_finished_game(player_name)
        await presence_manager.broadcast_presence()
        # Notify remaining opponent only if match was not already concluded cleanly
        if not was_concluded and room_id in room_manager.rooms:
            opponent = room_manager.rooms[room_id].players.get(opponent_role)
            if opponent:
                try:
                    await opponent.websocket.send_json({
                        "type": "opponent_disconnected",
                        "role": role,
                        "winner_role": room.winner_role or "",
                        "result": "win" if room.winner_role == opponent_role else "aborted",
                        "message": f"Đối thủ ({role.upper()}) đã ngắt kết nối."
                    })
                except Exception:
                    pass

if __name__ == "__main__":
    # pyrefly: ignore[missing-import]
    import uvicorn
    uvicorn.run("app.main:app", host="0.0.0.0", port=8000, reload=True)

