import { renderToString } from 'react-dom/server';
import { afterEach, describe, expect, it, vi } from 'vite-plus/test';
import {
  Badge,
  Button,
  Dialog,
  DialogBody,
  DialogCard,
  DialogFooter,
  DialogHeader,
  Field,
  FilterPill,
  Input,
  PageHeader,
  SegmentedControl,
  Select,
  StatusBanner,
  StatusPanel
} from '../src/index';
import {
  Board,
  CardCatalog,
  CardChip,
  CardDetail,
  CardText,
  CardTile,
  DayCard,
  DayChanges,
  DecisionAction,
  DecisionHour,
  DecisionReplay,
  EncounterArt,
  EncounterDetail,
  EncounterTile,
  FrameInspector,
  HeroBadge,
  MomentPanel,
  MonsterDetail,
  RankBadge,
  RunOutcomeBadge,
  RunReplay,
  RunStat,
  SkillStrip,
  SkillTile,
  StreamFrames,
  createCardCatalogClient,
  gameTerms,
  type GameCard
} from '../src/game/index';

const sampleCard: GameCard = {
  name: 'Cutlass',
  art: '/art/cutlass.webp',
  tier: 'Gold',
  tierLabel: 'Gold',
  enchant: 'Fiery',
  enchantLabel: 'Fiery',
  size: 2,
  stats: {
    gems: [{ kind: 'damage', value: 25 }],
    multicast: 2,
    ammo: { current: 2, max: 3 }
  }
};

afterEach(() => {
  vi.restoreAllMocks();
});

describe('SSR smoke', () => {
  it('renders all public primitive and game components with zero React warnings', () => {
    const errors = vi.spyOn(console, 'error').mockImplementation(() => {});
    const warns = vi.spyOn(console, 'warn').mockImplementation(() => {});
    const client = createCardCatalogClient();
    const terms = gameTerms.en;

    const html = renderToString(
      <div>
        <PageHeader
          title="SSR Page"
          headingLevel={1}
          meta={<Badge tone="accent">OK</Badge>}
          action={<Button variant="primary">Run</Button>}
        />
        <Field label="Query" row>
          {(id) => <Input id={id} defaultValue="abc" />}
        </Field>
        <Select aria-label="Tier" defaultValue="Gold">
          <option value="Gold">Gold</option>
        </Select>
        <FilterPill pressed>Vanessa</FilterPill>
        <SegmentedControl
          label="Mode"
          name="mode"
          value="a"
          options={[
            { value: 'a', label: 'A' },
            { value: 'b', label: 'B' }
          ]}
          onChange={() => {}}
        />
        <StatusBanner tone="info" message="Ready" />
        <StatusPanel kind="empty" title="Empty" />
        <Dialog onClose={() => {}} ariaLabel="SSR Dialog">
          <DialogCard>
            <DialogHeader
              titleId="ssr-dlg"
              title="Title"
              onClose={() => {}}
              closeLabel="Close"
            />
            <DialogBody>Body</DialogBody>
            <DialogFooter>
              <Button>Done</Button>
            </DialogFooter>
          </DialogCard>
        </Dialog>

        <CardCatalog source={null} locale="en" client={client}>
          <CardTile card={sampleCard} />
          <CardTile card={sampleCard} nameLayout="below" />
          <SkillTile card={sampleCard} showName />
          <CardChip card={sampleCard} title="Cutlass" />
          <Board
            cards={[{ ...sampleCard, id: '1', slot: 0, size: 2 }]}
            emptyLabel="Empty"
            missingLabel="Missing"
          />
          <SkillStrip
            cards={[{ ...sampleCard, id: 's1' }]}
            label="Skills"
            emptyLabel="Empty"
            missingLabel="Missing"
          />
          <CardText
            line={{
              id: 0,
              tiers: ['Gold'],
              available: true,
              resolved: 'full',
              segments: [{ text: 'Deal 10 Damage' }]
            }}
            tier="Gold"
            unavailable="N/A"
          />
          <CardDetail
            card={sampleCard}
            labels={terms.card}
            tagLabels={{}}
            tierLabels={terms.tiers}
            enchantLabels={terms.enchantments}
            showAllEnchantments={false}
          />
          <EncounterArt encounter={sampleCard} />
          <EncounterTile encounter={sampleCard} />
          <MonsterDetail encounter={sampleCard} />
          <EncounterDetail encounter={sampleCard} />
          <HeroBadge name="Vanessa" heroKey="Vanessa" />
          <RankBadge rank="Gold 3" rating={1500} />
          <RunOutcomeBadge tier="gold" label="10 Wins" />
          <RunStat kind="gold" value={42} label="Gold" />
          <DayCard
            title="Day 1"
            battles={
              <DayChanges
                changes={{
                  added: [{ id: '1', card: sampleCard, title: 'Cutlass' }]
                }}
                labels={{
                  added: 'New',
                  upgraded: 'Upgraded',
                  skills: 'Skills',
                  removed: 'Sold'
                }}
              />
            }
          />
          <DecisionAction kind="bought" label="Bought" />
          <ol>
            <DecisionHour
              day="Day 1"
              hour="Hour 1"
              visits={[
                {
                  key: 'v1',
                  kind: 'shop',
                  day: 'Day 1',
                  hour: 'Hour 1',
                  title: 'Shop',
                  gold: null,
                  health: null,
                  gap: null,
                  steps: [
                    {
                      verb: 'Bought',
                      card: null,
                      result: null,
                      status: null,
                      amount: null
                    }
                  ]
                }
              ]}
              renderStep={(s, _vi, si) => <li key={si}>{s.verb}</li>}
              renderBattle={(s, _vi, si) => <li key={si}>{s.verb}</li>}
            />
          </ol>
          <RunReplay
            visits={[
              {
                key: 'v1',
                kind: 'shop',
                day: 'Day 1',
                hour: 'Hour 1',
                title: 'Shop',
                gold: null,
                health: null,
                gap: null,
                steps: [
                  {
                    verb: 'Bought',
                    card: null,
                    result: null,
                    status: null,
                    amount: null
                  }
                ]
              }
            ]}
            render={() => <div>Moment</div>}
            previous="Prev"
            next="Next"
          />
          <MomentPanel
            view={null}
            labels={{
              board: 'Board',
              skills: 'Skills',
              unknown: 'Unknown',
              empty: 'Empty',
              level: 'Level',
              stash: 'Stash',
              pickedFrom: 'Picked',
              chosen: 'Chosen',
              goldTotal: 'Gold',
              healthTotal: 'HP',
              resultOffer: 'Offer'
            }}
            title="Shop"
            formatPrice={(n) => `${n}g`}
            reroll={false}
          />
          <DecisionReplay replay={[]} battles={new Map()} />
          <FrameInspector
            frames={[]}
            read={() => ''}
            exportFrames={async () => []}
            labels={terms.replay}
          />
          <StreamFrames
            stream={{
              frames: [],
              readableFrame: () => '',
              exportFrames: async () => []
            }}
          />
        </CardCatalog>
      </div>
    );

    expect(html).toContain('SSR Page');
    expect(html).toContain('bpp-filter-pill');
    expect(html).toContain('bpp-card-stats');
    expect(errors).not.toHaveBeenCalled();
    expect(warns).not.toHaveBeenCalled();
  });
});
