import { describe, expect, it } from 'vite-plus/test';
import { SemanticProblemError } from '../../api/problems';
import { historyProblemFromError } from '../history/historyProblems';
import { runDetailProblemFromError } from '../history/runDetailProblems';
import { installProblemFromError } from '../install/installProblems';
import { streamProblemFromError } from '../stream/streamProblems';

describe.each([
  [
    'history_unexpected',
    historyProblemFromError,
    'history_thumbnails_unavailable',
    'history_action_failed'
  ],
  [
    'run_detail_unexpected',
    runDetailProblemFromError,
    'history_action_failed',
    'history_thumbnails_unavailable'
  ],
  [
    'install_unexpected',
    installProblemFromError,
    'install_action_failed',
    'history_read_failed'
  ],
  [
    'stream_unexpected',
    (error: unknown) => streamProblemFromError(error, 'stream_unexpected'),
    'stream_crop_failed',
    'install_action_failed'
  ]
] as const)('%s fallback', (fallback, normalize, known, foreign) => {
  it('keeps a recognized semantic failure', () => {
    const error = new SemanticProblemError({
      code: known,
      params: { operation: 'load' },
      diagnostic: 'native failure'
    });
    expect(normalize(error)).toEqual({
      code: known,
      params: { operation: 'load' },
      diagnostic: 'native failure'
    });
  });
  it('preserves diagnostics for backend codes outside the feature', () => {
    const error = new SemanticProblemError({
      code: foreign,
      params: { path: '/data' },
      diagnostic: 'denied'
    });
    expect(normalize(error)).toEqual({
      code: fallback,
      params: { path: '/data' },
      diagnostic: 'denied'
    });
  });
  it.each([
    [new Error('disk full'), 'disk full'],
    ['command failed', 'command failed'],
    [{}, 'Unknown command failure'],
    [
      {
        code: 'future_backend_code',
        params: { path: '/data' },
        diagnostic: 'unvalidated'
      },
      'Unknown command failure'
    ]
  ] as const)('normalizes %j', (error, diagnostic) => {
    expect(normalize(error)).toEqual({
      code: fallback,
      params: {},
      diagnostic
    });
  });
});
it('uses a native stream operation over the fallback while retaining other context', () => {
  const error = new SemanticProblemError({
    code: 'stream_crop_failed',
    params: { operation: 'load' },
    diagnostic: null
  });
  expect(
    streamProblemFromError(error, 'stream_service_failed', {
      operation: 'restart',
      source: 'obs'
    })
  ).toEqual({
    code: 'stream_crop_failed',
    params: { operation: 'load', source: 'obs' },
    diagnostic: null
  });
});
