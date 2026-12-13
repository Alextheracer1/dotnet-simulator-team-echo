using System;

namespace TeamInfluxDbShared.Exceptions;

/// <summary>
/// Raised when incoming telemetry fails schema or domain validation before persistence.
/// Callers (e.g. the Persistence Worker) should log and discard/dead-letter the message instead of retrying.
/// </summary>
public class InvalidTelemetryException : ArgumentException
{
    public InvalidTelemetryException(string message)
        : base(message)
    {
    }

    public InvalidTelemetryException(string message, string paramName)
        : base(message, paramName)
    {
    }
}
