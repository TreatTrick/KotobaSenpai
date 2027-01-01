using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.App.Onboarding;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.App.ViewModels;

public sealed record OnboardingProgressItem(string Label, string Marker, bool IsCurrent, bool HasPrevious, bool HasNext);

/// <summary>Adapts the onboarding state machine to commands and localized presentation properties.</summary>
public sealed partial class OnboardingViewModel : ObservableObject, IDisposable
{
    public const string StateKey = OnboardingStateMachine.CheckpointKey;
    private readonly IStringLocalizer _localizer;
    private readonly OnboardingStateMachine _flow;
    private readonly AssetManagementViewModel _assets;
    private readonly Func<OnboardingReadiness> _readiness;
    private readonly LlmSettingsViewModel? _llm;
    private OnboardingStep _presentedStep;

    public OnboardingViewModel(ISettingsService settings, IStringLocalizer localizer,
        Func<OnboardingReadiness> readiness, Func<CancellationToken, Task> prepare, Func<Task> start,
        Action refreshTarget, AssetManagementViewModel assets, Action skipModel, LlmSettingsViewModel llm)
    {
        _localizer = localizer;
        _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        _llm = llm ?? throw new ArgumentNullException(nameof(llm));
        _flow = new(settings, readiness, prepare, start, refreshTarget ?? throw new ArgumentNullException(nameof(refreshTarget)),
            skipModel ?? throw new ArgumentNullException(nameof(skipModel)));
        _flow.Changed += NotifyPresentation;
        _localizer.CultureChanged += OnCultureChanged;
        _assets.PropertyChanged += OnAssetsPropertyChanged;
        _llm.PropertyChanged += OnLlmPropertyChanged;
    }

    public AssetManagementViewModel Assets => _assets;
    public OnboardingState State => _flow.State;
    public OnboardingStep Step => State.Step;
    public bool IsBusy => _flow.IsBusy || _assets.IsOnboardingSetupRunning || _assets.IsAnyOptionalInstalling;
    public bool IsMain => _flow.IsMain;
    public bool IsGuideVisible => _flow.IsGuideVisible;
    public bool IsAssetsSetupVisible => _flow.IsAssetsSetupVisible;
    public bool ShowStandardPreparation => !IsGuideVisible && !IsAssetsSetupVisible;
    public bool ShowAssetDownloadAction => IsAssetsSetupVisible && !_assets.IsCoreReady && !_assets.IsOnboardingSetupRunning && !_assets.IsCoreInstalling && !_assets.IsAnyOptionalInstalling;
    public bool ShowAssetContinueAction => IsAssetsSetupVisible && _assets.IsCoreReady && !_assets.IsOnboardingSetupRunning && !_assets.IsCoreInstalling && !_assets.IsAnyOptionalInstalling;
    public bool ShowAssetCancelAction => IsAssetsSetupVisible && (_assets.IsOnboardingSetupRunning || _assets.IsCoreInstalling || _assets.IsAnyOptionalInstalling);
    public bool ShowOptionalPackages => IsAssetsSetupVisible && _assets.OptionalPackages.Any(item => item.ShowOnboardingOption);
    public bool ShowBack => IsGuideVisible && Step is (OnboardingStep.Window or OnboardingStep.Ready);
    public bool ShowSkipModel => _flow.CanHandle(OnboardingAction.SkipModel);
    public bool ShowRetry => State.Phase is OnboardingPhase.PreparationFailed or OnboardingPhase.RepairFailed;
    public string ReadyModelSummary => !_readiness().LlmEnabled || (_llm is not null && !_llm.IsLlmEnabled)
        ? _localizer.Get(ResourceKeys.Onboarding_ReadyLocalMode)
        : !string.IsNullOrWhiteSpace(_llm?.Model)
            ? _llm!.Model
            : _localizer.Get(ResourceKeys.Onboarding_ReadyLocalMode);
    public bool IsPreparingRuntime => _flow.IsPreparingRuntime;
    public bool IsPreparingDictionary => _flow.IsPreparingDictionary;
    public bool HasError => State.ErrorKey is not null;
    public string Error => State.ErrorKey is null ? string.Empty : _localizer.Get(State.ErrorKey);
    public string AssetsHeroTitle => _localizer.Get(_assets.NeedsCoreUpgrade ? ResourceKeys.Assets_OnboardingUpgradeTitle : ResourceKeys.Assets_OnboardingTitle);
    public string AssetsDescription => _localizer.Get(_assets.NeedsCoreUpgrade ? ResourceKeys.Assets_OnboardingUpgradeDescription : ResourceKeys.Assets_OnboardingDescription);
    public string AssetsPrimaryActionText => _assets.OnboardingPrimaryButtonText;
    public string HeroTitle => IsAssetsSetupVisible
        ? AssetsHeroTitle
        : _localizer.Get(IsGuideVisible ? "Onboarding_Hero" + ((int)Step + 1) : "Onboarding_Preparing");
    public string Description => IsAssetsSetupVisible
        ? AssetsDescription
        : _localizer.Get(IsGuideVisible ? "Onboarding_Description" + ((int)Step + 1) : "Onboarding_PreparingDescription");
    public string ProgressText => _localizer.Get("Onboarding_Progress", (int)Step + 1, 3);
    public string PrimaryActionText => _localizer.Get(Step == OnboardingStep.Ready ? "Onboarding_Start" : "Onboarding_Next");
    public IReadOnlyList<OnboardingProgressItem> Progress => Enumerable.Range(0, 3)
        .Select(index => new OnboardingProgressItem(_localizer.Get("Onboarding_Step" + (index + 1)),
            (int)Step > index ? "✓" : (index + 1).ToString(CultureInfo.InvariantCulture), (int)Step == index,
            index > 0, index < 2)).ToArray();

