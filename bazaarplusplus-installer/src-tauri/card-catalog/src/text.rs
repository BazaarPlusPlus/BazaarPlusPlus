use crate::files::{self, Asset, LOCALES, TEXT_VERSION};
use crate::json::{canonical, hex, ordered_object, Num};
use anyhow::{anyhow, Context, Result};
use md5::{Digest, Md5};
use rusqlite::Connection;
use serde_json::{json, Map, Value};
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};
use std::path::Path;

pub const TIER_ORDER: [&str; 5] = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];

const DURATIONS: [&str; 7] = [
    "ChargeAmount",
    "HasteAmount",
    "SlowAmount",
    "FreezeAmount",
    "FlatCooldownReduction",
    "CooldownMax",
    "EnragedDurationMax",
];

fn attribute_keyword(key: &str) -> Option<&'static str> {
    Some(match key {
        "CritChance" | "CritChanceAmount" => "Crit Chance",
        "DamageAmount" => "Damage",
        "FlatCooldownReduction" | "CooldownMax" => "Cooldown",
        "EnragedDurationMax" => "Enraged",
        "HealAmount" => "Heal",
        "ShieldApplyAmount" => "Shield",
        "RegenApplyAmount" => "Regen",
        "PoisonApplyAmount" => "Poison",
        "BurnApplyAmount" => "Burn",
        "RageApplyAmount" => "Rage",
        "TempoApplyAmount" => "Tempo",
        "TempoCost" => "Tempo",
        "Multicast" => "Multicast",
        _ => return None,
    })
}

/// Normalizes literal `\\n` escapes and CRLF/CR into LF, collapsing blank-line runs to `\n\n`.
pub(crate) fn normalize_newlines(text: &str) -> String {
    let replaced = text
        .replace("\\n", "\n")
        .replace("\r\n", "\n")
        .replace('\r', "\n");
    if !replaced.contains('\n') {
        return replaced;
    }
    let mut out = String::with_capacity(replaced.len());
    let mut lines = replaced.split('\n').peekable();
    let mut pending_breaks = 0usize;
    while let Some(line) = lines.next() {
        let trimmed = line.trim();
        if trimmed.is_empty() {
            if !out.is_empty() {
                pending_breaks = pending_breaks.max(2);
            }
            continue;
        }
        if !out.is_empty() {
            for _ in 0..pending_breaks.max(1) {
                out.push('\n');
            }
        }
        pending_breaks = 0;
        let segment = if lines.peek().is_some() {
            line.trim_end_matches([' ', '\t'])
        } else {
            line
        };
        let segment = if out.ends_with('\n') {
            segment.trim_start_matches([' ', '\t'])
        } else {
            segment
        };
        out.push_str(segment);
    }
    out
}

type Attributes = Map<String, Value>;

fn truthy(v: Option<&Value>) -> bool {
    match v {
        None | Some(Value::Null) => false,
        Some(Value::Bool(b)) => *b,
        Some(Value::Number(n)) => n.as_f64() != Some(0.0),
        Some(Value::String(s)) => !s.is_empty(),
        Some(Value::Array(a)) => !a.is_empty(),
        Some(Value::Object(o)) => !o.is_empty(),
    }
}

fn attribute(attributes: &Attributes, key: Option<&str>, blocked: &HashSet<String>) -> Option<Num> {
    let key = key?;
    if blocked.contains(key) {
        return None;
    }
    attributes.get(key).and_then(Num::from_value)
}

fn static_value(value: &Value, attributes: &Attributes, blocked: &HashSet<String>) -> Option<Num> {
    let kind = value.get("$type").and_then(Value::as_str);
    if kind == Some("TFixedValue") {
        return value.get("Value").and_then(Num::from_value);
    }
    if kind != Some("TReferenceValueCardAttribute") {
        return None;
    }
    let target = &value["Target"];
    let key = value["AttributeType"].as_str()?;
    if target["$type"].as_str() != Some("TTargetCardSelf")
        || truthy(target.get("Conditions"))
        || blocked.contains(key)
    {
        return None;
    }
    let mut number = attributes.get(key).and_then(Num::from_value);
    let modifier = value.get("Modifier");
    if let (Some(n), true) = (number, truthy(modifier)) {
        let modifier = modifier?;
        let factor = static_value(&modifier["Value"], attributes, blocked)?;
        if modifier["ModifyMode"].as_str() != Some("Multiply") {
            return None;
        }
        let mut product = n.times(factor);
        if modifier["ShouldRound"].as_bool() == Some(true) && !product.is_integral() {
            product = Num::F(product.as_f64().round()).normalized();
        }
        number = Some(product);
    }
    number
}

fn add_numbers(left: Num, right: Num) -> Num {
    match (left, right) {
        (Num::I(a), Num::I(b)) => a.checked_add(b).map_or(Num::F(a as f64 + b as f64), Num::I),
        _ => Num::F(left.as_f64() + right.as_f64()),
    }
    .normalized()
}

/// Applies unconditional self-auras that can contribute to a static tooltip context.
///
/// Runtime-dependent additive auras leave a nonzero base value readable. A zero or missing
/// base remains blocked because the runtime contribution may be the entire value.
fn resolved_self_aura_attributes(auras: &[&Value], attributes: &mut Attributes) -> HashSet<String> {
    let mut blocked = HashSet::new();

    // Resolve known effects first so a later display-only token can read the updated attribute.
    for aura in auras {
        if truthy(aura.get("Prerequisites")) {
            continue;
        }
        let action = &aura["Action"];
        let target = action.get("Target").filter(|v| truthy(Some(v)));
        if action["$type"].as_str() != Some("TAuraActionCardModifyAttribute")
            || target.and_then(|t| t["$type"].as_str()) != Some("TTargetCardSelf")
            || truthy(target.and_then(|t| t.get("Conditions")))
        {
            continue;
        }
        let Some(key) = action
            .get("AttributeType")
            .filter(|v| truthy(Some(v)))
            .and_then(Value::as_str)
        else {
            continue;
        };
        let Some(value) = action
            .get("Value")
            .and_then(|value| static_value(value, attributes, &HashSet::new()))
        else {
            continue;
        };
        match action.get("Operation").and_then(Value::as_str) {
            Some("Add") => {
                let base = attributes
                    .get(key)
                    .and_then(Num::from_value)
                    .unwrap_or(Num::I(0));
                attributes.insert(key.to_owned(), add_numbers(base, value).to_value());
            }
            Some("Multiply") => {
                let Some(base) = attributes.get(key).and_then(Num::from_value) else {
                    continue;
                };
                attributes.insert(key.to_owned(), base.times(value).normalized().to_value());
            }
            _ => {}
        }
    }

    // Keep unresolved additive bonuses from hiding a known base stat. Other unresolved
    // operations can replace the base entirely, so their value remains unavailable.
    for aura in auras {
        if truthy(aura.get("Prerequisites")) {
            continue;
        }
        let action = &aura["Action"];
        let target = action.get("Target").filter(|v| truthy(Some(v)));
        if action["$type"].as_str() != Some("TAuraActionCardModifyAttribute")
            || target.and_then(|t| t["$type"].as_str()) != Some("TTargetCardSelf")
            || truthy(target.and_then(|t| t.get("Conditions")))
        {
            continue;
        }
        let Some(key) = action
            .get("AttributeType")
            .filter(|v| truthy(Some(v)))
            .and_then(Value::as_str)
        else {
            continue;
        };
        if action
            .get("Value")
            .and_then(|value| static_value(value, attributes, &HashSet::new()))
            .is_some()
        {
            continue;
        }
        let operation = action.get("Operation").and_then(Value::as_str);
        let base = attributes.get(key).and_then(Num::from_value);
        if !matches!(operation, Some("Add" | "Percent"))
            || base.is_none_or(|number| number.as_f64() == 0.0)
        {
            blocked.insert(key.to_owned());
        }
    }

    blocked
}

struct Token {
    number: Option<Num>,
    key: Option<String>,
    unit: &'static str,
}

const NOTHING: Token = Token {
    number: None,
    key: None,
    unit: "number",
};

fn token_value(
    token: &str,
    card: &Value,
    source: &Value,
    from_card: bool,
    tier: &Value,
    attributes: &Attributes,
    blocked: &HashSet<String>,
) -> Token {
    if token.contains("??") {
        let mut fallback = NOTHING;
        for candidate in token.split("??").map(str::trim).filter(|s| !s.is_empty()) {
            let resolved = token_value(
                candidate, card, source, from_card, tier, attributes, blocked,
            );
            if resolved.number.is_some() {
                return resolved;
            }
            if fallback.key.is_none() && resolved.key.is_some() {
                fallback = resolved;
            }
        }
        return fallback;
    }
    let parts: Vec<&str> = token.split('.').collect();
    if parts.len() == 1 {
        let key = match token {
            "custom_0" => Some("Custom_0"),
            "TempoCost" => Some("TempoCost"),
            _ => None,
        };
        return Token {
            number: attribute(attributes, key, blocked),
            key: key.map(str::to_owned),
            unit: "number",
        };
    }
    let (prefix, effect_id, accessor) = (parts[0], parts[1], &parts[2..]);
    let pool = match prefix {
        "ability" => Some("Abilities"),
        "aura" => Some("Auras"),
        _ => None,
    };
    fn lookup<'v>(owner: &'v Value, pool: Option<&str>, id: &str) -> Option<&'v Value> {
        pool.and_then(|p| owner.get(p))
            .filter(|v| truthy(Some(v)))
            .and_then(|v| v.get(id))
            .filter(|v| truthy(Some(v)))
    }
    let Some(effect) = lookup(source, pool, effect_id).or_else(|| lookup(card, pool, effect_id))
    else {
        return NOTHING;
    };
    let ids = if prefix == "ability" {
        "AbilityIds"
    } else {
        "AuraIds"
    };
    let listed = |t: &Value| {
        t[ids]
            .as_array()
            .is_some_and(|a| a.iter().any(|v| v.as_str() == Some(effect_id)))
    };
    // A display-only effect can be absent from every tier's executable effects.
    if from_card
        && !listed(tier)
        && card["Tiers"]
            .as_object()
            .is_some_and(|tiers| tiers.values().any(listed))
    {
        return NOTHING;
    }
    let action = &effect["Action"];
    let kind = action["$type"].as_str().unwrap_or_default();
    let verb = strip_action(kind);
    let mut key = Some(
        match action
            .get("AttributeType")
            .filter(|v| truthy(Some(v)))
            .and_then(Value::as_str)
        {
            Some(k) => k.to_owned(),
            None => format!("{verb}Amount"),
        },
    );
    let mut value = action.get("Value").cloned();
    if accessor == ["mod"] {
        value = value
            .as_ref()
            .and_then(|v| v.get("Modifier"))
            .filter(|v| truthy(Some(v)))
            .and_then(|m| m.get("Value"))
            .cloned();
    } else if accessor == ["target"] || accessor == ["targets"] {
        value = action.get("TargetCount").cloned();
        let target_verb = match verb.as_str() {
            "FlyingStart" | "FlyingStop" => "Flying",
            other => other,
        };
        key = Some(format!("{target_verb}Targets"));
    } else if !accessor.is_empty() {
        return NOTHING;
    } else if kind == "TActionGameSpawnCards" {
        value = action
            .get("SpawnContext")
            .filter(|v| truthy(Some(v)))
            .and_then(|c| c.get("Limit"))
            .cloned();
        key = None;
    }
    let mut number = if truthy(value.as_ref()) {
        static_value(value.as_ref().unwrap_or(&Value::Null), attributes, blocked)
    } else {
        attribute(attributes, key.as_deref(), blocked)
    };
    let mut unit = "number";
    let operation = action.get("Operation").and_then(Value::as_str);
    if key.as_deref().is_some_and(|k| DURATIONS.contains(&k))
        && !matches!(operation, Some("Multiply" | "Percent"))
    {
        unit = "seconds";
        number = number.map(|n| Num::F(n.as_f64() / 1000.0));
    }
    Token {
        number: number.map(Num::normalized),
        key,
        unit,
    }
}

