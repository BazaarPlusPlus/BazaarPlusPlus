import { expect, it } from 'vite-plus/test';
import { liveCardStats } from '../src/game/index';

it('keeps empty and partially spent ammo together with live gems and multicast', () => {
  expect(
    liveCardStats({
      DamageAmount: 120,
      BurnApplyAmount: 18,
      Multicast: 2,
      AmmoMax: 4,
      Ammo: 0
    })
  ).toEqual({
    gems: [
      { kind: 'damage', value: 120 },
      { kind: 'burn', value: 18 }
    ],
    multicast: 2,
    ammo: { current: 0, max: 4 }
  });
  expect(liveCardStats({ AmmoMax: 3, Ammo: 1 })?.ammo).toEqual({
    current: 1,
    max: 3
  });
  expect(liveCardStats({ AmmoMax: 3 })?.ammo).toEqual({ current: 3, max: 3 });
  expect(liveCardStats({ AmmoMax: 0 })).toBeUndefined();
});
