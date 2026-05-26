using System;
using HmiStudio.FigmaBridge;
using NUnit.Framework;

namespace HmiStudio.Tests
{
    /// <summary>
    /// T-105-06 续 2：UxmlLayoutBuilder 视觉补全的"伪冒烟"单测。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 老板验收纪律："没视觉变化不交付"——dev 没 Tuanjie 跑不到 Editor 内截图对比，
    /// 但必须做"伪冒烟"：手写最小 IR 喂给 builder → 跑出 .uxml/.uss 输出片段 → 断言
    /// 关键 USS 片段（color: rgb / border-radius: 50% / background-image: url）确实出现。
    /// </para>
    /// <para>
    /// 入口走 <see cref="UxmlLayoutBuilder.BuildPreviewStrings"/>，不调 AssetDatabase / 不写文件，
    /// 纯字符串生成，便于 EditMode 测试断言。
    /// </para>
    /// <para>
    /// 4 节点 fixture（覆盖老板列出的 P1/P2/P3）：
    /// <list type="number">
    /// <item>FRAME 根节点（带 SOLID 蓝色 fill 作为背景） —— 已知工作的 baseline</item>
    /// <item>TEXT 节点（typography fontSize/fontFamily/fontWeight/textAlign + SOLID color 红色）—— P1 验证</item>
    /// <item>ELLIPSE 节点（带 stroke 黑色描边作为表盘外圈）—— P2 验证</item>
    /// <item>RECTANGLE 节点（IMAGE fill imageRef 作为音乐封面）—— P3 验证</item>
    /// </list>
    /// </para>
    /// </remarks>
    public sealed class UxmlLayoutBuilderRenderingTests
    {
        private static HmiLayoutIr BuildMinimalIr()
        {
            // 根 FRAME：1080x720，蓝色背景
            var rootFrame = new IrNode
            {
                Id = "0:1",
                Name = "Root",
                SafeName = "Root",
                Type = "FRAME",
                Rect = new IrRect { X = 0, Y = 0, W = 1080, H = 720 },
                Opacity = 1f,
                Visible = true,
                Style = new IrStyle
                {
                    Fills = new[]
                    {
                        new IrPaint { Type = "SOLID", Color = "#1E5FFFFF" } // 蓝
                    }
                },
                Children = new[]
                {
                    // ─── TEXT (P1) ─────────────────────────────────────
                    new IrNode
                    {
                        Id = "10:2",
                        Name = "Speed",
                        SafeName = "Speed",
                        Type = "TEXT",
                        Rect = new IrRect { X = 100, Y = 200, W = 240, H = 80 },
                        Opacity = 1f,
                        Visible = true,
                        Typography = new IrTypography
                        {
                            Characters = "120",
                            FontFamily = "Roboto",
                            FontPostScriptName = "Roboto-Bold",
                            FontSize = 64f,
                            FontWeight = 700,
                            TextAlignHorizontal = "LEFT",
                            TextAlignVertical = "CENTER",
                        },
                        Style = new IrStyle
                        {
                            Fills = new[]
                            {
                                // 红色 #FF0000FF
                                new IrPaint { Type = "SOLID", Color = "#FF0000FF" }
                            }
                        },
                    },
                    // ─── ELLIPSE (P2) ──────────────────────────────────
                    new IrNode
                    {
                        Id = "10:3",
                        Name = "SpeedometerRing",
                        SafeName = "SpeedometerRing",
                        Type = "ELLIPSE",
                        Rect = new IrRect { X = 400, Y = 100, W = 400, H = 400 },
                        Opacity = 1f,
                        Visible = true,
                        Style = new IrStyle
                        {
                            Strokes = new[]
                            {
                                new IrPaint { Type = "SOLID", Color = "#000000FF" }
                            },
                            StrokeWeight = 4f,
                        },
                    },
                    // ─── RECTANGLE w/ IMAGE fill (P3) ─────────────────
                    new IrNode
                    {
                        Id = "10:4",
                        Name = "AlbumCover",
                        SafeName = "AlbumCover",
                        Type = "RECTANGLE",
                        Rect = new IrRect { X = 50, Y = 500, W = 160, H = 160 },
                        Opacity = 1f,
                        Visible = true,
                        Style = new IrStyle
                        {
                            Fills = new[]
                            {
                                new IrPaint
                                {
                                    Type = "IMAGE",
                                    ImageRef = "abc123def456",
                                    ImageFile = "abc123def456.png",
                                    ScaleMode = "FILL",
                                }
                            }
                        },
                    },
                }
            };

            return new HmiLayoutIr
            {
                Source = new IrSource
                {
                    FileKey = "TESTKEY",
                    NodeId = "0:1",
                    FileName = "MinimalIrFixture",
                    PulledAtUtc = new DateTime(2026, 4, 30, 0, 0, 0, DateTimeKind.Utc),
                },
                Frame = new IrFrame { Name = "Root", Width = 1080, Height = 720 },
                Tree = rootFrame,
            };
        }

        [Test]
        public void BuildPreviewStrings_MinimalIr_RendersAllVisualBranches()
        {
            var ir = BuildMinimalIr();
            var (uxml, uss, tokens) = UxmlLayoutBuilder.BuildPreviewStrings(ir);

            // ─── UXML 必含 4 元素 ─────────────────────────────────
            Assert.That(uxml, Does.Contain("<ui:VisualElement").IgnoreCase, "UXML must contain VisualElement");
            Assert.That(uxml, Does.Contain("<ui:Label"), "UXML must contain Label for TEXT node");
            Assert.That(uxml, Does.Contain("name=\"Speed\""), "UXML must contain Label name=Speed");
            Assert.That(uxml, Does.Contain("text=\"120\""), "UXML Label must carry text=\"120\"");
            Assert.That(uxml, Does.Contain("name=\"SpeedometerRing\""), "UXML must contain ELLIPSE element");
            Assert.That(uxml, Does.Contain("name=\"AlbumCover\""), "UXML must contain IMAGE-fill RECTANGLE");

            // ─── P1 TEXT typography 必产物 ─────────────────────────
            // T-105-06 续 3 · reviewer #1：TEXT 颜色还原 PADR-010 token-first
            //   → 应 emit `color: var(--color-auto-ff0000ff)`（红色 token，与 background-color 同机制）
            Assert.That(uss, Does.Match(@"\.hmi-text-speed\s*\{[^\}]*color:\s*var\(--color-auto-ff0000ff\)"),
                "TEXT 节点 USS 必须含 color: var(--color-auto-ff0000ff)（PADR-010 token-first · P1）");
            Assert.That(uss, Does.Match(@"\.hmi-text-speed\s*\{[^\}]*font-size:\s*64px"),
                "TEXT font-size: 64px");
            Assert.That(uss, Does.Match(@"\.hmi-text-speed\s*\{[^\}]*font-weight:\s*700"),
                "TEXT font-weight: 700（spec §6.2）");
            Assert.That(uss, Does.Match(@"\.hmi-text-speed\s*\{[^\}]*-unity-text-align:\s*middle-left"),
                "TEXT -unity-text-align: middle-left（textAlignH=LEFT + textAlignV=CENTER 合并）");
            // T-105-06 续 4 链路 1：font-family 改为注释保留 IR 信息（M0 不实际作用，避免 Tuanjie 字体缺失致空白方块）
            Assert.That(uss, Does.Match(@"\.hmi-text-speed\s*\{[^\}]*/\*\s*font-family:\s*""Roboto-Bold"""),
                "TEXT font-family 走 PostScriptName 优先 + family 次选（M0 落注释保留 IR 信息）");
            Assert.That(uss, Does.Not.Contain("-unity-font-definition: initial"),
                "链路 1：禁止 reset -unity-font-definition，否则 PanelSettings 默认字体被清空");

            // ─── P2 ELLIPSE 必产物 ────────────────────────────────
            Assert.That(uss, Does.Match(@"\.hmi-ellipse-speedometer-ring\s*\{[^\}]*border-radius:\s*50%"),
                "ELLIPSE 必须 border-radius: 50%（spec §4.2 · P2）");
            // stroke 走 token，断言 token 名 + width
            Assert.That(uss, Does.Match(@"\.hmi-ellipse-speedometer-ring\s*\{[^\}]*border-color:\s*var\(--color-auto-000000ff\)"),
                "ELLIPSE stroke 黑色 token");
            Assert.That(uss, Does.Match(@"\.hmi-ellipse-speedometer-ring\s*\{[^\}]*border-width:\s*4px"),
                "ELLIPSE stroke width 4px");

            // ─── P3 IMAGE fill 必产物 ─────────────────────────────
            // BuildPreviewStrings 走"PNG 永不存在"分支 → 应 emit 占位注释 + 不发 background-image
            Assert.That(uss, Does.Contain("/* IMAGE fill missing: imageRef=abc123def456"),
                "IMAGE fill 在 PNG 缺失时必须写占位注释指明 imageRef（P3）");

            // ─── tokens.uss 必产物（ELLIPSE stroke 注册了黑色 token） ──
            Assert.That(tokens, Does.Contain("--color-auto-000000ff: rgba(0, 0, 0, 1)"),
                "tokens.uss 必须注册黑色 token（ELLIPSE stroke）");

            // ─── 根 FRAME 蓝色 fill token 在 tokens.uss ────────────
            Assert.That(tokens, Does.Contain("--color-auto-1e5fffff: rgba(30, 95, 255, 1)"),
                "tokens.uss 必须注册蓝色 token（FRAME 根 fill）");

            // ─── 续 3 reviewer #1：TEXT 红色现在也注册到 tokens.uss ─
            Assert.That(tokens, Does.Contain("--color-auto-ff0000ff: rgba(255, 0, 0, 1)"),
                "tokens.uss 必须注册红色 token（TEXT 颜色 · 续 3 还原 token-first 后）");
        }