/// `re.sub("^T(?:Aura)?Action(?:Player|Card)", "", kind)`.
fn strip_action(kind: &str) -> String {
    let Some(rest) = kind.strip_prefix('T') else {
        return kind.to_owned();
    };
    let rest = rest.strip_prefix("Aura").unwrap_or(rest);
    let Some(rest) = rest.strip_prefix("Action") else {
        return kind.to_owned();
    };
    for p in ["Player", "Card"] {
        if let Some(r) = rest.strip_prefix(p) {
            return r.to_owned();
        }
    }
    kind.to_owned()
}

/// Python's `\w` for `str` patterns: `str.isalnum()` or `_`.
fn word(c: char) -> bool {
    c == '_' || c.is_alphanumeric()
}

pub struct Language {
    locale: &'static str,
    translations: HashMap<String, String>,
    /// Keyword entries by word, sorted.
    pub keywords: BTreeMap<String, Value>,
    labels: HashMap<String, String>,
    /// Labels ordered longest-first so prefix matching picks the most specific keyword.
    alternatives: Vec<String>,
}

impl Language {
    pub fn new(
        locale: &'static str,
        keywords: &[(String, Value)],
        translations: HashMap<String, String>,
    ) -> Self {
        let localize = |text: Option<&str>| -> Value {
            match text {
                None => Value::Null,
                Some("") => json!(""),
                Some(t) if locale == "en" => json!(t),
                Some(t) => {
                    let hash = hex(&Md5::digest(t.as_bytes()));
                    translations.get(&hash).map_or(Value::Null, |s| json!(s))
                }
            }
        };
        let mut sorted: Vec<&(String, Value)> = keywords.iter().collect();
        sorted.sort_by(|a, b| a.0.cmp(&b.0));
        let mut out = BTreeMap::new();
        let mut order = Vec::new();
        for (word, entry) in sorted {
            if word == "Invalid" {
                continue;
            }
            out.insert(
                word.clone(),
                json!({
                    "label": localize(Some(word)),
                    "description": localize(entry.get("Keyword").and_then(Value::as_str)),
                    "icon": entry.get("Icon").cloned().unwrap_or(Value::Null),
                }),
            );
            order.push(word.clone());
        }
        let mut labels = HashMap::new();
        let mut label_order = Vec::new();
        for word in &order {
            if let Some(label) = out[word]["label"].as_str().filter(|l| !l.is_empty()) {
                if !labels.contains_key(label) {
                    labels.insert(label.to_owned(), word.clone());
                    label_order.push(label.to_owned());
                }
            }
        }
        // Python's sort by length, reversed, keeps equal lengths in insertion order.
        let mut alternatives = label_order;
        alternatives.sort_by_key(|l| std::cmp::Reverse(l.chars().count()));
        Self {
            locale,
            translations,
            keywords: out,
            labels,
            alternatives,
        }
    }

    fn text(&self, content: &Value) -> Option<String> {
        let raw = if self.locale == "en" {
            content["Text"].as_str().map(str::to_owned)
        } else {
            content["Key"]
                .as_str()
                .and_then(|k| self.translations.get(k))
                .cloned()
        };
        raw.map(|s| normalize_newlines(&s))
    }

    fn literals(&self, text: &str, out: &mut Vec<Value>) {
        let english = self.locale == "en";
        let mut cursor = 0;
        let mut i = 0;
        while i < text.len() {
            let before_ok = !english || text[..i].chars().next_back().is_none_or(|c| !word(c));
            let mut matched = None;
            if before_ok {
                for alt in &self.alternatives {
                    if text[i..].starts_with(alt.as_str()) {
                        let end = i + alt.len();
                        if !english || text[end..].chars().next().is_none_or(|c| !word(c)) {
                            matched = Some(alt);
                            break;
                        }
                    }
                }
            }
            if let Some(alt) = matched {
                if cursor < i {
                    out.push(json!({ "text": &text[cursor..i] }));
                }
                out.push(json!({ "keyword": self.labels[alt], "label": alt }));
                i += alt.len();
                cursor = i;
            } else {
                i += text[i..].chars().next().map_or(1, char::len_utf8);
            }
        }
        if cursor < text.len() {
            out.push(json!({ "text": &text[cursor..] }));
        }
    }
}

/// `\{([^{}]+)\}` matches: (start, end, inner).
fn tokens(text: &str) -> Vec<(usize, usize, &str)> {
    let mut out = Vec::new();
    let bytes = text.as_bytes();
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] == b'{' {
            let mut j = i + 1;
            while j < bytes.len() && bytes[j] != b'{' && bytes[j] != b'}' {
                j += 1;
            }
            if j < bytes.len() && bytes[j] == b'}' && j > i + 1 {
                out.push((i, j + 1, &text[i + 1..j]));
                i = j + 1;
                continue;
            }
        }
        i += 1;
    }
    out
}

struct TierContext {
    tier: &'static str,
    attributes: Attributes,
    blocked: HashSet<String>,
}

fn tooltip_line(
    index: usize,
    content: &Value,
    contexts: &[&TierContext],
    card: &Value,
    source: &Value,
    from_card: bool,
    language: &Language,
) -> Value {
    let active: Vec<&str> = contexts.iter().map(|c| c.tier).collect();
    let mut line = Map::new();
    line.insert("id".into(), json!(index));
    line.insert("tiers".into(), json!(active));
    line.insert("available".into(), json!(false));
    line.insert("resolved".into(), json!("none"));
    let english = content["Text"].as_str().unwrap_or_default();
    let text = language.text(content);
    let Some(text) = text.filter(|t| !t.is_empty()) else {
        line.insert("segments".into(), json!([]));
        return Value::Object(line);
    };
    let found = tokens(&text);
    let mut ours: Vec<&str> = found.iter().map(|t| t.2).collect();
    let mut theirs: Vec<&str> = tokens(english).iter().map(|t| t.2).collect();
    ours.sort_unstable();
    theirs.sort_unstable();
    if ours != theirs {
        line.insert("segments".into(), json!([]));
        return Value::Object(line);
    }
    line.insert("available".into(), json!(true));
    let mut segments = Vec::new();
    let (mut known, mut total, mut cursor) = (0usize, 0usize, 0usize);
    for (start, end, inner) in found {
        language.literals(&text[cursor..start], &mut segments);
        let whole = &text[start..end];
        let mut segment = Map::new();
        segment.insert("token".into(), json!(whole));
        let mut values = Map::new();
        for ctx in contexts {
            let token = token_value(
                inner,
                card,
                source,
                from_card,
                &card["Tiers"][ctx.tier],
                &ctx.attributes,
                &ctx.blocked,
            );
            let Some(number) = token.number else { continue };
            values.insert(ctx.tier.to_owned(), number.to_value());
            let percent = english.contains(&format!("{whole}%"));
            segment.insert(
                "unit".into(),
                json!(if percent { "percent" } else { token.unit }),
            );
            let key = token.key.as_deref().unwrap_or_default();
            let keyword = attribute_keyword(key).map_or_else(
                || key.strip_suffix("Amount").unwrap_or(key).to_owned(),
                str::to_owned,
            );
            if language.keywords.contains_key(&keyword) {
                segment.insert("keyword".into(), json!(keyword));
            }
        }
        known += values.len();
        total += active.len();
        if !values.is_empty() {
            segment.insert("tiers".into(), Value::Object(values));
        }
        segments.push(Value::Object(segment));
        cursor = end;
    }
    language.literals(&text[cursor..], &mut segments);
    line.insert(
        "resolved".into(),
        json!(if known == total {
            "full"
        } else if known > 0 {
            "partial"
        } else {
            "none"
        }),
    );
    line.insert("segments".into(), Value::Array(segments));
    Value::Object(line)
}

fn tooltip_lines(
    tooltips: Option<&Value>,
    contexts: &[TierContext],
    card: &Value,
    source: &Value,
    from_card: bool,
    language: &Language,
) -> Vec<Value> {
    let Some(tooltips) = tooltips.and_then(Value::as_array) else {
        return Vec::new();
    };
    let active: Vec<&TierContext> = contexts.iter().collect();
    tooltips
        .iter()
        .enumerate()
        .filter_map(|(index, tooltip)| {
            let content = &tooltip["Content"];
            (truthy(content.get("Text")) && !active.is_empty())
                .then(|| tooltip_line(index, content, &active, card, source, from_card, language))
        })
        .collect()
}

fn ids_contain(list: &Value, id: &Value) -> bool {
    list.as_array().is_some_and(|a| a.contains(id))
}

fn quest_reward_source(card: &Value, reward: &Value) -> Value {
    let mut source = reward.clone();
    let Some(tooltips) = reward
        .get("Localization")
        .and_then(|localization| localization.get("Tooltips"))
        .and_then(Value::as_array)
    else {
        return source;
    };
    for tooltip in tooltips {
        let Some(text) = tooltip["Content"]["Text"].as_str() else {
            continue;
        };
        for (_, _, token) in tokens(text) {
            let parts: Vec<&str> = token.split('.').collect();
            let Some(pool) = (match parts.first().copied() {
                Some("ability") => Some("Abilities"),
                Some("aura") => Some("Auras"),
                _ => None,
            }) else {
                continue;
            };
            let Some(effect_id) = parts.get(1).copied() else {
                continue;
            };
            let Some(effects) = source.get_mut(pool).and_then(Value::as_object_mut) else {
                continue;
            };
            let card_has_effect = card
                .get(pool)
                .and_then(Value::as_object)
                .is_some_and(|card_effects| card_effects.contains_key(effect_id));
            if effects.len() == 1 && !effects.contains_key(effect_id) && !card_has_effect {
                if let Some(effect) = effects.values().next().cloned() {
                    effects.insert(effect_id.to_owned(), effect);
                }
            }
        }
    }
    source
}

