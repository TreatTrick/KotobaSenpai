using KotobaSenpai.Core.Errors;

namespace KotobaSenpai.Core.Assets;

/// <summary>Carries a stable asset error code while retaining diagnostic details for logs.</summary>
public sealed class AssetException(string errorCode, string message, Exception? innerException = null)
    : Exception(message, innerException), IUserFacingException
{
    public string ErrorCode { get; } = errorCode;
}
