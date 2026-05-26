using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// S4-05 · BUILD 卡"从 Layout 生成界面"入口的流水线封装。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 把 S4-03 reader + S4-04 sprite importer + S4-03b UguiLayoutBuilder 三个环节串成一个
    /// 可被 UI 一行调用的原子操作：
    /// <c>LayoutManifestReader.ReadFromFile → HmiSpriteImporterHelper.Configure → UguiLayoutBuilder.BuildPrefab</c>
    /// </para>
    /// <para>
    /// 分层动机：
    /// <list type="bullet">
    /// <item>UI 层（SceneBuilderView）只关心"点击按钮 → 选文件 → 成功或弹错 dialog"，不用感知三个 service</item>
    /// <item>Service 层抛裸异常（FileNotFound / FormatException / InvalidDataException / ArgumentException），
    /// 调用方决定如何呈现；UI 用 EditorUtility.DisplayDialog，测试直接用 Assert.Throws</item>
    /// <item>单测能以 service 为单位 E2E 验证，不被 UI Event Loop 拖累</item>
    /// </list>
    /// </para>
    /// <para>
    /// imageBaseDir 约定：layout.json 所在目录 == PNG 所在目录（writer 侧 S4-02b 的落盘不变量）。
    /// 这里不暴露 override 参数，与 writer 约定绑死。
    /// </para>
    /// <para>
    /// prefab 输出路径：<c>Assets/HMI_Layouts/{tree.safeName}.prefab</c>。
    /// 目录由 UguiLayoutBuilder 按需 EnsureAssetFolder（已验证，见 UguiLayoutBuilder:66-70）。
    /// </para>
    /// </remarks>
    public static class HmiLayoutBuildService
    {
        /// <summary>默认扫描根：Figma 拉取流水线的落盘约定目录。</summary>
        public const string DefaultScanRoot = "Assets/HMI_Import/Figma";

        /// <summary>layout IR 文件名约定（v2，PADR-014）。</summary>
        public const string LayoutFileName = "hmi-layout.v2.json";

        /// <summary>Prefab 落盘目录（Assets 相对）。</summary>
        public const string PrefabOutputDir = "Assets/HMI_Layouts";

        // ════════════════════════════════════════════════════════════
        // 1 · 主流水线
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// S4-06 · BUILD 流水线的返回值。<see cref="PrefabPath"/> + <see cref="PulledAtUtc"/>
        /// 是调用方（ImportView）写 <c>BuildArtifact.Ready</c> 需要的两个字段；
        /// 这里打包成不可变 struct 避免调用方另外再去读一次 IR。
        /// </summary>
        /// <remarks>
        /// 不用 tuple（<c>(string, DateTime)</c>）是因为未来可能在 Result 上加字段
        /// （比如 prefab 根节点的尺寸、构建耗时），加 field 不破坏二进制兼容；
        /// 换 tuple 元组会连锁改所有 caller。
        /// </remarks>
        public readonly struct Result
        {
            /// <summary>v1: UGUI Prefab 路径；v2: 兼容字段，与 UxmlPath 同源（保持 ImportView Ready 状态机字段）。</summary>
            public readonly string PrefabPath;

            /// <summary>IR 中记录的 Figma 拉取时间（UTC）。</summary>
            public readonly DateTime PulledAtUtc;

            /// <summary>v2 (PADR-014) · UXML 文件 AssetDatabase 相对路径。</summary>
            public readonly string UxmlPath;

            /// <summary>v2 (PADR-014) · 节点级 USS 文件路径。</summary>
            public readonly string UssPath;

            /// <summary>v2 (PADR-014) · 全局 token USS 文件路径。</summary>
            public readonly string TokensUssPath;

            public Result(string prefabPath, DateTime pulledAtUtc)
            {
                PrefabPath = prefabPath;
                PulledAtUtc = pulledAtUtc;
                UxmlPath = null;
                UssPath = null;
                TokensUssPath = null;
            }

            public Result(string uxmlPath, string ussPath, string tokensUssPath, DateTime pulledAtUtc)
            {
                // PADR-014：PrefabPath 兼容字段同步指向 UxmlPath，让旧 caller 仍能 LoadAssetAtPath 拿 VisualTreeAsset
                PrefabPath = uxmlPath;
                PulledAtUtc = pulledAtUtc;
                UxmlPath = uxmlPath;
                UssPath = ussPath;
                TokensUssPath = tokensUssPath;
            }
        }

        /// <summary>
        /// 按 layout JSON 文件构建 UGUI prefab，返回 prefab 路径 + IR 中的拉取时间戳。
        /// </summary>
        /// <param name="absoluteLayoutJsonPath">layout JSON 系统绝对路径（通常来自 EditorUtility.OpenFilePanel）。</param>
        /// <returns>
        /// <see cref="Result"/>：含 <c>PrefabPath</c>（可直接喂 <c>AssetDatabase.LoadAssetAtPath</c>）
        /// 和 <c>PulledAtUtc</c>（IR <c>source.pulledAt</c>，供 UI chip 展示）。
        /// </returns>
        /// <exception cref="ArgumentException">路径为 null/空白。</exception>
        /// <exception cref="FileNotFoundException">JSON 文件不存在。</exception>
        /// <exception cref="FormatException">JSON 语法错误（reader 透传）。</exception>
        /// <exception cref="InvalidDataException"><c>$schema</c> 不匹配或必填字段缺失（reader 透传）。</exception>
        /// <exception cref="DirectoryNotFoundException">layout 不在 <c>Assets/</c> 子树（imageBaseDir 无法定位）。</exception>
        /// <exception cref="IOException">底层 IO 失败（磁盘满 / 权限 / 文件锁等）。</exception>
        /// <exception cref="HmiLayoutBuildException">
        /// TD-S4-06-02 · S4-08 具名化：上述 6 条<b>已知失败集</b>之外的任何异常（典型
        /// <c>NullReferenceException</c> / <c>InvalidOperationException</c> / 断言失败 /
        /// 第三方库 cast 错误）被 service 统一包成本异常再抛，<c>InnerException</c> 保留原始堆栈。
        /// 调用方以具名 catch + <c>catch (HmiLayoutBuildException)</c> 两段处理。
        /// </exception>
        public static Result BuildFromLayoutFile(string absoluteLayoutJsonPath)
        {
            if (string.IsNullOrWhiteSpace(absoluteLayoutJsonPath))
                throw new ArgumentException("absoluteLayoutJsonPath 不能为 null/空/仅空白",
                    nameof(absoluteLayoutJsonPath));

            try
            {
                // ── (1) 读 IR（reader 自己 File.Exists + 抛）
                var ir = LayoutManifestReader.ReadFromFile(absoluteLayoutJsonPath);

                // ── (2) imageBaseDir = JSON 所在目录，转 Assets 相对
                var absDir = Path.GetDirectoryName(absoluteLayoutJsonPath);
                var imageBaseDir = ToAssetRelative(absDir);
                if (imageBaseDir == null)
                    throw new DirectoryNotFoundException(
                        $"layout JSON 不在 Assets/ 子树内，无法定位 imageBaseDir：{absoluteLayoutJsonPath}");

                // ── (3) 先 configure sprites（幂等；fallback / IMAGE fills 仍需 PNG → Sprite/Texture2D 路径）
                HmiSpriteImporterHelper.Configure(imageBaseDir);

                // ── (4) v2 主路径：IR → UXML+USS 输出（PADR-014）
                var buildResult = UxmlLayoutBuilder.Build(ir, imageBaseDir, PrefabOutputDir);

                return new Result(
                    uxmlPath: buildResult.UxmlPath,
                    ussPath: buildResult.UssPath,
                    tokensUssPath: buildResult.TokensUssPath,
                    pulledAtUtc: ir.Source.PulledAtUtc);
            }
            // ── TD-S4-06-02 · 具名透传已知失败集，调用方单独处理 ──
            catch (FileNotFoundException)        { throw; }
            catch (FormatException)               { throw; }
            catch (InvalidDataException)          { throw; }
            catch (ArgumentException)             { throw; }
            catch (DirectoryNotFoundException)    { throw; }
            catch (IOException)                   { throw; }
            catch (HmiLayoutBuildException)       { throw; } // 内层嵌套 service 调用（未来扩展）不重复包装
            // ── 兜底：未预期异常 → 包装 + inner 保留堆栈 ──
            catch (Exception ex)
            {
                throw new HmiLayoutBuildException(
                    $"BuildFromLayoutFile 意外失败：{ex.GetType().Name}：{ex.Message}（path: {absoluteLayoutJsonPath}）",
                    ex);
            }
        }

        // ════════════════════════════════════════════════════════════
        // 1b · S4-09 · 预扫缺图（离线 "Rebuild From IR" 入口用）
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// S4-09 · 在调用 <see cref="BuildFromLayoutFile"/> 之前遍历 IR 树，收集所有
        /// <see cref="IrNode.Image"/> 非空但在 AssetDatabase 里不存在的节点。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 分离 pre-scan 的动机（与 <see cref="UguiLayoutBuilder"/> 的 per-node LogWarning 互补）：
        /// <list type="bullet">
        /// <item>Rebuild 入口需要"一次性列出所有缺失"而不是等 builder 一条条打 warning；
        /// 用户看到第一条就放弃，剩下的图丢了也不知道。</item>
        /// <item>离线 entry 语义要"validate before mutate"：发现一批缺图后，用户可以选择
        /// Cancel，避免 prefab 落盘后再发现材质全黑。</item>
        /// <item>UguiLayoutBuilder 保持 scope-pure（只做"现有 sprite → Image 组件"的映射），
        /// 缺图策略集中在这里，避免两处都做相同遍历。</item>
        /// </list>
        /// </para>
        /// <para>
        /// 检测方法：<see cref="AssetDatabase.AssetPathToGUID(string)"/> 非空判定，对 textureType 不敏感，
        /// 语义是"文件是否在 AssetDatabase 里"，与 Configure 状态解耦。
        /// 历史坑（S4-08 全量测试暴露）：最初用 <c>LoadAssetAtPath&lt;Sprite&gt;</c> 判定，但该 API 对
        /// textureType 敏感——<see cref="HmiSpriteImporterHelper.Configure"/> 之前 PNG 是 Default 类型，
        /// 此 API 返回 null → 100% false-positive 报缺。生产路径 Rebuild → ReadFromFile
        /// → CollectMissingSprites → BuildFromLayoutFile(含 Configure)，Configure 在 CollectMissingSprites
        /// 之后执行，因此必须用"文件存在性"而非"已配置为 Sprite"作为缺图判据。
        /// </para>
        /// <para>
        /// 故意<b>不</b>合进 <see cref="BuildFromLayoutFile"/>：后者是 S4-05 Import 卡按钮的原语，
        /// 缺图在那边走 LogWarning 轨道（S3 拉图不齐常态，不阻 build）。
        /// Rebuild 离线 entry 侧自己决定是否要挡。
        /// </para>
        /// </remarks>
        /// <param name="ir">已 <see cref="LayoutManifestReader"/> 反序列化的 IR。</param>
        /// <param name="absoluteLayoutJsonPath">IR JSON 的系统绝对路径（与 <see cref="BuildFromLayoutFile"/> 入参同形态）。</param>
        /// <returns>缺失 sprite 的 AssetDatabase 相对路径列表。全都命中则返回空 list（不为 null）。</returns>
        /// <exception cref="ArgumentNullException">ir 为 null。</exception>
        /// <exception cref="DirectoryNotFoundException">JSON 不在 <c>Assets/</c> 子树内。</exception>
        public static List<string> CollectMissingSprites(HmiLayoutIr ir, string absoluteLayoutJsonPath)
        {
            if (ir == null) throw new ArgumentNullException(nameof(ir));
            if (string.IsNullOrWhiteSpace(absoluteLayoutJsonPath))
                throw new ArgumentException("absoluteLayoutJsonPath 不能为 null/空/仅空白",
                    nameof(absoluteLayoutJsonPath));

            var absDir = Path.GetDirectoryName(absoluteLayoutJsonPath);
            var imageBaseDir = ToAssetRelative(absDir);
            if (imageBaseDir == null)
                throw new DirectoryNotFoundException(
                    $"layout JSON 不在 Assets/ 子树内，无法定位 imageBaseDir：{absoluteLayoutJsonPath}");

            var missing = new List<string>();
            if (ir.Tree != null)
                WalkCollectMissing(ir.Tree, imageBaseDir, missing);
            return missing;
        }

        static void WalkCollectMissing(IrNode node, string imageBaseDir, List<string> missing)
        {
            if (node == null) return;
            if (!string.IsNullOrEmpty(node.Image))
            {
                // 与 UguiLayoutBuilder.TryLoadSprite 的拼接逻辑保持一致（'/' 分隔符，trim 尾斜杠）
                string assetPath = imageBaseDir.Replace('\\', '/').TrimEnd('/') + "/" + node.Image;
                // S4-08 修正：用 AssetPathToGUID 的存在性判定，对 textureType 不敏感。
                // LoadAssetAtPath<Sprite> 要求 textureType==Sprite，而 CollectMissingSprites
                // 在 Configure 之前运行，会 100% false-positive。详见方法 xmldoc。
                if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(assetPath)))
                    missing.Add(assetPath);
            }
            if (node.Children != null)
            {
                for (int i = 0; i < node.Children.Length; i++)
                    WalkCollectMissing(node.Children[i], imageBaseDir, missing);
            }
        }

        // ════════════════════════════════════════════════════════════
        // 2 · 扫描（UI "有没有 layout 可选" 的 disabled 判定用）
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 递归扫描 <paramref name="assetsRelativeRoot"/> 下所有 <c>hmi-layout.v1.json</c>，
        /// 返回系统绝对路径数组（喂 OpenFilePanel / BuildFromLayoutFile 不需要归一化）。
        /// 目录不存在返回空数组，不抛。
        /// </summary>
        /// <param name="assetsRelativeRoot">默认 <see cref="DefaultScanRoot"/>。</param>
        public static string[] FindLayoutJsons(string assetsRelativeRoot = DefaultScanRoot)
        {
            if (string.IsNullOrWhiteSpace(assetsRelativeRoot))
                assetsRelativeRoot = DefaultScanRoot;

            // Tuanjie/Unity 保证 "Assets" 目录存在；但子目录可能没拉过，静默处理
            if (!Directory.Exists(assetsRelativeRoot))
                return Array.Empty<string>();

            var hits = Directory.GetFiles(assetsRelativeRoot, LayoutFileName,
                SearchOption.AllDirectories);

            // Directory.GetFiles 返回的已是绝对/工程相对混合（Unity 下是工程相对），
            // 归一化到绝对路径便于后续 OpenFilePanel 往返
            var abs = new List<string>(hits.Length);
            for (int i = 0; i < hits.Length; i++)
                abs.Add(Path.GetFullPath(hits[i]).Replace('\\', '/'));
            return abs.ToArray();
        }

        /// <summary>
        /// 是否存在至少一份 layout JSON（UI 层判 Primary 按钮 enable 用的快捷判）。
        /// </summary>
        public static bool HasAnyLayout(string assetsRelativeRoot = DefaultScanRoot)
        {
            return FindLayoutJsons(assetsRelativeRoot).Length > 0;
        }

        // ════════════════════════════════════════════════════════════
        // 3 · 路径归一化
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 任意路径 → <c>"Assets/..."</c> 相对路径；若不在 Assets/ 下返回 null。
        /// </summary>
        /// <remarks>
        /// 与 HmiSpriteImporterHelper.ToUnityAssetPath 同语义；此处独立一份，
        /// 避免跨类耦合（两个 helper 可独立演进）。
        /// </remarks>
        static string ToAssetRelative(string anyPath)
        {
            if (string.IsNullOrEmpty(anyPath)) return null;
            var full = Path.GetFullPath(anyPath).Replace('\\', '/');
            var assetsRoot = Path.GetFullPath("Assets").Replace('\\', '/');
            if (full == assetsRoot) return "Assets";
            if (full.StartsWith(assetsRoot + "/", StringComparison.Ordinal))
                return "Assets" + full.Substring(assetsRoot.Length);
            return null;
        }
    }
}
