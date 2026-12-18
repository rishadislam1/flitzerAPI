namespace Flitzer.Domain;

/// <summary>A refusal with a message that is safe to show to the caller.</summary>
public abstract class DomainException(string code, string message) : Exception(message)
{
    /// <summary>A stable identifier clients can act on.</summary>
    public string Code { get; } = code;
}

public sealed class InvalidInputException(string code, string message) : DomainException(code, message);

public sealed class UnauthorizedException(string code, string message) : DomainException(code, message);

public sealed class ForbiddenException(string code, string message) : DomainException(code, message);

/// <summary>Also used for things the caller may not know exist.</summary>
public sealed class NotFoundException(string message = "Not found.") : DomainException("not_found", message);

public sealed class ConflictException(string code, string message) : DomainException(code, message);