    private bool CanInitialize() => _flow.CanInitialize;
    [RelayCommand(CanExecute = nameof(CanInitialize))]
    private Task InitializeAsync(CancellationToken cancellationToken) => _flow.InitializeAsync(cancellationToken);

    private bool CanDownloadAssets() => IsAssetsSetupVisible && !_assets.IsOnboardingSetupRunning && !_assets.IsCoreInstalling;
    [RelayCommand(CanExecute = nameof(CanDownloadAssets))]
    private async Task DownloadAssetsAsync(CancellationToken cancellationToken)
    {
        var allOk = await _assets.InstallSelectedForOnboardingAsync(cancellationToken);
        if (State.Phase == OnboardingPhase.Closed)
            return;
        if (_assets.IsCoreReady && allOk)
            await _flow.InitializeAsync(cancellationToken);
        else
            NotifyPresentation();
    }

    private bool CanContinueAfterAssets() => IsAssetsSetupVisible && _assets.IsCoreReady && !_assets.IsOnboardingSetupRunning && !_assets.IsCoreInstalling;
    [RelayCommand(CanExecute = nameof(CanContinueAfterAssets))]
    private Task ContinueAfterAssetsAsync(CancellationToken cancellationToken) => _flow.InitializeAsync(cancellationToken);

    [RelayCommand]
    private void CancelAssetDownload() => _assets.CancelAllActiveInstalls();

    private bool CanNext() => _flow.CanHandle(OnboardingAction.Next);
    [RelayCommand(CanExecute = nameof(CanNext))]
    private Task NextAsync() => _flow.NextAsync();
    private bool CanBack() => _flow.CanHandle(OnboardingAction.Back);
    [RelayCommand(CanExecute = nameof(CanBack))]
    private void Back() => _flow.Back();
    private bool CanSkipModel() => _flow.CanHandle(OnboardingAction.SkipModel);
    [RelayCommand(CanExecute = nameof(CanSkipModel))]
    private void SkipModel() => _flow.SkipModel();
    public void Refresh() => _flow.Refresh();

    private void OnLlmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LlmSettingsViewModel.IsLlmEnabled) or nameof(LlmSettingsViewModel.Model))
            NotifyPresentation();
    }

    private void OnAssetsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AssetManagementViewModel.IsCoreReady)
            or nameof(AssetManagementViewModel.NeedsCoreUpgrade)
            or nameof(AssetManagementViewModel.IsCoreInstalling)
            or nameof(AssetManagementViewModel.IsAnyOptionalInstalling)
            or nameof(AssetManagementViewModel.IsOnboardingSetupRunning)
            or nameof(AssetManagementViewModel.OnboardingPrimaryButtonText)
            or nameof(AssetManagementViewModel.CoreState)
            or nameof(AssetManagementViewModel.HasAnyUpdates))
        {
            NotifyPresentation();
        }
    }

    private void NotifyPresentation()
    {
        foreach (var name in new[] { nameof(State), nameof(IsBusy), nameof(IsMain), nameof(IsGuideVisible),
            nameof(IsAssetsSetupVisible), nameof(ShowStandardPreparation),
            nameof(ShowAssetDownloadAction), nameof(ShowAssetContinueAction), nameof(ShowAssetCancelAction),
            nameof(ShowOptionalPackages), nameof(AssetsHeroTitle), nameof(AssetsDescription), nameof(AssetsPrimaryActionText),
            nameof(ShowBack), nameof(ShowSkipModel), nameof(ShowRetry), nameof(ReadyModelSummary),
            nameof(IsPreparingRuntime), nameof(IsPreparingDictionary), nameof(HasError), nameof(Error),
            nameof(HeroTitle), nameof(Description), nameof(ProgressText), nameof(PrimaryActionText), nameof(Progress) })
            OnPropertyChanged(name);
        if (_presentedStep != Step)
        {
            _presentedStep = Step;
            OnPropertyChanged(nameof(Step));
        }
        InitializeCommand.NotifyCanExecuteChanged();
        DownloadAssetsCommand.NotifyCanExecuteChanged();
        ContinueAfterAssetsCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        SkipModelCommand.NotifyCanExecuteChanged();
    }

    private void OnCultureChanged(object? sender, EventArgs e) => NotifyPresentation();
    public void Dispose()
    {
        if (State.Phase == OnboardingPhase.Closed) return;
        _localizer.CultureChanged -= OnCultureChanged;
        _assets.PropertyChanged -= OnAssetsPropertyChanged;
        if (_llm is not null)
            _llm.PropertyChanged -= OnLlmPropertyChanged;
        _flow.Changed -= NotifyPresentation;
        _assets.CancelAllActiveInstalls();
        InitializeCommand.Cancel();
        DownloadAssetsCommand.Cancel();
        ContinueAfterAssetsCommand.Cancel();
        _flow.Dispose();
    }
}
