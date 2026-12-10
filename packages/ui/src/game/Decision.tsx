import type { ComponentPropsWithoutRef, ReactNode } from 'react';
import { Badge } from '../Badge';
import { CardChip, CardTile, SkillTile, type GameCard } from './Card';
import { useOptionalCardCatalog } from './catalog';
import { EncounterTile } from './EncounterTile';
import {
  BattleOutcomeIcon,
  CheckCircleIcon,
  ChevronDownIcon,
  TierUpgradeIcon,
  VerbIcon
} from './game-icons';
import type { ReplayVerb, ReplayVisitKind } from './replay-types';
import { RunStat } from './RunStat';
import { gameTerms } from './terms';

type ActionKind = ReplayVerb | ReplayVisitKind;

export type ReplayStepView = {
  verb: string;
  kind?: ActionKind;
  icon?: ReactNode;
  card: { card: GameCard; title: string } | null;
  result: ReactNode;
  tierUpgrade?: boolean;
  note?: string | null;
  status: string | null;
  amount: string | null;
  amountValue?: string | number;
  alternatives?: {
    label: string;
    caption?: string;
    options: readonly DecisionOption[];
    formatPrice: (price: number) => string;
  };
  /** Host marks for the step, shown after its card. */
  annotations?: ReactNode;
};

/** A host mark on one option: `primary` in accent, `secondary` neutral. */
export type DecisionOptionHighlight = 'primary' | 'secondary';

export type DecisionOption = {
  id: string;
  card: GameCard;
  price: number | null;
  chosen?: boolean;
  /** A short host label beside the option, such as a recommendation. */
  badge?: ReactNode;
  /** One line under an encounter's name. */
  meta?: string | null;
  highlight?: DecisionOptionHighlight;
};

export type ReplayRemainingItem = {
  id: string;
  card: GameCard;
  price: string | null;
  priceValue?: number;
};

type Delta = { positive: boolean; text: string; value?: string };

export type ReplayVisitView = {
  key: string | number;
  kind?: ReplayVisitKind;
  /** The day heading, shown where it changes; null when the day is unknown. */
  day: string | null;
  title: string;
  hour: string | null;
  encounter?: GameCard;
  /** Fallback portrait image (e.g. PvP opponent hero portrait) when `encounter` has no art. */
  portraitArt?: string | null;
  opponent?: { name: string | null; hero: string | null };
  /** Icon shown when neither encounter nor portrait art is available. */
  kindIcon?: ReactNode;
  outcome?: ReactNode;
  gold: Delta | null;
  health: Delta | null;
  gap: string | null;
  remainingLabel?: string | null;
  remaining?: readonly ReplayRemainingItem[];
  steps: readonly ReplayStepView[];
};

export function BattleOutcomeBadge({
  outcome,
  label
}: {
  outcome: 'win' | 'loss';
  label: string;
}) {
  return (
    <Badge tone={outcome === 'win' ? 'ok' : 'bad'} dot={false}>
      <span className="bpp-outcome-badge">
        <BattleOutcomeIcon outcome={outcome} size={12} />
        <span>{label}</span>
      </span>
    </Badge>
  );
}

export function DecisionAction({
  kind,
  label,
  icon = kind && <VerbIcon verb={kind} size={14} />
}: {
  kind?: ActionKind;
  label: string;
  icon?: ReactNode;
}) {
  return (
    <span className="bpp-decision-action" data-kind={kind}>
      {icon && <span aria-hidden="true">{icon}</span>}
      <span>{label}</span>
    </span>
  );
}