        [Test]
        public void BuildPreviewStrings_TextWithoutFills_StillRendersDefaultAlign()
        {
            // 防御：典型 Figma TEXT 缺 textAlign 字段时，确保 -unity-text-align 仍发默认值（spec §6.5）
            var ir = new HmiLayoutIr
            {
                Source = new IrSource { FileKey = "K", NodeId = "0:1", FileName = "T", PulledAtUtc = DateTime.UtcNow },
                Frame = new IrFrame { Name = "F", Width = 100, Height = 100 },
                Tree = new IrNode
                {
                    Id = "0:1", Name = "F", SafeName = "F", Type = "FRAME",
                    Rect = new IrRect { X = 0, Y = 0, W = 100, H = 100 },
                    Children = new[]
                    {
                        new IrNode
                        {
                            Id = "1:1", Name = "L", SafeName = "L", Type = "TEXT",
                            Rect = new IrRect { X = 0, Y = 0, W = 50, H = 20 },
                            Typography = new IrTypography
                            {
                                Characters = "X", FontFamily = "Arial", FontSize = 12f,
                                // textAlignHorizontal / textAlignVertical 缺省
                            },
                        }
                    }
                }
            };
            var (_, uss, _) = UxmlLayoutBuilder.BuildPreviewStrings(ir);
            Assert.That(uss, Does.Match(@"-unity-text-align:\s*upper-left"),
                "缺 textAlign 时必须发默认 upper-left（Figma 默认）");
        }

        [Test]
        public void HexToRgbCss_DefendAlphaZero()
        {
            // 防御：FigmaPaint.opacity 反序列化漏 clamp 时 ColorToHex 产 alpha=0；
            // HexToRgbCss 应 强制把 alpha=0 改为 255（双保险，老板能至少看到颜色而非全透明）
            string css = UxmlLayoutBuilder.HexToRgbCss("#FF000000");
            Assert.AreEqual("rgb(255, 0, 0)", css,
                "alpha=0 必须强制 fallback 为 255（不全透明 = 不灰色）");
        }

        [Test]
        public void HexToRgbCss_NormalAlpha_PreservesAlpha()
        {
            string css = UxmlLayoutBuilder.HexToRgbCss("#FF00007F"); // 50% alpha
            Assert.That(css, Does.StartWith("rgba(255, 0, 0, 0.49"),
                "0x7F = 0.498 应保留为 rgba(...) 形态");
        }

