namespace KotobaSenpai.Core.Assets;

/// <summary>Port for deep-linking UI navigation directly to a specific asset settings section.</summary>
public interface IAssetSettingsNavigator
{
    void NavigateTo(SettingsSection section);
}
