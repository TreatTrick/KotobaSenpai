namespace KotobaSenpai.Core.Anki;

/// <summary>Typed failure categories for AnkiConnect transport and API operations.</summary>
public enum AnkiErrorCode
{
    None = 0,
    InvalidEndpoint,
    ConnectionRefused,
    Timeout,
    InvalidApiKey,
    AddOnMissing,
    DeckOrModelNotFound,
    ModelAlreadyExists,
    DuplicateNote,
    ApiError,
    Unknown,
}

/// <summary>Outcome of a single AnkiConnect operation with optional typed error code and diagnostic message.</summary>
public sealed record AnkiConnectResult<T>
{
    private AnkiConnectResult(bool isSuccess, T? value, AnkiErrorCode errorCode, string? errorMessage)
    {
        IsSuccess = isSuccess;
        Value = value;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
    }

    public bool IsSuccess { get; }
    public T? Value { get; }
    public AnkiErrorCode ErrorCode { get; }
    public string? ErrorMessage { get; }

    public static AnkiConnectResult<T> Success(T value)
        => new(true, value, AnkiErrorCode.None, null);

    public static AnkiConnectResult<T> Failure(AnkiErrorCode errorCode, string errorMessage)
        => new(false, default, errorCode, errorMessage);
}

/// <summary>Typed outcome returned to UI layers after attempting to export a card to Anki.</summary>
public enum AnkiExportStatus
{
    Added = 0,
    Duplicate,
    Disabled,
    NotConfigured,
    MissingFieldMapping,
    ConnectionFailed,
    InvalidApiKey,
    AddOnMissing,
    InvalidDeckOrModel,
    RequestFailed,
}

/// <summary>Outcome of a single note eligibility check from AnkiConnect.</summary>
public sealed record CanAddNoteDetail(bool CanAdd, string? Error = null);

/// <summary>User-facing result of an Add to Anki operation.</summary>
public sealed record AnkiExportResult(
    AnkiExportStatus Status,
    long? NoteId = null,
    string? Detail = null)
{
    public bool IsAdded => Status == AnkiExportStatus.Added;
    public bool IsDuplicate => Status == AnkiExportStatus.Duplicate;
}
