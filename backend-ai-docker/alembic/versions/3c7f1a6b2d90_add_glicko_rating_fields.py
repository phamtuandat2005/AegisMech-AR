"""add Glicko-2 state to player ratings

Revision ID: 3c7f1a6b2d90
Revises: 2a9c4e7b1d3f
"""

from typing import Sequence, Union

from alembic import context, op
import sqlalchemy as sa


revision: str = "3c7f1a6b2d90"
down_revision: Union[str, Sequence[str], None] = "2a9c4e7b1d3f"
branch_labels: Union[str, Sequence[str], None] = None
depends_on: Union[str, Sequence[str], None] = None


def upgrade() -> None:
    bind = op.get_bind()
    existing_columns = set() if context.is_offline_mode() else {
        column["name"] for column in sa.inspect(bind).get_columns("player_stats")
    }
    if "rating_deviation" not in existing_columns:
        op.add_column("player_stats", sa.Column("rating_deviation", sa.Float(), nullable=False, server_default="350.0"))
    if "volatility" not in existing_columns:
        op.add_column("player_stats", sa.Column("volatility", sa.Float(), nullable=False, server_default="0.06"))
    if "is_provisional" not in existing_columns:
        op.add_column("player_stats", sa.Column("is_provisional", sa.Boolean(), nullable=False, server_default=sa.true()))

    # Accounts created by the old code with no rated games were placeholders at
    # 400. Move only those untouched placeholders to the shared 1500 baseline;
    # preserve players who already have match history.
    op.execute(
        sa.text(
            "UPDATE player_stats "
            "SET elo = 1500, highest_elo = CASE WHEN highest_elo < 1500 THEN 1500 ELSE highest_elo END "
            "WHERE matches_played = 0 AND elo IN (400, 1200)"
        )
    )
    op.execute(
        sa.text(
            "UPDATE player_stats "
            "SET is_provisional = CASE "
            "WHEN matches_played < 30 THEN TRUE ELSE FALSE END"
        )
    )

def downgrade() -> None:
    op.drop_column("player_stats", "is_provisional")
    op.drop_column("player_stats", "volatility")
    op.drop_column("player_stats", "rating_deviation")
