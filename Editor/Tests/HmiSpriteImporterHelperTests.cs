using System;
using System.IO;
using System.Text.RegularExpressions;
using HmiStudio.FigmaBridge;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace HmiStudio.Tests
{
    /// <summary>
    /// S4-04 · HmiSpriteImporterHelper EditMode tests.
    ///
    /// 覆盖（tasks.md S4-04 DoD + pre-flight 补）：
    /// - Configure：6 项 TextureImporter settings 全部落地
    /// - Configure：幂等 —— 第一次 reimport N、第二次 reimport 0
    /// - Configure：oversize PNG 触发 Warning，但 settings 仍被正确配置（warn not fail）
    /// - Configure：不覆盖 maxTextureSize（保持 Tuanjie 默认 2048）
    /// - Configure：边界（空目录 / 不存在 / 参数校验）
    /// - TryReadPngDimensions：有效 PNG 读出真实尺寸；非 PNG / 损坏 / 不存在均返回 false（不抛）
    /// </summary>
    public sealed class HmiSpriteImporterHelperTests
    {
        string _tmpDir;

        [SetUp]
        public void SetUp()
        {
            // 每个 test case 独立临时目录，uuid 防冲突；若 test 中途崩残留，人工清理成本低
            var guid = Guid.NewGuid().ToString("N").Substring(0, 8);
            _tmpDir = $"Assets/TmpSpriteImporterTest_{guid}";
            Directory.CreateDirectory(_tmpDir);
            AssetDatabase.Refresh();
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_tmpDir) && AssetDatabase.IsValidFolder(_tmpDir))
                AssetDatabase.DeleteAsset(_tmpDir);
        }

        // ─────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────

        /// <summary>
        /// 写一张 <paramref name="w"/>×<paramref name="h"/> 的真 PNG 到 <paramref name="dir"/>/<paramref name="name"/>。
        /// 返回 Unity-relative path。
        /// </summary>
        static string WritePng(string dir, string name, int w, int h)
        {
            var path = $"{dir}/{name}";
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false);
            try
            {
                File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
            return path;
        }

        // ─────────────────────────────────────────────
        // DoD · 6 项 importer settings 全部落地
        // ─────────────────────────────────────────────

        [Test]
        public void Configure_AppliesAllTargetSettings()
        {
            var path = WritePng(_tmpDir, "a.png", 128, 128);
            AssetDatabase.Refresh();

            HmiSpriteImporterHelper.Configure(_tmpDir);

            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            Assert.IsNotNull(importer, "importer should not be null");
            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);

            Assert.AreEqual(TextureImporterType.Sprite, settings.textureType, "textureType");
            Assert.AreEqual((int)SpriteImportMode.Single, settings.spriteMode, "spriteMode");
            Assert.AreEqual(SpriteMeshType.FullRect, settings.spriteMeshType,
                "spriteMeshType 必须是 FullRect（Tight 会按 alpha 切多边形）");
            Assert.IsFalse(settings.mipmapEnabled, "mipmapEnabled");
            Assert.AreEqual(FilterMode.Bilinear, settings.filterMode, "filterMode");
            Assert.IsTrue(settings.alphaIsTransparency, "alphaIsTransparency");
        }

        // ─────────────────────────────────────────────
        // DoD · 幂等（"跳过已正确配置的文件"）
        // ─────────────────────────────────────────────

        [Test]
        public void Configure_IsIdempotent_SecondRunReportsZeroReimports()
        {
            WritePng(_tmpDir, "a.png", 64, 64);
            WritePng(_tmpDir, "b.png", 128, 128);
            WritePng(_tmpDir, "c.png", 32, 32);
            AssetDatabase.Refresh();

            int first = HmiSpriteImporterHelper.Configure(_tmpDir);
            int second = HmiSpriteImporterHelper.Configure(_tmpDir);

            Assert.AreEqual(3, first, "第一次跑应 reimport 全部 3 个 PNG");
            Assert.AreEqual(0, second, "第二次跑应 0 reimport（幂等）");
        }

        // ─────────────────────────────────────────────
        // Pre-flight · 源图 > 2048 触发 Warning（但仍完成配置）
        // ─────────────────────────────────────────────

        [Test]
        public void Configure_WarnsOnOversizePng_WidthExceeds()
        {
            var path = WritePng(_tmpDir, "wide.png", 4096, 64);
            AssetDatabase.Refresh();

            // LogAssert.Expect 必须在触发 log 的代码之前调用（Unity Test Runner 约定）
            LogAssert.Expect(LogType.Warning,
                new Regex(@"\[HmiSpriteImporterHelper\].*wide\.png.*4096.*64.*2048"));

            int reimported = HmiSpriteImporterHelper.Configure(_tmpDir);

            // Warning 归 warning，settings 必须仍被应用（warn not fail）
            Assert.AreEqual(1, reimported, "oversize PNG 应仍被 reimport");

            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            Assert.AreEqual(SpriteMeshType.FullRect, settings.spriteMeshType,
                "spriteMeshType 应仍被配成 FullRect（不因超尺寸 skip 配置）");
        }

        [Test]
        public void Configure_WarnsOnOversizePng_HeightExceeds()
        {
            WritePng(_tmpDir, "tall.png", 64, 4096);
            AssetDatabase.Refresh();

            LogAssert.Expect(LogType.Warning,
                new Regex(@"\[HmiSpriteImporterHelper\].*tall\.png.*64.*4096.*2048"));

            HmiSpriteImporterHelper.Configure(_tmpDir);
        }

        [Test]
        public void Configure_DoesNotWarnOnExactly2048()
        {
            // 边界：恰好 2048 不触发 warning（">"，不是 ">="）
            WritePng(_tmpDir, "edge.png", 2048, 2048);
            AssetDatabase.Refresh();

            // 这里没有 LogAssert.Expect —— 如果有意外 Warning，LogAssert.NoUnexpectedReceived 会在 teardown 失败
            HmiSpriteImporterHelper.Configure(_tmpDir);
        }

        [Test]
        public void Configure_DoesNotModifyMaxTextureSize_EvenOnOversize()
        {
            var path = WritePng(_tmpDir, "huge.png", 4096, 64);
            AssetDatabase.Refresh();

            LogAssert.Expect(LogType.Warning, new Regex(@"\[HmiSpriteImporterHelper\]"));

            HmiSpriteImporterHelper.Configure(_tmpDir);

            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            Assert.AreEqual(2048, importer.maxTextureSize,
                "helper 不应改 maxTextureSize（越权），保持 Tuanjie 默认 2048");
        }

        // ─────────────────────────────────────────────
        // Pre-flight · PNG header parser 独立单测
        // ─────────────────────────────────────────────

        [Test]
        public void TryReadPngDimensions_ReadsValidPng()
        {
            var path = WritePng(_tmpDir, "d.png", 123, 456);

            bool ok = HmiSpriteImporterHelper.TryReadPngDimensions(path, out int w, out int h);

            Assert.IsTrue(ok, "有效 PNG 应返回 true");
            Assert.AreEqual(123, w, "width");
            Assert.AreEqual(456, h, "height");
        }

        [Test]
        public void TryReadPngDimensions_ReadsLargePng()
        {
            var path = WritePng(_tmpDir, "big.png", 4096, 4096);

            bool ok = HmiSpriteImporterHelper.TryReadPngDimensions(path, out int w, out int h);

            Assert.IsTrue(ok);
            Assert.AreEqual(4096, w);
            Assert.AreEqual(4096, h);
        }

        [Test]
        public void TryReadPngDimensions_RejectsNonPngSilently()
        {
            var path = $"{_tmpDir}/not-a-png.bin";
            File.WriteAllBytes(path, new byte[] { 0x00, 0x01, 0x02, 0x03, 0xFF, 0xFE, 0xFD });

            bool ok = HmiSpriteImporterHelper.TryReadPngDimensions(path, out int w, out int h);

            Assert.IsFalse(ok, "非 PNG 应返回 false 而非抛异常");
            Assert.AreEqual(0, w);
            Assert.AreEqual(0, h);
        }

        [Test]
        public void TryReadPngDimensions_RejectsEmptyFile()
        {
            var path = $"{_tmpDir}/empty.png";
            File.WriteAllBytes(path, Array.Empty<byte>());

            bool ok = HmiSpriteImporterHelper.TryReadPngDimensions(path, out _, out _);

            Assert.IsFalse(ok);
        }

        [Test]
        public void TryReadPngDimensions_RejectsTruncatedFile()
        {
            // 只有 PNG 签名，没 IHDR 数据 —— 应该 false，不崩
            var path = $"{_tmpDir}/truncated.png";
            File.WriteAllBytes(path, new byte[]
            {
                0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A
                // 签名后立即 EOF
            });

            bool ok = HmiSpriteImporterHelper.TryReadPngDimensions(path, out _, out _);

            Assert.IsFalse(ok);
        }

        [Test]
        public void TryReadPngDimensions_ReturnsFalseForMissingFile()
        {
            bool ok = HmiSpriteImporterHelper.TryReadPngDimensions(
                $"{_tmpDir}/nonexistent.png", out int w, out int h);

            Assert.IsFalse(ok);
            Assert.AreEqual(0, w);
            Assert.AreEqual(0, h);
        }

        // ─────────────────────────────────────────────
        // 边界 · 空目录 / 不存在 / 参数校验
        // ─────────────────────────────────────────────

        [Test]
        public void Configure_EmptyFolder_ReturnsZero()
        {
            int reimported = HmiSpriteImporterHelper.Configure(_tmpDir);
            Assert.AreEqual(0, reimported);
        }

        [Test]
        public void Configure_NonExistentFolder_Throws()
        {
            Assert.Throws<DirectoryNotFoundException>(() =>
                HmiSpriteImporterHelper.Configure("Assets/DoesNotExist_ZYXW9876"));
        }

        [Test]
        public void Configure_NullOrEmptyFolder_Throws()
        {
            Assert.Throws<ArgumentException>(() => HmiSpriteImporterHelper.Configure(null));
            Assert.Throws<ArgumentException>(() => HmiSpriteImporterHelper.Configure(""));
            Assert.Throws<ArgumentException>(() => HmiSpriteImporterHelper.Configure("   "));
        }

        // ─────────────────────────────────────────────
        // 综合 · 混合场景：超尺寸 + 正常文件同目录
        // ─────────────────────────────────────────────

        [Test]
        public void Configure_MixedFolder_OnlyOversizeTriggersWarning()
        {
            WritePng(_tmpDir, "normal.png", 128, 128);
            WritePng(_tmpDir, "big.png", 3000, 100);
            AssetDatabase.Refresh();

            LogAssert.Expect(LogType.Warning,
                new Regex(@"\[HmiSpriteImporterHelper\].*big\.png.*3000.*100.*2048"));

            int reimported = HmiSpriteImporterHelper.Configure(_tmpDir);

            Assert.AreEqual(2, reimported, "两张 PNG 都应被 reimport");
            // normal.png 没 Warning —— 只有一条 Expect，多余 Warning 会在 teardown 失败
        }

        // ─────────────────────────────────────────────
        // Tuanjie quirk · npotScale first-run hygiene
        // ─────────────────────────────────────────────

        [Test]
        public void Configure_SilencesNpotScaleWarning_OnFirstRun()
        {
            // NPOT 尺寸（300×200 均非 2 的幂）才会触发 Unity 的 npotScale 校验路径。
            // 新建 PNG 默认 importer 为 Default + npotScale=ToNearest；
            // Configure 切到 Sprite 时若不显式把 npotScale 置 None，Unity 会吐：
            // "You cannot set npotScale to ToNearest for this texture type."
            // 这条 Warning 会污染 Sprint 4 "零新增 Warning" 基线。
            WritePng(_tmpDir, "npot.png", 300, 200);
            AssetDatabase.Refresh();

            // 没有 LogAssert.Expect —— 任何 Warning 都会在 teardown 的
            // LogAssert.NoUnexpectedReceived 里失败（Unity Test Runner 默认行为）
            int reimported = HmiSpriteImporterHelper.Configure(_tmpDir);

            Assert.AreEqual(1, reimported, "NPOT PNG 首次应被 reimport");
        }
    }
}
