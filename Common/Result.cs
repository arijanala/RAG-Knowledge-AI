namespace RAG.Knowledge.AI.Common;

/// <summary>A lightweight discriminated-union-style result. Avoids throwing for expected failures.</summary>
public readonly record struct Result<T>
{
    private Result(bool isSuccess, T? value, string? error, ResultErrorKind kind)
    {
        IsSuccess = isSuccess;
        Value = value;
        Error = error;
        Kind = kind;
    }

    public bool IsSuccess { get; }
    public bool IsFailure => !IsSuccess;
    public T? Value { get; }
    public string? Error { get; }
    public ResultErrorKind Kind { get; }

    public static Result<T> Success(T value) => new(true, value, null, ResultErrorKind.None);
    public static Result<T> Failure(string error, ResultErrorKind kind = ResultErrorKind.Unknown)
        => new(false, default, error, kind);

    public TResult Match<TResult>(Func<T, TResult> onSuccess, Func<string, TResult> onFailure)
        => IsSuccess ? onSuccess(Value!) : onFailure(Error ?? "Unknown error.");
}

public enum ResultErrorKind
{
    None,
    Validation,
    NotFound,
    Transient,
    Permanent,
    Conflict,
    Unknown
}
