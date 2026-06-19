using Microsoft.Extensions.Logging;

namespace ZLimiter.Service;

/// <summary>
/// Minimal logging surface used by the engine so it doesn't depend on the host's
/// logging types directly. Adapted onto the standard ILogger below.
/// </summary>
public interface ILoggerLike
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? ex = null);
}

/// <summary>Adapts Microsoft.Extensions.Logging.ILogger to <see cref="ILoggerLike"/>.</summary>
public sealed class LoggerLikeAdapter(ILogger logger) : ILoggerLike
{
    public void Info(string message) => logger.LogInformation("{Message}", message);
    public void Warn(string message) => logger.LogWarning("{Message}", message);
    public void Error(string message, Exception? ex = null) => logger.LogError(ex, "{Message}", message);
}
