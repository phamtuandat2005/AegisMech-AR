"""Lichess-style Glicko-2 rating calculations."""

import math
from typing import Tuple

DEFAULT_RATING = 1500.0
DEFAULT_RATING_DEVIATION = 350.0
DEFAULT_VOLATILITY = 0.06
SCALE = 173.7178
TAU = 0.5


def _g(phi: float) -> float:
    return 1.0 / math.sqrt(1.0 + 3.0 * phi * phi / (math.pi * math.pi))


def _expected(mu: float, opponent_mu: float, opponent_phi: float) -> float:
    exponent = max(-60.0, min(60.0, -_g(opponent_phi) * (mu - opponent_mu)))
    return 1.0 / (1.0 + math.exp(exponent))


def _volatility_update(phi: float, variance: float, delta: float, sigma: float) -> float:
    a = math.log(sigma * sigma)

    def f(x: float) -> float:
        ex = math.exp(x)
        return ex * (delta * delta - phi * phi - variance - ex) / (2.0 * (phi * phi + variance + ex) ** 2) - (x - a) / (TAU * TAU)

    if delta * delta > phi * phi + variance:
        b = math.log(delta * delta - phi * phi - variance)
    else:
        k = 1
        while f(a - k * TAU) >= 0.0 and k < 100:
            k += 1
        b = a - k * TAU

    fa, fb = f(a), f(b)
    for _ in range(100):
        if abs(b - a) <= 1e-7:
            break
        c = a + (a - b) * fa / (fb - fa)
        fc = f(c)
        if fc * fb < 0.0:
            a, fa = b, fb
        else:
            fa /= 2.0
        b, fb = c, fc
    return math.exp(a / 2.0)


def update_rating(
    rating: float,
    rating_deviation: float,
    volatility: float,
    opponent_rating: float,
    opponent_rating_deviation: float,
    score: float,
) -> Tuple[float, float, float]:
    """Return ``(rating, deviation, volatility)`` after one rated game."""
    rating = float(rating)
    rating_deviation = max(30.0, min(350.0, float(rating_deviation)))
    volatility = max(0.01, min(1.0, float(volatility)))
    opponent_rating_deviation = max(30.0, min(350.0, float(opponent_rating_deviation)))
    mu = (rating - DEFAULT_RATING) / SCALE
    phi = rating_deviation / SCALE
    opponent_mu = (float(opponent_rating) - DEFAULT_RATING) / SCALE
    opponent_phi = opponent_rating_deviation / SCALE
    g_value = _g(opponent_phi)
    expected = _expected(mu, opponent_mu, opponent_phi)
    variance = 1.0 / (g_value * g_value * expected * (1.0 - expected))
    delta = variance * g_value * (float(score) - expected)
    new_volatility = _volatility_update(phi, variance, delta, volatility)
    pre_phi = math.sqrt(phi * phi + new_volatility * new_volatility)
    new_phi = 1.0 / math.sqrt(1.0 / (pre_phi * pre_phi) + 1.0 / variance)
    new_mu = mu + new_phi * new_phi * g_value * (float(score) - expected)
    return DEFAULT_RATING + SCALE * new_mu, SCALE * new_phi, new_volatility
