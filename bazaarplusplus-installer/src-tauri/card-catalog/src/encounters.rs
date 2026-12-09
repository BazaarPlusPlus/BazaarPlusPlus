use crate::json::{canonical, hex, ordered_object};
use crate::text::{
    load_translations, normalize_newlines, resolve_step_description, strip, text_column, GameCards,
    LOCALES, TIER_ORDER,
};
use anyhow::{anyhow, bail, Context, Result};
use rusqlite::Connection;
use serde_json::{json, Map, Value};
use sha2::Digest;
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};
use std::path::Path;

/// A previously written Encounter Catalog, to keep encounters GameData no longer has.
pub struct PreviousEncounters<'a> {
    pub dir: &'a Path,
    pub encounters: &'a Map<String, Value>,
}

/// Write `encounters-<locale>-<digest>.json` for each locale and return the file names.
pub(crate) fn write_encounters(
    db: &Connection,
    game_cards: &GameCards,
    translations: &Path,
    previous: Option<&PreviousEncounters<'_>>,
    output: &Path,
) -> Result<BTreeMap<String, String>> {
    let zh_table = load_translations(translations)?;
    let tooltips: String = db
        .query_row("SELECT data FROM tooltips", [], |r| text_column(r, 0))
        .unwrap_or_else(|_| "{}".to_owned());
    let keywords = ordered_object(&tooltips).unwrap_or_default();
    let monsters = read_monsters(db)?;
    let definitions_by_id: HashMap<&str, &Value> = game_cards
        .definitions
        .iter()
        .map(|(id, val)| (id.as_str(), val))
        .collect();
    let card_types_by_id: HashMap<&str, &str> = game_cards
        .cards
        .iter()
        .map(|(id, kind, _)| (id.as_str(), kind.as_str()))
        .collect();

    let card_meta = build_card_meta(&game_cards.definitions);
    let canonical_visible = select_codex_visible(
        &game_cards.encounters,
        &monsters,
        &card_types_by_id,
        &game_cards.steps,
    );

    let mut files = BTreeMap::new();
    for locale in LOCALES {
        let mut encounters = BTreeMap::new();
        for (id, card) in &game_cards.encounters {
            let built = build_encounter(
                id,
                card,
                locale,
                &zh_table,
                &keywords,
                &monsters,
                &definitions_by_id,
                &card_types_by_id,
                &game_cards.steps,
                canonical_visible.contains(id.as_str()),
            );
            encounters.insert(id.clone(), built);
        }

        if let Some(previous) = previous {
            if let Some(filename) = previous.encounters.get(locale).and_then(Value::as_str) {
                merge_previous(
                    previous.dir,
                    filename,
                    locale,
                    &game_cards.current,
                    &mut encounters,
                )?;
            }
        }

        let payload = json!({
            "version": 1,
            "locale": locale,
            "cardMeta": card_meta,
            "encounters": encounters,
        });
        let data = canonical(&payload);
        let filename = crate::write_immutable(
            output,
            &format!("encounters-{locale}-"),
            ".json",
            data.as_bytes(),
        )?;
        files.insert(locale.to_owned(), filename);
    }
    Ok(files)
}

fn read_monsters(db: &Connection) -> Result<HashMap<String, Value>> {
    let has_table: bool = db
        .query_row(
            "SELECT 1 FROM sqlite_master WHERE type='table' AND name='monsters'",
            [],
            |_| Ok(true),
        )
        .unwrap_or(false);
    let mut monsters = HashMap::new();
    if !has_table {
        return Ok(monsters);
    }
    let mut stmt = db.prepare("SELECT id, data FROM monsters")?;
    let mut rows = stmt.query([])?;
    while let Some(row) = rows.next()? {
        let id = text_column(row, 0)?;
        let raw = text_column(row, 1)?;
        if let Ok(data) = serde_json::from_str::<Value>(&raw) {
            monsters.insert(id, data);
        }
    }
    Ok(monsters)
}

/// Compact per-card filter metadata for shop/trainer offer-pool evaluation in the browser.
fn build_card_meta(definitions: &[(String, Value)]) -> BTreeMap<String, Value> {
    let mut out = BTreeMap::new();
    for (id, card) in definitions {
        let mut entry = Map::new();
        let hidden_tags: Vec<Value> = card
            .get("HiddenTags")
            .and_then(Value::as_array)
            .map(|arr| {
                arr.iter()
                    .filter_map(Value::as_str)
                    .filter(|s| !s.is_empty())
                    .map(|s| json!(s))
                    .collect()
            })
            .unwrap_or_default();
        if !hidden_tags.is_empty() {
            entry.insert("hiddenTags".into(), Value::Array(hidden_tags));
        }
        if let Some(elig) = card.get("SpawningEligibility").and_then(Value::as_str) {
            if elig != "Always" {
                entry.insert("eligible".into(), json!(elig));
            }
        }
        let enchantable = card
            .get("Enchantments")
            .and_then(Value::as_object)
            .is_some_and(|m| !m.is_empty());
        if enchantable {
            entry.insert("enchantable".into(), json!(true));
        }
        if !entry.is_empty() {
            out.insert(id.clone(), Value::Object(entry));
        }
    }
    out
}

fn localized_field(
    card: &Value,
    field: &str,
    locale: &str,
    zh_table: &HashMap<String, String>,
) -> Option<String> {
    let obj = card.get("Localization")?.get(field)?;
    if locale != "en" {
        if let Some(key) = obj
            .get("Key")
            .and_then(Value::as_str)
            .map(str::trim)
            .filter(|k| !k.is_empty())
        {
            if let Some(translated) = zh_table
                .get(key)
                .map(|s| normalize_newlines(strip(s)))
                .filter(|s| !s.is_empty())
            {
                return Some(translated);
            }
        }
    }
    obj.get("Text")
        .and_then(Value::as_str)
        .map(|s| normalize_newlines(strip(s)))
        .filter(|s| !s.is_empty())
}

fn is_internal_or_debug_name(internal_name: &str) -> bool {
    let lower = internal_name.to_ascii_lowercase();
    lower.contains("tutorial")
        || lower.contains("[debug]")
        || lower.contains("[disabled]")
        || lower.contains("qa test")
        || lower.contains("test subject")
        || lower.contains("training dummy")
        || lower.contains("pvp encounter")
        || lower.contains("(start run)")
        || lower.starts_with("test ")
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord, Hash)]
enum EncounterKind {
    Monster,
    Trainer,
    Merchant,
    Event,
    Pedestal,
}

impl EncounterKind {
    fn as_str(self) -> &'static str {
        match self {
            Self::Monster => "monster",
            Self::Trainer => "trainer",
            Self::Merchant => "merchant",
            Self::Event => "event",
            Self::Pedestal => "pedestal",
        }
    }
}

fn classify_encounter(
    card: &Value,
    card_types_by_id: &HashMap<&str, &str>,
    steps: &HashMap<String, Value>,
) -> EncounterKind {
    match card["$type"].as_str().unwrap_or_default() {
        "TCardEncounterCombat" => EncounterKind::Monster,
        "TCardEncounterPedestal" => EncounterKind::Pedestal,
        "TCardEncounterEvent" => {
            let parsed = parse_shop_context(card, card_types_by_id);
            let has_step_options = !collect_step_ids(card, steps).is_empty();
            let has_skill_query = parsed
                .as_ref()
                .is_some_and(|s| s.card_type.as_deref() == Some("Skill"));
            let has_item_query = parsed
                .as_ref()
                .is_some_and(|s| s.card_type.as_deref() == Some("Item"));
            let has_merchant_tag = card
                .get("Tags")
                .and_then(Value::as_array)
                .is_some_and(|arr| arr.iter().any(|v| v.as_str() == Some("Merchant")));
            let has_reroll = parsed.as_ref().is_some_and(|s| s.reroll.is_some());
            let is_free = parsed.as_ref().is_some_and(|s| s.is_free);
            if has_skill_query && !has_step_options {
                EncounterKind::Trainer
            } else if has_merchant_tag || (has_item_query && has_reroll && !is_free) {
                EncounterKind::Merchant
            } else {
                EncounterKind::Event
            }
        }
        _ => EncounterKind::Event,
    }
}

