using HmiStudio.Data;
using HmiStudio.FigmaBridge;
using NUnit.Framework;
using UnityEngine;

namespace HmiStudio.Tests
{
    /// <summary>
    /// S4-01 · FigmaNode DTO 反序列化 + IsPickable 单测。
    ///
    /// JsonUtility 对"JSON 缺 key"的行为：字段保留其默认值 / 字段初始化器。
    /// 这些测试把这条约定钉死 —— 如果 Tuanjie 2022.3 上 JsonUtility 行为偏离，
    /// 在 S4-01 就炸，而不是在 S4-02b writer 产出错误 IR 时才发现。
    /// </summary>
    public sealed class FigmaNodeDtoTests
    {
        // ──────────────────────────────────────────────────────
        // IsPickable — 7 种接受类型 + 若干拒绝路径
        // ──────────────────────────────────────────────────────

        [TestCase("FRAME")]
        [TestCase("RECTANGLE")]
        [TestCase("GROUP")]
        [TestCase("COMPONENT")]
        [TestCase("INSTANCE")]
        [TestCase("VECTOR")]              // S4-01 新增（S1 建议合入）
        [TestCase("BOOLEAN_OPERATION")]   // S4-01 新增（S1 建议合入）
        public void IsPickable_Accepts_AllSevenTypesFromIrSchema(string figmaType)
        {
            var node = new FigmaNode { id = "1:1", type = figmaType };
            Assert.IsTrue(FigmaNode.IsPickable(node), $"{figmaType} 应被 IR schema 接受");
        }

        [TestCase("TEXT")]                // 明确不进 IR（光栅化到父节点）
        [TestCase("LINE")]
        [TestCase("ELLIPSE")]
        [TestCase("POLYGON")]
        [TestCase("STAR")]
        [TestCase("SLICE")]
        public void IsPickable_Rejects_TypesOutsideV1Enum(string figmaType)
        {
            var node = new FigmaNode { id = "1:1", type = figmaType };
            Assert.IsFalse(FigmaNode.IsPickable(node), $"{figmaType} 不在 v1 IR Node.type.enum");
        }

        [Test]
        public void IsPickable_Rejects_Null()
        {
            Assert.IsFalse(FigmaNode.IsPickable(null));
        }

        [Test]
        public void IsPickable_Rejects_MissingId()
        {
            var node = new FigmaNode { id = null, type = "FRAME" };
            Assert.IsFalse(FigmaNode.IsPickable(node));
        }

        // ──────────────────────────────────────────────────────
        // Deserialization — Figma API 省略默认值时 DTO 必须给对值
        // ──────────────────────────────────────────────────────

        [Test]
        public void Deserialize_OmittedOpacity_DefaultsTo_One()
        {
            // Figma 在 opacity==1.0 时不发送此 key；field initializer 必须兜住
            const string json = @"{""id"":""1:1"",""name"":""n"",""type"":""FRAME""}";
            var node = JsonUtility.FromJson<FigmaNode>(json);
            Assert.IsNotNull(node);
            Assert.AreEqual(1f, node.opacity, 1e-6f,
                "opacity 缺席时必须默认 1.0，否则 writer 会把所有正常渲染节点写成 opacity=0");
        }

        [Test]
        public void Deserialize_ExplicitOpacity_Preserved()
        {
            const string json = @"{""id"":""1:1"",""name"":""n"",""type"":""FRAME"",""opacity"":0.6}";
            var node = JsonUtility.FromJson<FigmaNode>(json);
            Assert.AreEqual(0.6f, node.opacity, 1e-6f);
        }

        [Test]
        public void Deserialize_OmittedVisible_DefaultsTo_True()
        {
            // Figma 在 visible==true 时不发送此 key
            const string json = @"{""id"":""1:1"",""name"":""n"",""type"":""FRAME""}";
            var node = JsonUtility.FromJson<FigmaNode>(json);
            Assert.IsTrue(node.visible,
                "visible 缺席时必须默认 true，否则 writer 会把所有正常渲染节点标为不可见");
        }