export function DecisionRow({
  step,
  control
}: {
  step: ReplayStepView;
  control?: Omit<
    ComponentPropsWithoutRef<'button'>,
    'children' | 'type' | 'className'
  >;
}) {
  const action = (
    <DecisionAction kind={step.kind} label={step.verb} icon={step.icon} />
  );
  const card = step.card?.card;
  return (
    <li className="bpp-decision-row">
      {control ? (
        <button type="button" className="bpp-moment-button" {...control}>
          {action}
        </button>
      ) : (
        action
      )}
      <div className="bpp-decision-card">
        <div className="bpp-decision-card-main">
          {card &&
            (card.encounterKind === 'pvp' ? (
              <span>{card.name}</span>
            ) : card.encounterKind ? (
              <EncounterTile compact encounter={card} />
            ) : card.isSkill ? (
              <SkillTile card={card} showName />
            ) : (
              <CardTile card={card} nameLayout="beside" compact />
            ))}
          {step.result &&
            (step.tierUpgrade ? (
              <span className="bpp-decision-upgrade">
                <TierUpgradeIcon />
                {step.result}
              </span>
            ) : (
              <span>→ {step.result}</span>
            ))}
          {step.status && <Badge tone="warn">{step.status}</Badge>}
          {step.annotations && (
            <span className="bpp-decision-annotations">{step.annotations}</span>
          )}
        </div>
        {step.note && <span className="bpp-decision-note">→ {step.note}</span>}
      </div>
      {step.amount && (
        <RunStat
          kind="gold"
          value={step.amount}
          displayValue={step.amountValue}
        />
      )}
    </li>
  );
}

export function DecisionOptions({
  options,
  label,
  chosenLabel,
  formatPrice
}: {
  options: readonly DecisionOption[];
  label: string;
  chosenLabel?: string;
  formatPrice: (price: number) => string;
}) {
  return (
    <ul
      // oxlint-disable-next-line jsx-a11y/no-redundant-roles -- Safari drops the list role with list-style: none.
      role="list"
      className="bpp-moment-offers"
      aria-label={label}
    >
      {options.map(({ id, card, price, chosen, badge, meta, highlight }) => (
        <li key={id} data-chosen={chosen} data-highlight={highlight}>
          {card.encounterKind === 'pvp' ? (
            <DecisionAction kind="pvp" label={card.name} />
          ) : card.encounterKind ? (
            <EncounterTile compact encounter={card} meta={meta ?? null} />
          ) : card.isSkill ? (
            <SkillTile card={card} showName />
          ) : (
            <CardTile card={card} nameLayout="beside" compact />
          )}
          {(price !== null || chosenLabel || badge) && (
            <span className="bpp-moment-offer-meta">
              {badge && <span className="bpp-moment-offer-badge">{badge}</span>}
              {price !== null && (
                <RunStat
                  kind="gold"
                  value={formatPrice(price)}
                  displayValue={price}
                />
              )}
              {chosenLabel && (
                <span
                  className="bpp-moment-offer-chosen"
                  role={chosen ? 'img' : undefined}
                  aria-label={chosen ? chosenLabel : undefined}
                  aria-hidden={chosen ? undefined : true}
                  title={chosen ? chosenLabel : undefined}
                >
                  {chosen && <CheckCircleIcon size={18} />}
                </span>
              )}
            </span>
          )}
        </li>
      ))}
    </ul>
  );
}

