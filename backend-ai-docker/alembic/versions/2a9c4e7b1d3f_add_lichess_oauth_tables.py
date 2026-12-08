"""add_lichess_oauth_tables

Revision ID: 2a9c4e7b1d3f
Revises: 1d1f8a4c875f
Create Date: 2026-12-07 20:20:00.000000

"""
from typing import Sequence, Union

from alembic import context, op
import sqlalchemy as sa


# revision identifiers, used by Alembic.
revision: str = '2a9c4e7b1d3f'
down_revision: Union[str, Sequence[str], None] = '1d1f8a4c875f'
branch_labels: Union[str, Sequence[str], None] = None
depends_on: Union[str, Sequence[str], None] = None


def upgrade() -> None:
    bind = op.get_bind()
    existing_tables = set() if context.is_offline_mode() else set(sa.inspect(bind).get_table_names())

    if 'lichess_accounts' not in existing_tables:
        op.create_table(
            'lichess_accounts',
            sa.Column('id', sa.Uuid(), nullable=False),
            sa.Column('player_id', sa.Uuid(), nullable=False),
            sa.Column('lichess_user_id', sa.String(length=100), nullable=False),
            sa.Column('lichess_username', sa.String(length=100), nullable=False),
            sa.Column('encrypted_access_token', sa.Text(), nullable=False),
            sa.Column('scope', sa.String(length=255), server_default='board:play challenge:read challenge:write', nullable=False),
            sa.Column('token_status', sa.String(length=32), server_default='active', nullable=False),
            sa.Column('rapid_rating', sa.Integer(), server_default='1500', nullable=False),
            sa.Column('blitz_rating', sa.Integer(), server_default='1500', nullable=False),
            sa.Column('classical_rating', sa.Integer(), server_default='1500', nullable=False),
            sa.Column('linked_at', sa.DateTime(timezone=True), server_default=sa.text('CURRENT_TIMESTAMP'), nullable=False),
            sa.Column('expires_at', sa.DateTime(timezone=True), nullable=True),
            sa.Column('updated_at', sa.DateTime(timezone=True), server_default=sa.text('CURRENT_TIMESTAMP'), nullable=False),
            sa.ForeignKeyConstraint(['player_id'], ['players.id'], ondelete='CASCADE'),
            sa.PrimaryKeyConstraint('id'),
            sa.UniqueConstraint('player_id'),
            sa.UniqueConstraint('lichess_user_id')
        )
        op.create_index(op.f('ix_lichess_accounts_player_id'), 'lichess_accounts', ['player_id'], unique=True)
        op.create_index(op.f('ix_lichess_accounts_lichess_user_id'), 'lichess_accounts', ['lichess_user_id'], unique=True)

    if 'lichess_oauth_states' not in existing_tables:
        op.create_table(
            'lichess_oauth_states',
            sa.Column('state', sa.String(length=128), nullable=False),
            sa.Column('player_id', sa.Uuid(), nullable=False),
            sa.Column('code_verifier', sa.String(length=256), nullable=False),
            sa.Column('redirect_uri', sa.String(length=512), nullable=False),
            sa.Column('deep_link_uri', sa.String(length=512), nullable=True),
            sa.Column('status', sa.String(length=32), server_default='pending', nullable=False),
            sa.Column('error_message', sa.Text(), nullable=True),
            sa.Column('created_at', sa.DateTime(timezone=True), server_default=sa.text('CURRENT_TIMESTAMP'), nullable=False),
            sa.Column('expires_at', sa.DateTime(timezone=True), nullable=False),
            sa.ForeignKeyConstraint(['player_id'], ['players.id'], ondelete='CASCADE'),
            sa.PrimaryKeyConstraint('state')
        )
        op.create_index(op.f('ix_lichess_oauth_states_player_id'), 'lichess_oauth_states', ['player_id'], unique=False)


def downgrade() -> None:
    op.drop_index(op.f('ix_lichess_oauth_states_player_id'), table_name='lichess_oauth_states')
    op.drop_table('lichess_oauth_states')
    op.drop_index(op.f('ix_lichess_accounts_lichess_user_id'), table_name='lichess_accounts')
    op.drop_index(op.f('ix_lichess_accounts_player_id'), table_name='lichess_accounts')
    op.drop_table('lichess_accounts')
