import { useEffect, useLayoutEffect } from 'react';

/** Runs `useLayoutEffect` in browsers and falls back to `useEffect` during SSR. */
export const useIsomorphicLayoutEffect =
  typeof window !== 'undefined' ? useLayoutEffect : useEffect;