        // ════════════════════════════════════════════════════════════
        // T-105-06 续 3 · 父容器递归 + 大图 IMAGE + INSTANCE 内嵌
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 续 3 P1a 反推验证：GROUP / FRAME / INSTANCE / COMPONENT 父容器内嵌的 TEXT / ELLIPSE
        /// 子节点必须能完整递归 emit（builder 层）。
        /// </summary>
        /// <remarks>
        /// 真实 Figma 中"22:15" / "23°" / "特斯拉 Model 3" / dock 图标 / 滑块都嵌在
        /// 至少 3 层深的 FRAME / GROUP / INSTANCE 内。本测试模拟该形态（root → GROUP → FRAME → TEXT），
        /// 验证 builder.EmitUxmlNode 递归能找到深处节点并 emit。
        ///
        /// 注：本测试**不**验证 writer 端 depth 截断（那是 FigmaClient.GetFileNodeAsync 的职责，
        /// 由 ImportView 真实 pull 时验证），仅验证 IR → builder 层的递归正确性。
        /// </remarks>
        [Test]
        public void BuildPreviewStrings_NestedGroupAndInstance_EmitsDeepText()
        {
            var ir = new HmiLayoutIr
            {
                Source = new IrSource { FileKey = "K", NodeId = "0:1", FileName = "DeepNest", PulledAtUtc = DateTime.UtcNow },
                Frame = new IrFrame { Name = "Pad", Width = 1920, Height = 1080 },
                Tree = new IrNode
                {
                    Id = "0:1", Name = "Pad", SafeName = "Pad", Type = "FRAME",
                    Rect = new IrRect { X = 0, Y = 0, W = 1920, H = 1080 },
                    Opacity = 1f, Visible = true,
                    Children = new[]
                    {
                        // ─── 第 2 层：TopBar GROUP ──────────────────
                        new IrNode
                        {
                            Id = "1:1", Name = "TopBar", SafeName = "TopBar", Type = "GROUP",
                            Rect = new IrRect { X = 0, Y = 0, W = 1920, H = 80 },
                            Opacity = 1f, Visible = true,
                            Children = new[]
                            {
                                // ─── 第 3 层：TimeBlock FRAME ─────────
                                new IrNode
                                {
                                    Id = "2:1", Name = "TimeBlock", SafeName = "TimeBlock", Type = "FRAME",
                                    Rect = new IrRect { X = 100, Y = 20, W = 200, H = 40 },
                                    Opacity = 1f, Visible = true,
                                    Children = new[]
                                    {
                                        // ─── 第 4 层：实际 TEXT "22:15" ───
                                        new IrNode
                                        {
                                            Id = "3:1", Name = "Time", SafeName = "Time", Type = "TEXT",
                                            Rect = new IrRect { X = 0, Y = 0, W = 200, H = 40 },
                                            Opacity = 1f, Visible = true,
                                            Typography = new IrTypography
                                            {
                                                Characters = "22:15",
                                                FontFamily = "Inter",
                                                FontSize = 32f,
                                                FontWeight = 600,
                                                TextAlignHorizontal = "CENTER",
                                                TextAlignVertical = "CENTER",
                                            },
                                            Style = new IrStyle
                                            {
                                                Fills = new[] { new IrPaint { Type = "SOLID", Color = "#FFFFFFFF" } }
                                            }
                                        }
                                    }
                                }
                            }
                        },
                        // ─── 第 2 层：MusicCard INSTANCE（含 IMAGE fill 大图 + 内嵌 TEXT） ─
                        new IrNode
                        {
                            Id = "1:2", Name = "MusicCard", SafeName = "MusicCard", Type = "INSTANCE",
                            Rect = new IrRect { X = 50, Y = 200, W = 600, H = 400 },
                            Opacity = 1f, Visible = true,
                            ComponentRef = new IrComponentRef { ComponentId = "comp-1" },
                            Style = new IrStyle
                            {
                                // 卡片本身有大图（地图/音乐封面级别 - 大尺寸 IMAGE fill）
                                Fills = new[]
                                {
                                    new IrPaint
                                    {
                                        Type = "IMAGE",
                                        ImageRef = "mapBigImageRef",
                                        ImageFile = "mapBigImageRef.png",
                                        ScaleMode = "FILL",
                                    }
                                }
                            },
                            Children = new[]
                            {
                                // 第 3 层：内嵌 TEXT "God is a women"
                                new IrNode
                                {
                                    Id = "2:2", Name = "SongTitle", SafeName = "SongTitle", Type = "TEXT",
                                    Rect = new IrRect { X = 20, Y = 350, W = 560, H = 30 },
                                    Opacity = 1f, Visible = true,
                                    Typography = new IrTypography
                                    {
                                        Characters = "God is a women",
                                        FontFamily = "Inter",
                                        FontSize = 24f,
                                    },
                                    Style = new IrStyle
                                    {
                                        Fills = new[] { new IrPaint { Type = "SOLID", Color = "#FFFFFFFF" } }
                                    }
                                }
                            }
                        },
                        // ─── 第 2 层：BottomBar FRAME（含 ELLIPSE 圆按钮 + RECTANGLE 滑块） ─
                        new IrNode
                        {
                            Id = "1:3", Name = "BottomBar", SafeName = "BottomBar", Type = "FRAME",
                            Rect = new IrRect { X = 0, Y = 1000, W = 1920, H = 80 },
                            Opacity = 1f, Visible = true,
                            Children = new[]
                            {
                                // 圆形按钮（空调）
                                new IrNode
                                {
                                    Id = "2:3", Name = "ClimateBtn", SafeName = "ClimateBtn", Type = "ELLIPSE",
                                    Rect = new IrRect { X = 100, Y = 10, W = 60, H = 60 },
                                    Opacity = 1f, Visible = true,
                                    Style = new IrStyle
                                    {
                                        Fills = new[] { new IrPaint { Type = "SOLID", Color = "#333333FF" } }
                                    }
                                },
                                // 滑块条
                                new IrNode
                                {
                                    Id = "2:4", Name = "Slider", SafeName = "Slider", Type = "RECTANGLE",
                                    Rect = new IrRect { X = 200, Y = 30, W = 400, H = 20 },
                                    Opacity = 1f, Visible = true,
                                    CornerRadiusUniform = 10,
                                    Style = new IrStyle
                                    {
                                        Fills = new[] { new IrPaint { Type = "SOLID", Color = "#666666FF" } }
                                    }
                                }
                            }
                        }
                    }
                }
            };

            var (uxml, uss, tokens) = UxmlLayoutBuilder.BuildPreviewStrings(ir);

            // ─── 父容器递归：深 4 层 TEXT 必须出现在 UXML ─────────
            Assert.That(uxml, Does.Contain("name=\"Time\""),
                "深 4 层 TEXT (Pad/TopBar/TimeBlock/Time) 必须递归 emit 到 UXML");
            Assert.That(uxml, Does.Contain("text=\"22:15\""),
                "深 TEXT characters 必须正确 emit 为 Label text 属性");
            // INSTANCE 内嵌 TEXT
            Assert.That(uxml, Does.Contain("name=\"SongTitle\""),
                "INSTANCE 内嵌 TEXT (MusicCard/SongTitle) 必须递归 emit");
            Assert.That(uxml, Does.Contain("text=\"God is a women\""),
                "INSTANCE 内嵌 TEXT 内容必须 emit");
            // ELLIPSE 圆按钮
            Assert.That(uxml, Does.Contain("name=\"ClimateBtn\""),
                "FRAME 内嵌 ELLIPSE 圆按钮必须 emit");
            Assert.That(uss, Does.Match(@"\.hmi-ellipse-climate-btn\s*\{[^\}]*border-radius:\s*50%"),
                "嵌套 ELLIPSE 必须保持 border-radius: 50%");
            // RECTANGLE 滑块（带圆角）
            Assert.That(uxml, Does.Contain("name=\"Slider\""),
                "FRAME 内嵌 RECTANGLE 滑块必须 emit");
            Assert.That(uss, Does.Match(@"\.hmi-rectangle-slider\s*\{[^\}]*border-radius:\s*10px"),
                "滑块 cornerRadius=10 必须 emit 为 border-radius: 10px");

            // INSTANCE 节点的大图 IMAGE fill（PNG 缺失走占位注释）
            Assert.That(uss, Does.Contain("/* IMAGE fill missing: imageRef=mapBigImageRef"),
                "大图 IMAGE fill 在 PNG 缺失时必须写占位注释（修 P1b 反推路径）");

            // 深处 TEXT 颜色 token 化
            Assert.That(uss, Does.Match(@"\.hmi-text-time\s*\{[^\}]*color:\s*var\(--color-auto-ffffffff\)"),
                "深 TEXT color 必须走 token（白色）");
            Assert.That(tokens, Does.Contain("--color-auto-ffffffff"),
                "白色 token 必须注册到 tokens.uss");
        }

