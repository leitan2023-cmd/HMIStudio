using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// HMI Layout IR v2 → UXML + USS 输出（PADR-014 / PADR-001 兑现）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 输出形态（spec §3.A 落盘）：
    /// </para>
    /// <list type="bullet">
    /// <item><c>Assets/HMI_Layouts/&lt;rootSafe&gt;/&lt;rootSafe&gt;.uxml</c> — VisualTreeAsset，主结构</item>
    /// <item><c>Assets/HMI_Layouts/&lt;rootSafe&gt;/&lt;rootSafe&gt;.uss</c> — StyleSheet，节点样式</item>
    /// <item><c>Assets/HMI_Layouts/&lt;rootSafe&gt;/images/&lt;safe&gt;.png</c> — 仅 IMAGE fills / VECTOR / fallback 节点</item>
    /// <item><c>Assets/HMI_Layouts/hmi-tokens.uss</c> — 全局 token 表（PADR-010 策略 B + C）</item>
    /// </list>
    /// <para>
    /// 节点 → UXML 映射（spec §4 / §5 / §6）：
    /// </para>
    /// <list type="bullet">
    /// <item>FRAME / GROUP / RECTANGLE / COMPONENT / INSTANCE → <c>&lt;ui:VisualElement&gt;</c></item>
    /// <item>TEXT → <c>&lt;ui:Label text="..."&gt;</c></item>
    /// <item>ELLIPSE → VisualElement + USS <c>border-radius: 50%</c></item>
    /// <item>LINE → 1px 容器 VisualElement + USS background-color</item>
    /// <item>VECTOR / BOOLEAN_OPERATION / fallback → VisualElement + background-image url(images/&lt;safe&gt;.png)</item>
    /// </list>
    /// <para>
    /// 颜色策略（PADR-010）：所有 SOLID fills/strokes 颜色走 <c>var(--color-auto-RRGGBBAA)</c>，
    /// 在 hmi-tokens.uss 自动注册（去重）。已有 tokenRef 时走 <c>var(--&lt;tokenRef&gt;)</c>。
    /// </para>
    /// <para>
    /// 坐标策略：M0 走绝对定位 <c>position: absolute; left/top</c>（spec §7.4 折中决策）。
    /// auto-layout flex 渲染推迟 M1。
    /// </para>
    /// </remarks>
    public static class UxmlLayoutBuilder
    {
        /// <summary>全局 token 表（hmi-tokens.uss）AssetDatabase 相对路径，单文件全 layout 共享。</summary>
        public const string GlobalTokensUssPath = "Assets/HMI_Layouts/hmi-tokens.uss";

        // ════════════════════════════════════════════════════════════
        // Public API
        // ════════════════════════════════════════════════════════════

        public sealed class BuildResult
        {
            /// <summary>UXML 资源 AssetDatabase 相对路径。</summary>
            public string UxmlPath;
            /// <summary>USS 资源 AssetDatabase 相对路径（节点级样式）。</summary>
            public string UssPath;
            /// <summary>全局 tokens.uss 路径（全 layout 共享）。</summary>
            public string TokensUssPath;
            /// <summary>image 子目录（fallback / IMAGE fills 落盘位置），可能为空。</summary>
            public string ImagesDir;
            /// <summary>本次 build 注册到 token 表的颜色 token 名集合（仅本次新增的，不含已存在）。</summary>
            public string[] NewlyRegisteredTokens;
        }

        /// <summary>
        /// IR → UXML+USS 落盘。
        /// </summary>
        /// <param name="ir">IR v2 模型。</param>
        /// <param name="imageBaseDir">原 PNG 所在目录（writer 落盘的 figma import 目录），Assets 相对。
        /// fallback / VECTOR 节点的 PNG 从此处复制 / 引用到目标 layout 的 images/ 子目录。</param>
        /// <param name="outputRootDir">输出根目录（Assets 相对），通常 <c>"Assets/HMI_Layouts"</c>。</param>
        /// <returns>BuildResult 含产物路径。</returns>
        public static BuildResult Build(HmiLayoutIr ir, string imageBaseDir, string outputRootDir)
        {
            if (ir == null) throw new ArgumentNullException(nameof(ir));
            if (ir.Tree == null || ir.Source == null || ir.Frame == null)
                throw new ArgumentException("IR 不完整（Source/Frame/Tree 三者缺失）", nameof(ir));
            if (string.IsNullOrEmpty(outputRootDir))
                throw new ArgumentException("outputRootDir 必填", nameof(outputRootDir));

            string rootSafe = ir.Tree.SafeName;
            string layoutDir = (outputRootDir.TrimEnd('/') + "/" + rootSafe).Replace('\\', '/');
            string uxmlPath = layoutDir + "/" + rootSafe + ".uxml";
            string ussPath = layoutDir + "/" + rootSafe + ".uss";
            string imagesDir = layoutDir + "/images";

            EnsureAssetFolder(layoutDir);

            // ─── 0. Sprint 5 demo Task 4：用 AssetNodeClassifier 标 NodeRenderMode（Builder 反射桥接） ───
            // 跨 asmdef 单向依赖：FigmaBridge → 不能直引 HmiStudio.Ui.Services。
            // demo 模式接受反射 cost（O(N) · 50 节点 ≈ 几十 ms · 可控）。
            AnnotateRenderModesRecursive(ir.Tree);

            // ─── 1. 加载 / 初始化全局 token 表 ───
            EnsureAssetFolder(outputRootDir);
            var tokenRegistry = LoadOrInitTokenRegistry(GlobalTokensUssPath);
            var newTokens = new List<string>();

            // ─── 2. 遍历 IR 收集 image fallback ───
            bool needsImagesDir = false;
            CollectImageNeeds(ir.Tree, ref needsImagesDir);
            if (needsImagesDir)
            {
                EnsureAssetFolder(imagesDir);
                CopyImagesIntoLayout(ir.Tree, imageBaseDir, imagesDir);
            }

            // T-105-06 续：缓存 images/ 绝对路径，让 EmitUxmlNode 判 PNG 实际存在性
            // （PNG 缺失时降级为占位边框而非写出失效 url）
            _currentLayoutImagesAbsDir = AssetPathToAbs(imagesDir);

            // ─── 3. 生成 UXML AST + USS 选择器 ───
            var uxmlSb = new StringBuilder(8192);
            var ussSb = new StringBuilder(8192);

            uxmlSb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
            uxmlSb.Append("<ui:UXML xmlns:ui=\"UnityEngine.UIElements\" xmlns:uie=\"UnityEditor.UIElements\">\n");
            // 引用本 layout 的节点级 USS 与全局 token USS
            uxmlSb.Append("    <Style src=\"project://database/").Append(GlobalTokensUssPath).Append("\" />\n");
            uxmlSb.Append("    <Style src=\"./").Append(rootSafe).Append(".uss\" />\n");

            // 根节点级样式（设宽高，作为 layout 容器）
            ussSb.Append("/* Generated by UxmlLayoutBuilder · PADR-014 · ").Append(ir.Source.FileName).Append(" · ").Append(rootSafe).Append(" */\n");
            ussSb.Append("/* DO NOT EDIT BY HAND — re-import from Figma to regenerate */\n\n");

            // 渲染节点（递归）
            EmitUxmlNode(uxmlSb, ussSb, ir.Tree, parentRect: null, depth: 1, isRoot: true,
                tokenRegistry: tokenRegistry, newTokens: newTokens, imagesDirRel: "images");

            uxmlSb.Append("</ui:UXML>\n");

            // ─── 4. 落盘 UXML / USS ───
            File.WriteAllText(AssetPathToAbs(uxmlPath), uxmlSb.ToString(), new UTF8Encoding(false));
            File.WriteAllText(AssetPathToAbs(ussPath), ussSb.ToString(), new UTF8Encoding(false));

            // ─── 5. 写入全局 token 表（如有新增）───
            if (newTokens.Count > 0)
            {
                WriteTokenRegistry(GlobalTokensUssPath, tokenRegistry);
            }

            // ─── 6. AssetDatabase 刷新 ───
            AssetDatabase.ImportAsset(uxmlPath, ImportAssetOptions.ForceUpdate);
            AssetDatabase.ImportAsset(ussPath, ImportAssetOptions.ForceUpdate);
            if (newTokens.Count > 0)
                AssetDatabase.ImportAsset(GlobalTokensUssPath, ImportAssetOptions.ForceUpdate);

            return new BuildResult
            {
                UxmlPath = uxmlPath,
                UssPath = ussPath,
                TokensUssPath = GlobalTokensUssPath,
                ImagesDir = needsImagesDir ? imagesDir : null,
                NewlyRegisteredTokens = newTokens.ToArray(),
            };
        }

        /// <summary>
        /// 纯字符串预览入口 —— 不写文件、不调 AssetDatabase / EditorAPI、纯 StringBuilder。
        /// </summary>
        /// <remarks>
        /// T-105-06 续 2 引入。用于：
        /// <list type="bullet">
        /// <item>EditMode 单元测试（NUnit）—— 断言 USS / UXML 文本片段，无需 Unity 真实导入。</item>
        /// <item>开发期"伪冒烟"—— dev 在 dev-log 贴 4 节点 fixture 输出，证明 typography / ELLIPSE / IMAGE 三路径都通。</item>
        /// </list>
        /// 与 <see cref="Build"/> 的差异：
        /// <list type="number">
        /// <item>不写 .uxml / .uss / tokens.uss 三文件（不 File.WriteAllText）。</item>
        /// <item>不复制 image PNG（image fallback 路径走"PNG 永远缺失"分支）。</item>
        /// <item>不调 AssetDatabase.ImportAsset / IsValidFolder / CreateFolder。</item>
        /// </list>
        /// 行为不变量（与 Build 共享 EmitUxmlNode 主路径）：USS 选择器 / token 注册 / typography emission 全部一致。
        /// </remarks>
        /// <param name="ir">IR v2 模型。</param>
        /// <returns>(uxml 全文, uss 全文, tokens.uss 全文)。三路径产物均非 null。</returns>
        internal static (string Uxml, string Uss, string TokensUss) BuildPreviewStrings(
            HmiLayoutIr ir, string imagesAbsDirForPngExistsTest = null)
        {
            if (ir == null) throw new ArgumentNullException(nameof(ir));
            if (ir.Tree == null || ir.Source == null || ir.Frame == null)
                throw new ArgumentException("IR 不完整（Source/Frame/Tree 三者缺失）", nameof(ir));

            // 默认走"PNG 永远不存在"分支：让 image fallback / IMAGE fills 都走占位（不依赖文件系统）
            // T-105-06 续 4 链路 3：测试可以传 imagesAbsDirForPngExistsTest 实际目录，让 ImagePngExists 正向命中。
            _currentLayoutImagesAbsDir = imagesAbsDirForPngExistsTest;

            // Sprint 5 demo polish：BuildPreviewStrings 故意不 Annotate
            // 反射桥接会把测试 fixture 的 VECTOR/INSTANCE/IMAGE-fill 节点翻成 Raster
            // USS class hmi-vector-* / hmi-instance-* → hmi-raster-* · 5 红回归
            // 生产路径 Build() 仍 Annotate 保留 demo Task 4 行为；预览路径只验证 emit 主干

            string rootSafe = ir.Tree.SafeName;
            var tokenRegistry = new Dictionary<string, string>(StringComparer.Ordinal);
            var newTokens = new List<string>();

            var uxmlSb = new StringBuilder(8192);
            var ussSb = new StringBuilder(8192);

            uxmlSb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
            uxmlSb.Append("<ui:UXML xmlns:ui=\"UnityEngine.UIElements\" xmlns:uie=\"UnityEditor.UIElements\">\n");
            uxmlSb.Append("    <Style src=\"project://database/").Append(GlobalTokensUssPath).Append("\" />\n");
            uxmlSb.Append("    <Style src=\"./").Append(rootSafe).Append(".uss\" />\n");

            ussSb.Append("/* Generated by UxmlLayoutBuilder · PADR-014 · ").Append(ir.Source.FileName).Append(" · ").Append(rootSafe).Append(" */\n");
            ussSb.Append("/* DO NOT EDIT BY HAND — re-import from Figma to regenerate */\n\n");

            EmitUxmlNode(uxmlSb, ussSb, ir.Tree, parentRect: null, depth: 1, isRoot: true,
                tokenRegistry: tokenRegistry, newTokens: newTokens, imagesDirRel: "images");

            uxmlSb.Append("</ui:UXML>\n");

            // tokens.uss（仅本次注册的）
            string tokensUss;
            if (newTokens.Count > 0)
            {
                var sb = new StringBuilder(2048);
                sb.Append("/* Generated by UxmlLayoutBuilder · PADR-010 token registry */\n");
                sb.Append("/* Auto-registered colors. DO NOT EDIT BY HAND — use Figma Variables to override. */\n\n");
                sb.Append(":root {\n");
                var ordered = new List<KeyValuePair<string, string>>(tokenRegistry);
                ordered.Sort((a, b) => string.CompareOrdinal(a.Value, b.Value));
                foreach (var kv in ordered)
                {
                    string hexUpper = kv.Key;
                    if (hexUpper.Length != 8) continue;
                    int r = int.Parse(hexUpper.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    int g = int.Parse(hexUpper.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    int b = int.Parse(hexUpper.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    int a = int.Parse(hexUpper.Substring(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    float alphaF = a / 255f;
                    sb.Append("    --").Append(kv.Value).Append(": rgba(")
                        .Append(r).Append(", ").Append(g).Append(", ").Append(b).Append(", ")
                        .Append(alphaF.ToString("0.###", CultureInfo.InvariantCulture)).Append(");\n");
                }
                sb.Append("}\n");
                tokensUss = sb.ToString();
            }
            else
            {
                tokensUss = string.Empty;
            }

            return (uxmlSb.ToString(), ussSb.ToString(), tokensUss);
        }

        // ════════════════════════════════════════════════════════════
        // Internal: UXML / USS emission
        // ════════════════════════════════════════════════════════════

        private static void EmitUxmlNode(
            StringBuilder uxml, StringBuilder uss, IrNode node, IrRect parentRect, int depth, bool isRoot,
            Dictionary<string, string> tokenRegistry, List<string> newTokens, string imagesDirRel)
        {
            // ─── Sprint 5 demo Task 4：NodeRenderMode 分支（消费 Task 2 字段） ───
            // 分支策略（Sprint 5 demo · spec §NodeRenderMode）：
            //   • Ignore   → 节点完全跳过（连 USS 都不发）
            //   • Raster   → 输出单个 ui:Image element + 整块 PNG，不递归子节点
            //   • Native / Svg / Component → 走现有逻辑（Svg / Component demo 暂占位，与 Native 同走）
            // 根节点强制 Native（无论 classifier 标了什么）— 避免整个 layout 被一张 PNG 替代，
            // demo 视觉验证仍依赖 layout 结构。
            if (!isRoot)
            {
                if (node.NodeRenderMode == NodeRenderMode.Ignore)
                {
                    return;
                }
                if (node.NodeRenderMode == NodeRenderMode.Raster)
                {
                    EmitRasterImage(uxml, uss, node, parentRect, depth, imagesDirRel);
                    return;
                }
                // Svg / Component / Native → 落到现有 emit 主路径（不动）
            }

            string ussClass = "hmi-" + ToKebab(node.Type) + "-" + ToKebab(node.SafeName);

            // ─── UXML element start ───
            AppendIndent(uxml, depth);
            string elementTag = (node.Type == "TEXT") ? "ui:Label" : "ui:VisualElement";

            uxml.Append("<").Append(elementTag);
            uxml.Append(" name=\"").Append(EscapeXmlAttr(node.SafeName)).Append('"');
            uxml.Append(" class=\"").Append(ussClass).Append('"');

            if (node.Type == "TEXT" && node.Typography != null)
            {
                uxml.Append(" text=\"").Append(EscapeXmlAttr(node.Typography.Characters ?? string.Empty)).Append('"');
            }

            bool hasChildren = node.Children != null && node.Children.Length > 0;
            if (!hasChildren)
            {
                uxml.Append(" />\n");
            }
            else
            {
                uxml.Append(">\n");
                // Sprint 5 demo polish §5D · cull off-screen 子节点 + 按 x 排序（父无 auto-layout 时）
                // 对标 Unity AI Assistant FigmaToUIUtils.cs:278-313（IsFullyOutsideParent + SortChildrenByPosition）
                var orderedChildren = CullAndSortChildren(node, node.Children);
                foreach (var c in orderedChildren)
                {
                    EmitUxmlNode(uxml, uss, c, parentRect: node.Rect, depth + 1, isRoot: false,
                        tokenRegistry, newTokens, imagesDirRel);
                }
                AppendIndent(uxml, depth);
                uxml.Append("</").Append(elementTag).Append(">\n");
            }

            // ─── USS rule ───
            uss.Append('.').Append(ussClass).Append(" {\n");

            // 位置 / 尺寸
            // T-105-06 续 4 链路 2：IR 里 rect 是 root 相对，但 UI Toolkit `position: absolute`
            // 是相对最近 positioned 祖先（= 父节点，因为父也是 absolute）。
            // 所以子节点的 left/top 必须减去父的 root 相对坐标，得到父相对偏移；否则每深一层
            // 都会双偏移 → 所有深处节点飘到画布右下角外。
            if (isRoot)
            {
                // 根节点不强制 absolute，仅写宽高（让 Builder UI 居左上展示完整）
                uss.Append("    width: ").Append(node.Rect.W).Append("px;\n");
                uss.Append("    height: ").Append(node.Rect.H).Append("px;\n");
            }
            else
            {
                int parentX = parentRect?.X ?? 0;
                int parentY = parentRect?.Y ?? 0;
                int relLeft = node.Rect.X - parentX;
                int relTop = node.Rect.Y - parentY;
                uss.Append("    position: absolute;\n");
                uss.Append("    left: ").Append(relLeft).Append("px;\n");
                uss.Append("    top: ").Append(relTop).Append("px;\n");
                uss.Append("    width: ").Append(node.Rect.W).Append("px;\n");
                uss.Append("    height: ").Append(node.Rect.H).Append("px;\n");
            }

            // opacity
            if (node.Opacity < 0.999f)
            {
                uss.Append("    opacity: ").Append(FormatFloat(node.Opacity)).Append(";\n");
            }
            // visible：v1 用 SetActive(false) 等效；UI Toolkit 用 display: none
            if (!node.Visible)
            {
                uss.Append("    display: none;\n");
            }

            // ─── 节点类型相关样式 ───
            switch (node.Type)
            {
                case "ELLIPSE":
                    // spec §4.2：ELLIPSE = VisualElement + border-radius 50%（width/height 已上文写）
                    uss.Append("    /* ELLIPSE node (spec §4.2) */\n");
                    uss.Append("    border-radius: 50%;\n");
                    break;
                case "TEXT":
                    EmitTypographyUss(uss, node.Typography, tokenRegistry, newTokens);
                    break;
                case "LINE":
                    // 1px / strokeWeight 容器；styling 在 fills 上做
                    break;
            }

            // ─── style.fills ───
            if (node.Style != null && node.Style.Fills != null && node.Style.Fills.Length > 0)
            {
                EmitFillsUss(uss, node, tokenRegistry, newTokens, imagesDirRel);
            }

            // ─── style.strokes ───
            if (node.Style != null && node.Style.Strokes != null && node.Style.Strokes.Length > 0)
            {
                EmitStrokesUss(uss, node, tokenRegistry, newTokens);
            }

            // ─── cornerRadius ───
            EmitCornerRadiusUss(uss, node);

            // ─── effects (DROP_SHADOW / INNER_SHADOW / LAYER_BLUR) ─── T-105-06 续 5 · P4 ─
            // M0 实施范围（spec §5.4）：
            //   • TEXT 节点 DROP_SHADOW → text-shadow（UI Toolkit 支持）
            //   • 非 TEXT 节点 DROP_SHADOW → emit 注释（UI Toolkit 没有 box-shadow，做不到，显式说明）
            //   • LAYER_BLUR / BACKGROUND_BLUR → emit 注释（同 UI Toolkit 不支持）
            if (node.Style != null && node.Style.Effects != null && node.Style.Effects.Length > 0)
            {
                EmitEffectsUss(uss, node);
            }

            // ─── image (fallback / VECTOR / BOOLEAN_OPERATION / 图标 INSTANCE / 等) ───
            // T-105-06 续 5 · P2：放开 type 限制（writer 端已收紧 emitImage 条件）。
            // 任何 node.Image != null 的节点都尝试渲染 background-image —— writer 是单一权威。
            // 这样让 INSTANCE / COMPONENT / leaf-FRAME 形态的 dock 图标也能显示。
            //
            // PNG 可能未下载（pull pipeline 未拉深节点 PNG 时），
            // builder 端做"PNG 是否实际存在"判定 → 不存在则降级为占位边框，
            // 让老板在 UI Builder 中至少看到节点位置而非空白。
            if (!string.IsNullOrEmpty(node.Image))
            {
                // 只有 fills 无 SOLID/GRADIENT 时才走 image fallback（避免双重渲染）
                bool fillsHasNonImage = node.Style != null && node.Style.Fills != null
                    && Array.Exists(node.Style.Fills, f => f.Type != "IMAGE");
                if (!fillsHasNonImage)
                {
                    // PNG 文件存在性：images/ 子目录下查找（CopyImagesIntoLayout 已运行）
                    bool pngExists = ImagePngExists(imagesDirRel, node.Image);
                    // T-105-06 续 6：诊断埋点 — builder image 分支决策
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[VectorPNG] builder node type={0} name=\"{1}\" Image={2} → pngExists={3} → emit {4}",
                        node.Type, node.SafeName, node.Image, pngExists,
                        pngExists ? "background-image url(...)" : "占位灰色 + 1px 边框"));
                    if (pngExists)
                    {
                        // 简化：image 路径使用相对引用（USS 支持 url(...)）
                        uss.Append("    background-image: url(\"./").Append(imagesDirRel).Append('/').Append(node.Image).Append("\");\n");
                        uss.Append("    -unity-background-scale-mode: scale-to-fit;\n");
                    }
                    else
                    {
                        // PNG 缺失：占位 — 透明背景 + 虚线 1px 灰色边框 + 注释指明缺图原因
                        uss.Append("    /* image PNG missing: ").Append(node.Image)
                           .Append(" — pull pipeline 未拉到该节点（spec §3.6 VECTOR/fallback PNG 拉取待补完）*/\n");
                        // 用 token 表中的占位灰色（避免每次注册新 token 污染表；用 inline rgba）
                        uss.Append("    background-color: rgba(220, 220, 220, 0.3);\n");
                        uss.Append("    border-width: 1px;\n");
                        uss.Append("    border-color: rgba(150, 150, 150, 0.6);\n");
                    }
                }
                else
                {
                    // T-105-06 续 6：诊断埋点 — Image 字段在但被 fills 排他
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[VectorPNG] builder node type={0} name=\"{1}\" Image={2} → SKIP（fills 含非 IMAGE 类型 SOLID/GRADIENT，避免双重渲染）",
                        node.Type, node.SafeName, node.Image));
                }
            }

            uss.Append("}\n\n");
        }

        // ════════════════════════════════════════════════════════════
        // Sprint 5 demo Task 4 · Raster 分支 + NodeRenderMode 反射标注
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// Raster 节点 → 单个 <c>&lt;ui:Image&gt;</c> element + 整块 PNG 引用。不递归子节点（boundary 截止）。
        /// </summary>
        /// <remarks>
        /// 落盘前提：node.Image 应为 safeName.png（writer 端 emitImage 路径产物 / Task 2 行为）。
        /// node.Image 为空 → 输出占位 USS（透明灰底 + 1px 虚线边框）+ Debug.LogWarning 提示缺图，
        /// 让老板在 UI Builder 中至少看到节点位置。
        /// </remarks>
        private static void EmitRasterImage(
            StringBuilder uxml, StringBuilder uss, IrNode node, IrRect parentRect, int depth, string imagesDirRel)
        {
            string ussClass = "hmi-raster-" + ToKebab(node.SafeName);

            // ─── UXML element（self-closing，不含 children） ───
            AppendIndent(uxml, depth);
            uxml.Append("<ui:Image");
            uxml.Append(" name=\"").Append(EscapeXmlAttr(node.SafeName)).Append('"');
            uxml.Append(" class=\"").Append(ussClass).Append('"');
            uxml.Append(" picking-mode=\"Ignore\"");
            uxml.Append(" />\n");

            // ─── USS rule ───
            uss.Append('.').Append(ussClass).Append(" {\n");

            // 位置 / 尺寸（与 EmitUxmlNode 主路径一致：父相对 absolute）
            int parentX = parentRect?.X ?? 0;
            int parentY = parentRect?.Y ?? 0;
            int relLeft = node.Rect.X - parentX;
            int relTop = node.Rect.Y - parentY;
            uss.Append("    /* NodeRenderMode.Raster (Sprint 5 demo Task 4) — 单 PNG, 不递归子节点 */\n");
            uss.Append("    position: absolute;\n");
            uss.Append("    left: ").Append(relLeft).Append("px;\n");
            uss.Append("    top: ").Append(relTop).Append("px;\n");
            uss.Append("    width: ").Append(node.Rect.W).Append("px;\n");
            uss.Append("    height: ").Append(node.Rect.H).Append("px;\n");

            if (node.Opacity < 0.999f)
            {
                uss.Append("    opacity: ").Append(FormatFloat(node.Opacity)).Append(";\n");
            }
            if (!node.Visible)
            {
                uss.Append("    display: none;\n");
            }

            // background-image：与现有 EmitFillsUss / EmitUxmlNode image 分支同款 url("./{imagesDirRel}/{file}")
            if (!string.IsNullOrEmpty(node.Image))
            {
                bool pngExists = ImagePngExists(imagesDirRel, node.Image);
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[VectorPNG] builder raster node name=\"{0}\" Image={1} → pngExists={2} → emit {3}",
                    node.SafeName, node.Image, pngExists,
                    pngExists ? "background-image url(...)" : "占位灰色 + 1px 边框"));
                if (pngExists)
                {
                    uss.Append("    background-image: url(\"./").Append(imagesDirRel).Append('/').Append(node.Image).Append("\");\n");
                    uss.Append("    -unity-background-scale-mode: scale-to-fit;\n");
                }
                else
                {
                    uss.Append("    /* image PNG missing: ").Append(node.Image).Append(" */\n");
                    uss.Append("    background-color: rgba(220, 220, 220, 0.3);\n");
                    uss.Append("    border-width: 1px;\n");
                    uss.Append("    border-color: rgba(150, 150, 150, 0.6);\n");
                }
            }
            else
            {
                Debug.LogWarning(string.Format(CultureInfo.InvariantCulture,
                    "[VectorPNG] builder raster node name=\"{0}\" Image=null → 占位（writer 端未 emit PNG · Task 2 / Task 3 拉取链路缺）",
                    node.SafeName));
                uss.Append("    /* NodeRenderMode.Raster 但 node.Image 为空 — writer 未 emit PNG */\n");
                uss.Append("    background-color: rgba(220, 220, 220, 0.3);\n");
                uss.Append("    border-width: 1px;\n");
                uss.Append("    border-color: rgba(150, 150, 150, 0.6);\n");
            }

            uss.Append("}\n\n");
        }

        /// <summary>
        /// 反射桥接 <c>HmiStudio.Ui.Services.AssetNodeClassifier.Classify(IrNode)</c>，递归标 IR 树的 NodeRenderMode。
        /// </summary>
        /// <remarks>
        /// asmdef 单向依赖：<c>HmiStudio.FigmaBridge</c> 无法直引 <c>HmiStudio.Ui.Services</c>（环依赖）。
        /// demo 模式接受反射开销（O(N) · ~50 节点 / Pad demo · 几十 ms 量级）。
        /// classifier 程序集未加载 / 类型缺失 / Invoke 异常 → 静默放弃（Native 默认值兜底，回退现有行为）。
        /// </remarks>
        private static void AnnotateRenderModesRecursive(IrNode root)
        {
            if (root == null) return;

            // 解析 classifier 类型（Sprint 5 demo Task 1 落地 · namespace 已确认 HmiStudio.Ui.Services）
            // 注意：HmiStudio.Ui asmdef 名 = 程序集名 = "HmiStudio.Ui"
            Type classifierType = Type.GetType("HmiStudio.Ui.Services.AssetNodeClassifier, HmiStudio.Ui");
            if (classifierType == null)
            {
                // demo fallback：classifier 不可用 → 全 Native 走现有 emit 路径
                Debug.LogWarning("[Sprint5/Task4] AssetNodeClassifier 程序集未加载，跳过 NodeRenderMode 标注（全部走 Native）");
                return;
            }

            // 选 IrNode overload —— Classify(IrNode) 返回 HmiStudio.Ui.Services.RenderMode（独立 enum 副本）
            MethodInfo classifyMethod = classifierType.GetMethod(
                "Classify", BindingFlags.Public | BindingFlags.Static, null,
                new Type[] { typeof(IrNode) }, null);
            if (classifyMethod == null)
            {
                Debug.LogWarning("[Sprint5/Task4] AssetNodeClassifier.Classify(IrNode) overload 未找到，跳过 NodeRenderMode 标注");
                return;
            }

            AnnotateOne(root, classifyMethod);
        }

        private static void AnnotateOne(IrNode node, MethodInfo classifyMethod)
        {
            if (node == null) return;
            try
            {
                object result = classifyMethod.Invoke(null, new object[] { node });
                // Ui.Services.RenderMode 与 FigmaBridge.NodeRenderMode 同名同序 5 项（HmiLayoutIr.cs xml-doc 确认）。
                // 跨 asmdef enum 类型不互转 → 走 Convert.ToInt32 桥接（boxed enum 实现 IConvertible，安全）。
                int wireValue = Convert.ToInt32(result, CultureInfo.InvariantCulture);
                if (wireValue >= 0 && wireValue <= 4)
                {
                    node.NodeRenderMode = (NodeRenderMode)wireValue;
                }
            }
            catch (Exception ex)
            {
                // demo 模式：单节点失败不应整树坍塌，记一条 warning 后用默认 Native 兜底
                Debug.LogWarning(string.Format(CultureInfo.InvariantCulture,
                    "[Sprint5/Task4] Classify reflect invoke failed on node \"{0}\" ({1}) — 兜底 Native；ex: {2}",
                    node.SafeName, node.Type, ex.GetType().Name));
            }

            if (node.Children != null)
            {
                foreach (var c in node.Children)
                    AnnotateOne(c, classifyMethod);
            }
        }

        /// <summary>
        /// 对标 Unity AI Assistant FigmaToUIUtils.cs:278-313（Sprint 5 demo polish §5D）。
        /// cull off-screen 子节点 + 按 x 排序（父无 auto-layout 时）。
        /// </summary>
        /// <remarks>
        /// 防止 Figma 设计师故意放 viewport 外的 layer 让 layout 错乱（图层组织 / 备用 mock）。
        /// 防止 Figma children 文件序 ≠ 视觉序让 emit 顺序错乱（设计师拖图层时改顺序但视觉位置是 absolute）。
        /// 仅用于主 UXML emit 路径（EmitUxmlNode 内）；Annotate / CollectImageNeeds / CopyImagesRecursive 等
        /// 后台遍历保持原全量遍历（不能漏 image / 不能漏 classify）。
        /// </remarks>
        private static List<IrNode> CullAndSortChildren(IrNode parent, IrNode[] children)
        {
            if (children == null || children.Length == 0) return new List<IrNode>();

            var list = new List<IrNode>(children.Length);
            foreach (var c in children)
            {
                if (c == null) continue;
                if (IsFullyOutsideParent(parent, c)) continue; // cull
                list.Add(c);
            }

            // sort by x 当父无 auto-layout（IrLayout.Mode 为 null / "" / "NONE" 即视为无 auto-layout）
            string mode = parent != null && parent.Layout != null ? parent.Layout.Mode : null;
            bool hasAutoLayout = !string.IsNullOrEmpty(mode) &&
                                 !string.Equals(mode, "NONE", StringComparison.OrdinalIgnoreCase);
            if (!hasAutoLayout)
            {
                list.Sort((a, b) =>
                {
                    int ax = a != null && a.Rect != null ? a.Rect.X : 0;
                    int bx = b != null && b.Rect != null ? b.Rect.X : 0;
                    return ax.CompareTo(bx);
                });
            }

            return list;
        }

        /// <summary>
        /// 子节点 bbox 是否完全在父 bbox 之外（任一边轴完全错开即 true）。
        /// 对标 Unity AI Assistant FigmaToUIUtils.cs:294-313 IsFullyOutsideParent。
        /// </summary>
        private static bool IsFullyOutsideParent(IrNode parent, IrNode child)
        {
            if (parent == null || child == null) return false;
            var p = parent.Rect;
            var c = child.Rect;
            if (p == null || c == null) return false;
            return c.X >= p.X + p.W
                || c.X + c.W <= p.X
                || c.Y >= p.Y + p.H
                || c.Y + c.H <= p.Y;
        }

        /// <summary>
        /// 判断节点 image PNG 是否在 layout images/ 子目录下实际存在。
        /// </summary>
        /// <remarks>
        /// 注意：此方法在 EmitUxmlNode 阶段调用（CopyImagesIntoLayout 已执行完毕），
        /// 因此走 File.Exists 直查 layout dir / images / fileName 即可。
        /// 当前签名走 imagesDirRel = "images" 相对路径 + AssetDatabase 已知 layoutDir 上下文，
        /// 但本静态方法不持有 layoutDir 引用 → 改走"在当前 working dir 下尝试 AssetPathToAbs"。
        /// 这与 Build() 中 outputRootDir + rootSafe 拼接保持一致。
        /// </remarks>
        private static bool ImagePngExists(string imagesDirRel, string fileName)
        {
            if (string.IsNullOrEmpty(_currentLayoutImagesAbsDir) || string.IsNullOrEmpty(fileName)) return false;
            string abs = Path.Combine(_currentLayoutImagesAbsDir, fileName).Replace('\\', '/');
            return File.Exists(abs);
        }

        /// <summary>当前 Build() 调用上下文中 images/ 子目录的系统绝对路径。EmitUxmlNode 用其判 PNG 存在性。</summary>
        [System.ThreadStatic] private static string _currentLayoutImagesAbsDir;

        /// <summary>计算节点所在 layout 目录（仅用于 background-image 路径解析的占位；当前实现走 ./images/ 相对）。</summary>
        private static string GetLayoutDirOf(IrNode node, string imagesDirRel) => imagesDirRel;

        private static void EmitFillsUss(
            StringBuilder uss, IrNode node,
            Dictionary<string, string> tokenRegistry, List<string> newTokens, string imagesDirRel)
        {
            // 多 fills 启发式（spec §5.2 多 fills 叠加处理）：
            //   - 全 SOLID 多层 → 取最上层（last）+ Warning（已在 writer 阶段记录）
            //   - 含 IMAGE → IMAGE 映射 background-image，独立 SOLID 映射 background-color
            var fills = node.Style.Fills;
            IrPaint imageFill = null;
            IrPaint solidOrGradientFill = null;
            for (int i = 0; i < fills.Length; i++)
            {
                var p = fills[i];
                if (p.Type == "IMAGE") imageFill = p;
                else solidOrGradientFill = p; // 取最后一个非 IMAGE 作为顶层
            }

            if (solidOrGradientFill != null)
            {
                if (solidOrGradientFill.Type == "SOLID")
                {
                    if (node.Type == "TEXT")
                    {
                        // T-105-06 续 3 · reviewer 关注点 #1：TEXT 颜色还原 PADR-010 token-first。
                        // 之前续 2 因"var(--token) 解析失败 + paint.opacity=0 双叠加 → 全灰"先切回字面量；
                        // 现在 paint.opacity 兜底 + HexToRgbCss alpha=0→255 双保险已就位 + tokens.uss
                        // <Style src=...> 在 .uxml 头部正确加载（@115 行），var(--color-...) 链路稳定。
                        // 切回 token 路径 → 与 background-color 一致；同色去重让 hmi-tokens.uss 单一权威。
                        string tokenName = ResolveColorToken(solidOrGradientFill, tokenRegistry, newTokens);
                        uss.Append("    color: var(--").Append(tokenName).Append(");\n");
                    }
                    else
                    {
                        // 非 TEXT 节点：保持 token 走 background-color（PADR-010 token 化收益）
                        string tokenName = ResolveColorToken(solidOrGradientFill, tokenRegistry, newTokens);
                        uss.Append("    background-color: var(--").Append(tokenName).Append(");\n");
                    }
                }
                else if (solidOrGradientFill.Type == "GRADIENT_LINEAR" || solidOrGradientFill.Type == "GRADIENT_RADIAL")
                {
                    // UI Toolkit 对 linear-gradient / radial-gradient 支持有限
                    // M0 PoC：仅写 fallback 注释 + 取首个 stop 作为 background-color
                    uss.Append("    /* GRADIENT (").Append(solidOrGradientFill.Type).Append(") fallback to first stop color */\n");
                    if (solidOrGradientFill.GradientStops != null && solidOrGradientFill.GradientStops.Length > 0)
                    {
                        var firstStop = solidOrGradientFill.GradientStops[0];
                        var fakePaint = new IrPaint { Type = "SOLID", Color = firstStop.Color };
                        string tokenName = ResolveColorToken(fakePaint, tokenRegistry, newTokens);
                        uss.Append("    background-color: var(--").Append(tokenName).Append(");\n");
                    }
                }
            }

            if (imageFill != null && !string.IsNullOrEmpty(imageFill.ImageFile))
            {
                // T-105-06 续：IMAGE fills 走 imageRef → S3 URL 端点尚未实现，
                // 当前 PNG 大概率不存在 → builder 端做存在性判定并降级为占位
                bool imgFileExists = ImagePngExists(imagesDirRel, imageFill.ImageFile);
                if (imgFileExists)
                {
                    uss.Append("    background-image: url(\"./").Append(imagesDirRel).Append('/').Append(imageFill.ImageFile).Append("\");\n");
                    if (!string.IsNullOrEmpty(imageFill.ScaleMode))
                    {
                        string scale = imageFill.ScaleMode switch
                        {
                            "FILL" => "scale-and-crop",
                            "FIT" => "scale-to-fit",
                            "STRETCH" => "stretch-to-fill",
                            "CROP" => "scale-and-crop",
                            _ => null,
                        };
                        if (scale != null)
                            uss.Append("    -unity-background-scale-mode: ").Append(scale).Append(";\n");
                    }
                }
                else
                {
                    // IMAGE fill PNG 缺失：占位灰色（不覆盖已 emit 的 SOLID background-color；若已有 SOLID 则保留）
                    uss.Append("    /* IMAGE fill missing: imageRef=").Append(imageFill.ImageRef ?? "?")
                       .Append(" file=").Append(imageFill.ImageFile)
                       .Append(" — Figma /v1/files/{key}/images 端点待实现 */\n");
                    // 不再 emit background-color（如果已有 SOLID fill 上一段会写）
                }
            }
        }

        private static void EmitStrokesUss(
            StringBuilder uss, IrNode node,
            Dictionary<string, string> tokenRegistry, List<string> newTokens)
        {
            if (node.Style.Strokes.Length == 0) return;
            var firstStroke = node.Style.Strokes[0]; // 多 strokes 取首个（spec §5.3）
            if (firstStroke.Type == "SOLID")
            {
                string tokenName = ResolveColorToken(firstStroke, tokenRegistry, newTokens);
                uss.Append("    border-color: var(--").Append(tokenName).Append(");\n");
            }
            // T-105-06 续 5 · P3：strokes 非空但 strokeWeight 缺失 / 0 时默认 1px。
            //   UI Toolkit `border-color` 单独设定不会渲染描边（border-width 默认 0）。
            //   原 builder：`if (StrokeWeight.HasValue && > 0)` 才发 border-width
            //     → "60" 限速红圆环就是 ELLIPSE + strokes(SOLID red) 但 Figma 在 strokeWeight==1 时
            //       常省略字段 / JsonUtility 默认 float=0 → builder 不发 border-width → 边框 0px → 红环消失。
            //   修法：strokes 非空时强制 emit border-width（值 = StrokeWeight 或 默认 1px）。
            float bw = (node.Style.StrokeWeight.HasValue && node.Style.StrokeWeight.Value > 0)
                ? node.Style.StrokeWeight.Value
                : 1f;
            uss.Append("    border-width: ").Append(FormatFloat(bw)).Append("px;\n");
        }

        /// <summary>
        /// T-105-06 续 5 · P4：emit effects（DROP_SHADOW / INNER_SHADOW / LAYER_BLUR / BACKGROUND_BLUR）。
        /// </summary>
        /// <remarks>
        /// UI Toolkit 现状：
        /// <list type="bullet">
        /// <item><c>text-shadow</c>（TEXT 节点用）— 标准 USS 属性，跨版本支持</item>
        /// <item><c>box-shadow</c> / <c>filter: blur</c> — UI Toolkit **不支持**（spec §5.4 显式声明）</item>
        /// </list>
        /// 因此 M0 仅渲染 TEXT 节点的 DROP_SHADOW；其他全部 emit 注释让老板看到"为什么没出"。
        /// </remarks>
        private static void EmitEffectsUss(StringBuilder uss, IrNode node)
        {
            foreach (var effect in node.Style.Effects)
            {
                if (effect == null) continue;
                if (effect.Visible == false) continue;

                if (effect.Type == "DROP_SHADOW" && node.Type == "TEXT")
                {
                    // text-shadow: <offsetX>px <offsetY>px <blur>px <color>
                    // UI Toolkit 在 Tuanjie 中的 text-shadow 支持：单层 / 多层逗号分隔
                    float offX = effect.Offset?.X ?? 0f;
                    float offY = effect.Offset?.Y ?? 0f;
                    float blur = effect.Radius ?? 0f;
                    string colorCss = HexToRgbCss(effect.Color);
                    uss.Append("    text-shadow: ")
                       .Append(FormatFloat(offX)).Append("px ")
                       .Append(FormatFloat(offY)).Append("px ")
                       .Append(FormatFloat(blur)).Append("px ")
                       .Append(colorCss).Append(";\n");
                }
                else if (effect.Type == "DROP_SHADOW" || effect.Type == "INNER_SHADOW")
                {
                    // 非 TEXT 节点的阴影 — UI Toolkit 没 box-shadow / inset-shadow，明确告知做不到
                    uss.Append("    /* effect ").Append(effect.Type)
                       .Append(" on non-TEXT node: UI Toolkit lacks box-shadow / inset-shadow (spec §5.4) — not rendered in M0 */\n");
                }
                else if (effect.Type == "LAYER_BLUR" || effect.Type == "BACKGROUND_BLUR")
                {
                    uss.Append("    /* effect ").Append(effect.Type)
                       .Append(": UI Toolkit lacks filter: blur — not rendered in M0 */\n");
                }
            }
        }

        private static void EmitCornerRadiusUss(StringBuilder uss, IrNode node)
        {
            if (node.Type == "ELLIPSE") return; // 已 emit 50%
            if (node.CornerRadiusUniform.HasValue)
            {
                if (node.CornerRadiusUniform.Value > 0)
                    uss.Append("    border-radius: ").Append(node.CornerRadiusUniform.Value).Append("px;\n");
            }
            else if (node.CornerRadiusPerCorner != null && node.CornerRadiusPerCorner.Length == 4)
            {
                int tl = node.CornerRadiusPerCorner[0];
                int tr = node.CornerRadiusPerCorner[1];
                int br = node.CornerRadiusPerCorner[2];
                int bl = node.CornerRadiusPerCorner[3];
                if (tl > 0) uss.Append("    border-top-left-radius: ").Append(tl).Append("px;\n");
                if (tr > 0) uss.Append("    border-top-right-radius: ").Append(tr).Append("px;\n");
                if (br > 0) uss.Append("    border-bottom-right-radius: ").Append(br).Append("px;\n");
                if (bl > 0) uss.Append("    border-bottom-left-radius: ").Append(bl).Append("px;\n");
            }
        }

        private static void EmitTypographyUss(
            StringBuilder uss, IrTypography typo,
            Dictionary<string, string> tokenRegistry, List<string> newTokens)
        {
            if (typo == null) return;

            // ─── font-size ───
            uss.Append("    font-size: ").Append(FormatFloat(typo.FontSize)).Append("px;\n");

            // ─── font-family（spec §6.7 fallback chain） ───
            // T-105-06 续 4 链路 1：删除 `-unity-font-definition: initial;` reset，原方案这条会把
            // PanelSettings 默认字体清空 → 当 Tuanjie 项目没装 Roboto / Inter / Arial FontAsset 时
            // UI Toolkit 解析不到 font-family，glyph 渲染为空白方块（不像 Web 自动 fallback 系统字体）。
            // 现在改为：把 font-family 写成注释（保留 IR 信息供 M1 字体管线消费），不动
            // -unity-font-definition → PanelSettings 默认字体生效，文字至少能渲染出来。
            //
            // 当 Tuanjie 项目装了对应 FontAsset 时（M1 字体映射任务后），可重新启用 font-family。
            uss.Append("    /* font-family: ");
            bool firstFontPart = true;
            if (!string.IsNullOrEmpty(typo.FontPostScriptName))
            {
                uss.Append('"').Append(EscapeUssString(typo.FontPostScriptName)).Append('"');
                firstFontPart = false;
            }
            if (!string.IsNullOrEmpty(typo.FontFamily))
            {
                if (!firstFontPart) uss.Append(", ");
                uss.Append('"').Append(EscapeUssString(typo.FontFamily)).Append('"');
                firstFontPart = false;
            }
            if (firstFontPart) uss.Append("(unspecified)");
            uss.Append(" — disabled in M0; PanelSettings default font fallback (链路 1) */\n");

            // ─── font-weight（spec §6.2） ───
            // Figma 100-900 → USS 数字；Tuanjie UI Toolkit 支持 font-weight: <int>。
            if (typo.FontWeight.HasValue && typo.FontWeight.Value > 0)
            {
                int w = typo.FontWeight.Value;
                if (w < 100) w = 100;
                if (w > 900) w = 900;
                uss.Append("    font-weight: ").Append(w.ToString(CultureInfo.InvariantCulture)).Append(";\n");
                // -unity-font-style 兼容映射：>=700 → bold（与 italic 复合时下文会改为 bold-and-italic）
                if (w >= 700 && typo.Italic != true)
                    uss.Append("    -unity-font-style: bold;\n");
            }

            // ─── italic / bold-and-italic ───
            if (typo.Italic == true)
            {
                bool isBold = typo.FontWeight.HasValue && typo.FontWeight.Value >= 700;
                uss.Append("    -unity-font-style: ")
                   .Append(isBold ? "bold-and-italic" : "italic").Append(";\n");
            }

            // ─── -unity-text-align（spec §6.5） ───
            // T-105-06 续 2：之前要求 H 或 V 至少一个非空才发；现在改为始终发，缺省走 LEFT/TOP（Figma 默认）。
            // 避免老板看到的"对齐全错"——很多 TEXT 节点 Figma 没填 textAlign 字段。
            {
                string h = (typo.TextAlignHorizontal ?? "LEFT").ToUpperInvariant();
                string v = (typo.TextAlignVertical ?? "TOP").ToUpperInvariant();
                string hPart = h switch { "LEFT" => "left", "CENTER" => "center", "RIGHT" => "right", "JUSTIFIED" => "left", _ => "left" };
                string vPart = v switch { "TOP" => "upper", "CENTER" => "middle", "BOTTOM" => "lower", _ => "upper" };
                uss.Append("    -unity-text-align: ").Append(vPart).Append('-').Append(hPart).Append(";\n");
            }

            // ─── letter-spacing ───
            if (typo.LetterSpacing != null && Math.Abs(typo.LetterSpacing.Value) > 1e-6f
                && typo.LetterSpacing.Unit == "PIXELS")
            {
                uss.Append("    letter-spacing: ").Append(FormatFloat(typo.LetterSpacing.Value)).Append("px;\n");
            }
            // line-height（PIXELS 用 -unity-paragraph-spacing 或省略；UI Toolkit 跨版本不一致，保守注释）
            if (typo.LineHeight != null && typo.LineHeight.Unit == "PIXELS" && typo.LineHeight.Value > 0)
            {
                uss.Append("    /* line-height: ").Append(FormatFloat(typo.LineHeight.Value)).Append("px (UI Toolkit 支持度待 T-105-08 验证) */\n");
            }
            // textCase
            if (typo.TextCase == "UPPER")
                uss.Append("    /* textCase=UPPER (UI Toolkit text-transform 支持度待验证) */\n");

            // ─── white-space / overflow（T-105-06 续 5 · P1） ───
            // 老板验收 P1：原 `white-space: normal;` 让 Label 在 rect.W 不够时自动竖排
            //   "60" → "6\n0" / "520m" → "52\n0m" / "22:15" → "22:1\n5" / "23°" → "23\n°"
            // 因为 Figma 给的 rect 是元素自己的 bbox（Figma TEXT 节点没自动换行除非用户在 Figma 中
            // 显式开启 textAutoResize=HEIGHT），UI Toolkit 默认 normal wrap 在 width 紧贴时会拆分字符。
            //
            // 修法：始终 nowrap + overflow visible，让文字按真实宽度渲染（即使略超 rect.W 也优于错位）。
            //   • nowrap：禁止任何 wrap（spec §6.5 默认行为对齐 Figma）
            //   • overflow visible：宽度不够时溢出而非截断（设计师/老板能立刻看到尺寸不对）
            // 副作用：极个别 Figma 节点显式希望 wrap 时本规则会过激；待 M1 通过 typography.textAutoResize
            //   字段精确还原（spec §6 已捕获，writer/reader 当前不消费）。
            uss.Append("    white-space: nowrap;\n");
            uss.Append("    overflow: visible;\n");
        }

        /// <summary>USS 字符串转义（仅处理双引号 / 反斜杠；Tuanjie USS 解析器对 unicode 直接放行）。</summary>
        private static string EscapeUssString(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        // ════════════════════════════════════════════════════════════
        // Token registry (PADR-010 strategy B + C)
        // ════════════════════════════════════════════════════════════

        /// <summary>Color → token-name 映射。Key = "RRGGBBAA" 大写 hex（不含 #）。Value = USS token 名（不含 -- 前缀）。</summary>
        private static Dictionary<string, string> LoadOrInitTokenRegistry(string ussPath)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            string abs = AssetPathToAbs(ussPath);
            if (!File.Exists(abs)) return d;

            string text = File.ReadAllText(abs, Encoding.UTF8);
            // 仅识别简单形式：--color-auto-RRGGBBAA: rgba(R, G, B, A.A);
            // 提取 token 名 与对应 hex 复原
            string[] lines = text.Split('\n');
            foreach (var line in lines)
            {
                int idx = line.IndexOf("--color-auto-", StringComparison.Ordinal);
                if (idx < 0) continue;
                int colonIdx = line.IndexOf(':', idx);
                if (colonIdx < 0) continue;
                string nameWithDashes = line.Substring(idx, colonIdx - idx).Trim();
                if (nameWithDashes.StartsWith("--", StringComparison.Ordinal))
                    nameWithDashes = nameWithDashes.Substring(2);
                // 期望 --color-auto-{hex8} 形态
                if (!nameWithDashes.StartsWith("color-auto-", StringComparison.Ordinal)) continue;
                string hexLower = nameWithDashes.Substring("color-auto-".Length);
                if (hexLower.Length != 8) continue;
                string hexUpper = hexLower.ToUpperInvariant();
                d[hexUpper] = nameWithDashes;
            }
            return d;
        }

        /// <summary>解析 SOLID paint → 返回 USS token 名（不含 -- 前缀）。同时按需注册到 tokenRegistry / newTokens。</summary>
        private static string ResolveColorToken(IrPaint paint,
            Dictionary<string, string> tokenRegistry, List<string> newTokens)
        {
            // 已有 tokenRef → 直接走 spec §10.2 已绑定路径
            if (!string.IsNullOrEmpty(paint.TokenRef))
            {
                // tokenRef 形如 "color.text.primary" → 转为 USS 友好 "color-text-primary"
                return paint.TokenRef.Replace('.', '-');
            }

            string hex = paint.Color ?? "#00000000";
            if (hex.StartsWith("#")) hex = hex.Substring(1);
            string hexUpper = hex.ToUpperInvariant();

            if (tokenRegistry.TryGetValue(hexUpper, out string existing))
                return existing;

            string newToken = "color-auto-" + hexUpper.ToLowerInvariant();
            tokenRegistry[hexUpper] = newToken;
            newTokens.Add(newToken);
            return newToken;
        }

        private static void WriteTokenRegistry(string ussPath, Dictionary<string, string> registry)
        {
            var sb = new StringBuilder(4096);
            sb.Append("/* Generated by UxmlLayoutBuilder · PADR-010 token registry */\n");
            sb.Append("/* Auto-registered colors. DO NOT EDIT BY HAND — use Figma Variables to override. */\n\n");
            sb.Append(":root {\n");
            // 按 token 名排序（确定性 diff）
            var ordered = new List<KeyValuePair<string, string>>(registry);
            ordered.Sort((a, b) => string.CompareOrdinal(a.Value, b.Value));
            foreach (var kv in ordered)
            {
                string hexUpper = kv.Key;
                if (hexUpper.Length != 8) continue;
                int r = int.Parse(hexUpper.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                int g = int.Parse(hexUpper.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                int b = int.Parse(hexUpper.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                int a = int.Parse(hexUpper.Substring(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                float alphaF = a / 255f;
                sb.Append("    --").Append(kv.Value).Append(": rgba(")
                    .Append(r).Append(", ").Append(g).Append(", ").Append(b).Append(", ")
                    .Append(alphaF.ToString("0.###", CultureInfo.InvariantCulture)).Append(");\n");
            }
            sb.Append("}\n");
            File.WriteAllText(AssetPathToAbs(ussPath), sb.ToString(), new UTF8Encoding(false));
        }

        // ════════════════════════════════════════════════════════════
        // Image collection (fallback / VECTOR / IMAGE fills)
        // ════════════════════════════════════════════════════════════

        private static void CollectImageNeeds(IrNode node, ref bool needs)
        {
            if (!string.IsNullOrEmpty(node.Image)) needs = true;
            if (node.Style != null && node.Style.Fills != null)
            {
                foreach (var f in node.Style.Fills)
                {
                    if (f != null && f.Type == "IMAGE" && !string.IsNullOrEmpty(f.ImageFile))
                    {
                        needs = true;
                        break;
                    }
                }
            }
            if (node.Children != null)
            {
                foreach (var c in node.Children)
                    CollectImageNeeds(c, ref needs);
            }
        }

        /// <summary>把 Figma import 目录（imageBaseDir）中的 PNG 复制到本 layout 的 images/ 子目录。</summary>
        private static void CopyImagesIntoLayout(IrNode root, string imageBaseDirAssetRel, string imagesDirAssetRel)
        {
            if (string.IsNullOrEmpty(imageBaseDirAssetRel)) return;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            CopyImagesRecursive(root, imageBaseDirAssetRel, imagesDirAssetRel, seen);
        }

        private static void CopyImagesRecursive(IrNode node, string srcDir, string dstDir, HashSet<string> seen)
        {
            if (!string.IsNullOrEmpty(node.Image))
                CopyOneImage(node.Image, srcDir, dstDir, seen);
            if (node.Style != null && node.Style.Fills != null)
            {
                foreach (var f in node.Style.Fills)
                {
                    if (f != null && f.Type == "IMAGE" && !string.IsNullOrEmpty(f.ImageFile))
                        CopyOneImage(f.ImageFile, srcDir, dstDir, seen);
                }
            }
            if (node.Children != null)
            {
                foreach (var c in node.Children) CopyImagesRecursive(c, srcDir, dstDir, seen);
            }
        }

        private static void CopyOneImage(string fileName, string srcDir, string dstDir, HashSet<string> seen)
        {
            if (!seen.Add(fileName)) return;
            string srcAssetPath = AssetPathJoin(srcDir, fileName);
            string dstAssetPath = AssetPathJoin(dstDir, fileName);
            string srcAbs = AssetPathToAbs(srcAssetPath);
            string dstAbs = AssetPathToAbs(dstAssetPath);

            if (!File.Exists(srcAbs))
            {
                Debug.LogWarning($"[UxmlLayoutBuilder] image src 不存在：{srcAssetPath}（fallback 节点会缺图）");
                return;
            }
            try
            {
                string dstParentAbs = Path.GetDirectoryName(dstAbs);
                if (!string.IsNullOrEmpty(dstParentAbs) && !Directory.Exists(dstParentAbs))
                    Directory.CreateDirectory(dstParentAbs);
                File.Copy(srcAbs, dstAbs, overwrite: true);
                AssetDatabase.ImportAsset(dstAssetPath, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[UxmlLayoutBuilder] 复制 image 失败 {srcAssetPath} → {dstAssetPath}：{ex.Message}");
            }
        }

        // ════════════════════════════════════════════════════════════
        // Helpers
        // ════════════════════════════════════════════════════════════

        private static void AppendIndent(StringBuilder sb, int depth)
        {
            for (int i = 0; i < depth; i++) sb.Append("    ");
        }

        private static string EscapeXmlAttr(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '&': sb.Append("&amp;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\n': sb.Append("&#10;"); break;
                    case '\r': sb.Append("&#13;"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        /// <summary>"WeatherCard" → "weather-card"；"FRAME" → "frame"。</summary>
        internal static string ToKebab(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length + 4);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= 'A' && c <= 'Z')
                {
                    if (i > 0)
                    {
                        char prev = s[i - 1];
                        // 仅在 prev 是小写或数字时插入 dash（避免 "FRAME" → "f-r-a-m-e"）
                        if ((prev >= 'a' && prev <= 'z') || (prev >= '0' && prev <= '9'))
                            sb.Append('-');
                    }
                    sb.Append((char)(c - 'A' + 'a'));
                }
                else if (c == '_')
                {
                    sb.Append('-');
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// "#RRGGBBAA" → "rgb(R, G, B)" 或 "rgba(R, G, B, A.A)"。
        /// spec §5.2.1 / §6：USS 标准颜色字面量，UI Toolkit 完整支持。
        /// 输入为 null / 不合法时回退 "rgb(0, 0, 0)"（黑色，方便老板一眼发现 IR 色彩缺失）。
        /// </summary>
        internal static string HexToRgbCss(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return "rgb(0, 0, 0)";
            string h = hex.StartsWith("#") ? hex.Substring(1) : hex;
            if (h.Length != 8 && h.Length != 6) return "rgb(0, 0, 0)";
            int r, g, b, a = 255;
            try
            {
                r = int.Parse(h.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                g = int.Parse(h.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                b = int.Parse(h.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (h.Length == 8)
                    a = int.Parse(h.Substring(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }
            catch { return "rgb(0, 0, 0)"; }

            // T-105-06 续 2 防御：alpha=0 时（FigmaPaint.opacity 反序列化兜底失败 / writer 漏 clamp）
            // 强制改为 255 —— 让老板至少能看到颜色而不是"全透明 = 全灰"。
            // writer 端已加 clamp，这里是双保险。
            if (a == 0) a = 255;

            if (a >= 255)
                return $"rgb({r.ToString(CultureInfo.InvariantCulture)}, {g.ToString(CultureInfo.InvariantCulture)}, {b.ToString(CultureInfo.InvariantCulture)})";
            float af = a / 255f;
            return string.Format(CultureInfo.InvariantCulture, "rgba({0}, {1}, {2}, {3:0.###})", r, g, b, af);
        }

        private static string FormatFloat(float v)
        {
            if (Math.Abs(v - Math.Round(v)) < 1e-6f)
                return ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string AssetPathJoin(string a, string b)
        {
            return (a.TrimEnd('/') + "/" + b.TrimStart('/')).Replace('\\', '/');
        }

        private static string AssetPathToAbs(string assetPath)
        {
            // assetPath 形如 "Assets/HMI_Layouts/X/Y.uxml"
            return Path.GetFullPath(assetPath).Replace('\\', '/');
        }

        private static void EnsureAssetFolder(string assetPath)
        {
            if (AssetDatabase.IsValidFolder(assetPath)) return;
            string[] parts = assetPath.Replace('\\', '/').Split('/');
            if (parts.Length < 2 || parts[0] != "Assets")
                throw new ArgumentException($"必须是 Assets 相对路径：{assetPath}", nameof(assetPath));
            string current = "Assets";
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }
                current = next;
            }
        }
    }
}
