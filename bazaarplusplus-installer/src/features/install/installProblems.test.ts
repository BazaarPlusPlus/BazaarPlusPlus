import { expect, it } from 'vite-plus/test';
import { createUiProblem } from '../shared/problems';
import { installFailurePaths } from './installProblems';

it('recovers partial-failure paths from semantic parameters', () => {
  expect(
    installFailurePaths(
      createUiProblem('install_partial_failure', {
        params: { paths: '/tmp/a\u001f/tmp/b', count: '2' }
      })
    )
  ).toEqual(['/tmp/a', '/tmp/b']);
});
