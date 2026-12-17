using Burl.Host.Editor;

namespace Burl.Host.Tests.Editor;

public sealed class EditorResolverTests : IDisposable
{
    private readonly EditorTestFiles _files = new();

    public void Dispose() => _files.Dispose();

    [Fact]
    public void Resolve_DetectsTheFirstInstalledEditorInOrder()
    {
        var bin = _files.CreateDirectory("bin");
        EditorTestFiles.CreateProgram(bin, "kate");
        var code = EditorTestFiles.CreateProgram(bin, "code");

        var editor = Resolver(EditorTestFiles.PathEnvironment(bin)).Resolve(EditorSettings.Default);

        editor.ShouldBe(new ResolvedEditor("Visual Studio Code", EditorSource.Detected, editor.Command, IsTerminal: false, Problem: null));
        editor.Command!.Executable.ShouldBe(code);
        editor.Command.Arguments.ShouldBe(["--goto", "{file}:{line}"]);
        editor.SupportsLine.ShouldBeTrue();
    }

    [Fact]
    public void Resolve_PrefersTheCustomCommandAndFindsItsExecutableOnPath()
    {
        var bin = _files.CreateDirectory("bin");
        EditorTestFiles.CreateProgram(bin, "code");
        var custom = EditorTestFiles.CreateProgram(bin, "my-editor");

        var editor = Resolver(EditorTestFiles.PathEnvironment(bin)).Resolve(new EditorSettings(Command: "my-editor --line {line} {file}"));

        editor.Source.ShouldBe(EditorSource.Setting);
        editor.Command.ShouldBe(new CommandTemplate(custom, ["--line", "{line}", "{file}"]), new CommandTemplateComparer());
    }

    [Fact]
    public void Resolve_ReportsAConfiguredEditorThatIsMissingInsteadOfFallingBack()
    {
        var bin = _files.CreateDirectory("bin");
        EditorTestFiles.CreateProgram(bin, "code");
        var resolver = Resolver(EditorTestFiles.PathEnvironment(bin));

        resolver.Resolve(new EditorSettings(Command: "missing-editor {file}")).Problem.ShouldBe("'missing-editor' was not found.");
        resolver.Resolve(new EditorSettings(Preset: "zed")).Problem.ShouldBe("Zed was not found.");
    }

    [Fact]
    public void Resolve_UsesAGuiEditorNamedByTheEnvironmentAndSkipsTerminalEditors()
    {
        var bin = _files.CreateDirectory("bin");
        EditorTestFiles.CreateProgram(bin, "code");
        EditorTestFiles.CreateProgram(bin, "vim");
        var subl = EditorTestFiles.CreateProgram(bin, "subl");
        var environment = EditorTestFiles.PathEnvironment(bin);
        environment.Variables["VISUAL"] = "vim";
        environment.Variables["EDITOR"] = "subl -w";

        var editor = Resolver(environment).Resolve(EditorSettings.Default);

        editor.Name.ShouldBe("Sublime Text");
        editor.Source.ShouldBe(EditorSource.Environment);
        editor.Command!.Executable.ShouldBe(subl);
        editor.Command.Arguments.ShouldBe(["{file}:{line}"]);
    }

    [Fact]
    public void Resolve_FallsBackToTheSystemDefaultApplication()
    {
        var bin = _files.CreateDirectory("bin");
        var xdgOpen = EditorTestFiles.CreateProgram(bin, "xdg-open");

        var editor = Resolver(EditorTestFiles.PathEnvironment(bin)).Resolve(EditorSettings.Default);

        editor.Source.ShouldBe(EditorSource.SystemDefault);
        editor.Problem.ShouldBeNull();
        if (OperatingSystem.IsWindows())
        {
            editor.Command.ShouldBeNull();
        }
        else
        {
            editor.Command.ShouldBe(new CommandTemplate(xdgOpen, ["{file}"]), new CommandTemplateComparer());
            editor.SupportsLine.ShouldBeFalse();
        }
    }

    [Fact]
    public void Resolve_OnWindowsFindsStandardInstallLocations()
    {
        var install = _files.CreateFile(Path.Combine("Local", "Programs", "Microsoft VS Code", "Code.exe"), "MZ");
        var environment = new FakeSystemEnvironment(isWindows: true, new() { ["LOCALAPPDATA"] = Path.Combine(_files.Root, "Local") });

        var editor = Resolver(environment).Resolve(EditorSettings.Default);

        editor.Name.ShouldBe("Visual Studio Code");
        editor.Command!.Executable.ShouldBe(install.Replace('/', Path.DirectorySeparatorChar));
    }