fn art_key(card: &Value) -> Option<&str> {
    card.get("ArtKey")
        .and_then(Value::as_str)
        .map(str::trim)
        .filter(|k| !k.is_empty() && !k.eq_ignore_ascii_case("invalid"))
}

pub fn card_definition(card: &Value, language: &Language) -> Result<Value> {
    let card_tiers = card["Tiers"]
        .as_object()
        .ok_or_else(|| anyhow!("card without Tiers"))?;
    let mut attributes = Map::new();
    let mut tiers: Vec<(&'static str, Attributes)> = Vec::new();
    for tier in TIER_ORDER {
        if let Some(t) = card_tiers.get(tier) {
            if let Some(a) = t["Attributes"].as_object() {
                for (k, v) in a {
                    attributes.insert(k.clone(), v.clone());
                }
            }
            tiers.push((tier, attributes.clone()));
        }
    }
    let mut definition = Map::new();
    if card["SpawningEligibility"] == "Never" && matches!(art_key(card), None | Some("Placeholder"))
    {
        definition.insert("codexVisible".into(), json!(false));
    }
    definition.insert(
        "title".into(),
        language
            .text(&card["Localization"]["Title"])
            .map_or(Value::Null, Value::String),
    );
    for (out, key) in [
        ("type", "Type"),
        ("size", "Size"),
        ("heroes", "Heroes"),
        ("tags", "Tags"),
        ("startingTier", "StartingTier"),
    ] {
        definition.insert(out.into(), card.get(key).cloned().unwrap_or(Value::Null));
    }
    match card["$type"].as_str() {
        Some("TCardMusicNoteSocketEffect") => {
            let note = card["MusicNote"].as_str().unwrap_or_default();
            let (tag, icon) = match note {
                "A" => (Some("Weapon"), "damage"),
                "B" => (Some("Burn"), "burn"),
                "C" => (Some("Slow"), "slow"),
                "D" => (Some("Shield"), "shield"),
                "E" => (Some("Heal"), "heal"),
                "F" => (Some("Haste"), "haste"),
                "G" => (Some("Tempo"), "tempo"),
                _ => (None, "gem"),
            };
            let mut socket = json!({
                "kind": "musicNote", "musicNote": note, "icon": icon
            });
            if let Some(tag) = tag {
                socket["tag"] = json!(tag);
            }
            definition.insert("socketEffect".into(), socket);
        }
        Some("TCardSocketEffect") => {
            let attribute = card["Auras"]
                .as_object()
                .into_iter()
                .flat_map(|a| a.values())
                .find_map(|a| {
                    a["Action"]["AttributeType"]
                        .as_str()
                        .filter(|attribute| matches!(*attribute, "Heated" | "Chilled"))
                })
                .unwrap_or_default();
            let (attribute, icon) = match attribute {
                "Heated" => (Some("heated"), "burn"),
                "Chilled" => (Some("chilled"), "freeze"),
                _ => (None, "gem"),
            };
            let mut socket = json!({ "kind": "attribute", "icon": icon });
            if let Some(attribute) = attribute {
                socket["attribute"] = json!(attribute);
            }
            definition.insert("socketEffect".into(), socket);
        }
        _ => {}
    }
    definition.insert(
        "attributes".into(),
        Value::Object(
            tiers
                .iter()
                .map(|(t, a)| ((*t).to_owned(), Value::Object(a.clone())))
                .collect(),
        ),
    );
    let empty = Map::new();
    let auras_of_card = card["Auras"].as_object().unwrap_or(&empty);
    let mut sources: Vec<(Option<&String>, &Value)> = vec![(None, card)];
    if let Some(e) = card.get("Enchantments").and_then(Value::as_object) {
        sources.extend(e.iter().map(|(k, v)| (Some(k), v)));
    }
    let mut enchantments = Map::new();
    for (enchant, source) in sources {
        let mut contexts = Vec::new();
        for (tier, attrs) in &tiers {
            let aura_ids = &card_tiers[*tier]["AuraIds"];
            let mut auras: Vec<&Value> = auras_of_card
                .iter()
                .filter(|(k, _)| ids_contain(aura_ids, &json!(k)))
                .map(|(_, v)| v)
                .collect();
            if enchant.is_some() {
                if let Some(extra) = source["Auras"].as_object() {
                    auras.extend(extra.values());
                }
            }
            let mut merged = attrs.clone();
            if let Some(extra) = source
                .get("Attributes")
                .filter(|v| truthy(Some(v)))
                .and_then(Value::as_object)
            {
                for (k, v) in extra {
                    merged.insert(k.clone(), v.clone());
                }
            }
            let blocked = resolved_self_aura_attributes(&auras, &mut merged);
            contexts.push(TierContext {
                tier,
                attributes: merged,
                blocked,
            });
        }
        let mut lines = Vec::new();
        let tooltips = source
            .get("Localization")
            .filter(|v| truthy(Some(v)))
            .and_then(|l| l.get("Tooltips"))
            .and_then(Value::as_array);
        for (index, tooltip) in tooltips.into_iter().flatten().enumerate() {
            let active: Vec<&TierContext> = contexts
                .iter()
                .filter(|c| {
                    enchant.is_some()
                        || ids_contain(&card_tiers[c.tier]["TooltipIds"], &json!(index))
                })
                .collect();
            let content = &tooltip["Content"];
            if !active.is_empty() && truthy(content.get("Text")) {
                lines.push(tooltip_line(
                    index,
                    content,
                    &active,
                    card,
                    source,
                    enchant.is_none(),
                    language,
                ));
            }
        }
        match enchant {
            Some(name) => {
                enchantments.insert(
                    name.clone(),
                    json!({ "tags": source["Tags"], "lines": lines }),
                );
            }
            None => {
                definition.insert("lines".into(), Value::Array(lines));
            }
        }
    }
    if let Some(raw_quests) = card
        .get("Quests")
        .and_then(Value::as_array)
        .filter(|quests| !quests.is_empty())
    {
        let mut quests = Vec::new();
        for quest in raw_quests {
            let mut entries = Vec::new();
            for entry in quest["Entries"].as_array().into_iter().flatten() {
                let condition_contexts: Vec<TierContext> = tiers
                    .iter()
                    .map(|(tier, attrs)| {
                        let mut merged = attrs.clone();
                        let card_auras: Vec<&Value> = auras_of_card
                            .iter()
                            .filter(|(id, _)| {
                                ids_contain(&card_tiers[*tier]["AuraIds"], &json!(id))
                            })
                            .map(|(_, aura)| aura)
                            .collect();
                        let blocked = resolved_self_aura_attributes(&card_auras, &mut merged);
                        TierContext {
                            tier,
                            attributes: merged,
                            blocked,
                        }
                    })
                    .collect();
                let condition = tooltip_lines(
                    entry.get("Localization").and_then(|v| v.get("Tooltips")),
                    &condition_contexts,
                    card,
                    card,
                    true,
                    language,
                );

                let reward = &entry["Reward"];
                let reward_source = quest_reward_source(card, reward);
                let reward_tiers = reward
                    .get("Tiers")
                    .and_then(Value::as_object)
                    .filter(|tiers| !tiers.is_empty());
                let reward_auras: Vec<&Value> = reward
                    .get("Auras")
                    .and_then(Value::as_object)
                    .map(|auras| auras.values().collect())
                    .unwrap_or_default();
                let mut cumulative_reward_attributes = reward
                    .get("Attributes")
                    .and_then(Value::as_object)
                    .cloned()
                    .unwrap_or_default();
                let reward_contexts: Vec<TierContext> = tiers
                    .iter()
                    .filter_map(|(tier, attrs)| {
                        let reward_tier = reward_tiers.and_then(|tiers| tiers.get(*tier));
                        if reward_tiers.is_some() && reward_tier.is_none() {
                            return None;
                        }
                        if let Some(extra) = reward_tier
                            .and_then(|tier| tier.get("Attributes"))
                            .and_then(Value::as_object)
                        {
                            cumulative_reward_attributes.extend(extra.clone());
                        }
                        let mut merged = attrs.clone();
                        merged.extend(cumulative_reward_attributes.clone());
                        let mut all_auras: Vec<&Value> = auras_of_card
                            .iter()
                            .filter(|(id, _)| {
                                ids_contain(&card_tiers[*tier]["AuraIds"], &json!(id))
                            })
                            .map(|(_, aura)| aura)
                            .collect();
                        all_auras.extend(reward_auras.iter().copied());
                        let blocked = resolved_self_aura_attributes(&all_auras, &mut merged);
                        Some(TierContext {
                            tier,
                            attributes: merged,
                            blocked,
                        })
                    })
                    .collect();
                let reward_lines = tooltip_lines(
                    reward.get("Localization").and_then(|v| v.get("Tooltips")),
                    &reward_contexts,
                    card,
                    &reward_source,
                    false,
                    language,
                );
                entries.push(json!({
                    "condition": condition,
                    "reward": reward_lines,
                }));
            }
            if !entries.is_empty() {
                quests.push(json!({ "entries": entries }));
            }
        }
        if !quests.is_empty() {
            definition.insert("quests".into(), Value::Array(quests));
        }
    }
    definition.insert("enchantments".into(), Value::Object(enchantments));
    Ok(Value::Object(definition))
}

/// Each distinct enchantment definition is stored once; a card names it by its position.
fn shared_enchantments(cards: &BTreeMap<String, Value>) -> (BTreeMap<String, Value>, Vec<Value>) {
    let mut table = Vec::new();
    let mut positions: HashMap<String, usize> = HashMap::new();
    let mut compact = BTreeMap::new();
    for (key, card) in cards {
        let mut refs = Map::new();
        let mut names: Vec<(&String, &Value)> = card["enchantments"]
            .as_object()
            .map(|o| o.iter().collect())
            .unwrap_or_default();
        names.sort_by(|a, b| a.0.cmp(b.0));
        for (name, effect) in names {
            let identity = canonical(effect);
            let position = *positions.entry(identity).or_insert_with(|| {
                table.push(effect.clone());
                table.len() - 1
            });
            refs.insert(name.clone(), json!(position));
        }
        let mut card = card.clone();
        card["enchantments"] = Value::Object(refs);
        compact.insert(key.clone(), card);
    }
    (compact, table)
}

/// Python's `str.strip()`.
pub(crate) fn strip(s: &str) -> &str {
    s.trim_matches(|c: char| c.is_whitespace() || ('\u{1c}'..='\u{1f}').contains(&c))
}

/// One pass over `GameData.db`'s `cards` table feeding Card Text, Encounters and Card Art extraction.
pub(crate) struct GameCards {
    /// Item and skill JSON rows in SQLite scan order.
    pub definitions: Vec<(String, Value)>,
    /// Socket effects are kept in their own Card Text map so Item and Skill consumers remain stable.
    pub socket_effects: Vec<(String, Value)>,
    /// Combat, event and pedestal encounter JSON rows in SQLite scan order.
    pub encounters: Vec<(String, Value)>,
    /// Encounter step JSON rows keyed by template id.
    pub steps: HashMap<String, Value>,
    /// `(template_id, $type, ArtKey)` for items, skills, encounters and steps in SQLite scan order.
    pub cards: Vec<(String, String, Option<String>)>,
    /// English titles for every card with a non-empty `Localization.Title.Text`.
    pub names: BTreeMap<String, String>,
    /// `template_id → Localization.Title.Key` for non-definition card types (encounters, steps, etc.).
    pub title_keys: BTreeMap<String, String>,
    /// Every template id present in `GameData.db`.
    pub current: HashSet<String>,
}

pub(crate) fn read_game_cards(db: &Connection) -> Result<GameCards> {
    let mut definitions = Vec::new();
    let mut socket_effects = Vec::new();
    let mut encounters = Vec::new();
    let mut steps = HashMap::new();
    let mut cards = Vec::new();
    let mut names = BTreeMap::new();
    let mut title_keys = BTreeMap::new();
    let mut current = HashSet::new();
    let mut stmt = db.prepare("SELECT id, data FROM cards")?;
    let mut rows = stmt.query([])?;
    while let Some(row) = rows.next()? {
        let id = text_column(row, 0)?;
        let data: Value = serde_json::from_str(&text_column(row, 1)?)?;
        let title_obj = data.get("Localization").and_then(|l| l.get("Title"));
        if let Some(title) = title_obj
            .and_then(|t| t.get("Text"))
            .and_then(Value::as_str)
        {
            let title = strip(title);
            if !title.is_empty() {
                names.insert(id.clone(), title.to_owned());
            }
        }
        let kind = data["$type"].as_str();
        let is_definition = matches!(kind, Some("TCardItem" | "TCardSkill"));
        let is_socket_effect = matches!(
            kind,
            Some("TCardMusicNoteSocketEffect" | "TCardSocketEffect")
        );
        if !is_definition && !is_socket_effect {
            if let Some(key) = title_obj
                .and_then(|t| t.get("Key"))
                .and_then(Value::as_str)
                .map(str::trim)
                .filter(|k| !k.is_empty())
            {
                title_keys.insert(id.clone(), key.to_owned());
            }
        }
        if let Some(kind) = kind.filter(|k| {
            matches!(
                *k,
                "TCardItem"
                    | "TCardSkill"
                    | "TCardMusicNoteSocketEffect"
                    | "TCardSocketEffect"
                    | "TCardEncounterCombat"
                    | "TCardEncounterEvent"
                    | "TCardEncounterPedestal"
                    | "TCardEncounterStep"
            )
        }) {
            let art = art_key(&data).map(str::to_owned);
            if !is_socket_effect {
                cards.push((id.clone(), kind.to_owned(), art));
            }
            if is_definition {
                definitions.push((id.clone(), data));
            } else if is_socket_effect {
                socket_effects.push((id.clone(), data));
            } else if kind == "TCardEncounterStep" {
                steps.insert(id.clone(), data);
            } else {
                encounters.push((id.clone(), data));
            }
        }
        current.insert(id);
    }
    Ok(GameCards {
        definitions,
        socket_effects,
        encounters,
        steps,
        cards,
        names,
        title_keys,
        current,
    })
}

pub(crate) fn text_column(row: &rusqlite::Row<'_>, i: usize) -> rusqlite::Result<String> {
    use rusqlite::types::ValueRef;
    Ok(match row.get_ref(i)? {
        ValueRef::Text(t) | ValueRef::Blob(t) => String::from_utf8_lossy(t).into_owned(),
        _ => String::new(),
    })
}

pub(crate) fn load_translations(translations: &Path) -> Result<HashMap<String, String>> {
    let zh = Connection::open_with_flags(translations, rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY)
        .with_context(|| translations.display().to_string())?;
    let mut table: HashMap<String, String> = HashMap::new();
    let mut stmt = zh.prepare("SELECT hash, text FROM translation")?;
    let mut rows = stmt.query([])?;
    while let Some(row) = rows.next()? {
        table.insert(text_column(row, 0)?, text_column(row, 1)?);
    }
    Ok(table)
}

/// Resolve static `{ability.*}` / `{aura.*}` tokens in a `TCardEncounterStep` description.
pub(crate) fn resolve_step_description(
    step: &Value,
    locale: &'static str,
    zh_table: &HashMap<String, String>,
    keywords: &[(String, Value)],
) -> Option<String> {
    let content = step.get("Localization")?.get("Description")?;
    let english = content.get("Text").and_then(Value::as_str).map(strip)?;
    if english.is_empty() {
        return None;
    }
    let language = Language::new(
        locale,
        keywords,
        if locale == "en" {
            HashMap::new()
        } else {
            zh_table.clone()
        },
    );
    let localized = normalize_newlines(
        &language
            .text(content)
            .filter(|t| !t.is_empty())
            .unwrap_or_else(|| english.to_owned()),
    );
    let attrs = step
        .get("Attributes")
        .and_then(Value::as_object)
        .cloned()
        .unwrap_or_default();
    let empty_tier = Value::Null;
    let blocked = HashSet::new();
    let found = tokens(&localized);
    if found.is_empty() {
        return Some(localized);
    }
    let mut out = String::with_capacity(localized.len());
    let mut cursor = 0usize;
    for (start, end, inner) in found {
        out.push_str(&localized[cursor..start]);
        let whole = &localized[start..end];
        let tok = token_value(inner, step, step, false, &empty_tier, &attrs, &blocked);
        if let Some(num) = tok.number {
            let rest_trimmed = localized[end..].trim_start();
            let rest_lower = rest_trimmed.to_lowercase();
            let already_has_seconds =
                rest_trimmed.starts_with('秒') || rest_lower.starts_with("second");
            let effective_unit = if tok.unit == "seconds" && already_has_seconds {
                "number"
            } else {
                tok.unit
            };
            let formatted = format_num(&num, effective_unit, locale);
            out.push_str(&formatted);
            let followed_by_percent = localized[end..].starts_with('%');
            if !followed_by_percent && tok.unit != "seconds" {
                if let Some(kw) = tok.key.as_deref().and_then(attribute_keyword) {
                    let label = language
                        .keywords
                        .get(kw)
                        .and_then(|v| v.get("label"))
                        .and_then(Value::as_str)
                        .unwrap_or(kw);
                    // Avoid repeating keyword if the surrounding text already states it.
                    if !rest_lower.starts_with(&label.to_lowercase())
                        && !rest_lower.starts_with(&kw.to_lowercase())
                    {
                        out.push(' ');
                        out.push_str(label);
                    }
                }
            }
        } else {
            // Keep dynamic or unrecognized placeholders readable without fabricating zero.
            out.push_str(whole);
        }
        cursor = end;
    }
    out.push_str(&localized[cursor..]);
    Some(strip_unresolved_step_brackets(&out))
}

fn strip_unresolved_step_brackets(text: &str) -> String {
    let mut current = text.to_owned();
    loop {
        let mut removed = false;
        let bytes = current.as_bytes();
        let mut i = 0;
        while i < bytes.len() {
            if bytes[i] == b'[' {
                if let Some(rel_end) = current[i + 1..].find(']') {
                    let end = i + 1 + rel_end;
                    let inside = &current[i + 1..end];
                    if !inside.contains('[')
                        && (inside.contains("{ability.") || inside.contains("{aura."))
                    {
                        let cut_start = current[..i].trim_end_matches([' ', '\t']).len();
                        current = format!("{}{}", &current[..cut_start], &current[end + 1..]);
                        removed = true;
                        break;
                    }
                }
            }
            i += 1;
        }
        if !removed {
            break;
        }
    }
    current.trim().to_owned()
}

fn format_num(num: &Num, unit: &str, locale: &str) -> String {
    let val = num.to_value();
    let s = if let Some(i) = val.as_i64() {
        i.to_string()
    } else if let Some(f) = val.as_f64() {
        if f.fract() == 0.0 {
            format!("{}", f as i64)
        } else {
            let formatted = format!("{f:.2}");
            formatted
                .trim_end_matches('0')
                .trim_end_matches('.')
                .to_owned()
        }
    } else {
        val.to_string()
    };
    if unit == "seconds" {
        if locale == "zh" {
            format!("{s} 秒")
        } else {
            format!("{s}s")
        }
    } else {
        s
    }
}

fn socket_effect_title_override(locale: &str, template_id: &str) -> Option<&'static str> {
    if locale != "zh" {
        return None;
    }
    match template_id {
        "c017c0dd-af3c-47e0-b510-3661d9dcd7f2" => Some("火位"),
        "d5515ae3-b98d-4272-8add-82f441969ffe" => Some("冰位"),
        _ => None,
    }
}

