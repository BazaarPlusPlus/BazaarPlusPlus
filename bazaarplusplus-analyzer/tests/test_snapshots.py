import json
import re
from dataclasses import replace
from datetime import UTC, date, datetime, timedelta
from pathlib import Path

import pytest

from bazaarlens.analysis import AnalysisResources, AnalysisWindowError, select_analysis_window
from bazaarlens.facts.store import DaySeal, FactStore
from bazaarlens.locking import LockOwnershipLost, MaximumRunTimeExceeded
from bazaarlens.object_store import ObjectStoreError
from bazaarlens.products import BUILDS, HEROES
from bazaarlens.products.base import BuiltSnapshot, ContractViolation, ProductData
from bazaarlens.products.builds import BuildRank, _validate_builds, select_build_identities
from bazaarlens.products.heroes import _validate_heroes
from bazaarlens.snapshots import (
    LATEST_CACHE_CONTROL,
    LatestPublisher,
    PublicationError,
    SnapshotRunner,
    validate_snapshot,
)
from tests.fakes import MemoryObjectStore
from tests.pipeline_fixtures import CONTRACT_FIXTURES


def test_metrics_cache_control_matches_governance_registry() -> None:
    registry = json.loads(Path(__file__).parents[2].joinpath("governance/cdn.json").read_bytes())
    policy = next(
        entry
        for entry in registry["entries"]
        if entry["bucket"] == "bazaarplusplus-public"
        and entry["pattern"] == "metrics/v6/{heroes,builds}/latest.json"
    )
    assert re.sub(r"\s+", "", LATEST_CACHE_CONTROL) == re.sub(r"\s+", "", policy["cacheControl"])


def _runner(store: FactStore, **kwargs) -> SnapshotRunner:
    return SnapshotRunner(store, AnalysisResources("1GB", 1), **kwargs)


def _seal(day: date) -> DaySeal:
    return DaySeal(day.isoformat(), (), {}, day.isoformat(), reused=True)


def test_analysis_window_rejects_a_duplicate_complete_source_day() -> None:
    seal = _seal(date(2026, 8, 1))

    with pytest.raises(AnalysisWindowError, match="Duplicate"):
        select_analysis_window((seal, seal))


def test_explicit_window_anchor_uses_the_available_consecutive_suffix() -> None:
    start = date(2026, 8, 1)
    seals = tuple(_seal(start + timedelta(days=offset)) for offset in range(8))

    selected = select_analysis_window(seals, start + timedelta(days=5))
    assert selected is not None
    assert selected.start == start
    assert selected.end == start + timedelta(days=5)
    assert selected.value["days"] == 6

    selected = select_analysis_window(seals, start + timedelta(days=7))
    assert selected is not None
    assert selected.start == start + timedelta(days=1)
    assert selected.end == start + timedelta(days=7)


def test_analysis_window_never_considers_seals_before_the_source_epoch() -> None:
    start = date(2026, 8, 1)
    seals = tuple(_seal(start + timedelta(days=offset)) for offset in range(9))

    selected = select_analysis_window(seals, source_epoch=date(2026, 8, 7))

    assert selected is not None
    assert selected.start == date(2026, 8, 7)
    assert selected.end == date(2026, 8, 9)
    assert selected.value["days"] == 3
    assert (
        select_analysis_window(
            seals,
            anchor_day=date(2026, 8, 6),
            source_epoch=date(2026, 8, 7),
        )
        is None
    )


@pytest.mark.parametrize("product", [HEROES, BUILDS])
def test_snapshot_window(product):
    payload = json.loads((CONTRACT_FIXTURES / f"{product.name}.latest.json").read_bytes())
    validate_snapshot(product, payload)
    payload["window"]["days"] = 2
    with pytest.raises(ContractViolation):
        validate_snapshot(product, payload)
    payload["window"]["days"] = 1
    payload["window"]["start"] = "2026-08-09"
    with pytest.raises(ContractViolation, match="Analysis Window"):
        validate_snapshot(product, payload)


