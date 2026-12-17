using Burl.Host.Shell;

namespace Burl.Host.Tests.Shell;

public sealed class WindowExecutableTests
{
    private const ushort GraphicalUserInterface = 2;
    private const ushort Console = 3;

    [Fact]
    public void Windows_builds_ship_a_console_and_a_window_executable_of_the_same_app()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Subsystem(Path.Combine(AppContext.BaseDirectory, "burl.exe")).ShouldBe(Console);
        Subsystem(WindowExecutable.PathNextToApp).ShouldBe(GraphicalUserInterface);
    }

    [Fact]
    public void The_test_process_is_not_the_window_executable() =>
        WindowExecutable.IsCurrentProcess.ShouldBeFalse();

    /// <summary>The <c>Subsystem</c> field of a PE file's optional header.</summary>
    private static ushort Subsystem(string executable)
    {
        using var reader = new BinaryReader(File.OpenRead(executable));
        reader.BaseStream.Position = 0x3C;
        var peHeader = reader.ReadInt32();
        reader.BaseStream.Position = peHeader + 4 + 20 + 68;
        return reader.ReadUInt16();
    }
}
