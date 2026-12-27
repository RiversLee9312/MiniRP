using System.ComponentModel;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

internal static class AgentMediaSampler
{
    private const string MediaFormats = "mov,matroska,webm,mp3,wav,aac,ogg,flac,mpeg,mpegts,avi,flv,asf";
    private const string ImageFormats = "image2,png_pipe,jpeg_pipe,webp_pipe,bmp_pipe,tiff_pipe,gif,mov";
    internal const int MaxProcessOutputBytes = 16 * 1024 * 1024;
    internal const long MaxSampleAssetBytes = 128L * 1024 * 1024;
    private const long PreviewWebpThreshold = 10_000_000;
    public static async Task<JsonObject> Sample(string directory, JsonObject request, CancellationToken ct)
    {
        var input = PathFor(directory, request.GetString("source"), "asset-source-");
        var output = PathFor(directory, request.GetString("output"), "asset-sample-");
        if (!File.Exists(input) || File.Exists(output)) throw new IOException("Invalid media sample files.");
        var kind = request.GetString("mode");
        var heif = request.GetString("mime") is "image/heic" or "image/heif";
        if (kind == "pdf_metadata") return await PdfMetadata(input, ct);
        if (kind is "image_metadata" or "video_metadata") return await MediaMetadata(kind, input, ct);
        if (kind is "image_decode" or "image_encode") return await Image(kind, input, output, request, ct);
        var viewport = ImageViewport.Read(request);
        var start = Seconds(Math.Max(0, request.GetInt32("start_ms")));
        var length = Seconds(Math.Clamp(request.GetInt32("duration_ms", 10000), 100, 30000));
        if (kind == "pdf_page")
            return await PreviewPdf(input, output, Math.Max(1, request.GetInt32("page", 1)), viewport, ct);
        if (kind == "image_preview" && heif)
            return await PreviewHeif(input, output, ct, viewport);
        if (kind is "image_preview" or "video_frame")
            return await PreviewRaster(input, output, kind == "video_frame", start, viewport, ct);
        if (kind == "pdf_create_page")
        {
            if (OperatingSystem.IsMacOS()) await RunPdf(["create", input, output], ct);
            else await Run("img2pdf", ["--output", output, input], ct);
        }
        else if (kind is "audio_clip" or "video_encode")
        {
            string[] common = ["-nostdin", "-v", "error", "-protocol_whitelist", "file,pipe",
                "-format_whitelist", MediaFormats, "-ss", start, "-i", input];
            string[] sample = kind switch
            {
                "video_encode" => ["-map", "0:v:0", "-map", "0:a:0?", "-t", length, "-c:v", "libx264", "-pix_fmt", "yuv420p",
                    "-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2", "-c:a", "aac", "-movflags", "+faststart", "-f", "mp4"],
                _ => ["-map", "0:a:0", "-t", length, "-ar", "24000", "-ac", "1", "-c:a", "pcm_s16le", "-f", "wav"]
            };
            await Run("ffmpeg", [.. common, .. sample, output], ct, (input, output));
        }
        else throw new ArgumentException("Unknown asset sample mode.");
        if (!File.Exists(output) || new FileInfo(output).Length == 0) throw new IOException("No media at the requested position.");
        return new() { ["mime"] = kind switch
        {
            "audio_clip" => "audio/wav", "video_encode" => "video/mp4", "pdf_create_page" => "application/pdf", _ => "image/png"
        } };
    }

