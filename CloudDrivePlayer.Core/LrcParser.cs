using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CloudDrivePlayer.Core;

public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\]")]
    private static partial Regex TimestampPattern();

    public static IReadOnlyList<LrcLine> Parse(string text)
    {
        var lines = new List<LrcLine>();
        foreach (var line in text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var matches = TimestampPattern().Matches(line);
            if (matches.Count == 0) continue;
            var content = TimestampPattern().Replace(line, "").Trim();
            foreach (Match match in matches)
            {
                var minutes = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                var seconds = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                var fraction = match.Groups[3].Value;
                var fractionMs = fraction.Length switch { 1 => int.Parse(fraction) * 100, 2 => int.Parse(fraction) * 10, 3 => int.Parse(fraction), _ => 0 };
                lines.Add(new LrcLine((minutes * 60L + seconds) * 1000 + fractionMs, content));
            }
        }
        return lines.OrderBy(item => item.TimeMilliseconds).ToArray();
    }

    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) return Encoding.UTF8.GetString(bytes[3..]);
        if (bytes.StartsWith(new byte[] { 0xFF, 0xFE })) return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.StartsWith(new byte[] { 0xFE, 0xFF })) return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        var utf8 = Encoding.UTF8.GetString(bytes);
        if (!utf8.Contains('\uFFFD')) return utf8;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936).GetString(bytes);
    }
}
