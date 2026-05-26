// Sprint 5 demo · Task 6 · SimpleImportView
//
// demo 录屏专用·一窗口一按钮的最小 Figma → UXML 闭环。
//
// 与 d17fe51 ImportView 的关系：
//   d17fe51 ImportView 1225 行带 5 状态机 / 多卡片 / cancel token / progress watcher /
//   PADR-014 + ADR-001..004 全部生产级正确路径，演示 demo 录屏不需要那些。
//   本类是独立 EditorWindow，不动 ImportView 一个字符，与生产路径并存。
//
// 红线确认：
//   - 红线 2（public API）：本类是新增，不改任何既有 public 签名。
//   - 红线 3（序列化字段）：无 [Serializable]，不动既有 ScriptableObject。
//   - 红线 5（Editor 生命周期）：无 [InitializeOnLoad]，OnEnable 仅恢复 EditorPrefs。
//   - 红线 7（secrets）：PAT 走 EditorPrefs（FigmaCredentials 已存在的 key），不进 git。
//
// IMGUI 而非 UI Toolkit：demo 模式 Task 4 的 UXML/USS 自身路径还在验证，
// 输入卡走 IMGUI 解耦风险更低（且 IMGUI Repaint 行为最稳，进度反馈对录屏最友好）。

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using HmiStudio.Data;
using HmiStudio.FigmaBridge;
using HmiStudio.Ui.Services;

namespace HmiStudio.Ui.Views
{
    /// <summary>
    /// Sprint 5 demo · 录屏专用最小闭环：粘 Figma URL + PAT → 一键导入 → UXML/USS/PanelSettings 落盘。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 6 步流程（每步 status 区追加一行 · 不弹 modal dialog）：
    /// 1. ParseFigmaUrl 拆 fileKey + nodeId
    /// 2. GetFileNodeAsync → LayoutManifestWriter.Build → 拉根直接子节点 PNG → IR JSON 落盘
    /// 3. FigmaImageFetcher 拉 reference.png → 写回 IR.Source.ReferenceImage → 重新 emit IR
    /// 4. HmiLayoutBuildService.BuildFromLayoutFile（reader → sprite importer → UXML/USS builder）
    /// 5. HmiPanelSettingsService.FindOrCreateDefault（不创 prefab · 仅 Log 提示）
    /// 6. CollectMissingSprites + inline status（review §3 选项 D · 缺图不阻断）
    /// </para>
    /// <para>
    /// 已知限制（demo 模式可接受）：
    /// - PNG 拉取走 IR 全树 emit Image 节点（writer 单一权威 · §5A 修复 · scale=2 HiDPI），
    ///   仍未拉 imageRef（用户 paste 的位图素材 / 音乐封面），生产路径 ImportView 才拉。
    /// - 不带 cancel token，按钮按下到结束期间不可取消。
    /// - 失败回退仅 Log + status 区报错，不弹 dialog 不写 BuildArtifact。
    /// </para>
    /// </remarks>
    public sealed class SimpleImportView : EditorWindow
    {
        // ── EditorPrefs key 与 FigmaCredentials 共享 PAT ──
        // FigmaCredentials.Pat 用 "HMI.Workspace.Figma.PAT"，本窗口直接复用，
        // 老板在 ImportView 里登过的 PAT 这边自动就有。
        private const string FigmaAssetRoot = "Assets/HMI_Import/Figma";

        // ── 状态字段 ──
        private string _url = string.Empty;
        private string _pat = string.Empty;
        private bool _showPat;
        private string _status = string.Empty;
        private bool _running;
        private Vector2 _statusScroll;

        [MenuItem("HMI Studio/Demo/Sprint 5 · Simple Import View")]
        public static void OpenWindow()
        {
            var w = GetWindow<SimpleImportView>("HMI Demo · Simple Import");
            w.minSize = new Vector2(520, 360);
            w.Show();
        }

