"""
Lichess OAuth2 PKCE + Per-Player Board API Proxy Router for AegisMech AR.
- Implements Authorization Code Flow with PKCE (S256) and CSRF state for unregistered public client.
- Sends official AegisMech User-Agent header on 100% of outbound Lichess API requests.
- Encrypts per-player Lichess access tokens at rest using Fernet.
- Never returns raw Lichess access tokens to the Unity client or logs sensitive secrets.
- Enforces Lichess 60-second HTTP 429 rate-limit backoff, HTTP 401 requires_reauth transition,
  and resilient timeout/disconnect handling across all Board API endpoints.
"""

import html
import logging
import secrets
import time
import urllib.parse
import uuid
from datetime import datetime, timedelta, timezone
from typing import Any, Dict, Optional, Tuple

import httpx
from fastapi import APIRouter, Depends, HTTPException, Query, Request, status
from fastapi.responses import HTMLResponse, JSONResponse, StreamingResponse
from sqlalchemy import delete, select, update
from sqlalchemy.ext.asyncio import AsyncSession

from app.config import (
    ALLOWED_ORIGINS,
    LICHESS_CLIENT_ID,
    LICHESS_OAUTH_SCOPES,
    LICHESS_REDIRECT_URI,
    LICHESS_USER_AGENT,
)
from app.database import get_db
from app.models import LichessAccount, LichessOAuthState, Player
from app.schemas import (
    LichessAccountResponse,
    LichessChallengeRequest,
    LichessOAuthStartRequest,
    LichessOAuthStartResponse,
    LichessOAuthStatusResponse,
    LichessSeekRequest,
    LichessVerifyResponse,
)
from app.security import (
    decrypt_lichess_token,
    encrypt_lichess_token,
    generate_pkce_pair,
    get_current_player,
)
from app.rating import DEFAULT_RATING_DEVIATION, DEFAULT_VOLATILITY

logger = logging.getLogger("MechChessLichessOAuth")

router = APIRouter(prefix="/api/lichess", tags=["Lichess OAuth & Board Proxy"])

LICHESS_WEB_BASE = "https://lichess.org"
LICHESS_API_BASE = "https://lichess.org/api"
OAUTH_STATE_TTL_SECONDS = 600
LICHESS_RATE_LIMIT_COOLDOWN_SEC = 60

# Per-player Lichess HTTP 429 cooldown tracker: player_id -> monotonic resume timestamp
_player_rate_limit_until: Dict[uuid.UUID, float] = {}


def _lichess_headers(
    token: Optional[str] = None,
    accept: Optional[str] = "application/json",
) -> Dict[str, str]:
    headers: Dict[str, str] = {"User-Agent": LICHESS_USER_AGENT}
    if accept:
        headers["Accept"] = accept
    if token:
        headers["Authorization"] = f"Bearer {token}"
    return headers


def _safe_json_or_text(resp: httpx.Response, default_ok: bool = False) -> Dict[str, Any]:
    if not resp.text:
        return {"ok": default_ok, "status_code": resp.status_code}
    try:
        parsed = resp.json()
        if isinstance(parsed, dict):
            return parsed
        return {"data": parsed}
    except ValueError:
        return {
            "ok": False,
            "status_code": resp.status_code,
            "body": resp.text[:500],
        }


def _check_player_rate_limit(player_id: uuid.UUID) -> None:
    until = _player_rate_limit_until.get(player_id, 0.0)
    now_mono = time.monotonic()
    if until > now_mono:
        wait_sec = max(1, int(until - now_mono) + 1)
        raise HTTPException(
            status_code=status.HTTP_429_TOO_MANY_REQUESTS,
            detail=f"Lichess đang giới hạn tần suất yêu cầu (HTTP 429). Vui lòng chờ {wait_sec} giây trước khi thử lại.",
            headers={"Retry-After": str(wait_sec)},
        )


def _record_lichess_429(player_id: uuid.UUID, resp: httpx.Response) -> JSONResponse:
    retry_hdr = resp.headers.get("Retry-After", "").strip()
    wait_sec = LICHESS_RATE_LIMIT_COOLDOWN_SEC
    if retry_hdr.isdigit():
        wait_sec = max(LICHESS_RATE_LIMIT_COOLDOWN_SEC, int(retry_hdr))
    _player_rate_limit_until[player_id] = time.monotonic() + wait_sec
    return JSONResponse(
        status_code=status.HTTP_429_TOO_MANY_REQUESTS,
        headers={"Retry-After": str(wait_sec)},
        content={
            "ok": False,
            "rate_limited": True,
            "retry_after": wait_sec,
            "detail": f"Lichess tạm giới hạn yêu cầu (HTTP 429). Hệ thống tạm nghỉ {wait_sec} giây theo quy định của Lichess.",
        },
    )


def _ensure_utc(dt: Optional[datetime]) -> Optional[datetime]:
    if dt is None:
        return None
    if dt.tzinfo is None:
        return dt.replace(tzinfo=timezone.utc)
    return dt.astimezone(timezone.utc)


def _is_trusted_callback_host(host: str) -> bool:
    if not host:
        return False
    hostname = host.split(":")[0].strip().lower()
    if hostname in ("localhost", "127.0.0.1", "testserver", "aegismech-ar.onrender.com"):
        return True
    for orig in ALLOWED_ORIGINS:
        try:
            parsed = urllib.parse.urlparse(orig)
            if parsed.hostname and parsed.hostname.lower() == hostname:
                return True
        except Exception:
            continue
    return False


