# Phrase Popup & TTS

## What the User Sees

Hovering over an overlaid Japanese word opens the theme-aware phrase popup displaying reading, pitch accent, dictionary senses, optional LLM explanation, and offline VOICEVOX Nemo speech playback controls.

## Source Entry Points

- `src/KotobaSenpai.Presentation.Wpf/Overlay/PhrasePopup.xaml`
- `src/KotobaSenpai.Presentation.Wpf/Overlay/PhrasePopup.xaml.cs`
- `src/KotobaSenpai.Presentation.Wpf/Overlay/PhrasePopupViewModel.cs`
- `src/KotobaSenpai.Presentation.Wpf/Overlay/PhrasePopupPalette.xaml`
- `src/KotobaSenpai.Core/Speech/SpeechPlaybackCoordinator.cs`
- `src/KotobaSenpai.Core/Speech/SpeechPreferences.cs`
- `src/KotobaSenpai.Platform.Windows/Speech/VoicevoxNemoSynthesizer.cs`
- `src/KotobaSenpai.Platform.Windows/Speech/VoicevoxVoicePackInstaller.cs`
- `src/KotobaSenpai.Platform.Windows/Speech/WaveOutAudioPlayer.cs`
- `src/KotobaSenpai.App/ViewModels/SpeechSettingsViewModel.cs`

## Verification Commands

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario popup-theme -Theme Dark -Culture en
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 ui -Scenario popup-theme -Theme Light -Culture zh-CN
dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj -c Release --filter "FullyQualifiedName~SpeechSettingsViewModelTests|FullyQualifiedName~PhrasePopupThemeTests" --nologo
```

## Proof Evidence

- `popup-theme` confirms Light -> Dark -> Light theme switches update popup palette brushes cleanly with exit code 0.
- `SpeechSettingsViewModelTests` passes without requiring staged `VOICEVOX Nemo` DLLs or voice packs.
- Use `Invoke-Verify.ps1 doctor` to check whether offline `VOICEVOX Nemo` assets under `src/KotobaSenpai.Platform.Windows/Models/tts/` are present before testing real audio playback.
