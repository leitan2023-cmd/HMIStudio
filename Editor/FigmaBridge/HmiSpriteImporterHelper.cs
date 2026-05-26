using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// S4-04 · 批量把 <c>Assets/HMI_Import/Figma/**/*.png</c> 配成 UGUI 可直接消费的 Sprite。
    /// </summary>
    /// <remarks>
    /// <para>DoD（tasks.md S4-04）：6 项 TextureImporter 设置</para>
    /// <list type="bullet">
    /// <item><c>textureType = Sprite (2D and UI)</c></item>
    /// <item><c>spriteImportMode = Single</c></item>
    /// <item><c>spriteMeshType = FullRect</c>（关键：Tight 会按 alpha 切多边形，吃掉卡片透明 padding，视觉偏 px 级）</item>
    /// <item><c>mipmapEnabled = false</c></item>
    /// <item><c>filterMode = Bilinear</c></item>
    /// <item><c>alphaIsTransparency = true</c></item>
    /// </list>
    /// <para>
    /// API 注意：<c>spriteMeshType</c> 在 <see cref="TextureImporterSettings"/> 上，不在 <see cref="TextureImporter"/> 本身。
    /// 必须走 <c>ReadTextureSettings</c> → 改 → <c>SetTextureSettings</c> → <c>SaveAndReimport</c> 的 round-trip。
    /// Tuanjie 2022.3 完全保留此 API，无差异。
    /// </para>
    /// <para>
    /// 幂等性：已处于目标配置的文件被跳过，不触发 reimport。
    /// <c>Configure</c> 返回值 = 实际 reimport 过的文件数，便于测试 + log 观察。
    /// </para>
    /// <para>
    /// Pre-flight：源图任一维度 &gt; Tuanjie 默认 <c>maxTextureSize = 2048</c> 时 Log.Warning 提醒。
    /// 只告知，不 fail、不 skip、不改 <c>maxTextureSize</c>（越权）。让用户自决是否手工调整。
    /// 读 PNG 尺寸走 <see cref="System.IO"/>（PNG header），避开 Unity 的 texture load pipeline。
    /// </para>
    /// </remarks>
    public static class HmiSpriteImporterHelper
    {
        const int TuanjieDefaultMaxSize = 2048;

        // ════════════════════════════════════════════════════════════
        // 1 · Public API
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 批量配置 <paramref name="folder"/> 递归下的所有 PNG。
        /// </summary>
        /// <param name="folder">
        /// 支持两种：(a) Unity 相对路径（如 <c>"Assets/HMI_Import/Figma"</c>）；
        /// (b) 系统绝对路径。路径必须指向 <c>Assets/</c> 下的子目录。
        /// </param>
        /// <returns>实际 reimport 过的文件数（已配置的被跳过）。</returns>
        /// <exception cref="ArgumentException"><paramref name="folder"/> 为 null/空/仅空白</exception>
        /// <exception cref="DirectoryNotFoundException"><paramref name="folder"/> 不存在</exception>
        public static int Configure(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
                throw new ArgumentException("folder 不能为 null/空/仅空白", nameof(folder));
            if (!Directory.Exists(folder))
                throw new DirectoryNotFoundException(folder);

            var pngs = Directory.GetFiles(folder, "*.png", SearchOption.AllDirectories);
            if (pngs.Length == 0) return 0;

            // ── Pre-flight：源图过大警告（只告知，不 fail、不 skip、不改 maxTextureSize）
            EmitOversizeWarnings(pngs);

            // ── 批量 reimport，用 StartAssetEditing 聚合降低 Editor 开销
            int reimported = 0;
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var absPath in pngs)
                {
                    var unityPath = ToUnityAssetPath(absPath);
                    if (unityPath == null) continue;

                    var importer = AssetImporter.GetAtPath(unityPath) as TextureImporter;
                    if (importer == null) continue;

                    var settings = new TextureImporterSettings();
                    importer.ReadTextureSettings(settings);

                    if (IsAlreadyConfigured(settings)) continue;

                    ApplyTargetSettings(settings);
                    importer.SetTextureSettings(settings);
                    importer.SaveAndReimport();
                    reimported++;
                }
            }
            finally
            {
                // try/finally 是底线防御：StartAssetEditing 之后 exception 没 StopAssetEditing，
                // Editor 会卡在 "Import Asset" 模态框，只能重启工程。
                AssetDatabase.StopAssetEditing();
            }
            return reimported;
        }

        // ════════════════════════════════════════════════════════════
        // 2 · Pre-flight：PNG header 尺寸检查
        // ════════════════════════════════════════════════════════════

        static void EmitOversizeWarnings(string[] pngs)
        {
            foreach (var absPath in pngs)
            {
                if (!TryReadPngDimensions(absPath, out int w, out int h))
                    continue;

                if (w > TuanjieDefaultMaxSize || h > TuanjieDefaultMaxSize)
                {
                    Debug.LogWarning(
                        $"[HmiSpriteImporterHelper] {absPath} 源图尺寸 {w}×{h}，" +
                        $"大于 Tuanjie 默认 Max Size {TuanjieDefaultMaxSize}，将被压缩。" +
                        $"如需保留原始分辨率，手工在 Inspector 调整 Max Size。");
                }
            }
        }

        /// <summary>
        /// 从 PNG 文件头直接读 <c>width</c>/<c>height</c>，避开 Unity 的 texture load pipeline。
        /// </summary>
        /// <remarks>
        /// PNG 格式（RFC 2083）：
        /// <list type="bullet">
        /// <item>8-byte signature: <c>89 50 4E 47 0D 0A 1A 0A</c></item>
        /// <item>IHDR chunk: [4 bytes length=13][4 bytes "IHDR"][4 bytes width BE][4 bytes height BE]...</item>
        /// </list>
        /// 只需前 24 字节（8 签名 + 4 长度 + 4 类型 + 4 width + 4 height）就能拿到尺寸。
        /// 文件不是有效 PNG 时返回 <c>false</c>，不抛异常（文件损坏 / 空文件 / 非 PNG 格式都当"不是 PNG"处理）。
        /// </remarks>
        public static bool TryReadPngDimensions(string absPath, out int width, out int height)
        {
            width = 0;
            height = 0;
            try
            {
                using (var stream = File.OpenRead(absPath))
                using (var reader = new BinaryReader(stream))
                {
                    // PNG signature
                    var sig = reader.ReadBytes(8);
                    if (sig.Length < 8) return false;
                    if (sig[0] != 0x89 || sig[1] != 0x50 || sig[2] != 0x4E || sig[3] != 0x47 ||
                        sig[4] != 0x0D || sig[5] != 0x0A || sig[6] != 0x1A || sig[7] != 0x0A)
                        return false;

                    // IHDR chunk: length(4) + "IHDR"(4) + width(4, BE) + height(4, BE) + ...
                    reader.ReadBytes(4); // length，IHDR 固定 13，不校验（skip）
                    var type = reader.ReadBytes(4);
                    if (type.Length < 4 ||
                        type[0] != (byte)'I' || type[1] != (byte)'H' ||
                        type[2] != (byte)'D' || type[3] != (byte)'R')
                        return false;

                    var wBytes = reader.ReadBytes(4);
                    var hBytes = reader.ReadBytes(4);
                    if (wBytes.Length < 4 || hBytes.Length < 4) return false;

                    // PNG 用 big-endian uint32（实际最大 2^31-1，C# int 足够）
                    width  = (wBytes[0] << 24) | (wBytes[1] << 16) | (wBytes[2] << 8) | wBytes[3];
                    height = (hBytes[0] << 24) | (hBytes[1] << 16) | (hBytes[2] << 8) | hBytes[3];
                    return width > 0 && height > 0;
                }
            }
            catch
            {
                // 读文件异常（权限 / IO / 文件被锁）一律当"不是可读 PNG"处理
                return false;
            }
        }

        // ════════════════════════════════════════════════════════════
        // 3 · 幂等判定 + 目标配置
        // ════════════════════════════════════════════════════════════

        static bool IsAlreadyConfigured(TextureImporterSettings s) =>
            s.textureType == TextureImporterType.Sprite &&
            s.spriteMode == (int)SpriteImportMode.Single &&
            s.spriteMeshType == SpriteMeshType.FullRect &&
            s.mipmapEnabled == false &&
            s.filterMode == FilterMode.Bilinear &&
            s.alphaIsTransparency == true &&
            s.npotScale == TextureImporterNPOTScale.None;

        static void ApplyTargetSettings(TextureImporterSettings s)
        {
            s.textureType = TextureImporterType.Sprite;
            s.spriteMode = (int)SpriteImportMode.Single;
            s.spriteMeshType = SpriteMeshType.FullRect;
            s.mipmapEnabled = false;
            s.filterMode = FilterMode.Bilinear;
            s.alphaIsTransparency = true;
            // npotScale：防御性显式设 None。源 texture type = Default 时 npotScale 默认 ToNearest；
            // Sprite 模式不允许 ToNearest，若不显式改，Unity 会 reset 并吐 warning
            // "You cannot set npotScale to ToNearest for this texture type."
            // 首次 Configure 时此 warning 会污染 Sprint 4 "零新增 Warning" 基线。
            // 仅对 NPOT（非 2 的幂）贴图触发该校验路径，但显式设 None 是防御性对称，不挑贴图尺寸。
            s.npotScale = TextureImporterNPOTScale.None;
            // maxTextureSize：刻意不设，保持 Tuanjie 默认 2048。
            // helper 若帮用户决定分辨率是越权；Pre-flight warning 已提醒超尺寸。
        }

        // ════════════════════════════════════════════════════════════
        // 4 · 路径归一化
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 把任意路径（Unity 相对 / 系统绝对）归一化成 <see cref="AssetImporter.GetAtPath"/> 用的 <c>"Assets/..."</c> 形态。
        /// 路径不在 <c>Assets/</c> 下时返回 <c>null</c>。
        /// </summary>
        static string ToUnityAssetPath(string anyPath)
        {
            var full = Path.GetFullPath(anyPath).Replace('\\', '/');
            var assetsRoot = Path.GetFullPath("Assets").Replace('\\', '/');
            if (full == assetsRoot) return "Assets";
            if (full.StartsWith(assetsRoot + "/", StringComparison.Ordinal))
                return "Assets" + full.Substring(assetsRoot.Length);
            return null;
        }
    }
}