/// A previously written Card Text, to keep cards GameData no longer has.
pub struct Previous<'a> {
    pub dir: &'a Path,
    pub text: &'a Map<String, Value>,
}

/// Write `text-<locale>-<digest>.json` for each locale and return the file names.
pub(crate) fn write_card_text(
    db: &Connection,
    game_cards: &GameCards,
    translations: &Path,
    previous: Option<&Previous<'_>>,
    output: &Path,
    parallel: bool,
) -> Result<BTreeMap<String, String>> {
    let zh = Connection::open_with_flags(translations, rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY)
        .with_context(|| translations.display().to_string())?;
    let mut table: HashMap<String, String> = HashMap::new();
    {
        let mut stmt = zh.prepare("SELECT hash, text FROM translation")?;
        let mut rows = stmt.query([])?;
        while let Some(row) = rows.next()? {
            table.insert(text_column(row, 0)?, text_column(row, 1)?);
        }
    }
    let tooltips: String = db.query_row("SELECT data FROM tooltips", [], |r| text_column(r, 0))?;
    let keywords = ordered_object(&tooltips)?;
    let definitions = &game_cards.definitions;
    let socket_definitions = &game_cards.socket_effects;
    let current = &game_cards.current;
    let write_locale = |locale: &'static str| -> Result<_> {
        let mut language = Language::new(
            locale,
            &keywords,
            if locale == "en" {
                HashMap::new()
            } else {
                table.clone()
            },
        );
        let mut cards = BTreeMap::new();
        for (key, card) in definitions {
            cards.insert(
                key.clone(),
                card_definition(card, &language).with_context(|| key.clone())?,
            );
        }
        let mut socket_effects = BTreeMap::new();
        for (key, card) in socket_definitions {
            let mut definition = card_definition(card, &language).with_context(|| key.clone())?;
            if let Some(title) = socket_effect_title_override(locale, key) {
                definition["title"] = json!(title);
            }
            socket_effects.insert(key.clone(), definition);
        }
        let mut tags = BTreeSet::new();
        for card in cards.values() {
            let sources = std::iter::once(card).chain(
                card["enchantments"]
                    .as_object()
                    .into_iter()
                    .flat_map(|o| o.values()),
            );
            for source in sources {
                for tag in source["tags"].as_array().into_iter().flatten() {
                    if let Some(t) = tag.as_str() {
                        tags.insert(t.to_owned());
                    }
                }
            }
        }
        // Source order: a later keyword with the same Tag replaces an earlier one.
        let mut tag_labels = Map::new();
        for (word, entry) in &keywords {
            let Some(tag) = entry["Tag"].as_str() else {
                continue;
            };
            if !tags.contains(tag) {
                continue;
            }
            let label = language
                .keywords
                .get(word)
                .ok_or_else(|| anyhow!("keyword {word} has a used Tag but no entry"))?["label"]
                .clone();
            if truthy(Some(&label)) {
                tag_labels.insert(tag.to_owned(), label);
            }
        }
        let mut extra_names: BTreeMap<String, String> = BTreeMap::new();
        if locale != "en" {
            for (id, title_key) in &game_cards.title_keys {
                if let Some(translated) = table
                    .get(title_key)
                    .map(|s| strip(s))
                    .filter(|s| !s.is_empty())
                {
                    extra_names.insert(id.clone(), translated.to_owned());
                }
            }
        }
        if let Some(previous) = previous {
            if let Some(filename) = previous.text.get(locale).and_then(Value::as_str) {
                merge_previous(
                    previous.dir,
                    filename,
                    locale,
                    current,
                    &tags,
                    &mut cards,
                    &mut socket_effects,
                    &mut extra_names,
                    &mut language,
                    &mut tag_labels,
                )?;
            }
        }
        for key in socket_effects.keys() {
            extra_names.remove(key);
        }
        let mut all_definitions = cards;
        all_definitions.extend(socket_effects);
        let (all_definitions, enchantments) = shared_enchantments(&all_definitions);
        let socket_effects = all_definitions
            .iter()
            .filter(|(_, card)| card.get("socketEffect").is_some())
            .map(|(key, card)| (key.clone(), card.clone()))
            .collect::<BTreeMap<_, _>>();
        let cards = all_definitions
            .into_iter()
            .filter(|(key, _)| !socket_effects.contains_key(key))
            .collect::<BTreeMap<_, _>>();
        let mut payload = json!({
            "version": TEXT_VERSION,
            "locale": locale,
            "cards": cards,
            "socketEffects": socket_effects,
            "enchantments": enchantments,
            "keywords": language.keywords,
            "tagLabels": tag_labels,
        });
        if !extra_names.is_empty() {
            payload["names"] = json!(extra_names);
        }
        let data = canonical(&payload);
        let filename = Asset::Text(locale).write(output, data.as_bytes())?;
        Ok((locale.to_owned(), filename))
    };
    if parallel {
        // The two locales share immutable card definitions and write distinct files.
        let [en, zh] = LOCALES;
        std::thread::scope(|scope| {
            let english = scope.spawn(|| write_locale(en));
            let chinese = write_locale(zh)?;
            let english = english
                .join()
                .map_err(|_| anyhow!("English card text worker stopped"))??;
            Ok(BTreeMap::from([english, chinese]))
        })
    } else {
        LOCALES.into_iter().map(write_locale).collect()
    }
}

