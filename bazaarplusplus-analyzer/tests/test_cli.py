import json
from datetime import UTC, datetime
from functools import partial
from pathlib import Path

from click.testing import CliRunner

import bazaarlens.cli as cli
from bazaarlens.bundle_source import RetryableSourceError
from bazaarlens.config import Config
from bazaarlens.driver import PipelineDriver
from bazaarlens.locking import DirectoryLock
from tests.fakes import MemoryObjectStore


class FailedContextSource:
    def __init__(self, **_kwargs) -> None:
        pass

    def __enter__(self):
        return self

    def __exit__(self, *_args) -> None:
        pass

    def hour_index(self, _source_hour):
        raise RetryableSourceError("fixture_retryable", "fixture failed")

    def stream(self, _index):
        raise AssertionError("A failed index must never be streamed")


def _config(root: Path) -> Config:
    return Config(root, "https://api.invalid", "test-token")


def test_cli_preserves_usage_lock_and_partial_exit_codes(tmp_path: Path, monkeypatch) -> None:
    now = datetime(2026, 8, 7, 1, 1, tzinfo=UTC)
    monkeypatch.setattr(cli, "load_config", lambda **_kwargs: _config(tmp_path))
    monkeypatch.setattr(cli, "BundleSource", FailedContextSource)
    monkeypatch.setattr(cli, "PipelineDriver", partial(PipelineDriver, clock=lambda: now))
    monkeypatch.setattr(cli, "_object_store", lambda _config: MemoryObjectStore())
    runner = CliRunner()

    assert runner.invoke(cli.main, ["run", "--heal-days", "0"]).exit_code == 2
    holder = DirectoryLock(tmp_path, "held-by-test", heartbeat_interval=60)
    holder.acquire()
    try:
        assert runner.invoke(cli.main, ["run"]).exit_code == 3
    finally:
        holder.release()
    partial_result = runner.invoke(cli.main, ["run", "--heal-days", "1", "--quiet"])
    assert partial_result.exit_code == 4
    assert "source hour failed: 2026-08-07T00 (fixture_retryable)" in partial_result.output


def test_cli_status_text_shows_live_current_run_progress(tmp_path: Path, monkeypatch) -> None:
    status = {
        "facts": {"newest_sealed_day": None, "abandoned_days": []},
        "current_run": {
            "run_id": "live-run",
            "phase": "heal",
            "step": "ingest",
            "current_hour": "2026-08-07T00",
            "hours_done": 1,
            "hours_planned": 2,
        },
        "last_run": {"outcome": "ok"},
    }
    (tmp_path / "status.json").write_text(json.dumps(status))
    monkeypatch.setattr(cli, "load_config", lambda **_kwargs: Config(tmp_path, None, None))

    result = CliRunner().invoke(cli.main, ["status"])

    assert result.exit_code == 0
    assert (
        "current run: live-run phase=heal step=ingest hour=2026-08-07T00 hours=1/2" in result.output
    )


def test_verify_day_deep(nine_sealed_days, monkeypatch):
    from tests.pipeline_fixtures import CONTRACT_FIXTURES

    monkeypatch.setattr(cli, "load_config", lambda **kw: _config(nine_sealed_days))
    path = nine_sealed_days / "snapshots/heroes/latest.json"
    path.parent.mkdir(parents=True)
    path.write_bytes((CONTRACT_FIXTURES / "heroes.latest.json").read_bytes())
    args = ["verify", "--day", "2026-08-10", "--deep"]
    result = CliRunner().invoke(cli.main, args)
    assert result.exit_code == 0 and "verified 24 hours" in result.output
    assert "1 consumer snapshots" in result.output
    path.write_text("{")
    assert CliRunner().invoke(cli.main, args).exit_code == 1
    path.write_text("{}")
    result = CliRunner().invoke(cli.main, args)
    assert result.exit_code == 1 and "heroes snapshot failed" in result.output


def test_highlights_day(nine_sealed_days, monkeypatch):
    monkeypatch.setattr(cli, "load_config", lambda **kw: _config(nine_sealed_days))
    result = CliRunner().invoke(cli.main, ["highlights", "--day", "2026-08-10"])
    assert result.exit_code == 0
    data = json.loads(result.output)
    assert data["day"] == "2026-08-10"
    assert data["players"] == data["ten_win_runs"] == 1
    assert data["hourly_runs"] == [1] + [0] * 23
