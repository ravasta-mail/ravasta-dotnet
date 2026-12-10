namespace Ravasta;

/// <summary>Base of every error the library raises.</summary>
public class RavastaException : Exception
{
    public RavastaException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>One invalid input field (the envelope's "details").</summary>
public sealed record FieldError(string Field, string Message);

/// <summary>
/// Any answer the API gave with a non-2xx status. Branch on <see cref="Code"/> (stable, for programs)
/// and log <see cref="RequestId"/> (what support needs). <see cref="Exception.Message"/> is the API's message.
/// </summary>
public class ApiException : RavastaException
{
    public ApiException(int status, string code, string message, string? requestId = null,
        IReadOnlyList<FieldError>? details = null, string? resourceId = null, TimeSpan? retryAfter = null)
        : base(message)
    {
        Status = status;
        Code = code;
        RequestId = requestId;
        Details = details ?? Array.Empty<FieldError>();
        ResourceId = resourceId;
        RetryAfter = retryAfter;
    }

    public int Status { get; }
    public string Code { get; }
    public string? RequestId { get; }
    public IReadOnlyList<FieldError> Details { get; }
    public string? ResourceId { get; }

    /// <summary>From the Retry-After header, when there was one.</summary>
    public TimeSpan? RetryAfter { get; }

    public override string ToString() =>
        $"{GetType().Name}: {Status} {Code}: {Message}" + (RequestId is null ? "" : $" (request {RequestId})");

    internal static ApiException Create(int status, string code, string message, string? requestId,
        IReadOnlyList<FieldError> details, string? resourceId, TimeSpan? retryAfter) => status switch
        {
            400 => new BadRequestException(status, code, message, requestId, details, resourceId, retryAfter),
            401 => new AuthenticationException(status, code, message, requestId, details, resourceId, retryAfter),
            403 => new PermissionDeniedException(status, code, message, requestId, details, resourceId, retryAfter),
            404 => new NotFoundException(status, code, message, requestId, details, resourceId, retryAfter),
            409 => new ConflictException(status, code, message, requestId, details, resourceId, retryAfter),
            422 => new ValidationException(status, code, message, requestId, details, resourceId, retryAfter),
            429 => new RateLimitException(status, code, message, requestId, details, resourceId, retryAfter),
            >= 500 => new ServerException(status, code, message, requestId, details, resourceId, retryAfter),
            _ => new ApiException(status, code, message, requestId, details, resourceId, retryAfter),
        };
}

public sealed class BadRequestException : ApiException
{
    internal BadRequestException(int s, string c, string m, string? r, IReadOnlyList<FieldError> d, string? i, TimeSpan? t) : base(s, c, m, r, d, i, t) { }
}

public sealed class AuthenticationException : ApiException
{
    internal AuthenticationException(int s, string c, string m, string? r, IReadOnlyList<FieldError> d, string? i, TimeSpan? t) : base(s, c, m, r, d, i, t) { }
}

public sealed class PermissionDeniedException : ApiException
{
    internal PermissionDeniedException(int s, string c, string m, string? r, IReadOnlyList<FieldError> d, string? i, TimeSpan? t) : base(s, c, m, r, d, i, t) { }
}

public sealed class NotFoundException : ApiException
{
    internal NotFoundException(int s, string c, string m, string? r, IReadOnlyList<FieldError> d, string? i, TimeSpan? t) : base(s, c, m, r, d, i, t) { }
}

public sealed class ConflictException : ApiException
{
    internal ConflictException(int s, string c, string m, string? r, IReadOnlyList<FieldError> d, string? i, TimeSpan? t) : base(s, c, m, r, d, i, t) { }
}

public sealed class ValidationException : ApiException
{
    internal ValidationException(int s, string c, string m, string? r, IReadOnlyList<FieldError> d, string? i, TimeSpan? t) : base(s, c, m, r, d, i, t) { }
}

public sealed class RateLimitException : ApiException
{
    internal RateLimitException(int s, string c, string m, string? r, IReadOnlyList<FieldError> d, string? i, TimeSpan? t) : base(s, c, m, r, d, i, t) { }
}

public sealed class ServerException : ApiException
{
    internal ServerException(int s, string c, string m, string? r, IReadOnlyList<FieldError> d, string? i, TimeSpan? t) : base(s, c, m, r, d, i, t) { }
}

/// <summary>No usable HTTP answer arrived: DNS, TCP, TLS or a timeout. The inner exception is the cause.</summary>
public sealed class ConnectionException : RavastaException
{
    public ConnectionException(string message, Exception? inner = null) : base(message, inner) { }
}
