import json
from pathlib import Path

from jsonschema import Draft202012Validator


def test_heroes_schema_accepts_a_new_hero_without_a_schema_edit() -> None:
    schema = json.loads(Path("contracts/v6/heroes.schema.json").read_bytes())
    payload = {
        "schema_version": 1,
        "kind": "hero_metrics",
        "generated_at": "2026-08-11T00:30:00Z",
        "window": {"start": "2026-08-10", "end": "2026-08-10", "days": 1},
        "days": [
            {
                "day": "2026-08-10",
                "rows": [
                    {
                        "hero": "NinthHero",
                        "segment": "legend",
                        "runs": {"completed": 0, "scored": 0, "ten_win": 0},
                        "outcomes": {"perfect": 0, "gold": 0, "silver": 0, "bronze": 0},
                        "ten_win_days": {"known_count": 0, "sum_days": 0},
                        "matchups": [
                            {"opponent_hero": "NinthHero", "decided": 1, "wins": 0, "losses": 1}
                        ],
                    }
                ],
            }
        ],
    }
    assert list(Draft202012Validator(schema).iter_errors(payload)) == []
