using System.Buffers.Binary;
using System.Text;

namespace CloudDrivePlayer.Core;

public sealed record AudioMetadata(string Title, string Artist, string Album, long? DurationMilliseconds, int? Bitrate, int? SampleRate);

public static class MetadataReader
{
    public static AudioMetadata Read(byte[] head, string fileName, long size = 0, byte[]? tail = null)
    {
        var title = Path.GetFileNameWithoutExtension(fileName);
        var artist = "未知艺术家";
        var album = "未知专辑";
        long? duration = null;
        int? bitrate = null;
        int? sampleRate = null;
        var offset = 0;
        if (head.Length >= 10 && Encoding.ASCII.GetString(head, 0, 3) == "ID3")
        {
            offset = Math.Min(head.Length, 10 + SyncSafe(head.AsSpan(6, 4)));
            var version = head[3];
            var frameOffset = 10;
            while (frameOffset + 10 <= offset)
            {
                var id = Encoding.ASCII.GetString(head, frameOffset, 4);
                var frameSize = version == 4 ? SyncSafe(head.AsSpan(frameOffset + 4, 4)) : BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(frameOffset + 4, 4));
                if (frameSize <= 0 || frameOffset + 10 + frameSize > offset) break;
                var value = DecodeTextFrame(head.AsSpan(frameOffset + 10, frameSize));
                if (!string.IsNullOrWhiteSpace(value))
                {
                    if (id == "TIT2") title = value;
                    else if (id == "TPE1") artist = value;
                    else if (id == "TALB") album = value;
                }
                frameOffset += 10 + frameSize;
            }
        }
        if (head.Length >= 12 && Encoding.ASCII.GetString(head, 0, 4) == "fLaC")
        {
            var cursor = 4;
            var last = false;
            while (!last && cursor + 4 <= head.Length)
            {
                var header = head[cursor++];
                last = (header & 0x80) != 0;
                var blockType = header & 0x7F;
                var blockLength = head[cursor] << 16 | head[cursor + 1] << 8 | head[cursor + 2];
                cursor += 3;
                if (cursor + blockLength > head.Length) break;
                if (blockType == 0 && blockLength >= 34)
                {
                    var packed = BinaryPrimitives.ReadUInt64BigEndian(head.AsSpan(cursor + 10, 8));
                    sampleRate = (int)(packed >> 44);
                    var totalSamples = packed & 0xFFFFFFFFF;
                    if (sampleRate > 0 && totalSamples > 0) duration = (long)(totalSamples * 1000d / sampleRate);
                    break;
                }
                if (blockType == 4 && blockLength > 8)
                {
                    var commentLength = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(cursor + 4, 4));
                    if (commentLength > 0 && cursor + 8 + commentLength <= cursor + blockLength)
                    {
                        var comments = Encoding.UTF8.GetString(head, cursor + 8, commentLength).Split('\0');
                        foreach (var comment in comments)
                        {
                            var separator = comment.IndexOf('=');
                            if (separator <= 0) continue;
                            var key = comment[..separator].ToUpperInvariant();
                            var value = comment[(separator + 1)..];
                            if (key == "TITLE") title = value;
                            else if (key is "ARTIST" or "ALBUMARTIST") artist = value;
                            else if (key == "ALBUM") album = value;
                        }
                    }
                }
                cursor += blockLength;
            }
        }
        if (head.Length >= 12 && Encoding.ASCII.GetString(head, 0, 4) == "RIFF" && Encoding.ASCII.GetString(head, 8, 4) == "WAVE")
        {
            for (var cursor = 12; cursor + 8 <= head.Length;)
            {
                var chunk = Encoding.ASCII.GetString(head, cursor, 4);
                var length = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(cursor + 4, 4));
                if (length < 0 || cursor + 8L + length > head.Length) break;
                if (chunk == "fmt " && length >= 16)
                {
                    sampleRate = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(cursor + 12, 4));
                    var byteRate = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(cursor + 16, 4));
                    bitrate = byteRate > 0 ? byteRate * 8 : null;
                }
                cursor += 8 + length + (length & 1);
            }
        }
        if (head.Length >= offset + 4)
        {
            for (var i = offset; i + 4 <= head.Length && i < offset + 65536; i++)
            {
                if (head[i] != 0xFF || (head[i + 1] & 0xE0) != 0xE0) continue;
                var versionBits = (head[i + 1] >> 3) & 3;
                var layerBits = (head[i + 1] >> 1) & 3;
                var bitrateIndex = (head[i + 2] >> 4) & 15;
                var sampleIndex = (head[i + 2] >> 2) & 3;
                if (versionBits == 1 || layerBits == 0 || bitrateIndex is 0 or 15 || sampleIndex == 3) continue;
                var rates = versionBits == 3 ? new[] { 44100, 48000, 32000 } : versionBits == 2 ? new[] { 22050, 24000, 16000 } : new[] { 11025, 12000, 8000 };
                var layer = 4 - layerBits;
                var kbps = (versionBits, layer) switch
                {
                    (3, 1) => new[] { 0, 32, 64, 96, 128, 160, 192, 224, 256, 320, 384, 448, 512, 576, 640 },
                    (3, 2) => new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 },
                    (3, 3) => new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 },
                    _ => new[] { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 }
                };
                bitrate = kbps[bitrateIndex] * 1000;
                sampleRate = rates[sampleIndex];
                if (bitrate > 0 && size > 0) duration = Math.Max(1, (long)(size * 8_000d / bitrate));
                break;
            }
        }
        if (fileName.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) && tail is { Length: >= 128 } && tail.AsSpan(tail.Length - 128, 3).SequenceEqual("TAG"u8))
        {
            var tag = tail.AsSpan(tail.Length - 128, 128);
            var id3v1Title = ReadId3v1Field(tag.Slice(3, 30), title);
            var id3v1Artist = ReadId3v1Field(tag.Slice(33, 30), artist);
            var id3v1Album = ReadId3v1Field(tag.Slice(63, 30), album);
            if (title == Path.GetFileNameWithoutExtension(fileName)) title = id3v1Title;
            if (artist == "未知艺术家") artist = id3v1Artist;
            if (album == "未知专辑") album = id3v1Album;
        }
        return new AudioMetadata(title, artist, album, duration, bitrate, sampleRate);
    }

    private static string ReadId3v1Field(ReadOnlySpan<byte> value, string fallback)
    {
        var text = Encoding.Latin1.GetString(value).TrimEnd('\0', ' ');
        return string.IsNullOrWhiteSpace(text) ? fallback : text;
    }

    private static int SyncSafe(ReadOnlySpan<byte> value) => (value[0] & 0x7F) << 21 | (value[1] & 0x7F) << 14 | (value[2] & 0x7F) << 7 | value[3] & 0x7F;

    private static string DecodeTextFrame(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 2) return "";
        var encoding = frame[0];
        var data = frame[1..];
        try
        {
            var decoder = encoding switch { 1 => Encoding.Unicode, 2 => Encoding.BigEndianUnicode, 3 => Encoding.UTF8, _ => Encoding.Latin1 };
            return decoder.GetString(data).Trim('\0', ' ', '\uFEFF');
        }
        catch { return ""; }
    }
}