fn select_codex_visible<'a>(
    encounters: &'a [(String, Value)],
    monsters: &HashMap<String, Value>,
    card_types_by_id: &HashMap<&str, &str>,
    steps: &HashMap<String, Value>,
) -> HashSet<&'a str> {
    // Group candidates by (kind, dedup_key) and pick the best canonical entry.
    // Monsters distinguish variants by (title, level, tier) so Silver/Gold variants remain distinct.
    let mut best: HashMap<(EncounterKind, String), (&'a str, i32)> = HashMap::new();

    for (id, card) in encounters {
        let eligibility = card
            .get("SpawningEligibility")
            .and_then(Value::as_str)
            .unwrap_or("Always");
        if eligibility == "Never" {
            continue;
        }
        let internal_name = card
            .get("InternalName")
            .and_then(Value::as_str)
            .map(strip)
            .unwrap_or_default();
        if is_internal_or_debug_name(internal_name) {
            continue;
        }
        let title = card
            .get("Localization")
            .and_then(|l| l.get("Title"))
            .and_then(|t| t.get("Text"))
            .and_then(Value::as_str)
            .map(strip)
            .unwrap_or_default();
        if title.is_empty() {
            continue;
        }
        let kind = classify_encounter(card, card_types_by_id, steps);
        if kind == EncounterKind::Monster {
            let monster_id = card
                .get("CombatantType")
                .and_then(|c| c.get("MonsterTemplateId"))
                .and_then(Value::as_str);
            if !monster_id.is_some_and(|mid| monsters.contains_key(mid)) {
                continue;
            }
        }
        if kind == EncounterKind::Event {
            // Skip bare level-up/reward events without step options, spawns, or descriptions.
            let step_ids = collect_step_ids(card, steps);
            let spawns = collect_spawn_ids(card, card_types_by_id);
            let desc = card
                .get("Localization")
                .and_then(|l| l.get("Description"))
                .and_then(|d| d.get("Text"))
                .and_then(Value::as_str)
                .map(strip)
                .unwrap_or_default();
            if step_ids.is_empty() && spawns.is_empty() && desc.is_empty() {
                continue;
            }
            if internal_name.contains("(Level Up)") && step_ids.is_empty() {
                continue;
            }
        }

        let dedup_key = if kind == EncounterKind::Monster {
            let lvl = monster_level(card, monsters);
            let tier = card
                .get("StartingTier")
                .and_then(Value::as_str)
                .unwrap_or_default();
            format!("{}|{}|{}", title.to_ascii_lowercase(), lvl, tier)
        } else {
            title.to_ascii_lowercase()
        };

        let mut score = 0i32;
        if eligibility == "Always" {
            score += 100;
        }
        if !internal_name.contains("(Level Up)") {
            score += 20;
        }
        if !internal_name.contains('[') {
            score += 10;
        }
        if card
            .get("ArtKey")
            .and_then(Value::as_str)
            .is_some_and(|k| !k.is_empty() && !k.eq_ignore_ascii_case("invalid"))
        {
            score += 15;
        }
        if card
            .get("Localization")
            .and_then(|l| l.get("Description"))
            .and_then(|d| d.get("Text"))
            .and_then(Value::as_str)
            .is_some_and(|t| !strip(t).is_empty())
        {
            score += 5;
        }

        best.entry((kind, dedup_key))
            .and_modify(|(cur_id, cur_score)| {
                if score > *cur_score || (score == *cur_score && id.as_str() < *cur_id) {
                    *cur_id = id.as_str();
                    *cur_score = score;
                }
            })
            .or_insert((id.as_str(), score));
    }

    best.into_values().map(|(id, _)| id).collect()
}

fn monster_level(card: &Value, monsters: &HashMap<String, Value>) -> i64 {
    let combat_level = card
        .get("CombatantType")
        .and_then(|c| c.get("Level"))
        .and_then(Value::as_i64)
        .unwrap_or(0);
    if combat_level > 0 {
        return combat_level;
    }
    card.get("CombatantType")
        .and_then(|c| c.get("MonsterTemplateId"))
        .and_then(Value::as_str)
        .and_then(|mid| monsters.get(mid))
        .and_then(|m| m.get("Player"))
        .and_then(|p| p.get("Attributes"))
        .and_then(|a| a.get("Level"))
        .and_then(Value::as_i64)
        .unwrap_or(0)
}

#[expect(
    clippy::too_many_arguments,
    reason = "assembling one encounter combines card, monster, step and translation lookups"
)]
fn build_encounter(
    id: &str,
    card: &Value,
    locale: &'static str,
    zh_table: &HashMap<String, String>,
    keywords: &[(String, Value)],
    monsters: &HashMap<String, Value>,
    definitions_by_id: &HashMap<&str, &Value>,
    card_types_by_id: &HashMap<&str, &str>,
    steps: &HashMap<String, Value>,
    codex_visible: bool,
) -> Value {
    let kind = classify_encounter(card, card_types_by_id, steps);
    let internal_name = card
        .get("InternalName")
        .and_then(Value::as_str)
        .map(strip)
        .unwrap_or_default();
    let title = localized_field(card, "Title", locale, zh_table)
        .unwrap_or_else(|| internal_name.to_owned());
    let description = resolve_step_description(card, locale, zh_table, keywords)
        .or_else(|| localized_field(card, "Description", locale, zh_table));
    let tier = card
        .get("StartingTier")
        .and_then(Value::as_str)
        .filter(|t| TIER_ORDER.contains(t));
    let heroes: Vec<Value> = card
        .get("Heroes")
        .and_then(Value::as_array)
        .map(|arr| {
            arr.iter()
                .filter_map(Value::as_str)
                .filter(|s| !s.is_empty())
                .map(|s| json!(s))
                .collect()
        })
        .unwrap_or_default();
    let eligibility = card
        .get("SpawningEligibility")
        .and_then(Value::as_str)
        .unwrap_or("Always");
    let (min_day, max_day) = extract_day_bounds(card);

    let mut out = Map::new();
    out.insert("kind".into(), json!(kind.as_str()));
    out.insert("title".into(), json!(title));
    if !internal_name.is_empty() && internal_name != title {
        out.insert("internalName".into(), json!(internal_name));
    }
    if let Some(desc) = description {
        out.insert("description".into(), json!(desc));
    }
    if let Some(tier) = tier {
        out.insert("tier".into(), json!(tier));
    }
    if !heroes.is_empty() {
        out.insert("heroes".into(), Value::Array(heroes));
    }
    if eligibility != "Always" {
        out.insert("eligibility".into(), json!(eligibility));
    }
    if codex_visible {
        out.insert("codexVisible".into(), json!(true));
    }
    if let Some(day) = min_day {
        out.insert("minDay".into(), json!(day));
    }
    if let Some(day) = max_day {
        out.insert("maxDay".into(), json!(day));
    }

    match kind {
        EncounterKind::Monster => {
            if let Some(monster_val) = build_monster(card, monsters, definitions_by_id) {
                out.insert("monster".into(), monster_val);
            }
        }
        EncounterKind::Trainer | EncounterKind::Merchant => {
            if let Some(shop) = parse_shop_context(card, card_types_by_id) {
                out.insert("shop".into(), shop.to_json());
            }
        }
        EncounterKind::Event => {
            let step_ids = collect_step_ids(card, steps);
            if !step_ids.is_empty() {
                let mut options = Vec::new();
                for sid in step_ids {
                    if let Some(step) = steps.get(sid.as_str()) {
                        options.push(build_step_option(&sid, step, locale, zh_table, keywords));
                    }
                }
                if !options.is_empty() {
                    out.insert("options".into(), Value::Array(options));
                }
            }
            let spawns = collect_spawn_ids(card, card_types_by_id);
            if !spawns.is_empty() {
                out.insert(
                    "spawns".into(),
                    Value::Array(spawns.into_iter().map(|s| json!(s)).collect()),
                );
            }
            if let Some(shop) = parse_shop_context(card, card_types_by_id) {
                if !shop.groups.is_empty() {
                    out.insert("shop".into(), shop.to_json());
                }
            }
        }
        EncounterKind::Pedestal => {
            if let Some(pedestal) = build_pedestal(card) {
                out.insert("pedestal".into(), pedestal);
            }
        }
    }

    let _ = id;
    Value::Object(out)
}

