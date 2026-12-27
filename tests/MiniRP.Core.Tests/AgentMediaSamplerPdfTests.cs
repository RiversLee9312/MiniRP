using System.Text;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentMediaSamplerPdfTests
{
    [TestMethod]
    public void PdfInfoMetadataPreservesCompleteUnicodeFields()
    {
        var title = "界😀 PDF title-" + new string('T', 600) + "-Tail";
        var author = "作者-" + new string('é', 513) + "-End";
        var producer = new string('P', 700) + "-Producer";
        var parsed = AgentMediaSampler.ParsePdfMetadata(
            $"Title: {title}\r\nAuthor: {author}\nProducer: {producer}\nPages: 3\nPDF version: 1.7\nEncrypted: no\n");

        Assert.AreEqual(title, parsed.GetString("title"));
        Assert.AreEqual(author, parsed.GetString("author"));
        Assert.AreEqual(producer, parsed.GetString("producer"));
        Assert.AreEqual(3, parsed.GetInt32("page_count"));
        Assert.AreEqual("1.7", parsed.GetString("pdf_version"));
        Assert.AreEqual("no", parsed.GetString("encrypted"));
    }

    [TestMethod]
    public void PdfInfoMetadataPreservesMultiLineContinuationFields()
    {
        const string details = """
            Title:           First line 😀
            Second: detail
            Pages: 99
            Fourth line
            Author:          Author A
            Author B
            Custom Metadata: no
            Metadata Stream: no
            Tagged:          no
            UserProperties:  no
            Suspects:        no
            Form:            none
            JavaScript:      no
            Pages:           2
            Encrypted:       no
            Page size:       400 x 100 pts
            Page rot:        0
            File size:       123 bytes
            Optimized:       yes
            PDF version:     1.7

            """;
        var parsed = AgentMediaSampler.ParsePdfMetadata(details);

        Assert.AreEqual("First line 😀\nSecond: detail\nPages: 99\nFourth line", parsed.GetString("title"));
        Assert.AreEqual("Author A\nAuthor B", parsed.GetString("author"));
        Assert.AreEqual(2, parsed.GetInt32("page_count"));
        Assert.AreEqual("no", parsed.GetString("encrypted"));
        Assert.AreEqual("400 x 100 pts", parsed.GetString("page_size"));
        Assert.AreEqual("yes", parsed.GetString("linearized"));
        Assert.AreEqual("1.7", parsed.GetString("pdf_version"));
    }

    [TestMethod]
    public async Task BoundedProcessOutputReturnsCompleteValueOrFailsExplicitly()
    {
        var bytes = Encoding.UTF8.GetBytes("界😀 complete metadata");
        using (var input = new MemoryStream(bytes))
        {
            var complete = await AgentMediaSampler.ReadBoundedAsync(input, "pdfinfo standard output", bytes.Length, default);
            CollectionAssert.AreEqual(bytes, complete);
        }
        using (var input = new MemoryStream(bytes))
        {
            var error = await Assert.ThrowsExactlyAsync<IOException>(() =>
                AgentMediaSampler.ReadBoundedAsync(input, "pdfinfo standard output", bytes.Length - 1, default));
            StringAssert.Contains(error.Message, "pdfinfo standard output exceeded");
            StringAssert.Contains(error.Message, "byte output limit");
        }
    }
}