    internal static async Task<JsonObject> PreviewHeif(string input, string output, CancellationToken ct, ImageViewport? viewport = null)
    {
        var metadata = await MediaMetadata("image_metadata", input, ct);
        var sourceWidth = metadata.GetInt32("width");
        var sourceHeight = metadata.GetInt32("height");
        viewport?.RequireInside(sourceWidth, sourceHeight);
        var crop = viewport is { } rect ? FormattableString.Invariant($"crop={rect.Width}:{rect.Height}:{rect.X}:{rect.Y}:exact=1,") : "";
        var (width, height) = Fit(viewport?.Width ?? sourceWidth, viewport?.Height ?? sourceHeight, ImageViewport.MaxSide);
        await Run("ffmpeg", ["-nostdin", "-v", "error", "-protocol_whitelist", "file,pipe",
            "-format_whitelist", ImageFormats, "-noautorotate", "-i", input, "-map", "0:v:0", "-frames:v", "1",
            "-vf", FormattableString.Invariant($"{crop}scale={width}:{height}"), "-c:v", "mjpeg", "-q:v", "4",
            "-f", "image2", "-update", "1", output], ct, (input, output));
        if (!File.Exists(output) || new FileInfo(output).Length == 0) throw new IOException("The HEIF preview is unavailable.");
        return new() { ["mime"] = "image/jpeg", ["width"] = width, ["height"] = height,
            ["source_width"] = sourceWidth, ["source_height"] = sourceHeight };
    }

    private static async Task<JsonObject> PreviewRaster(string input, string output, bool video, string start,
        ImageViewport? viewport, CancellationToken ct)
    {
        var metadata = await MediaMetadata(video ? "video_metadata" : "image_metadata", input, ct);
        var width = metadata.GetInt32("width");
        var height = metadata.GetInt32("height");
        if (width < 1 || height < 1) throw new IOException("Image dimensions are unavailable.");
        if (video && Math.Abs(metadata.GetInt32("rotation_degrees")) % 180 == 90) (width, height) = (height, width);
        viewport?.RequireInside(width, height);
        var crop = viewport is { } view ? FormattableString.Invariant($"crop={view.Width}:{view.Height}:{view.X}:{view.Y}:exact=1,") : "";
        const int limit = ImageViewport.MaxSide;
        var scale = FormattableString.Invariant($"scale=w='min(iw,{limit})':h='min(ih,{limit})':force_original_aspect_ratio=decrease");
        await Run("ffmpeg", ["-nostdin", "-v", "error", "-protocol_whitelist", "file,pipe",
            "-format_whitelist", video ? MediaFormats : ImageFormats, .. video ? new[] { "-ss", start } : ["-noautorotate"],
            "-i", input, "-map", "0:v:0", "-frames:v", "1", "-vf", crop + scale,
            "-f", "image2", "-update", "1", "-c:v", "png", output], ct, (input, output));
        return await FinishPreview(output, width, height, ct);
    }