fn build_monster(
    card: &Value,
    monsters: &HashMap<String, Value>,
    definitions_by_id: &HashMap<&str, &Value>,
) -> Option<Value> {
    let monster_id = card
        .get("CombatantType")
        .and_then(|c| c.get("MonsterTemplateId"))
        .and_then(Value::as_str)?;
    let monster = monsters.get(monster_id)?;
    let player = monster.get("Player")?;
    let attrs = player.get("Attributes").and_then(Value::as_object);
    let level = monster_level(card, monsters);
    let health = attrs
        .and_then(|a| a.get("HealthMax"))
        .and_then(Value::as_i64)
        .unwrap_or(0);
    let gold = card
        .get("RewardCombatGold")
        .and_then(Value::as_i64)
        .unwrap_or(0);
    let xp = card
        .get("RewardCombatXp")
        .and_then(Value::as_i64)
        .unwrap_or(0);

    let mut board_entries: Vec<(i64, Value)> = Vec::new();
    for item in player
        .get("Hand")
        .and_then(|h| h.get("Items"))
        .and_then(Value::as_array)
        .into_iter()
        .flatten()
    {
        let Some(template_id) = item.get("TemplateId").and_then(Value::as_str) else {
            continue;
        };
        let tier = item
            .get("Tier")
            .and_then(Value::as_str)
            .filter(|t| TIER_ORDER.contains(t))
            .unwrap_or("Bronze");
        let enchant = item
            .get("EnchantmentType")
            .and_then(Value::as_str)
            .filter(|e| !e.is_empty() && *e != "None");
        let socket = item
            .get("SocketId")
            .and_then(Value::as_str)
            .and_then(|s| s.strip_prefix("Socket_"))
            .and_then(|n| n.parse::<i64>().ok())
            .unwrap_or(99);
        let overrides = item.get("Attributes").and_then(Value::as_object);

        let mut slot = Map::new();
        slot.insert("templateId".into(), json!(template_id));
        slot.insert("tier".into(), json!(tier));
        if let Some(ench) = enchant {
            slot.insert("enchant".into(), json!(ench));
        }
        if socket < 99 {
            slot.insert("socket".into(), json!(socket));
        }
        if let Some(def) = definitions_by_id.get(template_id) {
            let base_size = match def.get("Size").and_then(Value::as_str) {
                Some("Small") => 1,
                Some("Large") => 3,
                _ => 2,
            };
            let is_tiny = enchant == Some("Tiny")
                || overrides
                    .and_then(|o| o.get("Tiny"))
                    .and_then(Value::as_i64)
                    .is_some_and(|v| v > 0);
            let effective_size = if is_tiny {
                (base_size - 1).max(1)
            } else {
                base_size
            };
            slot.insert("size".into(), json!(effective_size));
            if let Some(stats) = resolve_monster_item_stats(def, tier, enchant, overrides) {
                slot.insert("stats".into(), stats);
            }
        }
        board_entries.push((socket, Value::Object(slot)));
    }
    board_entries.sort_by_key(|(socket, _)| *socket);
    let board: Vec<Value> = board_entries.into_iter().map(|(_, v)| v).collect();

    let mut skills = Vec::new();
    for skill in player
        .get("Skills")
        .and_then(Value::as_array)
        .into_iter()
        .flatten()
    {
        let Some(template_id) = skill.get("TemplateId").and_then(Value::as_str) else {
            continue;
        };
        let tier = skill
            .get("Tier")
            .and_then(Value::as_str)
            .filter(|t| TIER_ORDER.contains(t))
            .unwrap_or("Bronze");
        skills.push(json!({
            "templateId": template_id,
            "tier": tier,
        }));
    }

    let mut out = Map::new();
    out.insert("monsterId".into(), json!(monster_id));
    out.insert("level".into(), json!(level));
    out.insert("health".into(), json!(health));
    out.insert("gold".into(), json!(gold));
    out.insert("xp".into(), json!(xp));
    out.insert("board".into(), Value::Array(board));
    if !skills.is_empty() {
        out.insert("skills".into(), Value::Array(skills));
    }
    Some(Value::Object(out))
}

/// Layer `Tiers[tier].Attributes` -> `Enchantments[enchant].Attributes` -> instance overrides
/// to compute `CardStats` (`gems`, `multicast`, `ammo`) matching `@bazaarplusplus/ui`.
fn resolve_monster_item_stats(
    card_def: &Value,
    tier: &str,
    enchant: Option<&str>,
    overrides: Option<&Map<String, Value>>,
) -> Option<Value> {
    let mut merged: HashMap<String, f64> = HashMap::new();
    if let Some(tiers) = card_def.get("Tiers").and_then(Value::as_object) {
        for t in TIER_ORDER {
            if let Some(attrs) = tiers
                .get(t)
                .and_then(|v| v.get("Attributes"))
                .and_then(Value::as_object)
            {
                for (k, v) in attrs {
                    if let Some(n) = v.as_f64() {
                        merged.insert(k.clone(), n);
                    }
                }
            }
            if t == tier {
                break;
            }
        }
    }
    if let Some(ench) = enchant {
        if let Some(ench_obj) = card_def.get("Enchantments").and_then(|e| e.get(ench)) {
            if let Some(attrs) = ench_obj.get("Attributes").and_then(Value::as_object) {
                for (k, v) in attrs {
                    if let Some(n) = v.as_f64() {
                        merged.insert(k.clone(), n);
                    }
                }
            }
            if let Some(auras) = ench_obj.get("Auras").and_then(Value::as_object) {
                for aura in auras.values() {
                    let has_prereq = aura
                        .get("Prerequisites")
                        .is_some_and(|p| p.as_array().is_some_and(|a| !a.is_empty()));
                    if has_prereq {
                        continue;
                    }
                    let Some(action) = aura.get("Action").and_then(Value::as_object) else {
                        continue;
                    };
                    if action.get("$type").and_then(Value::as_str)
                        != Some("TAuraActionCardModifyAttribute")
                    {
                        continue;
                    }
                    let target = action.get("Target");
                    let targets_self = target.and_then(|t| t.get("$type")).and_then(Value::as_str)
                        == Some("TTargetCardSelf")
                        && target
                            .and_then(|t| t.get("Conditions"))
                            .is_none_or(Value::is_null);
                    if !targets_self {
                        continue;
                    }
                    let Some(attr) = action.get("AttributeType").and_then(Value::as_str) else {
                        continue;
                    };
                    let val_obj = action.get("Value");
                    if val_obj.and_then(|v| v.get("$type")).and_then(Value::as_str)
                        != Some("TFixedValue")
                    {
                        continue;
                    }
                    let Some(delta) = val_obj.and_then(|v| v.get("Value")).and_then(Value::as_f64)
                    else {
                        continue;
                    };
                    let op = action.get("Operation").and_then(Value::as_str);
                    match op {
                        Some("Add") => {
                            *merged.entry(attr.to_owned()).or_insert(0.0) += delta;
                        }
                        Some("Multiply") => {
                            if let Some(entry) = merged.get_mut(attr) {
                                *entry *= delta;
                            }
                        }
                        _ => {}
                    }
                }
            }
        }
    }
    if let Some(ov) = overrides {
        for (k, v) in ov {
            if let Some(n) = v.as_f64() {
                merged.insert(k.clone(), n);
            }
        }
    }

    let has_lifesteal = merged.get("Lifesteal").copied().unwrap_or(0.0) > 0.0;
    // Matches the game's CardGemGroupBase.gemAttributeTypes display order.
    let gem_specs: [(&str, &str); 6] = [
        (
            "DamageAmount",
            if has_lifesteal { "lifesteal" } else { "damage" },
        ),
        ("HealAmount", "heal"),
        ("ShieldApplyAmount", "shield"),
        ("BurnApplyAmount", "burn"),
        ("PoisonApplyAmount", "poison"),
        ("RegenApplyAmount", "regen"),
    ];
    let mut gems = Vec::new();
    for (attr, kind) in gem_specs {
        if let Some(&val) = merged.get(attr) {
            if val > 0.0 {
                gems.push(json!({ "kind": kind, "value": val.round() as i64 }));
            }
        }
    }
    let multicast = merged
        .get("Multicast")
        .copied()
        .map(|v| v.round() as i64)
        .filter(|&v| v > 1);
    let ammo_max = merged
        .get("AmmoMax")
        .copied()
        .map(|v| v.round() as i64)
        .filter(|&v| v > 0);

    if gems.is_empty() && multicast.is_none() && ammo_max.is_none() {
        return None;
    }
    let mut stats = Map::new();
    if !gems.is_empty() {
        stats.insert("gems".into(), Value::Array(gems));
    }
    if let Some(mc) = multicast {
        stats.insert("multicast".into(), json!(mc));
    }
    if let Some(max) = ammo_max {
        stats.insert("ammo".into(), json!({ "current": max, "max": max }));
    }
    Some(Value::Object(stats))
}

