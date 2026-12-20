using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class MacPdfSamplerTests
{
    [TestMethod]
    public async Task PublishedNativePdfHelperSupportsMetadataPagesRegionsAndImageConversion()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Inconclusive("Requires the macOS PDF runtime.");
        var helper = Path.Combine(AppContext.BaseDirectory, "media", "minirp-pdf");
        if (!File.Exists(helper))
        {
            if (Environment.GetEnvironmentVariable("MINIRP_NATIVE_COMMAND_TEST") == "1") Assert.Fail("Native PDF runtime is missing.");
            Assert.Inconclusive("Build and stage the native PDF runtime beside the published test host.");
        }
        var scratch = Directory.CreateTempSubdirectory("minirp-pdf-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var input = "asset-source-document";
            File.WriteAllText(Path.Combine(scratch.FullName, input), Document(), Encoding.ASCII);
            Task<JsonObject> Sample(string mode, string source, string output, int page = 1, JsonObject? viewport = null) =>
                AgentMediaSampler.Sample(scratch.FullName, new()
                {
                    ["mode"] = mode, ["source"] = source, ["output"] = output, ["page"] = page,
                    ["viewport"] = viewport
                }, timeout.Token);

            var metadata = await Sample("pdf_metadata", input, "asset-sample-metadata");
            Assert.AreEqual(2, metadata.GetInt32("page_count"));
            Assert.AreEqual("PDF fixture", metadata.GetString("title"));
            Assert.AreEqual("1.4", metadata.GetString("pdf_version"));
            var page = await Sample("pdf_page", input, "asset-sample-page");
            Assert.AreEqual(400, page.GetInt32("source_width"));
            Assert.AreEqual(100, page.GetInt32("source_height"));
            Assert.AreEqual(1400, page.GetInt32("width"));
            Assert.AreEqual(350, page.GetInt32("height"));

            var region = await Sample("pdf_page", input, "asset-sample-region", 2, new()
            {
                ["x"] = 0, ["y"] = 20, ["width"] = 80, ["height"] = 100
            });
            Assert.AreEqual(80, region.GetInt32("source_width"));
            Assert.AreEqual(360, region.GetInt32("source_height"));
            Assert.AreEqual(3277, region.GetInt32("width"));
            Assert.AreEqual(4096, region.GetInt32("height"));
            File.Move(Path.Combine(scratch.FullName, "asset-sample-page"), Path.Combine(scratch.FullName, "asset-source-image"));
            var created = await Sample("pdf_create_page", "asset-source-image", "asset-sample-created");
            Assert.AreEqual("application/pdf", created.GetString("mime"));
            File.Move(Path.Combine(scratch.FullName, "asset-sample-created"), Path.Combine(scratch.FullName, "asset-source-created"));
            Assert.AreEqual(1, (await Sample("pdf_metadata", "asset-source-created", "asset-sample-createdmetadata")).GetInt32("page_count"));

            await Assert.ThrowsExactlyAsync<IOException>(() => Sample("pdf_page", input, "asset-sample-invalid", 3));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => Sample("pdf_page", input, "asset-sample-invalidregion", 1,
                new() { ["x"] = 399, ["y"] = 0, ["width"] = 2, ["height"] = 1 }));
            Assert.IsFalse(File.Exists(Path.Combine(scratch.FullName, "asset-sample-invalid")));
        }
        finally { scratch.Delete(recursive: true); }
    }

    private static string Document()
    {
        const string stream = "1 0 0 rg 0 0 200 100 re f\n0 0 1 rg 200 0 200 100 re f\n";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 100] /Contents 5 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 100] /CropBox [20 10 380 90] /Rotate 90 /Contents 5 0 R >>",
            $"<< /Length {stream.Length} >>\nstream\n{stream}endstream", "<< /Title (PDF fixture) >>"
        ];
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var item in objects)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj\n{item}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:0000000000} 00000 n \n");
        return pdf.Append($"trailer\n<< /Root 1 0 R /Info 6 0 R /Size {objects.Length + 1} >>\nstartxref\n{xref}\n%%EOF\n").ToString();
    }
}
