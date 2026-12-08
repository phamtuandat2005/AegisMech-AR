"""add accepted friendships and friend requests

Revision ID: 6c4f8d2e1b77
Revises: 5f1e2a7b9c44
"""

from typing import Sequence, Union

from alembic import context, op
import sqlalchemy as sa


revision: str = "6c4f8d2e1b77"
down_revision: Union[str, Sequence[str], None] = "5f1e2a7b9c44"
branch_labels: Union[str, Sequence[str], None] = None
depends_on: Union[str, Sequence[str], None] = None


def upgrade() -> None:
    if context.is_offline_mode():
        existing = set()
    else:
        bind = op.get_bind()
        existing = set(sa.inspect(bind).get_table_names())

    if "friendships" not in existing:
        op.create_table(
            "friendships",
            sa.Column("id", sa.Uuid(), nullable=False),
            sa.Column("user_id", sa.Uuid(), nullable=False),
            sa.Column("friend_id", sa.Uuid(), nullable=False),
            sa.Column("created_at", sa.DateTime(timezone=True), server_default=sa.func.now(), nullable=False),
            sa.ForeignKeyConstraint(["user_id"], ["players.id"], ondelete="CASCADE"),
            sa.ForeignKeyConstraint(["friend_id"], ["players.id"], ondelete="CASCADE"),
            sa.PrimaryKeyConstraint("id"),
            sa.UniqueConstraint("user_id", "friend_id", name="uq_friendships_pair"),
        )
        op.create_index("ix_friendships_user_id", "friendships", ["user_id"])
        op.create_index("ix_friendships_friend_id", "friendships", ["friend_id"])

    if "friend_requests" not in existing:
        op.create_table(
            "friend_requests",
            sa.Column("id", sa.Uuid(), nullable=False),
            sa.Column("sender_id", sa.Uuid(), nullable=False),
            sa.Column("receiver_id", sa.Uuid(), nullable=False),
            sa.Column("status", sa.String(length=16), server_default="pending", nullable=False),
            sa.Column("created_at", sa.DateTime(timezone=True), server_default=sa.func.now(), nullable=False),
            sa.Column("responded_at", sa.DateTime(timezone=True), nullable=True),
            sa.ForeignKeyConstraint(["sender_id"], ["players.id"], ondelete="CASCADE"),
            sa.ForeignKeyConstraint(["receiver_id"], ["players.id"], ondelete="CASCADE"),
            sa.PrimaryKeyConstraint("id"),
        )
        op.create_index("ix_friend_requests_sender_id", "friend_requests", ["sender_id"])
        op.create_index("ix_friend_requests_receiver_id", "friend_requests", ["receiver_id"])
        op.create_index(
            "ix_friend_requests_pending_pair",
            "friend_requests",
            ["sender_id", "receiver_id", "status"],
        )


def downgrade() -> None:
    op.drop_index("ix_friend_requests_pending_pair", table_name="friend_requests")
    op.drop_index("ix_friend_requests_receiver_id", table_name="friend_requests")
    op.drop_index("ix_friend_requests_sender_id", table_name="friend_requests")
    op.drop_table("friend_requests")
    op.drop_index("ix_friendships_friend_id", table_name="friendships")
    op.drop_index("ix_friendships_user_id", table_name="friendships")
    op.drop_table("friendships")