#[expect(
    clippy::too_many_arguments,
    reason = "the merge touches every part of one locale's payload"
)]
fn merge_previous(
    dir: &Path,
    filename: &str,
    locale: &str,
    current: &HashSet<String>,
    tags: &BTreeSet<String>,
    cards: &mut BTreeMap<String, Value>,
    socket_effects: &mut BTreeMap<String, Value>,
    extra_names: &mut BTreeMap<String, String>,
    language: &mut Language,
    tag_labels: &mut Map<String, Value>,
) -> Result<()> {
    let prior = files::previous(
        dir,
        filename,
        Asset::Text(locale),
        TEXT_VERSION,
        "Card Text",
    )?;
    let shared = prior["enchantments"]
        .as_array()
        .context("missing shared enchantments")?;
    let restore = |card: &Value| -> Result<Value> {
        let mut restored = card.clone();
        let mut inline = Map::new();
        for (name, effect) in card["enchantments"].as_object().into_iter().flatten() {
            let resolved = effect
                .as_u64()
                .and_then(|i| shared.get(i as usize))
                .cloned()
                .context("bad enchantment position")?;
            inline.insert(name.clone(), resolved);
        }
        restored["enchantments"] = Value::Object(inline);
        Ok(restored)
    };
    for (key, card) in prior["cards"].as_object().into_iter().flatten() {
        if current.contains(key) {
            continue;
        }
        cards.insert(key.clone(), restore(card)?);
    }
    for (key, card) in prior["socketEffects"].as_object().into_iter().flatten() {
        if current.contains(key) {
            continue;
        }
        socket_effects.insert(key.clone(), restore(card)?);
    }
    if locale != "en" {
        for (key, name) in prior["names"].as_object().into_iter().flatten() {
            if current.contains(key) {
                continue;
            }
            if let Some(title) = name.as_str().map(strip).filter(|s| !s.is_empty()) {
                extra_names
                    .entry(key.clone())
                    .or_insert_with(|| title.to_owned());
            }
        }
    }
    for (key, entry) in prior["keywords"].as_object().into_iter().flatten() {
        language
            .keywords
            .entry(key.clone())
            .or_insert_with(|| entry.clone());
    }
    for (tag, label) in prior["tagLabels"].as_object().into_iter().flatten() {
        if !tags.contains(tag) {
            tag_labels.insert(tag.clone(), label.clone());
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Fixture {
        raw: Value,
        keywords: Vec<(String, Value)>,
        zh: HashMap<String, String>,
    }

    fn fixture() -> Fixture {
        let text = include_str!("../tests/fixtures/card-text.json");
        let raw: Value = serde_json::from_str(text).unwrap();
        let keywords = raw["keywords"]
            .as_object()
            .unwrap()
            .iter()
            .map(|(k, v)| (k.clone(), v.clone()))
            .collect();
        let zh = raw["zh"]
            .as_object()
            .unwrap()
            .iter()
            .map(|(k, v)| (k.clone(), v.as_str().unwrap_or_default().to_owned()))
            .collect();
        Fixture { raw, keywords, zh }
    }

    fn by_title<'a>(f: &'a Fixture, title: &str) -> &'a Value {
        f.raw["cards"]
            .as_object()
            .unwrap()
            .values()
            .find(|c| c["Localization"]["Title"]["Text"] == title)
            .unwrap()
    }

    fn english(f: &Fixture, title: &str) -> Value {
        card_definition(
            by_title(f, title),
            &Language::new("en", &f.keywords, HashMap::new()),
        )
        .unwrap()
    }

    fn values(line: &Value) -> &Value {
        &line["segments"]
            .as_array()
            .unwrap()
            .iter()
            .find(|s| s.get("tiers").is_some())
            .unwrap()["tiers"]
    }

    fn socket_card(note: Option<&str>, attribute: Option<&str>) -> Value {
        let title = match note {
            Some(note) => format!("{note} Note ({})", note),
            None => attribute.unwrap_or("Socket effect").to_owned(),
        };
        let tooltip = match note {
            Some(note) => format!("The {note} item here has its cooldown reduced by {{aura.0}}%"),
            None => format!("The item here is {}", attribute.unwrap_or("Socket effect")),
        };
        let title_key = hex(&Md5::digest(title.as_bytes()));
        let tooltip_key = hex(&Md5::digest(tooltip.as_bytes()));
        let mut card = json!({
            "$type": if note.is_some() {
                "TCardMusicNoteSocketEffect"
            } else {
                "TCardSocketEffect"
            },
            "Type": "SocketEffect",
            "Size": "Small",
            "Tags": [],
            "StartingTier": "Gold",
            "Localization": {
                "Title": { "Key": title_key, "Text": title },
                "Tooltips": [{ "Content": { "Key": tooltip_key, "Text": tooltip } }]
            },
            "Tiers": {
                "Gold": {
                    "Attributes": { "Custom_0": 10 },
                    "AbilityIds": [],
                    "AuraIds": ["0"],
                    "TooltipIds": [0]
                }
            }
        });
        if let Some(note) = note {
            card["MusicNote"] = json!(note);
            card["Auras"] = json!({
                "0": {
                    "Action": {
                        "$type": "TAuraActionCardModifyAttribute",
                        "AttributeType": "PercentCooldownReduction",
                        "Operation": "Add",
                        "Value": {
                            "$type": "TReferenceValueCardAttribute",
                            "AttributeType": "Custom_0",
                            "Target": { "$type": "TTargetCardSelf" }
                        }
                    }
                }
            });
        } else {
            card["Auras"] = json!({
                "0": {
                    "Action": {
                        "$type": "TAuraActionCardModifyAttribute",
                        "AttributeType": attribute,
                        "Operation": "Add",
                        "Value": {
                            "$type": "TReferenceValueCardAttribute",
                            "AttributeType": "Custom_0",
                            "Target": { "$type": "TTargetCardSelf" }
                        }
                    }
                }
            });
        }
        card
    }

    fn localized_socket_card(
        note: Option<&str>,
        attribute: Option<&str>,
    ) -> (Value, HashMap<String, String>) {
        let card = socket_card(note, attribute);
        let title = card["Localization"]["Title"]["Text"].as_str().unwrap();
        let tooltip = card["Localization"]["Tooltips"][0]["Content"]["Text"]
            .as_str()
            .unwrap();
        let zh_title = format!("中文 {title}");
        let zh_tooltip = match note {
            Some(note) => format!("此处的 {note} 物品冷却时间缩短 {{aura.0}}%"),
            None => format!("此处的物品处于 {} 状态", attribute.unwrap_or("槽位效果")),
        };
        let mut translations = HashMap::new();
        translations.insert(hex(&Md5::digest(title.as_bytes())), zh_title);
        translations.insert(hex(&Md5::digest(tooltip.as_bytes())), zh_tooltip);
        (card, translations)
    }

    #[test]
    fn radar_module_values_units_and_added_tag() {
        let f = fixture();
        let card = english(&f, "Radar Module");
        assert_eq!(card["startingTier"], "Silver");
        assert_eq!(card["tags"], json!(["Tech"]));
        assert_eq!(
            card["lines"],
            json!([{
                "id": 0, "available": true, "resolved": "full", "tiers": ["Silver", "Gold", "Diamond"],
                "segments": [
                    { "text": "When an enemy uses an item, items adjacent to this gain " },
                    { "token": "{ability.0}", "unit": "percent", "keyword": "Crit Chance", "tiers": { "Silver": 4, "Gold": 8, "Diamond": 12 } },
                    { "text": "% " },
                    { "keyword": "Crit Chance", "label": "Crit Chance" },
                ],
            }])
        );
        let icy = &card["enchantments"]["Icy"]["lines"][0];
        let tiers: Map<String, Value> = icy["tiers"]
            .as_array()
            .unwrap()
            .iter()
            .map(|t| (t.as_str().unwrap().to_owned(), json!(0.5)))
            .collect();
        assert!(icy["segments"].as_array().unwrap().contains(&json!({ "token": "{ability.e1}", "unit": "seconds", "keyword": "Freeze", "tiers": tiers })));
        assert!(card["enchantments"]["Obsidian"]["tags"]
            .as_array()
            .unwrap()
            .contains(&json!("Weapon")));
    }

    #[test]
    fn damage_ammo_and_multicast() {
        let f = fixture();
        let pistol = english(&f, "Pistol Sword");
        for line in pistol["lines"].as_array().unwrap() {
            assert_eq!(values(line), &json!({ "Gold": 15, "Diamond": 30 }));
        }
        let ammo: Vec<&Value> = pistol["attributes"]
            .as_object()
            .unwrap()
            .values()
            .map(|a| &a["AmmoMax"])
            .collect();
        assert_eq!(ammo, [&json!(3), &json!(3)]);
        let sword = english(&f, "Sword of Swords");
        for (line, amount) in [
            (&sword["lines"][0], 150),
            (&sword["enchantments"]["Shiny"]["lines"][0], 1),
        ] {
            assert_eq!(
                values(line),
                &json!({ "Diamond": amount, "Legendary": amount })
            );
        }
    }

    #[test]
    fn dynamic_values_preserve_the_token() {
        let f = fixture();
        for (name, token, status) in [
            ("Healthy Heart", "{ability.0}", "none"),
            ("Shortened Rage", "{aura.9}", "partial"),
        ] {
            let line = &english(&f, name)["lines"][0];
            assert_eq!(line["resolved"], status);
            assert!(line["segments"]
                .as_array()
                .unwrap()
                .contains(&json!({ "token": token })));
        }
    }

    #[test]
    fn locale_availability_and_keywords() {
        let f = fixture();
        let raw = by_title(&f, "Radar Module");
        let chinese = |translations: HashMap<String, String>| {
            card_definition(raw, &Language::new("zh", &f.keywords, translations)).unwrap()["lines"]
                [0]
            .clone()
        };
        let line = chinese(f.zh.clone());
        assert_eq!(line["resolved"], "full");
        let label = &f.zh["b62e02b57d80e3be252fe8484d70c8ea"];
        assert!(line["segments"]
            .as_array()
            .unwrap()
            .iter()
            .any(|s| s["keyword"] == "Crit Chance"
                && s["label"].as_str().is_some_and(|l| label.contains(l))));
        let key = raw["Localization"]["Tooltips"][0]["Content"]["Key"]
            .as_str()
            .unwrap()
            .to_owned();
        for translation in [Some("缺少占位符"), None] {
            let mut translations = f.zh.clone();
            match translation {
                Some(t) => translations.insert(key.clone(), t.to_owned()),
                None => translations.remove(&key),
            };
            let line = chinese(translations);
            assert_eq!(line["available"], false);
            assert_eq!(
                (&line["resolved"], &line["segments"]),
                (&json!("none"), &json!([]))
            );
        }
    }

    #[test]
    fn codex_hides_only_unspawnable_definitions_without_art() {
        let f = fixture();
        let language = Language::new("en", &f.keywords, HashMap::new());
        let mut raw = by_title(&f, "Radar Module").clone();
        for (eligibility, art, hidden) in [
            ("Never", "", true),
            ("Never", "Placeholder", true),
            ("Never", "real-art", false),
            ("GuidOnly", "Icon_Achievement_StayFrosty", false),
            ("Always", "", false),
        ] {
            raw["SpawningEligibility"] = json!(eligibility);
            raw["ArtKey"] = json!(art);
            let card = card_definition(&raw, &language).unwrap();
            assert_eq!(card["codexVisible"] == false, hidden, "{eligibility} {art}");
        }
    }

    #[test]
    fn all_enchantment_names_follow_the_same_definition_shape() {
        let f = fixture();
        let mut raw = by_title(&f, "Radar Module").clone();
        let names = "Deadly Ethereal Fiery Golden Heavy Icy Mystical Obsidian Radiant Restorative Shielded Shiny Tiny Toxic Turbo Mossy";
        let icy = raw["Enchantments"]["Icy"].clone();
        raw["Enchantments"] = Value::Object(
            names
                .split(' ')
                .map(|n| (n.to_owned(), icy.clone()))
                .collect(),
        );
        let definition =
            card_definition(&raw, &Language::new("en", &f.keywords, HashMap::new())).unwrap();
        let mut got: Vec<&String> = definition["enchantments"]
            .as_object()
            .unwrap()
            .keys()
            .collect();
        let mut want: Vec<String> = names.split(' ').map(str::to_owned).collect();
        got.sort();
        want.sort();
        assert_eq!(got, want.iter().collect::<Vec<_>>());
    }

    #[test]
    fn socket_effect_definitions_resolve_all_notes_and_attributes_in_both_locales() {
        for note in ["A", "B", "C", "D", "E", "F", "G"] {
            let (card, translations) = localized_socket_card(Some(note), None);
            for (locale, localizations) in [("en", HashMap::new()), ("zh", translations)] {
                let definition =
                    card_definition(&card, &Language::new(locale, &[], localizations)).unwrap();
                assert_eq!(definition["socketEffect"]["kind"], "musicNote");
                assert_eq!(definition["socketEffect"]["musicNote"], note);
                let line = &definition["lines"][0];
                assert_eq!(line["resolved"], "full", "{locale} {note}");
                assert!(line["segments"].as_array().unwrap().iter().all(|segment| {
                    segment.get("token").is_none() || segment["tiers"].get("Gold").is_some()
                }));
                assert_eq!(values(line), &json!({ "Gold": 10 }));
            }
        }
        for attribute in ["Heated", "Chilled"] {
            let (card, translations) = localized_socket_card(None, Some(attribute));
            for (locale, localizations) in [("en", HashMap::new()), ("zh", translations)] {
                let definition =
                    card_definition(&card, &Language::new(locale, &[], localizations)).unwrap();
                assert_eq!(definition["socketEffect"]["kind"], "attribute");
                assert_eq!(
                    definition["lines"][0]["resolved"], "full",
                    "{locale} {attribute}"
                );
                assert!(definition["lines"][0]["segments"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .all(|segment| segment.get("token").is_none()));
            }
        }
    }

    #[test]
    fn digest_delivery_preserves_retired_definitions_in_each_locale() {
        let f = fixture();
        let out = tempfile::tempdir().unwrap();
        let zh_path = out.path().join("zh-CN.bytes");
        {
            let zh = Connection::open(&zh_path).unwrap();
            zh.execute_batch("CREATE TABLE translation (hash, text)")
                .unwrap();
            for (k, v) in &f.zh {
                zh.execute("INSERT INTO translation VALUES (?1, ?2)", (k, v))
                    .unwrap();
            }
        }
        let db = Connection::open_in_memory().unwrap();
        db.execute_batch("CREATE TABLE cards (id, data); CREATE TABLE tooltips (data)")
            .unwrap();
        let cards = f.raw["cards"].as_object().unwrap();
        for (k, c) in cards {
            db.execute("INSERT INTO cards VALUES (?1, ?2)", (k, c.to_string()))
                .unwrap();
        }
        db.execute(
            "INSERT INTO tooltips VALUES (?1)",
            [f.raw["keywords"].to_string()],
        )
        .unwrap();
        let write = |text: Option<&Map<String, Value>>| {
            let previous = text.map(|text| Previous {
                dir: out.path(),
                text,
            });
            let game_cards = read_game_cards(&db).unwrap();
            write_card_text(
                &db,
                &game_cards,
                &zh_path,
                previous.as_ref(),
                out.path(),
                false,
            )
            .unwrap()
        };
        let files = write(None);
        let as_map = |files: &BTreeMap<String, String>| {
            files
                .iter()
                .map(|(k, v)| (k.clone(), json!(v)))
                .collect::<Map<_, _>>()
        };
        db.execute(
            "DELETE FROM cards WHERE id = ?1",
            [cards.keys().next().unwrap()],
        )
        .unwrap();
        assert_eq!(files, write(Some(&as_map(&files))));
        for (locale, name) in &files {
            let payload: Value =
                serde_json::from_slice(&std::fs::read(out.path().join(name)).unwrap()).unwrap();
            assert_eq!(
                (&payload["version"], &payload["locale"]),
                (&json!(2), &json!(locale))
            );
            let shared = payload["enchantments"].as_array().unwrap();
            assert_eq!(
                shared.len(),
                shared.iter().map(canonical).collect::<HashSet<_>>().len()
            );
            for card in payload["cards"].as_object().unwrap().values() {
                assert!(card["enchantments"]
                    .as_object()
                    .unwrap()
                    .values()
                    .all(|i| (i.as_u64().unwrap() as usize) < shared.len()));
            }
            let expected = if locale == "en" {
                json!({ "Weapon": "Weapon", "Relic": "Relic", "Tech": "Tech" })
            } else {
                json!({ "Weapon": "武器", "Tech": "科技" })
            };
            assert_eq!(payload["tagLabels"], expected);
            let ids: BTreeSet<&String> = payload["cards"].as_object().unwrap().keys().collect();
            assert_eq!(ids, cards.keys().collect());
        }
    }

    #[test]
    fn write_card_text_emits_and_retains_chinese_encounter_names_without_affecting_english() {
        let out = tempfile::tempdir().unwrap();
        let zh_path = out.path().join("zh-CN.bytes");
        {
            let zh = Connection::open(&zh_path).unwrap();
            zh.execute("CREATE TABLE translation (hash, text)", [])
                .unwrap();
            zh.execute(
                "INSERT INTO translation VALUES ('k-aila', ' 爱伊拉 '), ('k-empty', '   ')",
                [],
            )
            .unwrap();
        }
        let db = Connection::open_in_memory().unwrap();
        db.execute_batch("CREATE TABLE cards (id, data); CREATE TABLE tooltips (data)")
            .unwrap();
        db.execute("INSERT INTO tooltips VALUES ('{}')", [])
            .unwrap();
        db.execute(
            "INSERT INTO cards VALUES (?1, ?2)",
            (
                "enc-aila",
                json!({
                    "$type": "TCardEncounterEvent",
                    "ArtKey": "art-aila",
                    "Localization": { "Title": { "Key": "k-aila", "Text": "Aila" } }
                })
                .to_string(),
            ),
        )
        .unwrap();
        db.execute(
            "INSERT INTO cards VALUES (?1, ?2)",
            (
                "enc-empty",
                json!({
                    "$type": "TCardEncounterStep",
                    "ArtKey": "Invalid",
                    "Localization": { "Title": { "Key": "k-empty", "Text": "Empty" } }
                })
                .to_string(),
            ),
        )
        .unwrap();

        let game_cards = read_game_cards(&db).unwrap();
        assert_eq!(game_cards.cards[0].2.as_deref(), Some("art-aila"));
        assert_eq!(game_cards.cards[1].2, None);

        let files = write_card_text(&db, &game_cards, &zh_path, None, out.path(), true).unwrap();
        let en: Value =
            serde_json::from_slice(&std::fs::read(out.path().join(&files["en"])).unwrap()).unwrap();
        let zh: Value =
            serde_json::from_slice(&std::fs::read(out.path().join(&files["zh"])).unwrap()).unwrap();
        assert!(en.get("names").is_none());
        assert_eq!(zh["names"], json!({ "enc-aila": "爱伊拉" }));

        // Dropping enc-aila from GameData keeps its Chinese name via previous merge.
        db.execute("DELETE FROM cards WHERE id = 'enc-aila'", [])
            .unwrap();
        let prev_map: Map<String, Value> =
            files.iter().map(|(k, v)| (k.clone(), json!(v))).collect();
        let next_files = write_card_text(
            &db,
            &read_game_cards(&db).unwrap(),
            &zh_path,
            Some(&Previous {
                dir: out.path(),
                text: &prev_map,
            }),
            out.path(),
            true,
        )
        .unwrap();
        let zh_next: Value =
            serde_json::from_slice(&std::fs::read(out.path().join(&next_files["zh"])).unwrap())
                .unwrap();
        assert_eq!(zh_next["names"], json!({ "enc-aila": "爱伊拉" }));
    }

    #[test]
    fn normalizes_escaped_newlines_and_resolves_conditional_auras_and_flying_targets() {
        assert_eq!(normalize_newlines("A\\n\\nB\\n \\n C"), "A\n\nB\n\nC");
        let card = json!({
            "Type": "Item",
            "Size": "Medium",
            "Heroes": ["Karnok"],
            "Tags": [],
            "StartingTier": "Bronze",
            "Tiers": {
                "Bronze": {
                    "Attributes": { "RageApplyAmount": 20, "FlyingTargets": 2, "Custom_0": 8 },
                    "AbilityIds": ["0", "1", "2"],
                    "AuraIds": [],
                    "TooltipIds": [0, 1, 2]
                },
                "Silver": {
                    "Attributes": { "RageApplyAmount": 40, "FlyingTargets": 3, "Custom_0": 16 },
                    "AbilityIds": ["0", "1", "2"],
                    "AuraIds": ["7"],
                    "TooltipIds": [0, 1, 2]
                }
            },
            "Abilities": {
                "0": {
                    "Action": {
                        "$type": "TActionPlayerRageApply",
                        "AttributeType": "RageApplyAmount"
                    }
                },
                "1": {
                    "Action": {
                        "$type": "TActionCardFlyingStart"
                    }
                },
                "2": {
                    "Action": {
                        "$type": "TActionPlayerBurnApply",
                        "Value": {
                            "$type": "TReferenceValueCardAttribute",
                            "AttributeType": "Custom_0",
                            "Target": { "$type": "TTargetCardSelf", "Conditions": null },
                            "Modifier": {
                                "ModifyMode": "Multiply",
                                "Value": { "$type": "TFixedValue", "Value": 0.2 },
                                "ShouldRound": true
                            }
                        }
                    }
                }
            },
            "Auras": {
                "7": {
                    "Prerequisites": [{ "$type": "TPrerequisiteCardCount", "Amount": 1 }],
                    "Action": {
                        "$type": "TAuraActionCardModifyAttribute",
                        "AttributeType": "RageApplyAmount",
                        "Target": { "$type": "TTargetCardSelf", "Conditions": null }
                    }
                }
            },
            "Localization": {
                "Title": { "Key": "k-title", "Text": "Test Fury" },
                "Tooltips": [
                    { "Content": { "Key": "k-0", "Text": "Gain {ability.0} Rage" } },
                    { "Content": { "Key": "k-1", "Text": "{ability.1.targets} items start Flying" } },
                    { "Content": { "Key": "k-2", "Text": "Burn {ability.2 ?? ability.0}" } }
                ]
            }
        });
        let keywords = vec![
            (
                "Rage".to_owned(),
                json!({ "Keyword": "Fury", "Icon": "RageIcon" }),
            ),
            (
                "Burn".to_owned(),
                json!({ "Keyword": "Burn", "Icon": "BurnIcon" }),
            ),
        ];
        let mut zh = HashMap::new();
        zh.insert("k-title".to_owned(), "测试怒火".to_owned());
        zh.insert(
            "k-0".to_owned(),
            "获得{ability.0}怒火\\n\\n第二段".to_owned(),
        );
        zh.insert(
            "k-1".to_owned(),
            "使{ability.1.targets}件物品开始飞行".to_owned(),
        );
        zh.insert(
            "k-2".to_owned(),
            "造成{ability.2 ?? ability.0}灼烧".to_owned(),
        );
        let def = card_definition(&card, &Language::new("zh", &keywords, zh)).unwrap();
        assert_eq!(def["lines"][0]["resolved"], "full");
        assert_eq!(
            values(&def["lines"][0]),
            &json!({ "Bronze": 20, "Silver": 40 })
        );
        assert!(def["lines"][0]["segments"]
            .as_array()
            .unwrap()
            .iter()
            .any(|s| s.get("token").is_some() && s["keyword"] == "Rage"));
        assert!(def["lines"][0]["segments"]
            .as_array()
            .unwrap()
            .iter()
            .any(|s| s["text"] == "怒火\n\n第二段"));
        assert_eq!(
            values(&def["lines"][1]),
            &json!({ "Bronze": 2, "Silver": 3 })
        );
        assert_eq!(
            values(&def["lines"][2]),
            &json!({ "Bronze": 2, "Silver": 3 })
        );
    }

    #[test]
    fn resolves_static_multiplicative_self_aura_without_changing_raw_attributes() {
        let card = json!({
            "Type": "Item",
            "Tiers": {
                "Bronze": {
                    "Attributes": { "ShieldApplyAmount": 5 },
                    "AuraIds": ["1"],
                    "TooltipIds": [0]
                }
            },
            "Auras": {
                "1": {
                    "Prerequisites": null,
                    "Action": {
                        "$type": "TAuraActionCardModifyAttribute",
                        "AttributeType": "ShieldApplyAmount",
                        "Operation": "Multiply",
                        "Value": { "$type": "TFixedValue", "Value": 2.0 },
                        "Target": { "$type": "TTargetCardSelf", "Conditions": null }
                    }
                }
            },
            "Abilities": {
                "0": { "Action": {
                    "$type": "TActionCardShieldApply",
                    "AttributeType": "ShieldApplyAmount"
                }}
            },
            "Localization": {
                "Title": { "Text": "Static Shield" },
                "Tooltips": [{ "Content": { "Text": "Shield {ability.0}" } }]
            }
        });
        let definition = card_definition(&card, &Language::new("en", &[], HashMap::new())).unwrap();
        assert_eq!(definition["attributes"]["Bronze"]["ShieldApplyAmount"], 5);
        assert_eq!(values(&definition["lines"][0]), &json!({ "Bronze": 10 }));
    }

    #[test]
    fn resolves_static_self_aura_used_by_display_only_aura() {
        let card = json!({
            "Type": "Item",
            "Tiers": {
                "Bronze": {
                    "Attributes": { "ChargeAmount": 1000, "Custom_0": 0 },
                    "AuraIds": ["8"],
                    "TooltipIds": [0]
                }
            },
            "Auras": {
                "8": {
                    "Action": {
                        "$type": "TAuraActionCardModifyAttribute",
                        "AttributeType": "Custom_0",
                        "Operation": "Add",
                        "Value": { "$type": "TReferenceValueCardAttribute",
                            "AttributeType": "ChargeAmount",
                            "Target": { "$type": "TTargetCardSelf", "Conditions": null },
                            "Modifier": { "ModifyMode": "Multiply",
                                "Value": { "$type": "TFixedValue", "Value": 2.0 },
                                "ShouldRound": false }
                        },
                        "Target": { "$type": "TTargetCardSelf", "Conditions": null }
                    }
                },
                "9": {
                    "Action": {
                        "$type": "TAuraActionCardModifyAttribute",
                        "AttributeType": "ChargeAmount",
                        "Operation": "Add",
                        "Value": { "$type": "TReferenceValueCardAttribute",
                            "AttributeType": "Custom_0",
                            "Target": { "$type": "TTargetCardSelf", "Conditions": null },
                            "Modifier": { "ModifyMode": "Multiply",
                                "Value": { "$type": "TFixedValue", "Value": 1.0 },
                                "ShouldRound": true }
                        },
                        "Target": { "$type": "TTargetCardSelf", "Conditions": null }
                    }
                }
            },
            "Localization": {
                "Title": { "Text": "Static Charge" },
                "Tooltips": [{ "Content": { "Text": "Charge {aura.9} seconds" } }]
            }
        });
        let definition = card_definition(&card, &Language::new("en", &[], HashMap::new())).unwrap();
        assert_eq!(values(&definition["lines"][0]), &json!({ "Bronze": 2 }));
        assert_eq!(definition["lines"][0]["segments"][1]["unit"], "seconds");
    }

    #[test]
    fn keeps_nonzero_base_for_runtime_additive_self_aura() {
        let card = json!({
            "Type": "Item",
            "Tiers": {
                "Bronze": {
                    "Attributes": { "BurnApplyAmount": 4 },
                    "AuraIds": ["1"],
                    "TooltipIds": [0]
                }
            },
            "Auras": {
                "1": {
                    "Action": {
                        "$type": "TAuraActionCardModifyAttribute",
                        "AttributeType": "BurnApplyAmount",
                        "Operation": "Add",
                        "Value": { "$type": "TReferenceValuePlayerAttribute",
                            "AttributeType": "Shield",
                            "Target": { "$type": "TTargetPlayerRelative", "Conditions": null }
                        },
                        "Target": { "$type": "TTargetCardSelf", "Conditions": null }
                    }
                }
            },
            "Abilities": {
                "0": { "Action": {
                    "$type": "TActionCardBurnApply",
                    "AttributeType": "BurnApplyAmount"
                }}
            },
            "Localization": {
                "Title": { "Text": "Runtime Burn" },
                "Tooltips": [{ "Content": { "Text": "Burn {ability.0}" } }]
            }
        });
        let definition = card_definition(&card, &Language::new("en", &[], HashMap::new())).unwrap();
        assert_eq!(values(&definition["lines"][0]), &json!({ "Bronze": 4 }));
    }

    #[test]
    fn keeps_zero_base_for_runtime_additive_self_aura_unresolved() {
        let mut card = json!({
            "Type": "Item",
            "Tiers": {
                "Bronze": {
                    "Attributes": { "BurnApplyAmount": 0 },
                    "AuraIds": ["1"],
                    "TooltipIds": [0]
                }
            },
            "Auras": {
                "1": {
                    "Action": {
                        "$type": "TAuraActionCardModifyAttribute",
                        "AttributeType": "BurnApplyAmount",
                        "Operation": "Add",
                        "Value": { "$type": "TReferenceValuePlayerAttribute",
                            "AttributeType": "Shield",
                            "Target": { "$type": "TTargetPlayerRelative", "Conditions": null }
                        },
                        "Target": { "$type": "TTargetCardSelf", "Conditions": null }
                    }
                }
            },
            "Abilities": {
                "0": { "Action": {
                    "$type": "TActionCardBurnApply",
                    "AttributeType": "BurnApplyAmount"
                }}
            },
            "Localization": {
                "Title": { "Text": "Runtime Burn" },
                "Tooltips": [{ "Content": { "Text": "Burn {ability.0}" } }]
            }
        });
        let definition = card_definition(&card, &Language::new("en", &[], HashMap::new())).unwrap();
        assert_eq!(definition["lines"][0]["resolved"], "none");
        assert_eq!(
            definition["lines"][0]["segments"],
            json!([{ "text": "Burn " }, { "token": "{ability.0}" }])
        );
        card["Tiers"]["Bronze"]["Attributes"]["BurnApplyAmount"] = json!(2);
        let definition = card_definition(&card, &Language::new("en", &[], HashMap::new())).unwrap();
        assert_eq!(values(&definition["lines"][0]), &json!({ "Bronze": 2 }));
    }

    #[test]
    fn resolve_step_description_avoids_double_seconds_and_strips_unresolved_brackets() {
        let step = json!({
            "Attributes": { "HasteAmount": 1000 },
            "Abilities": {
                "0": {
                    "Action": {
                        "$type": "TActionCardHaste",
                        "AttributeType": "HasteAmount"
                    }
                },
                "1": {
                    "Action": {
                        "$type": "TActionPlayerModifyAttribute",
                        "AttributeType": "HealthMax",
                        "Value": { "$type": "TReferenceValuePlayerAttribute", "AttributeType": "HealthMax" }
                    }
                }
            },
            "Localization": {
                "Description": {
                    "Key": "k-desc",
                    "Text": "Haste {ability.0} second, gain 5% Max Health [{ability.1}]"
                }
            }
        });
        let mut zh = HashMap::new();
        zh.insert(
            "k-desc".to_owned(),
            "加速{ability.0}秒，获得5%最大生命值[{ability.1}]\\n下一行".to_owned(),
        );
        let zh_out = resolve_step_description(&step, "zh", &zh, &[]).unwrap();
        assert_eq!(zh_out, "加速1秒，获得5%最大生命值\n下一行");
        let en_out = resolve_step_description(&step, "en", &zh, &[]).unwrap();
        assert_eq!(en_out, "Haste 1 second, gain 5% Max Health");
    }

    fn quest_fixture(entries: Value) -> Value {
        json!({
            "Type": "Item",
            "Size": "Medium",
            "Heroes": ["Common"],
            "Tags": [],
            "StartingTier": "Bronze",
            "Tiers": {
                "Bronze": { "Attributes": {}, "AbilityIds": [], "AuraIds": [], "TooltipIds": [] },
                "Silver": { "Attributes": {}, "AbilityIds": [], "AuraIds": [], "TooltipIds": [] }
            },
            "Abilities": {},
            "Auras": {},
            "Quests": [{ "Prerequisites": [], "Entries": entries }],
            "Localization": {
                "Title": { "Text": "Quest Fixture" },
                "Tooltips": []
            }
        })
    }

    #[test]
    fn exports_single_entry_quest_condition_and_reward() {
        let card = quest_fixture(json!([{
            "Localization": { "Tooltips": [{ "Content": { "Text": "Buy 3 Tools" } }] },
            "Reward": {
                "Tiers": {
                    "Bronze": { "Attributes": { "DamageAmount": 7 } },
                    "Silver": { "Attributes": { "DamageAmount": 11 } }
                },
                "Abilities": {
                    "q1": { "Action": { "$type": "TActionPlayerDamage", "AttributeType": "DamageAmount" } }
                },
                "Localization": { "Tooltips": [{ "Content": { "Text": "Deal {ability.q1} Damage" } }] }
            }
        }]));
        let keywords = vec![("Damage".to_owned(), json!({}))];
        let definition =
            card_definition(&card, &Language::new("en", &keywords, HashMap::new())).unwrap();
        let quest = &definition["quests"][0]["entries"][0];
        assert_eq!(
            quest["condition"][0]["segments"],
            json!([{ "text": "Buy 3 Tools" }])
        );
        assert_eq!(
            values(&quest["reward"][0]),
            &json!({ "Bronze": 7, "Silver": 11 })
        );
    }

    #[test]
    fn inherits_sparse_reward_tier_attributes() {
        let card = quest_fixture(json!([{
            "Localization": { "Tooltips": [] },
            "Reward": {
                "Tiers": {
                    "Bronze": { "Attributes": { "DamageAmount": 7, "ChargeAmount": 2000 } },
                    "Silver": { "Attributes": { "DamageAmount": 11 } }
                },
                "Abilities": {
                    "damage": { "Action": { "$type": "TActionPlayerDamage", "AttributeType": "DamageAmount" } },
                    "charge": { "Action": { "$type": "TActionCardCharge", "AttributeType": "ChargeAmount" } }
                },
                "Localization": {
                    "Tooltips": [{
                        "Content": { "Text": "Deal {ability.damage} damage and charge {ability.charge}" }
                    }]
                }
            }
        }]));
        let definition = card_definition(&card, &Language::new("en", &[], HashMap::new())).unwrap();
        let reward = &definition["quests"][0]["entries"][0]["reward"][0];
        let tokens: Vec<&Value> = reward["segments"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|segment| segment.get("tiers").is_some())
            .collect();
        assert_eq!(tokens[0]["tiers"], json!({ "Bronze": 7, "Silver": 11 }));
        assert_eq!(tokens[1]["tiers"], json!({ "Bronze": 2, "Silver": 2 }));
    }

    #[test]
    fn preserves_multi_entry_branch_quests_and_resolves_reward_auras() {
        let card = quest_fixture(json!([
            {
                "Localization": { "Tooltips": [{ "Content": { "Text": "Slow 10 times" } }] },
                "Reward": {
                    "Attributes": { "TempoCost": 4 },
                    "Auras": {
                        "q1": {
                            "Action": {
                                "$type": "TAuraActionCardModifyAttribute",
                                "AttributeType": "TempoCost",
                                "Value": { "$type": "TFixedValue", "Value": 4 }
                            }
                        }
                    },
                    "Localization": { "Tooltips": [{ "Content": { "Text": "When you Slow, gain {aura.q9}" } }] }
                }
            },
            {
                "Localization": { "Tooltips": [{ "Content": { "Text": "Haste 10 times" } }] },
                "Reward": {
                    "Attributes": { "DamageAmount": 3 },
                    "Abilities": {
                        "q2": { "Action": { "$type": "TActionPlayerDamage", "AttributeType": "DamageAmount" } }
                    },
                    "Localization": { "Tooltips": [{ "Content": { "Text": "When you Haste, gain {ability.q2}" } }] }
                }
            }
        ]));
        let keywords = vec![
            ("Damage".to_owned(), json!({})),
            ("Tempo".to_owned(), json!({})),
        ];
        let definition =
            card_definition(&card, &Language::new("en", &keywords, HashMap::new())).unwrap();
        let entries = definition["quests"][0]["entries"].as_array().unwrap();
        assert_eq!(entries.len(), 2);
        assert_eq!(
            values(&entries[0]["reward"][0]),
            &json!({ "Bronze": 4, "Silver": 4 })
        );
        assert_eq!(
            values(&entries[1]["reward"][0]),
            &json!({ "Bronze": 3, "Silver": 3 })
        );
    }

    #[test]
    fn annotates_tempo_cost_tokens_and_tempo_modifiers() {
        let card = json!({
            "Type": "Item",
            "Tiers": {
                "Bronze": {
                    "Attributes": { "TempoCost": 4 },
                    "AbilityIds": [], "AuraIds": ["0"], "TooltipIds": [0]
                }
            },
            "Abilities": {},
            "Auras": {
                "0": {
                    "Action": {
                        "$type": "TAuraActionCardModifyAttribute",
                        "AttributeType": "TempoCost",
                        "Value": {
                            "$type": "TReferenceValueCardAttribute",
                            "AttributeType": "TempoCost",
                            "Target": { "$type": "TTargetCardSelf", "Conditions": null },
                            "Modifier": {
                                "ModifyMode": "Multiply",
                                "Value": { "$type": "TFixedValue", "Value": 2 },
                                "ShouldRound": true
                            }
                        }
                    }
                }
            },
            "Localization": {
                "Title": { "Text": "Tempo Fixture" },
                "Tooltips": [{ "Content": { "Text": "Pay {TempoCost} Tempo and gain {aura.0.mod} Tempo" } }]
            }
        });
        let keywords = vec![("Tempo".to_owned(), json!({}))];
        let line = &card_definition(&card, &Language::new("en", &keywords, HashMap::new()))
            .unwrap()["lines"][0];
        let tokens: Vec<&Value> = line["segments"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|segment| segment.get("token").is_some())
            .collect();
        assert_eq!(tokens.len(), 2);
        assert_eq!(tokens[0]["tiers"]["Bronze"], 4);
        assert_eq!(tokens[1]["tiers"]["Bronze"], 2);
        assert!(tokens.iter().all(|segment| segment["keyword"] == "Tempo"));
    }
}
