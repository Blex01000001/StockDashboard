using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace StockDashboard.Services.Llm
{
    /// <summary>
    /// 把模型回傳的 Markdown 轉成可以放進頁面的 HTML。模型輸出視為不可信：
    /// 1) 原始 HTML 一律停用 (當成文字顯示)；2) 連結只允許 http／https／mailto，其餘 (javascript: 等) 一律改成 "#"；
    /// 3) 圖片不載入 (改成文字)，避免透過圖片網址外洩資料；4) 外部連結加 rel="noopener noreferrer" 並在新分頁開啟。
    /// </summary>
    public static class MarkdownRenderer
    {
        private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .UseAdvancedExtensions()
            .DisableHtml()
            .Build();

        public static string ToSafeHtml(string markdown)
        {
            if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;
            var doc = Markdown.Parse(markdown, Pipeline);

            foreach (var link in doc.Descendants<LinkInline>().ToList())
            {
                if (link.IsImage)
                {
                    link.ReplaceBy(new LiteralInline("[圖片]"));
                    continue;
                }
                if (!IsSafeUrl(link.Url)) link.Url = "#";
                else
                {
                    var attrs = link.GetAttributes();
                    attrs.AddPropertyIfNotExist("target", "_blank");
                    attrs.AddPropertyIfNotExist("rel", "noopener noreferrer");
                }
            }
            return doc.ToHtml(Pipeline);
        }

        public static bool IsSafeUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            // 去掉控制字元與空白再判斷 (擋 "java\tscript:" 這類寫法)
            string cleaned = new string(url.Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c)).ToArray());
            return cleaned.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || cleaned.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || cleaned.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);
        }
    }
}
