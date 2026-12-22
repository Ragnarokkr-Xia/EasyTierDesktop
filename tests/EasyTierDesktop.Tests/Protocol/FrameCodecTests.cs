using System.Text;
using System.Text.Json;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;
using Xunit;

namespace EasyTierDesktop.Tests.Protocol;

public class FrameCodecTests
{
    [Fact]
    public void Encode_Then_Read_RoundTrips()
    {
        var payload = Encoding.UTF8.GetBytes("{\"kind\":\"req\"}");
        var encoded = FrameCodec.Encode(payload);

        var reader = new FrameReader();
        reader.Append(encoded);

        Assert.Equal(FrameReadStatus.Frame, reader.TryRead(out var decoded));
        Assert.Equal(payload, decoded);
    }

    [Fact]
    public void Reader_Handles_Partial_And_Coalesced_Frames()
    {
        var first = Encoding.UTF8.GetBytes("{\"id\":1}");
        var encodedFirst = FrameCodec.Encode(first);

        var reader = new FrameReader();
        for (var i = 0; i < encodedFirst.Length - 1; i++)
        {
            reader.Append(encodedFirst.AsSpan(i, 1));
            Assert.Equal(FrameReadStatus.NeedMoreData, reader.TryRead(out _));
        }

        reader.Append(encodedFirst.AsSpan(encodedFirst.Length - 1, 1));
        Assert.Equal(FrameReadStatus.Frame, reader.TryRead(out var decodedFirst));
        Assert.Equal(first, decodedFirst);
        Assert.Equal(FrameReadStatus.NeedMoreData, reader.TryRead(out _));

        var second = Encoding.UTF8.GetBytes("{\"id\":2}");
        var third = Encoding.UTF8.GetBytes("{\"id\":3}");
        reader.Append(FrameCodec.Encode(second));
        reader.Append(FrameCodec.Encode(third));

        Assert.Equal(FrameReadStatus.Frame, reader.TryRead(out var decodedSecond));
        Assert.Equal(second, decodedSecond);
        Assert.Equal(FrameReadStatus.Frame, reader.TryRead(out var decodedThird));
        Assert.Equal(third, decodedThird);
        Assert.Equal(FrameReadStatus.NeedMoreData, reader.TryRead(out _));
    }

    [Fact]
    public void Reader_Rejects_Zero_And_Oversized_Length()
    {
        var reader = new FrameReader();

        reader.Append(new byte[] { 0, 0, 0, 0 });
        Assert.Equal(FrameReadStatus.Invalid, reader.TryRead(out _));
        Assert.Equal(0, reader.BufferedBytes);

        var oversizedLength = EasyTierDesktop.Contracts.Protocol.Protocol.MaxFrameBytes + 1;
        var oversized = new byte[]
        {
            (byte)(oversizedLength >> 24),
            (byte)(oversizedLength >> 16),
            (byte)(oversizedLength >> 8),
            (byte)oversizedLength,
        };
        reader.Append(oversized);
        Assert.Equal(FrameReadStatus.Invalid, reader.TryRead(out _));
        Assert.Equal(0, reader.BufferedBytes);
    }

    [Fact]
    public void ProtocolJson_Uses_CamelCase_And_String_Enums()
    {
        var settingsJson = JsonSerializer.Serialize(new AppSettings(), ProtocolJson.Options);
        Assert.Contains("\"themeMode\"", settingsJson);

        var stateJson = JsonSerializer.Serialize(RunState.Running, ProtocolJson.Options);
        Assert.Equal("\"running\"", stateJson);

        var element = ProtocolJson.ToElement(RunState.Error);
        Assert.Equal(RunState.Error, ProtocolJson.FromElement<RunState>(element));
    }
}