    private static async Task<JsonObject> PreviewPdf(string input, string output, int index,
        ImageViewport? viewport, CancellationToken ct)
    {
        var page = index.ToString(CultureInfo.InvariantCulture);
        if (OperatingSystem.IsMacOS())
        {
            var pageSize = JsonValues.ParseObject(await RunPdf(["page", input, page], ct));
            var pageWidth = pageSize.GetInt32("width");
            var pageHeight = pageSize.GetInt32("height");
            var region = viewport ?? new ImageViewport(0, 0, pageWidth, pageHeight);
            region.RequireInside(pageWidth, pageHeight);
            var limit = viewport is null ? 1400 : ImageViewport.MaxSide;
            var scale = (double)limit / Math.Max(region.Width, region.Height);
            string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
            int Pixels(int points) => Math.Clamp((int)Math.Round(points * scale), 1, limit);
            await RunPdf(["render", input, page, output, Number(region.X), Number(region.Y), Number(region.Width),
                Number(region.Height), Number(Pixels(region.Width)), Number(Pixels(region.Height))], ct);
            return await FinishPreview(output, pageWidth, pageHeight, ct, preservePng: true);
        }
        var metadata = await Run("pdfinfo", ["-f", page, "-l", page, "-box", input], ct);
        var size = Regex.Match(metadata, @"^Page(?:\s+\d+)?\s+size:\s+([0-9.]+) x ([0-9.]+) pts", RegexOptions.Multiline);
        if (!size.Success) throw new IOException("PDF page dimensions are unavailable.");
        var width = double.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture);
        var height = double.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture);
        var rotation = Regex.Match(metadata, @"^Page(?:\s+\d+)?\s+rot:\s+(90|270)\s*$", RegexOptions.Multiline);
        if (rotation.Success) (width, height) = (height, width);
        var sourceWidth = (int)Math.Ceiling(width);
        var sourceHeight = (int)Math.Ceiling(height);
        viewport?.RequireInside(sourceWidth, sourceHeight);
        string[] dimensions = ["-scale-to", "1400"];
        if (viewport is { } rect)
        {
            var scale = (double)ImageViewport.MaxSide / Math.Max(rect.Width, rect.Height);
            string Pixels(int points) => Math.Round(points * scale).ToString(CultureInfo.InvariantCulture);
            dimensions = ["-r", (72d * scale).ToString("G17", CultureInfo.InvariantCulture),
                "-x", Pixels(rect.X), "-y", Pixels(rect.Y), "-W", Pixels(rect.Width), "-H", Pixels(rect.Height)];
        }
        var png = output + ".png";
        try
        {
            await Run("pdftoppm", ["-f", page, "-l", page, "-cropbox", .. dimensions, "-singlefile", "-png", input, output], ct);
            File.Move(png, output);
        }
        finally { File.Delete(png); }
        return await FinishPreview(output, sourceWidth, sourceHeight, ct, preservePng: true);
    }

    internal static async Task<JsonObject> FinishPreview(string output, int sourceWidth, int sourceHeight, CancellationToken ct,
        bool preservePng = false)
    {
        byte[] header = new byte[24];
        await using (var png = File.OpenRead(output)) await png.ReadExactlyAsync(header, ct);
        var width = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16));
        var height = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20));
        if (width is < 1 or > ImageViewport.MaxSide || height is < 1 or > ImageViewport.MaxSide)
            throw new IOException("Invalid image preview dimensions.");
        var length = new FileInfo(output).Length;
        if (preservePng && length > MaxSampleAssetBytes)
            throw new IOException("The rendered PDF page PNG exceeds the 128 MiB Asset size limit.");
        var mime = "image/png";
        if (!preservePng && length > PreviewWebpThreshold)
        {
            var webp = output + ".webp";
            try
            {
                await Run("ffmpeg", ["-nostdin", "-v", "error", "-protocol_whitelist", "file,pipe",
                    "-format_whitelist", "png_pipe", "-i", output, "-frames:v", "1", "-c:v", "libwebp", "-quality", "90", "-f", "webp", webp], ct, (output, webp));
                File.Move(webp, output, overwrite: true);
                mime = "image/webp";
            }
            finally { File.Delete(webp); }
        }
        return new() { ["mime"] = mime, ["width"] = width, ["height"] = height,
            ["source_width"] = sourceWidth, ["source_height"] = sourceHeight };
    }

    private static (int Width, int Height) Fit(int width, int height, int maxSide)
    {
        if (width < 1 || height < 1) throw new IOException("Unable to decode image.");
        var scale = Math.Min(1d, (double)maxSide / Math.Max(width, height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    private static async Task<JsonObject> Image(string kind, string input, string output, JsonObject request, CancellationToken ct)
    {
        var metadata = await MediaMetadata("image_metadata", input, ct);
        var maxSide = Math.Clamp(request.GetInt32("max_side", 2048), 1, ImageViewport.MaxSide);
        var (width, height) = Fit(metadata.GetInt32("width"), metadata.GetInt32("height"), maxSide);
        string[] options = ["-nostdin", "-v", "error", "-protocol_whitelist", "file,pipe",
            "-format_whitelist", ImageFormats, "-noautorotate", "-i", input, "-frames:v", "1", "-vf", $"scale={width}:{height}"];
        if (kind == "image_decode")
        {
            await Run("ffmpeg", [.. options, "-pix_fmt", "rgba", "-f", "rawvideo", output], ct,
                (input, output));
            return new() { ["mime"] = "application/octet-stream", ["width"] = width, ["height"] = height, ["pixel_format"] = "rgba8" };
        }
        var format = request.GetString("format");
        var codec = format switch { "png" => "png", "jpeg" => "mjpeg", "webp" => "libwebp", _ => throw new ArgumentException("Unsupported image format.") };
        var quality = Math.Clamp(request.GetInt32("quality", 90), 1, 100);
        string[] tuning = format switch
        {
            "jpeg" => ["-q:v", (31 - 29 * quality / 100).ToString(CultureInfo.InvariantCulture)],
            "webp" => ["-quality", quality.ToString(CultureInfo.InvariantCulture)],
            _ => []
        };
        await Run("ffmpeg", [.. options, "-c:v", codec, .. tuning, "-f", "image2", "-update", "1", output], ct,
            (input, output));
        return new() { ["mime"] = "image/" + format };
    }

    private static string Seconds(int milliseconds) => (milliseconds / 1000d).ToString("0.###", CultureInfo.InvariantCulture);

    private static async Task<JsonObject> PdfMetadata(string input, CancellationToken ct)
    {
        if (OperatingSystem.IsMacOS()) return JsonValues.ParseObject(await RunPdf(["metadata", input], ct));
        var details = await Run("pdfinfo", ["-enc", "UTF-8", input], ct);
        return ParsePdfMetadata(details);
    }

    private static readonly (string Label, string Prefix, string? Key, bool Multiline)[] PdfInfoFields = CreatePdfInfoFields();

    private static (string Label, string Prefix, string? Key, bool Multiline)[] CreatePdfInfoFields()
    {
        static (string Label, string Prefix, string? Key, bool Multiline) Field(string label, string? key, bool multiline) =>
            (label, (label + ":").PadRight(17), key, multiline);
        return
        [
            Field("Title", "title", true),
            Field("Subject", "subject", true),
            Field("Keywords", null, true),
            Field("Author", "author", true),
            Field("Creator", "creator", true),
            Field("Producer", "producer", true),
            Field("CreationDate", null, true),
            Field("ModDate", null, true),
            Field("Custom Metadata", null, false),
            Field("Metadata Stream", null, false),
            Field("Tagged", null, false),
            Field("UserProperties", null, false),
            Field("Suspects", null, false),
            Field("Form", null, false),
            Field("JavaScript", null, false),
            Field("Pages", "page_count", false),
            Field("Encrypted", "encrypted", false),
            Field("Page size", "page_size", false),
            Field("Page rot", null, false),
            Field("File size", null, false),
            Field("Optimized", "linearized", false),
            Field("PDF version", "pdf_version", false),
        ];
    }

    internal static JsonObject ParsePdfMetadata(string details)
    {
        var result = new JsonObject();
        var rawLines = details.Split('\n');
        var lineCount = rawLines.Length - (details.EndsWith('\n') ? 1 : 0);
        var lines = new string[lineCount];
        for (var i = 0; i < lineCount; i++)
        {
            var line = rawLines[i];
            lines[i] = line.EndsWith('\r') ? line[..^1] : line;
        }
        var padded = lines.Any(line => PdfInfoFields.Any(field => line.StartsWith(field.Prefix, StringComparison.Ordinal)));
        var pending = new StringBuilder();
        string? pendingKey = null;
        void Flush()
        {
            if (pendingKey is null) return;
            var text = pending.ToString();
            if (!padded) text = text.Trim();
            result[pendingKey] = pendingKey == "page_count" &&
                int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                ? JsonValue.Create(number) : JsonValue.Create(text);
            pending.Clear();
            pendingKey = null;
        }
        foreach (var line in lines)
        {
            if (MatchPdfInfoField(line, padded) is { } field)
            {
                Flush();
                var value = padded
                    ? line[field.Prefix.Length..]
                    : line[(field.Label.Length + 1)..];
                if (field.Multiline)
                {
                    if (field.Key is not null)
                    {
                        pendingKey = field.Key;
                        pending.Append(value);
                    }
                    continue;
                }
                if (field.Key is null) continue;
                var text = value.Trim();
                result[field.Key] = field.Key == "page_count" &&
                    int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
                    ? JsonValue.Create(count) : JsonValue.Create(text);
                continue;
            }
            if (pendingKey is not null) pending.Append('\n').Append(line);
        }
        Flush();
        return result;
    }

    private static (string Label, string Prefix, string? Key, bool Multiline)? MatchPdfInfoField(string line, bool padded)
    {
        foreach (var field in PdfInfoFields)
        {
            if (padded)
            {
                if (line.StartsWith(field.Prefix, StringComparison.Ordinal)) return field;
            }
            else if (line.StartsWith(field.Label + ":", StringComparison.Ordinal)) return field;
        }
        return null;
    }

    private static async Task<JsonObject> MediaMetadata(string kind, string input, CancellationToken ct)
    {
        var formats = kind == "image_metadata" ? ImageFormats : MediaFormats;
        var json = await Run("ffprobe", ["-v", "error", "-protocol_whitelist", "file,pipe", "-format_whitelist", formats,
            "-show_entries", "stream=codec_type,codec_name,width,height,r_frame_rate:stream_side_data=rotation:format=duration,bit_rate,format_name",
            "-of", "json", input], ct, (input, null));
        var metadata = JsonValues.ParseObject(json);
        var video = metadata.GetArray("streams").FirstOrDefault(stream => stream.GetString("codec_type") == "video")
            ?? throw new IOException("Image or video metadata is unavailable.");
        var result = new JsonObject
        {
            ["width"] = video.GetInt32("width"), ["height"] = video.GetInt32("height"), ["codec"] = video.GetString("codec_name"),
            ["format"] = metadata.GetObject("format").GetString("format_name")
        };
        if (kind == "video_metadata")
        {
            var format = metadata.GetObject("format");
            result["has_audio"] = metadata.GetArray("streams").Any(stream => stream.GetString("codec_type") == "audio");
            if (double.TryParse(format.GetString("duration"), CultureInfo.InvariantCulture, out var seconds) && double.IsFinite(seconds))
                result["duration_ms"] = Math.Round(seconds * 1000);
            if (long.TryParse(format.GetString("bit_rate"), CultureInfo.InvariantCulture, out var bitRate))
                result["bit_rate"] = bitRate;
            result["frame_rate"] = video.GetString("r_frame_rate");
        }
        if (video.GetArray("side_data_list").FirstOrDefault() is { } rotation)
            result["rotation_degrees"] = rotation.GetInt32("rotation");
        return result;
    }

    private static string PathFor(string directory, string id, string prefix)
    {
        if (!id.StartsWith(prefix, StringComparison.Ordinal) || id.Length <= prefix.Length ||
            id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new ArgumentException("Invalid media sample file.");
        return Path.Combine(directory, id);
    }

    private static Task<string> RunPdf(string[] arguments, CancellationToken ct)
    {
        var helper = Path.Combine(AppContext.BaseDirectory, "media", "minirp-pdf");
        if (!File.Exists(helper)) throw new IOException("Install the MiniRP build with the macOS PDF runtime.");
        return Run(helper, arguments, ct);
    }

    private static async Task<string> Run(string program, string[] arguments, CancellationToken ct,
        (string Input, string? Output)? assets = null)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            RedirectStandardOutput = true };
        if (assets is { } media)
        {
            var executable = AssetCommandHost.Executable(program);
            if (!File.Exists(executable)) throw new IOException($"Install the MiniRP build with the {program} runtime.");
            start.FileName = executable;
            start.WorkingDirectory = Path.GetDirectoryName(media.Input)!;
            start.Environment.Remove("FFREPORT");
            if (OperatingSystem.IsLinux()) start.Environment["LD_LIBRARY_PATH"] = Path.GetDirectoryName(executable);
            var inputUrl = Bind(0, media.Input, write: false);
            var outputUrl = media.Output is null ? null : Bind(1, media.Output, write: true);
            start.Environment.Remove(media.Output is null ? "MINIRP_MEDIA_URL_1" : "MINIRP_MEDIA_URL_2");
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument == media.Input ? inputUrl : argument == media.Output ? outputUrl! : argument);
            string Bind(int index, string path, bool write)
            {
                var url = "minirp://assets/minirp.media/" + (write ? "output" : "input");
                start.Environment[$"MINIRP_MEDIA_URL_{index}"] = url;
                start.Environment[$"MINIRP_MEDIA_FILE_{index}"] = Path.GetRelativePath(start.WorkingDirectory, path);
                start.Environment[$"MINIRP_MEDIA_WRITE_{index}"] = write ? "1" : "0";
                start.Environment.Remove($"MINIRP_MEDIA_SEQUENCE_{index}");
                return url;
            }
        }
        else
        {
            if (OperatingSystem.IsMacOS() && !Path.IsPathFullyQualified(program)) start.FileName = DesktopExecutable.Find(program) ?? program;
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
        }
        Process process;
        try { process = DesktopProcess.Start(start) ?? throw new InvalidOperationException("Media sampler did not start."); }
        catch (Win32Exception error) { throw new IOException("Install " + program + " to sample this asset on the desktop.", error); }
        using (process)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var token = timeout.Token;
            var details = ReadBoundedAsync(process.StandardError.BaseStream, program + " standard error", MaxProcessOutputBytes, token);
            var output = ReadBoundedAsync(process.StandardOutput.BaseStream, program + " standard output", MaxProcessOutputBytes, token);
            try
            {
                var exit = process.WaitForExitAsync(token);
                while (!exit.IsCompleted)
                {
                    var waiting = new List<Task> { exit };
                    if (!details.IsCompleted) waiting.Add(details);
                    if (!output.IsCompleted) waiting.Add(output);
                    var completed = await Task.WhenAny(waiting);
                    if (completed != exit) await completed;
                }
                await exit;
                var errorBytes = await details;
                var outputBytes = await output;
                if (process.ExitCode != 0)
                {
                    var message = System.Text.Encoding.UTF8.GetString(errorBytes).Trim();
                    throw new IOException(message.Length > 0 ? message : $"{program} exited with code 0x{process.ExitCode:X8}.");
                }
                return System.Text.Encoding.UTF8.GetString(outputBytes);
            }
            catch (OperationCanceledException)
            {
                await StopProcess(process);
                ct.ThrowIfCancellationRequested();
                throw new IOException("The media sampler timed out.");
            }
            catch
            {
                await StopProcess(process);
                throw;
            }
            finally
            {
                await StopProcess(process);
                await Observe(details);
                await Observe(output);
            }
        }
    }

    internal static async Task<byte[]> ReadBoundedAsync(Stream source, string name, int limit, CancellationToken ct)
    {
        if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
        using var output = new MemoryStream();
        var buffer = new byte[(int)Math.Min(8192, (long)limit + 1)];
        while (true)
        {
            var count = await source.ReadAsync(buffer, ct);
            if (count == 0) return output.ToArray();
            if (output.Length + count > limit)
                throw new IOException($"{name} exceeded the {limit}-byte output limit.");
            output.Write(buffer, 0, count);
        }
    }

    private static async Task StopProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or Win32Exception) { }
    }

    private static async Task Observe(Task task)
    {
        try { await task; }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
    }
}
