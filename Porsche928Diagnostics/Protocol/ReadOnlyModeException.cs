namespace Porsche928Diagnostics.Protocol;

/// <summary>
/// Thrown when something asks for a request block that this read-only version
/// refuses to send. Nothing has reached the bus and the session is unaffected.
/// </summary>
public sealed class ReadOnlyModeException(byte title) : NotSupportedException(
    $"Blocked: this read-only version does not send request 0x{title:X2} to the car. " +
    "Nothing was sent.");
