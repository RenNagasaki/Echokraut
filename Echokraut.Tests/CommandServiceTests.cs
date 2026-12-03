using System.Collections.Generic;
using System.Collections.ObjectModel;
using Dalamud.Game.Command;
using Dalamud.Plugin.Services;
using Echokraut.DataClasses;
using Echokraut.Services;
using Echotools.Logging.Services;
using Moq;
using Xunit;

namespace Echokraut.Tests;

public class CommandServiceTests
{
    private readonly Dictionary<string, IReadOnlyCommandInfo> _registered = new();
    private readonly Mock<ICommandManager> _commandManager = new();
    private readonly Configuration _config = new() { FirstTime = false };

    public CommandServiceTests()
    {
        _commandManager
            .Setup(m => m.AddHandler(It.IsAny<string>(), It.IsAny<CommandInfo>()))
            .Callback<string, CommandInfo>((name, info) => _registered[name] = info)
            .Returns(true);
        _commandManager
            .Setup(m => m.RemoveHandler(It.IsAny<string>()))
            .Callback<string>(name => _registered.Remove(name))
            .Returns(true);
        _commandManager.Setup(m => m.Commands).Returns(() => new ReadOnlyDictionary<string, IReadOnlyCommandInfo>(_registered));
    }

    private CommandService Create() => new(_commandManager.Object, Mock.Of<IChatGui>(), Mock.Of<ILogService>(), _config);

    private void Run(string command) => ((CommandInfo)_registered[command]).Handler(command, "");

    [Theory]
    [InlineData("/ek")]
    [InlineData("/echokraut")]
    public void Command_OpensTheVoiceClipManager(string command)
    {
        var service = Create();
        var opened = 0;
        service.ToggleVoiceClipManagerRequested += () => opened++;

        Run(command);

        Assert.Equal(1, opened);
    }

    [Fact]
    public void Echokraut_DuringFirstTimeSetup_OpensTheWizardInstead()
    {
        _config.FirstTime = true;
        var service = Create();
        var wizard = 0;
        var manager = 0;
        service.ToggleFirstTimeRequested += () => wizard++;
        service.ToggleVoiceClipManagerRequested += () => manager++;

        Run("/echokraut");

        Assert.Equal((1, 0), (wizard, manager));
    }

    [Fact]
    public void CommandKeys_ListTheAlias()
    {
        var service = Create();

        Assert.Contains("/echokraut", service.CommandKeys);
    }

    [Fact]
    public void Dispose_RemovesEveryRegisteredCommand()
    {
        var service = Create();

        service.Dispose();

        Assert.Empty(_registered);
    }
}
