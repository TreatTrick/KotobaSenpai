# KotobaSenpai Feature Verification Index

| Feature | Guide | Primary Verification |
|---|---|---|
| OCR & Overlay | [ocr-overlay.md](ocr-overlay.md) | `Invoke-Verify.ps1 ui -Scenario ocr-settings` + `suspended-overlay`, `region-selection` |
| Phrase Popup & TTS | [phrase-popup-tts.md](phrase-popup-tts.md) | `Invoke-Verify.ps1 ui -Scenario popup-theme` + Core/App tests |
| Anki Connect | [anki-connect.md](anki-connect.md) | `Invoke-Verify.ps1 ui -Scenario anki-settings` (Dark/en, Light/zh-CN) |
| Settings, i18n & Theme | [settings-i18n-theme.md](settings-i18n-theme.md) | `Invoke-Verify.ps1 ui -Scenario settings-and-onboarding` + `about-page`, `support-layout` |
| Agent CLI | [agent-cli.md](agent-cli.md) | `Invoke-Verify.ps1 cli` + `tests/Check-AgentCli.ps1` |
