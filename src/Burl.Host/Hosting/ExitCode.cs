namespace Burl.Host.Hosting;

/// <summary>Process exit code, set by components that can fail a launch (for example the smoke test).</summary>
internal sealed class ExitCode
{
    private int _value;

    public int Value => Volatile.Read(ref _value);

    public void Fail() => Volatile.Write(ref _value, 1);
}
