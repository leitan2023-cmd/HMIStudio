using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using UnityEngine;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// Figma REST API 轻封装。
    ///
    /// Sprint 3 阶段能力：
    ///   - GetMeAsync：PAT 连通性校验（S3-01）
    ///   - GetFileNodeAsync：单节点元信息（S3-03）
    ///   - GetImageUrlsAsync：拿 PNG 导出 URL（S3-04）
    ///   - DownloadImageBytesAsync：下载 PNG 字节流（S3-04）
    ///   - TryParseFigmaUrl：把 file/design URL 拆成 fileKey + nodeId（S3-03）
    ///
    /// 设计约束：
    /// - 所有网络调用异步执行，绝不阻塞 Editor 主线程
    /// - HttpClient 单例，避免 socket 枯竭
    /// - PAT 不落日志，异常信息里不回显 token 内容
    /// - 429 自动重试 1 次（1s 退避）；其它错误直接抛
    /// - 单次批量操作最大 50 个节点，避免限流
    /// </summary>
    public static class FigmaClient
    {
        private const string BaseUrl = "https://api.figma.com";

        /// <summary>单次批量拉取节点上限，硬编码防范范围爆炸。</summary>
        public const int MaxBatchSize = 50;

        private static readonly HttpClient _http;

        static FigmaClient()
        {
            _http = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(30),
            };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("HMIStudio/Alpha");
        }

        // ════════════════════════════════════════════════════════════
        // 1) GetMe — PAT 连通性校验
        // ════════════════════════════════════════════════════════════

        public static async Task<FigmaUser> GetMeAsync(string pat, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(pat))
                throw new FigmaApiException(0, "PAT 为空");

            string body = await SendAuthedAsync(HttpMethod.Get, "/v1/me", pat, cancellationToken).ConfigureAwait(false);

            FigmaUser user;
            try
            {
                user = JsonUtility.FromJson<FigmaUser>(body);
            }
            catch (Exception ex)
            {
                throw new FigmaApiException(0, "响应解析失败：" + ex.Message);
            }
            if (user == null || string.IsNullOrEmpty(user.handle))
                throw new FigmaApiException(0, "响应内容异常");
            return user;
        }

        // ════════════════════════════════════════════════════════════
        // 2) GetFileNode — 单节点元信息（S3-03）
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 拉取单节点元信息。成功返回节点本身（含完整 children 子树，每节点带 id/name/type/style 等）。
        /// </summary>
        /// <param name="fileKey">Figma 文件 key。</param>
        /// <param name="nodeId">目标节点 id（"123:456" 格式）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <param name="depth">
        /// Figma <c>/v1/files/{key}/nodes</c> 的 depth query 参数：
        /// <list type="bullet">
        /// <item>null（默认）→ 不发 depth query，Figma 返回**完整子树**（递归到所有叶子）。
        /// 这是 T-105-06 续 3 修复 P1a 的关键：原 depth=2 截断了所有深节点 TEXT / IMAGE fill /
        /// dock 图标 / 滑块等，导致 builder 无法渲染老板 Figma 原图中 80%+ 的节点。</item>
        /// <item>非 null → 仅拉到该深度。仅用于纯展示（OnParseClicked 时只展示根节点 +
        /// 一层预览节点列表，可传 depth=2 节省带宽。当前所有调用点已迁到全树）。</item>
        /// </list>
        /// 红线 2 备案：本签名为<b>新增可选参数</b>（C# 默认参数），既有调用点 binary-compatible。
        /// </param>
        public static async Task<FigmaNode> GetFileNodeAsync(
            string fileKey,
            string nodeId,
            CancellationToken cancellationToken = default,
            int? depth = null)
        {
            if (string.IsNullOrWhiteSpace(fileKey)) throw new FigmaApiException(0, "fileKey 为空");
            if (string.IsNullOrWhiteSpace(nodeId))  throw new FigmaApiException(0, "nodeId 为空");

            string pat = HmiStudio.Data.FigmaCredentials.Pat;
            if (string.IsNullOrEmpty(pat))
                throw new FigmaApiException(0, "未连接 Figma（PAT 未配置）");

            // T-105-06 续 3：默认不发 depth query，拿全树（修 P1a：深节点 TEXT/IMAGE fill 缺失根因）。
            // 仅当显式传 depth 时附加（保留 callers 用 depth=2 拿浅预览的能力）。
            string depthSuffix = depth.HasValue
                ? $"&depth={depth.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
                : string.Empty;
            string path = $"/v1/files/{Uri.EscapeDataString(fileKey)}/nodes?ids={Uri.EscapeDataString(nodeId)}{depthSuffix}";
            string body = await SendAuthedAsync(HttpMethod.Get, path, pat, cancellationToken).ConfigureAwait(false);

            // body: {"name":"...","nodes":{"<nodeId>":{"document":{...}, "components":{}, ...}}}
            // 动态 key（nodeId），JsonUtility 搞不定 → 手工抽取 "document":{...} 子对象
            string docJson = ExtractSubObject(body, "\"document\"");
            if (string.IsNullOrEmpty(docJson))
                throw new FigmaApiException(0, "未找到节点（URL 中的 node-id 可能错了）");

            FigmaNode node;
            try
            {
                node = JsonUtility.FromJson<FigmaNode>(docJson);
            }
            catch (Exception ex)
            {
                throw new FigmaApiException(0, "节点响应解析失败：" + ex.Message);
            }
            if (node == null || string.IsNullOrEmpty(node.id))
                throw new FigmaApiException(0, "节点内容异常");

            // 顺手抓 fileName（body 最外层的 name 字段）
            node.parentFileName = ExtractTopLevelString(body, "name");
            return node;
        }

        // ════════════════════════════════════════════════════════════
        // 3) GetImageUrls — 批量取 PNG 导出 URL（S3-04）
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 对 nodeIds 批量请求 PNG 导出 URL。单次最多 <see cref="MaxBatchSize"/> 个。
        /// 返回 nodeId → PNG URL 的字典；有些节点 Figma 侧渲染失败会直接缺字段。
        /// </summary>
        public static async Task<Dictionary<string, string>> GetImageUrlsAsync(
            string fileKey,
            IList<string> nodeIds,
            float scale = 1f,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(fileKey)) throw new FigmaApiException(0, "fileKey 为空");
            if (nodeIds == null || nodeIds.Count == 0) return new Dictionary<string, string>();
            if (nodeIds.Count > MaxBatchSize)
                throw new FigmaApiException(0, $"单次拉取最多 {MaxBatchSize} 个节点，当前 {nodeIds.Count}");

            string pat = HmiStudio.Data.FigmaCredentials.Pat;
            if (string.IsNullOrEmpty(pat))
                throw new FigmaApiException(0, "未连接 Figma（PAT 未配置）");

            // ⚠️ 关键修复：node ID 含 ':' 是 URL 合法字符 · 不能 EscapeDataString
            // Uri.EscapeDataString 把 ':' 转 '%3A' · Figma 服务端对 INSTANCE 节点 ID lookup 链路失败 · 返空 PNG
            // AI Assistant 同 endpoint 用 raw `string.Join(",", ids)` · 不 escape · 拉图正常
            // 参考 /Users/ray/UnityFigmaAssistant/.../FigmaToUI.cs:248-250
            var sb = new StringBuilder();
            for (int i = 0; i < nodeIds.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(nodeIds[i]);  // raw · 不 escape
            }

            string path = $"/v1/images/{Uri.EscapeDataString(fileKey)}?ids={sb}&format=png&scale={scale.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            string body = await SendAuthedAsync(HttpMethod.Get, path, pat, cancellationToken).ConfigureAwait(false);

            // body: {"err":null,"images":{"<id>":"https://s3...", "<id2>":null, ...}}
            var result = new Dictionary<string, string>(nodeIds.Count);
            foreach (var id in nodeIds)
            {
                string url = ExtractImagesUrl(body, id);
                if (!string.IsNullOrEmpty(url))
                    result[id] = url;
            }
            return result;
        }

        // ════════════════════════════════════════════════════════════
        // 3.5) GetImageRefUrlsAsync — 拉取文件级 imageRef → S3 URL 字典（T-105-06 续 2 / spec §5.2.5）
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 调 Figma <c>/v1/files/{fileKey}/images</c> 端点，一次性拿回该文件**所有** IMAGE fill 的
        /// imageRef → S3 URL 字典。
        /// </summary>
        /// <remarks>
        /// 与 <see cref="GetImageUrlsAsync"/> 的差别：后者拉**节点级**整张光栅化 PNG（自动渲染整个节点），
        /// 而本方法专门给 <c>style.fills[].type == "IMAGE"</c> 的 imageRef 用 ——
        /// 即用户在 Figma 里手动 paste 进去的位图（音乐封面 / 地图 / 原图素材）。
        /// 接口语义：单一 GET 请求拿全文件所有 imageRef，无需分批；返回的 S3 URL 不含签名时效，但 Figma 侧
        /// 不保证长期有效（与 PNG 导出 URL 同等约束 —— 拉了立刻下载）。
        /// </remarks>
        /// <returns>imageRef（hex hash 字符串）→ S3 URL 字典；返回空字典表示文件无 IMAGE fills。</returns>
        public static async Task<Dictionary<string, string>> GetImageRefUrlsAsync(
            string fileKey,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(fileKey)) throw new FigmaApiException(0, "fileKey 为空");

            string pat = HmiStudio.Data.FigmaCredentials.Pat;
            if (string.IsNullOrEmpty(pat))
                throw new FigmaApiException(0, "未连接 Figma（PAT 未配置）");

            string path = $"/v1/files/{Uri.EscapeDataString(fileKey)}/images";
            string body = await SendAuthedAsync(HttpMethod.Get, path, pat, cancellationToken).ConfigureAwait(false);

            // body shape: {"error":false,"status":200,"meta":{"images":{"<imageRef>":"<url>", ...}}}
            return ExtractMetaImagesDict(body);
        }

        /// <summary>
        /// 从 <c>/v1/files/{key}/images</c> 响应 body 中抽 <c>meta.images</c> 字典。
        /// 解析失败 / 空字典都返回空 Dictionary（不抛）。
        /// </summary>
        internal static Dictionary<string, string> ExtractMetaImagesDict(string body)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(body)) return result;

            // 先定位 "meta": { ... }
            string metaBlock = ExtractSubObject(body, "\"meta\":");
            if (string.IsNullOrEmpty(metaBlock)) return result;

            // 再定位 "images": { ... } 子块
            string imagesBlock = ExtractSubObject(metaBlock, "\"images\":");
            if (string.IsNullOrEmpty(imagesBlock)) return result;

            // 简单遍历 "key": "value" 对（imageRef 都是 hex 字符串，URL 是双引号字符串，不嵌套对象）
            int i = 0;
            int n = imagesBlock.Length;
            while (i < n)
            {
                while (i < n && char.IsWhiteSpace(imagesBlock[i])) i++;
                if (i >= n) break;
                if (imagesBlock[i] != '"') { i++; continue; }
                // key
                int keyStart = ++i;
                while (i < n && imagesBlock[i] != '"') i++;
                if (i >= n) break;
                string key = imagesBlock.Substring(keyStart, i - keyStart);
                i++; // skip "
                while (i < n && (char.IsWhiteSpace(imagesBlock[i]) || imagesBlock[i] == ':')) i++;
                if (i >= n) break;
                if (imagesBlock[i] == 'n')
                {
                    // null url —— 跳过
                    while (i < n && imagesBlock[i] != ',' && imagesBlock[i] != '}') i++;
                }
                else if (imagesBlock[i] == '"')
                {
                    int valStart = ++i;
                    var sb = new StringBuilder();
                    bool escape = false;
                    while (i < n)
                    {
                        char c = imagesBlock[i++];
                        if (escape)
                        {
                            switch (c) { case '/': sb.Append('/'); break; case '\\': sb.Append('\\'); break; case '"': sb.Append('"'); break; default: sb.Append(c); break; }
                            escape = false;
                            continue;
                        }
                        if (c == '\\') { escape = true; continue; }
                        if (c == '"') break;
                        sb.Append(c);
                    }
                    if (!string.IsNullOrEmpty(key))
                        result[key] = sb.ToString();
                }
                while (i < n && imagesBlock[i] != ',' && imagesBlock[i] != '}') i++;
                if (i < n && imagesBlock[i] == ',') i++;
            }
            return result;
        }

        // ════════════════════════════════════════════════════════════
        // 4) DownloadImageBytesAsync — 下载 PNG 字节流
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 从 Figma CDN（S3）下载 PNG 字节。此请求不带 X-Figma-Token，URL 自带签名。
        /// </summary>
        public static async Task<byte[]> DownloadImageBytesAsync(string url, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(url)) throw new FigmaApiException(0, "图片 URL 为空");
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            HttpResponseMessage resp;
            try
            {
                resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { throw new FigmaApiException(0, "下载失败：" + ex.Message); }

            if (!resp.IsSuccessStatusCode)
                throw new FigmaApiException((int)resp.StatusCode, $"图片下载 HTTP {(int)resp.StatusCode}");

            try
            {
                return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new FigmaApiException(0, "读取图片字节失败：" + ex.Message);
            }
            finally
            {
                resp.Dispose();
            }
        }

        // ════════════════════════════════════════════════════════════
        // 5) TryParseFigmaUrl — 从 URL 拆 fileKey + nodeId
        // ════════════════════════════════════════════════════════════

        private static readonly Regex _urlKeyRegex =
            new Regex(@"figma\.com/(?:file|design|proto)/([A-Za-z0-9]+)", RegexOptions.Compiled);

        private static readonly Regex _urlNodeIdRegex =
            new Regex(@"[?&]node-id=([^&#]+)", RegexOptions.Compiled);

        /// <summary>
        /// 解析 Figma URL。支持 figma.com/file/XXX、figma.com/design/XXX?node-id=Y 等。
        /// 成功返回 fileKey 和 nodeId（可能为空）。
        /// </summary>
        public static bool TryParseFigmaUrl(string url, out string fileKey, out string nodeId)
        {
            fileKey = null;
            nodeId = null;
            if (string.IsNullOrWhiteSpace(url)) return false;

            var mKey = _urlKeyRegex.Match(url);
            if (!mKey.Success) return false;
            fileKey = mKey.Groups[1].Value;

            var mNode = _urlNodeIdRegex.Match(url);
            if (mNode.Success)
            {
                // Figma URL 用 "-" 代替 ":"（Web UI 会 encode），把它还原
                // 也可能是 URL-encoded "123%3A456"
                string raw = Uri.UnescapeDataString(mNode.Groups[1].Value);
                nodeId = raw.Replace('-', ':');
            }
            return true;
        }

        // ════════════════════════════════════════════════════════════
        // 内部：带重试的鉴权请求
        // ════════════════════════════════════════════════════════════

        private static async Task<string> SendAuthedAsync(HttpMethod method, string path, string pat, CancellationToken cancellationToken)
        {
            int retriesLeft = 1;
            while (true)
            {
                using var req = new HttpRequestMessage(method, BaseUrl + path);
                req.Headers.Add("X-Figma-Token", pat);

                HttpResponseMessage resp;
                try
                {
                    resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    throw new FigmaApiException(0, "网络请求失败：" + ex.Message);
                }

                string body;
                try
                {
                    body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    resp.Dispose();
                    throw new FigmaApiException((int)resp.StatusCode, "读取响应失败：" + ex.Message);
                }

                int code = (int)resp.StatusCode;
                resp.Dispose();

                if (code >= 200 && code < 300) return body;

                // 429 限流：退避 1s 重试 1 次
                if (code == 429 && retriesLeft > 0)
                {
                    retriesLeft--;
                    try { await Task.Delay(1000, cancellationToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    continue;
                }

                string hint = code switch
                {
                    401 => "PAT 无效或已过期",
                    403 => "PAT 权限不足（文件可能不属于此账号）",
                    404 => "Figma 文件或节点不存在",
                    429 => "调用过于频繁，请稍后再试",
                    _   => $"HTTP {code}"
                };
                throw new FigmaApiException(code, hint);
            }
        }

        // ════════════════════════════════════════════════════════════
        // 内部：JSON 小助手（Alpha 够用的手工抽取，不引入 Newtonsoft）
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 在 body 中查找 `"propName":{ ... }` 的完整子对象，返回包括大括号的 JSON 字符串。
        /// 支持嵌套大括号、字符串内的 "{" 转义处理。找不到返回 null。
        /// </summary>
        internal static string ExtractSubObject(string body, string propToken)
        {
            if (string.IsNullOrEmpty(body) || string.IsNullOrEmpty(propToken)) return null;
            int idx = body.IndexOf(propToken, StringComparison.Ordinal);
            if (idx < 0) return null;
            int braceStart = body.IndexOf('{', idx + propToken.Length);
            if (braceStart < 0) return null;

            int depth = 0;
            bool inString = false;
            bool escape = false;
            for (int i = braceStart; i < body.Length; i++)
            {
                char c = body[i];
                if (escape) { escape = false; continue; }
                if (inString)
                {
                    if (c == '\\') escape = true;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0) return body.Substring(braceStart, i - braceStart + 1);
                }
            }
            return null;
        }

        /// <summary>
        /// 从 `{"err":...,"images":{"<id>":"<url>",...}}` 里抽指定 id 的 URL。
        /// 解析失败（null / 不存在）返回 null。
        /// </summary>
        internal static string ExtractImagesUrl(string body, string nodeId)
        {
            if (string.IsNullOrEmpty(body) || string.IsNullOrEmpty(nodeId)) return null;
            string marker = "\"" + nodeId + "\":";
            int idx = body.IndexOf(marker, StringComparison.Ordinal);
            if (idx < 0) return null;
            int valStart = idx + marker.Length;
            // 跳空白
            while (valStart < body.Length && char.IsWhiteSpace(body[valStart])) valStart++;
            if (valStart >= body.Length) return null;
            // 可能是 null
            if (body[valStart] != '"')
                return null;
            valStart++;
            var sb = new StringBuilder();
            bool escape = false;
            for (int i = valStart; i < body.Length; i++)
            {
                char c = body[i];
                if (escape)
                {
                    // JSON 转义：常见 \/ \\ \" \n 等
                    switch (c)
                    {
                        case '/':  sb.Append('/');  break;
                        case '\\': sb.Append('\\'); break;
                        case '"':  sb.Append('"');  break;
                        case 'n':  sb.Append('\n'); break;
                        case 't':  sb.Append('\t'); break;
                        case 'r':  sb.Append('\r'); break;
                        default:   sb.Append(c);    break;
                    }
                    escape = false;
                    continue;
                }
                if (c == '\\') { escape = true; continue; }
                if (c == '"') return sb.ToString();
                sb.Append(c);
            }
            return null;
        }

        /// <summary>
        /// 从 body 最外层抽 `"key":"value"`。简单情况，不支持嵌套。找不到返回 null。
        /// </summary>
        internal static string ExtractTopLevelString(string body, string key)
        {
            if (string.IsNullOrEmpty(body)) return null;
            string marker = "\"" + key + "\":";
            int idx = body.IndexOf(marker, StringComparison.Ordinal);
            if (idx < 0) return null;
            int valStart = idx + marker.Length;
            while (valStart < body.Length && char.IsWhiteSpace(body[valStart])) valStart++;
            if (valStart >= body.Length || body[valStart] != '"') return null;
            valStart++;
            int end = body.IndexOf('"', valStart);
            if (end < 0) return null;
            return body.Substring(valStart, end - valStart);
        }
    }

    /// <summary>Figma /v1/me 响应 DTO。</summary>
    [Serializable]
    public sealed class FigmaUser
    {
        public string id;
        public string email;
        public string handle;
        public string img_url;
    }

    /// <summary>Figma node DTO（v2 含 TEXT / 复合 fills / typography 等）。</summary>
    /// <remarks>
    /// 字段名严格对齐 Figma REST API 响应 JSON（e.g. <c>absoluteBoundingBox</c>、
    /// <c>rectangleCornerRadii</c>、<c>style</c>、<c>characters</c>），方便 <c>UnityEngine.JsonUtility</c>
    /// 直接反序列化。IR 侧的字段改名（rect/size 等）由 <c>LayoutManifestWriter</c> 负责。
    ///
    /// JsonUtility 对"JSON 里 key 缺席"的处理：字段保留其默认值。因此 <see cref="opacity"/>
    /// 初始化为 <c>1f</c>、<see cref="visible"/> 初始化为 <c>true</c>，与 Figma 省略默认值
    /// 的行为对齐（Figma 在 opacity==1 / visible==true 时不发送对应 key）。
    ///
    /// v2 新增字段（PADR-014 / spec §6）：<see cref="characters"/>、<see cref="style"/>（TypeStyle）、
    /// <see cref="fills"/>、<see cref="strokes"/>、<see cref="strokeWeight"/>、<see cref="strokeAlign"/>、
    /// <see cref="strokeDashes"/>、<see cref="strokeCap"/>、<see cref="effects"/>、
    /// <see cref="layoutMode"/>、padding* 系列、<see cref="itemSpacing"/>、轴对齐 / sizing、
    /// <see cref="constraints"/>、<see cref="componentId"/>、<see cref="componentSetId"/>。
    /// 红线 3：v2 仅<b>新增</b>字段，未改名 v1 字段；DTO 是 [Serializable]，JsonUtility 按 key 名匹配，
    /// 老 JSON 反序列化新 DTO 时新字段保默认值，行为兼容。
    /// </remarks>
    [Serializable]
    public sealed class FigmaNode
    {
        // — 身份 / 结构 —
        public string id;
        public string name;
        public string type;
        public FigmaNode[] children;

        // — 几何 —
        public FigmaBoundingBox absoluteBoundingBox;

        // — 视觉属性 —
        /// <summary>Figma 在 opacity==1.0 时不发送此字段；初始化 1f 让 JsonUtility 默认值 align。</summary>
        public float opacity = 1f;

        /// <summary>Figma 在 visible==true 时不发送此字段；初始化 true 让 JsonUtility 默认值 align。</summary>
        public bool visible = true;

        /// <summary>统一圆角半径。Figma 省略 / 值为 0 语义相同（无圆角）。与 <see cref="rectangleCornerRadii"/> 互斥。</summary>
        public int cornerRadius;

        /// <summary>每角独立圆角 [TL, TR, BR, BL]。null / 空数组表示未设置。</summary>
        public int[] rectangleCornerRadii;

        // ─── v2 新增（spec §3.5.3 / §5 / §6 / §7） ───────────────────

        /// <summary>v2 · TEXT 节点的字符串内容。</summary>
        public string characters;

        /// <summary>v2 · TextStyle 块（TypeStyle，TEXT 节点必有；其他节点 null）。</summary>
        public FigmaTypeStyle style;

        /// <summary>v2 · 填充数组（SOLID / GRADIENT_LINEAR / GRADIENT_RADIAL / IMAGE 等多形态）。</summary>
        public FigmaPaint[] fills;

        /// <summary>v2 · 笔画数组。</summary>
        public FigmaPaint[] strokes;

        /// <summary>v2 · 笔画粗细像素。</summary>
        public float strokeWeight;

        /// <summary>v2 · 笔画对齐 INSIDE / CENTER / OUTSIDE。</summary>
        public string strokeAlign;

        /// <summary>v2 · 虚线模式数组。null / 空数组 = 实线。</summary>
        public float[] strokeDashes;

        /// <summary>v2 · 笔画端点 NONE / ROUND / SQUARE / LINE_ARROW / TRIANGLE_ARROW。</summary>
        public string strokeCap;

        /// <summary>v2 · 效果数组（drop-shadow / inner-shadow / blur）。</summary>
        public FigmaEffect[] effects;

        /// <summary>v2 · auto-layout 模式 NONE / HORIZONTAL / VERTICAL。</summary>
        public string layoutMode;

        public float paddingTop;
        public float paddingRight;
        public float paddingBottom;
        public float paddingLeft;

        public float itemSpacing;

        public string primaryAxisAlignItems;
        public string counterAxisAlignItems;
        public string primaryAxisSizingMode;
        public string counterAxisSizingMode;

        /// <summary>v2 · 约束（仅 layoutMode == NONE 生效）。</summary>
        public FigmaConstraints constraints;

        /// <summary>v2 · INSTANCE 节点的源组件 id。null / 空表示非 INSTANCE。</summary>
        public string componentId;
        /// <summary>v2 · 组件集合 id（变体场景）。可空。</summary>
        public string componentSetId;

        /// <summary>非 API 字段，把顶层 file 的 name 顺手塞这里方便 UI 展示。</summary>
        [NonSerialized] public string parentFileName;

        // — 类型判定 —

        /// <summary>
        /// v2 IR 可消费的 Figma 节点类型 —— 与 <c>hmi-layout.v2.schema.json</c> <c>Node.type.enum</c> 对齐。
        /// v2 在 v1 7 种基础上扩 3 种（TEXT / ELLIPSE / LINE）。POLYGON / STAR / SLICE / DOCUMENT / CANVAS 仍排除；
        /// POLYGON / STAR 由 writer 降级为 RECTANGLE + image fallback（spec §4.4），不在此处放行。
        /// </summary>
        public static bool IsPickable(FigmaNode node)
        {
            if (node == null || string.IsNullOrEmpty(node.id)) return false;
            return node.type == "FRAME"
                || node.type == "RECTANGLE"
                || node.type == "GROUP"
                || node.type == "COMPONENT"
                || node.type == "INSTANCE"
                || node.type == "VECTOR"
                || node.type == "BOOLEAN_OPERATION"
                || node.type == "TEXT"
                || node.type == "ELLIPSE"
                || node.type == "LINE";
        }

        /// <summary>
        /// 节点是否需要降级为 PNG fallback（POLYGON / STAR / 复杂矢量等）。
        /// writer 侧调用：返回 true 时把 IR 节点 type 改为 "RECTANGLE" 并发 image，metadata.fallbackNodes 记录。
        /// </summary>
        public static bool IsRasterizationFallback(FigmaNode node)
        {
            if (node == null || string.IsNullOrEmpty(node.type)) return false;
            return node.type == "POLYGON" || node.type == "STAR";
        }
    }

    /// <summary>Figma <c>absoluteBoundingBox</c> 原样 DTO（float / file-级全局坐标）。</summary>
    [Serializable]
    public sealed class FigmaBoundingBox
    {
        public float x;
        public float y;
        public float width;
        public float height;
    }

    // ════════════════════════════════════════════════════════════
    // v2 新增 DTO（与 Figma REST API 严格对齐）
    // ════════════════════════════════════════════════════════════

    /// <summary>v2 · Figma TextStyle / TypeStyle 块。</summary>
    [Serializable]
    public sealed class FigmaTypeStyle
    {
        public string fontFamily;
        public string fontPostScriptName;
        public float fontSize;
        public int fontWeight;
        public bool italic;
        public string textAlignHorizontal;
        public string textAlignVertical;

        /// <summary>行高单位 PIXELS / FONT_SIZE_PERCENTAGE / INTRINSIC_PERCENTAGE / AUTO。</summary>
        public string lineHeightUnit;
        public float lineHeightPx;
        public float lineHeightPercent;
        public float lineHeightPercentFontSize;

        public float letterSpacing;
        public string textCase;
        public string textDecoration;
        public float paragraphSpacing;
        public float paragraphIndent;
    }

    /// <summary>v2 · Figma Paint（fills / strokes 的元素）。union 形态。</summary>
    [Serializable]
    public sealed class FigmaPaint
    {
        public string type;
        public bool visible = true;
        public float opacity = 1f;
        public string blendMode;

        // — SOLID —
        public FigmaColor color;

        // — GRADIENT_LINEAR / GRADIENT_RADIAL / GRADIENT_ANGULAR / GRADIENT_DIAMOND —
        public FigmaVec2[] gradientHandlePositions;
        public FigmaColorStop[] gradientStops;

        // — IMAGE —
        public string imageRef;
        public string scaleMode;
    }

    /// <summary>v2 · Figma Color (RGBA 0-1 浮点)。</summary>
    [Serializable]
    public sealed class FigmaColor
    {
        public float r;
        public float g;
        public float b;
        public float a = 1f;
    }

    [Serializable]
    public sealed class FigmaVec2
    {
        public float x;
        public float y;
    }

    [Serializable]
    public sealed class FigmaColorStop
    {
        public float position;
        public FigmaColor color;
    }

    /// <summary>v2 · Figma Effect。</summary>
    [Serializable]
    public sealed class FigmaEffect
    {
        public string type;
        public bool visible = true;
        public float radius;
        public float spread;
        public FigmaColor color;
        public FigmaVec2 offset;
        public string blendMode;
    }

    /// <summary>v2 · Figma Layout Constraints。</summary>
    [Serializable]
    public sealed class FigmaConstraints
    {
        /// <summary>LEFT / RIGHT / LEFT_RIGHT / CENTER / SCALE。</summary>
        public string horizontal;
        /// <summary>TOP / BOTTOM / TOP_BOTTOM / CENTER / SCALE。</summary>
        public string vertical;
    }

    /// <summary>Figma API 调用异常。StatusCode 为 0 表示非 HTTP 层错误。</summary>
    public sealed class FigmaApiException : Exception
    {
        public int StatusCode { get; }
        public FigmaApiException(int statusCode, string message) : base(message) { StatusCode = statusCode; }
    }
}
