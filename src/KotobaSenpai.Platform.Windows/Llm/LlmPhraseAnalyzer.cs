using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using System.Net.Http;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Protocol-agnostic adapter for <see cref="ILlmPhraseAnalyzer"/>. BYOK settings are read via <see cref="ISettingsService"/>;
/// execution, route memory, authentication, and compatibility downgrades are handled by <see cref="LlmPhraseAnalysisExecutor"/>
/// over the shared <see cref="LlmRequestDispatcher"/>.
/// </summary>
public sealed class LlmPhraseAnalyzer : ILlmPhraseAnalyzer
{
    private readonly ISettingsService _settings;
    private readonly ILlmProtocol? _fixedProtocol;
    private readonly LlmPhraseAnalysisExecutor _executor;

    public LlmPhraseAnalyzer(
        ISettingsService settings,
        HttpClient httpClient,
        ILlmProtocol? protocol = null,
        PhrasePromptBuilder? promptBuilder = null,
        PhraseResponseParser? parser = null,
        IDiagnosticReporter? diagnostics = null,
        ILogger? logger = null,
        LlmProtocolRegistry? protocolRegistry = null)
        : this(
            settings,
            new LlmRequestDispatcher(httpClient ?? throw new ArgumentNullException(nameof(httpClient)),
                protocolRegistry ?? new LlmProtocolRegistry(), logger),
            protocol,
            promptBuilder,
            parser,
            diagnostics,
            logger)
    {
    }

    public LlmPhraseAnalyzer(
        ISettingsService settings,
        LlmRequestDispatcher dispatcher,
        ILlmProtocol? protocol = null,
        PhrasePromptBuilder? promptBuilder = null,
        PhraseResponseParser? parser = null,
        IDiagnosticReporter? diagnostics = null,
        ILogger? logger = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _fixedProtocol = protocol;
        _executor = new LlmPhraseAnalysisExecutor(dispatcher, promptBuilder, parser, diagnostics, logger);
    }

    public Task<PhraseAnalysisResult> AnalyzeAsync(
        PhraseAnalysisRequest request,
        CancellationToken cancellationToken = default)
        => AnalyzeAsync(request, LlmConfiguration.Read(_settings), cancellationToken);

    public Task<PhraseAnalysisResult> AnalyzeAsync(
        PhraseAnalysisRequest request,
        LlmConfiguration configuration,
        CancellationToken cancellationToken = default)
        => _executor.ExecuteAsync(request, configuration, _fixedProtocol, bypassRouteCache: false, cancellationToken);

    internal Task<PhraseAnalysisResult> ProbeSingleEndpointAsync(
        PhraseAnalysisRequest request,
        LlmConfiguration configuration,
        CancellationToken cancellationToken = default)
        => _executor.ExecuteAsync(
            request,
            configuration,
            _fixedProtocol,
            bypassRouteCache: true,
            cancellationToken,
            allowBadRequestDowngrade: false);
}
