using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MiniRP.Core;
using MiniRP.Desktop;
using MiniRP.Protocol;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class LocalCaptureCjkTests
{
    private sealed record Fixture(
        byte[] Body,
        string ContentType,
        string Title,
        string NoiseTag,
        string[] Markers,
        string[] RelativeLinks,
        string[] MailLinks,
        string[] Forbidden,
        int ExpectedTables);

    private const string InteractionScript = """
        <script>
        for (const type of ['click','mousedown','pointerdown','touchstart','wheel','scroll','keydown','input','change']) {
          window.addEventListener(type, () => { document.title = 'INTERACTED:' + type; }, true);
        }
        </script>
        """;

    [TestMethod]
    public async Task FormalLocalCapturePreservesSyntheticCjkContentTablesLinksFramesAndStatus()
    {
        var root = TestWorkspace.Root;
        if (!File.Exists(Path.Combine(root, "node_modules", "@playwright", "mcp", "cli.js")))
            Assert.Inconclusive("Run npm ci to enable the local browser integration test.");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var port = FreePort();
        var origin = $"http://127.0.0.1:{port}";
        var fixtures = BuildFixtures(port);
        using var listener = new HttpListener();
        listener.Prefixes.Add($"{origin}/");
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(240));
        var server = Task.Run(async () =>
        {
            while (!source.IsCancellationRequested)
            {
                var request = await listener.GetContextAsync().WaitAsync(source.Token);
                if (fixtures.TryGetValue(request.Request.Url!.AbsolutePath, out var fixture))
                {
                    request.Response.ContentType = fixture.ContentType;
                    request.Response.ContentLength64 = fixture.Body.Length;
                    await request.Response.OutputStream.WriteAsync(fixture.Body, source.Token);
                }
                else
                {
                    request.Response.StatusCode = 404;
                }
                request.Response.Close();
            }
        }, source.Token);
        await using var browser = new BrowserHost(root);
        var captures = new List<JsonObject>();
        HostPort? host = null;
        host = new HostPort(request =>
        {
            if (request.GetString("kind") != "browser_request") return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var tool = request.GetString("tool");
                    var result = await browser.Execute(new JsonObject
                    {
                        ["job"] = request.GetString("job"),
                        ["tool"] = tool,
                        ["arguments"] = request.GetObject("arguments").DeepClone()
                    }, source.Token);
                    if (tool == "capture_page") lock (captures) captures.Add((JsonObject)result.DeepClone());
                    host!.Reply(new() { ["id"] = request.GetString("id"), ["result"] = result });
                }
                catch (Exception error)
                {
                    host!.Reply(new() { ["id"] = request.GetString("id"), ["error"] = error.Message });
                }
            }, source.Token);
        });
        var fetcher = new LocalPageFetcher(host);
        try
        {
            var gb = await fetcher.Fetch($"{origin}/gb18030", source.Token);
            AssertFixture(gb, fixtures["/gb18030"], origin, "complete");
            var gbContent = gb.GetString("content");
            StringAssert.Contains(gbContent, "水位读数保留两位小数");
            Assert.IsFalse(gbContent.Contains("GBSHELL", StringComparison.Ordinal));

            var big5 = await fetcher.Fetch($"{origin}/big5", source.Token);
            AssertFixture(big5, fixtures["/big5"], origin, "complete");
            StringAssert.Contains(big5.GetString("content"), "雨量以毫米為單位並保留一位小數");

            var sjis = await fetcher.Fetch($"{origin}/shift-jis", source.Token);
            AssertFixture(sjis, fixtures["/shift-jis"], origin, "complete");
            StringAssert.Contains(sjis.GetString("content"), "潮位はメートル単位で小数第二位まで残します");

            var longPage = await fetcher.Fetch($"{origin}/long-utf8", source.Token);
            AssertFixture(longPage, fixtures["/long-utf8"], origin, "complete");
            var longContent = longPage.GetString("content");
            Assert.IsGreaterThan(4000, longContent.Length);
            StringAssert.Contains(longContent, "全文结束 LONGEND");
            StringAssert.Contains(longContent, "station,date\nA1,2026-03-01,2.41");
            StringAssert.Contains(longContent, "所有整理操作都应保留原始副本");

            var cross = await fetcher.Fetch($"{origin}/cross-origin", source.Token);
            AssertFixture(cross, fixtures["/cross-origin"], origin, "partial");

            var unstable = await fetcher.Fetch($"{origin}/unstable", source.Token);
            AssertFixture(unstable, fixtures["/unstable"], origin, "unknown");

            lock (captures)
            {
                Assert.HasCount(6, captures);
                Assert.IsTrue(captures[0].GetObject("readiness").GetBoolean("stable"));
                Assert.IsTrue(captures[1].GetObject("readiness").GetBoolean("stable"));
                Assert.IsTrue(captures[2].GetObject("readiness").GetBoolean("stable"));
                Assert.IsTrue(captures[3].GetObject("readiness").GetBoolean("stable"));
                Assert.AreEqual(0, captures[3].GetArray("frame_errors").Count);
                Assert.IsNotEmpty(captures[4].GetArray("frame_errors"));
                Assert.IsTrue(captures[5].GetObject("readiness").GetBoolean("timed_out"));
                Assert.IsFalse(captures[5].GetObject("readiness").GetBoolean("stable"));
            }
        }
        finally
        {
            source.Cancel();
            listener.Stop();
            try { await server; }
            catch (Exception error) when (error is OperationCanceledException or HttpListenerException or ObjectDisposedException) { }
        }
    }

    private static void AssertFixture(JsonObject page, Fixture fixture, string origin, string completeness)
    {
        var content = page.GetString("content");
        Assert.AreEqual(fixture.Title, page.GetString("title"), "Capture must not click, scroll or otherwise interact with the page.");
        Assert.AreEqual(completeness, page.GetString("completeness"));
        Assert.IsFalse(string.IsNullOrWhiteSpace(content));
        Assert.IsFalse(content.Contains('\uFFFD'), "Decoded text must not contain replacement characters.");
        Assert.IsFalse(content.Contains($"NOISE_{fixture.NoiseTag}_", StringComparison.Ordinal), "Template chrome should be removed.");
        foreach (var marker in fixture.Markers)
            StringAssert.Contains(content, marker);
        foreach (var forbidden in fixture.Forbidden)
            Assert.IsFalse(content.Contains(forbidden, StringComparison.Ordinal), $"Unexpected marker: {forbidden}");
        foreach (var link in fixture.RelativeLinks)
            StringAssert.Contains(content, $"{origin}{link}");
        foreach (var link in fixture.MailLinks)
            StringAssert.Contains(content, link);
        if (fixture.ExpectedTables > 0)
        {
            var separators = Regex.Matches(content, @"(?m)^\s*\|\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)+\|\s*$").Count;
            Assert.IsTrue(separators >= fixture.ExpectedTables, $"Expected at least {fixture.ExpectedTables} GFM tables, found {separators}.");
        }
    }

    private static Dictionary<string, Fixture> BuildFixtures(int port)
    {
        var fixtures = new Dictionary<string, Fixture>(StringComparer.Ordinal);
        const string gbTitle = "潮汐观测站的数据整理手册";
        const string gbScript = """
            <script>
            window.addEventListener('load', function () {
              setTimeout(function () {
                var app = document.getElementById('app');
                app.innerHTML =
                  '<h2>动态载入的观测摘要 GBH2</h2>' +
                  '<p>水位读数保留两位小数，这一段文字只有在页面脚本执行之后才会出现。 GBINTRO</p>' +
                  '<p>参见 <a href="/hydrated/guide">整理指南 GBLINK</a>。</p>' +
                  '<table><caption>动态表格 GBCAP</caption><thead><tr><th>站点</th><th>水位</th></tr></thead><tbody>' +
                  '<tr><td>东港 GBCELLR1C1</td><td>2.41 GBCELLR1C2</td></tr>' +
                  '<tr><td>北岬 GBCELLR2C1</td><td>1.96 GBCELLR2C2</td></tr></tbody></table>' +
                  '<p>最终核对完成 GBEND</p>';
                app.setAttribute('data-hydrated', '1');
              }, 1800);
            });
            </script>
            """;
        fixtures["/gb18030"] = new(
            Encode(PageHtml(gbTitle, "zh-Hans", "<meta charset=\"gb18030\">",
                "<h1>潮汐观测站的数据整理手册</h1><div id=\"app\"><p>正在加载观测内容…… GBSHELL</p></div>", gbScript, "GB"),
                "gb18030"),
            "text/html", gbTitle, "GB",
            ["GBH2", "GBINTRO", "GBLINK", "GBCAP", "GBCELLR1C1", "GBCELLR1C2", "GBCELLR2C1", "GBCELLR2C2", "GBEND"],
            ["/hydrated/guide"], [], ["GBSHELL"], 1);

        const string big5Title = "島嶼氣象站觀測紀錄整理";
        var big5Body = """
            <h1>島嶼氣象站觀測紀錄整理</h1>
            <h2>為什麼要統一資料編碼 BIG5H2</h2>
            <p>雨量以毫米為單位並保留一位小數。 BIG5P 參閱 <a href="/tw/docs/encoding#big5">編碼說明 BIG5LINK</a> 與 <a href="mailto:island@example.invalid">聯絡資料組 BIG5MAIL</a>。</p>
            <table><caption>每日觀測紀錄 BIG5CAP</caption><thead><tr><th>日期</th><th>測站</th></tr></thead><tbody>
            <tr><td>2026-04-01 BIG5CELLR1C1</td><td>東嶼 E1 BIG5CELLR1C2</td></tr>
            <tr><td>2026-04-02 BIG5CELLR2C1</td><td>東嶼 E1 BIG5CELLR2C2</td></tr>
            </tbody></table>
            <p>歸檔前應再次確認單位、日期格式。 BIG5END</p>
            """;
        fixtures["/big5"] = new(
            Encode(PageHtml(big5Title, "zh-Hant", "", big5Body, "", "BIG5"), "big5"),
            "text/html; charset=big5", big5Title, "BIG5",
            ["BIG5H2", "BIG5P", "BIG5LINK", "BIG5MAIL", "BIG5CAP", "BIG5CELLR1C1", "BIG5CELLR1C2", "BIG5CELLR2C1", "BIG5CELLR2C2", "BIG5END"],
            ["/tw/docs/encoding#big5"], ["mailto:island@example.invalid"], [], 1);

        const string sjisTitle = "潮位観測データ整理ガイド";
        var sjisBody = """
            <h1>潮位観測データ整理ガイド</h1>
            <h2>文字コードをそろえる理由 SJH2</h2>
            <p>潮位はメートル単位で小数第二位まで残します。 SJP 詳しくは <a href="/ja/docs/encoding#sjis">文字コードの説明 SJLINK</a> と <a href="mailto:tide@example.invalid">観測班へ連絡 SJMAIL</a> を参照してください。</p>
            <table><caption>毎日の観測記録 SJCAP</caption><thead><tr><th>日付</th><th>観測点</th></tr></thead><tbody>
            <tr><td>2026-05-01 SJCELLR1C1</td><td>東浜 A1 SJCELLR1C2</td></tr>
            <tr><td>2026-05-02 SJCELLR2C1</td><td>東浜 A1 SJCELLR2C2</td></tr>
            </tbody></table>
            <p>保存前の最終確認として、単位と日付の形式を確認します。 SJEND</p>
            """;
        fixtures["/shift-jis"] = new(
            Encode(PageHtml(sjisTitle, "ja", "<meta charset=\"shift_jis\">", sjisBody, "", "SJ"), "shift_jis"),
            "text/html; charset=shift_jis", sjisTitle, "SJ",
            ["SJH2", "SJP", "SJLINK", "SJMAIL", "SJCAP", "SJCELLR1C1", "SJCELLR1C2", "SJCELLR2C1", "SJCELLR2C2", "SJEND"],
            ["/ja/docs/encoding#sjis"], ["mailto:tide@example.invalid"], [], 1);

        const string childTitle = "嵌入的观测表";
        var childBody = """
            <h2>嵌入数据表 CHILDH</h2>
            <p>这段内容位于同源或跨源子框架中，用来检验 iframe 是否被纳入正文。 CHILDP</p>
            <table><caption>子框架表格 CHILDCAP</caption><thead><tr><th>项目</th><th>数值</th></tr></thead><tbody>
            <tr><td>甲 CHILDCELL1</td><td>10 CHILDCELL2</td></tr>
            </tbody></table>
            """;
        fixtures["/iframe/child"] = new(
            Encode(PageHtml(childTitle, "zh-Hans", "<meta charset=\"utf-8\">", childBody, "", "CHILD"), "utf-8"),
            "text/html; charset=utf-8", childTitle, "CHILD",
            ["CHILDH", "CHILDP", "CHILDCAP", "CHILDCELL1", "CHILDCELL2"], [], [], [], 1);

        const string longTitle = "多语言观测档案的长期整理方法";
        var longBody = new StringBuilder();
        var longMarkers = new List<string> { "LONGINTRO" };
        var longLinks = new List<string>();
        longBody.Append("<h1>多语言观测档案的长期整理方法</h1>");
        longBody.Append("<p>这是一份用于检验长正文提取的合成技术文档，混合使用简体中文、繁體中文、日本語と한국어。 LONGINTRO</p>");
        longBody.Append("<iframe src=\"/iframe/child\" title=\"嵌入数据表\" width=\"600\" height=\"200\"></iframe>");
        string[] paragraphs =
        [
            "观测档案需要按批次核对来源、日期与单位，并在每个步骤留下可以复查的说明。",
            "島嶼測站的歷史檔案必須逐一核對來源、日期與單位，並保留轉換前後的摘要資訊。",
            "観測資料は作成された時期や場所によって形式が異なるため、項目と単位を確認します。",
            "관측 자료는 작성 시기와 장소에 따라 형식이 다르므로 항목과 단위를 확인합니다."
        ];
        for (var section = 1; section <= 20; section++)
        {
            var text = paragraphs[(section - 1) % paragraphs.Length];
            var h2 = $"LONGH2S{section:00}";
            var p1 = $"LONGP{section * 2 - 1:000}";
            var p2 = $"LONGP{section * 2:000}";
            var link = $"LONGLINK{section:00}";
            longMarkers.AddRange([h2, p1, p2, link]);
            longLinks.Add($"/refs/ref{section:00}#note");
            longBody.Append($"<h2>第{section}节 观测记录整理步骤 {h2}</h2>");
            longBody.Append($"<p>{text} {p1} 细节见 <a href=\"/refs/ref{section:00}#note\">参考条目 {link}</a>，其中保留原始记录与校验说明。</p>");
            if (section % 3 == 1)
            {
                var h3 = $"LONGH3S{section:00}";
                longMarkers.Add(h3);
                longBody.Append($"<h3>小节 {section}.1 检查要点 {h3}</h3>");
            }
            longBody.Append($"<p>{paragraphs[(section + 1) % paragraphs.Length]} {p2} 只有确认来源和版本后，才可以把结果交给下一环节。</p>");
            if (section == 5)
            {
                longBody.Append("<h3>表一：跨站点汇总 TABLEHEAD</h3><table><caption>跨站点观测汇总 LONGCAP</caption><thead><tr><th>批次</th><th>站点</th><th>水位</th><th>状态</th><th>备注</th></tr></thead><tbody>");
                longMarkers.AddRange(["TABLEHEAD", "LONGCAP"]);
                for (var row = 1; row <= 5; row++)
                {
                    longBody.Append("<tr>");
                    for (var column = 1; column <= 5; column++)
                    {
                        var cell = $"LONGCELLR{row}C{column}";
                        longMarkers.Add(cell);
                        longBody.Append($"<td>值{row}-{column} {cell}</td>");
                    }
                    longBody.Append("</tr>");
                }
                longBody.Append("</tbody></table>");
            }
            if (section == 8)
            {
                longBody.Append("<ul>");
                for (var item = 1; item <= 6; item++)
                {
                    var marker = $"LONGLI{item:00}";
                    longMarkers.Add(marker);
                    longBody.Append($"<li>检查项目 {item} 记录来源与版本 {marker}</li>");
                }
                longBody.Append("</ul>");
            }
            if (section == 11)
            {
                longMarkers.Add("LONGCODE");
                longBody.Append("<p>下面是一段用于整理字段的示例代码：</p><pre><code>station,date\nA1,2026-03-01,2.41\n# LONGCODE</code></pre>");
            }
            if (section == 14)
            {
                longMarkers.Add("LONGQUOTE");
                longBody.Append("<blockquote><p>所有整理操作都应保留原始副本，并在发布前完成独立复核。 LONGQUOTE</p></blockquote>");
            }
            if (section == 17)
            {
                longBody.Append("<ol><li>准备原始文件 LIMIT1</li><li>确认字符编码 LIMIT2</li></ol>");
                longMarkers.AddRange(["LIMIT1", "LIMIT2"]);
            }
        }
        longBody.Append("<p>全文结束 LONGEND</p>");
        longMarkers.AddRange(["LONGEND", "CHILDH", "CHILDP", "CHILDCAP", "CHILDCELL1", "CHILDCELL2"]);
        fixtures["/long-utf8"] = new(
            Encode(PageHtml(longTitle, "zh-Hans", "<meta charset=\"utf-8\">", longBody.ToString(), "", "LONG"), "utf-8"),
            "text/html; charset=utf-8", longTitle, "LONG",
            [.. longMarkers], [.. longLinks], [], ["NOISE_CHILD_"], 2);

        const string crossTitle = "跨源嵌入的观测报告";
        var crossBody = $"""
            <h1>跨源嵌入的观测报告</h1>
            <h2>主文档正文 CROSSH2</h2>
            <p>主文档正文应在跨源框架不可读时完整保留。 CROSSMAIN</p>
            <table><caption>主表 CROSSCAP</caption><thead><tr><th>项目</th><th>数值</th></tr></thead><tbody>
            <tr><td>主表甲 CROSSCELL1</td><td>10 CROSSCELL2</td></tr>
            </tbody></table>
            <iframe src="http://localhost:{port}/iframe/child" title="跨源子框架"></iframe>
            """;
        fixtures["/cross-origin"] = new(
            Encode(PageHtml(crossTitle, "zh-Hans", "<meta charset=\"utf-8\">", crossBody, "", "CROSS"), "utf-8"),
            "text/html; charset=utf-8", crossTitle, "CROSS",
            ["CROSSH2", "CROSSMAIN", "CROSSCAP", "CROSSCELL1", "CROSSCELL2"], [], [],
            ["CHILDH", "CHILDP", "CHILDCELL1", "CHILDCELL2", "NOISE_CHILD_"], 1);

        const string unstableTitle = "持续变化的观测页面";
        const string unstableScript = """
            <script>let tick = 0; setInterval(() => { document.getElementById('tick').textContent = '持续变化的观测数值 ' + (++tick); }, 150);</script>
            """;
        fixtures["/unstable"] = new(
            Encode(PageHtml(unstableTitle, "zh-Hans", "<meta charset=\"utf-8\">",
                "<h1>持续变化的观测页面</h1><h2>动态状态 UNSTABLEH2</h2><p>主文档内容保持不变。 UNSTABLEMAIN</p><div id=\"tick\">0</div>",
                unstableScript, "UNSTABLE"), "utf-8"),
            "text/html; charset=utf-8", unstableTitle, "UNSTABLE",
            ["UNSTABLEH2", "UNSTABLEMAIN"], [], [], [], 0);
        return fixtures;
    }

    private static string PageHtml(string title, string lang, string charsetMeta, string body, string script, string noiseTag)
    {
        return $$"""
            <!doctype html>
            <html lang="{{lang}}"><head><meta name="viewport" content="width=device-width, initial-scale=1">{{charsetMeta}}
            <title>{{title}}</title>
            <style>body{font-family:serif;margin:0;min-height:4200px} .layout{display:flex} main{flex:1} aside{width:240px} .hidden-note{display:none}</style>
            {{InteractionScript}}
            </head><body>
            <header><div>{{title}}</div><nav aria-label="Navigation"><a href="/">Home</a> <a href="/topics">Topics</a> <span>NOISE_{{noiseTag}}_NAV</span></nav></header>
            <div class="breadcrumb">Home &gt; Article NOISE_{{noiseTag}}_CRUMB</div>
            <div class="layout"><main><article>
            {{body}}
            <div class="article-footer-share"><p>Share this article and subscribe. NOISE_{{noiseTag}}_SHARE</p></div>
            </article></main>
            <aside class="sidebar"><h2>Popular</h2><p>Popular articles. NOISE_{{noiseTag}}_SIDE</p></aside></div>
            <section class="comments" id="comments"><h2>Comments</h2><p>Reader comments. NOISE_{{noiseTag}}_COMM</p></section>
            <section class="related"><h2>Related</h2><p>Related articles. NOISE_{{noiseTag}}_REL</p></section>
            <footer><p>Copyright and privacy. NOISE_{{noiseTag}}_FOOT</p></footer>
            <div class="hidden-note" style="display:none" aria-hidden="true">Hidden content NOISE_{{noiseTag}}_HID</div>
            <button id="actionButton">Action</button>
            {{script}}
            </body></html>
            """;
    }

    private static byte[] Encode(string text, string encoding) => encoding switch
    {
        "utf-8" => new UTF8Encoding(false, true).GetBytes(text),
        _ => Encoding.GetEncoding(encoding, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetBytes(text)
    };

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