        // ════════════════════════════════════════════════════════════
        // T-105-06 续 4 · 链路 1 / 链路 2 / 链路 3 三链路一次收口
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 链路 1：TEXT typography.characters 真正接通到 `<ui:Label text="...">`。
        /// 复盖 writer (emit characters) → reader (read characters) → builder (write Label text=) 全链路。
        /// </summary>
        [Test]
        public void Link1_TextCharactersFlowsThroughToLabelText()
        {
            // 模拟老板 Pad 上的真实字串："22:15"、"23°"、"特斯拉 Model 3"（含 CJK + ASCII 混排）
            var ir = new HmiLayoutIr
            {
                Source = new IrSource { FileKey = "K", NodeId = "0:1", FileName = "L1Fixture", PulledAtUtc = DateTime.UtcNow },
                Frame = new IrFrame { Name = "Pad", Width = 1920, Height = 1080 },
                Tree = new IrNode
                {
                    Id = "0:1", Name = "Pad", SafeName = "Pad", Type = "FRAME",
                    Rect = new IrRect { X = 0, Y = 0, W = 1920, H = 1080 },
                    Children = new[]
                    {
                        new IrNode
                        {
                            Id = "1:1", Name = "Time", SafeName = "Time", Type = "TEXT",
                            Rect = new IrRect { X = 100, Y = 50, W = 200, H = 40 },
                            Typography = new IrTypography { Characters = "22:15", FontFamily = "Inter", FontSize = 32f },
                        },
                        new IrNode
                        {
                            Id = "1:2", Name = "Temp", SafeName = "Temp", Type = "TEXT",
                            Rect = new IrRect { X = 1700, Y = 50, W = 100, H = 40 },
                            Typography = new IrTypography { Characters = "23°", FontFamily = "Inter", FontSize = 28f },
                        },
                        new IrNode
                        {
                            Id = "1:3", Name = "ModelName", SafeName = "ModelName", Type = "TEXT",
                            Rect = new IrRect { X = 200, Y = 600, W = 400, H = 40 },
                            Typography = new IrTypography { Characters = "特斯拉 Model 3", FontFamily = "Noto Sans CJK SC", FontSize = 24f },
                        },
                    }
                }
            };

            var (uxml, uss, _) = UxmlLayoutBuilder.BuildPreviewStrings(ir);

            // 三个 TEXT 节点的 characters 都必须 emit 为 ui:Label text 属性
            Assert.That(uxml, Does.Contain("text=\"22:15\""),
                "链路 1：TEXT '22:15' characters 必须 emit 到 ui:Label text 属性");
            Assert.That(uxml, Does.Contain("text=\"23°\""),
                "链路 1：TEXT '23°' characters 必须 emit 到 ui:Label text 属性（含特殊字符 ° 不能丢）");
            Assert.That(uxml, Does.Contain("text=\"特斯拉 Model 3\""),
                "链路 1：TEXT '特斯拉 Model 3' CJK + ASCII 混排必须保真 emit 到 ui:Label text 属性");

            // 链路 1 关键回归保护：USS 中**禁止**出现 `-unity-font-definition: initial`
            // （原 builder 这条 reset 把 PanelSettings 默认字体清空 → 字体解析失败 → 空白方块）
            Assert.That(uss, Does.Not.Contain("-unity-font-definition: initial"),
                "链路 1：禁止 reset -unity-font-definition（导致 Tuanjie PanelSettings 默认字体失效，TEXT 全空白）");

            // font-family 当前应只在注释内（M0 字体未管线化前的兜底）
            Assert.That(uss, Does.Not.Match(@"^\s*font-family:\s*""Inter"""),
                "链路 1：font-family 不能作为生效 USS 属性 emit（Tuanjie 大概率没装 Inter，会让 glyph 解析失败）");
            // 但注释中应该保留 IR 信息（供 M1 字体管线消费）
            Assert.That(uss, Does.Contain("/* font-family:"),
                "链路 1：font-family 应保留为注释（M0 不作用，M1 字体管线启用时再消费）");
        }

