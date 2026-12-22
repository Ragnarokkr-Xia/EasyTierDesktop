using System.Buffers.Binary;

namespace EasyTierDesktop.Contracts.Protocol;

public enum FrameReadStatus
{
    Frame,
    NeedMoreData,
    Invalid,
}

public static class FrameCodec
{
    public static byte[] Encode(ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "Frame payload must not be empty.");
        }

        if (payload.Length > Protocol.MaxFrameBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(payload),
                $"Frame payload exceeds {Protocol.MaxFrameBytes} bytes.");
        }

        var frame = new byte[Protocol.HeaderSize + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(0, Protocol.HeaderSize), (uint)payload.Length);
        payload.CopyTo(frame.AsSpan(Protocol.HeaderSize));
        return frame;
    }
}

public sealed class FrameReader
{
    private byte[] _buffer = Array.Empty<byte>();
    private int _length;

    public int BufferedBytes => _length;

    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        var required = _length + data.Length;
        if (required > _buffer.Length)
        {
            var capacity = _buffer.Length == 0 ? 256 : _buffer.Length;
            while (capacity < required)
            {
                capacity *= 2;
            }

            Array.Resize(ref _buffer, capacity);
        }

        data.CopyTo(_buffer.AsSpan(_length));
        _length = required;
    }

    public FrameReadStatus TryRead(out byte[] payload)
    {
        payload = Array.Empty<byte>();

        if (_length < Protocol.HeaderSize)
        {
            return FrameReadStatus.NeedMoreData;
        }

        var frameLength = BinaryPrimitives.ReadUInt32BigEndian(_buffer.AsSpan(0, Protocol.HeaderSize));
        if (frameLength == 0 || frameLength > Protocol.MaxFrameBytes)
        {
            Reset();
            return FrameReadStatus.Invalid;
        }

        var frameBytes = (int)frameLength;
        var totalLength = Protocol.HeaderSize + frameBytes;
        if (_length < totalLength)
        {
            return FrameReadStatus.NeedMoreData;
        }

        payload = new byte[frameBytes];
        Buffer.BlockCopy(_buffer, Protocol.HeaderSize, payload, 0, frameBytes);

        var remaining = _length - totalLength;
        if (remaining > 0)
        {
            Buffer.BlockCopy(_buffer, totalLength, _buffer, 0, remaining);
        }

        _length = remaining;
        return FrameReadStatus.Frame;
    }

    public void Reset()
    {
        _length = 0;
    }
}
