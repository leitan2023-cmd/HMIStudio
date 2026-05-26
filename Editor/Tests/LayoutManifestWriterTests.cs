using System;
using System.Collections.Generic;
using System.IO;
using HmiStudio.Data;
using HmiStudio.FigmaBridge;
using NUnit.Framework;
using UnityEngine;

namespace HmiStudio.Tests
{
    /// <summary>
    /// S4-02b · LayoutManifestWriter 单测。
    ///
    /// 覆盖（tasks.md S4-02b DoD）：
    /// - Sanitize 全分支：CamelCase / CJK fallback / emoji fallback / 首字符数字 / 空 / trim
    /// - DedupeSafeName：碰撞 _1/_2/_3，image stem 同步
    /// - 坐标归一化 "先减后 round"：ADR-001 D3 off-by-one 表格的 fixture
    /// - cornerRadius oneOf 三形态：uniform / per-corner / 两者都缺
    /// - 零尺寸节点丢弃：w==0 / h==0 分别触发
    /// - 非 pickable 类型跳过：TEXT / LINE
    /// - JSON 结构：$schema URL / pulledAt Z-后缀 / opacity "1.0" 格式 / children 缺省不发
    /// - End-to-end：Pad-shaped fixture → JSON 含所有关键字段
    /// </summary>
    public sealed class LayoutManifestWriterTests
    {
        // ──────────────────────────────────────────────────────
        // Sanitize · ADR-001 D6 步骤 1-4
        // ──────────────────────────────────────────────────────

        [TestCase("Weather card",   ExpectedResult = "WeatherCard")]
        [TestCase("Status bar",     ExpectedResult = "StatusBar")]
        [TestCase("dock-icon",      ExpectedResult = "DockIcon")]
        [TestCase("bottom_bar",     ExpectedResult = "BottomBar")]
        [TestCase("icons/home",     ExpectedResult = "IconsHome")]
        [TestCase("bg",             ExpectedResult = "Bg")]
        [TestCase("BG",             ExpectedResult = "Bg")]  // 全大写也要 CamelCase
        [TestCase("HMI pad",        ExpectedResult = "HmiPad")]
        public string Sanitize_CamelCase_ByDelimiter(string raw) =>
            LayoutManifestWriter.Sanitize(raw, "1:1");

        [TestCase("Weather card!",  ExpectedResult = "WeatherCard")]
        [TestCase("(icon)",         ExpectedResult = "Icon")]
        [TestCase("btn.primary",    ExpectedResult = "Btnprimary")] // '.' 不在分词符里，不 CamelCase
        public string Sanitize_StripNonAlnum(string raw) =>
            LayoutManifestWriter.Sanitize(raw, "1:1");

        // CJK + Latin 混合：CJK 剥除，Latin 词保留并 CamelCase
        // "已发布 v2" 步骤追踪：
        //   1 Trim           → "已发布 v2"
        //   2 CamelCase by ' ' → 分词 ["已发布", "v2"]，每词首字母大写其余小写 → "已发布V2"
        //   3 Strip non-alnum → "V2"（CJK 剥除）
        //   3.5 首字符 'V' 非数字，不加 N
        //   4 非空，不回退
        // 预期 "V2"（不是 "NV2" —— N 只在首字符是数字时加）
        [Test]
        public void Sanitize_CjkPlusLatin_StripsCjkKeepsLatin()
        {
            Assert.AreEqual("V2", LayoutManifestWriter.Sanitize("已发布 v2", "1:1"));
        }

        // CJK 全剥后空 → Node_<id> 回退
        [Test] public void Sanitize_AllCjk_FallsBackToNodeId() =>
            Assert.AreEqual("Node_1_10", LayoutManifestWriter.Sanitize("状态栏", "1:10"));

        [Test] public void Sanitize_MixedCjkSymbols_FallsBack() =>
            Assert.AreEqual("Node_2_5", LayoutManifestWriter.Sanitize("天气·卡片", "2:5"));

        [Test] public void Sanitize_EmojiOnly_FallsBack() =>
            Assert.AreEqual("Node_3_1", LayoutManifestWriter.Sanitize("🌤️", "3:1"));