@pytest.mark.parametrize(
    ("path", "value", "reason"),
    [
        (("day",), "2026-08-09", "newest-first"),
        (("rows",), [], "canonical"),
        (("rows", 0, "outcomes", "perfect"), 1, "perfect plus gold"),
        (("rows", 0, "runs", "scored"), 13, "denominators"),
        (("rows", 0, "ten_win_days", "known_count"), 12, "Known Ten-Win"),
        (("rows", 0, "matchups", 0, "wins"), 0, "decided"),
    ],
)
def test_hero_invariants(path, value, reason):
    payload = json.loads((CONTRACT_FIXTURES / "heroes.latest.json").read_bytes())
    day = date(2026, 8, 10)
    _validate_heroes(payload, day, day, 1)
    node = payload["days"][0]
    for key in path[:-1]:
        node = node[key]
    node[path[-1]] = value
    with pytest.raises(ContractViolation, match=reason):
        _validate_heroes(payload, day, day, 1)


def test_partial_roster_passes_schema_but_fails_publication_contract():
    payload = json.loads((CONTRACT_FIXTURES / "heroes.latest.json").read_bytes())
    payload["days"][0]["rows"].pop()
    with pytest.raises(ContractViolation, match="canonical"):
        validate_snapshot(HEROES, payload)


@pytest.mark.parametrize(
    ("mutation", "reason"),
    [
        (lambda p: p["heroes"].pop("Mak"), "canonical"),
        (lambda p: p["cards"].reverse(), "Card table"),
        (lambda p: p["enchantments"].pop(0), "Enchantment"),
        (lambda p: p["heroes"]["Dooley"]["builds"][0][0].append(999), "unknown card"),
        (lambda p: p["heroes"]["Dooley"]["builds"][0][1].pop(), "layout disagree"),
        (lambda p: p["heroes"]["Dooley"]["builds"][0][1][0].__setitem__(3, 999), "unknown table"),
        (lambda p: p["heroes"]["Dooley"]["card_index"].clear(), "card_index"),
    ],
)
def test_build_invariants(mutation, reason):
    payload = json.loads((CONTRACT_FIXTURES / "builds.latest.json").read_bytes())
    day = date(2026, 8, 10)
    _validate_builds(payload, day, day, 1)
    mutation(payload)
    with pytest.raises(ContractViolation, match=reason):
        _validate_builds(payload, day, day, 1)


@pytest.mark.parametrize(
    ("cache", "mime", "upload"),
    [
        (LATEST_CACHE_CONTROL, "application/json", False),
        ("no-store", "application/json", True),
        (LATEST_CACHE_CONTROL, "text/plain", True),
    ],
)
def test_latest_metadata(cache, mime, upload):
    store = MemoryObjectStore()
    key = HEROES.public_key
    snap = BuiltSnapshot("heroes", key, b"new", {})
    store.put(key, snap.content, cache_control=cache, content_type=mime)
    store.requests.clear()
    assert LatestPublisher(store).replace(HEROES, snap) is upload
    assert store.requests == [("stat", key)] + ([("put", key), ("get", key)] if upload else [])
    assert store.objects[key].stat.cache_control == LATEST_CACHE_CONTROL
    assert store.objects[key].stat.content_type == "application/json"


def test_latest_rejects_stale_readback(monkeypatch):
    store = MemoryObjectStore()
    key = HEROES.public_key
    monkeypatch.setattr(store, "get", lambda k: replace(store.objects[k], body=b"old"))
    with pytest.raises(PublicationError, match="did not confirm"):
        LatestPublisher(store).replace(HEROES, BuiltSnapshot("heroes", key, b"new", {}))


