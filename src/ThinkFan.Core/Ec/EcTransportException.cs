namespace ThinkFan.Core.Ec;

/// <summary>Base class for every EC access failure. Carries the register and the step that failed.</summary>
public class EcTransportException : Exception
{
    /// <summary>Creates the exception.</summary>
    public EcTransportException(string message) : base(message) { }

    /// <summary>Creates the exception.</summary>
    public EcTransportException(string message, Exception? inner) : base(message, inner) { }

    /// <summary>Creates the exception with EC context.</summary>
    public EcTransportException(string message, byte? register, string? step, Exception? inner = null)
        : base(message, inner)
    {
        Register = register;
        Step = step;
    }

    /// <summary>EC register involved, when known.</summary>
    public byte? Register { get; init; }

    /// <summary>Protocol step that failed ("wait-ibf", "send-command", ...), when known.</summary>
    public string? Step { get; init; }
}

/// <summary>An IBF/OBF wait exceeded its budget.</summary>
public sealed class EcTimeoutException : EcTransportException
{
    /// <summary>Creates the exception.</summary>
    public EcTimeoutException(string message, byte? register, string step, TimeSpan timeout)
        : base(message, register, step)
    {
        Timeout = timeout;
    }

    /// <summary>The budget that was exceeded.</summary>
    public TimeSpan Timeout { get; }
}

/// <summary>The EC mutex could not be acquired in time; another owner has the controller.</summary>
public sealed class EcBusyException : EcTransportException
{
    /// <summary>Creates the exception.</summary>
    public EcBusyException(string message) : base(message) { }
}

/// <summary>No EC port layout answered; the backend cannot reach this machine's EC.</summary>
public sealed class EcNotAvailableException : EcTransportException
{
    /// <summary>Creates the exception.</summary>
    public EcNotAvailableException(string message, Exception? inner = null) : base(message, null, null, inner) { }
}
