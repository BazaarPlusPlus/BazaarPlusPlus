import { describe, expect, test } from 'vite-plus/test';

import { getSiteCopy } from '../src/content/site-copy';

function collectStrings(value: unknown): string[] {
  if (typeof value === 'string') {
    return [value];
  }

  if (Array.isArray(value)) {
    return value.flatMap(collectStrings);
  }

  if (value && typeof value === 'object') {
    return Object.values(value).flatMap(collectStrings);
  }

  return [];
}

describe('site copy', () => {
  test('explains how to verify the installed version in Chinese', () => {
    expect(getSiteCopy('zh').tutorial.installation.steps).toContainEqual(
      expect.objectContaining({
        description:
          '主菜单设置按钮上方会出现图鉴按钮；下方游戏版本信息会显示 BPP 版本号。'
      })
    );
  });

  test('uses full-width Chinese punctuation in Chinese copy', () => {
    const strings = collectStrings(getSiteCopy('zh'));
    const stringsWithAsciiPunctuation = strings.filter((value) =>
      /[,?!;()<]/.test(value)
    );

    expect(stringsWithAsciiPunctuation).toEqual([]);
  });
});