#[derive(Debug, Clone)]
struct RerollInfo {
    max: i64,
    cost: i64,
    increase: i64,
    max_cost: Option<i64>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
struct ShopGroup {
    card_types: Vec<String>,
    tags_any: Vec<String>,
    tags_none: Vec<String>,
    hidden_tags_any: Vec<String>,
    sizes_any: Vec<String>,
    tiers_any: Vec<String>,
    heroes_any: Vec<String>,
    hero_scope: String,
    only_hero: bool,
    enchantment_eligible: bool,
    explicit_ids: Vec<String>,
}

impl ShopGroup {
    fn to_json(&self) -> Value {
        let mut out = Map::new();
        if !self.card_types.is_empty() {
            out.insert("cardTypes".into(), json!(self.card_types));
        }
        if !self.tags_any.is_empty() {
            out.insert("tagsAny".into(), json!(self.tags_any));
        }
        if !self.tags_none.is_empty() {
            out.insert("tagsNone".into(), json!(self.tags_none));
        }
        if !self.hidden_tags_any.is_empty() {
            out.insert("hiddenTagsAny".into(), json!(self.hidden_tags_any));
        }
        if !self.sizes_any.is_empty() {
            out.insert("sizesAny".into(), json!(self.sizes_any));
        }
        if !self.tiers_any.is_empty() {
            out.insert("tiersAny".into(), json!(self.tiers_any));
        }
        if !self.heroes_any.is_empty() {
            out.insert("heroesAny".into(), json!(self.heroes_any));
        }
        if self.hero_scope != "selected" {
            out.insert("heroScope".into(), json!(self.hero_scope));
        }
        if self.only_hero {
            out.insert("onlyHero".into(), json!(true));
        }
        if self.enchantment_eligible {
            out.insert("enchantmentEligible".into(), json!(true));
        }
        if !self.explicit_ids.is_empty() {
            out.insert("explicitIds".into(), json!(self.explicit_ids));
        }
        Value::Object(out)
    }
}

#[derive(Debug, Clone)]
struct ShopContext {
    card_type: Option<String>,
    slots: Option<i64>,
    is_free: bool,
    can_select_multiple: bool,
    reroll: Option<RerollInfo>,
    forced_tiers: Vec<String>,
    ignore_tier_table: bool,
    down_shift_tier: bool,
    groups: Vec<ShopGroup>,
}

impl ShopContext {
    fn to_json(&self) -> Value {
        let mut out = Map::new();
        if let Some(ct) = &self.card_type {
            out.insert("cardType".into(), json!(ct));
        }
        if let Some(slots) = self.slots {
            out.insert("slots".into(), json!(slots));
        }
        if self.is_free {
            out.insert("isFree".into(), json!(true));
        }
        if self.can_select_multiple {
            out.insert("canSelectMultiple".into(), json!(true));
        }
        if let Some(r) = &self.reroll {
            let mut ro = Map::new();
            ro.insert("max".into(), json!(r.max));
            ro.insert("cost".into(), json!(r.cost));
            if r.increase != 0 {
                ro.insert("increase".into(), json!(r.increase));
            }
            if let Some(mc) = r.max_cost {
                ro.insert("maxCost".into(), json!(mc));
            }
            out.insert("reroll".into(), Value::Object(ro));
        }
        if !self.forced_tiers.is_empty() {
            out.insert("forcedTiers".into(), json!(self.forced_tiers));
        }
        if self.ignore_tier_table {
            out.insert("ignoreTierTable".into(), json!(true));
        }
        if self.down_shift_tier {
            out.insert("downShiftTier".into(), json!(true));
        }
        if !self.groups.is_empty() {
            out.insert(
                "groups".into(),
                Value::Array(self.groups.iter().map(ShopGroup::to_json).collect()),
            );
        }
        Value::Object(out)
    }
}

fn parse_shop_context(card: &Value, card_types_by_id: &HashMap<&str, &str>) -> Option<ShopContext> {
    let sc = card.get("SelectionContext")?.as_object()?;
    let rules = sc.get("Rules").and_then(Value::as_object);
    let is_free = rules
        .and_then(|r| r.get("SelectionIsFree"))
        .and_then(Value::as_bool)
        .unwrap_or(false);
    let can_select_multiple = rules
        .and_then(|r| r.get("CanSelectMultiple"))
        .and_then(Value::as_bool)
        .unwrap_or(false);
    let reroll = rules
        .and_then(|r| r.get("RerollRules"))
        .and_then(Value::as_object)
        .and_then(|rr| {
            let max = rr.get("TotalAllowedRerolls").and_then(Value::as_i64)?;
            let cost = rr.get("StartingCost").and_then(Value::as_i64).unwrap_or(0);
            let increase = rr.get("CostIncrease").and_then(Value::as_i64).unwrap_or(0);
            let max_cost = rr.get("CostMax").and_then(Value::as_i64);
            Some(RerollInfo {
                max,
                cost,
                increase,
                max_cost,
            })
        });

    let spawn = sc.get("SpawnContext")?.as_object()?;
    let slots = spawn
        .get("Limit")
        .and_then(|l| l.get("Value"))
        .and_then(Value::as_f64)
        .map(|v| v.round() as i64)
        .filter(|&v| v > 0);

    let mut forced_tiers = BTreeSet::new();
    let mut ignore_tier_table = false;
    let mut down_shift_tier = false;
    let mut spawn_ignore_hero = false;
    let mut spawn_include_common = false;
    let mut spawn_exclude_hero = false;

    for b in spawn
        .get("Behaviors")
        .and_then(Value::as_array)
        .into_iter()
        .flatten()
    {
        match b.get("$type").and_then(Value::as_str).unwrap_or_default() {
            "TSpawnBehaviorTier" => {
                if b.get("IsNot").and_then(Value::as_bool) != Some(true) {
                    for t in b
                        .get("Tiers")
                        .and_then(Value::as_array)
                        .into_iter()
                        .flatten()
                    {
                        if let Some(ts) = t.as_str() {
                            forced_tiers.insert(ts.to_owned());
                        }
                    }
                }
            }
            "TSpawnBehaviorIgnoreTierTable" => {
                if b.get("IgnoreTierTable").and_then(Value::as_bool) != Some(false) {
                    ignore_tier_table = true;
                }
            }
            "TSpawnBehaviorDownShiftTier" => {
                down_shift_tier = true;
            }
            "TSpawnBehaviorIgnoreHero" => {
                if b.get("IgnoreHero").and_then(Value::as_bool) != Some(false) {
                    spawn_ignore_hero = true;
                }
            }
            "TSpawnBehaviorIncludeCommonAndHero" => {
                spawn_include_common = true;
            }
            "TSpawnBehaviorExcludePlayerHero" => {
                spawn_exclude_hero = true;
            }
            _ => {}
        }
    }

    let mut groups: Vec<ShopGroup> = Vec::new();
    let mut seen_card_types = BTreeSet::new();

    for group in spawn
        .get("Groups")
        .and_then(Value::as_array)
        .into_iter()
        .flatten()
    {
        let mut g_ignore_hero = spawn_ignore_hero;
        let mut g_include_common = spawn_include_common;
        let mut g_exclude_hero = spawn_exclude_hero;
        for b in group
            .get("Behaviors")
            .and_then(Value::as_array)
            .into_iter()
            .flatten()
        {
            match b.get("$type").and_then(Value::as_str).unwrap_or_default() {
                "TSpawnBehaviorIgnoreHero" => {
                    if b.get("IgnoreHero").and_then(Value::as_bool) != Some(false) {
                        g_ignore_hero = true;
                    }
                }
                "TSpawnBehaviorIncludeCommonAndHero" => g_include_common = true,
                "TSpawnBehaviorExcludePlayerHero" => g_exclude_hero = true,
                _ => {}
            }
        }

        for filter in group
            .get("Filters")
            .and_then(Value::as_array)
            .into_iter()
            .flatten()
        {
            match filter
                .get("$type")
                .and_then(Value::as_str)
                .unwrap_or_default()
            {
                "TSpawnFilterQuery" => {
                    let mut parsed = ParsedConstraints::default();
                    if let Some(c) = filter.get("Constraints") {
                        collect_constraints(c, &mut parsed);
                    }
                    for ct in &parsed.card_types {
                        seen_card_types.insert(ct.clone());
                    }
                    let hero_scope = if !parsed.heroes_any.is_empty() {
                        if parsed.heroes_any.len() == 1 && parsed.heroes_any.contains("Common") {
                            "neutral"
                        } else {
                            "fixed"
                        }
                    } else if g_exclude_hero {
                        "excludeSelected"
                    } else if g_ignore_hero {
                        "all"
                    } else if g_include_common {
                        "commonAndSelected"
                    } else {
                        "selected"
                    };
                    let sg = ShopGroup {
                        card_types: parsed.card_types.into_iter().collect(),
                        tags_any: parsed.tags_any.into_iter().collect(),
                        tags_none: parsed.tags_none.into_iter().collect(),
                        hidden_tags_any: parsed.hidden_tags_any.into_iter().collect(),
                        sizes_any: parsed.sizes_any.into_iter().collect(),
                        tiers_any: parsed.tiers_any.into_iter().collect(),
                        heroes_any: parsed.heroes_any.into_iter().collect(),
                        hero_scope: hero_scope.to_owned(),
                        only_hero: parsed.only_hero,
                        enchantment_eligible: parsed.enchantment_eligible,
                        explicit_ids: Vec::new(),
                    };
                    if !groups.contains(&sg) {
                        groups.push(sg);
                    }
                }
                "TSpawnFilterIdList" => {
                    let mut explicit_cards = Vec::new();
                    for rid in filter
                        .get("Ids")
                        .and_then(Value::as_array)
                        .into_iter()
                        .flatten()
                        .filter_map(Value::as_str)
                    {
                        match card_types_by_id.get(rid).copied() {
                            Some("TCardItem") => {
                                seen_card_types.insert("Item".to_owned());
                                explicit_cards.push(rid.to_owned());
                            }
                            Some("TCardSkill") => {
                                seen_card_types.insert("Skill".to_owned());
                                explicit_cards.push(rid.to_owned());
                            }
                            _ => {}
                        }
                    }
                    if !explicit_cards.is_empty() {
                        let sg = ShopGroup {
                            card_types: Vec::new(),
                            tags_any: Vec::new(),
                            tags_none: Vec::new(),
                            hidden_tags_any: Vec::new(),
                            sizes_any: Vec::new(),
                            tiers_any: Vec::new(),
                            heroes_any: Vec::new(),
                            hero_scope: "all".to_owned(),
                            only_hero: false,
                            enchantment_eligible: false,
                            explicit_ids: explicit_cards,
                        };
                        if !groups.contains(&sg) {
                            groups.push(sg);
                        }
                    }
                }
                _ => {}
            }
        }
    }

    // Collapse redundant cross-hero groups when a primary `selected` group already carries the
    // exact same item/skill filters (e.g. Ande/Aero/Mittel repeat group[0] once per hero).
    let collapsed_groups = collapse_redundant_hero_groups(groups);

    let card_type = if seen_card_types.contains("Skill") && !seen_card_types.contains("Item") {
        Some("Skill".to_owned())
    } else if seen_card_types.contains("Item") {
        Some("Item".to_owned())
    } else {
        None
    };

    if card_type.is_none() && collapsed_groups.is_empty() {
        return None;
    }

    let ordered_tiers: Vec<String> = TIER_ORDER
        .iter()
        .filter(|t| forced_tiers.contains(**t))
        .map(|t| (*t).to_owned())
        .collect();

    Some(ShopContext {
        card_type,
        slots,
        is_free,
        can_select_multiple,
        reroll,
        forced_tiers: ordered_tiers,
        ignore_tier_table,
        down_shift_tier,
        groups: collapsed_groups,
    })
}

fn collapse_redundant_hero_groups(groups: Vec<ShopGroup>) -> Vec<ShopGroup> {
    let base_keys: Vec<_> = groups
        .iter()
        .filter(|g| {
            g.hero_scope == "selected" && g.heroes_any.is_empty() && g.explicit_ids.is_empty()
        })
        .map(|g| {
            (
                g.card_types.clone(),
                g.tags_any.clone(),
                g.tags_none.clone(),
                g.hidden_tags_any.clone(),
                g.sizes_any.clone(),
                g.tiers_any.clone(),
                g.enchantment_eligible,
            )
        })
        .collect();
    if base_keys.is_empty() {
        return groups;
    }
    groups
        .into_iter()
        .filter(|g| {
            if g.hero_scope == "fixed" && g.explicit_ids.is_empty() {
                let key = (
                    g.card_types.clone(),
                    g.tags_any.clone(),
                    g.tags_none.clone(),
                    g.hidden_tags_any.clone(),
                    g.sizes_any.clone(),
                    g.tiers_any.clone(),
                    g.enchantment_eligible,
                );
                !base_keys.contains(&key)
            } else {
                true
            }
        })
        .collect()
}

#[derive(Default)]
struct ParsedConstraints {
    card_types: BTreeSet<String>,
    tags_any: BTreeSet<String>,
    tags_none: BTreeSet<String>,
    hidden_tags_any: BTreeSet<String>,
    sizes_any: BTreeSet<String>,
    tiers_any: BTreeSet<String>,
    heroes_any: BTreeSet<String>,
    only_hero: bool,
    enchantment_eligible: bool,
}

fn collect_constraints(node: &Value, out: &mut ParsedConstraints) {
    let Some(obj) = node.as_object() else {
        return;
    };
    let is_not = obj.get("IsNot").and_then(Value::as_bool) == Some(true);
    match obj.get("$type").and_then(Value::as_str).unwrap_or_default() {
        "ConstraintAnd" | "ConstraintOr" => {
            for child in obj
                .get("Constraints")
                .and_then(Value::as_array)
                .into_iter()
                .flatten()
            {
                collect_constraints(child, out);
            }
        }
        "ConstraintCardType" if !is_not => {
            for t in obj
                .get("Types")
                .and_then(Value::as_array)
                .into_iter()
                .flatten()
                .filter_map(Value::as_str)
            {
                out.card_types.insert(t.to_owned());
            }
        }
        "ConstraintTag" => {
            for t in obj
                .get("Tags")
                .and_then(Value::as_array)
                .into_iter()
                .flatten()
                .filter_map(Value::as_str)
            {
                if is_not {
                    out.tags_none.insert(t.to_owned());
                } else {
                    out.tags_any.insert(t.to_owned());
                }
            }
        }
        "ConstraintHiddenTag" if !is_not => {
            for t in obj
                .get("HiddenTags")
                .and_then(Value::as_array)
                .into_iter()
                .flatten()
                .filter_map(Value::as_str)
            {
                out.hidden_tags_any.insert(t.to_owned());
            }
        }
        "ConstraintSize" if !is_not => {
            for s in obj
                .get("Sizes")
                .and_then(Value::as_array)
                .into_iter()
                .flatten()
                .filter_map(Value::as_str)
            {
                out.sizes_any.insert(s.to_owned());
            }
        }
        "ConstraintTier" if !is_not => {
            for t in obj
                .get("Tiers")
                .and_then(Value::as_array)
                .into_iter()
                .flatten()
                .filter_map(Value::as_str)
            {
                out.tiers_any.insert(t.to_owned());
            }
        }
        "ConstraintHero" if !is_not => {
            for h in obj
                .get("Heroes")
                .and_then(Value::as_array)
                .into_iter()
                .flatten()
                .filter_map(Value::as_str)
            {
                out.heroes_any.insert(h.to_owned());
            }
        }
        "ConstraintIsOnlyHero" if !is_not => {
            out.only_hero = true;
        }
        "ConstraintEnchantmentEligible" if !is_not => {
            out.enchantment_eligible = true;
        }
        _ => {}
    }
}

fn collect_step_ids(card: &Value, steps: &HashMap<String, Value>) -> Vec<String> {
    let mut out = Vec::new();
    let mut seen = HashSet::new();
    for group in card
        .get("SelectionContext")
        .and_then(|s| s.get("SpawnContext"))
        .and_then(|s| s.get("Groups"))
        .and_then(Value::as_array)
        .into_iter()
        .flatten()
    {
        for filter in group
            .get("Filters")
            .and_then(Value::as_array)
            .into_iter()
            .flatten()
        {
            if filter.get("$type").and_then(Value::as_str) == Some("TSpawnFilterIdList") {
                for id in filter
                    .get("Ids")
                    .and_then(Value::as_array)
                    .into_iter()
                    .flatten()
                    .filter_map(Value::as_str)
                {
                    if steps.contains_key(id) && seen.insert(id.to_owned()) {
                        out.push(id.to_owned());
                    }
                }
            }
        }
    }
    out
}

fn collect_spawn_ids(card: &Value, card_types_by_id: &HashMap<&str, &str>) -> Vec<String> {
    let mut out = Vec::new();
    let mut seen = HashSet::new();
    for group in card
        .get("SelectionContext")
        .and_then(|s| s.get("SpawnContext"))
        .and_then(|s| s.get("Groups"))
        .and_then(Value::as_array)
        .into_iter()
        .flatten()
    {
        for filter in group
            .get("Filters")
            .and_then(Value::as_array)
            .into_iter()
            .flatten()
        {
            if filter.get("$type").and_then(Value::as_str) == Some("TSpawnFilterIdList") {
                for id in filter
                    .get("Ids")
                    .and_then(Value::as_array)
                    .into_iter()
                    .flatten()
                    .filter_map(Value::as_str)
                {
                    let is_interesting = matches!(
                        card_types_by_id.get(id).copied(),
                        Some(
                            "TCardEncounterCombat"
                                | "TCardEncounterEvent"
                                | "TCardEncounterPedestal"
                        )
                    );
                    if is_interesting && seen.insert(id.to_owned()) {
                        out.push(id.to_owned());
                    }
                }
            }
        }
    }
    out
}

fn build_step_option(
    id: &str,
    step: &Value,
    locale: &'static str,
    zh_table: &HashMap<String, String>,
    keywords: &[(String, Value)],
) -> Value {
    let internal_name = step
        .get("InternalName")
        .and_then(Value::as_str)
        .map(strip)
        .unwrap_or_default();
    let title = localized_field(step, "Title", locale, zh_table)
        .unwrap_or_else(|| internal_name.to_owned());
    let description = resolve_step_description(step, locale, zh_table, keywords);
    let cost = step
        .get("Attributes")
        .and_then(|a| a.get("BuyPrice"))
        .and_then(Value::as_i64)
        .filter(|&v| v > 0);
    let next_id = step
        .get("NextEncounterOnSelection")
        .and_then(Value::as_str)
        .filter(|s| !s.is_empty());

    let mut out = Map::new();
    out.insert("id".into(), json!(id));
    out.insert("title".into(), json!(title));
    if let Some(desc) = description {
        out.insert("description".into(), json!(desc));
    }
    if let Some(cost) = cost {
        out.insert("cost".into(), json!(cost));
    }
    if let Some(next) = next_id {
        out.insert("nextEncounterId".into(), json!(next));
    }
    Value::Object(out)
}

fn build_pedestal(card: &Value) -> Option<Value> {
    let behavior = card.get("Behavior")?.as_object()?;
    let mut out = Map::new();
    match behavior
        .get("$type")
        .and_then(Value::as_str)
        .unwrap_or_default()
    {
        "TPedestalBehaviorEnchant" => {
            out.insert("behavior".into(), json!("enchant"));
            if let Some(ench) = behavior.get("Enchantment").and_then(Value::as_str) {
                out.insert("enchantment".into(), json!(ench));
            }
        }
        "TPedestalBehaviorEnchantRandom" => {
            out.insert("behavior".into(), json!("enchant-random"));
        }
        "TPedestalBehaviorUpgrade" => {
            out.insert("behavior".into(), json!("upgrade"));
        }
        _ => {
            out.insert("behavior".into(), json!("other"));
        }
    }
    Some(Value::Object(out))
}

fn extract_day_bounds(card: &Value) -> (Option<i64>, Option<i64>) {
    let mut min_day: Option<i64> = None;
    let mut max_day: Option<i64> = None;
    fn walk(node: &Value, min_day: &mut Option<i64>, max_day: &mut Option<i64>) {
        match node {
            Value::Object(obj) => {
                if obj.get("$type").and_then(Value::as_str) == Some("TRunConditionalCurrentDay") {
                    if let Some(day) = obj.get("CurrentDay").and_then(Value::as_i64) {
                        match obj
                            .get("ComparisonOperator")
                            .and_then(Value::as_str)
                            .unwrap_or_default()
                        {
                            "GreaterThanOrEqual" => {
                                *min_day = Some(min_day.map_or(day, |cur| cur.min(day)));
                            }
                            "GreaterThan" => {
                                let d = day + 1;
                                *min_day = Some(min_day.map_or(d, |cur| cur.min(d)));
                            }
                            "LessThanOrEqual" => {
                                *max_day = Some(max_day.map_or(day, |cur| cur.max(day)));
                            }
                            "LessThan" => {
                                let d = (day - 1).max(1);
                                *max_day = Some(max_day.map_or(d, |cur| cur.max(d)));
                            }
                            "Equal" => {
                                *min_day = Some(min_day.map_or(day, |cur| cur.min(day)));
                                *max_day = Some(max_day.map_or(day, |cur| cur.max(day)));
                            }
                            _ => {}
                        }
                    }
                }
                for v in obj.values() {
                    walk(v, min_day, max_day);
                }
            }
            Value::Array(arr) => {
                for v in arr {
                    walk(v, min_day, max_day);
                }
            }
            _ => {}
        }
    }
    walk(card, &mut min_day, &mut max_day);
    (min_day, max_day)
}

fn merge_previous(
    dir: &Path,
    filename: &str,
    locale: &str,
    current: &HashSet<String>,
    encounters: &mut BTreeMap<String, Value>,
) -> Result<()> {
    let digest = filename
        .strip_prefix(&format!("encounters-{locale}-"))
        .and_then(|r| r.strip_suffix(".json"))
        .filter(|d| {
            d.len() == 20
                && d.bytes()
                    .all(|b| b.is_ascii_hexdigit() && !b.is_ascii_uppercase())
        })
        .ok_or_else(|| anyhow!("unexpected previous Encounter Catalog file: {filename}"))?;
    let data = std::fs::read(dir.join(filename))
        .with_context(|| format!("missing previous Encounter Catalog file: {filename}"))?;
    if !hex(&sha2::Sha256::digest(&data)).starts_with(digest) {
        bail!("previous Encounter Catalog digest mismatch: {filename}");
    }
    let prior: Value = serde_json::from_slice(&data)?;
    for (key, entry) in prior["encounters"].as_object().into_iter().flatten() {
        if current.contains(key) {
            continue;
        }
        encounters
            .entry(key.clone())
            .or_insert_with(|| entry.clone());
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::text::read_game_cards;
    use tempfile::tempdir;

    fn test_db(cards: &[(&str, Value)], monsters: &[(&str, Value)]) -> Connection {
        let db = Connection::open_in_memory().unwrap();
        db.execute("CREATE TABLE cards (id TEXT, data TEXT)", [])
            .unwrap();
        db.execute("CREATE TABLE monsters (id TEXT, data TEXT)", [])
            .unwrap();
        db.execute("CREATE TABLE tooltips (data TEXT)", []).unwrap();
        db.execute(
            "INSERT INTO tooltips VALUES (?)",
            [json!({
                "Shield": { "Title": { "Key": "kw-shield", "Text": "Shield" }, "Tag": "Shield", "Description": { "Text": "Blocks damage." } }
            })
            .to_string()],
        )
        .unwrap();
        for (id, data) in cards {
            db.execute("INSERT INTO cards VALUES (?, ?)", [*id, &data.to_string()])
                .unwrap();
        }
        for (id, data) in monsters {
            db.execute(
                "INSERT INTO monsters VALUES (?, ?)",
                [*id, &data.to_string()],
            )
            .unwrap();
        }
        db
    }

    fn test_zh(path: &Path, rows: &[(&str, &str)]) {
        let db = Connection::open(path).unwrap();
        db.execute("CREATE TABLE translation (hash TEXT, text TEXT)", [])
            .unwrap();
        for (k, v) in rows {
            db.execute("INSERT INTO translation VALUES (?, ?)", [k, v])
                .unwrap();
        }
    }

    #[test]
    fn extracts_monster_trainer_merchant_event_and_pedestal_and_retains_retired() {
        let dir = tempdir().unwrap();
        let zh_path = dir.path().join("zh-CN.bytes");
        let shield_hash = hex(&md5::Md5::digest(b"Shield"));
        test_zh(
            &zh_path,
            &[
                (&shield_hash, "护盾"),
                ("k-pyro", "火灵"),
                ("k-adira", "阿迪拉"),
                ("k-adira-d", "传授钻石级技能"),
                ("k-aero", "艾罗"),
                ("k-apoth", "药剂师"),
                ("k-step1", "强化药膏"),
                ("k-step1-d", "己方物品永久获得{ability.0}"),
                ("k-tomb", "雪怪陵墓"),
                ("k-tomb-d", "附魔寒冰"),
            ],
        );

        let db = test_db(
            &[
                (
                    "item-1",
                    json!({
                        "$type": "TCardItem",
                        "Size": "Medium",
                        "Heroes": ["Vanessa"],
                        "Tags": ["Weapon"],
                        "HiddenTags": ["Burn"],
                        "SpawningEligibility": "Always",
                        "Localization": { "Title": { "Text": "Torch" } },
                        "Tiers": {
                            "Bronze": { "Attributes": { "BurnApplyAmount": 4, "AmmoMax": 3 } },
                            "Silver": { "Attributes": { "BurnApplyAmount": 6 } }
                        },
                        "Enchantments": {
                            "Fiery": { "Attributes": { "BurnApplyAmount": 9 } }
                        }
                    }),
                ),
                (
                    "skill-1",
                    json!({
                        "$type": "TCardSkill",
                        "Size": "Medium",
                        "Heroes": ["Common"],
                        "Tags": [],
                        "HiddenTags": ["Burn"],
                        "SpawningEligibility": "Always",
                        "Localization": { "Title": { "Text": "Flame Heart" } },
                        "Tiers": { "Bronze": { "Attributes": {} } }
                    }),
                ),
                (
                    "combat-pyro",
                    json!({
                        "$type": "TCardEncounterCombat",
                        "InternalName": "Pyro",
                        "StartingTier": "Bronze",
                        "Heroes": ["Common"],
                        "SpawningEligibility": "Always",
                        "RewardCombatGold": 2,
                        "RewardCombatXp": 3,
                        "CombatantType": { "$type": "TCombatantMonster", "MonsterTemplateId": "mon-pyro", "Level": 1 },
                        "Localization": { "Title": { "Key": "k-pyro", "Text": "Pyro" } }
                    }),
                ),
                (
                    "trainer-adira",
                    json!({
                        "$type": "TCardEncounterEvent",
                        "InternalName": "Adira (Level Up)",
                        "StartingTier": "Diamond",
                        "Heroes": ["Common"],
                        "Tags": [],
                        "SpawningEligibility": "GuidOnly",
                        "Localization": {
                            "Title": { "Key": "k-adira", "Text": "Adira" },
                            "Description": { "Key": "k-adira-d", "Text": "Teaches Diamond-tier Skills" }
                        },
                        "SelectionContext": {
                            "Rules": {
                                "SelectionIsFree": true,
                                "CanSelectMultiple": false,
                                "RerollRules": { "TotalAllowedRerolls": 1, "StartingCost": 8, "CostIncrease": 0 }
                            },
                            "SpawnContext": {
                                "Limit": { "Value": 3.0 },
                                "Behaviors": [
                                    { "$type": "TSpawnBehaviorTier", "Tiers": ["Diamond"], "IsNot": false },
                                    { "$type": "TSpawnBehaviorIgnoreTierTable", "IgnoreTierTable": true }
                                ],
                                "Groups": [{
                                    "Filters": [{
                                        "$type": "TSpawnFilterQuery",
                                        "Constraints": { "$type": "ConstraintCardType", "Types": ["Skill"], "IsNot": false }
                                    }]
                                }]
                            }
                        }
                    }),
                ),
                (
                    "merchant-aero",
                    json!({
                        "$type": "TCardEncounterEvent",
                        "InternalName": "Aero",
                        "StartingTier": "Silver",
                        "Heroes": ["Stelle"],
                        "Tags": ["Merchant"],
                        "SpawningEligibility": "Always",
                        "Localization": { "Title": { "Key": "k-aero", "Text": "Aero" } },
                        "SelectionContext": {
                            "Rules": {
                                "SelectionIsFree": false,
                                "CanSelectMultiple": true,
                                "RerollRules": { "TotalAllowedRerolls": 1, "StartingCost": 3, "CostIncrease": 0 }
                            },
                            "SpawnContext": {
                                "Limit": { "Value": 3.0 },
                                "Groups": [
                                    {
                                        "Filters": [{
                                            "$type": "TSpawnFilterQuery",
                                            "Constraints": {
                                                "$type": "ConstraintAnd",
                                                "Constraints": [
                                                    { "$type": "ConstraintCardType", "Types": ["Item"], "IsNot": false },
                                                    { "$type": "ConstraintTag", "Tags": ["Vehicle", "Drone"], "IsNot": false }
                                                ]
                                            }
                                        }]
                                    },
                                    {
                                        "Behaviors": [{ "$type": "TSpawnBehaviorIgnoreHero", "IgnoreHero": true }],
                                        "Filters": [{
                                            "$type": "TSpawnFilterQuery",
                                            "Constraints": {
                                                "$type": "ConstraintAnd",
                                                "Constraints": [
                                                    { "$type": "ConstraintCardType", "Types": ["Item"], "IsNot": false },
                                                    { "$type": "ConstraintTag", "Tags": ["Vehicle", "Drone"], "IsNot": false },
                                                    { "$type": "ConstraintHero", "Heroes": ["Vanessa"], "IsNot": false }
                                                ]
                                            }
                                        }]
                                    }
                                ]
                            }
                        }
                    }),
                ),
                (
                    "event-apoth",
                    json!({
                        "$type": "TCardEncounterEvent",
                        "InternalName": "Apothecary",
                        "StartingTier": "Gold",
                        "Heroes": ["Common"],
                        "SpawningEligibility": "Always",
                        "Localization": { "Title": { "Key": "k-apoth", "Text": "Apothecary" } },
                        "SelectionContext": {
                            "SpawnContext": {
                                "Groups": [{
                                    "Filters": [{ "$type": "TSpawnFilterIdList", "Ids": ["step-1"] }]
                                }]
                            }
                        }
                    }),
                ),
                (
                    "step-1",
                    json!({
                        "$type": "TCardEncounterStep",
                        "InternalName": "Fortifying Salve",
                        "Attributes": { "ShieldApplyAmount": 5, "BuyPrice": 4 },
                        "Abilities": {
                            "0": {
                                "Action": {
                                    "$type": "TActionCardModifyAttribute",
                                    "AttributeType": "ShieldApplyAmount",
                                    "Value": { "$type": "TFixedValue", "Value": 5.0 }
                                }
                            }
                        },
                        "Localization": {
                            "Title": { "Key": "k-step1", "Text": "Fortifying Salve" },
                            "Description": { "Key": "k-step1-d", "Text": "Your items permanently gain {ability.0}" }
                        }
                    }),
                ),
                (
                    "pedestal-tomb",
                    json!({
                        "$type": "TCardEncounterPedestal",
                        "InternalName": "Yetarian Tomb",
                        "StartingTier": "Legendary",
                        "Heroes": ["Common"],
                        "SpawningEligibility": "Always",
                        "Behavior": { "$type": "TPedestalBehaviorEnchant", "Enchantment": "Icy" },
                        "Localization": {
                            "Title": { "Key": "k-tomb", "Text": "Yetarian Tomb" },
                            "Description": { "Key": "k-tomb-d", "Text": "Enchant an item with Icy" }
                        }
                    }),
                ),
            ],
            &[(
                "mon-pyro",
                json!({
                    "Id": "mon-pyro",
                    "Player": {
                        "Attributes": { "HealthMax": 100, "Level": 1 },
                        "Hand": {
                            "Items": [{
                                "TemplateId": "item-1",
                                "Tier": "Silver",
                                "EnchantmentType": "Fiery",
                                "SocketId": "Socket_3",
                                "Attributes": { "Tiny": 1 }
                            }]
                        },
                        "Skills": [{ "TemplateId": "skill-1", "Tier": "Bronze" }]
                    }
                }),
            )],
        );

        let game_cards = read_game_cards(&db).unwrap();
        let out_dir = dir.path().join("out");
        std::fs::create_dir_all(&out_dir).unwrap();
        let files = write_encounters(&db, &game_cards, &zh_path, None, &out_dir).unwrap();
        assert!(files["en"].starts_with("encounters-en-"));
        assert!(files["zh"].starts_with("encounters-zh-"));

        let zh: Value =
            serde_json::from_slice(&std::fs::read(out_dir.join(&files["zh"])).unwrap()).unwrap();
        let pyro = &zh["encounters"]["combat-pyro"];
        assert_eq!(pyro["kind"], "monster");
        assert_eq!(pyro["title"], "火灵");
        assert_eq!(pyro["monster"]["health"], 100);
        assert_eq!(pyro["monster"]["board"][0]["size"], 1);
        assert_eq!(pyro["monster"]["board"][0]["stats"]["gems"][0]["value"], 9);
        assert_eq!(pyro["monster"]["board"][0]["stats"]["ammo"]["max"], 3);
        assert_eq!(pyro["monster"]["skills"][0]["templateId"], "skill-1");

        assert_eq!(zh["encounters"]["trainer-adira"]["kind"], "trainer");
        assert_eq!(
            zh["encounters"]["trainer-adira"]["shop"]["forcedTiers"],
            json!(["Diamond"])
        );
        assert_eq!(zh["encounters"]["merchant-aero"]["kind"], "merchant");
        assert_eq!(
            zh["encounters"]["merchant-aero"]["shop"]["groups"]
                .as_array()
                .unwrap()
                .len(),
            1
        );

        let opt = &zh["encounters"]["event-apoth"]["options"][0];
        assert_eq!(opt["title"], "强化药膏");
        assert_eq!(opt["description"], "己方物品永久获得5 护盾");
        assert_eq!(opt["cost"], 4);

        assert_eq!(zh["encounters"]["pedestal-tomb"]["kind"], "pedestal");
        assert_eq!(
            zh["encounters"]["pedestal-tomb"]["pedestal"]["enchantment"],
            "Icy"
        );

        let db2 = test_db(&[], &[]);
        let gc2 = read_game_cards(&db2).unwrap();
        let prev_map: Map<String, Value> = files
            .iter()
            .map(|(k, v)| (k.clone(), Value::String(v.clone())))
            .collect();
        let prev = PreviousEncounters {
            dir: &out_dir,
            encounters: &prev_map,
        };
        let files2 = write_encounters(&db2, &gc2, &zh_path, Some(&prev), &out_dir).unwrap();
        let zh2: Value =
            serde_json::from_slice(&std::fs::read(out_dir.join(&files2["zh"])).unwrap()).unwrap();
        assert_eq!(zh2["encounters"]["combat-pyro"]["title"], "火灵");
    }

    #[test]
    fn resolve_monster_item_stats_applies_unconditional_shiny_multicast_aura() {
        let card = json!({
            "Tiers": {
                "Silver": { "Attributes": { "DamageAmount": 20, "Multicast": 1 } }
            },
            "Enchantments": {
                "Shiny": {
                    "Auras": {
                        "e1": {
                            "Prerequisites": null,
                            "Action": {
                                "$type": "TAuraActionCardModifyAttribute",
                                "AttributeType": "Multicast",
                                "Operation": "Add",
                                "Value": { "$type": "TFixedValue", "Value": 1 },
                                "Target": { "$type": "TTargetCardSelf", "Conditions": null }
                            }
                        }
                    }
                }
            }
        });
        let stats = resolve_monster_item_stats(&card, "Silver", Some("Shiny"), None).unwrap();
        assert_eq!(stats["multicast"], 2);
        assert_eq!(stats["gems"][0], json!({ "kind": "damage", "value": 20 }));
    }
}
