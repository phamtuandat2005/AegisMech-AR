"""
CRUD Operations & Game Logic for 3D Mech AR Chess.
Handles Player Profile, Secure Match Results, Elo Rating Transitions, and Leaderboards.
"""

import re
import uuid
import json
from datetime import datetime, timezone
from typing import Optional, Tuple, Dict, Any, List

from sqlalchemy.ext.asyncio import AsyncSession
from sqlalchemy import select, func, desc
from sqlalchemy.orm import selectinload

from app.models import Player, PlayerStats, MatchHistory
from app.security import hash_password, verify_password
from app.chess_analyzer import analyze_chess_game
from app.rating import (
    DEFAULT_RATING_DEVIATION,
    DEFAULT_VOLATILITY,
    update_rating,
)
from app.schemas import (
    PlayerProfileResponse, PlayerStatsResponse, MatchHistoryItemResponse,
    MatchRecordRequest, MatchRecordResponse, LeaderboardItemResponse
)

def is_valid_username(username: str) -> bool:
    if not username:
        return False
    return bool(re.match(r"^[a-zA-Z0-9]{3,20}$", username.strip()))

def derive_default_username(gmail: str) -> str:
    prefix = gmail.split("@")[0]
    clean = re.sub(r"[^a-zA-Z0-9]", "", prefix)
    if len(clean) < 3:
        clean = f"Player{clean}"
    return clean[:20]

async def get_player_by_gmail(session: AsyncSession, gmail: str) -> Optional[Player]:
    clean_gmail = gmail.strip().lower()
    stmt = select(Player).options(selectinload(Player.stats)).where(func.lower(Player.gmail) == clean_gmail)
    res = await session.execute(stmt)
    return res.scalar_one_or_none()

async def get_player_by_username(session: AsyncSession, username: str) -> Optional[Player]:
    clean_username = username.strip().lower()
    stmt = select(Player).options(selectinload(Player.stats)).where(func.lower(Player.username) == clean_username)
    res = await session.execute(stmt)
    return res.scalar_one_or_none()