def test_product_validation_failure_preserves_old_object_and_does_not_block_other_product(
    nine_sealed_days: Path,
) -> None:
    store = FactStore(nine_sealed_days)
    window = select_analysis_window(store.seals())
    assert window is not None
    previous = b'{"old":"heroes"}\n'
    local = store.root / HEROES.local_relpath
    local.parent.mkdir(parents=True, exist_ok=True)
    local.write_bytes(previous)
    objects = MemoryObjectStore()
    objects.put(
        HEROES.public_key,
        previous,
        cache_control="public,max-age=60,must-revalidate",
        content_type="application/json",
    )
    invalid_heroes = replace(
        HEROES, build=lambda *_args: ProductData({"invalid": True}, HEROES.empty_counts())
    )
    runner = _runner(store, object_store=objects)

    failed = runner.ensure(invalid_heroes, window)
    succeeded = runner.ensure(BUILDS, window)

    assert isinstance(failed.error, ContractViolation)
    assert not failed.local_saved and not failed.remote_confirmed
    assert failed.phase == "build"
    assert local.read_bytes() == previous
    assert objects.get(HEROES.public_key).body == previous
    assert succeeded.error is None and succeeded.remote_confirmed
    assert objects.get(BUILDS.public_key).body == (store.root / BUILDS.local_relpath).read_bytes()


