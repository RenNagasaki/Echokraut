using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Xunit;

namespace Echokraut.Tests;

public class AlltalkLocalRowsTests
{
    private static Configuration Config(bool localInstall)
    {
        var config = new Configuration();
        config.Alltalk.LocalInstall = localInstall;
        return config;
    }

    [Fact]
    public void Installed_ShowsPathAutoStartAndStartStop_NoHint()
    {
        var rows = AlltalkLocalRows.For(Config(localInstall: true), installed: true);

        Assert.Equal([AlltalkLocalRow.InstallPath, AlltalkLocalRow.AutoStart, AlltalkLocalRow.StartStop], rows);
    }

    [Fact]
    public void NeverInstalled_ShowsPathAndHint_NoStartStop()
    {
        var rows = AlltalkLocalRows.For(Config(localInstall: false), installed: false);

        Assert.Equal([AlltalkLocalRow.InstallPath, AlltalkLocalRow.NoInstallHint], rows);
    }

    [Fact]
    public void FlagSetButFolderDeleted_ShowsPathAndHint_NoStartStop()
    {
        var rows = AlltalkLocalRows.For(Config(localInstall: true), installed: false);

        Assert.Equal([AlltalkLocalRow.InstallPath, AlltalkLocalRow.NoInstallHint], rows);
    }

    [Fact]
    public void FolderPresentButFlagNotSet_ShowsHint()
    {
        var rows = AlltalkLocalRows.For(Config(localInstall: false), installed: true);

        Assert.Equal([AlltalkLocalRow.InstallPath, AlltalkLocalRow.NoInstallHint], rows);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void HasInstall_NeedsFlagAndFolder(bool localInstall, bool installed, bool expected)
    {
        Assert.Equal(expected, AlltalkLocalRows.HasInstall(Config(localInstall), installed));
    }

    [Fact]
    public void NoInstallHint_IsTranslated()
    {
        LocAssert.Translated([AlltalkLocalRows.NoInstallHint]);
    }
}
