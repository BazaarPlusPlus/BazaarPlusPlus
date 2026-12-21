# CardDetail

Use CardDetail inside a Dialog to inspect an item or skill from a Run. Each enchantment takes one row: its pill, then its effect, with every effect starting at the same edge. The art frame shows the captured tier’s colour. The tier name stays available to screen readers. The enchantment sits beside the card name and wraps below it, aligned with the start of the name, when space is tight. Size and tags appear as small chips. Cooldown, ammo, crit, multicast and lifesteal appear in a separate row of wrapping stat pills. Size, tags and static tier attributes come from Card Text, except that a Tiny item shows its reduced size (one slot narrower than its Medium or Large base). Cooldowns read in seconds.

Skill artwork stays circular in the dialog and hover preview.

Base effects share a recessed panel. Dividers separate abilities and paragraphs, and each tier restriction sits above the ability it applies to. CardText preserves localized prose and keyword labels. Item tags and sizes appear as inline chips. A dotted underline marks keywords with a tooltip. Read numeric values from left to right in applicable tier order, with the captured tier bold and underlined. A value every applicable tier shares appears once. Keep percent signs with their values. A missing translation or unresolved value displays the caller’s unavailable label.

Each quest has its own card. Read each condition above its highlighted reward. An “or” divider separates alternative branches within the same quest. In narrow previews the labels move above the text. Use `questCondition` and `questReward` in `CardDetailLabels` to customize the labels.

List each enchantment with its own effect lines and added tags. Omit the Weapon tag from Obsidian’s effect row. The captured enchantment appears first with a leading rule.
