using XelLauncher.Helpers;

namespace XelLauncher.Tests;

public class PayloadVersionTests
{
    [Theory]
    [InlineData("1.7.2", "1.6.3")]
    [InlineData("1.6.3", "1.7.2")]
    [InlineData("", "1.7.2")]
    [InlineData("1.7.2", null)]
    [InlineData("1.7.2", "unknown")]
    public void BlocksIncompatibleResources(string game, string payload)
    {
        var state = payload == null ? null : new ServerPayloadState { IconName = "Endfield", Version = payload };
        var error = Assert.Throws<InvalidDataException>(() => ServerPayloadDeployment.ValidateEndfieldVersion(
            ServerPayloadUpdater.GetProfile("Endfield"), game, state));
        if (game == "1.7.2" && payload == "1.6.3")
        {
            Assert.Contains(game, error.Message);
            Assert.Contains(payload, error.Message);
        }
    }

    [Fact]
    public void ChecksChannelIdentityAndAllowsBundledSteamFiles()
    {
        var state = new ServerPayloadState { IconName = "Endfield", Version = "1.7.2" };
        ServerPayloadDeployment.ValidateEndfieldVersion(ServerPayloadUpdater.GetProfile("Endfield"), "v1.7.2", state);
        Assert.Throws<InvalidDataException>(() => ServerPayloadDeployment.ValidateEndfieldVersion(
            ServerPayloadUpdater.GetProfile("BiliEndfield"), "1.7.2", state));
        ServerPayloadDeployment.ValidateEndfieldVersion(ServerPayloadUpdater.GetProfile("SteamEndfield"), "", null);
    }
}
