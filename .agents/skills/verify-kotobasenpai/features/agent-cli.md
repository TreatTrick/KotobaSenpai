# Agent CLI

## What the User Sees

External scripts and AI agents discover supported LLM configuration commands via `KotobaSenpai.Cli.exe capabilities --json`, query state with `llm status --json`, and submit UTF-8 JSON requests on stdin to `llm models|detect|configure --stdin --json` without leaking API keys.

## Source Entry Points

- `src/KotobaSenpai.Cli/Program.cs`
- `src/KotobaSenpai.Core/Llm/AgentApiContracts.cs`
- `src/KotobaSenpai.Core/Llm/AgentResultCode.cs`
- `src/KotobaSenpai.Core/Llm/LlmConfigurationService.cs`
- `src/KotobaSenpai.Platform.Windows/Llm/AgentCommandProtocol.cs`
- `src/KotobaSenpai.Platform.Windows/Llm/ConfigurationProcessRunner.cs`
- `tests/Check-AgentCli.ps1`

## Verification Commands

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 cli
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-Verify.ps1 cli -PublishDirectory <existing-publish-dir>
dotnet test tests/KotobaSenpai.App.Tests/KotobaSenpai.App.Tests.csproj -c Release --filter "FullyQualifiedName~AgentApiConfigurationTests" --nologo
```

## Proof Evidence

- `Check-AgentCli.ps1` confirms `capabilities --json` returns `schemaVersion == 1` with 5 commands and `openai-responses` first.
- Standalone copy check proves `KotobaSenpai.Cli.exe` discovers capabilities without `KotobaSenpai.App.exe`.
- Invalid JSON, unsupported schema version, missing/placeholder API key, missing model, and removed `llm undo` all return exit code 2 with the expected `code` and zero credential leakage in stdout.
- Runs under an isolated temporary `LOCALAPPDATA` so host settings are untouched.
