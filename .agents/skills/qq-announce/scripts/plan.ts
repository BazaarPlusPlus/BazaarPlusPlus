// Pure decisions of announce.ts, kept apart because that script runs on import.

/** Why this release's notes must not go out with these installers, or null. */
export function versionMismatch(
  release: string,
  files: readonly { platform: string; version: string }[]
): string | null {
  // Platforms may be at different versions, so one matching installer is enough.
  if (!files.length || files.some((f) => f.version === release)) return null;
  const published = files.map((f) => `${f.platform} ${f.version}`).join(', ');
  return `Announcement ${release} matches none of the published files (${published}). Choose that version's notes, or pass --platforms '' to send the notes alone`;
}

/** Shell-ready flags that send one group only what it has not received. */
export function resumeFlags(
  group: string,
  platforms: readonly string[],
  notesFlag: string
): string {
  // An unquoted empty value would make the next flag the value of --platforms.
  return `--groups "${group}" --platforms ${platforms.join(',') || "''"}${notesFlag}`;
}
