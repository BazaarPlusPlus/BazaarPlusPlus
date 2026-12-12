import { buildDecisionReplay, type CardSet, type RunBattle } from '@bpp/runs';
import { combatFacts } from '@bpp/runs/decisions';
import type { Locale } from '../../i18n/messages';
import type { HistoryBattleCard, HistoryRunDetail } from '../../types/backend';
import { formatHero } from './format';

/** IPC supplies item-only boards, localized snapshot names and base64 messages. */
export function localRun(detail: HistoryRunDetail, locale: Locale) {
  const section = detail.decision_path;
  if (section.state !== 'available') return null;
  const cardNames = new Map<string, string>();
  function cardSet(cards: HistoryBattleCard[] | null, type: 0 | 2): CardSet {
    if (!cards) return { status: 'missing', cards: [] };
    return {
      status: cards.length ? 'captured' : 'empty',
      cards: cards.map((card) => {
        const templateId = card.template_id.toLowerCase();
        const name = (locale === 'zh' && card.name_zh) || card.name;
        cardNames.set(templateId, name);
        return {
          instanceId: card.instance_id,
          templateId,
          type,
          size: card.size === 3 || card.size === 2 ? card.size : 1,
          slot: card.slot,
          tier: card.tier,
          enchant: card.enchant,
          name
        };
      })
    };
  }

  const captured = detail.battles.map((b): RunBattle => ({
    id: b.battle_id,
    source: 'battle',
    recordedAtMs: b.recorded_at_ms,
    day: b.day,
    hour: b.hour,
    encounterId: b.encounter_id,
    pvp: b.combat_kind.trim().toLowerCase().startsWith('pvp'),
    outcome: b.result === 'win' || b.result === 'loss' ? b.result : null,
    playerName: detail.run.player_name,
    playerLevel: null,
    opponentHero: b.opponent_hero,
    opponentName: b.opponent_name,
    opponentRank: b.opponent_rank,
    opponentRating: b.opponent_rating,
    opponentLevel: null,
    hand: cardSet(b.player_board, 0),
    skills: cardSet(b.player_skills, 2),
    opponentHand: cardSet(b.opponent_board, 0),
    opponentSkills: cardSet(b.opponent_skills, 2)
  }));
  const { markers, eventBattles } = combatFacts(captured, section.events);
  return {
    eventBattles,
    async buildReplay() {
      const stream = section.frames.map((f) => ({
        seq: f.seq,
        timestampMs: f.timestamp_ms,
        command: f.command,
        commandArgsJson: f.command_args_json,
        respondsToSeq: f.responds_to_seq,
        message:
          f.message_base64 === null
            ? null
            : Uint8Array.from(atob(f.message_base64), (c) => c.charCodeAt(0))
      }));
      return buildDecisionReplay(
        {
          hero: detail.run.hero,
          cardNames,
          battles: [...captured, ...eventBattles],
          markers,
          platform: null,
          streamOmitted: false,
          stream
        },
        (key) => formatHero(key, locale)
      );
    }
  };
}
