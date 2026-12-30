from datetime import UTC, date, datetime

import pyarrow as pa
import pyarrow.parquet as pq
import pytest

from bazaarlens.analysis import AnalysisResources, AnalysisWindow, open_analysis
from bazaarlens.facts.store import DaySeal, FactStore
from bazaarlens.highlights import build_highlights
from bazaarlens.products.builds import wilson_score
from bazaarlens.products.heroes import build_heroes

DAY = date(2026, 8, 10)
SEAL = DaySeal(DAY.isoformat(), (), {}, "fixture", reused=True)
RESOURCES = AnalysisResources("256MB", 1)


# At p=0.5, (1 - 1.96 / sqrt(10 + 1.96²)) / 2 = 0.236589593615…
@pytest.mark.parametrize(
    ("wins", "total", "expected"),
    [(0, 0, 0), (0, 10, 0), (5, 10, 236590), (10, 10, 722460), (4, 5, 375528)],
)
def test_wilson(wins, total, expected):
    assert wilson_score(wins, total) == expected


@pytest.fixture
def facts(tmp_path, monkeypatch):
    def write(**tables):
        paths = {}
        for name, rows in tables.items():
            path = tmp_path / f"{name}.parquet"
            pq.write_table(pa.Table.from_pylist(rows), path)
            paths[name] = (path,)
        store = FactStore(tmp_path)
        monkeypatch.setattr(store, "seals", lambda: (SEAL,))
        monkeypatch.setattr(store, "hour_paths", lambda days: paths)
        return store

    return write


def run(i, wins):
    return dict(
        source_day=DAY.isoformat(),
        bundle_id="b",
        run_id=i,
        hero="Dooley",
        final_rank="Legendary",
        status="completed",
        victories=wins,
        losses=0,
        prestige=19,
        run_day=12,
    )


def test_hero_boundaries(facts):
    runs = [run(i, v) for i, v in enumerate([0, 3, 4, 6, 7, 9, 10, -1, 11, None])]
    runs.extend(
        [
            dict(run(10, 10), losses=-1),
            dict(run(11, 10), prestige=20, run_day=-1),
            dict(run(12, 10), run_day=None),
            dict(run(13, 10), status="abandoned"),
        ]
    )
    battles = [
        dict(bundle_id="b", run_id=i, opponent_hero=hero, winner_side=side)
        for i, hero, side in [
            (0, "Mak", "player"),
            (1, "Vanessa", "opponent"),
            (2, "Unknown", "player"),
            (13, "Mak", "player"),
        ]
    ]
    store = facts(runs=runs, battles=battles)
    window = AnalysisWindow((SEAL,), DAY, DAY)
    with open_analysis(store, window, ("runs", "battles"), RESOURCES) as conn:
        result = build_heroes(conn, window, datetime(2026, 8, 11, tzinfo=UTC))
    assert result.counts == {"participating_runs": 13, "participating_matchup_battles": 2}
    assert result.payload["days"][0]["rows"][0] == dict(
        hero="Dooley",
        segment="legend",
        runs=dict(completed=13, scored=9, ten_win=3),
        outcomes=dict(perfect=1, gold=2, silver=2, bronze=2),
        ten_win_days=dict(known_count=1, sum_days=12),
        matchups=[
            dict(opponent_hero="Mak", decided=1, wins=1, losses=0),
            dict(opponent_hero="Vanessa", decided=1, wins=0, losses=1),
        ],
    )


def test_interrupted_streak_and_board_enchantments(facts):
    runs = [
        dict(
            run(i, wins),
            player_account_id="p",
            final_battle_id=1,
            started_at_utc="2026-08-10 00:00:00",
            ended_at_utc=f"2026-08-10 0{i}:30:00",
            final_rating=1000,
            final_rating_delta=1,
            income=1,
            gold=1,
        )
        for i, wins in enumerate([10, 10, 5, 10, 10, 10])
    ]
    runs[0]["hero"] = "Mak"
    cards = [
        dict(
            bundle_id="b",
            run_id=0,
            battle_id=1,
            card_set_label="player_hand",
            name=f"Card{i}",
            tier="Gold",
            card_type=0,
            enchantment=e,
        )
        for i, e in enumerate([None, "None", " nOnE ", "", "  ", "Burning"])
    ]
    store = facts(
        runs=runs,
        battles=[
            dict(player_account_id="p", player_display_name="Alice", recorded_at_utc="2026-08-10")
        ],
        battle_cards=cards,
    )
    summary = build_highlights(store, DAY.isoformat(), RESOURCES)
    assert summary["ten_win_runs"] == 5
    records = summary["records"]
    assert records["ten_win_streak"] == dict(name="Alice", value=3, hero="Dooley")
    assert records["ten_win_heroes"]["value"] == 2
    assert records["enchanted_items"]["value"] == 1
