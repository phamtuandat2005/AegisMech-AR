"""add fast partial username search index

Revision ID: 7d5e9a3c2f88
Revises: 6c4f8d2e1b77
"""

from typing import Sequence, Union

from alembic import context, op


revision: str = "7d5e9a3c2f88"
down_revision: Union[str, Sequence[str], None] = "6c4f8d2e1b77"
branch_labels: Union[str, Sequence[str], None] = None
depends_on: Union[str, Sequence[str], None] = None


def upgrade() -> None:
    # pg_trgm accelerates case-insensitive contains searches such as %dat%.
    bind = op.get_bind()
    if context.is_offline_mode() or bind.dialect.name == "postgresql":
        op.execute("CREATE EXTENSION IF NOT EXISTS pg_trgm")
        op.execute(
            "CREATE INDEX IF NOT EXISTS ix_players_username_trgm "
            "ON players USING gin (username gin_trgm_ops)"
        )


def downgrade() -> None:
    bind = op.get_bind()
    if context.is_offline_mode() or bind.dialect.name == "postgresql":
        op.execute("DROP INDEX IF EXISTS ix_players_username_trgm")