        /// <summary>
        /// 链路 2：嵌套节点 USS 用父相对坐标，避免 `position: absolute` 双偏移。
        /// </summary>
        [Test]
        public void Link2_NestedNodesUseParentRelativeCoordinates()
        {
            // 构造 3 层嵌套：root (0,0,1920,1080) → TopBar (0,0,1920,80) → TimeBlock (100,20,200,40)
            // IR 里 TimeBlock.rect.X = 100 (root 相对)
            // 修复前 builder 直接发 left:100px → 由于 TopBar 也是 absolute，TimeBlock 相对 TopBar 又偏移 100px
            //   → 实际渲染 left = 100 (TopBar) + 100 (TimeBlock) = 200px，错位
            // 修复后 builder 发 left = 100 - 0 = 100px (TimeBlock 相对 TopBar 的偏移)
            //   → 实际渲染 left = 0 (TopBar) + 100 = 100px，对齐设计稿
            var ir = new HmiLayoutIr
            {
                Source = new IrSource { FileKey = "K", NodeId = "0:1", FileName = "L2Fixture", PulledAtUtc = DateTime.UtcNow },
                Frame = new IrFrame { Name = "Pad", Width = 1920, Height = 1080 },
                Tree = new IrNode
                {
                    Id = "0:1", Name = "Pad", SafeName = "Pad", Type = "FRAME",
                    Rect = new IrRect { X = 0, Y = 0, W = 1920, H = 1080 },
                    Children = new[]
                    {
                        new IrNode
                        {
                            Id = "1:1", Name = "TopBar", SafeName = "TopBar", Type = "GROUP",
                            // TopBar 自己的 root 相对坐标 (50, 30)
                            Rect = new IrRect { X = 50, Y = 30, W = 1820, H = 80 },
                            Children = new[]
                            {
                                new IrNode
                                {
                                    Id = "2:1", Name = "TimeBlock", SafeName = "TimeBlock", Type = "FRAME",
                                    // TimeBlock 自己的 root 相对坐标 (200, 60) → 相对 TopBar 应是 (200-50, 60-30) = (150, 30)
                                    Rect = new IrRect { X = 200, Y = 60, W = 200, H = 40 },
                                    Children = new[]
                                    {
                                        new IrNode
                                        {
                                            Id = "3:1", Name = "Time", SafeName = "Time", Type = "TEXT",
                                            // Time 自己的 root 相对坐标 (210, 65) → 相对 TimeBlock 应是 (210-200, 65-60) = (10, 5)
                                            Rect = new IrRect { X = 210, Y = 65, W = 180, H = 30 },
                                            Typography = new IrTypography { Characters = "22:15", FontFamily = "Inter", FontSize = 24f },
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            };

            var (_, uss, _) = UxmlLayoutBuilder.BuildPreviewStrings(ir);

            // ─── 关键断言：每层都用父相对坐标 ───
            // TopBar 相对 root（root rect = 0,0）→ left:50px top:30px
            Assert.That(uss, Does.Match(@"\.hmi-group-top-bar\s*\{[^\}]*position:\s*absolute"),
                "链路 2：TopBar 必须 position: absolute（嵌套结构需要每节点都 positioned）");
            Assert.That(uss, Does.Match(@"\.hmi-group-top-bar\s*\{[^\}]*left:\s*50px"),
                "链路 2：TopBar 相对 root 父，left=50px（rect.X=50 - root.X=0）");
            Assert.That(uss, Does.Match(@"\.hmi-group-top-bar\s*\{[^\}]*top:\s*30px"),
                "链路 2：TopBar 相对 root 父，top=30px");

            // TimeBlock 相对 TopBar (50,30) → left:150px top:30px
            Assert.That(uss, Does.Match(@"\.hmi-frame-time-block\s*\{[^\}]*left:\s*150px"),
                "链路 2：TimeBlock 必须用父相对坐标 left=150px (rect.X=200 - TopBar.X=50)");
            Assert.That(uss, Does.Match(@"\.hmi-frame-time-block\s*\{[^\}]*top:\s*30px"),
                "链路 2：TimeBlock 必须用父相对坐标 top=30px (rect.Y=60 - TopBar.Y=30)");

            // Time 相对 TimeBlock (200,60) → left:10px top:5px
            Assert.That(uss, Does.Match(@"\.hmi-text-time\s*\{[^\}]*left:\s*10px"),
                "链路 2：Time TEXT 必须用父相对坐标 left=10px (rect.X=210 - TimeBlock.X=200)；" +
                "原 bug：直接发 left=210px → 在 absolute TimeBlock 内再被偏移 200px → 实际 410px 飘走");
            Assert.That(uss, Does.Match(@"\.hmi-text-time\s*\{[^\}]*top:\s*5px"),
                "链路 2：Time TEXT 必须用父相对坐标 top=5px (rect.Y=65 - TimeBlock.Y=60)");

            // 回归保护：root 不应有 position: absolute（让 Builder UI 居左上展示完整）
            Assert.That(uss, Does.Not.Match(@"\.hmi-frame-pad\s*\{[^\}]*position:\s*absolute"),
                "链路 2：根 FRAME 不应 position: absolute（保持文档流，让 Builder UI 居左上）");
        }

        /// <summary>
        /// 链路 3：VECTOR / BOOLEAN_OPERATION 节点的 background-image 链路通。
        /// 验证 IR (writer 已 emit Image) → builder USS (background-image url 或 占位) 的传导。
        /// </summary>
        [Test]
        public void Link3_VectorNodeEmitsBackgroundImageOrPlaceholder()
        {
            // 模拟 dock 5 个图标：每个是 VECTOR 节点，writer 已写 Image=<safeName>.png
            var ir = new HmiLayoutIr
            {
                Source = new IrSource { FileKey = "K", NodeId = "0:1", FileName = "L3Fixture", PulledAtUtc = DateTime.UtcNow },
                Frame = new IrFrame { Name = "Pad", Width = 1920, Height = 1080 },
                Tree = new IrNode
                {
                    Id = "0:1", Name = "Pad", SafeName = "Pad", Type = "FRAME",
                    Rect = new IrRect { X = 0, Y = 0, W = 1920, H = 1080 },
                    Children = new[]
                    {
                        // dock 容器 FRAME
                        new IrNode
                        {
                            Id = "1:1", Name = "Dock", SafeName = "Dock", Type = "FRAME",
                            Rect = new IrRect { X = 0, Y = 1000, W = 1920, H = 80 },
                            Children = new[]
                            {
                                // 5 个 VECTOR 图标
                                new IrNode
                                {
                                    Id = "2:1", Name = "CarIcon", SafeName = "CarIcon", Type = "VECTOR",
                                    Rect = new IrRect { X = 100, Y = 1020, W = 40, H = 40 },
                                    Image = "CarIcon.png",
                                },
                                new IrNode
                                {
                                    Id = "2:2", Name = "MapIcon", SafeName = "MapIcon", Type = "VECTOR",
                                    Rect = new IrRect { X = 200, Y = 1020, W = 40, H = 40 },
                                    Image = "MapIcon.png",
                                },
                                new IrNode
                                {
                                    Id = "2:3", Name = "MusicIcon", SafeName = "MusicIcon", Type = "BOOLEAN_OPERATION",
                                    Rect = new IrRect { X = 300, Y = 1020, W = 40, H = 40 },
                                    Image = "MusicIcon.png",
                                },
                            }
                        }
                    }
                }
            };

            var (uxml, uss, _) = UxmlLayoutBuilder.BuildPreviewStrings(ir);

            // ─── UXML 必含三个图标节点 ───
            Assert.That(uxml, Does.Contain("name=\"CarIcon\""), "链路 3：VECTOR CarIcon 必须 emit 到 UXML");
            Assert.That(uxml, Does.Contain("name=\"MapIcon\""), "链路 3：VECTOR MapIcon 必须 emit 到 UXML");
            Assert.That(uxml, Does.Contain("name=\"MusicIcon\""), "链路 3：BOOLEAN_OPERATION MusicIcon 必须 emit 到 UXML");

            // ─── BuildPreviewStrings 走"PNG 永不存在"分支，应 emit 占位注释（spec §3.6 待补）─
            // 占位注释格式：`/* image PNG missing: <fileName> — pull pipeline ... */`
            Assert.That(uss, Does.Match(@"\.hmi-vector-car-icon\s*\{[^\}]*image PNG missing:\s*CarIcon\.png"),
                "链路 3：VECTOR CarIcon PNG 缺失时必须 emit 占位注释指明缺图（Build 真实场景下 PNG 已落盘则走 background-image 分支）");
            Assert.That(uss, Does.Match(@"\.hmi-boolean-operation-music-icon\s*\{[^\}]*image PNG missing:\s*MusicIcon\.png"),
                "链路 3：BOOLEAN_OPERATION MusicIcon PNG 缺失时必须 emit 占位注释（同等待遇）");

            // ─── 占位状态下应有视觉占位边框 + 半透明背景 ───
            Assert.That(uss, Does.Match(@"\.hmi-vector-car-icon\s*\{[^\}]*border-width:\s*1px"),
                "链路 3：占位状态必须有 1px 边框，让老板在 Builder UI 中能看到节点位置");
            Assert.That(uss, Does.Match(@"\.hmi-vector-car-icon\s*\{[^\}]*background-color:\s*rgba\("),
                "链路 3：占位状态必须有半透明灰色背景");

            // ─── 父相对坐标（链路 2 复测）：CarIcon 在 Dock (0,1000) 内 → left=100, top=20 ───
            Assert.That(uss, Does.Match(@"\.hmi-vector-car-icon\s*\{[^\}]*left:\s*100px"),
                "链路 3 + 链路 2 复测：CarIcon 用父相对坐标 left=100px (rect.X=100 - Dock.X=0)");
            Assert.That(uss, Does.Match(@"\.hmi-vector-car-icon\s*\{[^\}]*top:\s*20px"),
                "链路 3 + 链路 2 复测：CarIcon 用父相对坐标 top=20px (rect.Y=1020 - Dock.Y=1000)");
        }

        // ════════════════════════════════════════════════════════════
        // T-105-06 续 5 · 4 P 一次性收口（老板亲眼验收：现状 50%，必须命中）
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// P1：TEXT 节点 USS 必须含 <c>white-space: nowrap;</c> 且 <c>overflow: visible;</c>，
        /// 防 Label 在 rect.W 紧贴时强制竖排（"60" → "6\n0" / "22:15" → "22:1\n5" / "23°" → "23\n°"）。
        /// </summary>
        [Test]
        public void P1_TextNoWrapPreventsVerticalSplit()
        {
            // 复现老板列出的 4 个竖排案例（rect.W 故意紧贴字宽）：
            //   • 限速 "60"（圆环内紧贴）
            //   • 导航 "520m"
            //   • 时间 "22:15"
            //   • 天气 "23°"
            var ir = new HmiLayoutIr
            {
                Source = new IrSource { FileKey = "K", NodeId = "0:1", FileName = "P1Fixture", PulledAtUtc = DateTime.UtcNow },
                Frame = new IrFrame { Name = "Pad", Width = 1920, Height = 1080 },
                Tree = new IrNode
                {
                    Id = "0:1", Name = "Pad", SafeName = "Pad", Type = "FRAME",
                    Rect = new IrRect { X = 0, Y = 0, W = 1920, H = 1080 },
                    Children = new[]
                    {
                        new IrNode
                        {
                            Id = "1:1", Name = "Speed60", SafeName = "Speed60", Type = "TEXT",
                            Rect = new IrRect { X = 100, Y = 100, W = 60, H = 80 }, // 紧贴字宽
                            Typography = new IrTypography { Characters = "60", FontFamily = "Inter", FontSize = 64f },
                        },
                        new IrNode
                        {
                            Id = "1:2", Name = "Distance", SafeName = "Distance", Type = "TEXT",
                            Rect = new IrRect { X = 200, Y = 100, W = 80, H = 30 },
                            Typography = new IrTypography { Characters = "520m", FontFamily = "Inter", FontSize = 24f },
                        },
                        new IrNode
                        {
                            Id = "1:3", Name = "Time", SafeName = "Time", Type = "TEXT",
                            Rect = new IrRect { X = 300, Y = 100, W = 90, H = 30 },
                            Typography = new IrTypography { Characters = "22:15", FontFamily = "Inter", FontSize = 24f },
                        },
                        new IrNode
                        {
                            Id = "1:4", Name = "Temp", SafeName = "Temp", Type = "TEXT",
                            Rect = new IrRect { X = 400, Y = 100, W = 50, H = 30 },
                            Typography = new IrTypography { Characters = "23°", FontFamily = "Inter", FontSize = 24f },
                        },
                    }
                }
            };

            var (_, uss, _) = UxmlLayoutBuilder.BuildPreviewStrings(ir);

            // ─── 4 个 TEXT 都必须 nowrap + visible overflow ───
            Assert.That(uss, Does.Match(@"\.hmi-text-speed60\s*\{[^\}]*white-space:\s*nowrap"),
                "P1: '60' TEXT 必须 white-space: nowrap（防 6\\n0 竖排）");
            Assert.That(uss, Does.Match(@"\.hmi-text-speed60\s*\{[^\}]*overflow:\s*visible"),
                "P1: '60' TEXT 必须 overflow: visible（rect.W 不够时溢出而非裁剪）");
            Assert.That(uss, Does.Match(@"\.hmi-text-distance\s*\{[^\}]*white-space:\s*nowrap"),
                "P1: '520m' TEXT 必须 white-space: nowrap");
            Assert.That(uss, Does.Match(@"\.hmi-text-time\s*\{[^\}]*white-space:\s*nowrap"),
                "P1: '22:15' TEXT 必须 white-space: nowrap（防 22:1\\n5 竖排）");
            Assert.That(uss, Does.Match(@"\.hmi-text-temp\s*\{[^\}]*white-space:\s*nowrap"),
                "P1: '23°' TEXT 必须 white-space: nowrap（防 23\\n° 竖排）");

            // ─── 回归保护：USS 内不能再出现 `white-space: normal;` ───
            Assert.That(uss, Does.Not.Contain("white-space: normal"),
                "P1 回归：原 builder 发的 `white-space: normal;` 必须全部替换为 nowrap，否则竖排还在");
        }

        /// <summary>
        /// P2：INSTANCE 图标节点（dock 5 / 空调 5 按钮）小尺寸时 writer 应写 Image 字段，
        /// builder 应 emit background-image 或占位（不再让节点完全空白）。
        /// </summary>
        [Test]
        public void P2_InstanceIconEmitsImageAndBuilderRendersBackground()
        {
            // 真实落盘一个 PNG，让 builder 走"PNG 存在 → background-image"分支
            string layoutDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "HmiP2_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string imagesDir = System.IO.Path.Combine(layoutDir, "images");
            System.IO.Directory.CreateDirectory(imagesDir);
            string pngPath = System.IO.Path.Combine(imagesDir, "CarIcon.png");
            System.IO.File.WriteAllBytes(pngPath, new byte[] { 0x89, 0x50, 0x4E, 0x47 });

            try
            {
                // 模拟 IR：dock 5 图标 — INSTANCE 节点深 3 层 ≤ 256x256，IsLikelyIconNode 命中后 writer 应写 Image
                // （本测试直接构造 IR 模拟 writer 已处理完的状态）
                var ir = new HmiLayoutIr
                {
                    Source = new IrSource { FileKey = "K", NodeId = "0:1", FileName = "P2Fixture", PulledAtUtc = DateTime.UtcNow },
                    Frame = new IrFrame { Name = "Pad", Width = 1920, Height = 1080 },
                    Tree = new IrNode
                    {
                        Id = "0:1", Name = "Pad", SafeName = "Pad", Type = "FRAME",
                        Rect = new IrRect { X = 0, Y = 0, W = 1920, H = 1080 },
                        Children = new[]
                        {
                            new IrNode
                            {
                                Id = "1:1", Name = "Dock", SafeName = "Dock", Type = "FRAME",
                                Rect = new IrRect { X = 0, Y = 1000, W = 1920, H = 80 },
                                Children = new[]
                                {
                                    // INSTANCE 图标深度 3，writer P2 路径会写 Image=<safe>.png
                                    new IrNode
                                    {
                                        Id = "2:1", Name = "CarIcon", SafeName = "CarIcon", Type = "INSTANCE",
                                        Rect = new IrRect { X = 100, Y = 1020, W = 40, H = 40 },
                                        Image = "CarIcon.png",
                                        ComponentRef = new IrComponentRef { ComponentId = "comp-icon-car" },
                                    },
                                    // INSTANCE 图标 - PNG 不存在，应走占位
                                    new IrNode
                                    {
                                        Id = "2:2", Name = "MapIcon", SafeName = "MapIcon", Type = "INSTANCE",
                                        Rect = new IrRect { X = 200, Y = 1020, W = 40, H = 40 },
                                        Image = "MapIcon.png",
                                        ComponentRef = new IrComponentRef { ComponentId = "comp-icon-map" },
                                    },
                                    // COMPONENT 节点
                                    new IrNode
                                    {
                                        Id = "2:3", Name = "MusicIcon", SafeName = "MusicIcon", Type = "COMPONENT",
                                        Rect = new IrRect { X = 300, Y = 1020, W = 40, H = 40 },
                                        Image = "MusicIcon.png",
                                    },
                                }
                            }
                        }
                    }
                };

                var (uxml, uss, _) = UxmlLayoutBuilder.BuildPreviewStrings(ir, imagesDir.Replace('\\', '/'));

                // ─── UXML 必含 3 个图标节点 ───
                Assert.That(uxml, Does.Contain("name=\"CarIcon\""), "P2: INSTANCE CarIcon 必须 emit");
                Assert.That(uxml, Does.Contain("name=\"MapIcon\""), "P2: INSTANCE MapIcon 必须 emit");
                Assert.That(uxml, Does.Contain("name=\"MusicIcon\""), "P2: COMPONENT MusicIcon 必须 emit");

                // ─── PNG 存在的图标必须 emit background-image url（builder 不再卡 type） ───
                Assert.That(uss, Does.Match(@"\.hmi-instance-car-icon\s*\{[^\}]*background-image:\s*url\(""\./images/CarIcon\.png""\)"),
                    "P2: INSTANCE 节点 PNG 存在时必须 emit background-image url（builder type 限制已放开）");

                // ─── PNG 不存在的图标必须走占位（不再完全空白） ───
                Assert.That(uss, Does.Match(@"\.hmi-instance-map-icon\s*\{[^\}]*image PNG missing:\s*MapIcon\.png"),
                    "P2: INSTANCE 节点 PNG 缺失时必须 emit 占位注释");
                Assert.That(uss, Does.Match(@"\.hmi-instance-map-icon\s*\{[^\}]*border-width:\s*1px"),
                    "P2: INSTANCE 占位状态必须有 1px 边框，让老板看到位置而非完全空白");
                Assert.That(uss, Does.Match(@"\.hmi-component-music-icon\s*\{[^\}]*image PNG missing:\s*MusicIcon\.png"),
                    "P2: COMPONENT 节点 PNG 缺失时必须 emit 占位注释");
            }
            finally
            {
                try { System.IO.Directory.Delete(layoutDir, true); } catch { }
            }
        }

        /// <summary>
        /// P2 writer 端：通过 LayoutManifestWriter.Build 反推 IsLikelyIconNode 命中。
        /// 构造 FigmaNode 树（INSTANCE 40x40 / 大 INSTANCE 600x400 / leaf-FRAME 32x32），
        /// 验证 IR.Image 字段是否按预期 emit。
        /// </summary>
        [Test]
        public void P2_WriterEmitsImageForSmallInstanceAndLeafFrame()
        {
            // 构造 Figma 树：根 FRAME → 含 4 类节点
            //   1. 小 INSTANCE 40x40 → 应 emit Image
            //   2. 大 INSTANCE 600x400 → 不 emit Image（视为卡片）
            //   3. 小 FRAME 32x32 无 fills 无 TEXT 子 → 应 emit Image
            //   4. 小 FRAME 32x32 含 SOLID fill → 不 emit Image（视为面板）
            var root = new FigmaNode
            {
                id = "0:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 1920, height = 1080 },
                children = new[]
                {
                    new FigmaNode
                    {
                        id = "1:1", name = "SmallInstance", type = "INSTANCE",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 100, y = 100, width = 40, height = 40 },
                        componentId = "comp-1",
                    },
                    new FigmaNode
                    {
                        id = "1:2", name = "LargeInstance", type = "INSTANCE",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 200, y = 200, width = 600, height = 400 },
                        componentId = "comp-2",
                    },
                    new FigmaNode
                    {
                        id = "1:3", name = "LeafIconFrame", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 800, y = 100, width = 32, height = 32 },
                        // 无 fills / 无 children
                    },
                    new FigmaNode
                    {
                        id = "1:4", name = "PanelFrame", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 900, y = 100, width = 32, height = 32 },
                        // 有 SOLID fill → 视为面板，不 emit Image
                        fills = new[]
                        {
                            new FigmaPaint { type = "SOLID", visible = true, opacity = 1f, color = new FigmaColor { r = 1, g = 0, b = 0, a = 1 } }
                        }
                    },
                },
            };

            var ir = LayoutManifestWriter.Build(root, "TESTKEY", "P2WriterFixture", DateTime.UtcNow);

            // 找 4 个子节点
            IrNode FindByName(string n) => System.Array.Find(ir.Tree.Children, c => c.Name == n);

            var smallInst = FindByName("SmallInstance");
            var largeInst = FindByName("LargeInstance");
            var leafIcon = FindByName("LeafIconFrame");
            var panel = FindByName("PanelFrame");

            Assert.That(smallInst, Is.Not.Null, "P2 writer: SmallInstance 节点必须进 IR");
            Assert.That(smallInst.Image, Is.Not.Null.And.Not.Empty,
                "P2 writer: 小 INSTANCE (40x40) 必须 emit Image 字段（dock 图标典型形态）");
            Assert.That(smallInst.Image, Is.EqualTo("SmallInstance.png"),
                "P2 writer: Image 文件名必须基于 SafeName");

            Assert.That(largeInst, Is.Not.Null, "P2 writer: LargeInstance 节点必须进 IR");
            Assert.That(largeInst.Image, Is.Null,
                "P2 writer: 大 INSTANCE (600x400 > 256) 不应 emit Image（视为卡片不光栅化）");

            Assert.That(leafIcon, Is.Not.Null, "P2 writer: LeafIconFrame 节点必须进 IR");
            Assert.That(leafIcon.Image, Is.Not.Null,
                "P2 writer: 小 leaf-FRAME (32x32 无 fills / 无 TEXT 子) 必须 emit Image（图标容器形态）");

            Assert.That(panel, Is.Not.Null, "P2 writer: PanelFrame 节点必须进 IR");
            Assert.That(panel.Image, Is.Null,
                "P2 writer: 含 SOLID fill 的小 FRAME 不应 emit Image（视为面板渲染走 background-color）");
        }

        /// <summary>
        /// P3：ELLIPSE 节点带 strokes 时必须 emit border-color + border-width，让红圆环出来。
        /// 即使 IR.Style.StrokeWeight 为 null/0（Figma 缺字段或 JsonUtility 默认 0），
        /// builder 也要 fallback 到 1px 默认（不能让 strokes 链路被 strokeWeight 缺失整条卡死）。
        /// </summary>
        [Test]
        public void P3_EllipseStrokesAlwaysEmitBorderWidthFallback()
        {
            // 构造老板列出的 "60" 限速：ELLIPSE + 红色 stroke + strokeWeight 缺失 (null)
            var ir = new HmiLayoutIr
            {
                Source = new IrSource { FileKey = "K", NodeId = "0:1", FileName = "P3Fixture", PulledAtUtc = DateTime.UtcNow },
                Frame = new IrFrame { Name = "Pad", Width = 1920, Height = 1080 },
                Tree = new IrNode
                {
                    Id = "0:1", Name = "Pad", SafeName = "Pad", Type = "FRAME",
                    Rect = new IrRect { X = 0, Y = 0, W = 1920, H = 1080 },
                    Children = new[]
                    {
                        // ELLIPSE 红圆环 — strokeWeight 故意 null
                        new IrNode
                        {
                            Id = "1:1", Name = "SpeedRing", SafeName = "SpeedRing", Type = "ELLIPSE",
                            Rect = new IrRect { X = 100, Y = 100, W = 80, H = 80 },
                            Style = new IrStyle
                            {
                                Strokes = new[] { new IrPaint { Type = "SOLID", Color = "#FF0000FF" } },
                                // StrokeWeight intentionally not set (null) — JsonUtility 缺字段或 Figma 漏发场景
                            },
                        },
                        // 控制组：ELLIPSE 红圆环 + 显式 strokeWeight=4f
                        new IrNode
                        {
                            Id = "1:2", Name = "ExplicitRing", SafeName = "ExplicitRing", Type = "ELLIPSE",
                            Rect = new IrRect { X = 200, Y = 100, W = 80, H = 80 },
                            Style = new IrStyle
                            {
                                Strokes = new[] { new IrPaint { Type = "SOLID", Color = "#00FF00FF" } },
                                StrokeWeight = 4f,
                            },
                        },
                    }
                }
            };

            var (_, uss, tokens) = UxmlLayoutBuilder.BuildPreviewStrings(ir);

            // ─── 红圆环：strokeWeight 缺失也要 emit border-width: 1px fallback ───
            Assert.That(uss, Does.Match(@"\.hmi-ellipse-speed-ring\s*\{[^\}]*border-radius:\s*50%"),
                "P3: 红圆环必须 border-radius: 50%（ELLIPSE）");
            Assert.That(uss, Does.Match(@"\.hmi-ellipse-speed-ring\s*\{[^\}]*border-color:\s*var\(--color-auto-ff0000ff\)"),
                "P3: 红圆环必须 emit border-color 红色 token");
            Assert.That(uss, Does.Match(@"\.hmi-ellipse-speed-ring\s*\{[^\}]*border-width:\s*1px"),
                "P3: strokeWeight 缺失（null）时 builder 必须 fallback 到 border-width: 1px（防红环消失）");

            // ─── 控制组：显式 strokeWeight=4f 必须保留 ───
            Assert.That(uss, Does.Match(@"\.hmi-ellipse-explicit-ring\s*\{[^\}]*border-width:\s*4px"),
                "P3: 显式 StrokeWeight=4f 必须保留为 border-width: 4px");

            // tokens.uss 注册红色
            Assert.That(tokens, Does.Contain("--color-auto-ff0000ff"),
                "P3: 红色 stroke token 必须注册");
        }

        /// <summary>
        /// P4：卡片视觉 - cornerRadius 已支持（链路已有），effects DROP_SHADOW 在 TEXT 上 emit text-shadow，
        /// 在 FRAME/RECTANGLE 上 emit "做不到"注释（UI Toolkit 没 box-shadow，spec §5.4）。
        /// </summary>
        [Test]
        public void P4_CardVisualCornerRadiusAndEffectsExplicit()
        {
            var ir = new HmiLayoutIr
            {
                Source = new IrSource { FileKey = "K", NodeId = "0:1", FileName = "P4Fixture", PulledAtUtc = DateTime.UtcNow },
                Frame = new IrFrame { Name = "Pad", Width = 1920, Height = 1080 },
                Tree = new IrNode
                {
                    Id = "0:1", Name = "Pad", SafeName = "Pad", Type = "FRAME",
                    Rect = new IrRect { X = 0, Y = 0, W = 1920, H = 1080 },
                    Children = new[]
                    {
                        // 卡片：RECTANGLE w/ cornerRadius=20 + DROP_SHADOW（M0 不支持 box-shadow → 注释）
                        new IrNode
                        {
                            Id = "1:1", Name = "Card", SafeName = "Card", Type = "RECTANGLE",
                            Rect = new IrRect { X = 100, Y = 100, W = 400, H = 200 },
                            CornerRadiusUniform = 20,
                            Style = new IrStyle
                            {
                                Fills = new[] { new IrPaint { Type = "SOLID", Color = "#FFFFFFFF" } },
                                Effects = new[]
                                {
                                    new IrEffect
                                    {
                                        Type = "DROP_SHADOW",
                                        Offset = new IrVec2 { X = 0, Y = 4 },
                                        Radius = 12f,
                                        Color = "#0000003F",
                                    }
                                }
                            }
                        },
                        // 4 角不同圆角 — RECTANGLE
                        new IrNode
                        {
                            Id = "1:2", Name = "AsymCard", SafeName = "AsymCard", Type = "RECTANGLE",
                            Rect = new IrRect { X = 600, Y = 100, W = 300, H = 200 },
                            CornerRadiusPerCorner = new[] { 16, 8, 4, 0 }, // TL, TR, BR, BL
                            Style = new IrStyle
                            {
                                Fills = new[] { new IrPaint { Type = "SOLID", Color = "#FF0000FF" } }
                            }
                        },
                        // TEXT w/ DROP_SHADOW —— UI Toolkit 支持 text-shadow
                        new IrNode
                        {
                            Id = "1:3", Name = "ShadowedTitle", SafeName = "ShadowedTitle", Type = "TEXT",
                            Rect = new IrRect { X = 1000, Y = 100, W = 200, H = 40 },
                            Typography = new IrTypography { Characters = "Title", FontFamily = "Inter", FontSize = 24f },
                            Style = new IrStyle
                            {
                                Effects = new[]
                                {
                                    new IrEffect
                                    {
                                        Type = "DROP_SHADOW",
                                        Offset = new IrVec2 { X = 1, Y = 1 },
                                        Radius = 2f,
                                        Color = "#000000FF",
                                    }
                                }
                            }
                        },
                    }
                }
            };

            var (_, uss, _) = UxmlLayoutBuilder.BuildPreviewStrings(ir);

            // ─── P4-a 圆角统一 ───
            Assert.That(uss, Does.Match(@"\.hmi-rectangle-card\s*\{[^\}]*border-radius:\s*20px"),
                "P4: 卡片 cornerRadius=20 必须 emit border-radius: 20px");

            // ─── P4-b 4 角不同圆角 ───
            Assert.That(uss, Does.Match(@"\.hmi-rectangle-asym-card\s*\{[^\}]*border-top-left-radius:\s*16px"),
                "P4: 非对称圆角 TL=16 必须 emit");
            Assert.That(uss, Does.Match(@"\.hmi-rectangle-asym-card\s*\{[^\}]*border-top-right-radius:\s*8px"),
                "P4: 非对称圆角 TR=8 必须 emit");
            Assert.That(uss, Does.Match(@"\.hmi-rectangle-asym-card\s*\{[^\}]*border-bottom-right-radius:\s*4px"),
                "P4: 非对称圆角 BR=4 必须 emit");
            // BL=0 不发（只发非零角）
            Assert.That(uss, Does.Not.Match(@"\.hmi-rectangle-asym-card\s*\{[^\}]*border-bottom-left-radius:\s*0"),
                "P4: 0 圆角不应 emit（USS 默认 0）");

            // ─── P4-c TEXT DROP_SHADOW → text-shadow（UI Toolkit 支持） ───
            Assert.That(uss, Does.Match(@"\.hmi-text-shadowed-title\s*\{[^\}]*text-shadow:\s*1px\s+1px\s+2px\s+rgb"),
                "P4: TEXT DROP_SHADOW 必须 emit text-shadow（UI Toolkit 支持的唯一阴影路径）");

            // ─── P4-d 非 TEXT DROP_SHADOW → 显式注释说明做不到（spec §5.4） ───
            Assert.That(uss, Does.Match(@"\.hmi-rectangle-card\s*\{[^\}]*effect DROP_SHADOW on non-TEXT node:\s*UI Toolkit lacks box-shadow"),
                "P4: 非 TEXT 节点 DROP_SHADOW 必须 emit 注释指明 UI Toolkit 没 box-shadow（不静默丢失）");
        }

        /// <summary>
        /// 链路 3 正向验证：手动模拟 PNG 已落盘，builder 必须 emit `background-image: url(...)`。
        /// </summary>
        [Test]
        public void Link3_VectorNodeEmitsBackgroundImageUrlWhenPngExists()
        {
            // 真正落盘一个 PNG 到 layout images 目录，让 builder.ImagePngExists 返回 true
            string layoutDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "HmiL3_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string imagesDir = System.IO.Path.Combine(layoutDir, "images");
            System.IO.Directory.CreateDirectory(imagesDir);
            string pngPath = System.IO.Path.Combine(imagesDir, "CarIcon.png");
            // 写一个最小 PNG signature（不是合法 PNG，但 ImagePngExists 只查 File.Exists）
            System.IO.File.WriteAllBytes(pngPath, new byte[] { 0x89, 0x50, 0x4E, 0x47 });

            try
            {
                var ir = new HmiLayoutIr
                {
                    Source = new IrSource { FileKey = "K", NodeId = "0:1", FileName = "L3Pos", PulledAtUtc = DateTime.UtcNow },
                    Frame = new IrFrame { Name = "Pad", Width = 1920, Height = 1080 },
                    Tree = new IrNode
                    {
                        Id = "0:1", Name = "Pad", SafeName = "Pad", Type = "FRAME",
                        Rect = new IrRect { X = 0, Y = 0, W = 1920, H = 1080 },
                        Children = new[]
                        {
                            new IrNode
                            {
                                Id = "1:1", Name = "CarIcon", SafeName = "CarIcon", Type = "VECTOR",
                                Rect = new IrRect { X = 100, Y = 100, W = 40, H = 40 },
                                Image = "CarIcon.png",
                            }
                        }
                    }
                };

                // 传入实际 imagesDir（含真 PNG 文件），让 builder 走"PNG 存在"分支
                var (_, uss, _) = UxmlLayoutBuilder.BuildPreviewStrings(ir, imagesDir.Replace('\\', '/'));

                Assert.That(uss, Does.Match(@"\.hmi-vector-car-icon\s*\{[^\}]*background-image:\s*url\(""\./images/CarIcon\.png""\)"),
                    "链路 3：PNG 实际存在时必须 emit background-image: url(...)，不再走占位分支");
                Assert.That(uss, Does.Match(@"\.hmi-vector-car-icon\s*\{[^\}]*-unity-background-scale-mode:\s*scale-to-fit"),
                    "链路 3：VECTOR PNG 必须用 scale-to-fit 缩放模式（保形不变形）");
            }
            finally
            {
                try { System.IO.Directory.Delete(layoutDir, true); } catch { }
            }
        }
    }
}
