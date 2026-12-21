export const GITHUB_STAR_MIN_RUNS = 10;

export const GITHUB_STAR_OFFERED_KEY = 'github-star-offered';

type OfferStorage = Pick<Storage, 'getItem' | 'setItem'>;

export async function takeGithubStarOffer({
  storage: providedStorage,
  countRuns
}: {
  storage?: OfferStorage;
  countRuns: () => Promise<number>;
}): Promise<boolean> {
  try {
    const storage = providedStorage ?? window.localStorage;
    if (storage.getItem(GITHUB_STAR_OFFERED_KEY) !== null) return false;
    if ((await countRuns()) < GITHUB_STAR_MIN_RUNS) return false;
    storage.setItem(GITHUB_STAR_OFFERED_KEY, '1');
    return true;
  } catch {
    return false;
  }
}