        [Test] public void Sanitize_Null_FallsBack() =>
            Assert.AreEqual("Node_4_1", LayoutManifestWriter.Sanitize(null, "4:1"));

        [Test] public void Sanitize_Empty_FallsBack() =>
            Assert.AreEqual("Node_5_1", LayoutManifestWriter.Sanitize("", "5:1"));

        [Test] public void Sanitize_Whitespace_FallsBack() =>
            Assert.AreEqual("Node_6_1", LayoutManifestWriter.Sanitize("   \t  ", "6:1"));

        [Test] public void Sanitize_LeadingTrailingWhitespace_Trimmed() =>
            Assert.AreEqual("Card", LayoutManifestWriter.Sanitize("   card   ", "7:1"));

        [Test] public void Sanitize_LeadingDigit_PrefixesN() =>
            Assert.AreEqual("N123Card", LayoutManifestWriter.Sanitize("123 card", "8:1"));

        [Test] public void Sanitize_AllDigits_PrefixesN() =>
            Assert.AreEqual("N404", LayoutManifestWriter.Sanitize("404", "9:1"));

        [Test]
        public void Sanitize_NullIdFallback_Throws()
        {
            Assert.Throws<ArgumentException>(() => LayoutManifestWriter.Sanitize("x", null));
        }

        [Test]
        public void Sanitize_Result_MatchesSchemaPattern()
        {
            // schema pattern: ^[A-Za-z_][A-Za-z0-9_]*$
            // 验证边界几个输入都符合
            var cases = new[] { "Card", "Node_1_10", "N123Card", "V2", "WeatherCard" };
            foreach (var c in cases)
            {
                Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(c, "^[A-Za-z_][A-Za-z0-9_]*$"),
                    $"'{c}' 不符合 schema safeName.pattern");
            }
        }

        // ──────────────────────────────────────────────────────
        // DedupeSafeName · ADR-001 D6 步骤 5
        // ──────────────────────────────────────────────────────

        [Test]
        public void Dedupe_NoCollision_ReturnsOriginal()
        {
            var used = new HashSet<string> { "Bg", "StatusBar" };
            Assert.AreEqual("WeatherCard", LayoutManifestWriter.DedupeSafeName("WeatherCard", used));
        }

        [Test]
        public void Dedupe_OneCollision_ReturnsSuffix1()
        {
            var used = new HashSet<string> { "Card" };
            Assert.AreEqual("Card_1", LayoutManifestWriter.DedupeSafeName("Card", used));
        }

        [Test]
        public void Dedupe_SequentialCollisions_IncrementSuffix()
        {
            var used = new HashSet<string> { "Card", "Card_1", "Card_2" };
            Assert.AreEqual("Card_3", LayoutManifestWriter.DedupeSafeName("Card", used));
        }

        // ──────────────────────────────────────────────────────
        // RoundToInt · ADR-001 D3 · AwayFromZero
        // ──────────────────────────────────────────────────────

        [TestCase(0.5f,  ExpectedResult =  1)]
        [TestCase(-0.5f, ExpectedResult = -1)]
        [TestCase(1.4f,  ExpectedResult =  1)]
        [TestCase(1.6f,  ExpectedResult =  2)]
        [TestCase(2.5f,  ExpectedResult =  3)]   // away-from-zero，不是 banker's
        [TestCase(100.4f, ExpectedResult = 100)]
        [TestCase(120.6f, ExpectedResult = 121)]
        public int RoundToInt_AwayFromZero(float v) =>
            LayoutManifestWriter.RoundToInt(v);

        // ──────────────────────────────────────────────────────
        // Coord normalization · ADR-001 D3 off-by-one 表格
        // ──────────────────────────────────────────────────────

