using System.IO;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Platform.Windows.Assets;

namespace KotobaSenpai.Platform.Windows.Speech;

/// <summary>Pinned VOICEVOX Nemo TTS asset metadata and runtime directory resolution.</summary>
public static class VoicevoxAssetPaths
{
    public const string EnvironmentVariableName = "KOTOBA_TTS_MODEL_DIR";

    public const string CoreDllFileName = "voicevox_core.dll";
    public const string OnnxRuntimeDllFileName = "voicevox_onnxruntime.dll";
    public const string NemoVvmFileName = "n0.vvm";
    public const string OpenJtalkDicDirectoryName = "open_jtalk_dic_utf_8-1.11";
    public const string OpenJtalkSentinelFileName = "sys.dic";
    public const string OnnxRuntimeTermsFileName = "VOICEVOX-ONNXRUNTIME-TERMS.txt";

    public const string VoicevoxCoreVersion = "0.17.2";
    public const string VoicevoxCoreUrl =
        "https://github.com/VOICEVOX/voicevox_core/releases/download/0.17.2/voicevox_core-windows-x64-0.17.2.zip";
    public const string VoicevoxCoreSha256 =
        "FE33B890777470B367584E80A6D65D227FA94ADCD7FCCFD8AFDC2966AD24BC14";

    public const string VoicevoxOnnxRuntimeVersion = "1.23.2";
    public const string VoicevoxOnnxRuntimeUrl =
        "https://github.com/VOICEVOX/onnxruntime-builder/releases/download/voicevox_onnxruntime-1.23.2/voicevox_onnxruntime-win-x64-1.23.2.tgz";
    public const string VoicevoxOnnxRuntimeSha256 =
        "1BF9635D1C0FFD4E7345E0F628CECBABDE65782C73C5051D52A52E7EDF7CE11C";

    public const string OpenJtalkDicVersion = "1.11.1";
    public const string OpenJtalkDicUrl =
        "https://github.com/r9y9/open_jtalk/releases/download/v1.11.1/open_jtalk_dic_utf_8-1.11.tar.gz";
    public const string OpenJtalkDicSha256 =
        "FE6BA0E43542CEF98339ABDFFD903E062008EA170B04E7E2A35DA805902F382A";

    public const string NemoVvmVersion = "0.18.0";
    public const string NemoVvmUrl =
        "https://github.com/VOICEVOX/voicevox_vvm/releases/download/0.18.0/n0.vvm";
    public const string NemoVvmSha256 =
        "F9793559A0ECAD1622C15E68674860D7D00CE2736CF02B3F46B083E989C74EC7";

    public static string BundledDirectory => Path.Combine(AppContext.BaseDirectory, "Models", "tts");

