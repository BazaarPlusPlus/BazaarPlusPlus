import { createContext, use } from 'react';
import type { Feed, Release } from './announcements';

export const AnnouncementsContext = createContext<
  | (Feed & {
      whatsNew: Release | null;
      dismiss: (id: string) => void;
      close: () => void;
    })
  | null
>(null);

export function useAnnouncements() {
  return use(AnnouncementsContext);
}