    [Fact]
    public void Resolve_OnWindowsRefusesBatchFiles()
    {
        var batch = _files.CreateFile("edit.cmd", "@echo off");
        var environment = new FakeSystemEnvironment(isWindows: true);

        var editor = Resolver(environment).Resolve(new EditorSettings(Command: $"\"{batch}\" {{file}}"));

        editor.Problem.ShouldNotBeNull().ShouldContain("batch file");
    }

    [Fact]
    public void Resolve_OnLinuxFindsFlatpakLaunchers()
    {
        var exports = _files.CreateDirectory(Path.Combine("data", "flatpak", "exports", "bin"));
        var kate = Path.Combine(exports, "org.kde.kate");
        File.WriteAllText(kate, "#!/bin/sh\n");
        EditorTestFiles.MakeExecutable(kate);
        var environment = new FakeSystemEnvironment(isWindows: false, new() { ["XDG_DATA_HOME"] = Path.Combine(_files.Root, "data") });

        var editor = Resolver(environment).Resolve(EditorSettings.Default);

        if (OperatingSystem.IsWindows())
        {
            editor.Source.ShouldBe(EditorSource.SystemDefault);
        }
        else
        {
            editor.Name.ShouldBe("Kate");
            editor.Command!.Executable.ShouldBe(kate);
        }
    }

    [Fact]
    public void ResolveTerminal_UsesTheConfiguredTerminalCommand()
    {
        var bin = _files.CreateDirectory("bin");
        var kitty = EditorTestFiles.CreateProgram(bin, "kitty");

        var terminal = Resolver(EditorTestFiles.PathEnvironment(bin)).ResolveTerminal(new EditorSettings(TerminalCommand: "kitty -e {command}"));

        terminal.Problem.ShouldBeNull();
        terminal.Command.ShouldBe(new CommandTemplate(kitty, ["-e", "{command}"]), new CommandTemplateComparer());
    }

    [Fact]
    public void ResolveTerminal_OnWindowsUsesTheSystemDefaultTerminal()
    {
        var terminal = Resolver(new FakeSystemEnvironment(isWindows: true)).ResolveTerminal(EditorSettings.Default);

        terminal.ShouldBe(new ResolvedTerminal("System default terminal", null, null));
    }

    [Fact]
    public void ResolveTerminal_OnLinuxPrefersKonsoleOnKde()
    {
        var bin = _files.CreateDirectory("bin");
        EditorTestFiles.CreateProgram(bin, "ptyxis");
        var konsole = EditorTestFiles.CreateProgram(bin, "konsole");
        var environment = new FakeSystemEnvironment(isWindows: false, new() { ["PATH"] = bin });
        var resolver = Resolver(environment);

        var gnome = resolver.ResolveTerminal(EditorSettings.Default);
        environment.Variables["XDG_CURRENT_DESKTOP"] = "KDE";
        var kde = resolver.ResolveTerminal(EditorSettings.Default);

        if (OperatingSystem.IsWindows())
        {
            gnome.Problem.ShouldNotBeNull();
        }
        else
        {
            gnome.Name.ShouldBe("ptyxis");
            gnome.Command!.Arguments.ShouldBe(["--", "{command}"]);
            kde.Command.ShouldBe(new CommandTemplate(konsole, ["-e", "{command}"]), new CommandTemplateComparer());
        }
    }

    [Fact]
    public void ResolveTerminal_ExplainsAMissingTerminal()
    {
        var terminal = Resolver(new FakeSystemEnvironment(isWindows: false, new() { ["PATH"] = _files.CreateDirectory("empty") })).ResolveTerminal(EditorSettings.Default);

        terminal.Command.ShouldBeNull();
        terminal.Problem.ShouldBe("No terminal emulator was found; set a terminal command.");
    }

    private static EditorResolver Resolver(ISystemEnvironment environment) => new(environment, new ExecutableLocator(environment));
}

/// <summary>Records compare lists by reference; templates are equal when their words are.</summary>
internal sealed class CommandTemplateComparer : IEqualityComparer<CommandTemplate?>
{
    public bool Equals(CommandTemplate? x, CommandTemplate? y) =>
        x is null || y is null ? x is null && y is null : x.Executable == y.Executable && x.Arguments.SequenceEqual(y.Arguments);

    public int GetHashCode(CommandTemplate? obj) => obj?.Executable.GetHashCode(StringComparison.Ordinal) ?? 0;
}