async def register_or_login_player(
    session: AsyncSession,
    gmail: Optional[str] = None,
    requested_username: Optional[str] = None,
    account: Optional[str] = None,
    password: Optional[str] = None,
    is_register: bool = False
) -> Tuple[bool, str, Optional[Player]]:
    # Case 1: Account (Username or Email) + Password provided
    if account or (password and (gmail or requested_username)):
        raw_account = (account or gmail or requested_username or "").strip()
        if not raw_account:
            return False, "Vui lòng nhập tên tài khoản hoặc email!", None

        clean_password = password.strip() if password else ""

        is_email = "@" in raw_account
        if is_email:
            clean_email = raw_account.lower()
            existing_player = await get_player_by_gmail(session, clean_email)
            target_username = requested_username.strip() if requested_username and requested_username.strip() else (
                existing_player.username if existing_player else derive_default_username(clean_email)
            )
        else:
            target_username = raw_account
            existing_player = await get_player_by_username(session, target_username)
            clean_email = existing_player.gmail if existing_player else (
                gmail.strip().lower() if gmail and "@" in gmail else f"{target_username.lower()}@aegismech.com"
            )

        if is_register:
            if existing_player:
                return False, "Tài khoản hoặc Email này đã tồn tại! Vui lòng chọn ĐĂNG NHẬP.", None

            if not is_valid_username(target_username):
                return False, f"Tên '{target_username}' không hợp lệ! Chỉ gồm chữ cái, chữ số (3-20 ký tự, ví dụ: PhamVaA, DatIT, SiuVipPro).", None

            owner = await get_player_by_username(session, target_username)
            if owner:
                return False, f"Tên người chơi '{target_username}' đã có người sử dụng! Vui lòng chọn tên khác.", None

            if len(clean_password) < 4:
                return False, "Mật khẩu phải có ít nhất 4 ký tự!", None

            pw_hash = hash_password(clean_password)
            new_player = Player(
                gmail=clean_email,
                username=target_username,
                password_hash=pw_hash,
                level=1,
                exp=0,
                gold=500,
                gems=50,
                energy=100
            )
            session.add(new_player)
            await session.flush()

            new_stats = PlayerStats(
                player_id=new_player.id,
                elo=1500,
                matches_played=0,
                wins=0,
                losses=0,
                draws=0,
                highest_elo=1500
            )
            session.add(new_stats)
            new_player.stats = new_stats

            await session.commit()
            await session.refresh(new_player)
            return True, "Đăng ký tài khoản thành công!", new_player

        else:
            # Login Mode
            if not existing_player:
                return False, "Tài khoản không tồn tại! Hãy kiểm tra lại hoặc bấm ĐĂNG KÝ MỚI.", None

            if existing_player.password_hash:
                if not clean_password or not verify_password(clean_password, existing_player.password_hash):
                    return False, "Mật khẩu không chính xác! Vui lòng kiểm tra lại.", None
            else:
                # Existing account from before password feature
                if clean_password:
                    existing_player.password_hash = hash_password(clean_password)
                    await session.commit()

            # Ensure stats exist
            if not existing_player.stats:
                stats = PlayerStats(player_id=existing_player.id, elo=1500, highest_elo=1500)
                session.add(stats)
                existing_player.stats = stats
                await session.commit()

            return True, "Đăng nhập thành công!", existing_player

    # Case 2: Quick Email Login (Liên Quân / Google Play Style)
    clean_gmail = (gmail or "").strip().lower()
    if not clean_gmail or "@" not in clean_gmail:
        return False, "Địa chỉ email không hợp lệ! Vui lòng nhập địa chỉ email hợp lệ.", None

    existing_player = await get_player_by_gmail(session, clean_gmail)
    if existing_player:
        if existing_player.password_hash:
            return False, "Tài khoản này đã được cài mật khẩu bảo vệ! Vui lòng chuyển sang tab Tài khoản & Mật khẩu để đăng nhập.", None

        target_name = requested_username.strip() if requested_username and requested_username.strip() else existing_player.username
        if is_valid_username(target_name) and target_name != existing_player.username:
            owner = await get_player_by_username(session, target_name)
            if not owner or owner.id == existing_player.id:
                existing_player.username = target_name
                existing_player.updated_at = datetime.now(timezone.utc)

        if not existing_player.stats:
            stats = PlayerStats(player_id=existing_player.id, elo=1500, highest_elo=1500)
            session.add(stats)
            existing_player.stats = stats

        await session.commit()
        await session.refresh(existing_player)
        return True, "Đăng nhập thành công!", existing_player

    # New Player via Quick Email
    target_name = requested_username.strip() if requested_username and requested_username.strip() else derive_default_username(clean_gmail)
    if not is_valid_username(target_name):
        target_name = derive_default_username(clean_gmail)

    owner = await get_player_by_username(session, target_name)
    if owner:
        target_name = f"{target_name[:15]}{uuid.uuid4().hex[:4]}"

    new_player = Player(
        gmail=clean_gmail,
        username=target_name,
        password_hash=None,
        level=1,
        exp=0,
        gold=500,
        gems=50,
        energy=100
    )
    session.add(new_player)
    await session.flush()

    new_stats = PlayerStats(
        player_id=new_player.id,
        elo=1500,
        matches_played=0,
        wins=0,
        losses=0,
        draws=0,
        highest_elo=1500
    )
    session.add(new_stats)
    new_player.stats = new_stats

    await session.commit()
    await session.refresh(new_player)
    return True, "Đăng nhập thành công!", new_player

async def register_or_login_google_player(
    session: AsyncSession,
    email: str,
    name: Optional[str] = None,
    picture: Optional[str] = None
) -> Tuple[bool, str, Player]:
    """
    Authenticates or auto-registers a player using verified Google OAuth account data.
    """
    clean_email = email.strip().lower()
    existing_player = await get_player_by_gmail(session, clean_email)
    if existing_player:
        if picture and (not existing_player.avatar_url or existing_player.avatar_url == "profile_avatar_round.png"):
            existing_player.avatar_url = picture
        if not existing_player.stats:
            stats = PlayerStats(player_id=existing_player.id, elo=1500, highest_elo=1500)
            session.add(stats)
            existing_player.stats = stats
        await session.commit()
        await session.refresh(existing_player)
        return True, "Đăng nhập Google thành công!", existing_player

    # New Player via Google Auth
    target_name = derive_default_username(clean_email)
    if name:
        clean_name = re.sub(r"[^a-zA-Z0-9]", "", name)
        if len(clean_name) >= 3:
            target_name = clean_name[:20]

    owner = await get_player_by_username(session, target_name)
    if owner:
        target_name = f"{target_name[:15]}{uuid.uuid4().hex[:4]}"

    new_player = Player(
        gmail=clean_email,
        username=target_name,
        password_hash=None,
        avatar_url=picture or "profile_avatar_round.png",
        level=1,
        exp=0,
        gold=500,
        gems=50,
        energy=100
    )
    session.add(new_player)
    await session.flush()

    new_stats = PlayerStats(
        player_id=new_player.id,
        elo=1500,
        matches_played=0,
        wins=0,
        losses=0,
        draws=0,
        highest_elo=1500
    )
    session.add(new_stats)
    new_player.stats = new_stats

    await session.commit()
    await session.refresh(new_player)
    return True, "Đăng ký tài khoản Google thành công!", new_player

