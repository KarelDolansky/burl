namespace Burl.Core.Tests.Infrastructure;

/// <summary>The store asks for the time right before it copies the files.</summary>
internal sealed class WritingTimeProvider(Action write) : TimeProvider
{
    public override DateTimeOffset GetUtcNow()
    {
        write();
        return DateTimeOffset.UtcNow;
    }
}