export function DecisionHour({
  day,
  hour,
  visits,
  renderStep,
  renderBattle
}: {
  day?: string | null;
  hour: string | null;
  visits: readonly ReplayVisitView[];
  renderStep?: (
    step: ReplayStepView,
    visitIndex: number,
    stepIndex: number
  ) => ReactNode;
  renderBattle?: (
    step: ReplayStepView,
    visitIndex: number,
    stepIndex: number,
    summary: ReactNode
  ) => ReactNode;
}) {
  const catalog = useOptionalCardCatalog();
  const Heading = hour ? 'h5' : 'h4';
  const hasPvp = visits.some((visit) => visit.kind === 'pvp');
  return (
    <li className="bpp-replay-hour" data-pvp={hasPvp || undefined}>
      {day && <h3 className="bpp-replay-day">{day}</h3>}
      {hour && (
        <h4 className="bpp-hour-title">
          <span>{hour}</span>
          {hasPvp && (
            <DecisionAction
              kind="pvp"
              label={catalog?.terms.pvp ?? gameTerms.en.pvp}
            />
          )}
        </h4>
      )}
      <ol className="bpp-hour-visits">
        {visits.map((visit, visitIndex) => {
          const encounter = visit.encounter;
          const pvp = visit.kind === 'pvp';
          const first = visit.steps[0];
          const battle =
            pvp &&
            (!renderStep || renderBattle) &&
            first?.kind === 'pvp' &&
            !first.status &&
            !first.card &&
            !first.result &&
            !first.note &&
            !first.amount
              ? first
              : null;
          const compactHeading =
            !encounter &&
            !visit.portraitArt &&
            (visit.kind === 'activity' ||
              visit.kind === 'levelUp' ||
              visit.kind === 'loot');
          const identity = pvp ? (
            <PvpOpponent visit={visit} showType={!hour} />
          ) : compactHeading ? (
            <DecisionAction kind={visit.kind} label={visit.title} />
          ) : (
            <EncounterTile
              compact
              encounter={{
                ...encounter,
                name: visit.title,
                art: encounter?.art ?? visit.portraitArt ?? null,
                tier: encounter?.tier ?? null,
                tierLabel: encounter?.tierLabel ?? '',
                preview: undefined,
                onOpen: visit.portraitArt ? undefined : encounter?.onOpen
              }}
              fallback={visit.kindIcon}
            />
          );
          const totals = (
            <span className="bpp-visit-totals">
              {visit.outcome}
              {visit.gold && (
                <RunStat
                  kind="gold"
                  value={visit.gold.text}
                  displayValue={visit.gold.value}
                  tone={visit.gold.positive ? 'gain' : 'loss'}
                />
              )}
              {visit.health && (
                <RunStat
                  kind="health"
                  value={visit.health.text}
                  displayValue={visit.health.value}
                  tone={visit.health.positive ? 'gain' : 'loss'}
                />
              )}
            </span>
          );
          return (
            <li key={visit.key} className="bpp-visit" data-kind={visit.kind}>
              {battle && renderBattle ? (
                renderBattle(
                  battle,
                  visitIndex,
                  0,
                  <>
                    <span className="bpp-visit-identity">{identity}</span>
                    {totals}
                  </>
                )
              ) : (
                <header
                  className="bpp-visit-head"
                  data-compact={compactHeading || undefined}
                >
                  <Heading className="bpp-visit-identity">{identity}</Heading>
                  {totals}
                </header>
              )}
              {visit.gap && <p className="bpp-replay-gap">{visit.gap}</p>}
              {visit.steps.length > (battle ? 1 : 0) && (
                <ol className="bpp-visit-steps">
                  {visit.steps.map((step, stepIndex) =>
                    battle && stepIndex === 0 ? null : renderStep ? (
                      renderStep(step, visitIndex, stepIndex)
                    ) : (
                      // The step position is stable within a recorded visit.
                      // eslint-disable-next-line react/no-array-index-key
                      <DecisionRow key={stepIndex} step={step} />
                    )
                  )}
                </ol>
              )}
              {visit.remaining &&
                visit.remaining.length > 0 &&
                visit.remainingLabel && (
                  <details className="bpp-visit-remaining">
                    <summary className="bpp-visit-remaining-summary">
                      <ChevronDownIcon size={13} />
                      <span>{visit.remainingLabel}</span>
                    </summary>
                    <div className="bpp-visit-remaining-list">
                      {visit.remaining.map((item) => (
                        <div key={item.id} className="bpp-visit-remaining-item">
                          {item.card.encounterKind === 'pvp' ? (
                            <DecisionAction kind="pvp" label={item.card.name} />
                          ) : (
                            <CardChip
                              card={item.card}
                              title={item.card.name}
                              placeholder
                            />
                          )}
                          {item.price && (
                            <RunStat
                              kind="gold"
                              value={item.price}
                              displayValue={item.priceValue}
                            />
                          )}
                        </div>
                      ))}
                    </div>
                  </details>
                )}
            </li>
          );
        })}
      </ol>
    </li>
  );
}

function PvpOpponent({
  visit,
  showType
}: {
  visit: ReplayVisitView;
  showType: boolean;
}) {
  const { name, hero } = visit.opponent ?? {};
  const opponent = name || hero;
  const detail = [
    name && hero && hero !== name ? hero : null,
    showType && opponent ? visit.title : null
  ]
    .filter(Boolean)
    .join(' · ');
  return (
    <span className="bpp-combat-identity">
      {visit.portraitArt ? (
        <img
          className="bpp-hero-portrait"
          src={visit.portraitArt}
          alt=""
          loading="lazy"
          decoding="async"
        />
      ) : (
        <VerbIcon verb="pvp" size={24} />
      )}
      <span className="bpp-combat-meta">
        <strong>{opponent || visit.title}</strong>
        {detail && <span className="bpp-combat-sub">{detail}</span>}
      </span>
    </span>
  );
}
