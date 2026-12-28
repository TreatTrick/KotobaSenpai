using KotobaSenpai.Core.Llm;
using KotobaSenpai.Platform.Windows.Settings;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class WindowsSecretProtectorTests
{
    [Fact]
    public void Protects_and_unprotects_value_and_binds_ciphertext_to_its_setting_key()
    {
        var protector = WindowsDpapiSecretProtector.Instance;
        const string secret = "sk-entropy-bound-secret";

        var protectedValue = protector.Protect(LlmSettingsKeys.ApiKey, secret);

        Assert.True(protector.IsProtectedFormat(protectedValue));
        Assert.DoesNotContain(secret, protectedValue, StringComparison.Ordinal);
        Assert.True(protector.TryUnprotect(LlmSettingsKeys.ApiKey, protectedValue, out var decrypted));
        Assert.Equal(secret, decrypted);
        Assert.False(protector.TryUnprotect("OtherKey", protectedValue, out var wrongKey));
        Assert.Null(wrongKey);
    }

    [Theory]
    [InlineData("plaintext")]
    [InlineData("dpapi:v1:")]
    [InlineData("dpapi:v1:!!!not-base64!!!")]
    [InlineData("dpapi:v1:AAAA")]
    public void Rejects_malformed_or_unprotected_values_without_throwing(string candidate)
    {
        var ok = WindowsDpapiSecretProtector.Instance.TryUnprotect(LlmSettingsKeys.ApiKey, candidate, out var plaintext);

        Assert.False(ok);
        Assert.Null(plaintext);
    }
}