def format_profile_response(player: Player) -> PlayerProfileResponse:
    stats = player.stats
    elo = stats.elo if stats else 1500
    matches_played = stats.matches_played if stats else 0
    wins = stats.wins if stats else 0
    losses = stats.losses if stats else 0
    draws = stats.draws if stats else 0
    win_rate = stats.win_rate if stats else 0.0

    max_exp = max(100, player.level * 100)
    la = getattr(player, "lichess_account", None)
    lichess_connected = bool(la is not None and la.token_status == "active")
    lichess_username = la.lichess_username if lichess_connected else None

    return PlayerProfileResponse(
        id=str(player.id),
        gmail=player.gmail,
        username=player.username,
        avatar_url=player.avatar_url,
        level=player.level,
        exp=player.exp,
        max_exp=max_exp,
        gold=player.gold,
        gems=player.gems,
        energy=player.energy,
        elo=elo,
        matches_played=matches_played,
        wins=wins,
        losses=losses,
        draws=draws,
        win_rate=win_rate,
        created_at=player.created_at.strftime("%Y-%m-%d %H:%M:%S") if player.created_at else "",
        lichess_connected=lichess_connected,
        lichess_username=lichess_username
    )

async def get_match_history_list(
    session: AsyncSession, username: str, limit: int = 10
) -> List[MatchHistoryItemResponse]:
    player = await get_player_by_username(session, username)
    if not player:
        return []

    stmt = (
        select(MatchHistory)
        .where(MatchHistory.player_id == player.id)
        .order_by(desc(MatchHistory.ended_at))
        .limit(limit)
    )
    res = await session.execute(stmt)
    records = res.scalars().all()

    items = []
    for r in records:
        parsed_moves = None
        if r.moves_json:
            try:
                parsed_moves = json.loads(r.moves_json)
            except Exception:
                pass
        parsed_analysis = None
        if r.analysis_json:
            try:
                parsed_analysis = json.loads(r.analysis_json)
            except Exception:
                pass

        items.append(MatchHistoryItemResponse(
            id=str(r.id),
            match_code=r.match_code,
            opponent_name=r.opponent_name,
            is_ai=r.is_ai,
            player_role=r.player_role,
            result=r.result,
            score=r.score,
            elo_change=r.elo_change,
            moves_count=r.moves_count,
            duration_sec=r.duration_sec,
            ended_at=r.ended_at.strftime("%d/%m/%Y %H:%M") if r.ended_at else "",
            pgn=r.pgn,
            moves=parsed_moves,
            analysis=parsed_analysis
        ))
    return items