def _resolve_redirect_uri(request: Request) -> str:
    if LICHESS_REDIRECT_URI:
        return LICHESS_REDIRECT_URI.strip()
    raw_host = request.headers.get("x-forwarded-host") or request.headers.get("host") or request.url.netloc
    raw_proto = request.headers.get("x-forwarded-proto") or request.url.scheme or "https"
    host = raw_host.split(",")[0].strip()
    proto = raw_proto.split(",")[0].strip().lower()
    if proto not in ("http", "https"):
        proto = "https"
    if "onrender.com" in host.lower() or "onrender.com" in str(request.base_url).lower():
        return "https://aegismech-ar.onrender.com/api/lichess/oauth/callback"
    if not _is_trusted_callback_host(host):
        fallback_host = request.url.netloc
        if _is_trusted_callback_host(fallback_host):
            return f"{request.url.scheme}://{fallback_host}/api/lichess/oauth/callback"
        return "https://aegismech-ar.onrender.com/api/lichess/oauth/callback"
    return f"{proto}://{host}/api/lichess/oauth/callback"


def _format_account_response(acc: Optional[LichessAccount]) -> LichessAccountResponse:
    if acc is None:
        return LichessAccountResponse(connected=False, requires_reauth=False, token_status="not_linked")
    is_active = acc.token_status == "active"
    needs_reauth = acc.token_status in ("requires_reauth", "revoked", "error")
    return LichessAccountResponse(
        connected=is_active,
        requires_reauth=needs_reauth,
        lichess_user_id=acc.lichess_user_id,
        lichess_username=acc.lichess_username,
        rapid_rating=acc.rapid_rating,
        blitz_rating=acc.blitz_rating,
        classical_rating=acc.classical_rating,
        scope=acc.scope,
        token_status="requires_reauth" if needs_reauth else acc.token_status,
        linked_at=acc.linked_at.isoformat() if acc.linked_at else None,
    )


def _extract_perfs(profile_json: dict) -> Tuple[int, int, int]:
    perfs = profile_json.get("perfs") or {}
    rapid = int((perfs.get("rapid") or {}).get("rating") or 1500)
    blitz = int((perfs.get("blitz") or {}).get("rating") or 1500)
    classical = int((perfs.get("classical") or {}).get("rating") or 1500)
    return rapid, blitz, classical


def _seed_aegis_rating_from_lichess(player: Player, rapid_rating: int) -> None:
    """Use Lichess Rapid as the unified Aegis starting point once only."""
    stats = player.stats
    if not stats or stats.matches_played != 0 or not stats.is_provisional:
        return
    stats.elo = max(100, min(3000, int(rapid_rating or 1500)))
    stats.highest_elo = max(stats.highest_elo, stats.elo)
    stats.rating_deviation = DEFAULT_RATING_DEVIATION
    stats.volatility = DEFAULT_VOLATILITY


def _render_oauth_result_html(
    success: bool,
    title: str,
    message: str,
    deep_link_url: Optional[str] = None,
) -> str:
    safe_title = html.escape(title)
    safe_message = html.escape(message)
    icon = "✓" if success else "✕"
    accent = "#34d399" if success else "#f87171"
    deep_link_btn = ""
    auto_redirect_js = ""
    if deep_link_url:
        safe_dl = html.escape(deep_link_url, quote=True)
        deep_link_btn = f'<a class="btn" id="dlBtn" style="display:none" href="{safe_dl}">Quay lại AegisMech AR</a>'
        # Only auto-trigger custom scheme deep link on mobile browsers (Android/iOS) so PC/Editor browsers
        # never show an unhandled protocol dialog.
        auto_redirect_js = (
            "<script>"
            "if (/Android|iPhone|iPad|iPod/i.test(navigator.userAgent || '')) {"
            "  var b = document.getElementById('dlBtn'); if (b) b.style.display = 'inline-block';"
            f"  setTimeout(function(){{ window.location.href = {safe_dl!r}; }}, 600);"
            "}"
            "</script>"
        )

    return f"""<!DOCTYPE html>
<html lang="vi">
<head>
    <meta charset="UTF-8">
    <meta name="viewport" content="width=device-width, initial-scale=1.0">
    <title>{safe_title} - AegisMech AR</title>
    <style>
        body {{
            margin: 0; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif;
            background: radial-gradient(circle at top, #132238, #070d16);
            color: #f8fafc; min-height: 100vh; display: flex; align-items: center; justify-content: center;
        }}
        .card {{
            max-width: 440px; width: 90%; background: rgba(15, 23, 42, 0.92);
            border: 1px solid {accent}; border-radius: 18px; padding: 32px 26px; text-align: center;
            box-shadow: 0 20px 50px rgba(0,0,0,0.5);
        }}
        .icon {{
            width: 64px; height: 64px; border-radius: 50%; margin: 0 auto 18px;
            display: flex; align-items: center; justify-content: center;
            font-size: 30px; font-weight: 700; color: {accent};
            border: 2px solid {accent}; background: rgba(255,255,255,0.04);
        }}
        h1 {{ font-size: 22px; margin: 0 0 12px; color: {accent}; }}
        p {{ font-size: 15px; line-height: 1.55; color: #cbd5e1; margin: 0 0 22px; }}
        .btn {{
            display: inline-block; padding: 12px 22px; border-radius: 10px;
            background: #f59e0b; color: #111827; font-weight: 700; text-decoration: none;
        }}
        .hint {{ font-size: 13px; color: #94a3b8; margin-top: 14px; }}
    </style>
</head>
<body>
    <div class="card">
        <div class="icon">{icon}</div>
        <h1>{safe_title}</h1>
        <p>{safe_message}</p>
        {deep_link_btn}
        <div class="hint">Bạn có thể đóng tab trình duyệt này và quay lại cửa sổ game AegisMech AR (hệ thống tự động đồng bộ).</div>
    </div>
    {auto_redirect_js}
</body>
</html>"""


