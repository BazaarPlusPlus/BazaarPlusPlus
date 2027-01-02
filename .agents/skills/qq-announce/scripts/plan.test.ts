import { execFileSync } from 'node:child_process';
import { expect, test } from 'vite-plus/test';
import { resumeFlags, versionMismatch } from './plan.ts';

// What the shell hands the script when the operator pastes the printed flags.
const pasted = (flags: string) =>
  execFileSync('bash', ['-c', `printf '%s\\n' ${flags}`], { encoding: 'utf8' })
    .split('\n')
    .slice(0, -1);

test('notes go out only beside at least one installer of their version', () => {
  const win = { platform: 'win', version: '3.4.6' };
  const android = { platform: 'android', version: '3.4.5' };
  expect(versionMismatch('3.4.5', [win, android])).toBeNull();
  expect(versionMismatch('3.4.6', [win, android])).toBeNull();
  expect(versionMismatch('3.4.4', [])).toBeNull();
  expect(versionMismatch('3.4.4', [win, android])).toContain(
    'win 3.4.6, android 3.4.5'
  );
});

test('resume flags survive the shell with and without installers left', () => {
  expect(
    pasted(resumeFlags('测试 2 群', [], ' --from-announcements 3.4.5'))
  ).toEqual([
    '--groups',
    '测试 2 群',
    '--platforms',
    '',
    '--from-announcements',
    '3.4.5'
  ]);
  expect(pasted(resumeFlags('甲群', ['mac', 'android'], ''))).toEqual([
    '--groups',
    '甲群',
    '--platforms',
    'mac,android'
  ]);
});
