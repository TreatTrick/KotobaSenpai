# Settings, i18n & Theme

## What the User Sees

Users navigate Settings, Onboarding, About, and Support surfaces, switch UI language (`en` / `zh-CN`) and theme (`Light` / `Dark`) in place, and view localized diagnostic dialogs, overlay appearance controls, and shortcut settings.

## Source Entry Points

- `src/KotobaSenpai.App/Localization/LanguageService.cs`
- `src/KotobaSenpai.App/Localization/LocalizationHost.cs`
- `src/KotobaSenpai.App/Localization/ResourceManagerStringLocalizer.cs`
- `src/KotobaSenpai.App/Themes/FluentThemeService.cs`
- `src/KotobaSenpai.Presentation.Wpf/Resources/FluentDesignTokens.xaml`
- `src/KotobaSenpai.App/ViewModels/SettingsPageViewModel.cs`
- `src/KotobaSenpai.App/ViewModels/AboutPageViewModel.cs`
- `src/KotobaSenpai.App/Views/SettingsPage.xaml.cs`
- `src/KotobaSenpai.App/Views/AboutPage.xaml.cs`
- `src/KotobaSenpai.App/Views/Support/SupportWindow.xaml.cs`

## Verification Commands

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario settings-and-onboarding -Theme Dark -Culture en
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario about-page -Theme Light -Culture zh-CN
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario support-layout -Theme Dark -Culture en
dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj -c Release --filter "FullyQualifiedName~Localization|FullyQualifiedName~LanguageService" --nologo
```

## Proof Evidence

- Direct `SavePreview` calls emit PNG + `.layout.json` pairs in `-OutDir` for `agent-settings-*`, `diagnostic-dialog-*`, `color-picker-*`, `overlay-appearance-*`, `about-*`, `support-*`, and `companion-*`.
- Inspect both `en` and `zh-CN` screenshots for clipped labels, font contrast across Light/Dark themes, and untranslated resource keys.
- `LocalizationKeyCoverageTests` verifies `.resx` coverage stays aligned.
