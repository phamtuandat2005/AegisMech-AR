"""persist match tickets for one-use result authorization

Revision ID: 4d8b2f6c1a77
Revises: 3c7f1a6b2d90
"""

from typing import Sequence, Union

from alembic import context, op
import sqlalchemy as sa


revision: str = "4d8b2f6c1a77"
down_revision: Union[str, Sequence[str], None] = "3c7f1a6b2d90"
branch_labels: Union[str, Sequence[str], None] = None
depends_on: Union[str, Sequence[str], None] = None


def upgrade() -> None:
    bind = op.get_bind()
    if context.is_offline_mode() or not sa.inspect(bind).has_table("match_tickets"):
        op.create_table(
            "match_tickets",
            sa.Column("id", sa.Uuid(), nullable=False),
            sa.Column("match_id", sa.String(length=64), nullable=False),
            sa.Column("player_id", sa.Uuid(), nullable=False),
            sa.Column("username", sa.String(length=50), nullable=False),
            sa.Column("opponent_name", sa.String(length=100), nullable=False),
            sa.Column("is_ai", sa.Boolean(), nullable=False),
            sa.Column("player_role", sa.String(length=10), nullable=False),
            sa.Column("issued_at", sa.DateTime(timezone=True), nullable=False),
            sa.Column("expires_at", sa.DateTime(timezone=True), nullable=False),
            sa.Column("consumed_at", sa.DateTime(timezone=True), nullable=True),
            sa.ForeignKeyConstraint(["player_id"], ["players.id"], ondelete="CASCADE"),
            sa.PrimaryKeyConstraint("id"),
            sa.UniqueConstraint("match_id"),
        )
        op.create_index("ix_match_tickets_match_id", "match_tickets", ["match_id"], unique=True)
        op.create_index("ix_match_tickets_player_id", "match_tickets", ["player_id"], unique=False)
        op.create_index("ix_match_tickets_expires_at", "match_tickets", ["expires_at"], unique=False)

    if bind.dialect.name == "postgresql":
        op.execute("ALTER TABLE match_tickets ENABLE ROW LEVEL SECURITY")


def downgrade() -> None:
    op.drop_index("ix_match_tickets_expires_at", table_name="match_tickets")
    op.drop_index("ix_match_tickets_player_id", table_name="match_tickets")
    op.drop_index("ix_match_tickets_match_id", table_name="match_tickets")
    op.drop_table("match_tickets")
