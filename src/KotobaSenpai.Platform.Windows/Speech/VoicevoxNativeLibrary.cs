using System.IO;
using System.Runtime.InteropServices;

namespace KotobaSenpai.Platform.Windows.Speech;

internal interface IVoicevoxNativeSession : IDisposable
{
    byte[] SynthesizeFromKana(string kana, uint styleId, bool enableInterrogativeUpspeak);
}

/// <summary>
/// Dynamic loader and minimal safe wrapper around the official <c>voicevox_core 0.17.2</c> C API.
/// Uses <c>voicevox_synthesizer_tts_from_kana</c> so OpenJTalk never overrides KotobaSenpai's prosody.
/// </summary>
internal sealed class VoicevoxNativeLibrary : IVoicevoxNativeSession
{
    private const int VoicevoxResultOk = 0;
    private const int VoicevoxAccelerationModeCpu = 1;
    private const int VoicevoxOnExistingReload = 1;

    private readonly nint _libraryHandle;
    private nint _openJtalk;
    private nint _synthesizer;
    private nint _voiceModel;
    private bool _disposed;

    private readonly MakeDefaultLoadOnnxruntimeOptionsFn _makeDefaultLoadOnnxruntimeOptions;
    private readonly OnnxruntimeLoadOnceFn _onnxruntimeLoadOnce;
    private readonly OpenJtalkRcNewFn _openJtalkRcNew;
    private readonly OpenJtalkRcDeleteFn _openJtalkRcDelete;
    private readonly MakeDefaultInitializeOptionsFn _makeDefaultInitializeOptions;
    private readonly SynthesizerNewFn _synthesizerNew;
    private readonly SynthesizerDeleteFn _synthesizerDelete;
    private readonly VoiceModelFileOpenFn _voiceModelFileOpen;
    private readonly VoiceModelFileDeleteFn _voiceModelFileDelete;
    private readonly MakeDefaultLoadVoiceModelOptionsFn _makeDefaultLoadVoiceModelOptions;
    private readonly SynthesizerLoadVoiceModelFn _synthesizerLoadVoiceModel;
    private readonly MakeDefaultTtsOptionsFn _makeDefaultTtsOptions;
    private readonly SynthesizerTtsFromKanaFn _synthesizerTtsFromKana;
    private readonly BytesFreeFn _bytesFree;
    private readonly ErrorResultToMessageFn _errorResultToMessage;

    private VoicevoxNativeLibrary(string nativeDllDirectory, string voiceModelDirectory, string openJtalkRootDirectory)
    {
        var corePath = Path.Combine(nativeDllDirectory, VoicevoxAssetPaths.CoreDllFileName);
        var ortPath = Path.Combine(nativeDllDirectory, VoicevoxAssetPaths.OnnxRuntimeDllFileName);
        var dicDir = Path.Combine(openJtalkRootDirectory, VoicevoxAssetPaths.OpenJtalkDicDirectoryName);
        var vvmPath = Path.Combine(voiceModelDirectory, VoicevoxAssetPaths.NemoVvmFileName);

        _libraryHandle = NativeLibrary.Load(corePath);
        try
        {
            _makeDefaultLoadOnnxruntimeOptions = GetExport<MakeDefaultLoadOnnxruntimeOptionsFn>("voicevox_make_default_load_onnxruntime_options");
            _onnxruntimeLoadOnce = GetExport<OnnxruntimeLoadOnceFn>("voicevox_onnxruntime_load_once");
            _openJtalkRcNew = GetExport<OpenJtalkRcNewFn>("voicevox_open_jtalk_rc_new");
            _openJtalkRcDelete = GetExport<OpenJtalkRcDeleteFn>("voicevox_open_jtalk_rc_delete");
            _makeDefaultInitializeOptions = GetExport<MakeDefaultInitializeOptionsFn>("voicevox_make_default_initialize_options");
            _synthesizerNew = GetExport<SynthesizerNewFn>("voicevox_synthesizer_new");
            _synthesizerDelete = GetExport<SynthesizerDeleteFn>("voicevox_synthesizer_delete");
            _voiceModelFileOpen = GetExport<VoiceModelFileOpenFn>("voicevox_voice_model_file_open");
            _voiceModelFileDelete = GetExport<VoiceModelFileDeleteFn>("voicevox_voice_model_file_delete");
            _makeDefaultLoadVoiceModelOptions = GetExport<MakeDefaultLoadVoiceModelOptionsFn>("voicevox_make_default_load_voice_model_options");
            _synthesizerLoadVoiceModel = GetExport<SynthesizerLoadVoiceModelFn>("voicevox_synthesizer_load_voice_model");
            _makeDefaultTtsOptions = GetExport<MakeDefaultTtsOptionsFn>("voicevox_make_default_tts_options");
            _synthesizerTtsFromKana = GetExport<SynthesizerTtsFromKanaFn>("voicevox_synthesizer_tts_from_kana");
            _bytesFree = GetExport<BytesFreeFn>("voicevox_bytes_free");
            _errorResultToMessage = GetExport<ErrorResultToMessageFn>("voicevox_error_result_to_message");

            var ortOptions = _makeDefaultLoadOnnxruntimeOptions();
            var ortPathUtf8 = Marshal.StringToCoTaskMemUTF8(ortPath);
            nint ortHandle;
            try
            {
                ortOptions.Filename = ortPathUtf8;
                ThrowIfFailed(_onnxruntimeLoadOnce(ortOptions, out ortHandle), "voicevox_onnxruntime_load_once");
            }
            finally
            {
                Marshal.FreeCoTaskMem(ortPathUtf8);
            }

            var dicPathUtf8 = Marshal.StringToCoTaskMemUTF8(dicDir);
            try
            {
                ThrowIfFailed(_openJtalkRcNew(dicPathUtf8, out _openJtalk), "voicevox_open_jtalk_rc_new");
            }
            finally
            {
                Marshal.FreeCoTaskMem(dicPathUtf8);
            }

            var initOptions = _makeDefaultInitializeOptions();
            initOptions.AccelerationMode = VoicevoxAccelerationModeCpu;
            initOptions.CpuNumThreads = 0;
            ThrowIfFailed(_synthesizerNew(ortHandle, _openJtalk, initOptions, out _synthesizer), "voicevox_synthesizer_new");

            var vvmPathUtf8 = Marshal.StringToCoTaskMemUTF8(vvmPath);
            try
            {
                ThrowIfFailed(_voiceModelFileOpen(vvmPathUtf8, out _voiceModel), "voicevox_voice_model_file_open");
            }
            finally
            {
                Marshal.FreeCoTaskMem(vvmPathUtf8);
            }

            var loadOptions = _makeDefaultLoadVoiceModelOptions();
            loadOptions.OnExisting = VoicevoxOnExistingReload;
            ThrowIfFailed(_synthesizerLoadVoiceModel(_synthesizer, _voiceModel, loadOptions), "voicevox_synthesizer_load_voice_model");
        }
        catch
        {
            DisposeNativeResources();
            throw;
        }
    }