        [Test]
        public void Build_CoordNormalize_SubtractBeforeRound_AvoidsOffByOne()
        {
            // ADR-001 D3 表格：root.x=100.4, child.x=120.6
            // "先 round 后减"：100 + (121 - 100) = 21  ← 错
            // "先减后 round"：round(120.6 - 100.4) = round(20.2) = 20  ✓
            var root = new FigmaNode
            {
                id = "1:1",
                name = "Root",
                type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 100.4f, y = 200.6f, width = 800f, height = 600f },
                children = new[]
                {
                    new FigmaNode
                    {
                        id = "1:2",
                        name = "Child",
                        type = "RECTANGLE",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 120.6f, y = 200.6f, width = 50f, height = 50f },
                    }
                }
            };

            var ir = LayoutManifestWriter.Build(root, "KEY", "TestFile", DateTime.UtcNow);

            Assert.AreEqual(1, ir.Tree.Children.Length);
            Assert.AreEqual(20, ir.Tree.Children[0].Rect.X, "ADR-001 D3: 先减后 round 应得 20，不是 21");
            Assert.AreEqual(0,  ir.Tree.Children[0].Rect.Y, "y: round(200.6 - 200.6) = round(0) = 0");
        }

        [Test]
        public void Build_Root_PinnedToOrigin()
        {
            // 即使 root 不在 (0,0)，IR 根节点 rect 仍必须 (0,0,w,h)
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = -500f, y = 300f, width = 1920f, height = 1200f },
            };
            var ir = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow);
            Assert.AreEqual(0, ir.Tree.Rect.X);
            Assert.AreEqual(0, ir.Tree.Rect.Y);
            Assert.AreEqual(1920, ir.Tree.Rect.W);
            Assert.AreEqual(1200, ir.Tree.Rect.H);
        }

        [Test]
        public void Build_NegativeChildCoord_Allowed()
        {
            // 子节点越出父左上是合法的（ADR-001 D4）
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 100f, y = 100f, width = 500f, height = 500f },
                children = new[]
                {
                    new FigmaNode
                    {
                        id = "1:2", name = "Overflow", type = "RECTANGLE",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 80f, y = 100f, width = 50f, height = 50f },
                    }
                }
            };
            var ir = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow);
            Assert.AreEqual(-20, ir.Tree.Children[0].Rect.X);
        }

        // ──────────────────────────────────────────────────────
        // Zero-size node drop · ADR-001 D4
        // ──────────────────────────────────────────────────────

        [Test]
        public void Build_ZeroWidth_Dropped()
        {
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("丢弃零尺寸节点"));
            var root = MakeRootWith(new FigmaNode
            {
                id = "1:2", name = "Zero", type = "RECTANGLE",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 0f, height = 50f },
            });
            var ir = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow);
            Assert.IsNull(ir.Tree.Children, "零宽节点应被丢弃，children 为空");
        }

        [Test]
        public void Build_ZeroHeight_Dropped()
        {
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("丢弃零尺寸节点"));
            var root = MakeRootWith(new FigmaNode
            {
                id = "1:3", name = "Flat", type = "RECTANGLE",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 50f, height = 0f },
            });
            var ir = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow);
            Assert.IsNull(ir.Tree.Children);
        }

        [Test]
        public void Build_ZeroSizeRoot_Throws()
        {
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 0f, height = 0f },
            };
            Assert.Throws<ArgumentException>(() => LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow));
        }

        // ──────────────────────────────────────────────────────
        // 非 pickable 类型跳过
        // ──────────────────────────────────────────────────────

        [Test]
        public void Build_NonPickableTypes_Skipped()
        {
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 500f, height = 500f },
                children = new[]
                {
                    new FigmaNode { id = "1:2", name = "txt", type = "TEXT",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 20f } },
                    new FigmaNode { id = "1:3", name = "Keep", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f } },
                    new FigmaNode { id = "1:4", name = "line", type = "LINE",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 1f } },
                }
            };
            var ir = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow);
            Assert.IsNotNull(ir.Tree.Children);
            Assert.AreEqual(1, ir.Tree.Children.Length);
            Assert.AreEqual("Keep", ir.Tree.Children[0].SafeName);
        }

        // ──────────────────────────────────────────────────────
        // cornerRadius · oneOf 三形态
        // ──────────────────────────────────────────────────────

        [Test]
        public void Build_CornerRadius_UniformBranch()
        {
            var root = MakeRootWith(new FigmaNode
            {
                id = "1:2", name = "Card", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f },
                cornerRadius = 24,
            });
            var child = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow).Tree.Children[0];
            Assert.AreEqual(24, child.CornerRadiusUniform);
            Assert.IsNull(child.CornerRadiusPerCorner);
        }

        [Test]
        public void Build_CornerRadius_PerCornerBranch()
        {
            var root = MakeRootWith(new FigmaNode
            {
                id = "1:2", name = "Card", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f },
                cornerRadius = 0,
                rectangleCornerRadii = new[] { 8, 16, 24, 4 },
            });
            var child = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow).Tree.Children[0];
            Assert.IsNotNull(child.CornerRadiusPerCorner);
            Assert.AreEqual(new[] { 8, 16, 24, 4 }, child.CornerRadiusPerCorner);
            Assert.IsNull(child.CornerRadiusUniform, "per-corner 优先时 uniform 不应填");
        }

        [Test]
        public void Build_CornerRadius_PerCornerOverridesUniform()
        {
            // Figma 在 rectangleCornerRadii 非空时 cornerRadius 可能也有值；IR 以数组为准
            var root = MakeRootWith(new FigmaNode
            {
                id = "1:2", name = "Card", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f },
                cornerRadius = 24,
                rectangleCornerRadii = new[] { 8, 16, 24, 4 },
            });
            var child = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow).Tree.Children[0];
            Assert.IsNotNull(child.CornerRadiusPerCorner);
            Assert.IsNull(child.CornerRadiusUniform);
        }

        [Test]
        public void Build_CornerRadius_NoneEmitted()
        {
            var root = MakeRootWith(new FigmaNode
            {
                id = "1:2", name = "Card", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f },
                // 两个都不设
            });
            var child = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow).Tree.Children[0];
            Assert.IsNull(child.CornerRadiusUniform);
            Assert.IsNull(child.CornerRadiusPerCorner);
        }

        // ──────────────────────────────────────────────────────
        // Dedupe + image stem invariant
        // ──────────────────────────────────────────────────────

        [Test]
        public void Build_SameSiblingSafeName_Deduped_ImageStemTracks()
        {
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 500f, height = 500f },
                children = new[]
                {
                    new FigmaNode { id = "1:2", name = "card", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f } },
                    new FigmaNode { id = "1:3", name = "card", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f } },
                    new FigmaNode { id = "1:4", name = "card", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f } },
                }
            };
            var ir = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow);
            Assert.AreEqual("Card",   ir.Tree.Children[0].SafeName);
            Assert.AreEqual("Card.png",   ir.Tree.Children[0].Image);
            Assert.AreEqual("Card_1", ir.Tree.Children[1].SafeName);
            Assert.AreEqual("Card_1.png", ir.Tree.Children[1].Image, "image stem 必须随 safeName 同步");
            Assert.AreEqual("Card_2", ir.Tree.Children[2].SafeName);
            Assert.AreEqual("Card_2.png", ir.Tree.Children[2].Image);
        }

        // ──────────────────────────────────────────────────────
        // image 发射 · 仅 depth==1（regression guard · S4-02b post-freeze）
        // ──────────────────────────────────────────────────────

        [Test]
        public void Build_Image_OnlyEmittedAtDepth1()
        {
            // root (depth 0) → dock icon (depth 1, FRAME 容器) → icon (depth 2)
            // S3 的 PNG 拉取只拉 depth 1 的 "dock icon"，孙子 "icon" 的 PNG 磁盘上没有
            // 所以 writer 必须在 depth 2 不发 image，否则 Renderer 会踩空加载
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 500f, height = 500f },
                children = new[]
                {
                    new FigmaNode
                    {
                        id = "1:2", name = "dock icon", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 10f, y = 20f, width = 60f, height = 60f },
                        children = new[]
                        {
                            new FigmaNode
                            {
                                id = "1:3", name = "icon", type = "RECTANGLE",
                                absoluteBoundingBox = new FigmaBoundingBox { x = 18f, y = 28f, width = 44f, height = 44f },
                            },
                        },
                    },
                },
            };
            var ir = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow);

            // depth 0 (root) 不发 image
            Assert.IsNull(ir.Tree.Image, "root（depth 0）不应发 image");

            // depth 1 发 image
            var level1 = ir.Tree.Children[0];
            Assert.AreEqual("DockIcon.png", level1.Image, "depth 1 应发 image");

            // depth 2 不发 image
            Assert.IsNotNull(level1.Children, "孙子结构应保留");
            Assert.AreEqual(1, level1.Children.Length);
            Assert.IsNull(level1.Children[0].Image, "depth 2 不应发 image（磁盘上无对应 PNG）");
            // 但 safeName / rect / type 仍应填（结构保留）
            Assert.AreEqual("Icon", level1.Children[0].SafeName);
            Assert.AreEqual("RECTANGLE", level1.Children[0].Type);
        }

        [Test]
        public void ToJson_Depth2Node_OmitsImageKey()
        {
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 500f, height = 500f },
                children = new[]
                {
                    new FigmaNode
                    {
                        id = "1:2", name = "container", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f },
                        children = new[]
                        {
                            new FigmaNode
                            {
                                id = "1:3", name = "inner", type = "RECTANGLE",
                                absoluteBoundingBox = new FigmaBoundingBox { x = 10f, y = 10f, width = 50f, height = 50f },
                            },
                        },
                    },
                },
            };
            var json = LayoutManifestWriter.ToJson(LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow));

            // depth 1 的 container 有 image
            StringAssert.Contains("\"image\": \"Container.png\"", json);
            // depth 2 的 inner 不应出现 "Inner.png"
            Assert.IsFalse(json.Contains("Inner.png"), "depth 2 节点 JSON 里不应出现 image 键 / .png 引用");
            // 但 safeName "Inner" 应在 JSON 里（结构保留）
            StringAssert.Contains("\"safeName\": \"Inner\"", json);
        }

        // ──────────────────────────────────────────────────────
        // opacity formatting
        // ──────────────────────────────────────────────────────

        [TestCase(1.0f,  ExpectedResult = "1.0")]
        [TestCase(0.0f,  ExpectedResult = "0.0")]
        [TestCase(0.8f,  ExpectedResult = "0.8")]
        [TestCase(0.25f, ExpectedResult = "0.25")]
        [TestCase(0.333f, ExpectedResult = "0.333")]
        public string FormatOpacity_HasDecimalPoint(float v) =>
            LayoutManifestWriter.FormatOpacity(v);

        // ──────────────────────────────────────────────────────
        // pulledAt UTC Z-suffix
        // ──────────────────────────────────────────────────────

        [Test]
        public void FormatUtcZ_EndsWithZ()
        {
            var t = new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc);
            Assert.AreEqual("2026-04-22T14:32:07Z", LayoutManifestWriter.FormatUtcZ(t));
        }

        [Test]
        public void FormatUtcZ_UnspecifiedKind_TreatedAsUtc()
        {
            // 调用方应该传 Utc；如果没标 Kind 我们也不崩
            var t = new DateTime(2026, 4, 22, 14, 32, 7);
            Assert.IsTrue(LayoutManifestWriter.FormatUtcZ(t).EndsWith("Z"));
        }

        // ──────────────────────────────────────────────────────
        // ToJson · 结构级断言（非字节对齐）
        // ──────────────────────────────────────────────────────

        [Test]
        public void ToJson_ContainsSchemaUrl()
        {
            var ir = BuildMinimalIr();
            var json = LayoutManifestWriter.ToJson(ir);
            StringAssert.Contains("\"$schema\": \"https://hmi.workspace/schemas/hmi-layout.v1.json\"", json);
        }

        [Test]
        public void ToJson_PulledAt_EndsWithZ()
        {
            var ir = BuildMinimalIr();
            var json = LayoutManifestWriter.ToJson(ir);
            // 不精确匹配时间，只确保格式 Z 结尾
            Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(
                json, "\"pulledAt\": \"\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}Z\""),
                "pulledAt 必须是 ISO-8601 UTC + Z 字面量结尾");
        }

        [Test]
        public void ToJson_EmitsOpacityAndVisibleUnconditionally()
        {
            var ir = BuildMinimalIr();
            var json = LayoutManifestWriter.ToJson(ir);
            StringAssert.Contains("\"opacity\": 1.0", json);
            StringAssert.Contains("\"visible\": true", json);
        }

        [Test]
        public void ToJson_NoChildren_OmitsChildrenKey()
        {
            var ir = BuildMinimalIr(); // 无 children
            var json = LayoutManifestWriter.ToJson(ir);
            Assert.IsFalse(json.Contains("\"children\""), "无子节点时 children 键必须缺省，不发 []");
        }

        [Test]
        public void ToJson_NoImage_OmitsImageKey()
        {
            var ir = BuildMinimalIr(); // 根节点不挂 image
            var json = LayoutManifestWriter.ToJson(ir);
            // 根节点 tree 那段不应出现 "image"
            // 简单校验：整个 JSON 不含 ".png
            Assert.IsFalse(json.Contains(".png"), "根节点无 image 应省略");
        }

        [Test]
        public void ToJson_CjkNameInIr_PreservedInJson()
        {
            // name 原样保留，safeName 走 Sanitize
            var root = new FigmaNode
            {
                id = "1:1", name = "状态栏", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 1920f, height = 48f },
            };
            var ir = LayoutManifestWriter.Build(root, "K", "File", DateTime.UtcNow);
            var json = LayoutManifestWriter.ToJson(ir);
            StringAssert.Contains("\"name\": \"状态栏\"", json);
            StringAssert.Contains("\"safeName\": \"Node_1_1\"", json);
        }

        [Test]
        public void ToJson_StringEscaping_QuoteAndBackslash()
        {
            var root = new FigmaNode
            {
                id = "1:1", name = "has \"quote\" and \\ backslash", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f },
            };
            var ir = LayoutManifestWriter.Build(root, "K", "F", DateTime.UtcNow);
            var json = LayoutManifestWriter.ToJson(ir);
            StringAssert.Contains("has \\\"quote\\\" and \\\\ backslash", json);
        }

        // ──────────────────────────────────────────────────────
        // End-to-end · Pad-shaped fixture
        // ──────────────────────────────────────────────────────

        [Test]
        public void E2E_PadShapedFixture_ProducesExpectedJson()
        {
            // 对照 pad.example.json 的形状构造 FigmaNode 树，跑一遍 writer，
            // 验证输出的 JSON 在字段级别包含所有预期
            var root = new FigmaNode
            {
                id = "1:5", name = "Pad", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = -200f, y = 80f, width = 1920f, height = 1200f },
                children = new[]
                {
                    new FigmaNode { id = "1:6", name = "bg", type = "RECTANGLE",
                        absoluteBoundingBox = new FigmaBoundingBox { x = -200f, y = 80f, width = 1920f, height = 1200f } },
                    new FigmaNode { id = "1:10", name = "Status bar", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = -200f, y = 80f, width = 1920f, height = 48f } },
                    new FigmaNode { id = "1:12", name = "Weather card", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = -152f, y = 176f, width = 560f, height = 320f },
                        cornerRadius = 24 },
                    new FigmaNode { id = "1:22", name = "pagination", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 696f, y = 1136f, width = 128f, height = 24f },
                        opacity = 0.8f },
                }
            };

            var ir = LayoutManifestWriter.Build(root, "lw4VFD69FRLxZ0DblJkjpi", "HMI Pad Design (Community)",
                new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc));
            var json = LayoutManifestWriter.ToJson(ir);

            // Source 段
            StringAssert.Contains("\"fileKey\": \"lw4VFD69FRLxZ0DblJkjpi\"", json);
            StringAssert.Contains("\"nodeId\": \"1:5\"", json);
            StringAssert.Contains("\"fileName\": \"HMI Pad Design (Community)\"", json);
            StringAssert.Contains("\"pulledAt\": \"2026-04-22T14:32:07Z\"", json);

            // Frame 段
            StringAssert.Contains("\"name\": \"Pad\"", json);
            StringAssert.Contains("\"w\": 1920", json);
            StringAssert.Contains("\"h\": 1200", json);

            // Tree 段 - safeNames（CamelCase 转换）
            StringAssert.Contains("\"safeName\": \"Pad\"", json);
            StringAssert.Contains("\"safeName\": \"Bg\"", json);
            StringAssert.Contains("\"safeName\": \"StatusBar\"", json);
            StringAssert.Contains("\"safeName\": \"WeatherCard\"", json);
            StringAssert.Contains("\"safeName\": \"Pagination\"", json);

            // image 文件名 stem == safeName
            StringAssert.Contains("\"image\": \"Bg.png\"", json);
            StringAssert.Contains("\"image\": \"WeatherCard.png\"", json);

            // cornerRadius uniform 分支
            StringAssert.Contains("\"cornerRadius\": 24", json);

            // opacity 0.8 分支
            StringAssert.Contains("\"opacity\": 0.8", json);

            // 坐标归一化：WeatherCard abs.x=-152, root.x=-200 → IR x = -152-(-200) = 48
            StringAssert.Contains("\"x\": 48", json);
            // pagination abs.x=696, root.x=-200 → IR x = 896
            StringAssert.Contains("\"x\": 896", json);
        }

        [Test]
        public void E2E_WriteToFile_RoundTrip()
        {
            var ir = BuildMinimalIr();
            string tmp = Path.Combine(Path.GetTempPath(), $"hmi-layout-test-{Guid.NewGuid()}.json");
            try
            {
                LayoutManifestWriter.WriteToFile(ir, tmp);
                Assert.IsTrue(File.Exists(tmp));
                string content = File.ReadAllText(tmp);
                StringAssert.Contains("\"$schema\": \"https://hmi.workspace/schemas/hmi-layout.v1.json\"", content);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }

        [Test]
        public void E2E_WriteToFile_CreatesMissingDirectories()
        {
            var ir = BuildMinimalIr();
            string baseDir = Path.Combine(Path.GetTempPath(), $"hmi-writer-test-{Guid.NewGuid()}");
            string target = Path.Combine(baseDir, "nested", "deep", "hmi-layout.v1.json");
            try
            {
                LayoutManifestWriter.WriteToFile(ir, target);
                Assert.IsTrue(File.Exists(target));
            }
            finally
            {
                if (Directory.Exists(baseDir)) Directory.Delete(baseDir, recursive: true);
            }
        }

        // ──────────────────────────────────────────────────────
        // Build 参数校验
        // ──────────────────────────────────────────────────────

        [Test] public void Build_NullRoot_Throws() =>
            Assert.Throws<ArgumentNullException>(() =>
                LayoutManifestWriter.Build(null, "K", "F", DateTime.UtcNow));

        [Test] public void Build_EmptyFileKey_Throws() =>
            Assert.Throws<ArgumentException>(() =>
                LayoutManifestWriter.Build(MakeMinimalRoot(), "", "F", DateTime.UtcNow));

        [Test] public void Build_EmptyFileName_Throws() =>
            Assert.Throws<ArgumentException>(() =>
                LayoutManifestWriter.Build(MakeMinimalRoot(), "K", "", DateTime.UtcNow));

        // ──────────────────────────────────────────────────────
        // 测试辅助
        // ──────────────────────────────────────────────────────

        private static FigmaNode MakeMinimalRoot() => new FigmaNode
        {
            id = "1:1", name = "Root", type = "FRAME",
            absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f },
        };

        private static FigmaNode MakeRootWith(FigmaNode child) => new FigmaNode
        {
            id = "1:1", name = "Root", type = "FRAME",
            absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 500f, height = 500f },
            children = new[] { child }
        };

        private static HmiLayoutIr BuildMinimalIr() =>
            LayoutManifestWriter.Build(MakeMinimalRoot(), "KEY", "File",
                new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc));
    }
}
