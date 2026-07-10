namespace Porsche928Diagnostics.Protocol;

/// <summary>
/// Thrown when the ECU explicitly rejects a request block (title 0x0A).
/// Unlike a transport failure, the session itself is still alive.
/// </summary>
public sealed class Kwp71NackException(string message) : InvalidOperationException(message);