        private void OnEnable()
        {
            // PAT 从 FigmaCredentials EditorPrefs 恢复（与 d17fe51 ImportView 同源）
            _pat = FigmaCredentials.Pat ?? string.Empty;
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Sprint 5 demo · 一键 Figma → UXML 导入", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "粘贴含 node-id 的 Figma URL + PAT，按一键导入。完整生产路径请用 HMI Workspace · Import 页。",
                MessageType.Info);

            EditorGUILayout.Space(8);

            using (new EditorGUI.DisabledScope(_running))
            {
                _url = EditorGUILayout.TextField("Figma URL", _url);

                EditorGUILayout.BeginHorizontal();
                if (_showPat)
                    _pat = EditorGUILayout.TextField("PAT", _pat);
                else
                    _pat = EditorGUILayout.PasswordField("PAT", _pat);
                _showPat = GUILayout.Toggle(_showPat, "显示", "Button", GUILayout.Width(50));
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.Space(6);

                using (new EditorGUI.DisabledScope(
                    string.IsNullOrWhiteSpace(_url) || string.IsNullOrWhiteSpace(_pat)))
                {
                    if (GUILayout.Button("一键导入", GUILayout.Height(32)))
                    {
                        // 持久化 PAT（与 FigmaCredentials 共享 key · 重启 Tuanjie 不丢）
                        FigmaCredentials.Pat = _pat;
                        _ = OnImportClickedAsync();
                    }
                }
            }

            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField("Status", EditorStyles.boldLabel);
            using (var scroll = new EditorGUILayout.ScrollViewScope(_statusScroll, GUILayout.MinHeight(160)))
            {
                _statusScroll = scroll.scrollPosition;
                EditorGUILayout.SelectableLabel(
                    string.IsNullOrEmpty(_status) ? "（等待操作）" : _status,
                    EditorStyles.textArea,
                    GUILayout.ExpandHeight(true));
            }
        }

        // ════════════════════════════════════════════════════════════
        // 主流程
        // ════════════════════════════════════════════════════════════

