import { test, expect } from 'vite-plus/test';
import {
  replayRecorderBundlePath,
  defaultTargetBuildPlatforms,
  tauriPlatform
} from '../../../release/release-platforms.ts';
import { resolveTargetPlatforms } from '../checks/prebuild-check.ts';

test('macOS packages the VideoToolbox recorder bundle', () => {
  expect(replayRecorderBundlePath('macos')).toMatch(
    /GfxPluginBppReplayVideoToolbox\.bundle$/
  );
});
test('prebuild and release default to both desktop platforms', () => {
  expect(resolveTargetPlatforms(undefined)).toEqual(['macos', 'windows']);
  expect(defaultTargetBuildPlatforms()).toEqual(['macos', 'windows']);
});

test.each(['linux', 'android'])(
  'tauriPlatform rejects %s, which has no Tauri installer',
  (platform) => {
    expect(() => tauriPlatform(platform)).toThrow();
  }
);
