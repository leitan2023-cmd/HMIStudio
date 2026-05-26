// Sprint 5 demo Task 1 · 2026-05-06
//
// 借鉴算法：Unity AI Assistant `FigmaToUIUtils.IsAssetNode` 的"按类型 + fills + 子树视觉内容"决策
// 思路（独立实装，未引用其内部 API）。
//
// 偏离任务说明 1 处（dev-log 已登记 2026-05-06）：API 从 `Classify(JObject)` 改为
// `Classify(IrNode)` + `Classify(FigmaNode)` 两个 overload — d17fe51 不依赖 Newtonsoft.Json，
// 改用项目已有 DTO 避免引入新依赖。

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using HmiStudio.FigmaBridge;

namespace HmiStudio.Ui.Services
{
    /// <summary>Asset 节点的渲染模式。</summary>
    public enum RenderMode
    {
        Native,    // 原生 UXML element，递归子节点
        Raster,    // 整块光栅化为 PNG，不递归
        Svg,       // SVG path（demo 暂不实装，仅命名 override 占位）
        Component, // INSTANCE 引用 component（demo 暂不实装，占位）
        Ignore,    // 跳过（SLICE / unknown / 命名 override）
    }

    /// <summary>
    /// 把 Figma / IR 节点分类为 <see cref="RenderMode"/>。决策优先级：
    /// (1) HMI 命名 override (_native_ / _raster_ / _svg_ / _ignore_ 前缀，不区分大小写)；
    /// (2) 类型决策（VECTOR / BOOLEAN_OPERATION / LINE / POLYGON / STAR → Raster；TEXT → Native；
    ///     RECTANGLE / ELLIPSE → 看 imageFill；GROUP / FRAME / COMPONENT / INSTANCE → 复合判定）；
    /// (3) 复合容器：含文字子孙 → Native；纯视觉无文字（含 imageFill 或 vector 子孙）→ Raster；其他 → Native。
    /// </summary>
    public static class AssetNodeClassifier
    {
        // ═══════ 公共入口 ══════════════════════════════════════════════════════

        /// <summary>分类 IR 节点。null → Ignore。</summary>
        public static RenderMode Classify(IrNode node)
        {
            if (node == null) return RenderMode.Ignore;
            if (TryClassifyByName(node.Name, out var m)) return m;
            return ClassifyByFlags(node.Type, HasImageFill(node),
                node.Children != null && node.Children.Length > 0,
                ContainsTextDescendant(node), ContainsVisualContent(node));
        }

        /// <summary>分类 Figma 原始节点。null → Ignore。</summary>
        public static RenderMode Classify(FigmaNode node)
        {
            if (node == null) return RenderMode.Ignore;
            if (TryClassifyByName(node.name, out var m)) return m;
            return ClassifyByFlags(node.type, HasImageFill(node),
                node.children != null && node.children.Length > 0,
                ContainsTextDescendant(node), ContainsVisualContent(node));
        }

        // ═══════ 共通核心 · 类型 + flag → RenderMode ══════════════════════════

        private static RenderMode ClassifyByFlags(string type, bool hasImageFill, bool hasChildren,
                                                  bool hasTextDescendant, bool hasVisualContent)
        {
            switch (type)
            {
                case "VECTOR":
                case "BOOLEAN_OPERATION":
                case "LINE":
                case "REGULAR_POLYGON":
                case "POLYGON":
                case "STAR":
                    return RenderMode.Raster;

                case "RECTANGLE":
                case "ELLIPSE":
                    return hasImageFill ? RenderMode.Raster : RenderMode.Native;

                case "TEXT":
                    return RenderMode.Native;

                case "GROUP":
                case "FRAME":
                case "COMPONENT":
                case "INSTANCE":
                    if (hasTextDescendant) return RenderMode.Native;            // 必保 layout 给 Label
                    if (hasImageFill && !hasChildren) return RenderMode.Raster; // 空 image container
                    if (hasImageFill && hasVisualContent) return RenderMode.Raster;
                    if (hasVisualContent) return RenderMode.Raster;             // 纯视觉无文字
                    return RenderMode.Native;                                   // 容器 → 递归子节点

                default:
                    return RenderMode.Ignore; // SLICE / DOCUMENT / CANVAS / unknown
            }
        }

        // ═══════ Step 1 · 命名 override ════════════════════════════════════════

        private static bool TryClassifyByName(string name, out RenderMode mode)
        {
            mode = RenderMode.Ignore;
            if (string.IsNullOrEmpty(name)) return false;
            if (StartsWithIC(name, "_native_")) { mode = RenderMode.Native; return true; }
            if (StartsWithIC(name, "_raster_")) { mode = RenderMode.Raster; return true; }
            if (StartsWithIC(name, "_svg_"))    { mode = RenderMode.Svg;    return true; }
            if (StartsWithIC(name, "_ignore_")) { mode = RenderMode.Ignore; return true; }
            return false;
        }

        private static bool StartsWithIC(string s, string prefix)
            => s.Length >= prefix.Length
               && string.Compare(s, 0, prefix, 0, prefix.Length, System.StringComparison.OrdinalIgnoreCase) == 0;

