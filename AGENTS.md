# KotobaSenpai — Contribution Rules

- **Language**: Write comments, assertion messages, and non-Japanese test fixtures in English. Keep Japanese language samples, UniDic field terms (with English glosses), and `.resx` localized UI text as-is.
- **FluentLight**: Shared styles and raw `ui:Card` inherit FluentLight automatically. When adding a standalone non-`Card` `<Border>` surface, set `controls:FluentLight.Kind="Surface"` and a matching `controls:FluentLight.CornerRadius`.
