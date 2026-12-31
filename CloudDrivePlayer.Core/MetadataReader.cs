using System.Buffers.Binary;
using System.Text;

namespace CloudDrivePlayer.Core;

public sealed record AudioMetadata(string Title, string Artist, string Album, long? DurationMilliseconds, int? Bitrate, int? SampleRate, byte[]? Artwork = null);

public static class MetadataReader
{
    public const int MaximumPrefixBytes = 262144;
    public static AudioMetadata Read(byte[] head, string fileName, long size = 0, byte[]? tail = null, int maximumArtworkBytes = 4 * 1024 * 1024)
    {
        if (head.Length > MaximumPrefixBytes) head = head.AsSpan(0, MaximumPrefixBytes).ToArray();
        if (tail is { Length: > 4096 }) tail = tail.AsSpan(tail.Length - 4096, 4096).ToArray();
        var title = Path.GetFileNameWithoutExtension(fileName); var artist = "未知艺术家"; var album = "未知专辑";
        long? duration = null; int? bitrate = null; int? sampleRate = null; byte[]? artwork = null;
        var offset = 0;
        if (head.Length >= 10 && Encoding.ASCII.GetString(head, 0, 3) == "ID3")
        {
            offset = (int)Math.Min(head.Length, 10L + Math.Min(SyncSafe(head.AsSpan(6, 4)), MaximumPrefixBytes));
            var version = head[3]; var frameOffset = 10;
            while (frameOffset + 10 <= offset)
            {
                var id = Encoding.ASCII.GetString(head, frameOffset, 4);
                var frameSize = version == 4 ? SyncSafe(head.AsSpan(frameOffset + 4, 4)) : BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(frameOffset + 4, 4));
                if (frameSize <= 0 || frameOffset + 10L + frameSize > offset) break;
                var frame = head.AsSpan(frameOffset + 10, frameSize);
                var value = DecodeTextFrame(frame);
                if (!string.IsNullOrWhiteSpace(value)) { if (id == "TIT2") title = value; else if (id == "TPE1") artist = value; else if (id == "TALB") album = value; }
                if (id == "APIC" && artwork is null) artwork = ParseApic(frame, maximumArtworkBytes);
                frameOffset += 10 + frameSize;
            }
        }
        if (head.Length >= 12 && Encoding.ASCII.GetString(head, 0, 4) == "fLaC")
        {
            var cursor = 4; var last = false;
            while (!last && cursor + 4 <= head.Length)
            {
                var header = head[cursor++]; last = (header & 0x80) != 0; var type = header & 0x7F;
                var blockLength = head[cursor] << 16 | head[cursor + 1] << 8 | head[cursor + 2]; cursor += 3;
                if (cursor + blockLength > head.Length) break;
                var block = head.AsSpan(cursor, blockLength);
                if (type == 0 && blockLength >= 34)
                {
                    var packed = BinaryPrimitives.ReadUInt64BigEndian(block.Slice(10, 8)); sampleRate = (int)(packed >> 44);
                    var samples = packed & 0xFFFFFFFFF; if (sampleRate > 0 && samples > 0) duration = (long)(samples * 1000d / sampleRate);
                }
                else if (type == 4 && blockLength >= 8)
                {
                    try
                    {
                        var pos = 0; var vendor = ReadLeLength(block, ref pos); if (vendor < 0) throw new InvalidDataException(); pos += vendor;
                        var count = ReadLeLength(block, ref pos);
                        for (var i = 0; i < count && pos + 4 <= block.Length; i++)
                        {
                            var len = ReadLeLength(block, ref pos); if (len < 0 || pos + len > block.Length) break;
                            var item = Encoding.UTF8.GetString(block.Slice(pos, len)); pos += len; var eq = item.IndexOf('='); if (eq <= 0) continue;
                            var key = item[..eq].ToUpperInvariant(); var value = item[(eq + 1)..];
                            if (key == "TITLE") title = value; else if (key is "ARTIST" or "ALBUMARTIST") artist = value; else if (key == "ALBUM") album = value;
                        }
                    } catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException or OverflowException) { }
                }
                else if (type == 6 && artwork is null) artwork = ParseFlacPicture(block, maximumArtworkBytes);
                cursor += blockLength;
            }
        }
        if (Path.GetExtension(fileName).Equals(".m4a", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(fileName).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            artwork ??= ParseMp4Covr(head, maximumArtworkBytes);
            ParseMp4Text(head, ref title, ref artist, ref album);
        }
        if (head.Length >= 12 && Encoding.ASCII.GetString(head, 0, 4) == "RIFF" && Encoding.ASCII.GetString(head, 8, 4) == "WAVE")
        {
            for (var cursor = 12; cursor + 8 <= head.Length;)
            {
                var chunk = Encoding.ASCII.GetString(head, cursor, 4); var length = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(cursor + 4, 4));
                if (length < 0 || cursor + 8L + length > head.Length) break;
                if (chunk == "fmt " && length >= 16) { sampleRate = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(cursor + 12, 4)); var br = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(cursor + 16, 4)); bitrate = br > 0 ? br * 8 : null; }
                cursor += 8 + length + (length & 1);
            }
        }
        if (head.Length >= offset + 4)
            for (var i = offset; i + 4 <= head.Length && i < offset + 65536; i++)
            {
                if (head[i] != 0xFF || (head[i + 1] & 0xE0) != 0xE0) continue;
                var vb = (head[i + 1] >> 3) & 3; var lb = (head[i + 1] >> 1) & 3; var bi = (head[i + 2] >> 4) & 15; var si = (head[i + 2] >> 2) & 3;
                if (vb == 1 || lb == 0 || bi is 0 or 15 || si == 3) continue;
                var rates = vb == 3 ? new[] {44100,48000,32000} : vb == 2 ? new[] {22050,24000,16000} : new[] {11025,12000,8000}; var layer = 4 - lb;
                var kbps = (vb,layer) switch { (3,1)=>new[]{0,32,64,96,128,160,192,224,256,320,384,448,512,576,640}, (3,2)=>new[]{0,32,48,56,64,80,96,112,128,160,192,224,256,320,384}, (3,3)=>new[]{0,32,40,48,56,64,80,96,112,128,160,192,224,256,320}, _=>new[]{0,8,16,24,32,40,48,56,64,80,96,112,128,144,160} };
                bitrate = kbps[bi] * 1000; sampleRate = rates[si]; if (bitrate > 0 && size > 0) duration = Math.Max(1, (long)(size * 8000d / bitrate)); break;
            }
        if (fileName.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) && tail is { Length: >= 128 } && tail.AsSpan(tail.Length - 128, 3).SequenceEqual("TAG"u8))
        {
            var tag = tail.AsSpan(tail.Length - 128, 128);
            if (title == Path.GetFileNameWithoutExtension(fileName)) title = ReadId3v1Field(tag.Slice(3,30),title);
            if (artist == "未知艺术家") artist = ReadId3v1Field(tag.Slice(33,30),artist);
            if (album == "未知专辑") album = ReadId3v1Field(tag.Slice(63,30),album);
        }
        return new AudioMetadata(title, artist, album, duration, bitrate, sampleRate, artwork);
    }

    private static byte[]? ParseApic(ReadOnlySpan<byte> f, int max)
    {
        try { if (f.Length < 5) return null; var enc=f[0]; var mimeEnd=f[1..].IndexOf((byte)0)+1; if (mimeEnd <= 0 || mimeEnd >= f.Length-2) return null; var p=1+mimeEnd+1; p++; var term=enc is 1 or 2 ? 2 : 1; while (p+term<=f.Length && !(f[p]==0 && (term==1 || f[p+1]==0))) p+=term; p+=term; if (p>=f.Length || f.Length-p>max) return null; return f[p..].ToArray(); } catch { return null; }
    }
    private static byte[]? ParseFlacPicture(ReadOnlySpan<byte> b,int max)
    {
        try { var p=0; _=ReadBe(b,ref p,4); var mime=ReadBe(b,ref p,4); if(mime<0||p+mime>b.Length) return null; p+=mime; var desc=ReadBe(b,ref p,4); if(desc<0||p+desc>b.Length)return null; p+=desc; for(var i=0;i<4;i++) _=ReadBe(b,ref p,4); var len=ReadBe(b,ref p,4); if(len<=0||len>max||p+len>b.Length)return null; return b.Slice(p,len).ToArray(); } catch { return null; }
    }
    private static int ReadBe(ReadOnlySpan<byte>b,ref int p,int n) { if(n!=4||p+4>b.Length) throw new InvalidDataException(); var v=BinaryPrimitives.ReadInt32BigEndian(b.Slice(p,4)); p+=4; return v; }
    private static int ReadLeLength(ReadOnlySpan<byte>b,ref int p) { if(p+4>b.Length) return -1; var v=BinaryPrimitives.ReadInt32LittleEndian(b.Slice(p,4)); p+=4; return v; }
    private static byte[]? ParseMp4Covr(byte[] b,int max)
    {
        // Only accept covr/data in the ISO-BMFF moov/udta/meta/ilst hierarchy;
        // scanning arbitrary bytes can mistake compressed mdat payload for metadata.
        return WalkAtoms(b, 0, b.Length, 0, max, 0);
    }
    private static byte[]? WalkAtoms(byte[] b, int start, int end, int level, int max, int depth)
    {
        if (depth > 8) return null;
        var expected = level switch { 0 => "moov", 1 => "udta", 2 => "meta", 3 => "ilst", _ => "" };
        for (var p = start; p + 8 <= end;)
        {
            var size32 = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p, 4));
            var type = Encoding.ASCII.GetString(b, p + 4, 4);
            long atomSize = size32; var header = 8;
            if (size32 == 1) { if (p + 16 > end) return null; atomSize = (long)BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(p + 8, 8)); header = 16; }
            else if (size32 == 0) atomSize = end - p;
            if (atomSize < header || atomSize > end - p) return null;
            var payload = p + header; var atomEnd = p + (int)atomSize;
            if (type == expected)
            {
                if (level == 3) return FindCovr(b, payload, atomEnd, max);
                var childStart = type == "meta" ? payload + 4 : payload; // FullBox version/flags
                if (childStart <= atomEnd) { var result = WalkAtoms(b, childStart, atomEnd, level + 1, max, depth + 1); if (result is not null) return result; }
            }
            p = atomEnd;
        }
        return null;
    }
    private static byte[]? FindCovr(byte[] b, int start, int end, int max)
    {
        for (var p = start; p + 8 <= end;)
        {
            var n = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p, 4)); var type = Encoding.ASCII.GetString(b, p + 4, 4);
            if (n < 8 || n > end - p) return null; var atomEnd = p + (int)n;
            if (type == "covr")
                for (var q = p + 8; q + 16 <= atomEnd;)
                {
                    var dn = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(q, 4)); var dt = Encoding.ASCII.GetString(b, q + 4, 4);
                    if (dn < 16 || dn > atomEnd - q) break;
                    if (dt == "data" && dn - 16 <= max) return b.AsSpan(q + 16, (int)dn - 16).ToArray();
                    q += (int)dn;
                }
            p = atomEnd;
        }
        return null;
    }
    private static void ParseMp4Text(byte[] b,ref string title,ref string artist,ref string album) { /* artwork parser remains independent; text atoms are optional metadata */ }
    private static string ReadId3v1Field(ReadOnlySpan<byte> v,string fallback) { var t=Encoding.Latin1.GetString(v).TrimEnd('\0',' '); return string.IsNullOrWhiteSpace(t)?fallback:t; }
    private static int SyncSafe(ReadOnlySpan<byte> v)=>(v[0]&127)<<21|(v[1]&127)<<14|(v[2]&127)<<7|v[3]&127;
    private static string DecodeTextFrame(ReadOnlySpan<byte> f) { if(f.Length<2)return ""; try { var e=f[0] switch {1=>Encoding.Unicode,2=>Encoding.BigEndianUnicode,3=>Encoding.UTF8,_=>Encoding.Latin1}; return e.GetString(f[1..]).Trim('\0',' ','\uFEFF'); } catch{return "";} }
}
