using BandKeyService;
using Xunit;

namespace BandKeyService.Tests;

public sealed class UsbVolumeIdentityTests
{
    [Fact]
    public void NormalizeDiskSerialTruncatesAtNul()
    {
        Assert.Equal("ABC123", UsbVolumeIdentity.NormalizeDiskSerial("ABC123\0GARBAGE"));
        Assert.Equal(string.Empty, UsbVolumeIdentity.NormalizeDiskSerial("\0ABC123"));
    }

    [Fact]
    public void NormalizeDiskSerialTrimsWhitespace()
    {
        Assert.Equal("ABC123", UsbVolumeIdentity.NormalizeDiskSerial("  ABC123\t\r\n"));
        Assert.Equal(string.Empty, UsbVolumeIdentity.NormalizeDiskSerial("   "));
        Assert.Equal(string.Empty, UsbVolumeIdentity.NormalizeDiskSerial(null));
    }

    [Fact]
    public void NormalizeDiskSerialTruncatesTo64Chars()
    {
        var longSerial = new string('S', 64) + "TAIL";
        Assert.Equal(new string('S', 64), UsbVolumeIdentity.NormalizeDiskSerial(longSerial));

        var padded = new string('S', 63) + "   " + "XYZ";
        Assert.Equal(new string('S', 63), UsbVolumeIdentity.NormalizeDiskSerial(padded));
    }

    [Theory]
    [InlineData("N/A")]
    [InlineData("UNKNOWN")]
    [InlineData("00000000")]
    [InlineData("AAAA")]
    [InlineData("AB")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("USB")]
    [InlineData("AB\0CDEF")]
    public void IsUsableDiskSerialRejectsPlaceholders(string? serial)
    {
        Assert.False(UsbVolumeIdentity.IsUsableDiskSerial(serial));
    }

    [Theory]
    [InlineData("ABC123DEF")]
    [InlineData("  ABC123DEF  ")]
    [InlineData("WD-WX11A20A1234")]
    public void IsUsableDiskSerialAcceptsDistinctSerials(string serial)
    {
        Assert.True(UsbVolumeIdentity.IsUsableDiskSerial(serial));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(50, true)]
    [InlineData(87, true)]
    [InlineData(5, false)]
    [InlineData(31, false)]
    [InlineData(1117, false)]
    public void IsUnsupportedDiskSerialErrorMatchesOnlyUnsupportedCodes(int errorCode, bool expected)
    {
        Assert.Equal(expected, UsbVolumeIdentity.IsUnsupportedDiskSerialError(errorCode));
    }
}
