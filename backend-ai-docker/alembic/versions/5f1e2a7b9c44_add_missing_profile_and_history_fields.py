"""add password and match history payload fields

Revision ID: 5f1e2a7b9c44
Revises: 4d8b2f6c1a77
"""

from typing import Sequence, Union

from alembic import context, op
import sqlalchemy as sa


revision: str = "5f1e2a7b9c44"
down_revision: Union[str, Sequence[str], None] = "4d8b2f6c1a77"
branch_labels: Union[str, Sequence[str], None] = None
depends_on: Union[str, Sequence[str], None] = None


def upgrade() -> None:
    bind = op.get_bind()
    if context.is_offline_mode():
        player_columns = set()
        history_columns = set()
    else:
        inspector = sa.inspect(bind)
        player_columns = {column["name"] for column in inspector.get_columns("players")}
        history_columns = {column["name"] for column in inspector.get_columns("match_history")}

    if "password_hash" not in player_columns:
        op.add_column("players", sa.Column("password_hash", sa.String(length=255), nullable=True))
    if "pgn" not in history_columns:
        op.add_column("match_history", sa.Column("pgn", sa.Text(), nullable=True))
    if "moves_json" not in history_columns:
        op.add_column("match_history", sa.Column("moves_json", sa.Text(), nullable=True))
    if "analysis_json" not in history_columns:
        op.add_column("match_history", sa.Column("analysis_json", sa.Text(), nullable=True))


def downgrade() -> None:
    # These fields are nullable and additive; downgrade is intentionally
    # explicit so operators understand that stored credentials/history data
    # would be discarded if they choose to roll back this revision.
    op.drop_column("match_history", "analysis_json")
    op.drop_column("match_history", "moves_json")
    op.drop_column("match_history", "pgn")
    op.drop_column("players", "password_hash")
