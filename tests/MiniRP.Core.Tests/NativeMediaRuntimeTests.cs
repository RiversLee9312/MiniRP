using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class NativeMediaRuntimeTests
{
    [TestMethod]
    public async Task PublishedMediaRuntimeSupportsVideoAudioAndImageSamples()
    {
        if (Environment.GetEnvironmentVariable("MINIRP_NATIVE_MEDIA_TEST") != "1")
            Assert.Inconclusive("Set MINIRP_NATIVE_MEDIA_TEST=1 with the verified FFmpeg runtime.");
        Assert.IsTrue(File.Exists(AssetCommandHost.Executable("ffmpeg")));
        Assert.IsTrue(File.Exists(AssetCommandHost.Executable("ffprobe")));

        var root = Directory.CreateTempSubdirectory("minirp-media-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var host = new AssetCommandHost(root.FullName);
            const string run = "0123456789ab";
            var directory = Directory.CreateDirectory(Path.Combine(root.FullName, "ffmpeg-runs", run));
            var response = await host.Handle(new()
            {
                ["run"] = run, ["tool"] = "ffmpeg", ["seconds"] = 15,
                ["args"] = new JsonArray("-v", "error", "-f", "lavfi", "-i", "color=s=32x24:d=0.4",
                    "-f", "lavfi", "-i", "sine=d=0.4", "-c:v", "libx264", "-c:a", "aac", "-f", "matroska", "pipe:1")
            }, timeout.Token);
            Assert.AreEqual(0, response.GetInt32("exit_code"), response.GetString("stderr"));
            File.Copy(Path.Combine(directory.FullName, "stdout"), Path.Combine(root.FullName, "asset-source-video"));

            Task<JsonObject> Sample(string input, string mode, string format = "") => AgentMediaSampler.Sample(root.FullName, new()
            {
                ["source"] = "asset-source-" + input, ["output"] = "asset-sample-" + mode + format,
                ["mode"] = mode, ["format"] = format
            }, timeout.Token);
            byte[] Output(string mode, string format = "") => File.ReadAllBytes(Path.Combine(root.FullName, "asset-sample-" + mode + format));
            void Dimensions(JsonObject result)
            {
                Assert.AreEqual(32, result.GetInt32("width"));
                Assert.AreEqual(24, result.GetInt32("height"));
            }

            Dimensions(await Sample("video", "video_metadata"));
            Assert.AreEqual("video/mp4", (await Sample("video", "video_encode")).GetString("mime"));
            Assert.IsTrue(Output("video_encode").AsSpan(4, 4).SequenceEqual("ftyp"u8));
            Assert.AreEqual("audio/wav", (await Sample("video", "audio_clip")).GetString("mime"));
            Assert.IsTrue(Output("audio_clip").AsSpan(0, 4).SequenceEqual("RIFF"u8));
            Dimensions(await Sample("video", "video_frame"));
            File.Copy(Path.Combine(root.FullName, "asset-sample-video_frame"), Path.Combine(root.FullName, "asset-source-image"));
            Dimensions(await Sample("image", "image_metadata"));
            Dimensions(await Sample("image", "image_preview"));
            Assert.IsTrue(Output("image_preview").AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
            Dimensions(await Sample("image", "image_decode"));
            Assert.AreEqual(32 * 24 * 4, Output("image_decode").Length);
            foreach (var format in new[] { "jpeg", "png", "webp" })
            {
                Assert.AreEqual("image/" + format, (await Sample("image", "image_encode", format)).GetString("mime"));
                Assert.IsTrue(Output("image_encode", format).Length > 0);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
