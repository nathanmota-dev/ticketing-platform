namespace ticketing_platform.Common;

/// <summary>
/// Outcome of a service operation that returns no data: either success or an <see cref="ErrorCode"/>.
/// </summary>
public class ServiceResult
{
    protected ServiceResult(ErrorCode? error)
    {
        Error = error;
    }

    /// <summary>The error, or null when the operation succeeded.</summary>
    public ErrorCode? Error { get; }

    public bool IsSuccess => Error is null;

    public static ServiceResult Success() => new(null);

    public static ServiceResult Failure(ErrorCode error) => new(error);
}

/// <summary>
/// Outcome of a service operation that returns <typeparamref name="T"/> on success.
/// </summary>
public sealed class ServiceResult<T> : ServiceResult
{
    private ServiceResult(T? data, ErrorCode? error) : base(error)
    {
        Data = data;
    }

    /// <summary>The returned data. Only set when <see cref="ServiceResult.IsSuccess"/> is true.</summary>
    public T? Data { get; }

    public static ServiceResult<T> Success(T data) => new(data, null);

    public new static ServiceResult<T> Failure(ErrorCode error) => new(default, error);
}
