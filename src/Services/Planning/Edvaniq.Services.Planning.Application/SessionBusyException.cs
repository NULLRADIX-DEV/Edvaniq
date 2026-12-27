namespace Edvaniq.Services.Planning.Application;

// Other changes of the session were stored first every time, nothing of this one is.
public sealed class SessionBusyException(Guid id) : Exception($"Session {id} kept changing, the change was not stored.");