        private static bool IsVectorType(string t)
            => t == "VECTOR" || t == "BOOLEAN_OPERATION" || t == "LINE"
               || t == "REGULAR_POLYGON" || t == "POLYGON" || t == "STAR";

        // ═══════ Helper · IrNode ══════════════════════════════════════════════

        /// <summary>v2 走 Style.Fills[].Type=="IMAGE"；v1 legacy 看 IrNode.Image 字符串。</summary>
        internal static bool HasImageFill(IrNode node)
        {
            if (node == null) return false;
            var fills = node.Style?.Fills;
            if (fills != null)
                for (int i = 0; i < fills.Length; i++)
                    if (fills[i] != null && fills[i].Type == "IMAGE") return true;
            return !string.IsNullOrEmpty(node.Image); // v1 legacy
        }

        internal static bool ContainsTextDescendant(IrNode node)
        {
            var children = node?.Children;
            if (children == null) return false;
            for (int i = 0; i < children.Length; i++)
            {
                var c = children[i];
                if (c == null) continue;
                if (c.Type == "TEXT") return true;
                if (ContainsTextDescendant(c)) return true;
            }
            return false;
        }

        internal static bool ContainsVisualContent(IrNode node)
        {
            if (node == null) return false;
            if (IsVectorType(node.Type)) return true;
            if ((node.Type == "RECTANGLE" || node.Type == "ELLIPSE") && HasImageFill(node)) return true;
            var children = node.Children;
            if (children == null) return false;
            for (int i = 0; i < children.Length; i++)
                if (ContainsVisualContent(children[i])) return true;
            return false;
        }

        // ═══════ Helper · FigmaNode ══════════════════════════════════════════

        internal static bool HasImageFill(FigmaNode node)
        {
            var fills = node?.fills;
            if (fills == null) return false;
            for (int i = 0; i < fills.Length; i++)
                if (fills[i] != null && fills[i].type == "IMAGE") return true;
            return false;
        }

        internal static bool ContainsTextDescendant(FigmaNode node)
        {
            var children = node?.children;
            if (children == null) return false;
            for (int i = 0; i < children.Length; i++)
            {
                var c = children[i];
                if (c == null) continue;
                if (c.type == "TEXT") return true;
                if (ContainsTextDescendant(c)) return true;
            }
            return false;
        }

        internal static bool ContainsVisualContent(FigmaNode node)
        {
            if (node == null) return false;
            if (IsVectorType(node.type)) return true;
            if ((node.type == "RECTANGLE" || node.type == "ELLIPSE") && HasImageFill(node)) return true;
            var children = node.children;
            if (children == null) return false;
            for (int i = 0; i < children.Length; i++)
                if (ContainsVisualContent(children[i])) return true;
            return false;
        }

        // ═══════ Demo MenuItem · DoD 验证入口 ═════════════════════════════════
        // 跑 Pad fixture 47 节点 · Console 输出 RenderMode 注解。生产代码不依赖此入口。

        [MenuItem("HMI Studio/Demo/Sprint 5 · Classify Pad IR")]
        private static void Demo_ClassifyPadFixture()
        {
            const string v2 = "/Users/ray/HMIAssetlibraryDemo/Assets/HMI_Import/Figma/HMI Pad Design (Community)/Pad/hmi-layout.v2.json";
            const string v1 = "/Users/ray/HMIAssetlibraryDemo/Assets/HMI_Import/Figma/HMI Pad Design (Community)/Pad/hmi-layout.v1.json";
            string path = System.IO.File.Exists(v2) ? v2 : v1;
            if (!System.IO.File.Exists(path)) { Debug.LogError($"[Classifier demo] fixture 不存在：{path}"); return; }

            HmiLayoutIr ir;
            try { ir = LayoutManifestReader.ReadFromFile(path); }
            catch (System.Exception ex) { Debug.LogError($"[Classifier demo] 读 IR 失败：{ex.Message}"); return; }
            if (ir?.Tree == null) { Debug.LogError("[Classifier demo] IR.Tree 为空"); return; }

            var tally = new Dictionary<RenderMode, int>();
            int total = 0;
            var sb = new System.Text.StringBuilder();
            sb.Append("[Classifier demo] ").AppendLine(path);
            DemoVisit(ir.Tree, 0, sb, tally, ref total);
            sb.AppendLine().Append("总计 ").Append(total).Append(" 节点 · ");
            foreach (var kv in tally) sb.Append(kv.Key).Append('=').Append(kv.Value).Append("  ");
            Debug.Log(sb.ToString());
        }

        private static void DemoVisit(IrNode node, int depth, System.Text.StringBuilder sb,
                                      Dictionary<RenderMode, int> tally, ref int total)
        {
            if (node == null) return;
            var mode = Classify(node);
            total++;
            tally.TryGetValue(mode, out int prev);
            tally[mode] = prev + 1;
            sb.Append(' ', depth * 2).Append('[').Append(mode).Append("] ")
              .Append(node.Type).Append(" \"").Append(node.Name ?? "").Append("\"  id=")
              .AppendLine(node.Id);
            var children = node.Children;
            if (children == null) return;
            for (int i = 0; i < children.Length; i++)
                DemoVisit(children[i], depth + 1, sb, tally, ref total);
        }
    }
}
