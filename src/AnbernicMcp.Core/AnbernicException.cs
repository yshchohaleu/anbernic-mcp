namespace AnbernicMcp;

public enum ErrorKind { Invalid, Unreachable, NeedsUnlock, Refused, NotFound, Busy, NoSpace, LockedOut, Unavailable }

/// <summary>An error whose message is meant for the person at the keyboard: it says what to do next.</summary>
public sealed class AnbernicException(ErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public ErrorKind Kind { get; } = kind;

    /// <summary>The dashboard's HTTP status, when the error is one it sent.</summary>
    public int? HttpStatus { get; init; }

    /// <summary>A call over the cable has had no answer: what it asked for may still happen.</summary>
    public bool CableUnanswered { get; init; }
}
