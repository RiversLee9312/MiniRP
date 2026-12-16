using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Curl's full command language can supply more URLs, change hosts or load extra
// configuration. Reconstruct one transfer from a closed set of complete options.
internal static class PluginNetwork
{
    internal static AssetCommandInput Validate(PluginPackage package, AssetCommandInput request)
    {
        var source = request.Args;
        var reads = (request.ReadAssets ?? []).Select(x => x.Value).ToHashSet(StringComparer.Ordinal);
        var writes = (request.WriteAssets ?? []).Select(x => x.Value).ToHashSet(StringComparer.Ordinal);
        if (source.Length is 0 or > 120) throw new ArgumentException("Supply curl arguments.");
        List<string> args = ["--globoff", "--proto", "=http,https", "--max-redirs", "0"];
        string? target = null;
        var i = 0;

        string Next()
        {
            if (i >= source.Length || source[i].Contains('\0')) throw new ArgumentException("Invalid curl option value.");
            return source[i++];
        }
        void Url(string value)
        {
            if (target is not null || value.Contains('\\') || value.Any(char.IsControl) ||
                !PluginPackage.TryHttp(value, out var uri) ||
                !package.Manifest.GetArray("network").Any(origin => JsonValues.GetText(origin) == uri.GetLeftPart(UriPartial.Authority)))
                throw new UnauthorizedAccessException("Choose one HTTP(S) URL with a declared origin.");
            target = uri.AbsoluteUri;
        }
        while (i < source.Length)
        {
            var option = Next();
            if (option == "--url") { Url(Next()); continue; }
            if (!option.StartsWith('-')) { Url(option); continue; }
            args.Add(option);
            switch (option)
            {
                case "-I" or "--head" or "-i" or "--include" or "--show-headers" or "-s" or "--silent" or "-S" or "--show-error":
                case "-f" or "--fail" or "--fail-with-body" or "--compressed" or "--http1.1" or "--http2" or "--get" or "-G":
                    break;
                case "-X" or "--request":
                    var verb = Next().ToUpperInvariant();
                    if (verb is not ("GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS"))
                        throw new ArgumentException("Unsupported HTTP method.");
                    args.Add(verb);
                    break;
                case "-H" or "--header":
                    var header = Next();
                    var colon = header.IndexOf(':');
                    if (colon < 1 || header.Any(char.IsControl) ||
                        header[..colon].Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch == '-')) ||
                        header[..colon].ToLowerInvariant() is "host" or "content-length" or "transfer-encoding" or "connection" or "proxy-authorization")
                        throw new ArgumentException("Unsupported HTTP header.");
                    args.Add(header);
                    break;
                case "-d" or "--data" or "--data-binary" or "--json" or "--data-raw":
                    var data = Next();
                    if (option != "--data-raw" && data.StartsWith('@')) Input(data[1..]);
                    args.Add(data);
                    break;
                case "--upload-file" or "-T":
                    var input = Next();
                    Input(input);
                    args.Add(input);
                    break;
                case "-o" or "--output":
                    var output = Next();
                    if (!writes.Contains(output)) throw new UnauthorizedAccessException("Declare the output Asset.");
                    args.Add(output);
                    break;
                case "--connect-timeout" or "--max-time" or "-m" or "--range" or "-r":
                    var number = Next();
                    if (number.Length == 0 || number.Any(ch => !char.IsAsciiDigit(ch) && ch is not ('-' or '.' or ',')))
                        throw new ArgumentException("Expected a timeout or byte range.");
                    args.Add(number);
                    break;
                default: throw new UnauthorizedAccessException("Unsupported plugin curl option.");
            }
        }
        args.Add("--url");
        args.Add(target ?? throw new ArgumentException("Missing URL."));
        return request with { Args = [..args] };

        void Input(string url)
        {
            if (!reads.Contains(url) && !(url == "-" && request.StdinAsset is not null))
                throw new UnauthorizedAccessException("Declare the input Asset.");
        }
    }
}
