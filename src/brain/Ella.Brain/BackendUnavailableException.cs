namespace Ella.Brain;

internal sealed class BackendUnavailableException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
