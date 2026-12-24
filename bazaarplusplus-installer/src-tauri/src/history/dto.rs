use serde::Serialize;

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct HistoryRunList {
    /// Totals over every Run the filter selects, not only this page.
    pub summary: HistorySummary,
    pub runs: Vec<HistoryRunRow>,
    /// Canonical ids of every hero with a Run, whatever the filter.
    pub heroes: Vec<String>,
    pub hero_ratings: Vec<HistoryHeroRating>,
    /// The items on the Final Boards of the Runs the other filters select,
    /// held by the most Runs first; a selected key card is always listed.
    pub key_cards: Vec<HistoryKeyCard>,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct HistoryHeroRating {
    pub hero: String,
    pub rating: i64,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct HistoryKeyCard {
    /// Distinct Runs holding this card after applying the other filters.
    pub run_count: u32,
    pub template_id: String,
    /// The English title, or the item's internal name when the game's data
    /// cache does not have it.
    pub name: String,
    /// The Simplified Chinese title from the game's data cache.
    pub name_zh: Option<String>,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct HistorySummary {
    pub runs: i64,
    pub videos: i64,
    pub win_rate: Option<f64>,
    /// Account-wide, independent of the selected hero and period.
    pub peak_rating: Option<i64>,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct HistoryRunRow {
    pub run_id: String,
    pub hero: String,
    pub game_mode: String,
    pub started_at_utc: String,
    pub ended_at_utc: Option<String>,
    pub result: String,
    pub victories: Option<i64>,
    pub losses: Option<i64>,
    pub prestige: Option<i64>,
    pub final_day: Option<i64>,
    pub final_player_rank: Option<String>,
    pub final_player_rating: Option<i64>,
    pub final_player_peak_rating: Option<i64>,
    pub is_new_peak: bool,
    /// The Run's rating change; `None` when the starting rating was not captured.
    pub final_player_rating_delta: Option<i64>,
    pub screenshot_id: Option<String>,
    /// The absolute URL of the run's History Thumbnail.
    pub thumbnail_url: Option<String>,
    pub final_board: Option<Vec<HistoryBattleCard>>,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct HistoryRunDetail {
    pub run: HistoryRunDetailRow,
    pub battles: Vec<HistoryBattleRow>,
    pub decision_path: DecisionPathSection,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
#[serde(tag = "state", rename_all = "snake_case")]
pub enum DecisionPathSection {
    Absent,
    Available {
        frames: Vec<LocalStreamFrame>,
        events: Vec<CombatEvent>,
    },
    Unreadable,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct CombatEvent {
    pub seq: i64,
    pub timestamp_ms: i64,
    pub kind: String,
    pub body: String,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct LocalStreamFrame {
    pub seq: i64,
    pub timestamp_ms: i64,
    pub kind: String,
    pub message_base64: Option<String>,
    pub command: Option<String>,
    pub command_args_json: Option<String>,
    pub responds_to_seq: Option<i64>,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct HistoryRunDetailRow {
    pub run_id: String,
    pub hero: String,
    pub game_mode: String,
    pub started_at_utc: String,
    pub ended_at_utc: Option<String>,
    pub status: String,
    pub result: String,
    pub victories: Option<i64>,
    pub losses: Option<i64>,
    pub prestige: Option<i64>,
    pub final_day: Option<i64>,
    pub final_player_rank: Option<String>,
    pub final_player_rating: Option<i64>,
    pub final_player_peak_rating: Option<i64>,
    pub is_new_peak: bool,
    /// The Run's rating change; `None` when the starting rating was not captured.
    pub final_player_rating_delta: Option<i64>,
    pub screenshot_id: Option<String>,
    pub player_name: Option<String>,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct HistoryBattleRow {
    pub recorded_at_ms: i64,
    pub encounter_id: Option<String>,
    pub combat_kind: String,
    pub battle_id: String,
    pub day: Option<i64>,
    pub hour: Option<i64>,
    pub result: String,
    pub opponent_hero: Option<String>,
    pub opponent_name: Option<String>,
    pub opponent_rank: Option<String>,
    pub opponent_rating: Option<i64>,
    pub player_board: Option<Vec<HistoryBattleCard>>,
    pub player_skills: Option<Vec<HistoryBattleCard>>,
    pub opponent_board: Option<Vec<HistoryBattleCard>>,
    pub opponent_skills: Option<Vec<HistoryBattleCard>>,
    pub video: Option<HistoryBattleVideo>,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct HistoryBattleVideo {
    pub video_id: String,
    pub status: String,
    pub file_size_bytes: Option<i64>,
    pub duration_ms: Option<i64>,
}

#[derive(Clone, Debug, PartialEq, Serialize, specta::Type)]
pub struct HistoryBattleCard {
    #[serde(default, skip_serializing_if = "std::collections::BTreeMap::is_empty")]
    pub attributes: std::collections::BTreeMap<String, i64>,
    pub instance_id: String,
    pub template_id: String,
    pub name: String,
    pub name_zh: Option<String>,
    pub size: u8,
    pub slot: Option<u8>,
    pub tier: Option<String>,
    pub enchant: Option<String>,
}
