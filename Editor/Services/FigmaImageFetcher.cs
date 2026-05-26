// Sprint 5 demo · Task 3 · FigmaImageFetcher
// 拉 root node 的 reference screenshot · 落盘 PNG · 返回绝对路径
//
// demo 模式约束：
//   - 失败不重试（用户重跑 import）
//   - JSON 解析手写小段 string parser（与 FigmaClient.cs 同款，避免 Newtonsoft 依赖）
//   - HttpClient 用 using 局部实例（demo 简单优先 · FigmaClient 静态单例本可复用 · 但跨 asmdef 调
//     internal helper 不便 · 此处自带 HttpClient 不影响 socket 池规模）
//
// API 约定：
//   GET https://api.figma.com/v1/images/{fileKey}?ids={rootNodeId}&format=png&scale=2
//     header X-Figma-Token: {pat}
//   响应 JSON: { "err": null, "images": { "<rootNodeId>": "<https://s3.../...png>" } }
//   失败：err 非 null 抛 InvalidDataException · images 缺 key / value null 同样抛
//
// 落盘：{outputDir}/{rootSafeName}_reference.png · outputDir 不存在自动创建

using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace HmiStudio.Ui.Services
{
    /// <summary>
    /// Sprint 5 demo · 拉取 Figma root node 的 reference screenshot 并落盘。
    /// 仅供 demo 流程使用：生产路径请走 <c>HmiStudio.FigmaBridge.FigmaClient.GetImageUrlsAsync</c> +
    /// <c>DownloadImageBytesAsync</c>（带 429 退避 / 取消令牌 / 严格异常类型）。
    /// </summary>
    public static class FigmaImageFetcher
    {
        private const string FigmaImagesEndpoint = "https://api.figma.com/v1/images/";

        /// <summary>
        /// 拉 root node 的 reference screenshot · PNG 落盘 · 返回绝对路径。
        /// </summary>
        /// <param name="fileKey">Figma 文件 key（URL 中 /design/{key}）。</param>
        /// <param name="rootNodeId">根节点 id（"123:456" 格式）。</param>
        /// <param name="outputDir">落盘目录（绝对路径，不存在自动 mkdir）。</param>
        /// <param name="rootSafeName">文件名前缀（落盘 {outputDir}/{rootSafeName}_reference.png）。</param>
        /// <param name="pat">Figma Personal Access Token（X-Figma-Token header）。</param>
        public static async Task<string> FetchReferenceScreenshot(
            string fileKey,
            string rootNodeId,
            string outputDir,
            string rootSafeName,
            string pat)
        {
            if (string.IsNullOrWhiteSpace(fileKey)) throw new ArgumentException("fileKey 必填", nameof(fileKey));
            if (string.IsNullOrWhiteSpace(rootNodeId)) throw new ArgumentException("rootNodeId 必填", nameof(rootNodeId));
            if (string.IsNullOrWhiteSpace(outputDir)) throw new ArgumentException("outputDir 必填", nameof(outputDir));
            if (string.IsNullOrWhiteSpace(rootSafeName)) throw new ArgumentException("rootSafeName 必填", nameof(rootSafeName));
            if (string.IsNullOrWhiteSpace(pat)) throw new ArgumentException("pat 必填", nameof(pat));

            // Step 1: 请求 Figma images endpoint，拿到 PNG 的 CDN 签名 URL
            string imagesUrl = FigmaImagesEndpoint
                + Uri.EscapeDataString(fileKey)
                + "?ids=" + Uri.EscapeDataString(rootNodeId)
                + "&format=png&scale=2";

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("HMIStudio/Demo");

            string body;
            using (var req = new HttpRequestMessage(HttpMethod.Get, imagesUrl))
            {
                req.Headers.Add("X-Figma-Token", pat);
                using var resp = await http.SendAsync(req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidDataException($"Figma /v1/images HTTP {(int)resp.StatusCode}");
                body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            }

            // Step 2: 解析响应 · 取 imageUrl
            // body 形如：{"err":null,"images":{"123:456":"https://s3-..."}}
            // demo 模式手写小段 parser（避免 Newtonsoft 依赖，对齐 FigmaClient.cs 风格）
            if (BodyHasNonNullErr(body))
                throw new InvalidDataException("Figma /v1/images 返回 err 非 null：" + body);

            string imageUrl = ExtractImageUrl(body, rootNodeId);
            if (string.IsNullOrEmpty(imageUrl))
                throw new InvalidDataException($"Figma /v1/images 响应中未找到 nodeId='{rootNodeId}' 对应 URL：" + body);

            // Step 3: 第二次 GET · 下载 PNG bytes · 落盘
            byte[] pngBytes;
            using (var dlReq = new HttpRequestMessage(HttpMethod.Get, imageUrl))
            using (var dlResp = await http.SendAsync(dlReq).ConfigureAwait(false))
            {
                if (!dlResp.IsSuccessStatusCode)
                    throw new InvalidDataException($"PNG 下载 HTTP {(int)dlResp.StatusCode}");
                pngBytes = await dlResp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }

            if (!Directory.Exists(outputDir))
                Directory.CreateDirectory(outputDir);

            string absPath = Path.Combine(outputDir, rootSafeName + "_reference.png");
            File.WriteAllBytes(absPath, pngBytes);
            return absPath;
        }

        // ─── 内部 JSON 抽取（demo 够用，不引入 Newtonsoft）─────────────

        /// <summary>检查 body 中 "err" 字段是否非 null（任何非 "err":null 都视为出错）。</summary>
        private static bool BodyHasNonNullErr(string body)
        {
            int errIdx = body.IndexOf("\"err\"", StringComparison.Ordinal);
            if (errIdx < 0) return false;
            int colon = body.IndexOf(':', errIdx);
            if (colon < 0) return false;
            int p = colon + 1;
            while (p < body.Length && char.IsWhiteSpace(body[p])) p++;
            // err:null → OK
            return !(p + 4 <= body.Length && body.Substring(p, 4) == "null");
        }

        /// <summary>从 "images":{"<nodeId>":"<url>"} 中提取 url。找不到返回 null。</summary>
        private static string ExtractImageUrl(string body, string nodeId)
        {
            // 找 "<nodeId>": 然后取下一个字符串字面量
            string key = "\"" + nodeId + "\"";
            int keyIdx = body.IndexOf(key, StringComparison.Ordinal);
            if (keyIdx < 0) return null;
            int colon = body.IndexOf(':', keyIdx + key.Length);
            if (colon < 0) return null;
            int p = colon + 1;
            while (p < body.Length && char.IsWhiteSpace(body[p])) p++;
            if (p >= body.Length) return null;
            if (body[p] == 'n') return null; // null URL
            if (body[p] != '"') return null;
            int valStart = ++p;
            // 简化：URL 不含转义字符（Figma CDN URL 只是 https://... + 查询串）
            int valEnd = body.IndexOf('"', valStart);
            if (valEnd < 0) return null;
            return body.Substring(valStart, valEnd - valStart);
        }
    }
}