    public static string UserInstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KotobaSenpai",
        "tts");

    public static bool HasNativeRuntimeAssets(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return false;

        return File.Exists(Path.Combine(directory, CoreDllFileName))
            && File.Exists(Path.Combine(directory, OnnxRuntimeDllFileName));
    }

    public static bool HasVoiceModelAsset(string? directory)
        => !string.IsNullOrWhiteSpace(directory)
            && Directory.Exists(directory)
            && File.Exists(Path.Combine(directory, NemoVvmFileName));

    public static bool HasOpenJtalkDicAsset(string? directory)
        => !string.IsNullOrWhiteSpace(directory)
            && Directory.Exists(directory)
            && File.Exists(Path.Combine(directory, OpenJtalkDicDirectoryName, OpenJtalkSentinelFileName));

    public static bool HasVoiceDataAssets(string? directory)
        => HasVoiceModelAsset(directory) && HasOpenJtalkDicAsset(directory);

    public static bool HasRequiredAssets(string? directory)
        => HasNativeRuntimeAssets(directory) && HasVoiceDataAssets(directory);

    public static bool TryResolveNativeRuntimeDirectory(string? explicitDirectory, out string resolvedDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            var full = Path.GetFullPath(explicitDirectory);
            if (HasNativeRuntimeAssets(full))
            {
                resolvedDirectory = full;
                return true;
            }
            resolvedDirectory = string.Empty;
            return false;
        }

        var env = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (!string.IsNullOrWhiteSpace(env))
        {
            var fullEnv = Path.GetFullPath(env);
            if (HasNativeRuntimeAssets(fullEnv))
            {
                resolvedDirectory = fullEnv;
                return true;
            }
        }

        if (HasNativeRuntimeAssets(BundledDirectory))
        {
            resolvedDirectory = BundledDirectory;
            return true;
        }

        if (HasNativeRuntimeAssets(UserInstallDirectory))
        {
            resolvedDirectory = UserInstallDirectory;
            return true;
        }

        resolvedDirectory = string.Empty;
        return false;
    }

    public static bool TryResolveVoiceModelDirectory(
        string? explicitDirectory,
        out string resolvedDirectory,
        IAssetPackageStore? store = null)
        => TryResolveSingleVoicePackageDirectory(
            explicitDirectory,
            AssetPackageIds.TtsVoicevoxNemo,
            HasVoiceModelAsset,
            store,
            BundledDirectory,
            UserInstallDirectory,
            out resolvedDirectory);

    internal static bool TryResolveVoiceModelDirectory(
        string? explicitDirectory,
        out string resolvedDirectory,
        IAssetPackageStore? store,
        string bundledDirectory,
        string userInstallDirectory)
        => TryResolveSingleVoicePackageDirectory(
            explicitDirectory,
            AssetPackageIds.TtsVoicevoxNemo,
            HasVoiceModelAsset,
            store,
            bundledDirectory,
            userInstallDirectory,
            out resolvedDirectory);

    public static bool TryResolveOpenJtalkDirectory(
        string? explicitDirectory,
        out string resolvedDirectory,
        IAssetPackageStore? store = null)
        => TryResolveSingleVoicePackageDirectory(
            explicitDirectory,
            AssetPackageIds.TtsOpenJtalkDic,
            HasOpenJtalkDicAsset,
            store,
            BundledDirectory,
            UserInstallDirectory,
            out resolvedDirectory);

    internal static bool TryResolveOpenJtalkDirectory(
        string? explicitDirectory,
        out string resolvedDirectory,
        IAssetPackageStore? store,
        string bundledDirectory,
        string userInstallDirectory)
        => TryResolveSingleVoicePackageDirectory(
            explicitDirectory,
            AssetPackageIds.TtsOpenJtalkDic,
            HasOpenJtalkDicAsset,
            store,
            bundledDirectory,
            userInstallDirectory,
            out resolvedDirectory);

    private static bool TryResolveSingleVoicePackageDirectory(
        string? explicitDirectory,
        string packageId,
        Func<string?, bool> validator,
        IAssetPackageStore? store,
        string bundledDirectory,
        string userInstallDirectory,
        out string resolvedDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            var full = Path.GetFullPath(explicitDirectory);
            if (validator(full))
            {
                resolvedDirectory = full;
                return true;
            }
            resolvedDirectory = string.Empty;
            return false;
        }

        var env = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (!string.IsNullOrWhiteSpace(env))
        {
            var fullEnv = Path.GetFullPath(env);
            if (validator(fullEnv))
            {
                resolvedDirectory = fullEnv;
                return true;
            }
        }

        var fromStore = AssetPathResolution.ResolveCompatiblePackageDirectory(
            store,
            packageId,
            dir => validator(dir));
        if (fromStore is not null)
        {
            resolvedDirectory = fromStore;
            return true;
        }

        // Once managed via migration or explicitly uninstalled, never fall back to stale legacy directories.
        if (store is not null
            && (store.HasBeenMigrated(packageId) || store.IsUninstalled(packageId)))
        {
            resolvedDirectory = string.Empty;
            return false;
        }

        if (validator(bundledDirectory))
        {
            resolvedDirectory = bundledDirectory;
            return true;
        }

        if (validator(userInstallDirectory))
        {
            resolvedDirectory = userInstallDirectory;
            return true;
        }

        resolvedDirectory = string.Empty;
        return false;
    }

    public static bool TryResolveSplitDirectories(
        string? explicitDirectory,
        IAssetPackageStore? store,
        out string nativeDllDirectory,
        out string voiceModelDirectory,
        out string openJtalkDirectory)
    {
        if (TryResolveNativeRuntimeDirectory(explicitDirectory, out nativeDllDirectory)
            && TryResolveVoiceModelDirectory(explicitDirectory, out voiceModelDirectory, store)
            && TryResolveOpenJtalkDirectory(explicitDirectory, out openJtalkDirectory, store))
        {
            return true;
        }

        nativeDllDirectory = string.Empty;
        voiceModelDirectory = string.Empty;
        openJtalkDirectory = string.Empty;
        return false;
    }

    public static bool TryResolveAvailableDirectory(string? explicitDirectory, out string resolvedDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            var full = Path.GetFullPath(explicitDirectory);
            if (HasRequiredAssets(full))
            {
                resolvedDirectory = full;
                return true;
            }
            resolvedDirectory = string.Empty;
            return false;
        }

        var env = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (!string.IsNullOrWhiteSpace(env))
        {
            var fullEnv = Path.GetFullPath(env);
            if (HasRequiredAssets(fullEnv))
            {
                resolvedDirectory = fullEnv;
                return true;
            }
        }

        if (HasRequiredAssets(BundledDirectory))
        {
            resolvedDirectory = BundledDirectory;
            return true;
        }

        if (HasRequiredAssets(UserInstallDirectory))
        {
            resolvedDirectory = UserInstallDirectory;
            return true;
        }

        resolvedDirectory = string.Empty;
        return false;
    }
}
