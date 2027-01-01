using System.Globalization;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Onboarding;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.TestSupport;

namespace KotobaSenpai.App.Tests;

public sealed class AssetManagementViewModelTests
{
    [Fact]
    public async Task Fresh_install_downloads_core_first_then_only_checked_optional_pack()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: false);
        var order = new List<string>();
        manager.InstallCoreBundleHandler = async (progress, ct) =>
        {
            order.Add("core");
            progress?.Report(new CoreBundleInstallProgress(0, 4, AssetPackageIds.UniDic, AssetInstallStage.Downloading, 50, 100));
            foreach (var def in AssetCatalogRegistry.Core)
                await manager.CommitReleaseAsync(def.Id, manager.GetStatus(def.Id).LatestCompatibleRelease!);
            progress?.Report(new CoreBundleInstallProgress(4, 4, AssetPackageIds.OcrCore, AssetInstallStage.Completed, 100, 100));
        };
        manager.SetInstallHandler(AssetPackageIds.TtsVoicevoxNemo, async (id, progress, ct) =>
        {
            order.Add(id);
            progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Downloading, 10, 20));
            await manager.CommitReleaseAsync(id, manager.GetStatus(id).LatestCompatibleRelease!);
        });

        using var vm = ViewModelDependencies.Assets(manager: manager);
        Assert.Equal(AssetPackageState.NotInstalled, vm.CoreState);
        Assert.False(vm.IsCoreReady);
        Assert.True(vm.NeedsCoreDownload);
        Assert.True(vm.CoreDownloadBytes > 0);

        var voice = vm.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);
        var verticalOcr = vm.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.OcrVerticalNdlocr);
        voice.IsSelectedForOnboarding = true;
        verticalOcr.IsSelectedForOnboarding = false;

        var allOk = await vm.InstallSelectedForOnboardingAsync();

        Assert.True(allOk);
        Assert.Equal(["core", AssetPackageIds.TtsVoicevoxNemo], order);
        Assert.True(vm.IsCoreReady);
        Assert.True(voice.IsInstalled);
        Assert.False(verticalOcr.IsInstalled);
    }

    [Fact]
    public async Task Optional_package_failure_does_not_throw_or_block_onboarding_after_core_succeeds()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: false);
        manager.SetInstallHandler(AssetPackageIds.TtsVoicevoxNemo, (_, _, _) =>
            throw new AssetException(ErrorCodes.AssetDownloadFailed, "Simulated optional download failure."));

        var settings = new InMemorySettings();
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var assets = ViewModelDependencies.Assets(localizer, manager);
        var voice = assets.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);
        voice.IsSelectedForOnboarding = true;

        using var onboarding = new OnboardingViewModel(
            settings,
            localizer,
            () => new OnboardingReadiness(DictionaryReady: true, ModelReady: false, AssetsRequireDownload: !assets.IsCoreReady),
            _ => Task.CompletedTask,
            () => Task.CompletedTask,
            static () => { },
            assets);

        await onboarding.InitializeCommand.ExecuteAsync(null);
        Assert.Equal(OnboardingPhase.AssetsRequired, onboarding.State.Phase);
        Assert.True(onboarding.IsAssetsSetupVisible);
        Assert.True(onboarding.ShowAssetDownloadAction);

        await onboarding.DownloadAssetsCommand.ExecuteAsync(null);

        Assert.True(assets.IsCoreReady);
        Assert.True(voice.HasError);
        Assert.False(voice.IsInstalled);
        Assert.True(onboarding.IsAssetsSetupVisible);
        Assert.True(onboarding.ShowAssetContinueAction);
        Assert.False(onboarding.ShowAssetDownloadAction);

        await onboarding.ContinueAfterAssetsCommand.ExecuteAsync(null);
        Assert.Equal(OnboardingPhase.Active, onboarding.State.Phase);
        Assert.Equal(OnboardingStep.Model, onboarding.Step);
    }

    [Fact]
    public async Task Targeted_core_upgrade_reports_and_downloads_only_incompatible_package_bytes()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        const long pitchBytes = 31L * 1024 * 1024;
        manager.SetStatus(
            AssetPackageIds.PitchAccent,
            AssetPackageState.UpgradeRequired,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.PitchAccent, "1.0.0", 20L * 1024 * 1024, formatVersion: 0),
            FakeAssetPackageManager.MakeRelease("2.0.0", pitchBytes, formatVersion: 1));

        var upgradedIds = new List<string>();
        manager.InstallCoreBundleHandler = async (_, _) =>
        {
            foreach (var status in manager.GetStatuses().Where(s => s.Definition.Tier == AssetPackageTier.Core && s.State == AssetPackageState.UpgradeRequired))
            {
                upgradedIds.Add(status.Definition.Id);
                await manager.CommitReleaseAsync(status.Definition.Id, status.LatestCompatibleRelease!);
            }
        };

        using var vm = ViewModelDependencies.Assets(manager: manager);
        Assert.Equal(AssetPackageState.UpgradeRequired, vm.CoreState);
        Assert.True(vm.NeedsCoreUpgrade);
        Assert.False(vm.IsCoreReady);
        Assert.Equal(pitchBytes, vm.CoreDownloadBytes);

        await vm.InstallOrUpdateCoreCommand.ExecuteAsync(null);

        Assert.Equal([AssetPackageIds.PitchAccent], upgradedIds);
        Assert.True(vm.IsCoreReady);
        Assert.Equal(AssetPackageState.Installed, vm.CoreState);
    }

    [Fact]
    public void Update_badge_tracks_core_and_installed_optional_updates_only()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        using var vm = ViewModelDependencies.Assets(manager: manager);
        Assert.False(vm.HasAnyUpdates);

        // An optional package that is NOT installed must not raise the update badge.
        manager.SetStatus(
            AssetPackageIds.OcrVerticalNdlocr,
            AssetPackageState.UpdateAvailable,
            installed: null,
            FakeAssetPackageManager.MakeRelease("2.0.0", 50L * 1024 * 1024));
        vm.RefreshStatuses();
        Assert.False(vm.HasAnyUpdates);

        // Installing an outdated optional package raises the badge.
        manager.SetStatus(
            AssetPackageIds.OcrVerticalNdlocr,
            AssetPackageState.UpdateAvailable,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.OcrVerticalNdlocr, "1.0.0", 40L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("2.0.0", 50L * 1024 * 1024));
        vm.RefreshStatuses();
        Assert.True(vm.HasAnyUpdates);

        // Updating it back to Installed clears the badge.
        manager.SetStatus(
            AssetPackageIds.OcrVerticalNdlocr,
            AssetPackageState.Installed,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.OcrVerticalNdlocr, "2.0.0", 50L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("2.0.0", 50L * 1024 * 1024));
        vm.RefreshStatuses();
        Assert.False(vm.HasAnyUpdates);

        // A Core update also raises the badge.
        manager.SetStatus(
            AssetPackageIds.Jmdict,
            AssetPackageState.UpdateAvailable,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.Jmdict, "1.0.0", 40L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("1.1.0", 44L * 1024 * 1024));
        vm.RefreshStatuses();
        Assert.True(vm.HasAnyUpdates);
    }

    [Fact]
    public void Core_bundle_never_exposes_an_uninstall_command()
    {
        var members = typeof(AssetManagementViewModel).GetProperties()
            .Select(p => p.Name)
            .Concat(typeof(AssetManagementViewModel).GetMethods().Select(m => m.Name))
            .ToArray();

        Assert.DoesNotContain(members, name => name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Optional_package_can_install_cancel_and_uninstall()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        using var vm = ViewModelDependencies.Assets(manager: manager);
        var voice = vm.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SetInstallHandler(AssetPackageIds.TtsVoicevoxNemo, async (_, _, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });

        var pendingInstall = voice.InstallCommand.ExecuteAsync(null);
        await started.Task;
        Assert.True(voice.IsInstalling);
        voice.CancelCommand.Execute(null);
        await pendingInstall;
        Assert.False(voice.IsInstalling);
        Assert.True(voice.HasError);
        Assert.False(voice.IsInstalled);

        // Now allow install to succeed and then uninstall.
        manager.SetInstallHandler(AssetPackageIds.TtsVoicevoxNemo, async (id, _, _) =>
            await manager.CommitReleaseAsync(id, manager.GetStatus(id).LatestCompatibleRelease!));
        await voice.InstallCommand.ExecuteAsync(null);
        Assert.True(voice.IsInstalled);
        Assert.True(voice.ShowUninstallButton);
        Assert.False(voice.HasError);

        await voice.UninstallCommand.ExecuteAsync(null);
        Assert.False(voice.IsInstalled);
        Assert.True(voice.ShowInstallButton);
        Assert.Contains(AssetPackageIds.TtsVoicevoxNemo, manager.UninstalledPackageCalls);
    }

    [Fact]
    public async Task Check_for_updates_refreshes_catalog_and_surfaces_errors()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        using var vm = ViewModelDependencies.Assets(manager: manager);

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(1, manager.RefreshCatalogCalls);
        Assert.True(vm.HasUpdateCheckStatusText);

        manager.RefreshCatalogHandler = _ => throw new AssetException(ErrorCodes.AssetCatalogUnavailable, "Offline");
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(2, manager.RefreshCatalogCalls);
        Assert.True(vm.HasUpdateCheckStatusText);
    }

    [Fact]
    public async Task Uninstall_uses_separate_busy_state_without_cancel_or_preparing_text()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        manager.SetStatus(
            AssetPackageIds.TtsVoicevoxNemo,
            AssetPackageState.Installed,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.TtsVoicevoxNemo, "1.0.0", 140L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("1.0.0", 140L * 1024 * 1024));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.UninstallHandler = async (id, ct) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ct);
            manager.SetStatus(id, AssetPackageState.NotInstalled, installed: null, manager.GetStatus(id).LatestCompatibleRelease);
        };

        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var vm = ViewModelDependencies.Assets(localizer, manager);
        var voice = vm.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);

        var uninstallTask = voice.UninstallCommand.ExecuteAsync(null);
        await entered.Task;

        Assert.True(voice.IsUninstalling);
        Assert.True(voice.IsBusy);
        Assert.False(voice.IsInstalling);
        Assert.False(voice.ShowCancelButton);
        Assert.False(voice.ShowInstallButton);
        Assert.False(voice.ShowUninstallButton);
        Assert.DoesNotContain("Preparing", voice.StatusText, StringComparison.OrdinalIgnoreCase);

        release.SetResult();
        await uninstallTask;
        Assert.False(voice.IsUninstalling);
        Assert.False(voice.IsBusy);
        Assert.False(voice.IsInstalled);
        Assert.True(voice.ShowInstallButton);
    }

    [Fact]
    public async Task Background_catalog_refresh_updates_sizes_and_update_badge()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        using var vm = ViewModelDependencies.Assets(manager: manager);
        Assert.False(vm.HasAnyUpdates);

        manager.SetStatus(
            AssetPackageIds.Jmdict,
            AssetPackageState.UpdateAvailable,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.Jmdict, "1.0.0", 42L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("1.2.0", 48L * 1024 * 1024));
        await manager.RefreshCatalogAsync();

        Assert.True(vm.HasAnyUpdates);
        Assert.Equal(48L * 1024 * 1024, vm.CoreDownloadBytes);
    }

    [Fact]
    public async Task Optional_retry_during_onboarding_activates_busy_and_cancel_action()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SetInstallHandler(AssetPackageIds.TtsVoicevoxNemo, async (id, _, ct) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ct);
        });

        var settings = new InMemorySettings();
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var assets = ViewModelDependencies.Assets(localizer, manager);
        var needsAssets = true;
        using var onboarding = new OnboardingViewModel(
            settings,
            localizer,
            () => new OnboardingReadiness(DictionaryReady: true, ModelReady: false, AssetsRequireDownload: needsAssets),
            _ => Task.CompletedTask,
            () => Task.CompletedTask,
            static () => { },
            assets);
        await onboarding.InitializeCommand.ExecuteAsync(null);
        Assert.True(onboarding.IsAssetsSetupVisible);

        var voice = assets.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);
        var installTask = voice.InstallCommand.ExecuteAsync(null);
        await entered.Task;

        Assert.True(assets.IsAnyOptionalInstalling);
        Assert.True(onboarding.IsBusy);
        Assert.True(onboarding.ShowAssetCancelAction);

        onboarding.CancelAssetDownloadCommand.Execute(null);
        await installTask;
        Assert.False(assets.IsAnyOptionalInstalling);
        Assert.False(onboarding.IsBusy);
        Assert.False(onboarding.ShowAssetCancelAction);
        Assert.True(voice.HasError);
    }

    [Fact]
    public async Task Ocr_and_speech_settings_sync_bidirectionally_with_asset_management()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        var settings = new InMemorySettings();
        using var assets = ViewModelDependencies.Assets(localizer, manager);
        using var ocr = ViewModelDependencies.Ocr(settings, localizer);
        using var speech = ViewModelDependencies.Speech(settings, localizer);
        ocr.AttachAssetPackage(assets.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.OcrVerticalNdlocr));
        speech.AttachAssetPackage(assets.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo));

        var ocrEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ocrRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SetInstallHandler(AssetPackageIds.OcrVerticalNdlocr, async (id, progress, ct) =>
        {
            ocrEntered.SetResult();
            progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Downloading, 50, 100));
            await ocrRelease.Task.WaitAsync(ct);
            await manager.CommitReleaseAsync(id, manager.GetStatus(id).LatestCompatibleRelease!);
        });

        var ocrItem = assets.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.OcrVerticalNdlocr);
        var ocrInstallTask = ocr.InstallVerticalModelCommand.ExecuteAsync(null);
        await ocrEntered.Task;

        // Starting from OcrSettingsViewModel reflects on AssetManagementViewModel and prevents duplicate download.
        Assert.True(ocr.IsInstalling);
        Assert.True(ocrItem.IsInstalling);
        Assert.False(ocr.ShowInstallButton);
        Assert.Equal(50.0, ocr.InstallProgress);

        await ocrItem.InstallCommand.ExecuteAsync(null);
        Assert.Single(manager.InstalledPackageCalls, id => id == AssetPackageIds.OcrVerticalNdlocr);

        ocrRelease.SetResult();
        await ocrInstallTask;
        Assert.True(ocr.IsVerticalModelAvailable);
        Assert.True(ocrItem.IsInstalled);

        // Starting from AssetManagementViewModel reflects on SpeechSettingsViewModel.
        var voiceItem = assets.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);
        var voiceEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var voiceRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SetInstallHandler(AssetPackageIds.TtsVoicevoxNemo, async (id, _, ct) =>
        {
            voiceEntered.SetResult();
            await voiceRelease.Task.WaitAsync(ct);
            await manager.CommitReleaseAsync(id, manager.GetStatus(id).LatestCompatibleRelease!);
        });

        var voiceInstallTask = voiceItem.InstallCommand.ExecuteAsync(null);
        await voiceEntered.Task;
        Assert.True(speech.IsInstalling);
        Assert.False(speech.ShowInstallButton);
        voiceRelease.SetResult();
        await voiceInstallTask;
        Assert.True(speech.IsVoicePackAvailable);
    }

    [Fact]
    public async Task Errors_relocalize_when_culture_changes_and_mid_bundle_completed_shows_preparing()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: false);
        var midEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var midRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.InstallCoreBundleHandler = async (progress, ct) =>
        {
            progress?.Report(new CoreBundleInstallProgress(1, 4, AssetPackageIds.UniDic, AssetInstallStage.Completed, 260, 425));
            midEntered.SetResult();
            await midRelease.Task.WaitAsync(ct);
            throw new AssetException(ErrorCodes.AssetDownloadFailed, "Network error");
        };

        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var vm = ViewModelDependencies.Assets(localizer, manager);

        var coreTask = vm.InstallOrUpdateCoreCommand.ExecuteAsync(null);
        await midEntered.Task;
        Assert.DoesNotContain("Ready", vm.CoreProgressDetail, StringComparison.OrdinalIgnoreCase);

        midRelease.SetResult();
        await coreTask;
        var enError = vm.CoreError;
        Assert.NotEmpty(enError);

        localizer.ApplyCulture(new CultureInfo("zh-CN"));
        Assert.NotEqual(enError, vm.CoreError);
        Assert.NotEmpty(vm.CoreError);
    }

    private sealed class InMemorySettings : SettingsStub
    {
        private readonly Dictionary<string, string?> _values = [];
        public override string? GetValue(string key) => _values.GetValueOrDefault(key);
        public override void SetValue(string key, string? value) => _values[key] = value;
    }
}
