using System;
using System.IO;
using HmiStudio.Data;
using HmiStudio.FigmaBridge;
using NUnit.Framework;

namespace HmiStudio.Tests
{
    /// <summary>
    /// S4-03b · LayoutManifestReader 单测。
    ///
    /// 覆盖（tasks.md S4-03b DoD · reader 侧）：
    /// - $schema const 严匹配（ADR-001 D8）
    /// - 必填字段缺失抛异常
    /// - oneOf cornerRadius int / int[] 都能解
    /// - image / children 可选字段
    /// - CJK 名字原样保留
    /// - writer → reader roundtrip（Pad-shaped 结构 E2E）
    /// </summary>
    public sealed class LayoutManifestReaderTests
    {
        // ──────────────────────────────────────────────────────
        // $schema 严匹配（ADR-001 D8）
        // ──────────────────────────────────────────────────────

        [Test]
        public void Read_SchemaUrlMismatch_Throws()
        {
            // 一个格式完全合法但 $schema 值错的 JSON
            string json = BuildMinimalValidJson()
                .Replace("https://hmi.workspace/schemas/hmi-layout.v1.json",
                         "https://hmi.workspace/schemas/hmi-layout.v2.json");
            var ex = Assert.Throws<InvalidDataException>(() => LayoutManifestReader.Read(json));
            StringAssert.Contains("$schema 不匹配", ex.Message);
            StringAssert.Contains("v2", ex.Message);
        }

        [Test]
        public void Read_SchemaMissing_Throws()
        {
            // 删掉 $schema 行
            string json = BuildMinimalValidJson();
            // 简单地替换掉那一行
            int schemaStart = json.IndexOf("\"$schema\"", StringComparison.Ordinal);
            int schemaEnd = json.IndexOf(',', schemaStart) + 1;
            string stripped = json.Remove(schemaStart, schemaEnd - schemaStart);

            var ex = Assert.Throws<InvalidDataException>(() => LayoutManifestReader.Read(stripped));
            StringAssert.Contains("$schema", ex.Message);
        }

        [Test]
        public void Read_SchemaCorrect_ReturnsIr()
        {
            var ir = LayoutManifestReader.Read(BuildMinimalValidJson());
            Assert.IsNotNull(ir);
            Assert.IsNotNull(ir.Source);
            Assert.IsNotNull(ir.Frame);
            Assert.IsNotNull(ir.Tree);
        }

        // ──────────────────────────────────────────────────────
        // 必填字段缺失
        // ──────────────────────────────────────────────────────

        [Test]
        public void Read_MissingSource_Throws()
        {
            string json = "{\n\"$schema\": \"" + HmiLayoutIr.SchemaUrl + "\",\n\"frame\": { \"name\": \"X\", \"size\": { \"w\": 100, \"h\": 100 } },\n\"tree\": {}\n}";
            var ex = Assert.Throws<InvalidDataException>(() => LayoutManifestReader.Read(json));
            StringAssert.Contains("source", ex.Message);
        }

        [Test]
        public void Read_NodeMissingSafeName_Throws()
        {
            // 手搓一份 JSON，让 tree 缺 safeName
            string json = @"{
  ""$schema"": """ + HmiLayoutIr.SchemaUrl + @""",
  ""source"": { ""figma"": { ""fileKey"": ""K"", ""nodeId"": ""1:1"", ""fileName"": ""F"", ""pulledAt"": ""2026-04-22T14:32:07Z"" } },
  ""frame"": { ""name"": ""X"", ""size"": { ""w"": 100, ""h"": 100 } },
  ""tree"": { ""id"": ""1:1"", ""name"": ""X"", ""type"": ""FRAME"", ""rect"": { ""x"": 0, ""y"": 0, ""w"": 100, ""h"": 100 }, ""style"": {} }
}";
            var ex = Assert.Throws<InvalidDataException>(() => LayoutManifestReader.Read(json));
            StringAssert.Contains("safeName", ex.Message);
        }