async def record_match_result(
    session: AsyncSession, data: MatchRecordRequest
) -> Tuple[bool, str, Dict[str, Any]]:
    """
    Secure backend computation and transaction for match conclusion.
    Prevents client manipulation of Elo and reward values.
    """
    player = await get_player_by_username(session, data.username)
    if not player:
        return False, f"Người chơi '{data.username}' không tồn tại trong hệ thống!", {}

    if not player.stats:
        player.stats = PlayerStats(player_id=player.id, elo=1500, highest_elo=1500)
        session.add(player.stats)

    res_clean = data.result.strip().lower()
    if res_clean not in ("win", "loss", "draw", "aborted"):
        return False, "Kết quả trận đấu không hợp lệ! (Phải là 'win', 'loss', 'draw' hoặc 'aborted').", {}

    if res_clean == "aborted":
        elo_change = 0
        exp_gained = 0
        gold_gained = 0
        score_str = "* - *"
    else:
        # Determine opponent Elo for dynamic Playchess calculation
        # Never trust a client-supplied rating for an unknown opponent. Use a
        # server-known Aegis rating when available; otherwise use equal rating.
        opp_elo = None
        opp_rating_deviation = DEFAULT_RATING_DEVIATION
        if opp_elo is None and data.opponent_name and not data.is_ai:
            opp_player = await get_player_by_username(session, data.opponent_name)
            if opp_player and opp_player.stats:
                opp_elo = opp_player.stats.elo
                opp_rating_deviation = opp_player.stats.rating_deviation

        if opp_elo is None:
            # Default: equal rating
            opp_elo = player.stats.elo

        elo_diff = player.stats.elo - opp_elo

        # Playchess Elo & Gold calculation:
        # 1. Trình ngang nhau (|elo_diff| <= 100):
        #    Thắng: +8, Thua: -8, Hòa: 0
        # 2. Người chơi có Elo vượt trội nhiều (elo_diff > 100):
        #    Thắng: +7, Thua: -9, Hòa: -1
        # 3. Người chơi có Elo thấp hơn nhiều (elo_diff < -100):
        #    Thắng: +9, Thua: -7, Hòa: +1
        if abs(elo_diff) <= 100:
            if res_clean == "win":
                elo_change = 8
                exp_gained = 60
                gold_gained = 100
                score_str = "1 - 0"
            elif res_clean == "loss":
                elo_change = -8
                exp_gained = 20
                gold_gained = 20
                score_str = "0 - 1"
            else: # draw
                elo_change = 0
                exp_gained = 30
                gold_gained = 35
                score_str = "½ - ½"
        elif elo_diff > 100:
            if res_clean == "win":
                elo_change = 7
                exp_gained = 50
                gold_gained = 80
                score_str = "1 - 0"
            elif res_clean == "loss":
                elo_change = -9
                exp_gained = 15
                gold_gained = 10
                score_str = "0 - 1"
            else:
                elo_change = -1
                exp_gained = 25
                gold_gained = 25
                score_str = "½ - ½"
        else: # elo_diff < -100 (underdog)
            if res_clean == "win":
                elo_change = 9
                exp_gained = 80
                gold_gained = 150 # Thắng đối thủ mạnh hơn hẳn: thưởng lớn!
                score_str = "1 - 0"
            elif res_clean == "loss":
                elo_change = -7
                exp_gained = 25
                gold_gained = 25
                score_str = "0 - 1"
            else:
                elo_change = 1
                exp_gained = 35
                gold_gained = 45
                score_str = "½ - ½"

    # RULE: Only ranked matches against online human players modify Elo!
    # Matches against AI or offline practice do NOT change Elo (elo_change = 0)!
    if data.is_ai or res_clean == "aborted":
        elo_change = 0

    # Human ranked games use Glicko-2, while the UI/API continue to call the
    # displayed rating "Elo" for backwards compatibility.
    if not data.is_ai and res_clean != "aborted":
        score = {"win": 1.0, "loss": 0.0, "draw": 0.5}[res_clean]
        old_elo = player.stats.elo
        new_rating, new_rd, new_volatility = update_rating(
            rating=old_elo,
            rating_deviation=player.stats.rating_deviation or DEFAULT_RATING_DEVIATION,
            volatility=player.stats.volatility or DEFAULT_VOLATILITY,
            opponent_rating=opp_elo,
            opponent_rating_deviation=opp_rating_deviation,
            score=score,
        )
        player.stats.elo = max(100, int(round(new_rating)))
        player.stats.rating_deviation = new_rd
        player.stats.volatility = new_volatility
        player.stats.is_provisional = new_rd >= 110.0 or player.stats.matches_played < 30
        elo_change = player.stats.elo - old_elo

    # Update stats
    if res_clean != "aborted":
        player.stats.matches_played += 1
        if res_clean == "win":
            player.stats.wins += 1
            player.stats.win_streak += 1
        elif res_clean == "loss":
            player.stats.losses += 1
            player.stats.win_streak = 0
        else:
            player.stats.draws += 1

    if data.is_ai or res_clean == "aborted":
        player.stats.elo = max(100, player.stats.elo + elo_change)
    if player.stats.elo > player.stats.highest_elo:
        player.stats.highest_elo = player.stats.elo
    player.stats.updated_at = datetime.now(timezone.utc)

    # Update player currencies and level progression
    player.gold += gold_gained
    player.exp += exp_gained

    leveled_up = False
    max_exp = max(100, player.level * 100)
    while player.exp >= max_exp:
        player.exp -= max_exp
        player.level += 1
        player.gems += 20 # Level up reward!
        leveled_up = True
        max_exp = max(100, player.level * 100)

    player.updated_at = datetime.now(timezone.utc)

    # Insert Match History with moves & automated Game Review analysis
    moves_to_save = data.moves or data.san_moves
    moves_json_str = json.dumps(moves_to_save, ensure_ascii=False) if moves_to_save else None
    analysis_json_str = None
    analysis_payload = None

    if moves_to_save or data.pgn:
        try:
            analysis_dict = analyze_chess_game(moves_list=moves_to_save, pgn_string=data.pgn)
            analysis_payload = analysis_dict
            analysis_json_str = json.dumps(analysis_dict, ensure_ascii=False)
        except Exception:
            pass

    match_code = f"M_{uuid.uuid4().hex[:8].upper()}"
    history_record = MatchHistory(
        match_code=match_code,
        player_id=player.id,
        opponent_name=data.opponent_name or ("Cyber AI" if data.is_ai else "Opponent"),
        is_ai=data.is_ai or False,
        player_role=data.player_role or "white",
        result=res_clean,
        score=score_str,
        elo_change=elo_change,
        moves_count=data.moves_count or 0,
        duration_sec=data.duration_sec or 0.0,
        pgn=data.pgn,
        moves_json=moves_json_str,
        analysis_json=analysis_json_str,
        ended_at=datetime.now(timezone.utc)
    )
    session.add(history_record)

    await session.commit()
    await session.refresh(player)

    result_payload = {
        "elo_change": elo_change,
        "new_elo": player.stats.elo,
        "exp_gained": exp_gained,
        "gold_gained": gold_gained,
        "leveled_up": leveled_up,
        "new_level": player.level,
        "new_exp": player.exp,
        "new_gold": player.gold,
        "match_id": str(history_record.id),
        "analysis": analysis_payload
    }
    return True, "Ghi nhận kết quả trận đấu thành công!", result_payload

