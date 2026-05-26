using System;
using System.IO;
using HmiStudio.Data;
using HmiStudio.FigmaBridge;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace HmiStudio.Tests
{
    /// <summary>
    /// S4-05 · HmiLayoutBuildService EditMode tests.
    ///
    /// 覆盖：
    /// - BuildFromLayoutFile：E2E 串 reader + sprite importer + UguiLayoutBuilder，产出 prefab
    /// - BuildFromLayoutFile：prefab 路径 = <c>Assets/HMI_Layouts/{safeName}.prefab</c>
    /// - BuildFromLayoutFile：layout JSON 坏（缺 $schema）→ reader 抛 InvalidDataException 透传
    /// - BuildFromLayoutFile：layout 不在 Assets/ 下 → DirectoryNotFoundException
    /// - BuildFromLayoutFile：参数边界（null/空白）
    /// - FindLayoutJsons：递归扫；非 layout 文件名忽略；目录不存在返回空
    /// - HasAnyLayout：布尔快捷判
    /// </summary>
    public sealed class HmiLayoutBuildServiceTests
    {
        string _tmpDir;                 // Assets 相对
        string _tmpDirAbsolute;         // 系统绝对
        string _layoutJsonAbs;          // 测试 layout JSON 的系统绝对路径

        [SetUp]
        public void SetUp()
        {
            var guid = Guid.NewGuid().ToString("N").Substring(0, 8);
            _tmpDir = $"Assets/TmpLayoutBuildSvc_{guid}";
            Directory.CreateDirectory(_tmpDir);
            _tmpDirAbsolute = Path.GetFullPath(_tmpDir).Replace('\\', '/');
            AssetDatabase.Refresh();
        }

        [TearDown]
        public void TearDown()
        {
            // 清 tmp 源目录
            if (!string.IsNullOrEmpty(_tmpDir) && AssetDatabase.IsValidFolder(_tmpDir))
                AssetDatabase.DeleteAsset(_tmpDir);

            // 清可能在 HMI_Layouts 下落盘的测试 prefab（按前缀 "Buildsvc"）
            // Sanitize 把 "BuildSvc..." 归一化成 "Buildsvc..." 首字母大写其余小写，
            // 故 TearDown 用 "Buildsvc*" 通配。人肉清理用 "*.prefab" 即可。
            if (AssetDatabase.IsValidFolder(HmiLayoutBuildService.PrefabOutputDir))
            {
                var stale = Directory.GetFiles(
                    HmiLayoutBuildService.PrefabOutputDir, "Buildsvc*.prefab");
                foreach (var p in stale)
                    AssetDatabase.DeleteAsset(p.Replace('\\', '/'));
            }
        }

        // ═══════════════════════════════════════════════════
        // Helpers
        // ═══════════════════════════════════════════════════

        /// <summary>写一张 w×h 的真 PNG 到给定 Unity 相对路径。</summary>
        static void WritePng(string unityPath, int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false);
            try { File.WriteAllBytes(unityPath, tex.EncodeToPNG()); }
            finally { UnityEngine.Object.DestroyImmediate(tex); }
        }

        /// <summary>
        /// 在 _tmpDir 下写一份可用的 hmi-layout.v1.json + 对应 PNG。
        /// 返回 JSON 绝对路径 + writer 实际生成的 <c>SafeName</c>（Sanitize 后的结果，与 prefab 路径一致）。
        /// </summary>
        (string jsonAbs, string safeName) WriteLayoutFixture(string nameRaw = "BuildSvcRoot")
        {
            var root = new FigmaNode
            {
                id = "1:1", name = nameRaw, type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox
                {
                    x = 0, y = 0, width = 320f, height = 200f,
                },
                children = Array.Empty<FigmaNode>(),
            };
            var ir = LayoutManifestWriter.Build(root, "FKEY", "FFile",
                new DateTime(2026, 4, 22, 0, 0, 0, DateTimeKind.Utc));

            var safeName = ir.Tree.SafeName;
            var jsonAbs = $"{_tmpDirAbsolute}/{HmiLayoutBuildService.LayoutFileName}";
            File.WriteAllText(jsonAbs, LayoutManifestWriter.ToJson(ir));

            // 与 safeName 对齐的 PNG：fixture 根节点无子，但 S3 会给 root 也写 PNG；
            // 这里落一份就能验证 sprite importer 串起来后配置真落到 PNG 上
            WritePng($"{_tmpDir}/{safeName}.png", 128, 128);
            AssetDatabase.Refresh();
            return (jsonAbs, safeName);
        }

        // ═══════════════════════════════════════════════════
        // 主流水线 · E2E
        // ═══════════════════════════════════════════════════

        [Test]
        public void BuildFromLayoutFile_E2E_ProducesPrefabAndImportsSprites()
        {
            var (jsonAbs, _) = WriteLayoutFixture("E2E");

            var result = HmiLayoutBuildService.BuildFromLayoutFile(jsonAbs);
            var prefabPath = result.PrefabPath;

            StringAssert.StartsWith(HmiLayoutBuildService.PrefabOutputDir + "/", prefabPath);
            StringAssert.EndsWith(".prefab", prefabPath);
            Assert.IsTrue(File.Exists(prefabPath),
                $"Prefab 应在 {prefabPath} 落盘（绝对路径 {Path.GetFullPath(prefabPath)}）");
            // S4-06 · Result.PulledAtUtc 应透传 WriteLayoutFixture 里 writer 入参的时间
            Assert.AreEqual(
                new DateTime(2026, 4, 22, 0, 0, 0, DateTimeKind.Utc),
                result.PulledAtUtc,
                "Result.PulledAtUtc 应透传 IR source.pulledAt");
            Assert.AreEqual(DateTimeKind.Utc, result.PulledAtUtc.Kind,
                "Result.PulledAtUtc 应是 UTC Kind");

            // 验证 sprite importer 串上了：临时目录的 PNG 应已配成 Sprite
            var pngPath = Directory.GetFiles(_tmpDir, "*.png")[0].Replace('\\', '/');
            var importer = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            Assert.IsNotNull(importer, "importer 应存在");
            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            Assert.AreEqual(TextureImporterType.Sprite, settings.textureType,
                "串 sprite importer 后 textureType 应为 Sprite");
            Assert.AreEqual(SpriteMeshType.FullRect, settings.spriteMeshType,
                "串 sprite importer 后 spriteMeshType 应为 FullRect");
        }

        [Test]
        public void BuildFromLayoutFile_PrefabPath_MatchesSafeName()
        {
            var (jsonAbs, safeName) = WriteLayoutFixture("PathMatch");

            var result = HmiLayoutBuildService.BuildFromLayoutFile(jsonAbs);

            // Sanitize 的归一化结果不由测试硬编码；以 writer 实际产出的 safeName 为准
            Assert.AreEqual(
                $"{HmiLayoutBuildService.PrefabOutputDir}/{safeName}.prefab",
                result.PrefabPath);
        }

        // ═══════════════════════════════════════════════════
        // 错误路径 · 透传 reader 异常
        // ═══════════════════════════════════════════════════

        [Test]
        public void BuildFromLayoutFile_BrokenJson_ThrowsInvalidData()
        {
            var jsonAbs = $"{_tmpDirAbsolute}/{HmiLayoutBuildService.LayoutFileName}";
            // 合法 JSON 但 $schema 不对，reader 抛 InvalidDataException
            File.WriteAllText(jsonAbs,
                "{\"$schema\":\"https://wrong/schema\",\"source\":{},\"frame\":{},\"tree\":{}}");

            Assert.Throws<InvalidDataException>(() =>
                HmiLayoutBuildService.BuildFromLayoutFile(jsonAbs));
        }

        [Test]
        public void BuildFromLayoutFile_MissingFile_ThrowsFileNotFound()
        {
            Assert.Throws<FileNotFoundException>(() =>
                HmiLayoutBuildService.BuildFromLayoutFile(
                    $"{_tmpDirAbsolute}/does-not-exist.json"));
        }

        [Test]
        public void BuildFromLayoutFile_NullOrEmptyPath_ThrowsArgument()
        {
            Assert.Throws<ArgumentException>(() =>
                HmiLayoutBuildService.BuildFromLayoutFile(null));
            Assert.Throws<ArgumentException>(() =>
                HmiLayoutBuildService.BuildFromLayoutFile(""));
            Assert.Throws<ArgumentException>(() =>
                HmiLayoutBuildService.BuildFromLayoutFile("   "));
        }

        [Test]
        public void BuildFromLayoutFile_OutsideAssets_ThrowsDirectoryNotFound()
        {
            // 在系统 temp 下造一份 layout，不在 Assets/ 子树
            var outside = Path.Combine(
                Path.GetTempPath(),
                $"outside_assets_{Guid.NewGuid():N}");
            Directory.CreateDirectory(outside);
            try
            {
                var ir = LayoutManifestWriter.Build(
                    new FigmaNode
                    {
                        id = "1:1", name = "Outside", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox
                        { x = 0, y = 0, width = 100f, height = 100f },
                    },
                    "K", "F",
                    new DateTime(2026, 4, 22, 0, 0, 0, DateTimeKind.Utc));
                var json = Path.Combine(outside, HmiLayoutBuildService.LayoutFileName);
                File.WriteAllText(json, LayoutManifestWriter.ToJson(ir));

                Assert.Throws<DirectoryNotFoundException>(() =>
                    HmiLayoutBuildService.BuildFromLayoutFile(json));
            }
            finally
            {
                if (Directory.Exists(outside))
                    Directory.Delete(outside, recursive: true);
            }
        }

        // ═══════════════════════════════════════════════════
        // TD-S4-06-02 service-level wrap 的 E2E 测试缺位 · 见 TD-S4-08-02
        // ctor 契约测试在 HmiLayoutBuildExceptionTests.cs
        // ═══════════════════════════════════════════════════

        // ═══════════════════════════════════════════════════
        // FindLayoutJsons / HasAnyLayout
        // ═══════════════════════════════════════════════════

        [Test]
        public void FindLayoutJsons_FindsInTmpRoot()
        {
            WriteLayoutFixture("Find1");

            var hits = HmiLayoutBuildService.FindLayoutJsons(_tmpDir);

            Assert.AreEqual(1, hits.Length, $"应找到 1 份 layout（实际：{hits.Length}）");
            StringAssert.EndsWith(HmiLayoutBuildService.LayoutFileName, hits[0]);
        }

        [Test]
        public void FindLayoutJsons_SkipsOtherJsonFiles()
        {
            WriteLayoutFixture("MixedJson");
            // 写一个同目录的非 layout JSON：应被 filename 过滤掉
            File.WriteAllText($"{_tmpDir}/some-other.json", "{}");
            AssetDatabase.Refresh();

            var hits = HmiLayoutBuildService.FindLayoutJsons(_tmpDir);

            Assert.AreEqual(1, hits.Length, "非 hmi-layout.v1.json 的 JSON 应被 filename 过滤");
        }

        [Test]
        public void FindLayoutJsons_MissingRoot_ReturnsEmpty()
        {
            var hits = HmiLayoutBuildService.FindLayoutJsons(
                "Assets/DoesNotExist_QWERTY9");
            Assert.AreEqual(0, hits.Length);
        }

        [Test]
        public void HasAnyLayout_TrueAfterWrite_FalseAfterTearDown()
        {
            Assert.IsFalse(HmiLayoutBuildService.HasAnyLayout(_tmpDir),
                "空目录应 false");

            WriteLayoutFixture("HasAny");

            Assert.IsTrue(HmiLayoutBuildService.HasAnyLayout(_tmpDir),
                "写入 layout 后应 true");
        }

        // ═══════════════════════════════════════════════════
        // S4-09 · CollectMissingSprites pre-scan
        // ═══════════════════════════════════════════════════

        /// <summary>
        /// 手造一棵 IR：root (image=null) → 两个 depth==1 child 都带 image。
        /// 让 pre-scan 有真实"有 image 字段需要命中"的节点。
        /// </summary>
        (string jsonAbs, HmiLayoutIr ir, string[] childImageNames) WriteMixedImageFixture()
        {
            var ir = new HmiLayoutIr
            {
                Source = new IrSource
                {
                    FileKey = "FK", NodeId = "1:1", FileName = "FF",
                    PulledAtUtc = new DateTime(2026, 4, 22, 0, 0, 0, DateTimeKind.Utc),
                },
                Frame = new IrFrame { Name = "Frame", Width = 320, Height = 200 },
                Tree = new IrNode
                {
                    Id = "1:1", Name = "Root", SafeName = "MissingScanRoot", Type = "FRAME",
                    Rect = new IrRect { X = 0, Y = 0, W = 320, H = 200 },
                    Children = new[]
                    {
                        new IrNode
                        {
                            Id = "1:2", Name = "Present", SafeName = "PresentImg", Type = "RECTANGLE",
                            Rect = new IrRect { X = 0, Y = 0, W = 100, H = 100 },
                            Image = "PresentImg.png",
                        },
                        new IrNode
                        {
                            Id = "1:3", Name = "Missing", SafeName = "MissingImg", Type = "RECTANGLE",
                            Rect = new IrRect { X = 100, Y = 0, W = 100, H = 100 },
                            Image = "MissingImg.png",
                        },
                    },
                },
            };

            // 只把 PresentImg.png 真落盘；MissingImg.png 故意不写
            WritePng($"{_tmpDir}/PresentImg.png", 64, 64);
            var jsonAbs = $"{_tmpDirAbsolute}/{HmiLayoutBuildService.LayoutFileName}";
            File.WriteAllText(jsonAbs, LayoutManifestWriter.ToJson(ir));
            AssetDatabase.Refresh();

            return (jsonAbs, ir, new[] { "PresentImg.png", "MissingImg.png" });
        }

        [Test]
        public void CollectMissingSprites_AllPresent_ReturnsEmpty()
        {
            var (jsonAbs, ir, _) = WriteMixedImageFixture();
            // 再落一张 MissingImg.png，让两张都命中
            WritePng($"{_tmpDir}/MissingImg.png", 64, 64);
            AssetDatabase.Refresh();

            var missing = HmiLayoutBuildService.CollectMissingSprites(ir, jsonAbs);

            Assert.AreEqual(0, missing.Count, "两张都落盘时应无缺失");
        }

        [Test]
        public void CollectMissingSprites_SomeMissing_ListsAllMissing()
        {
            var (jsonAbs, ir, _) = WriteMixedImageFixture();

            var missing = HmiLayoutBuildService.CollectMissingSprites(ir, jsonAbs);

            Assert.AreEqual(1, missing.Count, "MissingImg.png 应被列出");
            StringAssert.EndsWith("/MissingImg.png", missing[0]);
            StringAssert.StartsWith("Assets/", missing[0]);
        }

        [Test]
        public void CollectMissingSprites_NoImageAnywhere_ReturnsEmpty()
        {
            // fixture: root-only, 无 Image 字段 → 预扫无目标
            var (jsonAbs, _) = WriteLayoutFixture("NoImg");
            var ir = LayoutManifestReader.ReadFromFile(jsonAbs);

            var missing = HmiLayoutBuildService.CollectMissingSprites(ir, jsonAbs);

            Assert.AreEqual(0, missing.Count, "IR 无 image 字段时应无缺失");
        }

        [Test]
        public void CollectMissingSprites_NullIr_ThrowsArgumentNull()
        {
            Assert.Throws<ArgumentNullException>(() =>
                HmiLayoutBuildService.CollectMissingSprites(null, "x.json"));
        }

        [Test]
        public void CollectMissingSprites_OutsideAssets_ThrowsDirectoryNotFound()
        {
            var (_, ir, _) = WriteMixedImageFixture();
            var outside = Path.Combine(Path.GetTempPath(), "outside.json");

            Assert.Throws<DirectoryNotFoundException>(() =>
                HmiLayoutBuildService.CollectMissingSprites(ir, outside));
        }
    }
}