        private async Task OnImportClickedAsync()
        {
            _running = true;
            _status = string.Empty;
            Repaint();

            try
            {
                // ── Step 1/6 · 解析 URL ───────────────────────────
                AppendStatus("Step 1/6: 解析 Figma URL ...");
                if (!FigmaClient.TryParseFigmaUrl(_url, out string fileKey, out string nodeId))
                {
                    AppendStatus("失败：URL 不含 figma.com/{file|design}/{key} 段");
                    return;
                }
                if (string.IsNullOrEmpty(nodeId))
                {
                    AppendStatus("失败：URL 缺少 node-id（请在 Figma 中选中 Frame 后复制链接）");
                    return;
                }
                AppendStatus($"  fileKey={fileKey}  nodeId={nodeId}");

                // ── Step 2/6 · 拉资产 + 写 IR ─────────────────────
                AppendStatus($"Step 2/6: 拉资产 (fileKey={fileKey}) ...");
                FigmaNode rootNode;
                try
                {
                    rootNode = await FigmaClient.GetFileNodeAsync(fileKey, nodeId, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    AppendStatus($"失败：拉根节点 metadata 异常 → {ex.Message}");
                    Debug.LogException(ex);
                    return;
                }
                AppendStatus($"  根节点 name=\"{rootNode.name}\" type={rootNode.type}");

                var pulledAtUtc = DateTime.UtcNow;
                HmiLayoutIr ir;
                try
                {
                    ir = LayoutManifestWriter.Build(
                        rootNode, fileKey, rootNode.parentFileName ?? "Untitled", pulledAtUtc);
                }
                catch (Exception ex)
                {
                    AppendStatus($"失败：LayoutManifestWriter.Build 异常 → {ex.Message}");
                    Debug.LogException(ex);
                    return;
                }

                // 落盘目录约定：与 ImportView 一致 —— Assets/HMI_Import/Figma/{fileName}/{rootSafeName}/
                string fileNameSeg = SanitizeForFs(rootNode.parentFileName ?? "Untitled");
                string rootSeg = ir?.Tree?.SafeName ?? SanitizeForFs(rootNode.name ?? "Root");
                string targetDirRel = $"{FigmaAssetRoot}/{fileNameSeg}/{rootSeg}";
                Directory.CreateDirectory(targetDirRel);

                // 全树遍历 IR · 收集 writer emit Image 的节点（writer 是单一权威 · §5A 修复）
                // 旧逻辑（depth=1 + Take(MaxBatchSize) + scale=1f）拉到的是没 emit Image 的容器，
                // 失配率 ≈ 100%。新逻辑：irNode.Image != null → 该节点应有 PNG → 拉。
                int pngOk = 0, pngSkip = 0;
                try
                {
                    // 收集 emit Image 的节点（IR id → IrNode），同时建索引拿权威文件名
                    var imageBearing = new List<IrNode>();
                    CollectImageBearingNodes(ir?.Tree, imageBearing);

                    if (imageBearing.Count == 0)
                    {
                        AppendStatus("  ⚠️ IR 无 emit Image 节点 · 跳过拉图（demo 模式宽容）");
                    }
                    else
                    {
                        AppendStatus($"  收集到 {imageBearing.Count} 个 emit Image 节点 · scale=2 · 分批拉取 ...");
                        var nodeById = new Dictionary<string, IrNode>(imageBearing.Count, StringComparer.Ordinal);
                        foreach (var n in imageBearing) nodeById[n.Id] = n;

                        const float Scale = 2f; // HiDPI · 与 reference screenshot 一致
                        int batchSize = FigmaClient.MaxBatchSize;
                        int totalBatches = (imageBearing.Count + batchSize - 1) / batchSize;

                        for (int i = 0; i < imageBearing.Count; i += batchSize)
                        {
                            var batchIds = imageBearing
                                .Skip(i).Take(batchSize)
                                .Select(n => n.Id).ToList();
                            int batchIdx = i / batchSize + 1;
                            AppendStatus($"  批次 {batchIdx}/{totalBatches}: {batchIds.Count} 个 ...");

                            Dictionary<string, string> urls;
                            try
                            {
                                urls = await FigmaClient.GetImageUrlsAsync(
                                    fileKey, batchIds, Scale, CancellationToken.None);
                            }
                            catch (Exception batchEx)
                            {
                                AppendStatus($"    批次 {batchIdx} GetImageUrlsAsync 异常（跳过整批）: {batchEx.Message}");
                                Debug.LogWarning($"[SimpleImportView] batch {batchIdx} urls: {batchEx}");
                                pngSkip += batchIds.Count;
                                continue;
                            }

                            foreach (var batchNodeId in batchIds)
                            {
                                if (!urls.TryGetValue(batchNodeId, out var url) || string.IsNullOrEmpty(url))
                                {
                                    // Figma 偶尔拒生成（quota / type 不支持）
                                    pngSkip++;
                                    continue;
                                }
                                if (!nodeById.TryGetValue(batchNodeId, out var irNode)
                                    || string.IsNullOrEmpty(irNode.Image))
                                {
                                    pngSkip++;
                                    continue;
                                }

                                byte[] bytes;
                                try
                                {
                                    bytes = await FigmaClient.DownloadImageBytesAsync(url, CancellationToken.None);
                                }
                                catch (Exception dlEx)
                                {
                                    pngSkip++;
                                    Debug.LogWarning($"[SimpleImportView] PNG 下载跳过 {irNode.SafeName}: {dlEx.Message}");
                                    continue;
                                }

                                // 落盘：targetDirRel 平铺（builder CopyImagesIntoLayout 从此处复制到 layout/images/）
                                string filePath = Path.Combine(targetDirRel, irNode.Image);
                                File.WriteAllBytes(filePath, bytes);
                                pngOk++;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppendStatus($"  PNG 拉取异常（继续）: {ex.Message}");
                    Debug.LogException(ex);
                }
                AppendStatus($"  PNG 落盘 ok={pngOk} skip={pngSkip}");

                // ── Step 2/6 续 · imageRef → S3 URL → PNG 字节（§5B）──
                // 背景：§5A 修了 node ID 光栅化（VECTOR / leaf-FRAME 走 /v1/images?ids=...），
                //   但 RECTANGLE/FRAME with imageFill（用户 paste 的位图：头像 / 音乐封面 / 地图 / 月亮里星星 / 空调内部图标）
                //   走另一个端点 /v1/files/{key}/images（imageRef → S3 URL），§5A 没修。
                // 命名约定：与 LayoutManifestWriter line 516 对称 ——
                //   IrPaint.ImageFile = SanitizeImageRefToFileName(imageRef) + ".png"（writer 已算好）
                //   builder UxmlLayoutBuilder line 671 引用 url("./images/{ImageFile}")
                //   落盘直接复用 IrPaint.ImageFile，避免跨 asmdef 调 internal sanitize 函数。
                AppendStatus("Step 2/6 续: imageFill (imageRef) 拉取 ...");
                // 收集 (imageRef → imageFile) pair · 文件名直接复用 writer 已 sanitize 好的 IrPaint.ImageFile
                // （LayoutManifestWriter line 516 写入：ImageFile = SanitizeImageRefToFileName(imageRef) + ".png"），
                // 不跨 asmdef 调 internal。
                var imageRefMap = CollectImageRefs(ir?.Tree);
                AppendStatus($"  收集到 {imageRefMap.Count} 个 imageRef ...");
                if (imageRefMap.Count > 0)
                {
                    Dictionary<string, string> refUrls;
                    try
                    {
                        // 单一 GET 拉文件全 imageRef map · 不需 batch
                        refUrls = await FigmaClient.GetImageRefUrlsAsync(fileKey, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        AppendStatus($"  GetImageRefUrlsAsync 异常（imageRef 跳过）: {ex.Message}");
                        Debug.LogWarning($"[SimpleImportView] GetImageRefUrlsAsync: {ex}");
                        refUrls = new Dictionary<string, string>(StringComparer.Ordinal);
                    }

                    int refOk = 0, refSkip = 0;
                    foreach (var kv in imageRefMap)
                    {
                        string imageRef = kv.Key;
                        string fileName = kv.Value;
                        if (!refUrls.TryGetValue(imageRef, out var url) || string.IsNullOrEmpty(url))
                        {
                            refSkip++;
                            continue;
                        }
                        try
                        {
                            byte[] refBytes = await FigmaClient.DownloadImageBytesAsync(url, CancellationToken.None);
                            string refPath = Path.Combine(targetDirRel, fileName);
                            File.WriteAllBytes(refPath, refBytes);
                            refOk++;
                        }
                        catch (Exception dlEx)
                        {
                            refSkip++;
                            Debug.LogWarning($"[SimpleImportView] imageRef PNG 下载跳过 {imageRef}: {dlEx.Message}");
                        }
                    }
                    AppendStatus($"  imageRef PNG 落盘 ok={refOk} skip={refSkip}");
                }

                // ── Step 3/6 · 拉 reference screenshot ────────────
                AppendStatus("Step 3/6: 拉 reference screenshot ...");
                string targetDirAbs = Path.GetFullPath(targetDirRel);
                try
                {
                    string refAbs = await FigmaImageFetcher.FetchReferenceScreenshot(
                        fileKey, nodeId, targetDirAbs, rootSeg, _pat);

                    // 写回 IR.Source.ReferenceImage（schema：相对 IR JSON 同目录的 PNG 文件名）
                    if (ir.Source != null)
                    {
                        ir.Source.ReferenceImage = $"{rootSeg}_reference.png";
                    }
                    AppendStatus($"  reference: {refAbs}");
                }
                catch (Exception ex)
                {
                    AppendStatus($"  reference 拉取失败（继续无 reference）: {ex.Message}");
                    Debug.LogWarning($"[SimpleImportView] FetchReferenceScreenshot: {ex}");
                }

                // ── Step 4/6 · IR JSON 落盘 + emit UXML/USS/tokens ─
                AppendStatus("Step 4/6: 写 IR + .uxml + .uss + tokens.uss ...");
                string irAbsPath = Path.GetFullPath(
                    Path.Combine(targetDirRel, HmiLayoutBuildService.LayoutFileName));
                try
                {
                    LayoutManifestWriter.WriteToFile(ir, irAbsPath);
                }
                catch (Exception ex)
                {
                    AppendStatus($"失败：写 IR JSON → {ex.Message}");
                    Debug.LogException(ex);
                    return;
                }

                AssetDatabase.Refresh(); // 让 reader / sprite importer 看到新落盘的 PNG + JSON

                HmiLayoutBuildService.Result buildResult;
                try
                {
                    buildResult = HmiLayoutBuildService.BuildFromLayoutFile(irAbsPath);
                }
                catch (Exception ex)
                {
                    AppendStatus($"失败：BuildFromLayoutFile → {ex.GetType().Name}: {ex.Message}");
                    Debug.LogException(ex);
                    return;
                }
                AppendStatus($"  UXML: {buildResult.UxmlPath}");
                if (!string.IsNullOrEmpty(buildResult.UssPath))
                    AppendStatus($"  USS:  {buildResult.UssPath}");
                if (!string.IsNullOrEmpty(buildResult.TokensUssPath))
                    AppendStatus($"  tokens: {buildResult.TokensUssPath}");

                // ── Step 5/6 · PanelSettings ──────────────────────
                AppendStatus("Step 5/6: 自动绑 PanelSettings ...");
                try
                {
                    var (psGuid, psPath) = HmiPanelSettingsService.FindOrCreateDefault();
                    AppendStatus($"  PanelSettings: {psPath}（拖 .uxml 进 Scene 时手动指定即可）");
                    Debug.Log($"[SimpleImportView] PanelSettings ready · guid={psGuid} · path={psPath}");
                }
                catch (Exception ex)
                {
                    AppendStatus($"  PanelSettings 创建失败（继续）: {ex.Message}");
                    Debug.LogException(ex);
                }

                // ── Step 6/6 · 缺图 inline status（review §3 选项 D · 不弹 dialog）──
                AppendStatus("Step 6/6: 完成");

                List<string> missing = null;
                try
                {
                    // 重新 read 一次拿到的 IR（带 ReferenceImage / 一致快照），喂给 CollectMissingSprites
                    var freshIr = LayoutManifestReader.ReadFromFile(irAbsPath);
                    missing = HmiLayoutBuildService.CollectMissingSprites(freshIr, irAbsPath);
                }
                catch (Exception ex)
                {
                    AppendStatus($"  CollectMissingSprites 异常（跳过缺图汇报）: {ex.Message}");
                    Debug.LogWarning($"[SimpleImportView] CollectMissingSprites: {ex}");
                }

                if (missing != null && missing.Count > 0)
                {
                    AppendStatus(string.Empty);
                    AppendStatus($"⚠️ {missing.Count} 节点缺图 · 参考 reference.png 校对：");
                    int show = Math.Min(5, missing.Count);
                    for (int i = 0; i < show; i++)
                    {
                        AppendStatus($"  - {missing[i]}");
                    }
                    if (missing.Count > 5)
                    {
                        AppendStatus($"  ... 还有 {missing.Count - 5} 个");
                    }
                }
                else if (missing != null)
                {
                    AppendStatus(string.Empty);
                    AppendStatus("所有节点图齐全 · 在 UI Builder 中用 reference.png 跟实际渲染对照");
                }

                // 选中 + Ping UXML 让录屏看到落盘点
                var uxmlObj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(buildResult.UxmlPath);
                if (uxmlObj != null)
                {
                    Selection.activeObject = uxmlObj;
                    EditorGUIUtility.PingObject(uxmlObj);
                }
            }
            catch (Exception ex)
            {
                // 兜底：未预期异常仅 inline + LogException，不弹 dialog
                AppendStatus($"失败（未预期）: {ex.GetType().Name}: {ex.Message}");
                Debug.LogException(ex);
            }
            finally
            {
                _running = false;
                Repaint();
            }
        }

        // ── 工具 ──

        private void AppendStatus(string line)
        {
            _status += line + "\n";
            // 保持 scroll 在底
            _statusScroll = new Vector2(0, float.MaxValue);
            Repaint();
        }

        /// <summary>
        /// 全树遍历 IR · 收集所有 <see cref="IrNode.Image"/> 非空的节点。
        /// </summary>
        /// <remarks>
        /// §5A 修复：writer (LayoutManifestWriter) 是 emit Image 的单一权威 ——
        /// VECTOR / BOOLEAN_OPERATION 总 emit · INSTANCE/COMPONENT/leaf-FRAME 通过 IsLikelyIconNode emit。
        /// 这里只跟随 writer 决策，不重新判定。null/empty .Image 表示 writer 已决定该节点不需 PNG，跳过。
        /// </remarks>
        private static void CollectImageBearingNodes(IrNode node, List<IrNode> result)
        {
            if (node == null) return;
            if (!string.IsNullOrEmpty(node.Image) && !string.IsNullOrEmpty(node.Id))
            {
                result.Add(node);
            }
            if (node.Children != null)
            {
                foreach (var c in node.Children)
                    CollectImageBearingNodes(c, result);
            }
        }

        /// <summary>
        /// 全树遍历 IR · 收集 IMAGE type fill 的 (imageRef → imageFile) 映射（§5B）。
        /// </summary>
        /// <remarks>
        /// 与 <see cref="CollectImageBearingNodes"/> 互补：
        /// <list type="bullet">
        ///   <item>CollectImageBearingNodes 走 IrNode.Image（节点级光栅化 PNG · /v1/images?ids=...）</item>
        ///   <item>CollectImageRefs 走 IrNode.Style.Fills[].ImageRef（位图 paint · /v1/files/{key}/images）</item>
        /// </list>
        /// 一个节点可能同时命中两条路径（例如 leaf-FRAME with imageFill），它们写不同文件名互不覆盖。
        /// 字典 key=imageRef 去重：多节点引用同一 imageRef 只下一次；
        /// value=writer 已 sanitize 的 ImageFile 文件名（与 builder 的 url("./images/{ImageFile}") 对称），
        /// 由此**不跨 asmdef** 调 LayoutManifestWriter.SanitizeImageRefToFileName(internal)。
        /// </remarks>
        private static Dictionary<string, string> CollectImageRefs(IrNode root)
        {
            var refs = new Dictionary<string, string>(StringComparer.Ordinal);
            CollectImageRefsRecursive(root, refs);
            return refs;
        }

        private static void CollectImageRefsRecursive(IrNode node, Dictionary<string, string> refs)
        {
            if (node == null) return;
            if (node.Style?.Fills != null)
            {
                foreach (var fill in node.Style.Fills)
                {
                    if (fill != null
                        && fill.Type == "IMAGE"
                        && !string.IsNullOrEmpty(fill.ImageRef)
                        && !string.IsNullOrEmpty(fill.ImageFile)
                        && !refs.ContainsKey(fill.ImageRef))
                    {
                        refs[fill.ImageRef] = fill.ImageFile;
                    }
                }
            }
            if (node.Children != null)
            {
                foreach (var c in node.Children)
                    CollectImageRefsRecursive(c, refs);
            }
        }

        /// <summary>
        /// 文件系统安全的文件名（与 ImportView.Sanitize 同语义但独立实现 · demo 不跨 internal）。
        /// 字母数字 + 中文保留，其它转 '_'。
        /// </summary>
        private static string SanitizeForFs(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "Untitled";
            var sb = new System.Text.StringBuilder(raw.Length);
            foreach (var ch in raw)
            {
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-') sb.Append(ch);
                else if (ch >= 0x4E00 && ch <= 0x9FFF) sb.Append(ch); // CJK 保留可读性
                else sb.Append('_');
            }
            string s = sb.ToString();
            return string.IsNullOrEmpty(s) ? "Untitled" : s;
        }
    }
}
