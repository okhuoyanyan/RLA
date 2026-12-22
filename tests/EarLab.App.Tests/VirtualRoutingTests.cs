using EarLab.App.Audio;
using EarLab.App.Services;

namespace EarLab.App.Tests;

public sealed class VirtualRoutingTests
{
    [Fact]
    public void OutputSelectionNeverLoopsBackIntoAnRlaEndpoint()
    {
        AudioDeviceInfo[] devices = [
            new("usb", "RLA AUDIO", 48000, 2),
            new("kernel", "RLE 虚拟声卡", 48000, 2),
            new("monitor", "显示器", 48000, 2),
            new("dac", "USB Audio Device", 48000, 2)
        ];
        Assert.Equal("dac", EarLabSession.ResolvePhysicalOutput(devices, "usb", "dac"));
        Assert.Equal("dac", EarLabSession.ResolvePhysicalOutput(devices, "dac", "monitor"));
        Assert.Equal("monitor", EarLabSession.ResolvePhysicalOutput(devices, "missing", "kernel"));
        Assert.Null(EarLabSession.ResolvePhysicalOutput(devices[..2], "usb", "kernel"));
    }

    [Theory]
    [InlineData(true, false, false, "usb", "usb", false)]
    [InlineData(true, true, false, "usb", "usb", true)]
    [InlineData(true, false, true, "usb", "usb", true)]
    [InlineData(true, true, true, "usb", "another-dac", false)]
    [InlineData(true, true, true, "usb", "kernel", false)]
    [InlineData(false, true, true, "usb", "usb", false)]
    [InlineData(true, true, true, null, null, false)]
    public void RestoringWindowsAudioRequiresAnOwnedAndStillSelectedEndpoint(
        bool requested, bool switchedHere, bool ranWithTakeover, string? managed, string? current, bool restore)
    {
        Assert.Equal(restore, EarLabSession.ShouldRestoreDefault(requested, switchedHere, ranWithTakeover, managed, current));
    }
}
