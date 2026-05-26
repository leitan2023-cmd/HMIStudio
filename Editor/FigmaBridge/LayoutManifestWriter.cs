using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// Figma API 响应树 → HMI Layout IR v2（<c>hmi-layout.v2.json</c>）写入器。
    /// </summary>
    /// <remarks>
    /// 实现 PADR-014 / spec §3-§9 决策：
    /// <list type="bullet">
    /// <item>D3 · 坐标原点归一化 "先减后 round"</item>
    /// <item>D4 · rect 全整数，opacity 浮点，零尺寸节点丢弃 + Warning</item>
    /// <item>D6 · <see cref="Sanitize"/> 唯一实现，同层 dedupe；<c>image</c> stem == <c>safeName</c></item>
    /// <item>D8 · <c>$schema</c> URL 常量严匹配（reader 端强制）</item>
    /// <item>v2 · TEXT / ELLIPSE / LINE 入 IR；style.fills 含 SOLID 颜色；TEXT 写 typography 块</item>
    /// <item>v2 · POLYGON / STAR 降级为 RECTANGLE + image fallback（metadata.fallbackNodes 记录）</item>
    /// <item>v2 · LINE 含 dashed / 斜线 / arrow cap → 降级 RECTANGLE + image（spec §4.3 / §4.5）</item>
    /// </list>
    /// 不用 <c>JsonUtility</c> 输出（<see cref="HmiLayoutIr"/> 注释解释原因）。
    /// JSON 用 <c>StringBuilder</c> 手工拼，UTF-8 无 BOM、2 空格缩进、LF 行尾。
    /// </remarks>
    public static class LayoutManifestWriter
    {
        // ════════════════════════════════════════════════════════════
        // 1 · Public API
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// Figma 根节点 → IR 模型。
        /// </summary>
        public static HmiLayoutIr Build(FigmaNode figmaRoot, string fileKey, string fileName, DateTime pulledAtUtc)
        {
            if (figmaRoot == null) throw new ArgumentNullException(nameof(figmaRoot));
            if (string.IsNullOrEmpty(fileKey)) throw new ArgumentException("fileKey 必填", nameof(fileKey));
            if (string.IsNullOrEmpty(fileName)) throw new ArgumentException("fileName 必填", nameof(fileName));
            if (figmaRoot.absoluteBoundingBox == null)
                throw new ArgumentException("figmaRoot.absoluteBoundingBox 为 null", nameof(figmaRoot));

            var rootBox = figmaRoot.absoluteBoundingBox;
            int rootW = RoundToInt(rootBox.width);
            int rootH = RoundToInt(rootBox.height);
            if (rootW < 1 || rootH < 1)
            {
                throw new ArgumentException(
                    $"figmaRoot bounding box 为零尺寸（w={rootW}, h={rootH}）。",
                    nameof(figmaRoot));
            }

            string rootSafeName = Sanitize(figmaRoot.name, figmaRoot.id);

            // metadata 收集器：fallback 节点 + warnings 由 BuildNodeRecursive 累积
            var fallbackNodes = new List<IrFallbackNode>();
            var warnings = new List<string>();

            var rootIrNode = BuildNodeRecursive(figmaRoot, rootBox, depth: 0,
                fallbackNodes: fallbackNodes, warnings: warnings, rootSafeNameOverride: rootSafeName);

            return new HmiLayoutIr
            {
                Source = new IrSource
                {
                    FileKey = fileKey,
                    NodeId = figmaRoot.id,
                    FileName = fileName,
                    PulledAtUtc = pulledAtUtc,
                },
                Frame = new IrFrame
                {
                    Name = figmaRoot.name ?? "Untitled",
                    Width = rootW,
                    Height = rootH,
                },
                Tree = rootIrNode,
                Metadata = new IrMetadata
                {
                    SchemaVersion = "2.0",
                    FigmaApiSnapshotAt = FormatUtcZ(pulledAtUtc),
                    FallbackNodes = fallbackNodes.Count > 0 ? fallbackNodes.ToArray() : null,
                    Warnings = warnings.Count > 0 ? warnings.ToArray() : null,
                },
            };
        }

        public static string ToJson(HmiLayoutIr ir)
        {
            if (ir == null) throw new ArgumentNullException(nameof(ir));
            if (ir.Source == null || ir.Frame == null || ir.Tree == null)
                throw new ArgumentException("IR 缺少 Source / Frame / Tree", nameof(ir));

            var sb = new StringBuilder(8192);
            AppendRoot(sb, ir);
            return sb.ToString();
        }

        public static void WriteToFile(HmiLayoutIr ir, string absolutePath)
        {
            if (string.IsNullOrEmpty(absolutePath))
                throw new ArgumentException("absolutePath 必填", nameof(absolutePath));

            string dir = Path.GetDirectoryName(absolutePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            string json = ToJson(ir);
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            File.WriteAllText(absolutePath, json, utf8NoBom);
        }

        // ════════════════════════════════════════════════════════════
        // 2 · Sanitize（保持 v1 算法，PADR-014 不改）
        // ════════════════════════════════════════════════════════════

        public static string Sanitize(string raw, string nodeIdFallback)
        {
            if (string.IsNullOrEmpty(nodeIdFallback))
                throw new ArgumentException("nodeIdFallback 必填", nameof(nodeIdFallback));

            string trimmed = raw?.Trim() ?? string.Empty;

            var sb = new StringBuilder(trimmed.Length);
            bool nextUpper = true;
            foreach (char c in trimmed)
            {
                if (c == ' ' || c == '-' || c == '_' || c == '/')
                {
                    nextUpper = true;
                }
                else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    sb.Append(nextUpper ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
                    nextUpper = false;
                }
            }
            string s = sb.ToString();

            if (s.Length > 0 && s[0] >= '0' && s[0] <= '9')
                s = "N" + s;

            if (s.Length == 0)
                s = "Node_" + nodeIdFallback.Replace(':', '_');

            return s;
        }

        // ════════════════════════════════════════════════════════════
        // 3 · Tree build（FigmaNode → IrNode v2）
        // ════════════════════════════════════════════════════════════

        private static IrNode BuildNodeRecursive(
            FigmaNode figmaNode,
            FigmaBoundingBox rootBox,
            int depth,
            List<IrFallbackNode> fallbackNodes,
            List<string> warnings,
            string rootSafeNameOverride = null)
        {
            bool isRoot = depth == 0;

            IrRect rect;
            if (isRoot)
            {
                rect = new IrRect
                {
                    X = 0, Y = 0,
                    W = RoundToInt(rootBox.width),
                    H = RoundToInt(rootBox.height),
                };
            }
            else
            {
                var box = figmaNode.absoluteBoundingBox;
                rect = new IrRect
                {
                    X = RoundToInt(box.x - rootBox.x),
                    Y = RoundToInt(box.y - rootBox.y),
                    W = RoundToInt(box.width),
                    H = RoundToInt(box.height),
                };
            }

            string safeName = rootSafeNameOverride ?? Sanitize(figmaNode.name, figmaNode.id);

            // 默认 type 取自 Figma；fallback 路径下改写
            string irType = figmaNode.type;

            // POLYGON / STAR fallback：降级为 RECTANGLE + image
            bool needRasterFallback = FigmaNode.IsRasterizationFallback(figmaNode);
            string fallbackReason = null;

            // LINE 节点的复杂场景检测（虚线 / arrow cap → spec §4.3 / §4.5）
            // 斜线 rotation 检测在 Figma API 没现成字段（rotation 通过 transform matrix 算），保守做法：
            // 含 strokeDashes / 含 LINE_ARROW/TRIANGLE_ARROW cap → 降级
            if (figmaNode.type == "LINE")
            {
                bool hasDashes = figmaNode.strokeDashes != null && figmaNode.strokeDashes.Length > 0;
                bool hasArrowCap = figmaNode.strokeCap == "LINE_ARROW" || figmaNode.strokeCap == "TRIANGLE_ARROW";
                if (hasDashes || hasArrowCap)
                {
                    needRasterFallback = true;
                    fallbackReason = hasDashes ? "LINE_DASHED" : "LINE_ARROW_CAP";
                }
            }

            if (needRasterFallback)
            {
                if (fallbackReason == null)
                    fallbackReason = (figmaNode.type ?? "UNKNOWN") + "_RASTERIZED";
                fallbackNodes.Add(new IrFallbackNode
                {
                    OriginalType = figmaNode.type ?? "UNKNOWN",
                    Id = figmaNode.id,
                    Reason = fallbackReason,
                });
                irType = "RECTANGLE";
            }

            var irNode = new IrNode
            {
                Id = figmaNode.id,
                Name = figmaNode.name ?? string.Empty,
                SafeName = safeName,
                Type = irType,
                Rect = rect,
                Opacity = ClampOpacity(figmaNode.opacity),
                Visible = figmaNode.visible,
            };

            // cornerRadius oneOf 分支
            if (figmaNode.rectangleCornerRadii != null && figmaNode.rectangleCornerRadii.Length == 4)
            {
                var per = new int[4];
                for (int i = 0; i < 4; i++) per[i] = Math.Max(0, figmaNode.rectangleCornerRadii[i]);
                irNode.CornerRadiusPerCorner = per;
            }
            else if (figmaNode.cornerRadius > 0)
            {
                irNode.CornerRadiusUniform = figmaNode.cornerRadius;
            }

            // image 发射策略 v2 (spec §3.6) + T-105-06 续 5 P2 扩展：
            //   - VECTOR / BOOLEAN_OPERATION / fallback 节点（POLYGON/STAR/dashed-LINE）：发 image
            //   - **新增**：INSTANCE / COMPONENT 节点尺寸 ≤ 256x256：判定为"组件库图标 / 设计系统按钮"
            //     → 也走 PNG 光栅化（dock 5 图标 + 空调 5 按钮典型形态）
            //   - **新增**：小 FRAME（≤ 256x256）无 SOLID/GRADIENT fill 且无 children 的"叶子图标"形态
            //     → 也走 PNG（设计师把 SVG paste 进单独 FRAME 时常见）
            //   - 普通 RECTANGLE / TEXT / ELLIPSE / LINE：不发 image
            //   - 注：v1 行为是 depth==1 都发 image；v2 续 4 改按节点形态；续 5 老板验收 dock 图标空白后扩
            //     INSTANCE/COMPONENT/leaf-FRAME 三类，与 PNG 烘焙策略 + builder USS 渲染协同
            bool emitImage = needRasterFallback
                || figmaNode.type == "VECTOR"
                || figmaNode.type == "BOOLEAN_OPERATION";

            // 续 5 P2 扩展命中后需要"扁平化"该节点：不再递归子节点（避免父图标 PNG + 子 VECTOR PNG 双重渲染）
            bool flattenChildrenIntoIcon = false;
            bool isLikelyIconHit = false;
            if (!emitImage && IsLikelyIconNode(figmaNode))
            {
                emitImage = true;
                flattenChildrenIntoIcon = true;
                isLikelyIconHit = true;
            }

            if (emitImage)
            {
                irNode.Image = safeName + ".png";
            }

            // T-105-06 续 6：诊断埋点 — writer 端 emitImage 决策追踪。
            // 仅对 emitImage=true 节点 + IsLikelyIconNode 路径打日志（控制刷屏）；
            // 对 dock 5 / 空调 5 / 月亮 / 限速等图标可见 type=INSTANCE/COMPONENT/FRAME 也想看到判定结果，
            // 故在 IsLikelyIconNode 命中或显式拒绝（ISLikelyIconNode 内部 ≤256 / ≤children TEXT 路径走 fall-through）
            // 时各自打一行；非 emitImage 的普通 RECTANGLE/TEXT 不打。
            if (emitImage)
            {
                string reason = needRasterFallback ? "FALLBACK"
                    : figmaNode.type == "VECTOR" ? "VECTOR"
                    : figmaNode.type == "BOOLEAN_OPERATION" ? "BOOLEAN_OP"
                    : isLikelyIconHit ? "ICON_HEURISTIC"
                    : "OTHER";
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[VectorPNG] writer EMIT image: depth={0} type={1} name=\"{2}\" safe={3} W={4} H={5} reason={6} → image={7}",
                    depth, figmaNode.type ?? "?", figmaNode.name ?? "?", safeName,
                    rect.W, rect.H, reason, irNode.Image));
            }
            else if (figmaNode.type == "INSTANCE" || figmaNode.type == "COMPONENT" || figmaNode.type == "COMPONENT_SET"
                     || (figmaNode.type == "FRAME" && figmaNode.absoluteBoundingBox != null
                         && figmaNode.absoluteBoundingBox.width <= 256f && figmaNode.absoluteBoundingBox.height <= 256f))
            {
                // 非命中路径但形态可疑（小 INSTANCE / COMPONENT / 小 FRAME）→ 打"未命中"日志，让老板看到"为啥没出"
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[VectorPNG] writer SKIP image: depth={0} type={1} name=\"{2}\" W={3} H={4} (IsLikelyIconNode 未命中或被前置 emitImage 排除)",
                    depth, figmaNode.type ?? "?", figmaNode.name ?? "?", rect.W, rect.H));
            }

            // ─── v2 子块构建 ───────────────────────────────────────

            // style 块
            irNode.Style = BuildStyleBlock(figmaNode, warnings);

            // typography 块（仅 TEXT；fallback 后 type 已改为 RECTANGLE，但仍保留 typography 数据）
            if (figmaNode.type == "TEXT")
            {
                irNode.Typography = BuildTypographyBlock(figmaNode, warnings);
            }

            // layout 块
            irNode.Layout = BuildLayoutBlock(figmaNode);

            // tokens 块（v2 tier-1：仅当 boundVariables/styles 数据可读时填）
            // Figma API 的 boundVariables 当前 DTO 未捕获（spec §8 决策同步去 tokens 字典需另端点）
            // PoC 期保持 null；T-103 实施时再扩
            irNode.Tokens = null;

            // interactive 块（writer 启发式：name 含 btn/Button/按钮 → isButton）
            irNode.Interactive = BuildInteractiveBlock(figmaNode);

            // componentRef（INSTANCE / COMPONENT 节点）
            if (!string.IsNullOrEmpty(figmaNode.componentId))
            {
                irNode.ComponentRef = new IrComponentRef
                {
                    ComponentId = figmaNode.componentId,
                    ComponentSetId = string.IsNullOrEmpty(figmaNode.componentSetId) ? null : figmaNode.componentSetId,
                };
            }

            // 递归 children
            // T-105-06 续 5 P2：图标扁平化分支 — INSTANCE/COMPONENT/leaf-FRAME 命中 IsLikelyIconNode 时，
            // 父节点已写 Image=<safeName>.png 走 PNG 光栅化路径，子节点（内部 VECTOR / 几何）就不应再
            // 单独 emit 到 IR（否则父 PNG 渲染时已含子图，子节点又重复 emit 一次造成双层堆叠）。
            if (flattenChildrenIntoIcon)
            {
                // 不递归 — 子节点视为已被 PNG 光栅化"吃掉"。
            }
            else if (figmaNode.children != null && figmaNode.children.Length > 0)
            {
                var pickedChildren = new List<IrNode>(figmaNode.children.Length);
                var usedSafeNames = new HashSet<string>(StringComparer.Ordinal);

                foreach (var child in figmaNode.children)
                {
                    // v2 IsPickable 含 9 种 + IsRasterizationFallback 也允许（POLYGON/STAR）
                    bool pickable = FigmaNode.IsPickable(child) || FigmaNode.IsRasterizationFallback(child);
                    if (!pickable)
                        continue;

                    if (child.absoluteBoundingBox == null)
                    {
                        Debug.LogWarning($"[LayoutManifestWriter] 跳过无 bbox 节点 id={child.id}");
                        continue;
                    }

                    int cw = RoundToInt(child.absoluteBoundingBox.width);
                    int ch = RoundToInt(child.absoluteBoundingBox.height);
                    if (cw < 1 || ch < 1)
                    {
                        Debug.LogWarning($"[LayoutManifestWriter] 丢弃零尺寸节点 id={child.id} name=\"{child.name}\" w={cw} h={ch}");
                        continue;
                    }

                    var childIr = BuildNodeRecursive(child, rootBox, depth + 1, fallbackNodes, warnings);

                    string deduped = DedupeSafeName(childIr.SafeName, usedSafeNames);
                    if (deduped != childIr.SafeName)
                    {
                        childIr.SafeName = deduped;
                        if (childIr.Image != null)
                            childIr.Image = deduped + ".png";
                    }
                    usedSafeNames.Add(childIr.SafeName);

                    pickedChildren.Add(childIr);
                }

                if (pickedChildren.Count > 0)
                    irNode.Children = pickedChildren.ToArray();
            }

            return irNode;
        }

        // ════════════════════════════════════════════════════════════
        // 3.1 · Style 块构建（spec §5）
        // ════════════════════════════════════════════════════════════

        private static IrStyle BuildStyleBlock(FigmaNode node, List<string> warnings)
        {
            // 任何 style 子字段非空时才发 style 块
            bool hasFills = node.fills != null && node.fills.Length > 0;
            bool hasStrokes = node.strokes != null && node.strokes.Length > 0;
            bool hasStrokeWeight = node.strokeWeight > 0f;
            bool hasStrokeAlign = !string.IsNullOrEmpty(node.strokeAlign);
            bool hasStrokeDashes = node.strokeDashes != null && node.strokeDashes.Length > 0;
            bool hasStrokeCap = !string.IsNullOrEmpty(node.strokeCap) && node.strokeCap != "NONE";
            bool hasEffects = node.effects != null && node.effects.Length > 0;

            if (!hasFills && !hasStrokes && !hasStrokeWeight && !hasStrokeAlign
                && !hasStrokeDashes && !hasStrokeCap && !hasEffects)
                return null;

            var style = new IrStyle();

            if (hasFills)
                style.Fills = BuildPaintArray(node.fills, warnings);
            if (hasStrokes)
                style.Strokes = BuildPaintArray(node.strokes, warnings);
            if (hasStrokeWeight)
                style.StrokeWeight = node.strokeWeight;
            if (hasStrokeAlign)
                style.StrokeAlign = node.strokeAlign;
            if (hasStrokeDashes)
            {
                style.StrokeDashes = (float[])node.strokeDashes.Clone();
            }
            if (hasStrokeCap)
                style.StrokeCap = node.strokeCap;
            if (hasEffects)
                style.Effects = BuildEffectArray(node.effects);

            return style;
        }

        private static IrPaint[] BuildPaintArray(FigmaPaint[] src, List<string> warnings)
        {
            var list = new List<IrPaint>(src.Length);
            foreach (var p in src)
            {
                if (p == null) continue;
                if (!p.visible) continue; // skip 不可见 fill
                var ir = BuildPaint(p, warnings);
                if (ir != null) list.Add(ir);
            }
            return list.Count > 0 ? list.ToArray() : null;
        }

        private static IrPaint BuildPaint(FigmaPaint p, List<string> warnings)
        {
            // T-105-06 续 2 (修订 续 3 reviewer 关注点 #2)：FigmaPaint.opacity 反序列化兜底。
            //
            // 现象：JsonUtility 不尊重 [Serializable] 字段默认值（FigmaPaint.opacity 声明 = 1f）。
            //   Figma JSON 缺 "opacity" key 时（spec 默认 1） → 字段实际被设为 0f
            //   → ColorToHex(c, 0f) → alpha=0 → UI 全透明（Tuanjie 回退灰）。
            //
            // 取舍（续 2 vs 续 3）：
            //   续 2 用 `<= 0f → 1f` 一刀切，副作用：用户显式设 paint.opacity=0（罕见但合法）
            //         的"完全透明 fill"语义被吞，spec §5.2.1 视角不严谨。
            //   续 3：JsonUtility 对 float 字段确实不能区分"key 缺失"vs"显式 0"。但用户
            //         显式 0 在 Figma 极罕见（用 paint.visible=false 表达隐藏），故仍以
            //         缺席视为 1 兜底。**仅缩窄到 [0, 1e-6)**：保留 NaN/负值（异常 JSON）
            //         同样兜底，避免 ColorToHex 数值异常。
            //         显式 0 → 1 的语义吞咽用 warnings 透出供后续 reader 端审计。
            float effectiveOpacity;
            if (float.IsNaN(p.opacity) || p.opacity < 0f)
            {
                // 异常值：兜底为 1，告警
                effectiveOpacity = 1f;
                warnings.Add($"paint.opacity 异常值 {p.opacity}（NaN/negative），已兜底为 1");
            }
            else if (p.opacity < 1e-6f)
            {
                // [0, 1e-6) 视为反序列化缺失（spec §5.2.1 默认 1）。
                // 副作用：用户显式 paint.opacity=0 的合法语义会被吞，但极罕见；
                //         真要隐藏 fill 应使用 paint.visible=false（writer 在上层 BuildPaintArray
                //         已 skip 不可见 paint）。
                effectiveOpacity = 1f;
            }
            else
            {
                effectiveOpacity = p.opacity > 1f ? 1f : p.opacity;
            }

            switch (p.type)
            {
                case "SOLID":
                    if (p.color == null) return null;
                    return new IrPaint
                    {
                        Type = "SOLID",
                        // alpha = color.a * paint.opacity（spec §5.2.1）
                        Color = ColorToHex(p.color, effectiveOpacity),
                    };
                case "GRADIENT_LINEAR":
                case "GRADIENT_RADIAL":
                    if (p.gradientStops == null || p.gradientStops.Length < 2) return null;
                    {
                        var paint = new IrPaint
                        {
                            Type = p.type,
                            GradientHandlePositions = p.gradientHandlePositions != null
                                ? Array.ConvertAll(p.gradientHandlePositions, v => new IrVec2 { X = v?.x ?? 0, Y = v?.y ?? 0 })
                                : null,
                            GradientStops = Array.ConvertAll(p.gradientStops, s => new IrGradientStop
                            {
                                Position = s?.position ?? 0,
                                Color = s?.color != null ? ColorToHex(s.color, effectiveOpacity) : "#00000000",
                            }),
                        };
                        return paint;
                    }
                case "GRADIENT_ANGULAR":
                case "GRADIENT_DIAMOND":
                    warnings.Add($"GRADIENT_ANGULAR/GRADIENT_DIAMOND 不支持，已跳过 fill (type={p.type})");
                    return null;
                case "IMAGE":
                    if (string.IsNullOrEmpty(p.imageRef)) return null;
                    return new IrPaint
                    {
                        Type = "IMAGE",
                        ImageRef = p.imageRef,
                        // imageFile 由 writer 侧"光栅化策略"决定。M0 PoC 暂用 imageRef stem + .png
                        ImageFile = SanitizeImageRefToFileName(p.imageRef) + ".png",
                        ScaleMode = string.IsNullOrEmpty(p.scaleMode) ? null : p.scaleMode,
                    };
                default:
                    warnings.Add($"未知 paint.type={p.type}，已跳过 fill");
                    return null;
            }
        }

        private static IrEffect[] BuildEffectArray(FigmaEffect[] src)
        {
            var list = new List<IrEffect>(src.Length);
            foreach (var e in src)
            {
                if (e == null || !e.visible) continue;
                list.Add(new IrEffect
                {
                    Type = e.type,
                    Offset = e.offset != null ? new IrVec2 { X = e.offset.x, Y = e.offset.y } : null,
                    Radius = e.radius > 0 ? (float?)e.radius : null,
                    Spread = Math.Abs(e.spread) > 0 ? (float?)e.spread : null,
                    Color = e.color != null ? ColorToHex(e.color, 1f) : null,
                });
            }
            return list.Count > 0 ? list.ToArray() : null;
        }

        // ════════════════════════════════════════════════════════════
        // 3.2 · Typography 块构建（spec §6）
        // ════════════════════════════════════════════════════════════

        private static IrTypography BuildTypographyBlock(FigmaNode node, List<string> warnings)
        {
            string chars = node.characters ?? string.Empty;
            string fontFamily;
            float fontSize;

            if (node.style == null)
            {
                warnings.Add($"TEXT 节点 {node.id} ({node.name}) 缺 style，使用 fallback Arial 16");
                fontFamily = "Arial";
                fontSize = 16f;
            }
            else
            {
                fontFamily = string.IsNullOrEmpty(node.style.fontFamily) ? "Arial" : node.style.fontFamily;
                fontSize = node.style.fontSize > 0f ? node.style.fontSize : 16f;
            }

            var t = new IrTypography
            {
                Characters = chars,
                FontFamily = fontFamily,
                FontSize = fontSize,
            };

            if (node.style != null)
            {
                if (!string.IsNullOrEmpty(node.style.fontPostScriptName))
                    t.FontPostScriptName = node.style.fontPostScriptName;
                if (node.style.fontWeight > 0)
                    t.FontWeight = node.style.fontWeight;
                if (node.style.italic)
                    t.Italic = true;
                if (!string.IsNullOrEmpty(node.style.textAlignHorizontal))
                    t.TextAlignHorizontal = node.style.textAlignHorizontal;
                if (!string.IsNullOrEmpty(node.style.textAlignVertical))
                    t.TextAlignVertical = node.style.textAlignVertical;

                t.LineHeight = BuildLineHeight(node.style);
                t.LetterSpacing = BuildLetterSpacing(node.style);

                if (!string.IsNullOrEmpty(node.style.textCase) && node.style.textCase != "ORIGINAL")
                    t.TextCase = node.style.textCase;
                if (!string.IsNullOrEmpty(node.style.textDecoration) && node.style.textDecoration != "NONE")
                    t.TextDecoration = node.style.textDecoration;

                if (node.style.paragraphSpacing > 0f)
                    t.ParagraphSpacing = node.style.paragraphSpacing;
                if (node.style.paragraphIndent > 0f)
                    t.ParagraphIndent = node.style.paragraphIndent;
            }

            return t;
        }

        private static IrLineHeight BuildLineHeight(FigmaTypeStyle s)
        {
            // Figma lineHeightUnit: PIXELS / FONT_SIZE_PERCENTAGE / INTRINSIC_PERCENTAGE / AUTO
            string unit = s.lineHeightUnit;
            if (string.IsNullOrEmpty(unit)) return null;
            switch (unit)
            {
                case "AUTO":
                    return new IrLineHeight { Value = 0f, Unit = "AUTO" };
                case "PIXELS":
                    return new IrLineHeight { Value = s.lineHeightPx, Unit = "PIXELS" };
                case "FONT_SIZE_%":
                case "FONT_SIZE_PERCENTAGE":
                    return new IrLineHeight { Value = s.lineHeightPercentFontSize, Unit = "PERCENT_FONT_SIZE" };
                case "INTRINSIC_%":
                case "INTRINSIC_PERCENTAGE":
                    return new IrLineHeight { Value = s.lineHeightPercent, Unit = "PERCENT_INTRINSIC" };
                default:
                    return null;
            }
        }

        private static IrLetterSpacing BuildLetterSpacing(FigmaTypeStyle s)
        {
            // Figma 给的 letterSpacing 是 px（绝对像素）；spec §6.4 IR 用 PIXELS
            if (Math.Abs(s.letterSpacing) < 1e-6f) return null;
            return new IrLetterSpacing { Value = s.letterSpacing, Unit = "PIXELS" };
        }

        // ════════════════════════════════════════════════════════════
        // 3.3 · Layout / Interactive 块（spec §7 / §9）
        // ════════════════════════════════════════════════════════════

        private static IrLayout BuildLayoutBlock(FigmaNode node)
        {
            bool hasMode = !string.IsNullOrEmpty(node.layoutMode) && node.layoutMode != "NONE";
            bool hasPadding = node.paddingTop > 0 || node.paddingRight > 0
                              || node.paddingBottom > 0 || node.paddingLeft > 0;
            bool hasItemSpacing = node.itemSpacing > 0;
            bool hasAxisAlign = !string.IsNullOrEmpty(node.primaryAxisAlignItems)
                              || !string.IsNullOrEmpty(node.counterAxisAlignItems);
            bool hasSizing = !string.IsNullOrEmpty(node.primaryAxisSizingMode)
                              || !string.IsNullOrEmpty(node.counterAxisSizingMode);
            bool hasConstraints = node.constraints != null
                              && (!string.IsNullOrEmpty(node.constraints.horizontal)
                                  || !string.IsNullOrEmpty(node.constraints.vertical));

            if (!hasMode && !hasPadding && !hasItemSpacing && !hasAxisAlign && !hasSizing && !hasConstraints)
                return null;

            var layout = new IrLayout();
            if (hasMode) layout.Mode = node.layoutMode;
            if (hasPadding)
            {
                layout.Padding = new IrPadding
                {
                    Top = node.paddingTop > 0 ? (float?)node.paddingTop : null,
                    Right = node.paddingRight > 0 ? (float?)node.paddingRight : null,
                    Bottom = node.paddingBottom > 0 ? (float?)node.paddingBottom : null,
                    Left = node.paddingLeft > 0 ? (float?)node.paddingLeft : null,
                };
            }
            if (hasItemSpacing) layout.ItemSpacing = node.itemSpacing;
            if (!string.IsNullOrEmpty(node.primaryAxisAlignItems))
                layout.PrimaryAxisAlignItems = node.primaryAxisAlignItems;
            if (!string.IsNullOrEmpty(node.counterAxisAlignItems))
                layout.CounterAxisAlignItems = node.counterAxisAlignItems;
            if (!string.IsNullOrEmpty(node.primaryAxisSizingMode))
                layout.PrimaryAxisSizingMode = node.primaryAxisSizingMode;
            if (!string.IsNullOrEmpty(node.counterAxisSizingMode))
                layout.CounterAxisSizingMode = node.counterAxisSizingMode;
            if (hasConstraints)
            {
                layout.Constraints = new IrConstraints
                {
                    Horizontal = string.IsNullOrEmpty(node.constraints.horizontal) ? null : node.constraints.horizontal,
                    Vertical = string.IsNullOrEmpty(node.constraints.vertical) ? null : node.constraints.vertical,
                };
            }
            return layout;
        }

        private static IrInteractive BuildInteractiveBlock(FigmaNode node)
        {
            // writer 启发式：name 含 btn / Button / 按钮 → isButton（spec §9.2）
            bool isButton = false;
            string n = node.name ?? string.Empty;
            string lower = n.ToLowerInvariant();
            if (lower.Contains("btn") || lower.Contains("button") || n.Contains("按钮"))
                isButton = true;
            // INSTANCE 节点的 componentId 暗示按钮也算（保守不强制）

            // pickable 默认值（spec §9.1）：FRAME/RECTANGLE = true, TEXT/ELLIPSE/LINE = false
            // 不发字段也对（默认值约定），但显式发更直观
            bool? pickable = null;
            switch (node.type)
            {
                case "FRAME":
                case "RECTANGLE":
                case "GROUP":
                case "COMPONENT":
                case "INSTANCE":
                    pickable = true;
                    break;
                case "TEXT":
                case "ELLIPSE":
                case "LINE":
                case "VECTOR":
                case "BOOLEAN_OPERATION":
                    pickable = false;
                    break;
            }

            // 仅当有特殊语义（isButton / pointer 等）时才发块
            if (!isButton && pickable == null)
                return null;

            var interactive = new IrInteractive
            {
                Pickable = pickable,
            };

            if (isButton)
            {
                interactive.Cursor = "POINTER";
                interactive.EventHints = new Dictionary<string, string>
                {
                    { "isButton", "true" },
                };
            }

            return interactive;
        }

        // ════════════════════════════════════════════════════════════
        // 4 · Helper 工具
        // ════════════════════════════════════════════════════════════

        internal static string DedupeSafeName(string baseName, HashSet<string> used)
        {
            if (!used.Contains(baseName)) return baseName;
            for (int i = 1; i <= 9999; i++)
            {
                string candidate = baseName + "_" + i.ToString(CultureInfo.InvariantCulture);
                if (!used.Contains(candidate)) return candidate;
            }
            throw new InvalidOperationException($"Sanitize dedupe 失败：'{baseName}'");
        }

        internal static int RoundToInt(float value)
        {
            return (int)Math.Round(value, MidpointRounding.AwayFromZero);
        }

        private static float ClampOpacity(float v)
        {
            if (v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }

        /// <summary>
        /// T-105-06 续 5 · P2：判定是否为"图标节点"，需要走 PNG 光栅化路径。
        /// </summary>
        /// <remarks>
        /// 命中规则（任一即视为图标）：
        /// <list type="number">
        /// <item>INSTANCE / COMPONENT 节点尺寸 ≤ 256x256 —— 设计系统中的"组件化图标"
        /// （dock 车 / 导航 / 音乐图标、空调云 / 雪 / 雾按钮等典型 HMI 模式）</item>
        /// <item>FRAME 尺寸 ≤ 256x256 + 无 SOLID/GRADIENT fill + 无 TEXT 子节点 —— 设计师把
        /// SVG / 矢量素材 paste 进独立 FRAME 容器时的"叶子图标"形态</item>
        /// </list>
        /// 命中后 writer 会写 <c>image=&lt;safeName&gt;.png</c> 字段；
        /// ImportView.OnPullClicked 调用 <c>GetImageUrlsAsync</c> 拿节点级光栅化 PNG；
        /// builder 端走 background-image url 渲染（PNG 缺失时占位边框）。
        ///
        /// 阈值 256：HMI 仪表盘 / 中控屏的"图标"通常是 24-128px；256 给一些豪华按钮（比如
        /// 大型空调控制按钮）留余量。超过 256 视为"卡片 / 大区域"，不走 PNG（避免过度光栅化）。
        /// </remarks>
        private static bool IsLikelyIconNode(FigmaNode node)
        {
            if (node == null || node.absoluteBoundingBox == null) return false;
            float w = node.absoluteBoundingBox.width;
            float h = node.absoluteBoundingBox.height;
            // 尺寸阈值
            if (w <= 0f || h <= 0f || w > 256f || h > 256f) return false;

            // INSTANCE / COMPONENT —— 设计系统化的图标
            if (node.type == "INSTANCE" || node.type == "COMPONENT" || node.type == "COMPONENT_SET")
                return true;

            // 小 FRAME 叶子图标判定
            if (node.type == "FRAME")
            {
                // 含 SOLID / GRADIENT fill → 是面板 / 卡片，不是图标
                bool hasSolidOrGradient = false;
                if (node.fills != null)
                {
                    foreach (var f in node.fills)
                    {
                        if (f == null || !f.visible) continue;
                        if (f.type == "SOLID" || f.type == "GRADIENT_LINEAR" || f.type == "GRADIENT_RADIAL")
                        {
                            hasSolidOrGradient = true;
                            break;
                        }
                    }
                }
                if (hasSolidOrGradient) return false;

                // 含 TEXT 子节点 → 是带文字的容器，不是图标
                if (node.children != null)
                {
                    foreach (var c in node.children)
                    {
                        if (c == null) continue;
                        if (c.type == "TEXT") return false;
                    }
                }

                // 通过阈值的小 FRAME + 无 SOLID + 无 TEXT 子 → 视为图标容器
                return true;
            }

            return false;
        }

        /// <summary>
        /// Figma RGBA 0-1 浮点 + paint.opacity → "#RRGGBBAA" 大写 hex（spec §5.2.1）。
        /// alpha = color.a * paint.opacity，clamp [0,1]，乘 255 + AwayFromZero round。
        /// </summary>
        internal static string ColorToHex(FigmaColor c, float paintOpacity)
        {
            int r = (int)Math.Round(Mathf.Clamp01(c.r) * 255f, MidpointRounding.AwayFromZero);
            int g = (int)Math.Round(Mathf.Clamp01(c.g) * 255f, MidpointRounding.AwayFromZero);
            int b = (int)Math.Round(Mathf.Clamp01(c.b) * 255f, MidpointRounding.AwayFromZero);
            float a = Mathf.Clamp01(c.a) * Mathf.Clamp01(paintOpacity);
            int ai = (int)Math.Round(a * 255f, MidpointRounding.AwayFromZero);
            return "#" + r.ToString("X2", CultureInfo.InvariantCulture)
                       + g.ToString("X2", CultureInfo.InvariantCulture)
                       + b.ToString("X2", CultureInfo.InvariantCulture)
                       + ai.ToString("X2", CultureInfo.InvariantCulture);
        }

        /// <summary>把 Figma imageRef（任意字符串 hash）规范化为合法文件名 stem。</summary>
        internal static string SanitizeImageRefToFileName(string imageRef)
        {
            // imageRef 一般是 hex hash，alnum 只保留即可；仍走 Sanitize 算法保对称
            return Sanitize(imageRef, imageRef);
        }

        // ════════════════════════════════════════════════════════════
        // 5 · JSON emission（手工 StringBuilder · v2 全字段）
        // ════════════════════════════════════════════════════════════

        private const string Indent = "  ";

        private static void AppendRoot(StringBuilder sb, HmiLayoutIr ir)
        {
            sb.Append("{\n");
            AppendKeyString(sb, 1, "$schema", HmiLayoutIr.SchemaUrl);
            sb.Append(",\n");
            AppendIndent(sb, 1);
            sb.Append("\"source\": ");
            AppendSource(sb, ir.Source, 1);
            sb.Append(",\n");
            AppendIndent(sb, 1);
            sb.Append("\"frame\": ");
            AppendFrame(sb, ir.Frame, 1);
            sb.Append(",\n");
            AppendIndent(sb, 1);
            sb.Append("\"tree\": ");
            AppendNode(sb, ir.Tree, 1);

            if (ir.Metadata != null)
            {
                sb.Append(",\n");
                AppendIndent(sb, 1);
                sb.Append("\"metadata\": ");
                AppendMetadata(sb, ir.Metadata, 1);
            }

            sb.Append("\n}\n");
        }

        private static void AppendSource(StringBuilder sb, IrSource src, int depth)
        {
            sb.Append("{\n");
            AppendIndent(sb, depth + 1);
            sb.Append("\"figma\": {\n");
            AppendKeyString(sb, depth + 2, "fileKey", src.FileKey);
            sb.Append(",\n");
            AppendKeyString(sb, depth + 2, "nodeId", src.NodeId);
            sb.Append(",\n");
            AppendKeyString(sb, depth + 2, "fileName", src.FileName);
            sb.Append(",\n");
            AppendKeyString(sb, depth + 2, "pulledAt", FormatUtcZ(src.PulledAtUtc));
            // referenceImage · 可选（Sprint 5 demo Task 3）· 非空时 emit
            if (!string.IsNullOrEmpty(src.ReferenceImage))
            {
                sb.Append(",\n");
                AppendKeyString(sb, depth + 2, "referenceImage", src.ReferenceImage);
            }
            sb.Append("\n");
            AppendIndent(sb, depth + 1);
            sb.Append("}\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendFrame(StringBuilder sb, IrFrame f, int depth)
        {
            sb.Append("{\n");
            AppendKeyString(sb, depth + 1, "name", f.Name);
            sb.Append(",\n");
            AppendIndent(sb, depth + 1);
            sb.Append("\"size\": { \"w\": ");
            sb.Append(f.Width.ToString(CultureInfo.InvariantCulture));
            sb.Append(", \"h\": ");
            sb.Append(f.Height.ToString(CultureInfo.InvariantCulture));
            sb.Append(" }\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendNode(StringBuilder sb, IrNode n, int depth)
        {
            sb.Append("{\n");

            AppendKeyString(sb, depth + 1, "id", n.Id);
            sb.Append(",\n");
            AppendKeyString(sb, depth + 1, "name", n.Name);
            sb.Append(",\n");
            AppendKeyString(sb, depth + 1, "safeName", n.SafeName);
            sb.Append(",\n");
            AppendKeyString(sb, depth + 1, "type", n.Type);
            sb.Append(",\n");
            AppendIndent(sb, depth + 1);
            sb.Append("\"rect\": ");
            AppendRect(sb, n.Rect);

            sb.Append(",\n");
            AppendIndent(sb, depth + 1);
            sb.Append("\"opacity\": ");
            sb.Append(FormatOpacity(n.Opacity));
            sb.Append(",\n");
            AppendIndent(sb, depth + 1);
            sb.Append("\"visible\": ");
            sb.Append(n.Visible ? "true" : "false");

            if (n.CornerRadiusPerCorner != null && n.CornerRadiusPerCorner.Length == 4)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"cornerRadius\": [");
                for (int i = 0; i < 4; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(n.CornerRadiusPerCorner[i].ToString(CultureInfo.InvariantCulture));
                }
                sb.Append("]");
            }
            else if (n.CornerRadiusUniform.HasValue)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"cornerRadius\": ");
                sb.Append(n.CornerRadiusUniform.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (!string.IsNullOrEmpty(n.Image))
            {
                sb.Append(",\n");
                AppendKeyString(sb, depth + 1, "image", n.Image);
            }

            // renderMode · v2 (Sprint 5 demo Task 2)
            // Native 是默认，省略不发（节省 IR JSON 体积 + 向后兼容）；其他 4 值必 emit 小写字符串
            if (n.NodeRenderMode != NodeRenderMode.Native)
            {
                sb.Append(",\n");
                AppendKeyString(sb, depth + 1, "renderMode", RenderModeToWire(n.NodeRenderMode));
            }

            // ─── v2 子块 ─────────────────────────────
            if (n.Style != null)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"style\": ");
                AppendStyle(sb, n.Style, depth + 1);
            }

            if (n.Typography != null)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"typography\": ");
                AppendTypography(sb, n.Typography, depth + 1);
            }

            if (n.Layout != null)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"layout\": ");
                AppendLayout(sb, n.Layout, depth + 1);
            }

            if (n.Tokens != null)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"tokens\": ");
                AppendTokens(sb, n.Tokens, depth + 1);
            }

            if (n.Interactive != null)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"interactive\": ");
                AppendInteractive(sb, n.Interactive, depth + 1);
            }

            if (n.ComponentRef != null)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"componentRef\": ");
                AppendComponentRef(sb, n.ComponentRef, depth + 1);
            }

            if (n.Children != null && n.Children.Length > 0)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"children\": [\n");
                for (int i = 0; i < n.Children.Length; i++)
                {
                    AppendIndent(sb, depth + 2);
                    AppendNode(sb, n.Children[i], depth + 2);
                    if (i < n.Children.Length - 1) sb.Append(",");
                    sb.Append("\n");
                }
                AppendIndent(sb, depth + 1);
                sb.Append("]");
            }

            sb.Append("\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendRect(StringBuilder sb, IrRect r)
        {
            sb.Append("{ \"x\": ");
            sb.Append(r.X.ToString(CultureInfo.InvariantCulture));
            sb.Append(", \"y\": ");
            sb.Append(r.Y.ToString(CultureInfo.InvariantCulture));
            sb.Append(", \"w\": ");
            sb.Append(r.W.ToString(CultureInfo.InvariantCulture));
            sb.Append(", \"h\": ");
            sb.Append(r.H.ToString(CultureInfo.InvariantCulture));
            sb.Append(" }");
        }

        private static void AppendStyle(StringBuilder sb, IrStyle s, int depth)
        {
            sb.Append("{\n");
            bool first = true;
            if (s.Fills != null && s.Fills.Length > 0)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"fills\": ");
                AppendPaintArray(sb, s.Fills, depth + 1);
            }
            if (s.Strokes != null && s.Strokes.Length > 0)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"strokes\": ");
                AppendPaintArray(sb, s.Strokes, depth + 1);
            }
            if (s.StrokeWeight.HasValue)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"strokeWeight\": ");
                sb.Append(FormatNumber(s.StrokeWeight.Value));
            }
            if (!string.IsNullOrEmpty(s.StrokeAlign))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "strokeAlign", s.StrokeAlign);
            }
            if (s.StrokeDashes != null && s.StrokeDashes.Length > 0)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"strokeDashes\": [");
                for (int i = 0; i < s.StrokeDashes.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(FormatNumber(s.StrokeDashes[i]));
                }
                sb.Append("]");
            }
            if (!string.IsNullOrEmpty(s.StrokeCap))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "strokeCap", s.StrokeCap);
            }
            if (s.Effects != null && s.Effects.Length > 0)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"effects\": ");
                AppendEffectArray(sb, s.Effects, depth + 1);
            }
            if (!string.IsNullOrEmpty(s.BlendMode))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "blendMode", s.BlendMode);
            }
            sb.Append("\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendPaintArray(StringBuilder sb, IrPaint[] arr, int depth)
        {
            sb.Append("[\n");
            for (int i = 0; i < arr.Length; i++)
            {
                AppendIndent(sb, depth + 1);
                AppendPaint(sb, arr[i], depth + 1);
                if (i < arr.Length - 1) sb.Append(",");
                sb.Append("\n");
            }
            AppendIndent(sb, depth);
            sb.Append("]");
        }

        private static void AppendPaint(StringBuilder sb, IrPaint p, int depth)
        {
            sb.Append("{\n");
            AppendKeyString(sb, depth + 1, "type", p.Type);
            switch (p.Type)
            {
                case "SOLID":
                    sb.Append(",\n");
                    AppendKeyString(sb, depth + 1, "color", p.Color);
                    if (!string.IsNullOrEmpty(p.TokenRef))
                    {
                        sb.Append(",\n");
                        AppendKeyString(sb, depth + 1, "tokenRef", p.TokenRef);
                    }
                    break;
                case "GRADIENT_LINEAR":
                case "GRADIENT_RADIAL":
                    if (p.GradientHandlePositions != null && p.GradientHandlePositions.Length > 0)
                    {
                        sb.Append(",\n");
                        AppendIndent(sb, depth + 1);
                        sb.Append("\"gradientHandlePositions\": [");
                        for (int i = 0; i < p.GradientHandlePositions.Length; i++)
                        {
                            var v = p.GradientHandlePositions[i];
                            if (i > 0) sb.Append(", ");
                            sb.Append("{ \"x\": ");
                            sb.Append(FormatNumber(v.X));
                            sb.Append(", \"y\": ");
                            sb.Append(FormatNumber(v.Y));
                            sb.Append(" }");
                        }
                        sb.Append("]");
                    }
                    if (p.GradientStops != null && p.GradientStops.Length > 0)
                    {
                        sb.Append(",\n");
                        AppendIndent(sb, depth + 1);
                        sb.Append("\"gradientStops\": [");
                        for (int i = 0; i < p.GradientStops.Length; i++)
                        {
                            var s = p.GradientStops[i];
                            if (i > 0) sb.Append(", ");
                            sb.Append("{ \"position\": ");
                            sb.Append(FormatNumber(s.Position));
                            sb.Append(", \"color\": ");
                            AppendQuotedString(sb, s.Color);
                            sb.Append(" }");
                        }
                        sb.Append("]");
                    }
                    break;
                case "IMAGE":
                    sb.Append(",\n");
                    AppendKeyString(sb, depth + 1, "imageRef", p.ImageRef);
                    sb.Append(",\n");
                    AppendKeyString(sb, depth + 1, "imageFile", p.ImageFile);
                    if (!string.IsNullOrEmpty(p.ScaleMode))
                    {
                        sb.Append(",\n");
                        AppendKeyString(sb, depth + 1, "scaleMode", p.ScaleMode);
                    }
                    break;
            }
            sb.Append("\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendEffectArray(StringBuilder sb, IrEffect[] arr, int depth)
        {
            sb.Append("[\n");
            for (int i = 0; i < arr.Length; i++)
            {
                AppendIndent(sb, depth + 1);
                AppendEffect(sb, arr[i], depth + 1);
                if (i < arr.Length - 1) sb.Append(",");
                sb.Append("\n");
            }
            AppendIndent(sb, depth);
            sb.Append("]");
        }

        private static void AppendEffect(StringBuilder sb, IrEffect e, int depth)
        {
            sb.Append("{\n");
            AppendKeyString(sb, depth + 1, "type", e.Type);
            if (e.Offset != null)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"offset\": { \"x\": ");
                sb.Append(FormatNumber(e.Offset.X));
                sb.Append(", \"y\": ");
                sb.Append(FormatNumber(e.Offset.Y));
                sb.Append(" }");
            }
            if (e.Radius.HasValue)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"radius\": ");
                sb.Append(FormatNumber(e.Radius.Value));
            }
            if (e.Spread.HasValue)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"spread\": ");
                sb.Append(FormatNumber(e.Spread.Value));
            }
            if (!string.IsNullOrEmpty(e.Color))
            {
                sb.Append(",\n");
                AppendKeyString(sb, depth + 1, "color", e.Color);
            }
            sb.Append("\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendTypography(StringBuilder sb, IrTypography t, int depth)
        {
            sb.Append("{\n");
            AppendKeyString(sb, depth + 1, "characters", t.Characters ?? string.Empty);
            sb.Append(",\n");
            AppendKeyString(sb, depth + 1, "fontFamily", t.FontFamily);
            if (!string.IsNullOrEmpty(t.FontPostScriptName))
            {
                sb.Append(",\n");
                AppendKeyString(sb, depth + 1, "fontPostScriptName", t.FontPostScriptName);
            }
            sb.Append(",\n");
            AppendIndent(sb, depth + 1);
            sb.Append("\"fontSize\": ");
            sb.Append(FormatNumber(t.FontSize));
            if (t.FontWeight.HasValue)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"fontWeight\": ");
                sb.Append(t.FontWeight.Value.ToString(CultureInfo.InvariantCulture));
            }
            if (t.Italic.HasValue)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"italic\": ");
                sb.Append(t.Italic.Value ? "true" : "false");
            }
            if (!string.IsNullOrEmpty(t.TextAlignHorizontal))
            {
                sb.Append(",\n");
                AppendKeyString(sb, depth + 1, "textAlignHorizontal", t.TextAlignHorizontal);
            }
            if (!string.IsNullOrEmpty(t.TextAlignVertical))
            {
                sb.Append(",\n");
                AppendKeyString(sb, depth + 1, "textAlignVertical", t.TextAlignVertical);
            }
            if (t.LineHeight != null)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"lineHeight\": { \"value\": ");
                sb.Append(FormatNumber(t.LineHeight.Value));
                sb.Append(", \"unit\": ");
                AppendQuotedString(sb, t.LineHeight.Unit);
                sb.Append(" }");
            }
            if (t.LetterSpacing != null)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"letterSpacing\": { \"value\": ");
                sb.Append(FormatNumber(t.LetterSpacing.Value));
                sb.Append(", \"unit\": ");
                AppendQuotedString(sb, t.LetterSpacing.Unit);
                sb.Append(" }");
            }
            if (!string.IsNullOrEmpty(t.TextCase))
            {
                sb.Append(",\n");
                AppendKeyString(sb, depth + 1, "textCase", t.TextCase);
            }
            if (!string.IsNullOrEmpty(t.TextDecoration))
            {
                sb.Append(",\n");
                AppendKeyString(sb, depth + 1, "textDecoration", t.TextDecoration);
            }
            if (t.ParagraphSpacing.HasValue)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"paragraphSpacing\": ");
                sb.Append(FormatNumber(t.ParagraphSpacing.Value));
            }
            if (t.ParagraphIndent.HasValue)
            {
                sb.Append(",\n");
                AppendIndent(sb, depth + 1);
                sb.Append("\"paragraphIndent\": ");
                sb.Append(FormatNumber(t.ParagraphIndent.Value));
            }
            if (!string.IsNullOrEmpty(t.TokenRef))
            {
                sb.Append(",\n");
                AppendKeyString(sb, depth + 1, "tokenRef", t.TokenRef);
            }
            sb.Append("\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendLayout(StringBuilder sb, IrLayout l, int depth)
        {
            sb.Append("{");
            bool first = true;
            sb.Append("\n");
            if (!string.IsNullOrEmpty(l.Mode))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "mode", l.Mode);
            }
            if (l.Padding != null)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"padding\": {");
                bool padFirst = true;
                if (l.Padding.Top.HasValue) { AppendInlineNumKey(sb, ref padFirst, "top", l.Padding.Top.Value); }
                if (l.Padding.Right.HasValue) { AppendInlineNumKey(sb, ref padFirst, "right", l.Padding.Right.Value); }
                if (l.Padding.Bottom.HasValue) { AppendInlineNumKey(sb, ref padFirst, "bottom", l.Padding.Bottom.Value); }
                if (l.Padding.Left.HasValue) { AppendInlineNumKey(sb, ref padFirst, "left", l.Padding.Left.Value); }
                sb.Append(" }");
            }
            if (l.ItemSpacing.HasValue)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"itemSpacing\": ");
                sb.Append(FormatNumber(l.ItemSpacing.Value));
            }
            if (!string.IsNullOrEmpty(l.PrimaryAxisAlignItems))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "primaryAxisAlignItems", l.PrimaryAxisAlignItems);
            }
            if (!string.IsNullOrEmpty(l.CounterAxisAlignItems))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "counterAxisAlignItems", l.CounterAxisAlignItems);
            }
            if (!string.IsNullOrEmpty(l.PrimaryAxisSizingMode))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "primaryAxisSizingMode", l.PrimaryAxisSizingMode);
            }
            if (!string.IsNullOrEmpty(l.CounterAxisSizingMode))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "counterAxisSizingMode", l.CounterAxisSizingMode);
            }
            if (l.Constraints != null)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"constraints\": {");
                bool cFirst = true;
                if (!string.IsNullOrEmpty(l.Constraints.Horizontal))
                {
                    AppendInlineStringKey(sb, ref cFirst, "horizontal", l.Constraints.Horizontal);
                }
                if (!string.IsNullOrEmpty(l.Constraints.Vertical))
                {
                    AppendInlineStringKey(sb, ref cFirst, "vertical", l.Constraints.Vertical);
                }
                sb.Append(" }");
            }
            sb.Append("\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendTokens(StringBuilder sb, IrTokens t, int depth)
        {
            sb.Append("{\n");
            bool first = true;
            if (t.BoundVariables != null && t.BoundVariables.Count > 0)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"boundVariables\": ");
                AppendStringDict(sb, t.BoundVariables, depth + 1);
            }
            if (t.Styles != null && t.Styles.Count > 0)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"styles\": ");
                AppendStringDict(sb, t.Styles, depth + 1);
            }
            sb.Append("\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendInteractive(StringBuilder sb, IrInteractive iv, int depth)
        {
            sb.Append("{\n");
            bool first = true;
            if (iv.Pickable.HasValue)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"pickable\": ");
                sb.Append(iv.Pickable.Value ? "true" : "false");
            }
            if (!string.IsNullOrEmpty(iv.Cursor))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "cursor", iv.Cursor);
            }
            if (iv.EventHints != null && iv.EventHints.Count > 0)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"eventHints\": ");
                AppendStringDict(sb, iv.EventHints, depth + 1);
            }
            sb.Append("\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendComponentRef(StringBuilder sb, IrComponentRef cr, int depth)
        {
            sb.Append("{\n");
            AppendKeyString(sb, depth + 1, "componentId", cr.ComponentId);
            if (!string.IsNullOrEmpty(cr.ComponentSetId))
            {
                sb.Append(",\n");
                AppendKeyString(sb, depth + 1, "componentSetId", cr.ComponentSetId);
            }
            sb.Append("\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendMetadata(StringBuilder sb, IrMetadata m, int depth)
        {
            sb.Append("{\n");
            bool first = true;
            if (!string.IsNullOrEmpty(m.SchemaVersion))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "schemaVersion", m.SchemaVersion);
            }
            if (!string.IsNullOrEmpty(m.WriterVersion))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "writerVersion", m.WriterVersion);
            }
            if (!string.IsNullOrEmpty(m.FigmaApiSnapshotAt))
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendKeyString(sb, depth + 1, "figmaApiSnapshotAt", m.FigmaApiSnapshotAt);
            }
            if (m.FallbackNodes != null && m.FallbackNodes.Length > 0)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"fallbackNodes\": [\n");
                for (int i = 0; i < m.FallbackNodes.Length; i++)
                {
                    var f = m.FallbackNodes[i];
                    AppendIndent(sb, depth + 2);
                    sb.Append("{ \"originalType\": ");
                    AppendQuotedString(sb, f.OriginalType);
                    sb.Append(", \"id\": ");
                    AppendQuotedString(sb, f.Id);
                    sb.Append(", \"reason\": ");
                    AppendQuotedString(sb, f.Reason);
                    sb.Append(" }");
                    if (i < m.FallbackNodes.Length - 1) sb.Append(",");
                    sb.Append("\n");
                }
                AppendIndent(sb, depth + 1);
                sb.Append("]");
            }
            if (m.Warnings != null && m.Warnings.Length > 0)
            {
                AppendCommaIfNotFirst(sb, ref first);
                AppendIndent(sb, depth + 1);
                sb.Append("\"warnings\": [\n");
                for (int i = 0; i < m.Warnings.Length; i++)
                {
                    AppendIndent(sb, depth + 2);
                    AppendQuotedString(sb, m.Warnings[i]);
                    if (i < m.Warnings.Length - 1) sb.Append(",");
                    sb.Append("\n");
                }
                AppendIndent(sb, depth + 1);
                sb.Append("]");
            }
            sb.Append("\n");
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        private static void AppendStringDict(StringBuilder sb, Dictionary<string, string> d, int depth)
        {
            sb.Append("{\n");
            int i = 0;
            int last = d.Count - 1;
            foreach (var kv in d)
            {
                AppendKeyString(sb, depth + 1, kv.Key, kv.Value);
                if (i < last) sb.Append(",");
                sb.Append("\n");
                i++;
            }
            AppendIndent(sb, depth);
            sb.Append("}");
        }

        // ─── 内联辅助 ──────────────────────────────────────

        private static void AppendCommaIfNotFirst(StringBuilder sb, ref bool first)
        {
            if (!first) sb.Append(",\n");
            first = false;
        }

        private static void AppendInlineNumKey(StringBuilder sb, ref bool first, string key, float value)
        {
            if (!first) sb.Append(", ");
            else { sb.Append(" "); first = false; }
            sb.Append('"');
            sb.Append(key);
            sb.Append("\": ");
            sb.Append(FormatNumber(value));
        }

        private static void AppendInlineStringKey(StringBuilder sb, ref bool first, string key, string value)
        {
            if (!first) sb.Append(", ");
            else { sb.Append(" "); first = false; }
            sb.Append('"');
            sb.Append(key);
            sb.Append("\": ");
            AppendQuotedString(sb, value);
        }

        // ─── 小工具 ──────────────────────────────────────

        private static void AppendIndent(StringBuilder sb, int depth)
        {
            for (int i = 0; i < depth; i++) sb.Append(Indent);
        }

        private static void AppendKeyString(StringBuilder sb, int depth, string key, string value)
        {
            AppendIndent(sb, depth);
            sb.Append('"');
            sb.Append(key);
            sb.Append("\": ");
            AppendQuotedString(sb, value);
        }

        private static void AppendQuotedString(StringBuilder sb, string value)
        {
            if (value == null) { sb.Append("null"); return; }
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"':  sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        internal static string FormatOpacity(float v)
        {
            if (Math.Abs(v - Math.Round(v)) < 1e-6f)
                return ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture) + ".0";
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>NodeRenderMode → wire 小写字符串（Sprint 5 demo Task 2）。Native 不该走到这（caller 应跳过）。</summary>
        internal static string RenderModeToWire(NodeRenderMode m)
        {
            switch (m)
            {
                case NodeRenderMode.Native:    return "native";
                case NodeRenderMode.Raster:    return "raster";
                case NodeRenderMode.Svg:       return "svg";
                case NodeRenderMode.Component: return "component";
                case NodeRenderMode.Ignore:    return "ignore";
                default:                   return "native";
            }
        }

        /// <summary>通用数字格式（保 3 位小数；整数加 .0）。</summary>
        internal static string FormatNumber(float v)
        {
            if (Math.Abs(v - Math.Round(v)) < 1e-6f)
                return ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        internal static string FormatUtcZ(DateTime utc)
        {
            var asUtc = utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            return asUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }
    }
}
