"""Operator CLI for healing, two-product publication, status, verification, and Daily Highlights."""

import json

import click

from bazaarlens.analysis import AnalysisResources, AnalysisWindowError
from bazaarlens.bundle_source import BundleSource
from bazaarlens.config import ConfigurationError, load_config
from bazaarlens.driver import PipelineDriver
from bazaarlens.facts.store import FactStore, FactStoreError, parse_source_day
from bazaarlens.highlights import HighlightsError, build_highlights
from bazaarlens.locking import LockHeld, LockOwnershipLost
from bazaarlens.object_store import ObjectStoreError, R2ObjectStore
from bazaarlens.operational_evidence import read_status
from bazaarlens.products import PRODUCTS
from bazaarlens.products.base import ContractViolation
from bazaarlens.snapshots import PublicationError, validate_snapshot


@click.group()
def main() -> None:
    """bazaarlens — Analyzer pipeline."""


@main.command("run")
@click.option("--heal-days", type=click.IntRange(min=1), default=8, show_default=True)
@click.option("--anchor-day", type=str)
@click.option("--no-publish", is_flag=True, help="Build local snapshots without publishing.")
@click.option("--quiet", is_flag=True, help="Suppress progress; keep the final summary.")
def run_command(
    heal_days: int,
    anchor_day: str | None,
    no_publish: bool,
    quiet: bool,
) -> None:
    """Heal Source Hours and publish production snapshots unless --no-publish is set."""
    try:
        if anchor_day is not None:
            parse_source_day(anchor_day)
        config = load_config(require_object_store=not no_publish)
        assert config.api_base_url is not None and config.sync_token is not None
        with BundleSource(
            api_base_url=config.api_base_url,
            sync_token=config.sync_token,
            retention_days=config.bundle_retention_days,
            download_concurrency=config.download_concurrency,
            lookahead=config.download_lookahead,
        ) as source:
            summary = PipelineDriver(
                config.data_root,
                source=source,
                source_epoch=config.source_epoch,
                max_run_seconds=config.max_run_seconds,
                duckdb_memory_limit=config.duckdb_memory_limit,
                duckdb_threads=config.duckdb_threads,
                fact_retention_days=config.fact_retention_days,
                object_store=None if no_publish else _object_store(config),
            ).run(
                heal_days=heal_days,
                anchor_day=anchor_day,
                publish=not no_publish,
                progress_callback=None if quiet else click.echo,
                error_callback=lambda message: click.echo(message, err=True),
            )
        click.echo(json.dumps(summary.report, sort_keys=True, separators=(",", ":")))
        click.echo(
            f"{summary.outcome}: {summary.hours_ingested} hours ingested, "
            f"{summary.days_sealed} days sealed, "
            f"{summary.days_abandoned} days abandoned"
        )
        if summary.exit_code:
            raise click.exceptions.Exit(summary.exit_code)
    except LockHeld:
        raise click.exceptions.Exit(3) from None
    except (ConfigurationError, ValueError) as error:
        raise click.UsageError(str(error)) from None
    except LockOwnershipLost as error:
        raise click.ClickException(str(error)) from None
    except (PublicationError, AnalysisWindowError, ContractViolation, ObjectStoreError) as error:
        raise click.ClickException(str(error)) from None


@main.command("status")
@click.option("json_output", "--json", is_flag=True, help="Emit machine-readable JSON.")
def status_command(json_output: bool) -> None:
    """Show the last atomic local health snapshot."""
    try:
        config = load_config(require_source=False)
        value = read_status(config.data_root, source_epoch=config.source_epoch)
    except ConfigurationError as error:
        raise click.UsageError(str(error)) from None
    except Exception as error:
        raise click.ClickException(str(error)) from None
    if json_output:
        click.echo(json.dumps(value, sort_keys=True, separators=(",", ":")))
        return
    facts = value["facts"]
    last = value.get("last_run")
    click.echo(f"newest sealed day: {facts.get('newest_sealed_day') or '-'}")
    click.echo(f"abandoned days: {len(facts.get('abandoned_days', []))}")
    current = value.get("current_run")
    if isinstance(current, dict):
        click.echo(
            f"current run: {current.get('run_id') or '-'} "
            f"phase={current.get('phase') or '-'} step={current.get('step') or '-'} "
            f"hour={current.get('current_hour') or '-'} "
            f"hours={current.get('hours_done', 0)}/{current.get('hours_planned', 0)}"
        )
    click.echo(f"last outcome: {last.get('outcome') if isinstance(last, dict) else '-'}")


@main.command("verify")
@click.option("--day", type=str, help="Verify one Source Day (YYYY-MM-DD).")
@click.option("--deep", is_flag=True, help="Also validate local consumer snapshots.")
def verify_command(day: str | None, deep: bool) -> None:
    """Re-hash committed Parquet and optionally validate local snapshots."""
    try:
        if day is not None:
            parse_source_day(day)
        config = load_config(require_source=False)
        report = FactStore(config.data_root).verify(day, deep=deep)
        snapshots = _validate_local_snapshots(config.data_root) if deep else 0
    except (FactStoreError, ContractViolation, json.JSONDecodeError) as error:
        raise click.ClickException(str(error)) from None
    except (ConfigurationError, ValueError) as error:
        raise click.UsageError(str(error)) from None
    suffix = f" and {snapshots} consumer snapshots" if deep else ""
    click.echo(
        f"verified {report.hours_verified} hours and {report.files_verified} Parquet files{suffix}"
    )


@main.command("highlights")
@click.option("--day", required=True, type=str, help="Complete Source Day (YYYY-MM-DD).")
def highlights_command(day: str) -> None:
    """Print one Complete Source Day's Daily Highlights as JSON; they name players."""
    try:
        config = load_config(require_source=False)
        value = build_highlights(
            FactStore(config.data_root),
            day,
            AnalysisResources(config.duckdb_memory_limit, config.duckdb_threads),
        )
    except (ConfigurationError, ValueError) as error:
        raise click.UsageError(str(error)) from None
    except (HighlightsError, FactStoreError) as error:
        raise click.ClickException(str(error)) from None
    click.echo(json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":")))


def _validate_local_snapshots(data_root) -> int:
    count = 0
    for product in PRODUCTS:
        path = data_root / product.local_relpath
        if not path.is_file():
            continue
        value = json.loads(path.read_bytes())
        if not isinstance(value, dict):
            raise ContractViolation(f"Local {product.name} snapshot root must be an object")
        validate_snapshot(product, value)
        count += 1
    return count


def _object_store(config):
    assert config.cloudflare_account_id is not None
    assert config.cloudflare_api_token is not None
    assert config.r2_bucket is not None
    return R2ObjectStore(
        account_id=config.cloudflare_account_id,
        bucket=config.r2_bucket,
        api_token=config.cloudflare_api_token,
        prefix=config.r2_prefix,
    )


if __name__ == "__main__":
    main()