        [Test]
        public void Deserialize_ExplicitVisibleFalse_Preserved()
        {
            const string json = @"{""id"":""1:1"",""name"":""n"",""type"":""FRAME"",""visible"":false}";
            var node = JsonUtility.FromJson<FigmaNode>(json);
            Assert.IsFalse(node.visible);
        }

        [Test]
        public void Deserialize_OmittedCornerRadius_IsZero()
        {
            const string json = @"{""id"":""1:1"",""name"":""n"",""type"":""FRAME""}";
            var node = JsonUtility.FromJson<FigmaNode>(json);
            Assert.AreEqual(0, node.cornerRadius);
            Assert.IsNull(node.rectangleCornerRadii);
        }

        [Test]
        public void Deserialize_UniformCornerRadius()
        {
            const string json = @"{""id"":""1:1"",""name"":""n"",""type"":""FRAME"",""cornerRadius"":24}";
            var node = JsonUtility.FromJson<FigmaNode>(json);
            Assert.AreEqual(24, node.cornerRadius);
            Assert.IsNull(node.rectangleCornerRadii);
        }

        [Test]
        public void Deserialize_PerCornerRadii_InClockwiseOrder()
        {
            // Figma 顺序：[TL, TR, BR, BL] 顺时针（ADR-001 D4 / schema cornerRadius desc）
            const string json = @"{""id"":""1:1"",""name"":""n"",""type"":""FRAME"",""rectangleCornerRadii"":[8,16,24,4]}";
            var node = JsonUtility.FromJson<FigmaNode>(json);
            Assert.IsNotNull(node.rectangleCornerRadii);
            Assert.AreEqual(4, node.rectangleCornerRadii.Length);
            Assert.AreEqual(new[] { 8, 16, 24, 4 }, node.rectangleCornerRadii);
        }

        [Test]
        public void Deserialize_AbsoluteBoundingBox()
        {
            const string json = @"{""id"":""1:1"",""name"":""n"",""type"":""FRAME"",""absoluteBoundingBox"":{""x"":100.4,""y"":200.6,""width"":560,""height"":320}}";
            var node = JsonUtility.FromJson<FigmaNode>(json);
            Assert.IsNotNull(node.absoluteBoundingBox);
            Assert.AreEqual(100.4f, node.absoluteBoundingBox.x, 1e-3f);
            Assert.AreEqual(200.6f, node.absoluteBoundingBox.y, 1e-3f);
            Assert.AreEqual(560f,   node.absoluteBoundingBox.width);
            Assert.AreEqual(320f,   node.absoluteBoundingBox.height);
        }

        [Test]
        public void Deserialize_OmittedBoundingBox_IsZeroDefaultInstance()
        {
            // Tuanjie 2022.3 JsonUtility 约定（实测 Editor 1.6.8, 2026-04-22）：
            // 对缺席的嵌套 [Serializable] class 字段，**总是自动实例化为默认构造的空对象**，
            // 不会留 null。这条测试把这一约定钉死 —— 初版写过 Assert.IsNull，炸了才意识到
            // 这是 Unity 的已知行为，不是 bug。不要改回 Assert.IsNull。
            //
            // 对 writer 的影响：Figma 对 DOCUMENT/CANVAS 类节点不返回 absoluteBoundingBox，
            // 但 DTO 反序列化后这些节点仍会有一个 FigmaBoundingBox(0,0,0,0)。writer 用
            // width==0 || height==0 作为"此节点无 bbox"的 sentinel —— 天然和 ADR-001 D4
            // 的"零尺寸节点丢弃 + Warning"规则合流（两者走同一分支，不是两套逻辑）。
            const string json = @"{""id"":""1:1"",""name"":""root"",""type"":""CANVAS""}";
            var node = JsonUtility.FromJson<FigmaNode>(json);
            Assert.IsNotNull(node.absoluteBoundingBox,
                "JsonUtility 对缺席嵌套类字段自动实例化，预期 absoluteBoundingBox != null");
            Assert.AreEqual(0f, node.absoluteBoundingBox.x);
            Assert.AreEqual(0f, node.absoluteBoundingBox.y);
            Assert.AreEqual(0f, node.absoluteBoundingBox.width);
            Assert.AreEqual(0f, node.absoluteBoundingBox.height);
        }

