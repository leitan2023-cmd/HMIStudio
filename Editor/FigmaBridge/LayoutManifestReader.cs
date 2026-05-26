using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// HMI Layout IR v2（<c>hmi-layout.v2.json</c>）→ <see cref="HmiLayoutIr"/> 反序列化器。
    /// 对偶于 <see cref="LayoutManifestWriter"/>。PADR-014 后升级到 v2 严匹配。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 为什么<b>手写</b>而不是走 <c>JsonUtility</c>（和 writer 同理）：
    /// </para>
    /// <list type="number">
    /// <item>顶层必须有 <c>$schema</c> 键；<c>JsonUtility</c> 字段名不能以 <c>$</c> 开头。</item>
    /// <item><c>cornerRadius</c> 是 oneOf（int 或 int[]），<c>JsonUtility</c> 无 union 概念。</item>
    /// <item>schema $schema const 严匹配是 ADR-001 D8 强约束：不匹配直接抛，而不是容错"猜版本"。
    /// 走 <c>JsonUtility</c> 先反序列化再校验等于先信后疑，哲学不对。</item>
    /// </list>
    /// <para>
    /// 策略：写一个<b>最小 recursive-descent JSON parser</b>，边扫描边填 IR。拒绝行为：
    /// </para>
    /// <list type="bullet">
    /// <item>JSON 语法错误 → <see cref="FormatException"/>（位置 + 上下文）</item>
    /// <item>顶层缺 <c>$schema</c> 或值不匹配 <see cref="HmiLayoutIr.SchemaUrl"/> → <see cref="InvalidDataException"/>（ADR-001 D8）</item>
    /// <item>必填字段缺失（如 <c>source</c> / <c>frame</c> / <c>tree</c> / 节点的 <c>id</c> / <c>safeName</c> / <c>type</c> / <c>rect</c>）→ <see cref="InvalidDataException"/></item>
    /// <item>类型不匹配（如 <c>rect.x</c> 不是 integer）→ <see cref="InvalidDataException"/></item>
    /// </list>
    /// <para>
    /// Reader 不做<b>跨字段</b>的 schema 校验（如 <c>image</c> stem == <c>safeName</c>、
    /// <c>tree.rect.x/y</c> 必须 == 0）——这些属于 Python <c>jsonschema</c> / writer 不变量，
    /// reader 只保证<b>结构正确可用</b>。如果 writer 写坏了 IR，reader 不替它补。
    /// </para>
    /// </remarks>
    public static class LayoutManifestReader
    {
        // ════════════════════════════════════════════════════════════
        // Public API
        // ════════════════════════════════════════════════════════════

        /// <summary>从 JSON 字符串反序列化 IR。</summary>
        /// <exception cref="ArgumentException"><paramref name="json"/> null 或空。</exception>
        /// <exception cref="FormatException">JSON 语法错误。</exception>
        /// <exception cref="InvalidDataException"><c>$schema</c> 不匹配或必填字段缺失。</exception>
        public static HmiLayoutIr Read(string json)
        {
            if (string.IsNullOrEmpty(json))
                throw new ArgumentException("json 必填", nameof(json));

            var parser = new Parser(json);
            parser.SkipWhitespace();
            var root = parser.ParseObject();
            parser.SkipWhitespace();
            if (!parser.AtEnd)
                throw new FormatException($"JSON 顶层对象后还有多余字符（位置 {parser.Position}）");

            return BuildIr(root);
        }

        /// <summary>从文件反序列化 IR。</summary>
        /// <exception cref="ArgumentException"><paramref name="absolutePath"/> null 或空。</exception>
        /// <exception cref="FileNotFoundException">文件不存在。</exception>
        /// <exception cref="FormatException">JSON 语法错误。</exception>
        /// <exception cref="InvalidDataException"><c>$schema</c> 不匹配或必填字段缺失。</exception>
        public static HmiLayoutIr ReadFromFile(string absolutePath)
        {
            if (string.IsNullOrEmpty(absolutePath))
                throw new ArgumentException("absolutePath 必填", nameof(absolutePath));
            if (!File.Exists(absolutePath))
                throw new FileNotFoundException($"IR 文件不存在：{absolutePath}", absolutePath);

            string json = File.ReadAllText(absolutePath, Encoding.UTF8);
            return Read(json);
        }

        // ════════════════════════════════════════════════════════════
        // 结构化映射 · JsonObject → HmiLayoutIr
        // ════════════════════════════════════════════════════════════

        private static HmiLayoutIr BuildIr(JsonObject root)
        {
            // ADR-001 D8 / PADR-014 严匹配 v2 URL；遇 v1 报"re-import to upgrade"
            string schemaUrl = RequireString(root, "$schema", "(root)");
            if (schemaUrl == HmiLayoutIr.SchemaUrlV1)
            {
                throw new HmiLayoutBuildException(
                    "IR is v1 (hmi-layout.v1.json). PADR-014 升级到 v2，请重新导入（re-import to upgrade to v2）。");
            }
            if (schemaUrl != HmiLayoutIr.SchemaUrl)
            {
                throw new InvalidDataException(
                    $"IR $schema 不匹配：期望 '{HmiLayoutIr.SchemaUrl}'，实际 '{schemaUrl}'。" +
                    "v2 reader 不兼容其他版本（ADR-001 D8 / PADR-014）。");
            }

            var source = BuildSource(RequireObject(root, "source", "(root)"));
            var frame = BuildFrame(RequireObject(root, "frame", "(root)"));
            var tree = BuildNode(RequireObject(root, "tree", "(root)"));

            var ir = new HmiLayoutIr { Source = source, Frame = frame, Tree = tree };

            // 顶层 metadata 可选
            if (root.TryGetValue("metadata", out var metaRaw) && metaRaw is JsonObject metaObj)
            {
                ir.Metadata = BuildMetadata(metaObj);
            }

            return ir;
        }

        private static IrSource BuildSource(JsonObject source)
        {
            var figma = RequireObject(source, "figma", "source");
            var src = new IrSource
            {
                FileKey = RequireString(figma, "fileKey", "source.figma"),
                NodeId = RequireString(figma, "nodeId", "source.figma"),
                FileName = RequireString(figma, "fileName", "source.figma"),
                PulledAtUtc = ParseUtcZ(RequireString(figma, "pulledAt", "source.figma")),
            };
            // referenceImage · 可选（Sprint 5 demo Task 3）
            if (TryGetString(figma, "referenceImage", out string refImg) && !string.IsNullOrEmpty(refImg))
                src.ReferenceImage = refImg;
            return src;
        }

        private static IrFrame BuildFrame(JsonObject frame)
        {
            var size = RequireObject(frame, "size", "frame");
            return new IrFrame
            {
                Name = RequireString(frame, "name", "frame"),
                Width = RequireInt(size, "w", "frame.size"),
                Height = RequireInt(size, "h", "frame.size"),
            };
        }

        private static IrNode BuildNode(JsonObject node)
        {
            var irNode = new IrNode
            {
                Id = RequireString(node, "id", "tree/children[].node"),
                Name = RequireString(node, "name", "tree/children[].node"),
                SafeName = RequireString(node, "safeName", "tree/children[].node"),
                Type = RequireString(node, "type", "tree/children[].node"),
                Rect = BuildRect(RequireObject(node, "rect", "tree/children[].node")),
            };

            // opacity / visible 有 schema 默认值（1.0 / true），但 writer 总是发
            if (TryGetNumber(node, "opacity", out double op))
                irNode.Opacity = (float)op;
            if (TryGetBool(node, "visible", out bool vis))
                irNode.Visible = vis;

            // cornerRadius oneOf · int 或 int[]
            if (node.TryGetValue("cornerRadius", out var cr))
            {
                if (cr is JsonArray arr)
                {
                    if (arr.Items.Count != 4)
                        throw new InvalidDataException(
                            $"cornerRadius 数组分支必须正好 4 元素（TL/TR/BR/BL），实际 {arr.Items.Count}");
                    var per = new int[4];
                    for (int i = 0; i < 4; i++)
                    {
                        if (!(arr.Items[i] is JsonNumber n) || !TryAsInt(n.Value, out int iv))
                            throw new InvalidDataException($"cornerRadius[{i}] 必须是整数");
                        per[i] = iv;
                    }
                    irNode.CornerRadiusPerCorner = per;
                }
                else if (cr is JsonNumber num)
                {
                    if (!TryAsInt(num.Value, out int iv))
                        throw new InvalidDataException("cornerRadius 整数分支必须是整数值");
                    irNode.CornerRadiusUniform = iv;
                }
                else
                {
                    throw new InvalidDataException(
                        "cornerRadius 必须是整数或 4 元素整数数组（oneOf）");
                }
            }

            // image · 可选
            if (TryGetString(node, "image", out string img))
                irNode.Image = img;

            // renderMode · 可选（Sprint 5 demo Task 2）
            // 缺失 → Native（向后兼容 v1 IR · v2 早期写出的 IR 也无此字段）
            // 未知 / typo → Native + LogWarning（不抛异常，保 reader 容错）
            if (TryGetString(node, "renderMode", out string rmRaw))
            {
                switch (rmRaw)
                {
                    case "native":    irNode.NodeRenderMode = NodeRenderMode.Native; break;
                    case "raster":    irNode.NodeRenderMode = NodeRenderMode.Raster; break;
                    case "svg":       irNode.NodeRenderMode = NodeRenderMode.Svg; break;
                    case "component": irNode.NodeRenderMode = NodeRenderMode.Component; break;
                    case "ignore":    irNode.NodeRenderMode = NodeRenderMode.Ignore; break;
                    default:
                        UnityEngine.Debug.LogWarning(
                            $"[LayoutManifestReader] node '{irNode.SafeName}' renderMode='{rmRaw}' 未识别 · 回落 Native");
                        irNode.NodeRenderMode = NodeRenderMode.Native;
                        break;
                }
            }

            // ─── v2 子块 ─────────────────────────────
            if (node.TryGetValue("style", out var sRaw) && sRaw is JsonObject sObj)
                irNode.Style = BuildStyle(sObj);
            if (node.TryGetValue("typography", out var tRaw) && tRaw is JsonObject tObj)
                irNode.Typography = BuildTypography(tObj);
            if (node.TryGetValue("layout", out var lRaw) && lRaw is JsonObject lObj)
                irNode.Layout = BuildLayout(lObj);
            if (node.TryGetValue("tokens", out var tkRaw) && tkRaw is JsonObject tkObj)
                irNode.Tokens = BuildTokens(tkObj);
            if (node.TryGetValue("interactive", out var ivRaw) && ivRaw is JsonObject ivObj)
                irNode.Interactive = BuildInteractive(ivObj);
            if (node.TryGetValue("componentRef", out var crRaw) && crRaw is JsonObject crObj)
                irNode.ComponentRef = BuildComponentRef(crObj);

            // children · 可选
            if (node.TryGetValue("children", out var childrenRaw))
            {
                if (!(childrenRaw is JsonArray childArr))
                    throw new InvalidDataException("children 字段必须是数组");
                var list = new List<IrNode>(childArr.Items.Count);
                foreach (var item in childArr.Items)
                {
                    if (!(item is JsonObject childObj))
                        throw new InvalidDataException("children 数组元素必须是对象");
                    list.Add(BuildNode(childObj));
                }
                if (list.Count > 0)
                    irNode.Children = list.ToArray();
            }

            return irNode;
        }

        private static IrRect BuildRect(JsonObject rect) => new IrRect
        {
            X = RequireInt(rect, "x", "rect"),
            Y = RequireInt(rect, "y", "rect"),
            W = RequireInt(rect, "w", "rect"),
            H = RequireInt(rect, "h", "rect"),
        };

        // ════════════════════════════════════════════════════════════
        // v2 子块构建器
        // ════════════════════════════════════════════════════════════

        private static IrStyle BuildStyle(JsonObject obj)
        {
            var style = new IrStyle();
            if (obj.TryGetValue("fills", out var fRaw) && fRaw is JsonArray fArr)
                style.Fills = BuildPaintArray(fArr);
            if (obj.TryGetValue("strokes", out var sRaw) && sRaw is JsonArray sArr)
                style.Strokes = BuildPaintArray(sArr);
            if (TryGetNumber(obj, "strokeWeight", out double sw))
                style.StrokeWeight = (float)sw;
            if (TryGetString(obj, "strokeAlign", out string sa))
                style.StrokeAlign = sa;
            if (obj.TryGetValue("strokeDashes", out var sdRaw) && sdRaw is JsonArray sdArr)
            {
                var dashes = new float[sdArr.Items.Count];
                for (int i = 0; i < sdArr.Items.Count; i++)
                {
                    if (!(sdArr.Items[i] is JsonNumber jn))
                        throw new InvalidDataException($"strokeDashes[{i}] 必须是数字");
                    dashes[i] = (float)jn.Value;
                }
                style.StrokeDashes = dashes;
            }
            if (TryGetString(obj, "strokeCap", out string sc))
                style.StrokeCap = sc;
            if (obj.TryGetValue("effects", out var eRaw) && eRaw is JsonArray eArr)
                style.Effects = BuildEffectArray(eArr);
            if (TryGetString(obj, "blendMode", out string bm))
                style.BlendMode = bm;
            return style;
        }

        private static IrPaint[] BuildPaintArray(JsonArray arr)
        {
            if (arr.Items.Count == 0) return null;
            var list = new List<IrPaint>(arr.Items.Count);
            foreach (var item in arr.Items)
            {
                if (!(item is JsonObject pObj))
                    throw new InvalidDataException("style.fills/strokes 元素必须是对象");
                list.Add(BuildPaint(pObj));
            }
            return list.ToArray();
        }

        private static IrPaint BuildPaint(JsonObject obj)
        {
            var p = new IrPaint
            {
                Type = RequireString(obj, "type", "paint"),
            };
            if (TryGetString(obj, "color", out string color))
                p.Color = color;
            if (TryGetString(obj, "tokenRef", out string tr))
                p.TokenRef = tr;

            if (obj.TryGetValue("gradientHandlePositions", out var ghpRaw) && ghpRaw is JsonArray ghpArr)
            {
                p.GradientHandlePositions = new IrVec2[ghpArr.Items.Count];
                for (int i = 0; i < ghpArr.Items.Count; i++)
                {
                    if (!(ghpArr.Items[i] is JsonObject vObj))
                        throw new InvalidDataException("gradientHandlePositions 元素必须是对象");
                    p.GradientHandlePositions[i] = new IrVec2
                    {
                        X = (float)RequireNumber(vObj, "x", "gradientHandlePosition"),
                        Y = (float)RequireNumber(vObj, "y", "gradientHandlePosition"),
                    };
                }
            }
            if (obj.TryGetValue("gradientStops", out var gsRaw) && gsRaw is JsonArray gsArr)
            {
                p.GradientStops = new IrGradientStop[gsArr.Items.Count];
                for (int i = 0; i < gsArr.Items.Count; i++)
                {
                    if (!(gsArr.Items[i] is JsonObject sObj))
                        throw new InvalidDataException("gradientStops 元素必须是对象");
                    p.GradientStops[i] = new IrGradientStop
                    {
                        Position = (float)RequireNumber(sObj, "position", "gradientStop"),
                        Color = RequireString(sObj, "color", "gradientStop"),
                    };
                }
            }
            if (TryGetString(obj, "imageRef", out string imageRef))
                p.ImageRef = imageRef;
            if (TryGetString(obj, "imageFile", out string imageFile))
                p.ImageFile = imageFile;
            if (TryGetString(obj, "scaleMode", out string sm))
                p.ScaleMode = sm;
            if (TryGetBool(obj, "visible", out bool vis))
                p.Visible = vis;
            return p;
        }

        private static IrEffect[] BuildEffectArray(JsonArray arr)
        {
            if (arr.Items.Count == 0) return null;
            var list = new List<IrEffect>(arr.Items.Count);
            foreach (var item in arr.Items)
            {
                if (!(item is JsonObject eObj))
                    throw new InvalidDataException("effects 元素必须是对象");
                var e = new IrEffect
                {
                    Type = RequireString(eObj, "type", "effect"),
                };
                if (eObj.TryGetValue("offset", out var oRaw) && oRaw is JsonObject oObj)
                {
                    e.Offset = new IrVec2
                    {
                        X = (float)RequireNumber(oObj, "x", "effect.offset"),
                        Y = (float)RequireNumber(oObj, "y", "effect.offset"),
                    };
                }
                if (TryGetNumber(eObj, "radius", out double r)) e.Radius = (float)r;
                if (TryGetNumber(eObj, "spread", out double s)) e.Spread = (float)s;
                if (TryGetString(eObj, "color", out string c)) e.Color = c;
                if (TryGetBool(eObj, "visible", out bool v)) e.Visible = v;
                list.Add(e);
            }
            return list.ToArray();
        }

        private static IrTypography BuildTypography(JsonObject obj)
        {
            var t = new IrTypography
            {
                Characters = RequireString(obj, "characters", "typography"),
                FontFamily = RequireString(obj, "fontFamily", "typography"),
                FontSize = (float)RequireNumber(obj, "fontSize", "typography"),
            };
            if (TryGetString(obj, "fontPostScriptName", out string fps)) t.FontPostScriptName = fps;
            if (TryGetNumber(obj, "fontWeight", out double fw)) t.FontWeight = (int)Math.Round(fw);
            if (TryGetBool(obj, "italic", out bool italic)) t.Italic = italic;
            if (TryGetString(obj, "textAlignHorizontal", out string tah)) t.TextAlignHorizontal = tah;
            if (TryGetString(obj, "textAlignVertical", out string tav)) t.TextAlignVertical = tav;
            if (obj.TryGetValue("lineHeight", out var lhRaw) && lhRaw is JsonObject lhObj)
            {
                t.LineHeight = new IrLineHeight
                {
                    Value = (float)RequireNumber(lhObj, "value", "lineHeight"),
                    Unit = RequireString(lhObj, "unit", "lineHeight"),
                };
            }
            if (obj.TryGetValue("letterSpacing", out var lsRaw) && lsRaw is JsonObject lsObj)
            {
                t.LetterSpacing = new IrLetterSpacing
                {
                    Value = (float)RequireNumber(lsObj, "value", "letterSpacing"),
                    Unit = RequireString(lsObj, "unit", "letterSpacing"),
                };
            }
            if (TryGetString(obj, "textCase", out string tc)) t.TextCase = tc;
            if (TryGetString(obj, "textDecoration", out string td)) t.TextDecoration = td;
            if (TryGetNumber(obj, "paragraphSpacing", out double ps)) t.ParagraphSpacing = (float)ps;
            if (TryGetNumber(obj, "paragraphIndent", out double pi)) t.ParagraphIndent = (float)pi;
            if (TryGetString(obj, "tokenRef", out string tr)) t.TokenRef = tr;
            return t;
        }

        private static IrLayout BuildLayout(JsonObject obj)
        {
            var l = new IrLayout();
            if (TryGetString(obj, "mode", out string mode)) l.Mode = mode;
            if (obj.TryGetValue("padding", out var pRaw) && pRaw is JsonObject pObj)
            {
                var pad = new IrPadding();
                if (TryGetNumber(pObj, "top", out double t)) pad.Top = (float)t;
                if (TryGetNumber(pObj, "right", out double r)) pad.Right = (float)r;
                if (TryGetNumber(pObj, "bottom", out double b)) pad.Bottom = (float)b;
                if (TryGetNumber(pObj, "left", out double left)) pad.Left = (float)left;
                l.Padding = pad;
            }
            if (TryGetNumber(obj, "itemSpacing", out double itemSp)) l.ItemSpacing = (float)itemSp;
            if (TryGetString(obj, "primaryAxisAlignItems", out string paa)) l.PrimaryAxisAlignItems = paa;
            if (TryGetString(obj, "counterAxisAlignItems", out string caa)) l.CounterAxisAlignItems = caa;
            if (TryGetString(obj, "primaryAxisSizingMode", out string pas)) l.PrimaryAxisSizingMode = pas;
            if (TryGetString(obj, "counterAxisSizingMode", out string cas)) l.CounterAxisSizingMode = cas;
            if (obj.TryGetValue("constraints", out var cRaw) && cRaw is JsonObject cObj)
            {
                var c = new IrConstraints();
                if (TryGetString(cObj, "horizontal", out string h)) c.Horizontal = h;
                if (TryGetString(cObj, "vertical", out string v)) c.Vertical = v;
                l.Constraints = c;
            }
            return l;
        }

        private static IrTokens BuildTokens(JsonObject obj)
        {
            var t = new IrTokens();
            if (obj.TryGetValue("boundVariables", out var bvRaw) && bvRaw is JsonObject bvObj)
            {
                t.BoundVariables = ReadAsStringDict(bvObj);
            }
            if (obj.TryGetValue("styles", out var sRaw) && sRaw is JsonObject sObj)
            {
                t.Styles = ReadAsStringDict(sObj);
            }
            return t;
        }

        private static IrInteractive BuildInteractive(JsonObject obj)
        {
            var iv = new IrInteractive();
            if (TryGetBool(obj, "pickable", out bool p)) iv.Pickable = p;
            if (TryGetString(obj, "cursor", out string c)) iv.Cursor = c;
            if (obj.TryGetValue("eventHints", out var ehRaw) && ehRaw is JsonObject ehObj)
            {
                iv.EventHints = ReadAsStringDict(ehObj);
            }
            return iv;
        }

        private static IrComponentRef BuildComponentRef(JsonObject obj)
        {
            return new IrComponentRef
            {
                ComponentId = RequireString(obj, "componentId", "componentRef"),
                ComponentSetId = TryGetString(obj, "componentSetId", out string csi) ? csi : null,
            };
        }

        private static IrMetadata BuildMetadata(JsonObject obj)
        {
            var m = new IrMetadata();
            if (TryGetString(obj, "schemaVersion", out string sv)) m.SchemaVersion = sv;
            if (TryGetString(obj, "writerVersion", out string wv)) m.WriterVersion = wv;
            if (TryGetString(obj, "figmaApiSnapshotAt", out string fas)) m.FigmaApiSnapshotAt = fas;
            if (obj.TryGetValue("fallbackNodes", out var fnRaw) && fnRaw is JsonArray fnArr)
            {
                var list = new List<IrFallbackNode>(fnArr.Items.Count);
                foreach (var item in fnArr.Items)
                {
                    if (!(item is JsonObject fnObj))
                        throw new InvalidDataException("fallbackNodes 元素必须是对象");
                    list.Add(new IrFallbackNode
                    {
                        OriginalType = RequireString(fnObj, "originalType", "fallbackNode"),
                        Id = RequireString(fnObj, "id", "fallbackNode"),
                        Reason = RequireString(fnObj, "reason", "fallbackNode"),
                    });
                }
                m.FallbackNodes = list.ToArray();
            }
            if (obj.TryGetValue("warnings", out var wRaw) && wRaw is JsonArray wArr)
            {
                var arr = new string[wArr.Items.Count];
                for (int i = 0; i < wArr.Items.Count; i++)
                {
                    if (!(wArr.Items[i] is JsonString js))
                        throw new InvalidDataException($"warnings[{i}] 必须是字符串");
                    arr[i] = js.Value;
                }
                m.Warnings = arr;
            }
            return m;
        }

        /// <summary>把 string→string 的 JsonObject 平铺成 Dictionary（boundVariables / eventHints / styles 用）。</summary>
        private static Dictionary<string, string> ReadAsStringDict(JsonObject obj)
        {
            var d = new Dictionary<string, string>();
            // JsonObject 内部用 List<KV>，没有公开枚举接口；走"逐个 TryGetValue"是不行的（不知道 key 名）
            // 这里反射拿 _entries 不优雅，改为：在 JsonObject 加一个公开访问器
            // 但为了不动 JsonObject 类，临时用 reflection：
            // —— 实际上更简单的做法是给 JsonObject 加一个内部访问器
            foreach (var kv in obj.GetEntries())
            {
                if (kv.Value is JsonString js)
                    d[kv.Key] = js.Value;
                else if (kv.Value is JsonNumber jn)
                    d[kv.Key] = jn.Value.ToString(CultureInfo.InvariantCulture);
                else if (kv.Value is JsonBool jb)
                    d[kv.Key] = jb.Value ? "true" : "false";
                else if (kv.Value is JsonObject || kv.Value is JsonArray)
                {
                    // 嵌套对象/数组：v2 tier-1 不消费，跳过（spec §8.2 boundVariables.fills 是数组形态）
                    // 简单序列化为占位 "[object]"
                    d[kv.Key] = "[object]";
                }
            }
            return d;
        }

        private static double RequireNumber(JsonObject obj, string key, string contextPath)
        {
            if (!obj.TryGetValue(key, out var v))
                throw new InvalidDataException($"{contextPath} 缺少必填字段 '{key}'");
            if (!(v is JsonNumber jn))
                throw new InvalidDataException($"{contextPath}.{key} 必须是数字");
            return jn.Value;
        }

        // ════════════════════════════════════════════════════════════
        // 字段 accessor（给友好的错误消息）
        // ════════════════════════════════════════════════════════════

        private static string RequireString(JsonObject obj, string key, string contextPath)
        {
            if (!obj.TryGetValue(key, out var v))
                throw new InvalidDataException($"{contextPath} 缺少必填字段 '{key}'");
            if (!(v is JsonString js))
                throw new InvalidDataException($"{contextPath}.{key} 必须是字符串");
            return js.Value;
        }

        private static JsonObject RequireObject(JsonObject obj, string key, string contextPath)
        {
            if (!obj.TryGetValue(key, out var v))
                throw new InvalidDataException($"{contextPath} 缺少必填字段 '{key}'");
            if (!(v is JsonObject jo))
                throw new InvalidDataException($"{contextPath}.{key} 必须是对象");
            return jo;
        }

        private static int RequireInt(JsonObject obj, string key, string contextPath)
        {
            if (!obj.TryGetValue(key, out var v))
                throw new InvalidDataException($"{contextPath} 缺少必填字段 '{key}'");
            if (!(v is JsonNumber jn) || !TryAsInt(jn.Value, out int iv))
                throw new InvalidDataException($"{contextPath}.{key} 必须是整数");
            return iv;
        }

        private static bool TryGetString(JsonObject obj, string key, out string value)
        {
            if (obj.TryGetValue(key, out var v) && v is JsonString js)
            {
                value = js.Value;
                return true;
            }
            value = null;
            return false;
        }

        private static bool TryGetNumber(JsonObject obj, string key, out double value)
        {
            if (obj.TryGetValue(key, out var v) && v is JsonNumber jn)
            {
                value = jn.Value;
                return true;
            }
            value = 0;
            return false;
        }

        private static bool TryGetBool(JsonObject obj, string key, out bool value)
        {
            if (obj.TryGetValue(key, out var v) && v is JsonBool jb)
            {
                value = jb.Value;
                return true;
            }
            value = false;
            return false;
        }

        private static bool TryAsInt(double d, out int i)
        {
            if (Math.Abs(d - Math.Round(d)) < 1e-6 && d >= int.MinValue && d <= int.MaxValue)
            {
                i = (int)Math.Round(d);
                return true;
            }
            i = 0;
            return false;
        }

        /// <summary>
        /// 解析 "yyyy-MM-ddTHH:mm:ssZ" → DateTime (Kind=Utc)。
        /// 严匹配 Z 后缀（对称于 writer <see cref="LayoutManifestWriter.FormatUtcZ"/>）。
        /// </summary>
        internal static DateTime ParseUtcZ(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                throw new InvalidDataException("pulledAt 为空");
            if (!raw.EndsWith("Z", StringComparison.Ordinal))
                throw new InvalidDataException($"pulledAt 必须以 Z 结尾（UTC Zulu），实际：{raw}");

            if (!DateTime.TryParseExact(
                raw,
                "yyyy-MM-ddTHH:mm:ssZ",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var utc))
            {
                throw new InvalidDataException(
                    $"pulledAt 格式不符合 'yyyy-MM-ddTHH:mm:ssZ'：{raw}");
            }
            return DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        }

        // ════════════════════════════════════════════════════════════
        // Mini JSON parser · recursive descent
        // ════════════════════════════════════════════════════════════

        /// <summary>JSON value 基类。不对外暴露，只在 reader 内部做两阶段（parse → map）解耦。</summary>
        private abstract class JsonValue { }
        private sealed class JsonObject : JsonValue
        {
            // 保留插入顺序（不影响语义，但对错误消息更好）
            private readonly List<KeyValuePair<string, JsonValue>> _entries = new List<KeyValuePair<string, JsonValue>>();
            public void Add(string key, JsonValue value)
            {
                _entries.Add(new KeyValuePair<string, JsonValue>(key, value));
            }
            public bool TryGetValue(string key, out JsonValue value)
            {
                foreach (var kv in _entries)
                {
                    if (kv.Key == key) { value = kv.Value; return true; }
                }
                value = null;
                return false;
            }
            /// <summary>v2 reader 给 ReadAsStringDict 用的全量遍历入口。保留插入顺序。</summary>
            public IEnumerable<KeyValuePair<string, JsonValue>> GetEntries() => _entries;
        }
        private sealed class JsonArray : JsonValue { public readonly List<JsonValue> Items = new List<JsonValue>(); }
        private sealed class JsonString : JsonValue { public readonly string Value; public JsonString(string v) { Value = v; } }
        private sealed class JsonNumber : JsonValue { public readonly double Value; public JsonNumber(double v) { Value = v; } }
        private sealed class JsonBool : JsonValue { public readonly bool Value; public JsonBool(bool v) { Value = v; } }
        private sealed class JsonNull : JsonValue { public static readonly JsonNull Instance = new JsonNull(); }

        private sealed class Parser
        {
            private readonly string _src;
            private int _pos;

            public Parser(string src) { _src = src; _pos = 0; }
            public int Position => _pos;
            public bool AtEnd => _pos >= _src.Length;

            public void SkipWhitespace()
            {
                while (_pos < _src.Length)
                {
                    char c = _src[_pos];
                    if (c == ' ' || c == '\t' || c == '\n' || c == '\r') _pos++;
                    else break;
                }
            }

            private char Peek()
            {
                if (_pos >= _src.Length)
                    throw new FormatException($"JSON 意外结尾（位置 {_pos}）");
                return _src[_pos];
            }

            private char Consume()
            {
                if (_pos >= _src.Length)
                    throw new FormatException($"JSON 意外结尾（位置 {_pos}）");
                return _src[_pos++];
            }

            private void Expect(char c)
            {
                SkipWhitespace();
                if (_pos >= _src.Length || _src[_pos] != c)
                    throw new FormatException($"期望 '{c}'，实际 '{(AtEnd ? "EOF" : _src[_pos].ToString())}'（位置 {_pos}）");
                _pos++;
            }

            private JsonValue ParseValue()
            {
                SkipWhitespace();
                char c = Peek();
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == 't' || c == 'f') return ParseBool();
                if (c == 'n') return ParseNull();
                if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                throw new FormatException($"未预期字符 '{c}'（位置 {_pos}）");
            }

            public JsonObject ParseObject()
            {
                Expect('{');
                var obj = new JsonObject();
                SkipWhitespace();
                if (Peek() == '}') { _pos++; return obj; }

                while (true)
                {
                    SkipWhitespace();
                    if (Peek() != '"')
                        throw new FormatException($"对象键必须是字符串（位置 {_pos}）");
                    string key = ParseStringRaw();
                    SkipWhitespace();
                    Expect(':');
                    JsonValue value = ParseValue();
                    obj.Add(key, value);

                    SkipWhitespace();
                    char next = Consume();
                    if (next == ',') continue;
                    if (next == '}') return obj;
                    throw new FormatException($"对象内期望 ',' 或 '}}'，实际 '{next}'（位置 {_pos - 1}）");
                }
            }

            private JsonArray ParseArray()
            {
                Expect('[');
                var arr = new JsonArray();
                SkipWhitespace();
                if (Peek() == ']') { _pos++; return arr; }

                while (true)
                {
                    arr.Items.Add(ParseValue());
                    SkipWhitespace();
                    char next = Consume();
                    if (next == ',') continue;
                    if (next == ']') return arr;
                    throw new FormatException($"数组内期望 ',' 或 ']'，实际 '{next}'（位置 {_pos - 1}）");
                }
            }

            private JsonString ParseString() => new JsonString(ParseStringRaw());

            private string ParseStringRaw()
            {
                Expect('"');
                var sb = new StringBuilder();
                while (true)
                {
                    if (_pos >= _src.Length)
                        throw new FormatException("字符串未闭合");
                    char c = _src[_pos++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (_pos >= _src.Length)
                            throw new FormatException("转义符后 EOF");
                        char esc = _src[_pos++];
                        switch (esc)
                        {
                            case '"':  sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/':  sb.Append('/'); break;
                            case 'b':  sb.Append('\b'); break;
                            case 'f':  sb.Append('\f'); break;
                            case 'n':  sb.Append('\n'); break;
                            case 'r':  sb.Append('\r'); break;
                            case 't':  sb.Append('\t'); break;
                            case 'u':
                                if (_pos + 4 > _src.Length)
                                    throw new FormatException("\\u 转义不足 4 位");
                                string hex = _src.Substring(_pos, 4);
                                if (!ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort u))
                                    throw new FormatException($"无效 \\u 转义：{hex}");
                                sb.Append((char)u);
                                _pos += 4;
                                break;
                            default:
                                throw new FormatException($"无效转义 \\{esc}");
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
            }

            private JsonNumber ParseNumber()
            {
                int start = _pos;
                if (_src[_pos] == '-') _pos++;
                while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                if (_pos < _src.Length && _src[_pos] == '.')
                {
                    _pos++;
                    while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                }
                if (_pos < _src.Length && (_src[_pos] == 'e' || _src[_pos] == 'E'))
                {
                    _pos++;
                    if (_pos < _src.Length && (_src[_pos] == '+' || _src[_pos] == '-')) _pos++;
                    while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                }
                string slice = _src.Substring(start, _pos - start);
                if (!double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    throw new FormatException($"无效数字：{slice}");
                return new JsonNumber(d);
            }

            private JsonBool ParseBool()
            {
                if (_pos + 4 <= _src.Length && _src.Substring(_pos, 4) == "true")
                {
                    _pos += 4;
                    return new JsonBool(true);
                }
                if (_pos + 5 <= _src.Length && _src.Substring(_pos, 5) == "false")
                {
                    _pos += 5;
                    return new JsonBool(false);
                }
                throw new FormatException($"无效布尔（位置 {_pos}）");
            }

            private JsonNull ParseNull()
            {
                if (_pos + 4 <= _src.Length && _src.Substring(_pos, 4) == "null")
                {
                    _pos += 4;
                    return JsonNull.Instance;
                }
                throw new FormatException($"无效 null（位置 {_pos}）");
            }
        }
    }
}
