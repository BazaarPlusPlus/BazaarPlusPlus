import { useCardCatalog } from '@bazaarplusplus/ui/game';
import { Input } from '@bazaarplusplus/ui';
import { Check, ChevronDown } from 'lucide-react';
import {
  useId,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type KeyboardEvent
} from 'react';
import { useI18n } from '../../i18n/LocaleProvider';
import type { Locale } from '../../i18n/messages';
import type { HistoryKeyCard } from '../../types/backend';

function cardName(card: HistoryKeyCard, locale: Locale) {
  return (locale === 'zh' && card.name_zh) || card.name;
}

function sortCards(cards: HistoryKeyCard[], locale: Locale) {
  const collator = new Intl.Collator(
    locale === 'zh' ? 'zh-Hans-CN-u-co-pinyin' : 'en',
    {
      sensitivity: 'base'
    }
  );
  return [...cards].sort(
    (a, b) =>
      b.run_count - a.run_count ||
      collator.compare(cardName(a, locale), cardName(b, locale)) ||
      a.template_id.localeCompare(b.template_id)
  );
}

function searchCards(cards: HistoryKeyCard[], query: string) {
  if (!query.trim()) return [null, ...cards];
  const tokens = query.trim().toLowerCase().split(/\s+/);
  return cards.filter((card) => {
    const names = `${card.name} ${card.name_zh ?? ''}`.toLowerCase();
    return tokens.every((token) => names.includes(token));
  });
}

export function KeyCardPicker({
  keyCards,
  value,
  onChange
}: {
  keyCards: HistoryKeyCard[];
  value: string | null;
  onChange: (value: string | null) => void;
}) {
  const { art } = useCardCatalog();
  const { locale, t } = useI18n();
  const listId = useId();
  const trigger = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const activeOption = useRef<HTMLButtonElement>(null);
  const [query, setQuery] = useState<string | null>(null);
  const [index, setIndex] = useState(0);
  const open = query !== null && keyCards.length > 0;
  const cards = useMemo(() => sortCards(keyCards, locale), [keyCards, locale]);
  const selectedIndex = cards.findIndex((card) => card.template_id === value);
  const all = t('historyFilterAllKeyCards');
  const label =
    selectedIndex < 0 ? (value ?? all) : cardName(cards[selectedIndex], locale);
  const options = useMemo(
    () => (query === null ? [] : searchCards(cards, query)),
    [cards, query]
  );
  const active = Math.min(index, options.length - 1);

  function show() {
    setQuery('');
    setIndex(selectedIndex + 1);
  }

  function close() {
    setQuery(null);
    trigger.current?.focus();
  }

  function choose(card: HistoryKeyCard | null) {
    close();
    onChange(card?.template_id ?? null);
  }

  useLayoutEffect(() => {
    if (!open) return;
    const button = trigger.current!;
    const popup = panel.current!;
    function position() {
      const rect = button.getBoundingClientRect();
      const below = window.innerHeight - rect.bottom;
      const above = rect.top > below;
      const left = Math.min(
        rect.left,
        window.innerWidth - popup.offsetWidth - 8
      );
      popup.style.left = `${Math.max(8, left)}px`;
      popup.style.top = above ? 'auto' : `${rect.bottom + 4}px`;
      popup.style.bottom = above
        ? `${window.innerHeight - rect.top + 4}px`
        : 'auto';
      popup.style.maxHeight = `${Math.max(below, rect.top) - 12}px`;
    }
    function outside(event: MouseEvent) {
      const target = event.target as Node;
      if (!button.contains(target) && !popup.contains(target)) close();
    }
    position();
    input.current?.focus({ preventScroll: true });
    window.addEventListener('resize', position);
    document.addEventListener('scroll', position, true);
    document.addEventListener('click', outside, true);
    return () => {
      window.removeEventListener('resize', position);
      document.removeEventListener('scroll', position, true);
      document.removeEventListener('click', outside, true);
    };
  }, [open]);

  useLayoutEffect(() => {
    activeOption.current?.scrollIntoView?.({ block: 'nearest' });
  }, [active, options]);

  function navigate(event: KeyboardEvent<HTMLInputElement>) {
    if (event.nativeEvent.isComposing) return;
    switch (event.key) {
      case 'Escape':
        close();
        break;
      case 'Tab':
        setQuery(null);
        return;
      case 'ArrowDown':
        setIndex(Math.min(active + 1, options.length - 1));
        break;
      case 'ArrowUp':
        setIndex(Math.max(0, active - 1));
        break;
      case 'Home':
        setIndex(0);
        break;
      case 'End':
        setIndex(options.length - 1);
        break;
      case 'Enter':
        if (active >= 0) choose(options[active]);
        break;
      default:
        return;
    }
    event.preventDefault();
  }

  return (
    <div className="bpp-select-wrap">
      <button
        ref={trigger}
        type="button"
        className="bpp-select"
        aria-label={
          value === null ? undefined : `${t('historyFilterKeyCard')} ${label}`
        }
        aria-haspopup="listbox"
        aria-expanded={open}
        aria-controls={open ? listId : undefined}
        data-active={value !== null || undefined}
        disabled={keyCards.length === 0}
        onClick={open ? close : show}
        onKeyDown={(event) => {
          if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
            event.preventDefault();
            show();
          }
        }}
      >
        {label}
      </button>
      <ChevronDown size={14} aria-hidden="true" />
      {open && (
        <div className="bpp-popover bpp-key-card-picker" ref={panel}>
          <Input
            ref={input}
            role="combobox"
            aria-autocomplete="list"
            aria-label={t('historySearchKeyCards')}
            placeholder={t('historySearchKeyCards')}
            aria-expanded={open}
            aria-controls={listId}
            aria-activedescendant={
              active >= 0 ? `${listId}-${active}` : undefined
            }
            value={query}
            onChange={(event) => {
              setQuery(event.target.value);
              setIndex(0);
            }}
            onKeyDown={navigate}
          />
          <div
            id={listId}
            role="listbox"
            aria-label={t('historyFilterKeyCard')}
          >
            {options.map((card, i) => {
              const id = card?.template_id ?? null;
              const image = id && art(id);
              return (
                <button
                  type="button"
                  tabIndex={-1}
                  key={id ?? 'all'}
                  id={`${listId}-${i}`}
                  role="option"
                  ref={active === i ? activeOption : null}
                  data-highlighted={active === i || undefined}
                  aria-selected={value === id}
                  onPointerMove={() => setIndex(i)}
                  onMouseDown={(event) => event.preventDefault()}
                  onClick={() => choose(card)}
                >
                  {image && (
                    <img
                      src={image}
                      alt=""
                      className="size-7 shrink-0 rounded object-cover"
                      onError={(event) => {
                        event.currentTarget.hidden = true;
                      }}
                    />
                  )}
                  <span className="truncate">
                    {card ? cardName(card, locale) : all}
                  </span>
                  {value === id && <Check size={14} aria-hidden="true" />}
                  {card && card.run_count > 0 && (
                    <span
                      className="bpp-key-card-count"
                      title={t('historyKeyCardRuns', { count: card.run_count })}
                    >
                      {card.run_count}
                    </span>
                  )}
                </button>
              );
            })}
          </div>
          {!options.length && (
            <p role="status">{t('historyNoMatchingKeyCards')}</p>
          )}
        </div>
      )}
    </div>
  );
}