        // ──────────────────────────────────────────────────────
        // Full Pad-shaped fixture — 贴近真实 Figma 响应的综合场景
        // ──────────────────────────────────────────────────────

        [Test]
        public void Deserialize_PadShapedFixture_LoadsCleanly()
        {
            // Figma-API-accurate 合成 fixture（S4-01 阶段无真实捕获，用 schema 示例反向构造）。
            // S4-02b writer 首次跑通真实 Figma pull 后，可替换为 captured 真实响应做回归。
            const string json = @"{
              ""id"": ""1:5"",
              ""name"": ""Pad"",
              ""type"": ""FRAME"",
              ""absoluteBoundingBox"": { ""x"": -200.0, ""y"": 80.0, ""width"": 1920, ""height"": 1200 },
              ""children"": [
                {
                  ""id"": ""1:6"", ""name"": ""bg"", ""type"": ""RECTANGLE"",
                  ""absoluteBoundingBox"": { ""x"": -200.0, ""y"": 80.0, ""width"": 1920, ""height"": 1200 }
                },
                {
                  ""id"": ""1:12"", ""name"": ""Weather card"", ""type"": ""FRAME"",
                  ""absoluteBoundingBox"": { ""x"": -152.0, ""y"": 176.0, ""width"": 560, ""height"": 320 },
                  ""cornerRadius"": 24
                },
                {
                  ""id"": ""1:22"", ""name"": ""pagination"", ""type"": ""FRAME"",
                  ""absoluteBoundingBox"": { ""x"": 696.0, ""y"": 1136.0, ""width"": 128, ""height"": 24 },
                  ""opacity"": 0.8
                },
                {
                  ""id"": ""1:99"", ""name"": ""hidden annotation"", ""type"": ""RECTANGLE"",
                  ""absoluteBoundingBox"": { ""x"": 0, ""y"": 0, ""width"": 10, ""height"": 10 },
                  ""visible"": false
                }
              ]
            }";

            var root = JsonUtility.FromJson<FigmaNode>(json);
            Assert.IsNotNull(root);
            Assert.AreEqual("Pad", root.name);
            Assert.AreEqual(1920f, root.absoluteBoundingBox.width);
            Assert.AreEqual(4, root.children.Length);

            // bg: 全部默认
            var bg = root.children[0];
            Assert.AreEqual(1f, bg.opacity);
            Assert.IsTrue(bg.visible);
            Assert.AreEqual(0, bg.cornerRadius);

            // WeatherCard: 只有 cornerRadius
            var weather = root.children[1];
            Assert.AreEqual(24, weather.cornerRadius);
            Assert.AreEqual(1f, weather.opacity);
            Assert.IsTrue(weather.visible);

            // Pagination: 只有 opacity<1
            var pag = root.children[2];
            Assert.AreEqual(0.8f, pag.opacity, 1e-6f);
            Assert.IsTrue(pag.visible);
            Assert.AreEqual(0, pag.cornerRadius);

            // hidden: visible=false
            var hidden = root.children[3];
            Assert.IsFalse(hidden.visible);
            Assert.AreEqual(1f, hidden.opacity);
        }

        [Test]
        public void Deserialize_PadShapedFixture_AllChildrenPickable()
        {
            const string json = @"{
              ""id"": ""1:5"", ""name"": ""Pad"", ""type"": ""FRAME"",
              ""children"": [
                { ""id"": ""1:6"",  ""name"": ""bg"",     ""type"": ""RECTANGLE"" },
                { ""id"": ""1:12"", ""name"": ""card"",   ""type"": ""FRAME"" },
                { ""id"": ""1:18"", ""name"": ""icon"",   ""type"": ""VECTOR"" },
                { ""id"": ""1:20"", ""name"": ""bool"",   ""type"": ""BOOLEAN_OPERATION"" },
                { ""id"": ""1:22"", ""name"": ""label"",  ""type"": ""TEXT"" }
              ]
            }";

            var root = JsonUtility.FromJson<FigmaNode>(json);
            int pickable = 0;
            foreach (var c in root.children)
                if (FigmaNode.IsPickable(c)) pickable++;
            Assert.AreEqual(4, pickable, "TEXT 被剔除，其余 4 个都入 IR");
        }
    }
}