async def _get_active_player_lichess(
    player: Player, db: AsyncSession
) -> Tuple[LichessAccount, str]:
    _check_player_rate_limit(player.id)
    res = await db.execute(select(LichessAccount).where(LichessAccount.player_id == player.id))
    acc = res.scalars().first()
    if not acc:
        raise HTTPException(
            status_code=status.HTTP_403_FORBIDDEN,
            detail="Tài khoản chưa liên kết Lichess. Vui lòng liên kết Lichess qua OAuth2!"
        )
    if acc.token_status != "active":
        acc.token_status = "requires_reauth"
        await db.commit()
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail="Quyền truy cập Lichess đã bị thu hồi (requires_reauth). Vui lòng liên kết lại Lichess!"
        )
    token = decrypt_lichess_token(acc.encrypted_access_token)
    if not token:
        acc.token_status = "requires_reauth"
        await db.commit()
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail="Không thể xác thực Lichess token (requires_reauth). Vui lòng liên kết lại Lichess!"
        )
    return acc, token


# ---------------------------------------------------------------------------
# 1. OAuth2 PKCE Endpoints
# ---------------------------------------------------------------------------
@router.post("/oauth/start", response_model=LichessOAuthStartResponse)
async def lichess_oauth_start(
    request: Request,
    payload: Optional[LichessOAuthStartRequest] = None,
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    if not LICHESS_CLIENT_ID:
        raise HTTPException(
            status_code=status.HTTP_503_SERVICE_UNAVAILABLE,
            detail="Máy chủ chưa cấu hình LICHESS_CLIENT_ID."
        )

    now = datetime.now(timezone.utc)
    await db.execute(delete(LichessOAuthState).where(LichessOAuthState.expires_at < now))

    state = secrets.token_urlsafe(32)
    code_verifier, code_challenge = generate_pkce_pair()
    redirect_uri = _resolve_redirect_uri(request)
    deep_link = (payload.deep_link_uri or "").strip() if payload else ""
    if deep_link and not deep_link.startswith("aegismech://lichess-callback"):
        deep_link = ""

    oauth_state = LichessOAuthState(
        state=state,
        player_id=player.id,
        code_verifier=code_verifier,
        redirect_uri=redirect_uri,
        deep_link_uri=deep_link or None,
        status="pending",
        expires_at=now + timedelta(seconds=OAUTH_STATE_TTL_SECONDS),
    )
    db.add(oauth_state)
    await db.commit()

    query = urllib.parse.urlencode({
        "response_type": "code",
        "client_id": LICHESS_CLIENT_ID,
        "redirect_uri": redirect_uri,
        "scope": LICHESS_OAUTH_SCOPES,
        "code_challenge_method": "S256",
        "code_challenge": code_challenge,
        "state": state,
    })
    authorize_url = f"{LICHESS_WEB_BASE}/oauth?{query}"

    return LichessOAuthStartResponse(
        success=True,
        authorize_url=authorize_url,
        signup_url=f"{LICHESS_WEB_BASE}/signup",
        state=state,
        expires_in=OAUTH_STATE_TTL_SECONDS,
    )


@router.get("/oauth/callback", response_class=HTMLResponse)
async def lichess_oauth_callback(
    code: Optional[str] = None,
    state: Optional[str] = None,
    error: Optional[str] = None,
    error_description: Optional[str] = None,
    db: AsyncSession = Depends(get_db),
):
    if not state:
        return HTMLResponse(
            content=_render_oauth_result_html(False, "Thiếu tham số State", "Phiên xác thực Lichess không hợp lệ."),
            status_code=400,
        )

    res = await db.execute(select(LichessOAuthState).where(LichessOAuthState.state == state))
    oauth_state = res.scalars().first()
    if not oauth_state:
        return HTMLResponse(
            content=_render_oauth_result_html(False, "Phiên không tồn tại", "Yêu cầu liên kết Lichess đã hết hạn hoặc không hợp lệ."),
            status_code=400,
        )

    def _build_dl(status_val: str) -> Optional[str]:
        if not oauth_state.deep_link_uri:
            return None
        sep = "&" if "?" in oauth_state.deep_link_uri else "?"
        return f"{oauth_state.deep_link_uri}{sep}status={status_val}&state={urllib.parse.quote(state)}"

    if oauth_state.status != "pending":
        if oauth_state.status == "exchanging":
            return HTMLResponse(
                content=_render_oauth_result_html(
                    True,
                    "Đang Xử Lý Liên Kết...",
                    "Phiên liên kết Lichess đang được hoàn tất. Vui lòng quay lại ứng dụng AegisMech AR.",
                    _build_dl("pending"),
                )
            )
        ok = oauth_state.status == "completed"
        msg = "Liên kết tài khoản Lichess đã được xử lý trước đó." if ok else (oauth_state.error_message or "Phiên xác thực đã kết thúc.")
        return HTMLResponse(
            content=_render_oauth_result_html(
                ok,
                "Đã Liên Kết Lichess" if ok else "Liên Kết Không Thành Công",
                msg,
                _build_dl(oauth_state.status),
            )
        )

    now = datetime.now(timezone.utc)
    expires_at = _ensure_utc(oauth_state.expires_at)
    if expires_at and expires_at < now:
        oauth_state.status = "expired"
        oauth_state.error_message = "Phiên OAuth đã hết hạn. Vui lòng thử lại trong game."
        await db.commit()
        return HTMLResponse(
            content=_render_oauth_result_html(False, "Phiên Đã Hết Hạn", oauth_state.error_message, _build_dl("expired")),
            status_code=400,
        )

    if error or not code:
        is_cancel = (error == "access_denied")
        oauth_state.status = "cancelled" if is_cancel else "failed"
        oauth_state.error_message = (
            "Bạn đã hủy cấp quyền Lichess. Tài khoản AegisMech của bạn vẫn được giữ nguyên và có thể liên kết lại sau."
            if is_cancel
            else (error_description or error or "Không nhận được mã xác thực từ Lichess.")
        )
        await db.commit()
        return HTMLResponse(
            content=_render_oauth_result_html(
                False,
                "Đã Hủy Liên Kết" if is_cancel else "Liên Kết Thất Bại",
                oauth_state.error_message,
                _build_dl(oauth_state.status),
            )
        )

    # Atomically claim state to prevent concurrent duplicate browser callbacks from double-spending `code`
    claim_res = await db.execute(
        update(LichessOAuthState)
        .where(LichessOAuthState.state == state, LichessOAuthState.status == "pending")
        .values(status="exchanging")
    )
    await db.commit()
    if (claim_res.rowcount or 0) == 0:
        return HTMLResponse(
            content=_render_oauth_result_html(
                True,
                "Đang Xử Lý Liên Kết...",
                "Phiên liên kết Lichess đang được hoàn tất. Vui lòng quay lại ứng dụng AegisMech AR.",
                _build_dl("pending"),
            )
        )

    # Re-fetch managed instance after commit
    res = await db.execute(select(LichessOAuthState).where(LichessOAuthState.state == state))
    oauth_state = res.scalars().first()
    if not oauth_state:
        return HTMLResponse(
            content=_render_oauth_result_html(False, "Phiên không tồn tại", "Phiên xác thực đã đóng."),
            status_code=400,
        )

    try:
        async with httpx.AsyncClient(timeout=12.0) as client:
            token_resp = await client.post(
                f"{LICHESS_API_BASE}/token",
                data={
                    "grant_type": "authorization_code",
                    "code": code,
                    "code_verifier": oauth_state.code_verifier,
                    "redirect_uri": oauth_state.redirect_uri,
                    "client_id": LICHESS_CLIENT_ID,
                },
                headers=_lichess_headers(),
            )
            if token_resp.status_code == 429:
                _record_lichess_429(oauth_state.player_id, token_resp)
                oauth_state.status = "failed"
                oauth_state.error_message = "Lichess đang tạm giới hạn yêu cầu (HTTP 429). Vui lòng chờ 1 phút rồi thử lại."
                await db.commit()
                return HTMLResponse(
                    content=_render_oauth_result_html(False, "Tạm Giới Hạn Yêu Cầu (429)", oauth_state.error_message, _build_dl("failed")),
                    status_code=429,
                )
            if token_resp.status_code != 200:
                oauth_state.status = "failed"
                oauth_state.error_message = f"Lichess từ chối đổi mã xác thực (HTTP {token_resp.status_code})."
                await db.commit()
                return HTMLResponse(
                    content=_render_oauth_result_html(False, "Lỗi Xác Thực Lichess", oauth_state.error_message, _build_dl("failed")),
                    status_code=400,
                )

            token_json = _safe_json_or_text(token_resp)
            access_token = (token_json.get("access_token") or "").strip()
            expires_in = token_json.get("expires_in")
            if not access_token:
                oauth_state.status = "failed"
                oauth_state.error_message = "Lichess không trả về access token hợp lệ."
                await db.commit()
                return HTMLResponse(
                    content=_render_oauth_result_html(False, "Lỗi Token", oauth_state.error_message, _build_dl("failed")),
                    status_code=400,
                )

            acc_resp = await client.get(
                f"{LICHESS_API_BASE}/account",
                headers=_lichess_headers(token=access_token),
            )
            if acc_resp.status_code == 429:
                _record_lichess_429(oauth_state.player_id, acc_resp)
                oauth_state.status = "failed"
                oauth_state.error_message = "Lichess đang tạm giới hạn yêu cầu (HTTP 429). Vui lòng chờ 1 phút rồi thử lại."
                await db.commit()
                return HTMLResponse(
                    content=_render_oauth_result_html(False, "Tạm Giới Hạn Yêu Cầu (429)", oauth_state.error_message, _build_dl("failed")),
                    status_code=429,
                )
            if acc_resp.status_code != 200:
                oauth_state.status = "failed"
                oauth_state.error_message = f"Không thể lấy thông tin tài khoản Lichess (HTTP {acc_resp.status_code})."
                await db.commit()
                return HTMLResponse(
                    content=_render_oauth_result_html(False, "Lỗi Hồ Sơ Lichess", oauth_state.error_message, _build_dl("failed")),
                    status_code=400,
                )

            profile = _safe_json_or_text(acc_resp)
            lichess_user_id = (profile.get("id") or "").strip().lower()
            lichess_username = (profile.get("username") or lichess_user_id).strip()
            if not lichess_user_id:
                oauth_state.status = "failed"
                oauth_state.error_message = "Hồ sơ Lichess không có ID hợp lệ."
                await db.commit()
                return HTMLResponse(
                    content=_render_oauth_result_html(False, "Lỗi Hồ Sơ", oauth_state.error_message, _build_dl("failed")),
                    status_code=400,
                )

            existing_by_lichess = await db.execute(
                select(LichessAccount).where(LichessAccount.lichess_user_id == lichess_user_id)
            )
            other_acc = existing_by_lichess.scalars().first()
            if other_acc and other_acc.player_id != oauth_state.player_id:
                oauth_state.status = "failed"
                oauth_state.error_message = f"Tài khoản Lichess '{lichess_username}' đã được liên kết với một tài khoản AegisMech khác."
                await db.commit()
                return HTMLResponse(
                    content=_render_oauth_result_html(False, "Tài Khoản Đã Được Liên Kết", oauth_state.error_message, _build_dl("failed")),
                    status_code=409,
                )

            rapid, blitz, classical = _extract_perfs(profile)
            encrypted_tok = encrypt_lichess_token(access_token)
            token_expires_at = now + timedelta(seconds=int(expires_in)) if expires_in else None

            existing_by_player = await db.execute(
                select(LichessAccount).where(LichessAccount.player_id == oauth_state.player_id)
            )
            player_acc = existing_by_player.scalars().first()
            if player_acc:
                player_acc.lichess_user_id = lichess_user_id
                player_acc.lichess_username = lichess_username
                player_acc.encrypted_access_token = encrypted_tok
                player_acc.scope = LICHESS_OAUTH_SCOPES
                player_acc.token_status = "active"
                player_acc.rapid_rating = rapid
                player_acc.blitz_rating = blitz
                player_acc.classical_rating = classical
                player_acc.linked_at = now
                player_acc.expires_at = token_expires_at
            else:
                player_acc = LichessAccount(
                    player_id=oauth_state.player_id,
                    lichess_user_id=lichess_user_id,
                    lichess_username=lichess_username,
                    encrypted_access_token=encrypted_tok,
                    scope=LICHESS_OAUTH_SCOPES,
                    token_status="active",
                    rapid_rating=rapid,
                    blitz_rating=blitz,
                    classical_rating=classical,
                    linked_at=now,
                    expires_at=token_expires_at,
                )
                db.add(player_acc)

            oauth_state.status = "completed"
            oauth_state.error_message = None
            await db.commit()

            logger.info(f"[LichessOAuth] Linked Lichess '{lichess_username}' to player_id={oauth_state.player_id}")
            return HTMLResponse(
                content=_render_oauth_result_html(
                    True,
                    "Liên Kết Lichess Thành Công!",
                    f"Đã liên kết tài khoản Lichess '{lichess_username}' (Rapid {rapid} / Blitz {blitz} / Classical {classical}) với AegisMech AR.",
                    _build_dl("completed"),
                )
            )
    except httpx.TimeoutException:
        oauth_state.status = "failed"
        oauth_state.error_message = "Kết nối tới Lichess.org bị quá thời gian. Vui lòng thử lại."
        await db.commit()
        return HTMLResponse(
            content=_render_oauth_result_html(False, "Quá Thời Gian", oauth_state.error_message, _build_dl("failed")),
            status_code=504,
        )
    except httpx.RequestError:
        oauth_state.status = "failed"
        oauth_state.error_message = "Mất kết nối mạng tới Lichess.org. Vui lòng kiểm tra mạng và thử lại."
        await db.commit()
        return HTMLResponse(
            content=_render_oauth_result_html(False, "Lỗi Kết Nối Mạng", oauth_state.error_message, _build_dl("failed")),
            status_code=502,
        )
    except Exception as ex:
        logger.warning(f"[LichessOAuth] Callback error: {type(ex).__name__}")
        oauth_state.status = "failed"
        oauth_state.error_message = "Đã xảy ra lỗi khi liên kết Lichess. Vui lòng thử lại."
        await db.commit()
        return HTMLResponse(
            content=_render_oauth_result_html(False, "Lỗi Hệ Thống", oauth_state.error_message, _build_dl("failed")),
            status_code=500,
        )


@router.get("/oauth/status", response_model=LichessOAuthStatusResponse)
async def lichess_oauth_status(
    state: str = Query(..., min_length=8),
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    res = await db.execute(
        select(LichessOAuthState).where(
            LichessOAuthState.state == state,
            LichessOAuthState.player_id == player.id,
        )
    )
    oauth_state = res.scalars().first()
    if not oauth_state:
        return LichessOAuthStatusResponse(status="expired", message="Phiên OAuth không tồn tại hoặc đã hết hạn.")

    now = datetime.now(timezone.utc)
    expires_at = _ensure_utc(oauth_state.expires_at)
    if oauth_state.status == "pending" and expires_at and expires_at < now:
        oauth_state.status = "expired"
        oauth_state.error_message = "Phiên OAuth đã hết hạn."
        await db.commit()

    public_status = "pending" if oauth_state.status == "exchanging" else oauth_state.status
    acc_resp = None
    if public_status == "completed":
        acc_res = await db.execute(select(LichessAccount).where(LichessAccount.player_id == player.id))
        acc_resp = _format_account_response(acc_res.scalars().first())

    return LichessOAuthStatusResponse(
        status=public_status,
        message=oauth_state.error_message,
        account=acc_resp,
    )


@router.get("/account", response_model=LichessAccountResponse)
async def get_lichess_account(
    refresh: bool = Query(False),
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    res = await db.execute(select(LichessAccount).where(LichessAccount.player_id == player.id))
    acc = res.scalars().first()
    if not acc:
        return LichessAccountResponse(connected=False, requires_reauth=False, token_status="not_linked")

    if refresh and acc.token_status == "active" and _player_rate_limit_until.get(player.id, 0.0) <= time.monotonic():
        token = decrypt_lichess_token(acc.encrypted_access_token)
        if not token:
            acc.token_status = "requires_reauth"
            await db.commit()
        else:
            try:
                async with httpx.AsyncClient(timeout=8.0) as client:
                    r = await client.get(
                        f"{LICHESS_API_BASE}/account",
                        headers=_lichess_headers(token=token),
                    )
                    if r.status_code == 200:
                        profile = _safe_json_or_text(r)
                        acc.lichess_username = (profile.get("username") or acc.lichess_username).strip()
                        rapid, blitz, classical = _extract_perfs(profile)
                        acc.rapid_rating = rapid
                        acc.blitz_rating = blitz
                        acc.classical_rating = classical
                        acc.token_status = "active"
                        await db.commit()
                    elif r.status_code == 401:
                        acc.token_status = "requires_reauth"
                        await db.commit()
                    elif r.status_code == 429:
                        _record_lichess_429(player.id, r)
            except Exception:
                pass

    _seed_aegis_rating_from_lichess(player, acc.rapid_rating)
    await db.commit()
    return _format_account_response(acc)


@router.post("/oauth/verify", response_model=LichessVerifyResponse)
@router.post("/sync", response_model=LichessVerifyResponse)
async def lichess_verify_and_sync(
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    """
    Verifies the player's stored Lichess OAuth2 token against GET https://lichess.org/api/account
    and syncs Rapid/Blitz/Classical ratings.
    Lichess does not issue refresh tokens; if a token is revoked (401), transitions token_status
    to 'requires_reauth' and instructs the client to prompt OAuth re-linking.
    """
    _check_player_rate_limit(player.id)
    res = await db.execute(select(LichessAccount).where(LichessAccount.player_id == player.id))
    acc = res.scalars().first()
    if not acc:
        return LichessVerifyResponse(
            success=False,
            requires_reauth=True,
            message="Chưa liên kết tài khoản Lichess.",
            account=LichessAccountResponse(connected=False, requires_reauth=False, token_status="not_linked"),
        )

    token = decrypt_lichess_token(acc.encrypted_access_token)
    if not token:
        acc.token_status = "requires_reauth"
        await db.commit()
        return LichessVerifyResponse(
            success=False,
            requires_reauth=True,
            message="Token không hợp lệ (requires_reauth), vui lòng liên kết lại Lichess.",
            account=_format_account_response(acc),
        )

    try:
        async with httpx.AsyncClient(timeout=10.0) as client:
            r = await client.get(
                f"{LICHESS_API_BASE}/account",
                headers=_lichess_headers(token=token),
            )
            if r.status_code == 200:
                profile = _safe_json_or_text(r)
                acc.lichess_username = (profile.get("username") or acc.lichess_username).strip()
                rapid, blitz, classical = _extract_perfs(profile)
                acc.rapid_rating = rapid
                acc.blitz_rating = blitz
                acc.classical_rating = classical
                acc.token_status = "active"
                _seed_aegis_rating_from_lichess(player, rapid)
                await db.commit()
                return LichessVerifyResponse(
                    success=True,
                    requires_reauth=False,
                    message="Đã xác minh token và đồng bộ hồ sơ Lichess.",
                    account=_format_account_response(acc),
                )
            if r.status_code == 401:
                acc.token_status = "requires_reauth"
                await db.commit()
                return LichessVerifyResponse(
                    success=False,
                    requires_reauth=True,
                    message="Quyền truy cập Lichess đã bị thu hồi (requires_reauth). Vui lòng liên kết lại!",
                    account=_format_account_response(acc),
                )
            if r.status_code == 429:
                _record_lichess_429(player.id, r)
                raise HTTPException(
                    status_code=status.HTTP_429_TOO_MANY_REQUESTS,
                    detail="Lichess tạm giới hạn yêu cầu (HTTP 429). Vui lòng chờ 60 giây.",
                    headers={"Retry-After": "60"},
                )
            return LichessVerifyResponse(
                success=False,
                requires_reauth=False,
                message=f"Lichess trả về mã {r.status_code}.",
                account=_format_account_response(acc),
            )
    except HTTPException:
        raise
    except httpx.TimeoutException:
        return LichessVerifyResponse(
            success=False,
            requires_reauth=False,
            message="Kết nối Lichess quá thời gian.",
            account=_format_account_response(acc),
        )
    except httpx.RequestError:
        return LichessVerifyResponse(
            success=False,
            requires_reauth=False,
            message="Không thể kết nối tới máy chủ Lichess.",
            account=_format_account_response(acc),
        )


@router.delete("/account")
async def unlink_lichess_account(
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    res = await db.execute(select(LichessAccount).where(LichessAccount.player_id == player.id))
    acc = res.scalars().first()
    if not acc:
        return {"success": True, "message": "Tài khoản chưa liên kết Lichess."}

    token = decrypt_lichess_token(acc.encrypted_access_token)
    if token:
        try:
            async with httpx.AsyncClient(timeout=5.0) as client:
                await client.delete(
                    f"{LICHESS_API_BASE}/token",
                    headers=_lichess_headers(token=token, accept=None),
                )
        except Exception:
            pass

    await db.delete(acc)
    await db.commit()
    return {"success": True, "message": "Đã hủy liên kết tài khoản Lichess."}


# ---------------------------------------------------------------------------
# 2. Per-Player Authenticated Lichess Board API Proxy
# ---------------------------------------------------------------------------
@router.post("/seek")
async def lichess_seek_match(
    req: LichessSeekRequest,
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    acc, token = await _get_active_player_lichess(player, db)

    safe_minutes = max(8, req.time)
    safe_inc = max(0, req.increment)
    estimated_total_sec = safe_minutes * 60 + safe_inc * 40
    if estimated_total_sec >= 1500:
        lichess_rating = acc.classical_rating
    elif estimated_total_sec >= 480:
        lichess_rating = acc.rapid_rating
    else:
        lichess_rating = acc.blitz_rating

    # Lichess uses its own rating pools. Aegis Elo starts at 400 and is unrelated
    # to the player's Lichess strength, so using it here stranded new players in
    # an almost-empty 400-650 seek range. Always seek around the linked account's
    # rating for the selected time control.
    base_rating = max(400, min(3000, int(lichess_rating)))

    form_data = {
        "time": str(safe_minutes),
        "increment": str(safe_inc),
        "rated": "true" if req.rated else "false",
    }
    if req.use_rating_range and base_rating > 0:
        # Start wide enough to match the active Lichess pool. The client may
        # request a narrower range, but never reduce this initial global seek
        # below +/-400.
        spread = min(500, max(400, int(req.rating_spread)))
        low = max(400, base_rating - spread)
        min_upper = low + 250 if base_rating < 550 else low + 200
        high = min(3000, max(min_upper, base_rating + spread))
        form_data["ratingRange"] = f"{low}-{high}"

    used_casual_fallback = False
    try:
        async with httpx.AsyncClient(timeout=125.0) as client:
            r = await client.post(
                f"{LICHESS_API_BASE}/board/seek",
                data=form_data,
                headers=_lichess_headers(token=token, accept=None),
            )
            # If Lichess rejects a rated seek whose ratingRange sits outside the Lichess account's
            # own Glicko rating (e.g. 800 Aegis Elo vs 1500 provisional Lichess account), retry
            # the exact same Elo-matched ratingRange as a casual seek so the opponent stays Elo-matched.
            if r.status_code == 400 and form_data["rated"] == "true" and "ratingRange" in form_data:
                logger.info(
                    f"[LichessSeek] Rated seek rejected (400) for target Elo {base_rating} "
                    f"(range={form_data['ratingRange']}, lichess_rating={lichess_rating}); "
                    f"retrying with casual seek keeping ratingRange."
                )
                casual_form = dict(form_data)
                casual_form["rated"] = "false"
                r = await client.post(
                    f"{LICHESS_API_BASE}/board/seek",
                    data=casual_form,
                    headers=_lichess_headers(token=token, accept=None),
                )
                used_casual_fallback = True
                form_data = casual_form

            if r.status_code == 401:
                acc.token_status = "requires_reauth"
                await db.commit()
            elif r.status_code == 429:
                return _record_lichess_429(player.id, r)
            return JSONResponse(
                status_code=r.status_code,
                content={
                    "ok": r.status_code == 200,
                    "requires_reauth": r.status_code == 401,
                    "status_code": r.status_code,
                    "body": r.text,
                    "used_rating": base_rating,
                    "lichess_rating": lichess_rating,
                    "rating_range": form_data.get("ratingRange", ""),
                    "used_casual_fallback": used_casual_fallback,
                },
            )
    except httpx.TimeoutException:
        return JSONResponse(status_code=504, content={"ok": False, "body": "Seek timeout"})
    except httpx.RequestError:
        return JSONResponse(status_code=502, content={"ok": False, "body": "Network connection to Lichess lost"})


@router.get("/playing")
async def lichess_account_playing(
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    acc, token = await _get_active_player_lichess(player, db)
    try:
        async with httpx.AsyncClient(timeout=8.0) as client:
            r = await client.get(
                f"{LICHESS_API_BASE}/account/playing",
                headers=_lichess_headers(token=token),
            )
            if r.status_code == 401:
                acc.token_status = "requires_reauth"
                await db.commit()
                raise HTTPException(
                    status_code=401,
                    detail="Quyền truy cập Lichess đã bị thu hồi (requires_reauth). Vui lòng liên kết lại!",
                )
            if r.status_code == 429:
                return _record_lichess_429(player.id, r)
            return JSONResponse(status_code=r.status_code, content=_safe_json_or_text(r))
    except HTTPException:
        raise
    except httpx.TimeoutException:
        return JSONResponse(status_code=504, content={"ok": False, "detail": "Kết nối Lichess quá thời gian."})
    except httpx.RequestError:
        return JSONResponse(status_code=502, content={"ok": False, "detail": "Mất kết nối tới Lichess."})


@router.post("/challenge/ai")
async def lichess_challenge_ai(
    req: LichessChallengeRequest,
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    acc, token = await _get_active_player_lichess(player, db)
    try:
        async with httpx.AsyncClient(timeout=12.0) as client:
            r = await client.post(
                f"{LICHESS_API_BASE}/challenge/ai",
                data={
                    "level": str(req.ai_level),
                    "clock.limit": str(max(1, req.time) * 60),
                    "clock.increment": str(max(0, req.increment)),
                },
                headers=_lichess_headers(token=token),
            )
            if r.status_code == 401:
                acc.token_status = "requires_reauth"
                await db.commit()
            elif r.status_code == 429:
                return _record_lichess_429(player.id, r)
            return JSONResponse(status_code=r.status_code, content=_safe_json_or_text(r))
    except httpx.TimeoutException:
        return JSONResponse(status_code=504, content={"ok": False, "detail": "Tạo trận Lichess AI quá thời gian."})
    except httpx.RequestError:
        return JSONResponse(status_code=502, content={"ok": False, "detail": "Mất kết nối tới Lichess."})


@router.post("/challenge/{target_username}")
async def lichess_challenge_user(
    target_username: str,
    req: LichessChallengeRequest,
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    acc, token = await _get_active_player_lichess(player, db)
    safe_target = urllib.parse.quote(target_username.strip(), safe="")
    try:
        async with httpx.AsyncClient(timeout=15.0) as client:
            r = await client.post(
                f"{LICHESS_API_BASE}/challenge/{safe_target}",
                data={
                    "rated": "true" if req.rated else "false",
                    "clock.limit": str(max(10, req.time) * 60),
                    "clock.increment": str(max(0, req.increment)),
                    "keepAliveStream": "false",
                },
                headers=_lichess_headers(token=token),
            )
            if r.status_code == 401:
                acc.token_status = "requires_reauth"
                await db.commit()
            elif r.status_code == 429:
                return _record_lichess_429(player.id, r)
            return JSONResponse(status_code=r.status_code, content=_safe_json_or_text(r))
    except httpx.TimeoutException:
        return JSONResponse(status_code=504, content={"ok": False, "detail": "Gửi lời mời Lichess quá thời gian."})
    except httpx.RequestError:
        return JSONResponse(status_code=502, content={"ok": False, "detail": "Mất kết nối tới Lichess."})


@router.get("/game/{game_id}/stream")
async def lichess_stream_game(
    game_id: str,
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    acc, token = await _get_active_player_lichess(player, db)
    safe_gid = urllib.parse.quote(game_id.strip(), safe="")
    url = f"{LICHESS_API_BASE}/board/game/stream/{safe_gid}"

    client = httpx.AsyncClient(timeout=httpx.Timeout(connect=10.0, read=None, write=10.0, pool=10.0))
    stream_ctx = client.stream("GET", url, headers=_lichess_headers(token=token, accept="application/x-ndjson"))
    try:
        resp = await stream_ctx.__aenter__()
    except httpx.TimeoutException:
        await client.aclose()
        return JSONResponse(status_code=504, content={"ok": False, "detail": "Kết nối luồng trận đấu Lichess quá thời gian."})
    except httpx.RequestError:
        await client.aclose()
        return JSONResponse(status_code=502, content={"ok": False, "detail": "Không thể kết nối luồng trận đấu Lichess."})

    if resp.status_code != 200:
        try:
            body_bytes = await resp.aread()
            body_text = body_bytes.decode("utf-8", errors="replace")[:500]
            if resp.status_code == 401:
                acc.token_status = "requires_reauth"
                await db.commit()
                return JSONResponse(
                    status_code=401,
                    content={"ok": False, "requires_reauth": True, "detail": "Quyền truy cập Lichess đã bị thu hồi (requires_reauth)."},
                )
            if resp.status_code == 429:
                return _record_lichess_429(player.id, resp)
            return JSONResponse(status_code=resp.status_code, content={"ok": False, "body": body_text})
        finally:
            await stream_ctx.__aexit__(None, None, None)
            await client.aclose()

    async def event_generator():
        try:
            async for line in resp.aiter_lines():
                if line:
                    yield (line + "\n").encode("utf-8")
        except (httpx.TimeoutException, httpx.RequestError):
            logger.warning(f"[LichessStream] Upstream stream disconnected for game_id={safe_gid}")
        finally:
            await stream_ctx.__aexit__(None, None, None)
            await client.aclose()

    return StreamingResponse(event_generator(), media_type="application/x-ndjson")


@router.post("/game/{game_id}/move/{uci_move}")
async def lichess_make_move(
    game_id: str,
    uci_move: str,
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    acc, token = await _get_active_player_lichess(player, db)
    safe_gid = urllib.parse.quote(game_id.strip(), safe="")
    safe_move = urllib.parse.quote(uci_move.strip(), safe="")
    try:
        async with httpx.AsyncClient(timeout=8.0) as client:
            r = await client.post(
                f"{LICHESS_API_BASE}/board/game/{safe_gid}/move/{safe_move}",
                headers=_lichess_headers(token=token),
            )
            if r.status_code == 401:
                acc.token_status = "requires_reauth"
                await db.commit()
            elif r.status_code == 429:
                return _record_lichess_429(player.id, r)
            return JSONResponse(status_code=r.status_code, content=_safe_json_or_text(r, default_ok=r.status_code == 200))
    except httpx.TimeoutException:
        return JSONResponse(status_code=504, content={"ok": False, "detail": "Gửi nước đi tới Lichess quá thời gian."})
    except httpx.RequestError:
        return JSONResponse(status_code=502, content={"ok": False, "detail": "Mất kết nối tới Lichess khi gửi nước đi."})


@router.post("/game/{game_id}/resign")
async def lichess_resign_game(
    game_id: str,
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    acc, token = await _get_active_player_lichess(player, db)
    safe_gid = urllib.parse.quote(game_id.strip(), safe="")
    try:
        async with httpx.AsyncClient(timeout=8.0) as client:
            r = await client.post(
                f"{LICHESS_API_BASE}/board/game/{safe_gid}/resign",
                headers=_lichess_headers(token=token),
            )
            if r.status_code == 401:
                acc.token_status = "requires_reauth"
                await db.commit()
            elif r.status_code == 429:
                return _record_lichess_429(player.id, r)
            return JSONResponse(status_code=r.status_code, content=_safe_json_or_text(r, default_ok=r.status_code == 200))
    except httpx.TimeoutException:
        return JSONResponse(status_code=504, content={"ok": False, "detail": "Gửi yêu cầu đầu hàng quá thời gian."})
    except httpx.RequestError:
        return JSONResponse(status_code=502, content={"ok": False, "detail": "Mất kết nối tới Lichess khi đầu hàng."})


@router.post("/game/{game_id}/abort")
async def lichess_abort_game(
    game_id: str,
    player: Player = Depends(get_current_player),
    db: AsyncSession = Depends(get_db),
):
    acc, token = await _get_active_player_lichess(player, db)
    safe_gid = urllib.parse.quote(game_id.strip(), safe="")
    try:
        async with httpx.AsyncClient(timeout=8.0) as client:
            r = await client.post(
                f"{LICHESS_API_BASE}/board/game/{safe_gid}/abort",
                headers=_lichess_headers(token=token),
            )
            if r.status_code == 401:
                acc.token_status = "requires_reauth"
                await db.commit()
            elif r.status_code == 429:
                return _record_lichess_429(player.id, r)
            return JSONResponse(status_code=r.status_code, content=_safe_json_or_text(r, default_ok=r.status_code == 200))
    except httpx.TimeoutException:
        return JSONResponse(status_code=504, content={"ok": False, "detail": "Hủy trận Lichess quá thời gian."})
    except httpx.RequestError:
        return JSONResponse(status_code=502, content={"ok": False, "detail": "Mất kết nối tới Lichess khi hủy trận."})
