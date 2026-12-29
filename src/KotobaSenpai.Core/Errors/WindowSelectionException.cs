namespace KotobaSenpai.Core.Errors;

/// <summary>Raised when interactive window selection fails inside the presentation layer.</summary>
public sealed class WindowSelectionException(string message, Exception? innerException = null)
    : Exception(message, innerException), IUserFacingException
{
    public string ErrorCode => ErrorCodes.WindowSelectionFailed;
}
