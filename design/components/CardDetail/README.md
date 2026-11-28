# CardDetail

Use CardDetail inside a Dialog to inspect an item or skill from a Run. Each enchantment takes one row: its pill, then its effect, with every effect starting at the same edge. The heading identifies the card with its art, framed in the captured tier's colour (the tier word stays for screen readers), and its enchantment in the top corner. Size and tags read as small chips; cooldown and ammo follow on one line. Size, tags and static tier attributes come from Card Text, except that a Tiny item shows its reduced size (one slot narrower than its Medium or Large base). Cooldowns read in seconds.

Skill artwork stays circular in the dialog and hover preview.

CardText preserves localized prose and keyword labels. Read numeric values from left to right in applicable tier order, with the captured tier bold and underlined. Numbers keep a quarter-em from the Chinese around them. A value every applicable tier shares appears once. Keep percent signs with their values. A missing translation or unresolved value displays the caller’s unavailable label.

List each enchantment with its own effect lines and added tags. Omit the Weapon tag from Obsidian’s effect row. The captured enchantment appears first with a leading rule.
