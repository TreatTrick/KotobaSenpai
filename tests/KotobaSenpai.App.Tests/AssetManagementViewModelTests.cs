using System.Globalization;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Onboarding;
using KotobaSenpai.App.Resources;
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
            progress?.Report(new CoreBundleInstallProgress(0, 7, AssetPackageIds.UniDic, AssetInstallStage.Downloading, 50, 100));
            foreach (var def in AssetCatalogRegistry.Core)
                await manager.CommitReleaseAsync(def.Id, manager.GetStatus(def.Id).LatestCompatibleRelease!);
            progress?.Report(new CoreBundleInstallProgress(7, 7, AssetPackageIds.OcrPpOcrV5, AssetInstallStage.Completed, 100, 100));
        };
        foreach (var memberId in AssetPackageIds.VoicePackPackageIds)
        {
            manager.SetInstallHandler(memberId, async (id, progress, ct) =>
            {
                order.Add(id);
                progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Downloading, 10, 20));
                await manager.CommitReleaseAsync(id, manager.GetStatus(id).LatestCompatibleRelease!);
            });
        }

        using var vm = ViewModelDependencies.Assets(manager: manager);
        Assert.Equal(AssetPackageState.NotInstalled, vm.CoreState);
        Assert.False(vm.IsCoreReady);
        Assert.True(vm.NeedsCoreDownload);
        Assert.True(vm.CoreDownloadBytes > 0);
        Assert.Equal(2, vm.OptionalPackages.Count);

        var voice = vm.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);
        var verticalOcr = vm.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.OcrVerticalNdlocr);
        voice.IsSelectedForOnboarding = true;
        verticalOcr.IsSelectedForOnboarding = false;

        var allOk = await vm.InstallSelectedForOnboardingAsync();

        Assert.True(allOk);
        Assert.Equal(["core", AssetPackageIds.TtsOpenJtalkDic, AssetPackageIds.TtsVoicevoxNemo], order);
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

        using var llm = ViewModelDependencies.Llm(settings, new DesktopPresentationFixture.EmptyCatalog(), localizer);
        using var onboarding = new OnboardingViewModel(
            settings,
            localizer,
            () => new OnboardingReadiness(DictionaryReady: true, ModelReady: false, AssetsRequireDownload: !assets.IsCoreReady),
            _ => Task.CompletedTask,
            () => Task.CompletedTask,
            static () => { },
            assets,
            () => llm.IsLlmEnabled = false,
            llm);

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
            AssetPackageIds.PitchAccentDict,
            AssetPackageState.UpgradeRequired,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.PitchAccentDict, "1.0.0", 20L * 1024 * 1024, formatVersion: 0),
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

        Assert.Equal([AssetPackageIds.PitchAccentDict], upgradedIds);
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
        manager.SetInstallHandler(AssetPackageIds.TtsOpenJtalkDic, async (_, _, ct) =>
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

        // Now allow install to succeed and then uninstall both member packages.
        manager.SetInstallHandler(AssetPackageIds.TtsOpenJtalkDic, async (id, _, _) =>
            await manager.CommitReleaseAsync(id, manager.GetStatus(id).LatestCompatibleRelease!));
        manager.SetInstallHandler(AssetPackageIds.TtsVoicevoxNemo, async (id, _, _) =>
            await manager.CommitReleaseAsync(id, manager.GetStatus(id).LatestCompatibleRelease!));
        await voice.InstallCommand.ExecuteAsync(null);
        Assert.True(voice.IsInstalled);
        Assert.True(voice.ShowUninstallButton);
        Assert.False(voice.HasError);

        await voice.UninstallCommand.ExecuteAsync(null);
        Assert.False(voice.IsInstalled);
        Assert.True(voice.ShowInstallButton);
        Assert.Contains(AssetPackageIds.TtsOpenJtalkDic, manager.UninstalledPackageCalls);
        Assert.Contains(AssetPackageIds.TtsVoicevoxNemo, manager.UninstalledPackageCalls);
    }

    [Fact]
    public async Task Voice_pack_update_downloads_only_outdated_member_and_uninstall_removes_both()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        manager.SetStatus(
            AssetPackageIds.TtsOpenJtalkDic,
            AssetPackageState.Installed,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.TtsOpenJtalkDic, "1.11.1", 25L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("1.11.1", 25L * 1024 * 1024));
        manager.SetStatus(
            AssetPackageIds.TtsVoicevoxNemo,
            AssetPackageState.UpdateAvailable,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.TtsVoicevoxNemo, "0.18.0", 115L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("0.19.0", 120L * 1024 * 1024));

        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var vm = ViewModelDependencies.Assets(localizer, manager);
        var voice = vm.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);

        Assert.Equal(AssetPackageState.UpdateAvailable, voice.State);
        Assert.Equal(120L * 1024 * 1024, voice.DisplaySizeBytes);
        Assert.Equal(localizer.Get(ResourceKeys.Assets_StateUpdateAvailable), voice.StatusText);
        Assert.DoesNotContain("0.18.0", voice.StatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("0.19.0", voice.StatusText, StringComparison.Ordinal);
        Assert.True(voice.ShowUpdateButton);

        await voice.UpdateCommand.ExecuteAsync(null);
        Assert.Equal([AssetPackageIds.TtsVoicevoxNemo], manager.InstalledPackageCalls);
        Assert.Equal(AssetPackageState.Installed, voice.State);
        Assert.Equal(localizer.Get(ResourceKeys.Assets_StateInstalled), voice.StatusText);
        Assert.DoesNotContain("0.19.0", voice.StatusText, StringComparison.Ordinal);

        // Now mark only the non-primary member (tts-openjtalk-dic) as having an update.
        manager.InstalledPackageCalls.Clear();
        manager.SetStatus(
            AssetPackageIds.TtsOpenJtalkDic,
            AssetPackageState.UpdateAvailable,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.TtsOpenJtalkDic, "1.11.1", 25L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("1.11.2", 26L * 1024 * 1024));
        vm.RefreshStatuses();

        Assert.Equal(AssetPackageState.UpdateAvailable, voice.State);
        Assert.Equal(26L * 1024 * 1024, voice.DisplaySizeBytes);
        Assert.True(voice.HasAnyUpdate);
        Assert.Contains("Update", voice.StatusText, StringComparison.OrdinalIgnoreCase);

        await voice.UpdateCommand.ExecuteAsync(null);
        Assert.Equal([AssetPackageIds.TtsOpenJtalkDic], manager.InstalledPackageCalls);
        Assert.Equal(AssetPackageState.Installed, voice.State);

        await voice.UninstallCommand.ExecuteAsync(null);
        Assert.Equal(AssetPackageIds.VoicePackPackageIds, manager.UninstalledPackageCalls);
        Assert.Equal(AssetPackageState.NotInstalled, voice.State);
    }

    [Fact]
    public async Task Mixed_upgrade_and_update_states_complete_all_pending_members_in_one_action()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);

        // Mixed Core state: one UpgradeRequired + one UpdateAvailable.
        const long pitchBytes = 31L * 1024 * 1024;
        const long jmdictBytes = 44L * 1024 * 1024;
        manager.SetStatus(
            AssetPackageIds.PitchAccentDict,
            AssetPackageState.UpgradeRequired,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.PitchAccentDict, "1.0.0", 20L * 1024 * 1024, formatVersion: 0),
            FakeAssetPackageManager.MakeRelease("2.0.0", pitchBytes, formatVersion: 1));
        manager.SetStatus(
            AssetPackageIds.Jmdict,
            AssetPackageState.UpdateAvailable,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.Jmdict, "3.6.2", 42L * 1024 * 1024, formatVersion: 1),
            FakeAssetPackageManager.MakeRelease("3.7.0", jmdictBytes, formatVersion: 1));

        // Mixed Voice Pack state: tts-openjtalk-dic UpgradeRequired + tts-voicevox-nemo UpdateAvailable.
        const long dicBytes = 28L * 1024 * 1024;
        const long vvmBytes = 120L * 1024 * 1024;
        manager.SetStatus(
            AssetPackageIds.TtsOpenJtalkDic,
            AssetPackageState.UpgradeRequired,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.TtsOpenJtalkDic, "1.11.1", 25L * 1024 * 1024, formatVersion: 0),
            FakeAssetPackageManager.MakeRelease("1.11.2", dicBytes, formatVersion: 1));
        manager.SetStatus(
            AssetPackageIds.TtsVoicevoxNemo,
            AssetPackageState.UpdateAvailable,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.TtsVoicevoxNemo, "0.18.0", 115L * 1024 * 1024, formatVersion: 1),
            FakeAssetPackageManager.MakeRelease("0.19.0", vvmBytes, formatVersion: 1));

        using var vm = ViewModelDependencies.Assets(manager: manager);
        Assert.Equal(AssetPackageState.UpgradeRequired, vm.CoreState);
        Assert.Equal(pitchBytes + jmdictBytes, vm.CoreDownloadBytes);

        await vm.InstallOrUpdateCoreCommand.ExecuteAsync(null);
        Assert.Equal(AssetPackageState.Installed, vm.CoreState);
        Assert.Equal(AssetPackageState.Installed, manager.GetStatus(AssetPackageIds.PitchAccentDict).State);
        Assert.Equal(AssetPackageState.Installed, manager.GetStatus(AssetPackageIds.Jmdict).State);

        var voice = vm.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);
        Assert.Equal(AssetPackageState.UpgradeRequired, voice.State);
        Assert.Equal(dicBytes + vvmBytes, voice.DisplaySizeBytes);

        await voice.UpdateCommand.ExecuteAsync(null);
        Assert.Equal(AssetPackageIds.VoicePackPackageIds, manager.InstalledPackageCalls);
        Assert.Equal(AssetPackageState.Installed, voice.State);
        Assert.Equal(AssetPackageState.Installed, manager.GetStatus(AssetPackageIds.TtsOpenJtalkDic).State);
        Assert.Equal(AssetPackageState.Installed, manager.GetStatus(AssetPackageIds.TtsVoicevoxNemo).State);
    }

    [Fact]
    public async Task Multi_member_progress_does_not_spike_when_first_member_has_unknown_size()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        manager.SetStatus(
            AssetPackageIds.TtsOpenJtalkDic,
            AssetPackageState.NotInstalled,
            installed: null,
            FakeAssetPackageManager.MakeRelease("1.11.1", sizeBytes: 0));
        manager.SetStatus(
            AssetPackageIds.TtsVoicevoxNemo,
            AssetPackageState.NotInstalled,
            installed: null,
            FakeAssetPackageManager.MakeRelease("0.18.0", sizeBytes: 100));

        double observedProgress = -1;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SetInstallHandler(AssetPackageIds.TtsOpenJtalkDic, async (id, progress, ct) =>
        {
            progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Downloading, 5000, null));
            entered.SetResult();
            await release.Task.WaitAsync(ct);
            await manager.CommitReleaseAsync(id, manager.GetStatus(id).LatestCompatibleRelease!);
        });

        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var vm = ViewModelDependencies.Assets(localizer, manager);
        var voice = vm.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);

        var installTask = voice.InstallCommand.ExecuteAsync(null);
        await entered.Task;
        observedProgress = voice.InstallProgress;
        var observedDetail = voice.ProgressDetail;
        release.SetResult();
        await installTask;

        Assert.Equal(0.0, observedProgress);
        Assert.Equal(localizer.Get(ResourceKeys.Assets_StageDownloading), observedDetail);
        Assert.DoesNotContain("/", observedDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("MiB", observedDetail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("5000", observedDetail, StringComparison.Ordinal);
        Assert.Equal(AssetPackageState.Installed, voice.State);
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
        manager.SetInstallHandler(AssetPackageIds.TtsOpenJtalkDic, async (id, _, ct) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ct);
        });

        var settings = new InMemorySettings();
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var assets = ViewModelDependencies.Assets(localizer, manager);
        var needsAssets = true;
        using var llm = ViewModelDependencies.Llm(settings, new DesktopPresentationFixture.EmptyCatalog(), localizer);
        using var onboarding = new OnboardingViewModel(
            settings,
            localizer,
            () => new OnboardingReadiness(DictionaryReady: true, ModelReady: false, AssetsRequireDownload: needsAssets),
            _ => Task.CompletedTask,
            () => Task.CompletedTask,
            static () => { },
            assets,
            () => llm.IsLlmEnabled = false,
            llm);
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
        manager.SetInstallHandler(AssetPackageIds.TtsOpenJtalkDic, async (id, _, ct) =>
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
    public async Task Attached_ocr_and_speech_settings_forward_full_lifecycle_state_and_commands()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        manager.SetStatus(
            AssetPackageIds.OcrVerticalNdlocr,
            AssetPackageState.UpdateAvailable,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.OcrVerticalNdlocr, "2.0.0", 70L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("2.1.0", 75L * 1024 * 1024));
        manager.SetStatus(
            AssetPackageIds.TtsOpenJtalkDic,
            AssetPackageState.Installed,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.TtsOpenJtalkDic, "1.11.1", 25L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("1.11.1", 25L * 1024 * 1024));
        manager.SetStatus(
            AssetPackageIds.TtsVoicevoxNemo,
            AssetPackageState.UpdateAvailable,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.TtsVoicevoxNemo, "0.18.0", 115L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("0.19.0", 120L * 1024 * 1024));

        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        var settings = new InMemorySettings();
        using var assets = ViewModelDependencies.Assets(localizer, manager);
        using var ocr = ViewModelDependencies.Ocr(settings, localizer);
        using var speech = ViewModelDependencies.Speech(settings, localizer);
        var ocrItem = assets.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.OcrVerticalNdlocr);
        var voiceItem = assets.OptionalPackages.Single(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);
        ocr.AttachAssetPackage(ocrItem);
        speech.AttachAssetPackage(voiceItem);

        Assert.True(ocr.ShowUpdateButton);
        Assert.True(ocr.ShowUninstallButton);
        Assert.False(ocr.ShowCancelButton);
        Assert.Equal(ocrItem.StatusText, ocr.ModelStatus);
        Assert.Equal(localizer.Get(ResourceKeys.Assets_StateUpdateAvailable), ocr.ModelStatus);
        Assert.DoesNotContain("2.0.0", ocr.ModelStatus, StringComparison.Ordinal);

        Assert.True(speech.ShowUpdateButton);
        Assert.True(speech.ShowUninstallButton);
        Assert.False(speech.ShowCancelButton);
        Assert.Equal(voiceItem.StatusText, speech.VoicePackStatus);
        Assert.Equal(localizer.Get(ResourceKeys.Assets_StateUpdateAvailable), speech.VoicePackStatus);
        Assert.DoesNotContain("0.18.0", speech.VoicePackStatus, StringComparison.Ordinal);

        // Cancel & error forwarding on OCR card.
        var ocrStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SetInstallHandler(AssetPackageIds.OcrVerticalNdlocr, async (_, _, ct) =>
        {
            ocrStarted.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });
        var pendingOcrUpdate = ocr.UpdateVerticalModelCommand.ExecuteAsync(null);
        await ocrStarted.Task;
        Assert.True(ocr.ShowCancelButton);
        ocr.CancelVerticalModelInstallCommand.Execute(null);
        await pendingOcrUpdate;
        Assert.False(ocr.ShowCancelButton);
        Assert.True(ocr.HasError);
        Assert.Equal(ocrItem.Error, ocr.ErrorText);
        Assert.Equal(ocrItem.StatusText, ocr.ModelStatus);

        // Update & uninstall forwarding on Speech card (only outdated member updated; both uninstalled).
        manager.InstalledPackageCalls.Clear();
        await speech.UpdateVoicePackCommand.ExecuteAsync(null);
        Assert.Equal([AssetPackageIds.TtsVoicevoxNemo], manager.InstalledPackageCalls);
        Assert.False(speech.ShowUpdateButton);
        Assert.True(speech.ShowUninstallButton);
        Assert.Equal(voiceItem.StatusText, speech.VoicePackStatus);

        // Cancel & error forwarding on Speech card during uninstall/update.
        var voiceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SetStatus(
            AssetPackageIds.TtsVoicevoxNemo,
            AssetPackageState.UpdateAvailable,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.TtsVoicevoxNemo, "0.19.0", 120L * 1024 * 1024),
            FakeAssetPackageManager.MakeRelease("0.20.0", 122L * 1024 * 1024));
        manager.SetInstallHandler(AssetPackageIds.TtsVoicevoxNemo, async (_, _, ct) =>
        {
            voiceStarted.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });
        assets.RefreshStatuses();
        var pendingVoiceUpdate = speech.UpdateVoicePackCommand.ExecuteAsync(null);
        await voiceStarted.Task;
        Assert.True(speech.ShowCancelButton);
        speech.CancelVoicePackInstallCommand.Execute(null);
        await pendingVoiceUpdate;
        Assert.True(speech.HasError);
        Assert.Equal(voiceItem.Error, speech.ErrorText);

        await speech.UninstallVoicePackCommand.ExecuteAsync(null);
        Assert.Equal(AssetPackageIds.VoicePackPackageIds, manager.UninstalledPackageCalls);
        Assert.False(speech.IsVoicePackAvailable);
        Assert.True(speech.ShowInstallButton);
    }

    [Fact]
    public async Task Errors_relocalize_when_culture_changes_and_mid_bundle_completed_shows_preparing()
    {
        var manager = new FakeAssetPackageManager(coreInstalled: false);
        var midEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var midRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.InstallCoreBundleHandler = async (progress, ct) =>
        {
            progress?.Report(new CoreBundleInstallProgress(1, 7, AssetPackageIds.UniDic, AssetInstallStage.Completed, 260, 425));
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
