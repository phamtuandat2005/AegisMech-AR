"""Friend relationship and authorization tests."""

import os
import sys
import uuid

import pytest
from starlette.testclient import TestClient

sys.path.insert(0, os.path.abspath(os.path.join(os.path.dirname(__file__), "..")))

from app.main import app


@pytest.fixture()
def client():
    with TestClient(app) as test_client:
        yield test_client


def _register(client: TestClient, prefix: str):
    username = f"{prefix}{uuid.uuid4().hex[:8]}"
    response = client.post(
        "/api/auth/login",
        json={"gmail": f"{username}@example.test", "username": username},
    )
    assert response.status_code == 200
    payload = response.json()
    return username, {"Authorization": f"Bearer {payload['access_token']}"}


def test_friend_request_must_be_accepted_before_friendship(client: TestClient):
    sender, sender_headers = _register(client, "sender")
    receiver, receiver_headers = _register(client, "receiver")

    request_response = client.post(
        "/api/friends/requests",
        json={"username": receiver},
        headers=sender_headers,
    )
    assert request_response.status_code == 201
    request_id = request_response.json()["id"]

    assert client.get("/api/friends", headers=sender_headers).json()["friends"] == []
    incoming = client.get("/api/friends/requests", headers=receiver_headers)
    assert incoming.status_code == 200
    assert incoming.json()["requests"][0]["username"] == sender

    accept_response = client.post(
        f"/api/friends/requests/{request_id}/respond",
        json={"accepted": True},
        headers=receiver_headers,
    )
    assert accept_response.status_code == 200

    friends = client.get("/api/friends", headers=sender_headers)
    assert friends.status_code == 200
    assert friends.json()["friends"][0]["username"] == receiver


def test_duplicate_friend_request_is_rejected(client: TestClient):
    sender, sender_headers = _register(client, "senderdup")
    receiver, _ = _register(client, "receiverdup")

    first = client.post(
        "/api/friends/requests",
        json={"username": receiver},
        headers=sender_headers,
    )
    second = client.post(
        "/api/friends/requests",
        json={"username": receiver},
        headers=sender_headers,
    )
    assert first.status_code == 201
    assert second.status_code == 409


def test_player_search_returns_partial_matches(client: TestClient):
    username, _ = _register(client, "Qzx")
    response = client.get("/api/players/search", params={"query": username[-6:]})
    assert response.status_code == 200
    assert any(item["username"].casefold() == username.casefold() for item in response.json()["matches"])