def test_publication_failure_preserves_successful_local_save_and_counts(
    nine_sealed_days: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    store = FactStore(nine_sealed_days)
    window = select_analysis_window(store.seals())
    assert window is not None
    objects = MemoryObjectStore()
    failure = ObjectStoreError("fixture upload failed")

    def fail_put(*_args, **_kwargs):
        raise failure

    original_put = objects.put
    monkeypatch.setattr(objects, "put", fail_put)
    runner = _runner(store, object_store=objects)
    result = runner.ensure(HEROES, window)

    assert result.error is failure and result.phase == "publish"
    assert result.local_saved and not result.remote_confirmed and not result.uploaded
    assert result.counts != HEROES.empty_counts()
    assert json.loads((store.root / HEROES.local_relpath).read_bytes())["window"] == window.value
    assert objects.get(HEROES.public_key) is None
    monkeypatch.setattr(objects, "put", original_put)
    recovered = runner.ensure(HEROES, window)
    assert recovered.error is None and recovered.reused and recovered.uploaded
    assert recovered.counts == result.counts


def test_ownership_loss_stops_before_local_or_remote_replacement(nine_sealed_days: Path) -> None:
    store = FactStore(nine_sealed_days)
    window = select_analysis_window(store.seals())
    assert window is not None
    local = store.root / HEROES.local_relpath
    previous = b'{"old":"heroes"}\n'
    local.parent.mkdir(parents=True, exist_ok=True)
    local.write_bytes(previous)
    objects = MemoryObjectStore()

    def lost_ownership():
        raise LockOwnershipLost("fixture owner replaced")

    runner = _runner(store, object_store=objects, ownership_check=lost_ownership)
    with pytest.raises(LockOwnershipLost, match="fixture owner replaced"):
        runner.ensure(HEROES, window)

    assert local.read_bytes() == previous
    assert objects.requests == []


@pytest.mark.parametrize("failure_type", (ValueError, OSError))
def test_observer_failure_after_publication_is_fatal_and_preserves_completed_writes(
    nine_sealed_days: Path, failure_type: type[Exception]
) -> None:
    store = FactStore(nine_sealed_days)
    window = select_analysis_window(store.seals())
    assert window is not None
    objects = MemoryObjectStore()
    failure = failure_type("fixture observer failed")

    def observe(result):
        if result.remote_confirmed:
            raise failure

    with pytest.raises(failure_type) as raised:
        _runner(store, object_store=objects).ensure(HEROES, window, on_progress=observe)

    assert raised.value is failure
    assert objects.get(HEROES.public_key).body == (store.root / HEROES.local_relpath).read_bytes()


def test_top_500_then_coverage_appends_only_highest_ranked_uncovered_build() -> None:
    leaders = [
        BuildRank(("zzzz",), 104, 1, None),
        BuildRank(("yyyy",), 103, 4, None),
        BuildRank(("xxxx",), 103, 3, 8),
        BuildRank(("bbbb",), 103, 3, 9),
        BuildRank(("cccc",), 103, 3, 9),
        BuildRank(("aaaa",), 103, 3, None),
    ]
    core = leaders + [BuildRank((f"m{i:03}",), 100, 1, 10) for i in range(494)]
    winner = ("zzzz", "rare", "rare2")
    tail = [
        BuildRank(("aaaa", "rare"), 80, 5, 1),
        BuildRank(winner, 90, 1, None),
        # Best for rare2 alone, but processing rare first already covered both cards.
        BuildRank(("bbbb", "rare2"), 95, 6, 2),
    ]
    assert select_build_identities(tail + core[::-1]) == (*(r.identity for r in core), winner)


@pytest.mark.parametrize("product", [HEROES, BUILDS], ids=lambda product: product.name)
def test_unchanged_inputs_reuse_bytes_across_clocks_and_recover_remote(
    nine_sealed_days: Path, monkeypatch: pytest.MonkeyPatch, product
) -> None:
    store = FactStore(nine_sealed_days)
    window = select_analysis_window(store.seals())
    assert window is not None
    objects = MemoryObjectStore()
    runner = _runner(store, object_store=objects, clock=lambda: datetime(2026, 8, 16, tzinfo=UTC))
    first = runner.ensure(product, window, publish=False)
    assert first.local_saved and not first.reused and not first.remote_confirmed
    path = store.root / product.local_relpath
    original = path.read_bytes()
    original_mtime = path.stat().st_mtime_ns

    def unexpected_build(*_args):
        raise AssertionError("Unchanged inputs must not open DuckDB or rebuild")

    monkeypatch.setattr(runner, "build", unexpected_build)
    runner.clock = lambda: datetime(2026, 8, 17, tzinfo=UTC)
    recovered = runner.ensure(product, window)
    assert recovered.error is None and recovered.reused and recovered.uploaded
    assert recovered.local_saved and recovered.remote_confirmed
    repeated = runner.ensure(product, window)
    assert repeated.error is None and repeated.reused and not repeated.uploaded
    assert repeated.remote_confirmed and repeated.local_saved and repeated.phase == "complete"
    assert repeated.counts == first.counts
    assert path.read_bytes() == original and path.stat().st_mtime_ns == original_mtime
    assert objects.put_keys() == [product.public_key]
    objects.objects.clear()
    repaired = runner.ensure(product, window)
    assert repaired.error is None and repaired.reused and repaired.uploaded
    assert objects.get(product.public_key).body == original


@pytest.mark.parametrize("changed", ["code", "contract", "seal", "window"])
def test_snapshot_rebuilds_when_an_input_identity_changes(
    nine_sealed_days: Path, monkeypatch: pytest.MonkeyPatch, changed: str
) -> None:
    from bazaarlens import snapshots

    store = FactStore(nine_sealed_days)
    window = select_analysis_window(store.seals())
    assert window is not None
    product = HEROES
    runner = _runner(store)
    assert runner.ensure(product, window).error is None
    if changed == "code":
        monkeypatch.setattr(snapshots, "code_sha256", lambda: "0" * 64)
    elif changed == "contract":
        original_contract = snapshots.contract_bytes

        def changed_contract(name):
            payload = json.loads(original_contract(name))
            if name == product.schema_file:
                payload["description"] = "A changed contract identity"
            return json.dumps(payload).encode()

        monkeypatch.setattr(snapshots, "contract_bytes", changed_contract)
    elif changed == "seal":
        window = replace(
            window, seals=(replace(window.seals[0], day_seal_sha256="f" * 64), *window.seals[1:])
        )
    else:
        window = select_analysis_window(store.seals(), window.end - timedelta(days=1))
        assert window is not None
    result = runner.ensure(product, window)
    assert result.error is None and result.local_saved and not result.reused


@pytest.mark.parametrize("damage", ["missing", "malformed", "digest", "counts", "payload"])
def test_unusable_local_cache_rebuilds_without_publishing_damaged_bytes(
    nine_sealed_days: Path, damage: str
) -> None:
    import hashlib

    store = FactStore(nine_sealed_days)
    window = select_analysis_window(store.seals())
    assert window is not None
    product = HEROES
    objects = MemoryObjectStore()
    runner = _runner(store, object_store=objects)
    assert runner.ensure(product, window, publish=False).error is None
    path = store.root / product.local_relpath
    sidecar = path.with_suffix(".inputs.json")
    if damage == "missing":
        sidecar.unlink()
    elif damage == "malformed":
        sidecar.write_text("[]")
    elif damage == "digest":
        path.write_bytes(b"{}")
    else:
        evidence = json.loads(sidecar.read_bytes())
        if damage == "counts":
            evidence["counts"]["participating_runs"] = True
        else:
            path.write_bytes(b"{}")
            evidence["content_sha256"] = hashlib.sha256(b"{}").hexdigest()
        sidecar.write_text(json.dumps(evidence))
    result = runner.ensure(product, window)
    assert result.error is None and not result.reused and result.uploaded
    assert json.loads(objects.get(product.public_key).body)["window"] == window.value


def test_cache_hit_does_not_hide_missing_facts(nine_sealed_days: Path) -> None:
    from bazaarlens.facts.store import FactStoreError

    store = FactStore(nine_sealed_days)
    window = select_analysis_window(store.seals())
    assert window is not None
    runner = _runner(store)
    assert runner.ensure(HEROES, window).error is None
    paths = store.hour_paths(seal.source_day for seal in window.seals)
    paths["runs"][0].unlink()
    result = runner.ensure(HEROES, window)
    assert isinstance(result.error, FactStoreError)
    assert not result.local_saved and not result.remote_confirmed


def test_interrupted_sidecar_save_retains_local_evidence_and_recovers(
    nine_sealed_days: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    from bazaarlens import snapshots

    store = FactStore(nine_sealed_days)
    window = select_analysis_window(store.seals())
    assert window is not None
    product = HEROES
    runner = _runner(store)
    original_replace = snapshots.atomic_replace

    def fail_sidecar(path, content, **kwargs):
        if path.name.endswith(".inputs.json"):
            raise OSError("fixture sidecar save failed")
        original_replace(path, content, **kwargs)

    with monkeypatch.context() as patch:
        patch.setattr(snapshots, "atomic_replace", fail_sidecar)
        result = runner.ensure(product, window)
    assert isinstance(result.error, OSError)
    assert result.local_saved and result.counts != product.empty_counts()
    assert not result.remote_confirmed
    recovered = runner.ensure(product, window)
    assert recovered.error is None and recovered.local_saved and not recovered.reused
    assert runner.ensure(product, window).reused


@pytest.mark.parametrize("error_type", [LockOwnershipLost, MaximumRunTimeExceeded])
def test_cached_snapshot_still_honors_ownership_and_runtime_budget(
    nine_sealed_days: Path, error_type
) -> None:
    store = FactStore(nine_sealed_days)
    window = select_analysis_window(store.seals())
    assert window is not None
    objects = MemoryObjectStore()
    runner = _runner(store, object_store=objects)
    assert runner.ensure(HEROES, window, publish=False).error is None
    path = store.root / HEROES.local_relpath
    before = path.stat().st_mtime_ns

    def stopped():
        raise error_type("fixture run stopped")

    runner.ownership_check = stopped
    with pytest.raises(error_type):
        runner.ensure(HEROES, window)
    assert path.stat().st_mtime_ns == before
    assert not objects.requests
