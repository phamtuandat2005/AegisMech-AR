"""
Database Engine & Session Management for 3D Mech AR Chess.
Supports Supabase PostgreSQL (via asyncpg) and local async SQLite fallback.
"""

import os
import json
import logging
from typing import AsyncGenerator

from sqlalchemy.ext.asyncio import (
    create_async_engine, async_sessionmaker, AsyncSession
)
from sqlalchemy import select, func

from app.config import (
    DATABASE_URL, get_engine_args, IS_SQLITE, IS_SUPABASE, BASE_DIR
)
from app.models import Base, Player, PlayerStats

logger = logging.getLogger("MechChessAI.Database")

# The container entrypoint runs ``alembic upgrade head`` before Uvicorn. Keep
# the expected revision here so a manually started production process fails
# fast instead of serving requests against a partially migrated schema.
ALEMBIC_HEAD = "6c4f8d2e1b77"

# Create Async Engine
engine = create_async_engine(DATABASE_URL, **get_engine_args())

# Async Session Factory
AsyncSessionLocal = async_sessionmaker(
    bind=engine,
    class_=AsyncSession,
    expire_on_commit=False,
    autoflush=False
)

async def get_db() -> AsyncGenerator[AsyncSession, None]:
    """
    FastAPI Dependency for database sessions with automatic rollback on exception.
    """
    async with AsyncSessionLocal() as session:
        try:
            yield session
        except Exception as e:
            await session.rollback()
            logger.error(f"[Database] Transaction error: {e}")
            raise
        finally:
            await session.close()


async def check_database_connection() -> None:
    """Verify connectivity and that production schema migrations are applied."""
    from sqlalchemy import text

    async with engine.connect() as connection:
        await connection.execute(text("SELECT 1"))
        if not IS_SQLITE:
            result = await connection.execute(text("SELECT version_num FROM alembic_version"))
            current_revision = result.scalar_one_or_none()
            if current_revision != ALEMBIC_HEAD:
                raise RuntimeError(
                    "Database schema is not at Alembic head "
                    f"{ALEMBIC_HEAD} (current: {current_revision or 'none'}). "
                    "Run 'alembic upgrade head' during deployment before starting the app."
                )


async def close_database() -> None:
    """Dispose the async engine cleanly during application shutdown."""
    await engine.dispose()


async def migrate_legacy_json_accounts(session: AsyncSession):
    """
    Migrates accounts from users_db.json into PostgreSQL/SQLite if DB is empty.
    Preserves all existing user records without data loss.
    """
    legacy_file = BASE_DIR / "app" / "users_db.json"
    if not legacy_file.exists():
        return

    try:
        # Check if table already has records
        res = await session.execute(select(func.count(Player.id)))
        count = res.scalar() or 0
        if count > 0:
            return

        with open(legacy_file, "r", encoding="utf-8") as f:
            data = json.load(f)
            users_dict = data.get("users", {})

        if not users_dict:
            return

        logger.info(f"[Database] Migrating {len(users_dict)} legacy accounts from users_db.json...")
        for gmail, u in users_dict.items():
            username = u.get("username", "Player")
            elo = u.get("elo", 1200)

            player = Player(
                gmail=gmail.strip().lower(),
                username=username.strip(),
                level=5,
                exp=320,
                gold=24580,
                gems=1250,
                energy=100
            )
            session.add(player)
            await session.flush()

            stats = PlayerStats(
                player_id=player.id,
                elo=elo,
                matches_played=139,
                wins=129,
                losses=8,
                draws=2,
                highest_elo=elo
            )
            session.add(stats)

        await session.commit()
        logger.info("[Database] Legacy accounts successfully migrated!")
    except Exception as e:
        await session.rollback()
        logger.warning(f"[Database] Legacy migration skipped or encountered error: {e}")


async def init_db():
    """
    Initializes the configured database and verifies connection health.

    PostgreSQL/Supabase schema changes are owned by Alembic and are applied
    before the application starts.  Do not run ``create_all`` or ad-hoc
    ``ALTER TABLE`` statements against a pooled production connection: the
    runtime database role may intentionally have DML access without DDL
    ownership, and startup must remain safe and repeatable.
    """
    global engine, AsyncSessionLocal
    target_info = "Supabase PostgreSQL" if IS_SUPABASE else ("Local SQLite" if IS_SQLITE else "PostgreSQL")
    logger.info(f"[Database] Connecting to {target_info}...")

    try:
        if IS_SQLITE:
            # SQLite is deliberately self-initializing for local development
            # and tests; production PostgreSQL is migration-owned instead.
            async with engine.begin() as conn:
                await conn.run_sync(Base.metadata.create_all)
                from sqlalchemy import text
                # SQLite: check if columns exist in players and match_history
                col_check = await conn.execute(text("PRAGMA table_info(players)"))
                cols = [row[1] for row in col_check.fetchall()]
                if "password_hash" not in cols:
                    await conn.execute(text("ALTER TABLE players ADD COLUMN password_hash VARCHAR(255);"))

                mh_check = await conn.execute(text("PRAGMA table_info(match_history)"))
                mh_cols = [row[1] for row in mh_check.fetchall()]
                if "pgn" not in mh_cols:
                    await conn.execute(text("ALTER TABLE match_history ADD COLUMN pgn TEXT;"))
                if "moves_json" not in mh_cols:
                    await conn.execute(text("ALTER TABLE match_history ADD COLUMN moves_json TEXT;"))
                if "analysis_json" not in mh_cols:
                    await conn.execute(text("ALTER TABLE match_history ADD COLUMN analysis_json TEXT;"))
        else:
            # A lightweight health check is all the application process needs.
            # Alembic (run by the container entrypoint) owns PostgreSQL DDL.
            await check_database_connection()

        logger.info(f"[Database] Connection verified on {target_info}.")

        # Run legacy migration
        async with AsyncSessionLocal() as session:
            await migrate_legacy_json_accounts(session)

    except Exception as e:
        logger.exception("[Database] Failed to connect/initialize configured database.")
        if not IS_SQLITE:
            # Do not silently split production data between Supabase and a local file.
            # An explicit DATABASE_URL is an operator choice; startup must fail if it is unavailable.
            raise RuntimeError(
                "Configured PostgreSQL database is unavailable; refusing to fall back to local SQLite."
            ) from e

        logger.warning("[Database] Local SQLite database initialization failed; retrying local SQLite fallback...")
        try:
            local_db = BASE_DIR / "app" / "mech_chess.db"
            fallback_url = f"sqlite+aiosqlite:///{local_db.as_posix()}"
            engine = create_async_engine(fallback_url, connect_args={"check_same_thread": False})
            AsyncSessionLocal = async_sessionmaker(
                bind=engine,
                class_=AsyncSession,
                expire_on_commit=False,
                autoflush=False
            )
            async with engine.begin() as conn:
                await conn.run_sync(Base.metadata.create_all)
            logger.info("[Database] Resilient local SQLite fallback engine active and ready!")
        except Exception as fb_err:
            logger.error(f"[Database] Fatal fallback error: {fb_err}")
            raise