async def get_leaderboard_list(
    session: AsyncSession, limit: int = 20
) -> List[LeaderboardItemResponse]:
    stmt = (
        select(Player, PlayerStats)
        .join(PlayerStats, Player.id == PlayerStats.player_id)
        .order_by(desc(PlayerStats.elo), desc(PlayerStats.wins))
        .limit(limit)
    )
    res = await session.execute(stmt)
    rows = res.all()

    board = []
    for rank, (player, stats) in enumerate(rows, start=1):
        board.append(LeaderboardItemResponse(
            rank=rank,
            username=player.username,
            elo=stats.elo,
            level=player.level,
            wins=stats.wins,
            matches_played=stats.matches_played,
            win_rate=stats.win_rate
        ))
    return board

async def get_match_analysis_by_id(
    session: AsyncSession, match_id: str, player_id: Optional[uuid.UUID] = None
) -> Optional[Dict[str, Any]]:
    """
    Retrieves stored Game Review analysis for a match or generates it on-the-fly.
    """
    try:
        m_uuid = uuid.UUID(match_id)
        stmt = select(MatchHistory).where(MatchHistory.id == m_uuid)
    except Exception:
        stmt = select(MatchHistory).where(MatchHistory.match_code == match_id)
    if player_id is not None:
        stmt = stmt.where(MatchHistory.player_id == player_id)

    res = await session.execute(stmt)
    record = res.scalar_one_or_none()
    if not record:
        return None

    if record.analysis_json:
        try:
            return json.loads(record.analysis_json)
        except Exception:
            pass

    moves = None
    if record.moves_json:
        try:
            moves = json.loads(record.moves_json)
        except Exception:
            pass

    if moves or record.pgn:
        analysis = analyze_chess_game(moves_list=moves, pgn_string=record.pgn)
        try:
            record.analysis_json = json.dumps(analysis, ensure_ascii=False)
            await session.commit()
        except Exception:
            pass
        return analysis

    return None
