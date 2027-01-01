# KotobaSenpai — Contribution Rules

- **Language**: Write comments, assertion messages, and non-Japanese test fixtures in English. Keep Japanese language samples, UniDic field terms (with English glosses), and `.resx` localized UI text as-is.

## Rule Enforcement Table

| Rule | Enforcer |
|---|---|
| Layer & dependency boundaries | `tests/KotobaSenpai.Architecture.Tests` |
| ASCII identifiers, English comments/assertions, no mojibake | `tests/KotobaSenpai.Architecture.Tests/ContributionConventionTests.cs` |
| Nullable, ImplicitUsings, `IDE0130` error, central packages | `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig` |
| Strict compiler/analyzer warnings (root + test overrides) | `Directory.Build.props`, `.editorconfig`, `tests/.editorconfig` |
| Non-interactive tests avoid global desktop state | `tests/KotobaSenpai.Architecture.Tests/ContributionConventionTests.cs` |
| Production NuGet attribution & CI coverage | `tests/KotobaSenpai.Architecture.Tests/ContributionConventionTests.cs` |
| Runtime UI layout, theme, culture & CLI verification | `scripts/Invoke-Verify.ps1`, `.agents/skills/verify-kotobasenpai/SKILL.md` |

## Verification & Gate

- Local gate: `scripts/Invoke-LocalGate.ps1` (builds, runs architecture and unit test suites).
- Runtime verification: `.agents/skills/verify-kotobasenpai/SKILL.md` (`scripts/Invoke-Verify.ps1 doctor|list|ui|cli`).
