using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Detect only from the start of the original byte stream. Reading a page and
// editing a file use the same sample, even for a non-seekable generator.
internal static class AssetText
{
    internal const int SampleSize = 65536;

    static AssetText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal static Encoding Named(string name)
    {
        var code = name.Trim().ToLowerInvariant().Replace('_', '-') switch
        {
            "utf-8" or "utf8" => 65001,
            "utf-16" or "utf-16le" => 1200,
            "utf-16be" => 1201,
            "utf-32" or "utf-32le" => 12000,
            "utf-32be" => 12001,
            "gb18030" => 54936,
            "gbk" or "gb2312" => 936,
            "big5" => 950,
            "shift-jis" or "sjis" => 932,
            "euc-jp" => 51932,
            "euc-kr" => 51949,
            "iso-8859-1" or "latin1" => 28591,
            "windows-1252" => 1252,
            "windows-1251" => 1251,
            "us-ascii" or "ascii" => 20127,
            _ => throw new ArgumentException("Unsupported text encoding. Specify a supported encoding name.")
        };
        return Strict(code);
    }

    private static Encoding Strict(int code) => code switch
    {
        65001 => new UTF8Encoding(false, true),
        1200 or 1201 => new UnicodeEncoding(code == 1201, false, true),
        12000 or 12001 => new UTF32Encoding(code == 12001, false, true),
        _ => Encoding.GetEncoding(code, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
    };

    internal static (Encoding Encoding, int Skip) Resolve(ReadOnlySpan<byte> bytes, JsonObject args, bool more = false)
    {
        var explicitName = args.ContainsKey("encoding") ? Named(args.GetString("encoding")) : null;
        if (bytes.Length > SampleSize) { bytes = bytes[..SampleSize]; more = true; }
        var (code, size) = bytes switch
        {
            [0xef, 0xbb, 0xbf, ..] => (65001, 3),
            [0xff, 0xfe, 0, 0, ..] => (12000, 4),
            [0, 0, 0xfe, 0xff, ..] => (12001, 4),
            [0xff, 0xfe, ..] => (1200, 2),
            [0xfe, 0xff, ..] => (1201, 2),
            _ => (0, 0)
        };
        if (explicitName is not null) return (explicitName, code == explicitName.CodePage ? size : 0);
        if (code != 0) return (Strict(code), size);
        if (bytes.IsEmpty) return (Strict(65001), 0);
        if (bytes.Contains((byte)0))
        {
            // NUL-padded ASCII is also valid UTF-8. Check the byte lanes first.
            var odd = 0;
            var even = 0;
            for (var i = 1; i < bytes.Length; i += 2)
            {
                if (bytes[i] == 0) odd++;
                if (bytes[i - 1] == 0) even++;
            }
            if (odd > bytes.Length / 5 && even == 0) return (Strict(1200), 0);
            if (even > bytes.Length / 5 && odd == 0) return (Strict(1201), 0);
        }
        else
        {
            var utf8 = Strict(65001);
            try
            {
                utf8.GetDecoder().GetCharCount(bytes, flush: !more);
                return (utf8, 0);
            }
            catch (DecoderFallbackException) { }
        }
        var detected = UtfUnknown.CharsetDetector.DetectFromBytes(bytes).Detected;
        if (detected is { Confidence: >= 0.65f, Encoding: { } encoding } && encoding.CodePage != 65000)
            return (Strict(encoding.CodePage), 0);
        throw new InvalidDataException("Cannot determine the text encoding reliably. Specify encoding explicitly.");
    }
}
