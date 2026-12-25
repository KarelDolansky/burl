namespace Burl.Host.Hosting;

internal static class ArgumentExceptionExtensions
{
    /// <summary>The message as it was written, without the name and the value of the parameter that .NET adds to it.</summary>
    public static string Explanation(this ArgumentException exception)
    {
        var end = exception.Message.LastIndexOf($" (Parameter '{exception.ParamName}')", StringComparison.Ordinal);
        return end < 0 ? exception.Message : exception.Message[..end];
    }
}
