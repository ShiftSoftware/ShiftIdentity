namespace ShiftSoftware.ShiftIdentity.Auth.Throttling;

/// <summary>
/// The throttle could not be read or written. A caller refuses the request rather than letting it through uncounted.
/// </summary>
public sealed class AuthThrottleUnavailableException(string message, Exception innerException) : Exception(message, innerException);
