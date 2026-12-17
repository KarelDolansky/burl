using Burl.Host.Editor;

namespace Burl.Host.Tests.Editor;

public sealed class EditorSettingsTests
{
    [Theory]
    [InlineData(null, null, null)]
    [InlineData("vscode", null, null)]
    [InlineData("VIM", null, "kitty -e {command}")]
    [InlineData(null, "my-editor +{line} {file}", null)]
    [InlineData(null, "my-editor {file}", null)]
    public void Validate_AcceptsValidSettings(string? preset, string? command, string? terminal) =>
        new EditorSettings(preset, command, terminal).Validate().ShouldBeNull();

    [Theory]
    [InlineData("vscode", "code {file}", null, "either a preset or a custom command")]
    [InlineData("notepad", null, null, "not a known editor")]
    [InlineData(null, "my-editor --line {line}", null, "{file}")]
    [InlineData(null, "my-editor \"{file}", null, "unterminated quote")]
    [InlineData(null, null, "kitty -e", "{command}")]
    [InlineData(null, null, "kitty -e {command} {command}", "{command}")]
    [InlineData(null, null, "kitty -e x{command}", "{command}")]
    public void Validate_ExplainsInvalidSettings(string? preset, string? command, string? terminal, string expected) =>
        new EditorSettings(preset, command, terminal).Validate().ShouldNotBeNull().ShouldContain(expected);
}
