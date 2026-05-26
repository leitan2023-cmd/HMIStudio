using System;
using System.Collections.Generic;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// IR 节点渲染模式（Sprint 5 demo Task 2 · PADR-014 v2 增量字段）。
    /// </summary>
    /// <remarks>
    /// 与 <c>HmiStudio.Ui.Services.NodeRenderMode</c>（Task 1 AssetNodeClassifier 落地）同名同序 5 项。
    /// 物理上分两个 enum 是 asmdef 单向依赖约束（HmiStudio.Ui → HmiStudio.FigmaBridge，反向不允许）。
    /// Task 4 接 IR pipeline 时做一次桥接（同名同序 → 简单整数 cast）。
    /// </remarks>
    public enum NodeRenderMode
    {
        Native,    // 原生 UXML element，递归子节点
        Raster,    // 整块光栅化为 PNG，不递归
        Svg,       // SVG path
        Component, // INSTANCE 引用 component
        Ignore,    // 跳过
    }

    /// <summary>
    /// HMI Layout IR v2 · in-memory representation of `hmi-layout.v2.json`.
    /// </summary>
    /// <remarks>
    /// 对标 <c>Documentation~/sprints/sprint-5/ir-schema/hmi-layout.v2.schema.json</c>（PADR-014 · v2）。
    /// <para>
    /// 这些 DTO <b>刻意不</b>标 <c>[Serializable]</c> 也<b>不</b>走 <c>JsonUtility</c>：
    /// <list type="number">
    /// <item>IR 顶层必须有 <c>$schema</c> 键；<c>JsonUtility</c> 不能序列化 <c>$</c> 开头的字段。</item>
    /// <item><c>cornerRadius</c> 是 oneOf（int 或 int[]），<c>JsonUtility</c> 无 union 概念。</item>
    /// <item>v2 引入大量 oneOf（Paint）/ 条件必填（type=TEXT 时 typography）/ optional 子块；缺省时<b>不发</b>该 key，<c>JsonUtility</c> 总是全量序列化。</item>
    /// </list>
    /// 所以 JSON 发射走 <see cref="LayoutManifestWriter.ToJson"/>，手工 <c>StringBuilder</c>。
    /// </para>
    /// <para>
    /// v1 → v2 兼容：v2 是<b>纯增量</b>，不删任何 v1 字段。新增 6 个块（Style / Typography / Layout / Tokens /
    /// Interactive / ComponentRef）+ 顶层 Metadata。Reader 严匹配 v2 URL，遇 v1 抛异常。
    /// 红线 3：DTO 不是 <c>[Serializable]</c>，无 ScriptableObject 数据载体，<c>[FormerlySerializedAs]</c> 不适用；
    /// v2 仅新增字段，未改名 v1 字段。
    /// </para>
    /// </remarks>
    public sealed class HmiLayoutIr
    {
        /// <summary>v2 Schema $id const, 必须精确匹配才被 reader 接受（PADR-014）。</summary>
        public const string SchemaUrl = "https://hmi.workspace/schemas/hmi-layout.v2.json";

        /// <summary>v1 Schema URL — reader 仅用于识别老 IR 后报错"re-import to upgrade"。</summary>
        public const string SchemaUrlV1 = "https://hmi.workspace/schemas/hmi-layout.v1.json";

        public IrSource Source;
        public IrFrame Frame;
        public IrNode Tree;
        /// <summary>v2 顶层 metadata 块（schemaVersion / writerVersion / fallbackNodes / warnings）。null 表示不发。</summary>
        public IrMetadata Metadata;
    }

    /// <summary>IR <c>source.figma</c> 元信息。</summary>
    public sealed class IrSource
    {
        public string FileKey;
        /// <summary>Figma node id · schema pattern "^[0-9]+:[0-9]+$"</summary>
        public string NodeId;
        public string FileName;
        /// <summary>UTC 时刻 · 写 JSON 时格式化为 <c>yyyy-MM-ddTHH:mm:ssZ</c>。</summary>
        public DateTime PulledAtUtc;
        /// <summary>
        /// v2 · reference screenshot 的相对路径（相对 IR JSON 所在目录），
        /// 例 <c>"Pad_reference.png"</c>。Sprint 5 demo Task 3 引入。
        /// null/empty 表示未拉 reference（writer 省略不发，reader 缺该 key 时回落 null）。
        /// </summary>
        public string ReferenceImage;
    }

    /// <summary>IR <c>frame</c>：根节点尺寸。</summary>
    public sealed class IrFrame
    {
        public string Name;
        public int Width;
        public int Height;
    }

    /// <summary>IR <c>rect</c>：root-relative 整数像素。</summary>
    public sealed class IrRect
    {
        public int X;
        public int Y;
        public int W;
        public int H;
    }

    /// <summary>
    /// IR Node · 一个 Figma 节点的 IR 表示（v2）。
    /// </summary>
    /// <remarks>
    /// 可选字段的缺省语义（writer <see cref="LayoutManifestWriter.ToJson"/> 侧）：
    /// <list type="bullet">
    /// <item>引用类型字段为 null → JSON 不发对应 key</item>
    /// <item><see cref="CornerRadiusPerCorner"/> != null（length == 4）→ JSON 发数组分支</item>
    /// <item><see cref="CornerRadiusUniform"/>.HasValue → JSON 发整数分支</item>
    /// <item>v2 新增可选块（<see cref="Style"/> / <see cref="Typography"/> / <see cref="Layout"/> / <see cref="Tokens"/> /
    /// <see cref="Interactive"/> / <see cref="ComponentRef"/>）为 null 时不发</item>
    /// </list>
    /// v2 字段说明：<see cref="Image"/> 在 v2 仅给"复杂矢量 fallback"节点（VECTOR / BOOLEAN_OPERATION /
    /// POLYGON&amp;STAR 降级 / dashed-LINE 等），普通 FRAME / RECTANGLE / TEXT 不发 image。
    /// </remarks>
    public sealed class IrNode
    {
        public string Id;
        public string Name;
        /// <summary>CamelCase ASCII · 严格 "^[A-Za-z_][A-Za-z0-9_]*$"。</summary>
        public string SafeName;
        /// <summary>v2 pickable type · enum 9 种（FRAME / RECTANGLE / GROUP / COMPONENT / INSTANCE / VECTOR / BOOLEAN_OPERATION / TEXT / ELLIPSE / LINE）。</summary>
        public string Type;
        public IrRect Rect;
        public float Opacity = 1f;
        public bool Visible = true;

        public int? CornerRadiusUniform;
        public int[] CornerRadiusPerCorner;

        /// <summary>光栅化 PNG 文件名（v2 仅 fallback 节点发）。</summary>
        public string Image;

        /// <summary>v2 · 渲染模式（Sprint 5 demo Task 2）。默认 <see cref="NodeRenderMode.Native"/> 时 writer 省略不发，其他 4 值 emit 小写字符串。</summary>
        public NodeRenderMode NodeRenderMode = NodeRenderMode.Native;

        // ─── v2 新增子块 ───────────────────────────────────

        /// <summary>v2 · 视觉样式块（fills / strokes / effects）。null 表示不发。</summary>
        public IrStyle Style;
        /// <summary>v2 · 文本属性块（仅 TEXT 节点必填）。null 表示不发。</summary>
        public IrTypography Typography;
        /// <summary>v2 · 自动布局 / constraints 元信息。M0 builder 暂不消费，仅写入保留。</summary>
        public IrLayout Layout;
        /// <summary>v2 · 设计 token 引用（PADR-010）。M0 tier-1 仅 SOLID 颜色 token 落地。</summary>
        public IrTokens Tokens;
        /// <summary>v2 · 命中 / 光标 / 事件提示（TD-FB-04 / T-151）。</summary>
        public IrInteractive Interactive;
        /// <summary>v2 · 组件引用（INSTANCE / COMPONENT 节点）。</summary>
        public IrComponentRef ComponentRef;

        public IrNode[] Children;
    }

    /// <summary>v2 · style 块（fills / strokes / effects）。</summary>
    public sealed class IrStyle
    {
        public IrPaint[] Fills;
        public IrPaint[] Strokes;
        /// <summary>笔画粗细像素，null 表示不发。</summary>
        public float? StrokeWeight;
        /// <summary>"INSIDE" / "CENTER" / "OUTSIDE"，null 不发。</summary>
        public string StrokeAlign;
        public float[] StrokeDashes;
        /// <summary>"NONE" / "ROUND" / "SQUARE" / "LINE_ARROW" / "TRIANGLE_ARROW"。</summary>
        public string StrokeCap;
        public IrEffect[] Effects;
        public string BlendMode;
    }

    /// <summary>v2 · Paint oneOf —— SOLID / GRADIENT_LINEAR / GRADIENT_RADIAL / IMAGE。</summary>
    /// <remarks>
    /// 单 DTO 类承载多 paint 类型字段。Type 字段判别。未用到的字段保 null / 默认。
    /// 这是手写 JSON pipeline 的实用妥协：避免 4 个子类继承体系。
    /// </remarks>
    public sealed class IrPaint
    {
        /// <summary>"SOLID" / "GRADIENT_LINEAR" / "GRADIENT_RADIAL" / "IMAGE"。</summary>
        public string Type;

        // — SOLID —
        /// <summary>#RRGGBBAA 大写 8 位 hex（SOLID 必填）。</summary>
        public string Color;
        /// <summary>SOLID / GRADIENT 都可有 tokenRef（PADR-010）。</summary>
        public string TokenRef;

        // — GRADIENT —
        /// <summary>3 个 handle position（GRADIENT_LINEAR / GRADIENT_RADIAL）。null 表示非 gradient。</summary>
        public IrVec2[] GradientHandlePositions;
        public IrGradientStop[] GradientStops;

        // — IMAGE —
        public string ImageRef;
        public string ImageFile;
        /// <summary>"FILL" / "FIT" / "TILE" / "STRETCH" / "CROP"。</summary>
        public string ScaleMode;

        /// <summary>是否可见。null 表示不发该 key（默认 true）。</summary>
        public bool? Visible;
    }

    /// <summary>v2 · 二维向量（gradient handle）。</summary>
    public sealed class IrVec2
    {
        public float X;
        public float Y;
    }

    /// <summary>v2 · gradient stop。</summary>
    public sealed class IrGradientStop
    {
        public float Position;
        public string Color;
    }

    /// <summary>v2 · effect（DROP_SHADOW / INNER_SHADOW / LAYER_BLUR / BACKGROUND_BLUR）。</summary>
    public sealed class IrEffect
    {
        public string Type;
        public IrVec2 Offset;
        public float? Radius;
        public float? Spread;
        public string Color;
        public bool? Visible;
    }

    /// <summary>v2 · typography 块（仅 TEXT 节点用）。</summary>
    public sealed class IrTypography
    {
        public string Characters;
        public string FontFamily;
        public string FontPostScriptName;
        public float FontSize;
        public int? FontWeight;
        public bool? Italic;
        /// <summary>"LEFT" / "CENTER" / "RIGHT" / "JUSTIFIED"。</summary>
        public string TextAlignHorizontal;
        /// <summary>"TOP" / "CENTER" / "BOTTOM"。</summary>
        public string TextAlignVertical;
        public IrLineHeight LineHeight;
        public IrLetterSpacing LetterSpacing;
        /// <summary>"ORIGINAL" / "UPPER" / "LOWER" / "TITLE" / "SMALL_CAPS" / "SMALL_CAPS_FORCED"。</summary>
        public string TextCase;
        /// <summary>"NONE" / "UNDERLINE" / "STRIKETHROUGH"。</summary>
        public string TextDecoration;
        public float? ParagraphSpacing;
        public float? ParagraphIndent;
        public string TokenRef;
    }

    /// <summary>v2 · 行高（unit 决定语义）。</summary>
    public sealed class IrLineHeight
    {
        public float Value;
        /// <summary>"AUTO" / "PIXELS" / "PERCENT_FONT_SIZE" / "PERCENT_INTRINSIC"。</summary>
        public string Unit;
    }

    /// <summary>v2 · 字距。</summary>
    public sealed class IrLetterSpacing
    {
        public float Value;
        /// <summary>"PIXELS" / "PERCENT"。</summary>
        public string Unit;
    }

    /// <summary>v2 · auto-layout 元信息（schema-only，M0 builder 不消费 flex 渲染）。</summary>
    public sealed class IrLayout
    {
        /// <summary>"NONE" / "HORIZONTAL" / "VERTICAL"。</summary>
        public string Mode;
        public IrPadding Padding;
        public float? ItemSpacing;
        public string PrimaryAxisAlignItems;
        public string CounterAxisAlignItems;
        public string PrimaryAxisSizingMode;
        public string CounterAxisSizingMode;
        public IrConstraints Constraints;
    }

    public sealed class IrPadding
    {
        public float? Top;
        public float? Right;
        public float? Bottom;
        public float? Left;
    }

    public sealed class IrConstraints
    {
        public string Horizontal;
        public string Vertical;
    }

    /// <summary>v2 · 设计 token 引用（PADR-010）。</summary>
    public sealed class IrTokens
    {
        /// <summary>boundVariables（Figma Variables）。Tier-1 仅 SOLID 颜色用。任意 key/value 用 Dictionary 承载。</summary>
        public Dictionary<string, string> BoundVariables;
        /// <summary>local Styles 引用（fill / text / stroke 等 → style id）。</summary>
        public Dictionary<string, string> Styles;
    }

    /// <summary>v2 · 交互元信息（TD-FB-04）。</summary>
    public sealed class IrInteractive
    {
        public bool? Pickable;
        /// <summary>"DEFAULT" / "POINTER" / "TEXT"。</summary>
        public string Cursor;
        /// <summary>事件提示，writer 启发式产出（buttons 等）。任意结构。</summary>
        public Dictionary<string, string> EventHints;
    }

    /// <summary>v2 · 组件引用（INSTANCE / COMPONENT）。</summary>
    public sealed class IrComponentRef
    {
        public string ComponentId;
        public string ComponentSetId;
    }

    /// <summary>v2 · 顶层 metadata 块。</summary>
    public sealed class IrMetadata
    {
        public string SchemaVersion;
        public string WriterVersion;
        public string FigmaApiSnapshotAt;
        public IrFallbackNode[] FallbackNodes;
        public string[] Warnings;
    }

    /// <summary>v2 · fallback 节点记录（POLYGON / STAR / dashed LINE 等降级到 PNG）。</summary>
    public sealed class IrFallbackNode
    {
        public string OriginalType;
        public string Id;
        public string Reason;
    }
}
