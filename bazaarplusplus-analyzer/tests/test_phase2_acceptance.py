import json
import multiprocessing
from datetime import UTC, datetime, timedelta
from pathlib import Path

import httpx

from bazaarlens.bundle_source import BundleSource
from bazaarlens.driver import PipelineDriver
from bazaarlens.operational_evidence import peak_rss_bytes
from tests.bundle_fixtures import Card
from tests.pipeline_fixtures import (
    API_BASE_URL,
    DOOLEY_CARDS,
    SYNC_TOKEN,
    BundleServer,
    _ms,
    _synthetic,
    fixed_clock,
)


def _build(tmp_path: Path, results):
    baseline = peak_rss_bytes()
    now = datetime(2026, 8, 11, 0, 30, tzinfo=UTC)
    hand = [
        Card(card, size, slot)
        for card, size, slot in zip(DOOLEY_CARDS, (3, 3, 2, 2), (0, 3, 6, 8), strict=True)
    ]
    bundles = [
        _synthetic(
            f"day-{i}",
            _ms(now - timedelta(days=7 - i)),
            created_at_ms=_ms(now - timedelta(days=7 - i)) - 1000,
            hero="Dooley",
            player_hand=hand,
            victories=wins,
            run_day=10 + i,
        )
        for i, wins in enumerate((10, 4, 10, 7, 10, 3, 10))
    ]
    server = BundleServer(bundles, now=now)
    with httpx.Client(transport=httpx.MockTransport(server)) as client:
        summary = PipelineDriver(
            tmp_path,
            source=BundleSource(
                api_base_url=API_BASE_URL,
                sync_token=SYNC_TOKEN,
                client=client,
                clock=fixed_clock(now),
            ),
            clock=fixed_clock(now),
            duckdb_memory_limit="1GB",
            duckdb_threads=4,
        ).run(heal_days=8, publish=False)

    assert not summary.failures
    results.put((baseline, summary.peak_rss_bytes))


def test_seven_day_build_records_bounded_rss_and_local_contract_state(tmp_path: Path) -> None:
    ctx = multiprocessing.get_context("spawn")
    results = ctx.Queue()
    child = ctx.Process(target=_build, args=(tmp_path, results))
    child.start()
    child.join(120)
    if child.is_alive():
        child.kill()
        child.join()
    assert child.exitcode == 0
    baseline, peak = results.get(timeout=5)
    assert 0 <= peak - baseline < 512 * 1024**2
    status = json.loads((tmp_path / "status.json").read_bytes())
    assert baseline <= status["peak_rss_bytes"] <= peak
    assert status["last_run"]["report"]["window"]["days"] == 7
    assert set(
        path.relative_to(tmp_path / "snapshots").as_posix()
        for path in (tmp_path / "snapshots").rglob("*.json")
    ) == {
        "heroes/latest.json",
        "heroes/latest.inputs.json",
        "builds/latest.json",
        "builds/latest.inputs.json",
    }
    heroes = json.loads((tmp_path / "snapshots/heroes/latest.json").read_bytes())
    assert [day["day"] for day in heroes["days"]] == [f"2026-08-{i:02}" for i in range(10, 3, -1)]
    rows = [day["rows"][0] for day in heroes["days"]]
    assert [row["runs"]["ten_win"] for row in rows] == [1, 0, 1, 0, 1, 0, 1]
    assert [row["ten_win_days"]["sum_days"] for row in rows] == [16, 0, 14, 0, 12, 0, 10]
    assert rows[3]["outcomes"]["silver"] == rows[5]["outcomes"]["bronze"] == 1
    builds = json.loads((tmp_path / "snapshots/builds/latest.json").read_bytes())
    assert [b[2][:4] for b in builds["heroes"]["Dooley"]["builds"]] == [[7, 4, 5714, 14]]