    public static VoicevoxNativeLibrary Load(string nativeDllDirectory, string voiceModelDirectory, string openJtalkRootDirectory)
        => new(nativeDllDirectory, voiceModelDirectory, openJtalkRootDirectory);

    public byte[] SynthesizeFromKana(string kana, uint styleId, bool enableInterrogativeUpspeak = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(kana);

        var kanaUtf8 = Marshal.StringToCoTaskMemUTF8(kana);
        var wavPtr = nint.Zero;
        try
        {
            var options = _makeDefaultTtsOptions();
            options.EnableInterrogativeUpspeak = enableInterrogativeUpspeak ? (byte)1 : (byte)0;
            ThrowIfFailed(
                _synthesizerTtsFromKana(_synthesizer, kanaUtf8, styleId, options, out var wavLength, out wavPtr),
                "voicevox_synthesizer_tts_from_kana");

            if (wavPtr == nint.Zero || wavLength == 0)
                return [];

            var length = checked((int)wavLength);
            var managed = new byte[length];
            Marshal.Copy(wavPtr, managed, 0, length);
            return managed;
        }
        finally
        {
            if (wavPtr != nint.Zero)
                _bytesFree(wavPtr);
            Marshal.FreeCoTaskMem(kanaUtf8);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DisposeNativeResources();
    }

    private void DisposeNativeResources()
    {
        if (_voiceModel != nint.Zero)
        {
            _voiceModelFileDelete?.Invoke(_voiceModel);
            _voiceModel = nint.Zero;
        }
        if (_synthesizer != nint.Zero)
        {
            _synthesizerDelete?.Invoke(_synthesizer);
            _synthesizer = nint.Zero;
        }
        if (_openJtalk != nint.Zero)
        {
            _openJtalkRcDelete?.Invoke(_openJtalk);
            _openJtalk = nint.Zero;
        }
        // Intentionally do not free voicevox_core.dll because voicevox_onnxruntime holds a process-lifetime singleton.
    }

    private T GetExport<T>(string symbol) where T : Delegate
    {
        var address = NativeLibrary.GetExport(_libraryHandle, symbol);
        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    private void ThrowIfFailed(int resultCode, string operation)
    {
        if (resultCode == VoicevoxResultOk)
            return;

        var messagePtr = _errorResultToMessage(resultCode);
        var message = messagePtr != nint.Zero ? Marshal.PtrToStringUTF8(messagePtr) : null;
        throw new InvalidOperationException(
            $"VOICEVOX native call '{operation}' failed with code {resultCode}: {message ?? "unknown error"}");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VoicevoxLoadOnnxruntimeOptions
    {
        public nint Filename;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VoicevoxInitializeOptions
    {
        public int AccelerationMode;
        public ushort CpuNumThreads;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VoicevoxLoadVoiceModelOptions
    {
        public int OnExisting;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VoicevoxTtsOptions
    {
        public byte EnableInterrogativeUpspeak;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate VoicevoxLoadOnnxruntimeOptions MakeDefaultLoadOnnxruntimeOptionsFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int OnnxruntimeLoadOnceFn(VoicevoxLoadOnnxruntimeOptions options, out nint outOnnxruntime);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int OpenJtalkRcNewFn(nint openJtalkDicDir, out nint outOpenJtalk);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void OpenJtalkRcDeleteFn(nint openJtalk);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate VoicevoxInitializeOptions MakeDefaultInitializeOptionsFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SynthesizerNewFn(nint onnxruntime, nint openJtalk, VoicevoxInitializeOptions options, out nint outSynthesizer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SynthesizerDeleteFn(nint synthesizer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int VoiceModelFileOpenFn(nint path, out nint outModel);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VoiceModelFileDeleteFn(nint model);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate VoicevoxLoadVoiceModelOptions MakeDefaultLoadVoiceModelOptionsFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SynthesizerLoadVoiceModelFn(nint synthesizer, nint model, VoicevoxLoadVoiceModelOptions options);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate VoicevoxTtsOptions MakeDefaultTtsOptionsFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SynthesizerTtsFromKanaFn(
        nint synthesizer,
        nint kana,
        uint styleId,
        VoicevoxTtsOptions options,
        out nuint outputWavLength,
        out nint outputWav);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void BytesFreeFn(nint bytes);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint ErrorResultToMessageFn(int resultCode);
}