        [Test]
        public void Read_RectMissingField_Throws()
        {
            string json = @"{
  ""$schema"": """ + HmiLayoutIr.SchemaUrl + @""",
  ""source"": { ""figma"": { ""fileKey"": ""K"", ""nodeId"": ""1:1"", ""fileName"": ""F"", ""pulledAt"": ""2026-04-22T14:32:07Z"" } },
  ""frame"": { ""name"": ""X"", ""size"": { ""w"": 100, ""h"": 100 } },
  ""tree"": { ""id"": ""1:1"", ""name"": ""X"", ""safeName"": ""X"", ""type"": ""FRAME"", ""rect"": { ""x"": 0, ""y"": 0, ""w"": 100 }, ""style"": {} }
}";
            // rect 缺 h
            var ex = Assert.Throws<InvalidDataException>(() => LayoutManifestReader.Read(json));
            StringAssert.Contains("h", ex.Message);
        }

        // ──────────────────────────────────────────────────────
        // cornerRadius oneOf
        // ──────────────────────────────────────────────────────

        [Test]
        public void Read_CornerRadius_UniformInt()
        {
            var ir = RoundTripWriterReader(root =>
            {
                root.children = new[]
                {
                    MakeChild("1:2", "Card", cornerRadius: 24),
                };
            });
            Assert.AreEqual(24, ir.Tree.Children[0].CornerRadiusUniform);
            Assert.IsNull(ir.Tree.Children[0].CornerRadiusPerCorner);
        }

        [Test]
        public void Read_CornerRadius_PerCornerArray()
        {
            var ir = RoundTripWriterReader(root =>
            {
                root.children = new[]
                {
                    MakeChild("1:2", "Card", perCorner: new[] { 8, 16, 24, 4 }),
                };
            });
            Assert.IsNull(ir.Tree.Children[0].CornerRadiusUniform);
            Assert.AreEqual(new[] { 8, 16, 24, 4 }, ir.Tree.Children[0].CornerRadiusPerCorner);
        }

        [Test]
        public void Read_CornerRadius_Absent()
        {
            var ir = RoundTripWriterReader(root =>
            {
                root.children = new[] { MakeChild("1:2", "Card") };
            });
            Assert.IsNull(ir.Tree.Children[0].CornerRadiusUniform);
            Assert.IsNull(ir.Tree.Children[0].CornerRadiusPerCorner);
        }

        [Test]
        public void Read_CornerRadius_ArrayWrongLength_Throws()
        {
            // 手搓 cornerRadius 数组 3 元素
            string json = MakeNodeWithCornerRadiusJson("[8, 16, 24]");
            var ex = Assert.Throws<InvalidDataException>(() => LayoutManifestReader.Read(json));
            StringAssert.Contains("4 元素", ex.Message);
        }

        // ──────────────────────────────────────────────────────
        // image / children 可选
        // ──────────────────────────────────────────────────────

        [Test]
        public void Read_ImagePresent_Roundtrip()
        {
            var ir = RoundTripWriterReader(root =>
            {
                root.children = new[] { MakeChild("1:2", "Card") };
            });
            Assert.AreEqual("Card.png", ir.Tree.Children[0].Image);
        }

        [Test]
        public void Read_ImageAbsent_LeavesNull()
        {
            // root 自己不发 image（depth==0）
            var ir = LayoutManifestReader.Read(BuildMinimalValidJson());
            Assert.IsNull(ir.Tree.Image);
        }

        [Test]
        public void Read_ChildrenAbsent_LeavesNull()
        {
            var ir = LayoutManifestReader.Read(BuildMinimalValidJson());
            Assert.IsNull(ir.Tree.Children);
        }

        [Test]
        public void Read_ChildrenPresent_Roundtrip()
        {
            var ir = RoundTripWriterReader(root =>
            {
                root.children = new[]
                {
                    MakeChild("1:2", "A"),
                    MakeChild("1:3", "B"),
                    MakeChild("1:4", "C"),
                };
            });
            Assert.AreEqual(3, ir.Tree.Children.Length);
            Assert.AreEqual("A", ir.Tree.Children[0].SafeName);
            Assert.AreEqual("B", ir.Tree.Children[1].SafeName);
            Assert.AreEqual("C", ir.Tree.Children[2].SafeName);
        }

        // ──────────────────────────────────────────────────────
        // CJK 名字保留
        // ──────────────────────────────────────────────────────

        [Test]
        public void Read_CjkName_PreservedInIr()
        {
            var root = MakeMinimalRoot();
            root.name = "状态栏";
            var ir = RoundTripWriterReaderWith(root);
            Assert.AreEqual("状态栏", ir.Tree.Name);
            // safeName 走 Node_<id> fallback
            Assert.AreEqual("Node_1_1", ir.Tree.SafeName);
        }

        // ──────────────────────────────────────────────────────
        // pulledAt 严匹配 Z
        // ──────────────────────────────────────────────────────

        [Test]
        public void ParseUtcZ_ValidFormat_ReturnsUtc()
        {
            var t = LayoutManifestReader.ParseUtcZ("2026-04-22T14:32:07Z");
            Assert.AreEqual(DateTimeKind.Utc, t.Kind);
            Assert.AreEqual(new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc), t);
        }

        [Test]
        public void ParseUtcZ_MissingZ_Throws()
        {
            Assert.Throws<InvalidDataException>(() =>
                LayoutManifestReader.ParseUtcZ("2026-04-22T14:32:07"));
        }

        [Test]
        public void ParseUtcZ_WithOffset_Throws()
        {
            // "+08:00" 不以 Z 结尾
            Assert.Throws<InvalidDataException>(() =>
                LayoutManifestReader.ParseUtcZ("2026-04-22T14:32:07+08:00"));
        }

        // ──────────────────────────────────────────────────────
        // writer → reader E2E roundtrip
        // ──────────────────────────────────────────────────────

        [Test]
        public void E2E_WriterReader_Roundtrip_PadShaped()
        {
            var root = new FigmaNode
            {
                id = "1:5", name = "Pad", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = -200f, y = 80f, width = 1920f, height = 1200f },
                children = new[]
                {
                    new FigmaNode { id = "1:6", name = "bg", type = "RECTANGLE",
                        absoluteBoundingBox = new FigmaBoundingBox { x = -200f, y = 80f, width = 1920f, height = 1200f } },
                    new FigmaNode { id = "1:12", name = "Weather card", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = -152f, y = 176f, width = 560f, height = 320f },
                        cornerRadius = 24 },
                    new FigmaNode { id = "1:22", name = "pagination", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 696f, y = 1136f, width = 128f, height = 24f },
                        opacity = 0.8f },
                }
            };

            var pulledAt = new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc);
            var original = LayoutManifestWriter.Build(root, "KEY", "File", pulledAt);
            string json = LayoutManifestWriter.ToJson(original);
            var parsed = LayoutManifestReader.Read(json);

            // Source
            Assert.AreEqual("KEY", parsed.Source.FileKey);
            Assert.AreEqual("1:5", parsed.Source.NodeId);
            Assert.AreEqual("File", parsed.Source.FileName);
            Assert.AreEqual(pulledAt, parsed.Source.PulledAtUtc);

            // Frame
            Assert.AreEqual("Pad", parsed.Frame.Name);
            Assert.AreEqual(1920, parsed.Frame.Width);
            Assert.AreEqual(1200, parsed.Frame.Height);

            // Tree
            Assert.AreEqual("Pad", parsed.Tree.SafeName);
            Assert.AreEqual(0, parsed.Tree.Rect.X);
            Assert.AreEqual(0, parsed.Tree.Rect.Y);
            Assert.AreEqual(3, parsed.Tree.Children.Length);

            // Children 映射正确
            Assert.AreEqual("Bg", parsed.Tree.Children[0].SafeName);
            Assert.AreEqual("Bg.png", parsed.Tree.Children[0].Image);

            var weather = parsed.Tree.Children[1];
            Assert.AreEqual("WeatherCard", weather.SafeName);
            Assert.AreEqual(48, weather.Rect.X);
            Assert.AreEqual(96, weather.Rect.Y);
            Assert.AreEqual(24, weather.CornerRadiusUniform);

            var pag = parsed.Tree.Children[2];
            Assert.AreEqual("Pagination", pag.SafeName);
            Assert.AreEqual(0.8f, pag.Opacity, 1e-4f);
        }

        [Test]
        public void ReadFromFile_Roundtrip()
        {
            var original = LayoutManifestWriter.Build(
                MakeMinimalRoot(), "KEY", "File",
                new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc));
            string tmp = Path.Combine(Path.GetTempPath(), $"hmi-reader-test-{Guid.NewGuid()}.json");
            try
            {
                LayoutManifestWriter.WriteToFile(original, tmp);
                var parsed = LayoutManifestReader.ReadFromFile(tmp);
                Assert.AreEqual("File", parsed.Source.FileName);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }

        [Test]
        public void ReadFromFile_NotFound_Throws()
        {
            Assert.Throws<FileNotFoundException>(() =>
                LayoutManifestReader.ReadFromFile("/nonexistent/path/hmi-layout.v1.json"));
        }

        // ──────────────────────────────────────────────────────
        // 语法错误
        // ──────────────────────────────────────────────────────

        [Test]
        public void Read_MalformedJson_Throws()
        {
            Assert.Throws<FormatException>(() => LayoutManifestReader.Read("{ not-json"));
        }

        [Test]
        public void Read_EmptyString_Throws()
        {
            Assert.Throws<ArgumentException>(() => LayoutManifestReader.Read(""));
        }

        // ──────────────────────────────────────────────────────
        // 测试辅助
        // ──────────────────────────────────────────────────────

        private static FigmaNode MakeMinimalRoot() => new FigmaNode
        {
            id = "1:1", name = "Root", type = "FRAME",
            absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f },
        };

        private static FigmaNode MakeChild(string id, string name, int cornerRadius = 0, int[] perCorner = null)
        {
            return new FigmaNode
            {
                id = id, name = name, type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 100f, height = 100f },
                cornerRadius = cornerRadius,
                rectangleCornerRadii = perCorner,
            };
        }

        private static HmiLayoutIr RoundTripWriterReader(Action<FigmaNode> mutate)
        {
            var root = MakeMinimalRoot();
            root.absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 500f, height = 500f };
            mutate(root);
            return RoundTripWriterReaderWith(root);
        }

        private static HmiLayoutIr RoundTripWriterReaderWith(FigmaNode root)
        {
            var ir = LayoutManifestWriter.Build(root, "K", "F",
                new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc));
            string json = LayoutManifestWriter.ToJson(ir);
            return LayoutManifestReader.Read(json);
        }

        private static string BuildMinimalValidJson()
        {
            var ir = LayoutManifestWriter.Build(
                MakeMinimalRoot(), "K", "F",
                new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc));
            return LayoutManifestWriter.ToJson(ir);
        }

        /// <summary>造一份合法 IR，然后把 tree 的第一个 child 的 cornerRadius 替换成指定片段。</summary>
        private static string MakeNodeWithCornerRadiusJson(string cornerRadiusSnippet)
        {
            return @"{
  ""$schema"": """ + HmiLayoutIr.SchemaUrl + @""",
  ""source"": { ""figma"": { ""fileKey"": ""K"", ""nodeId"": ""1:1"", ""fileName"": ""F"", ""pulledAt"": ""2026-04-22T14:32:07Z"" } },
  ""frame"": { ""name"": ""X"", ""size"": { ""w"": 500, ""h"": 500 } },
  ""tree"": {
    ""id"": ""1:1"", ""name"": ""X"", ""safeName"": ""X"", ""type"": ""FRAME"",
    ""rect"": { ""x"": 0, ""y"": 0, ""w"": 500, ""h"": 500 },
    ""opacity"": 1.0, ""visible"": true, ""style"": {},
    ""children"": [
      {
        ""id"": ""1:2"", ""name"": ""A"", ""safeName"": ""A"", ""type"": ""FRAME"",
        ""rect"": { ""x"": 0, ""y"": 0, ""w"": 100, ""h"": 100 },
        ""opacity"": 1.0, ""visible"": true,
        ""cornerRadius"": " + cornerRadiusSnippet + @",
        ""style"": {}
      }
    ]
  }
}";
        }
    }
}
