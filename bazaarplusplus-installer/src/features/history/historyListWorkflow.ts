import type {
  HistoryRunFilter,
  HistoryRunList,
  HistoryRunRow
} from '../../types/backend';
import type { PageRefreshState } from '../shared/pageState';
import type { CommandAdapter } from '../../api/commandAdapter';
import {
  historyProblemFromError,
  type HistoryPageProblem
} from './historyProblems';
import {
  HISTORY_PAGE_SIZE,
  parseHistoryPage,
  sameFilter,
  UNFILTERED
} from './pagination';

type HistoryListCommands = Pick<
  CommandAdapter,
  'listHistoryRuns' | 'endGameProcess' | 'prepareHistoryThumbnails'
>;

export type EndGameProcessOutcome = 'terminated' | 'already-exited' | 'failed';

export type HistoryThumbnails = 'pending' | 'ready' | 'unavailable';

type HistoryListState =
  | { phase: 'initial-loading' }
  | { phase: 'blocking-failure'; problem: HistoryPageProblem }
  | {
      phase: 'ready-empty' | 'ready-content';
      page: number;
      data: HistoryRunList;
      refresh: PageRefreshState<HistoryPageProblem>;
    };

export function createHistoryListWorkflow(
  commands: HistoryListCommands,
  options: {
    initialPage: number;
    initialFilter?: HistoryRunFilter;
    replacePage: (page: number, filter: HistoryRunFilter) => void;
  }
) {
  const listeners = new Set<() => void>();
  let active = false;
  let pageNumber = parseHistoryPage(String(options.initialPage));
  let filter = options.initialFilter ?? UNFILTERED;
  // Keep rows mounted during navigation, but drop them if the new query fails.
  let staleRows = false;
  let state: HistoryListState = { phase: 'initial-loading' };
  let thumbnails: HistoryThumbnails = 'pending';
  let thumbnailProblem: HistoryPageProblem | null = null;
  let thumbnailAttempt = 0;
  let historyRequest: object | null = null;
  let thumbnailRequest: object | null = null;
  let recovery: Promise<EndGameProcessOutcome> | null = null;
  let snapshot = deriveSnapshot();

  function deriveSnapshot() {
    const data = 'data' in state ? state.data : null;
    const displayedPage = 'page' in state ? state.page : pageNumber;
    const busy =
      state.phase === 'initial-loading' ||
      ('refresh' in state && state.refresh.phase === 'refreshing');
    const pageCount = data
      ? Math.max(1, Math.ceil(data.summary.runs / HISTORY_PAGE_SIZE))
      : pageNumber;
    const thumbnailsReady = thumbnails === 'ready';
    return {
      state,
      filter,
      busy,
      endingGameProcess: recovery !== null,
      thumbnails,
      thumbnailsUnavailable:
        thumbnailProblem?.code === 'history_thumbnails_unavailable',
      // Advances with each applied preparation so a card can retry a failed image
      // without remounting cards whose image already loaded.
      thumbnailAttempt,
      thumbnailUrl: (run: HistoryRunRow) =>
        thumbnailsReady ? run.thumbnail_url : null,
      pagination: {
        page: displayedPage,
        pageCount,
        start: data?.runs.length
          ? (displayedPage - 1) * HISTORY_PAGE_SIZE + 1
          : 0,
        end: data?.runs.length
          ? (displayedPage - 1) * HISTORY_PAGE_SIZE + data.runs.length
          : 0,
        total: data?.summary.runs ?? null,
        previousDisabled: busy || displayedPage <= 1,
        nextDisabled: busy || displayedPage >= pageCount
      }
    };
  }

  function publish() {
    snapshot = deriveSnapshot();
    for (const listener of listeners) listener();
  }

  function setRequestedPage(page: number) {
    pageNumber = page;
    if ('data' in state) staleRows = true;
    else state = { phase: 'initial-loading' };
  }

  async function loadHistory(): Promise<void> {
    if (!active) return;
    const request = {};
    historyRequest = request;
    state =
      'data' in state
        ? { ...state, refresh: { phase: 'refreshing' } }
        : { phase: 'initial-loading' };
    publish();
    try {
      const data = await commands.listHistoryRuns(
        HISTORY_PAGE_SIZE,
        (pageNumber - 1) * HISTORY_PAGE_SIZE,
        filter
      );
      if (!active || historyRequest !== request) return;
      const lastPage = Math.max(
        1,
        Math.ceil(data.summary.runs / HISTORY_PAGE_SIZE)
      );
      if (pageNumber > lastPage) {
        setRequestedPage(lastPage);
        options.replacePage(lastPage, filter);
        await loadHistory();
        return;
      }
      staleRows = false;
      state = {
        phase: data.runs.length ? 'ready-content' : 'ready-empty',
        page: pageNumber,
        data,
        refresh: { phase: 'idle' }
      };
    } catch (caught) {
      if (!active || historyRequest !== request) return;
      const problem = historyProblemFromError(caught);
      state =
        'data' in state && !staleRows
          ? { ...state, refresh: { phase: 'failed', problem } }
          : { phase: 'blocking-failure', problem };
    }
    publish();
  }

  async function prepareThumbnails(): Promise<void> {
    if (!active) return;
    const request = {};
    thumbnailRequest = request;
    // The current state stays until preparation settles; clearing it first
    // would remount and refetch every card on each refresh.
    let next: HistoryThumbnails = 'ready';
    let problem: HistoryPageProblem | null = null;
    try {
      await commands.prepareHistoryThumbnails();
    } catch (caught) {
      next = 'unavailable';
      problem = historyProblemFromError(caught);
    }
    if (!active || thumbnailRequest !== request) return;
    thumbnails = next;
    thumbnailProblem = problem;
    thumbnailAttempt += 1;
    publish();
  }

  async function refresh(): Promise<void> {
    await Promise.all([loadHistory(), prepareThumbnails()]);
  }

  async function selectPage(
    page: number,
    nextFilter: HistoryRunFilter = filter
  ): Promise<void> {
    const nextPage = parseHistoryPage(String(page));
    const filterChanged = !sameFilter(filter, nextFilter);
    if (pageNumber === nextPage && !filterChanged) return;
    setRequestedPage(nextPage);
    filter = nextFilter;
    historyRequest = null;
    publish();
    await refresh();
  }

  function endLeftoverGameProcess(
    gamePath: string
  ): Promise<EndGameProcessOutcome> {
    if (!active) return Promise.resolve('failed');
    if (recovery) return recovery;
    // Establish ownership before invoking a command that may throw synchronously.
    const operation = Promise.resolve().then<EndGameProcessOutcome>(
      async () => {
        if (!active || recovery !== operation) return 'failed';
        try {
          return (await commands.endGameProcess(gamePath))
            ? 'terminated'
            : 'already-exited';
        } catch {
          return 'failed';
        } finally {
          if (active && recovery === operation) {
            recovery = null;
            void refresh();
          }
        }
      }
    );
    recovery = operation;
    publish();
    return operation;
  }

  return {
    getSnapshot: () => snapshot,
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    start: async () => {
      if (active) return;
      active = true;
      state = { phase: 'initial-loading' };
      thumbnails = 'pending';
      thumbnailProblem = null;
      await refresh();
    },
    dispose: () => {
      active = false;
      historyRequest = null;
      thumbnailRequest = null;
      recovery = null;
    },
    selectPage,
    intents: { refresh, endLeftoverGameProcess }
  };
}
