using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// S4-09 · "HMI / Rebuild Layout From IR…" 离线 MenuItem 入口。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 设计动机（与 S4-05 Import 卡 "从 Layout 生成界面" 按钮的区别）：
    /// <list type="bullet">
    /// <item>S4-05 按钮是 Import 卡的一级流水线步骤，走 <see cref="Data.WorkspaceState.BuildArtifact"/>
    /// 六态状态机，面向<b>正常流水线</b>用户。</item>
    /// <item>S4-09 MenuItem 是<b>离线救援 / 调试 / CI</b> 入口：IR JSON 已经在磁盘上（不管是 S3 拉的
    /// 还是手改的），用户想再 render 一次；不经过 BuildArtifact 状态机，不碰 FigmaClient / PAT / 网络。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 离线性契约（S4-09 DoD · 可 grep 验证）：
    /// <list type="number">
    /// <item>本文件不引用 <c>FigmaClient</c> / <c>HmiUserSettings</c> / PAT / <c>UnityWebRequest</c> / HTTP /
    /// 任何网络栈。grep 如果出现说明破坏了离线合同。</item>
    /// <item>唯一走的 service：<see cref="LayoutManifestReader"/> (纯 IO) +
    /// <see cref="HmiLayoutBuildService"/> (IR → prefab) + <see cref="AssetDatabase"/> (本地资源)。</item>
    /// <item>冒烟方式：清掉 EditorPrefs PAT key + 断网运行此 MenuItem，应 100% 跑通。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 覆盖 prefab 防呆：<see cref="Application.isBatchMode"/> 为 true（CI）时跳过所有对话框，
    /// 自动覆盖并打 <see cref="Debug.Log"/>。GUI 模式下弹 <see cref="EditorUtility.DisplayDialog"/>
    /// 询问用户。
    /// </para>
    /// <para>
    /// 缺图聚合：调 <see cref="HmiLayoutBuildService.CollectMissingSprites"/> 一次性收集所有
    /// <c>image</c> 字段对不上 <see cref="AssetDatabase.LoadAssetAtPath{T}"/> 的节点，用户看到全部缺失，
    /// 而不是等 <see cref="UguiLayoutBuilder"/> 一条条 <c>LogWarning</c>（后者只记日志不阻塞）。
    /// </para>
    /// </remarks>
    public static class RebuildLayoutFromIrCommand
    {
        // MenuItem 文案按 Unity 菜单分层约定：优先级省略走默认排序
        // （现有 HMI Studio 菜单项均不设 priority，保持一致）
        const string MenuPath = "Window/HMI Studio/Rebuild Layout From IR\u2026";

        /// <summary>
        /// MenuItem 入口。执行路径：file picker → 读 IR → 预扫缺图 → 覆盖防呆 → 构建 → 选中 prefab。
        /// 所有失败路径 catch 到具体异常后弹 dialog + Console 打 <see cref="Debug.LogException"/>。
        /// </summary>
        [MenuItem(MenuPath)]
        public static void Execute()
        {
            string picked = PickLayoutJson();
            if (string.IsNullOrEmpty(picked))
                return; // 用户取消，正常路径

            ExecuteForPath(picked);
        }

        /// <summary>
        /// 非 MenuItem 入口：允许 CI / 单测不经过 <see cref="EditorUtility.OpenFilePanel"/> 直接触发。
        /// 全部对话框仍受 <see cref="Application.isBatchMode"/> 抑制。
        /// </summary>
        /// <param name="absoluteLayoutJsonPath">IR JSON 的系统绝对路径。</param>
        public static void ExecuteForPath(string absoluteLayoutJsonPath)
        {
            if (string.IsNullOrWhiteSpace(absoluteLayoutJsonPath))
            {
                ShowError("Rebuild Layout From IR", "路径为空。");
                return;
            }

            // ─────────────────────────────────────────────────────────
            // (1) 读 IR · reader 负责 $schema / 必填字段校验，抛 InvalidDataException 等
            // ─────────────────────────────────────────────────────────
            HmiLayoutIr ir;
            try
            {
                ir = LayoutManifestReader.ReadFromFile(absoluteLayoutJsonPath);
            }
            // TD-S4-06-02 · 具名化白名单（S4-08 清偿）。reader 实际抛集前 4 条；后 3 条为防御性
            // （若未来 reader 被 service 包裹或加 IO 路径会自动被接住，不漏 dialog）。
            catch (FileNotFoundException ex)       { HandleKnownFailure(ex, "读取 IR 失败", absoluteLayoutJsonPath); return; }
            catch (FormatException ex)             { HandleKnownFailure(ex, "读取 IR 失败", absoluteLayoutJsonPath); return; }
            catch (InvalidDataException ex)        { HandleKnownFailure(ex, "读取 IR 失败", absoluteLayoutJsonPath); return; }
            catch (ArgumentException ex)           { HandleKnownFailure(ex, "读取 IR 失败", absoluteLayoutJsonPath); return; }
            catch (DirectoryNotFoundException ex)  { HandleKnownFailure(ex, "读取 IR 失败", absoluteLayoutJsonPath); return; }
            catch (IOException ex)                 { HandleKnownFailure(ex, "读取 IR 失败", absoluteLayoutJsonPath); return; }
            catch (HmiLayoutBuildException ex)     { HandleKnownFailure(ex, "读取 IR 失败", absoluteLayoutJsonPath); return; }

            if (ir.Tree == null || ir.Source == null)
            {
                ShowError(
                    "IR 不完整",
                    $"读取成功但 source/tree 为空，无法构建 prefab。路径：{absoluteLayoutJsonPath}");
                return;
            }

            // ─────────────────────────────────────────────────────────
            // (2) 预扫缺图 · 一次性列全部
            // ─────────────────────────────────────────────────────────
            List<string> missing;
            try
            {
                missing = HmiLayoutBuildService.CollectMissingSprites(ir, absoluteLayoutJsonPath);
            }
            // TD-S4-06-02 · 具名化白名单（CollectMissingSprites 实际抛 ArgumentNull/Argument/DirectoryNotFound）
            catch (FileNotFoundException ex)       { HandleKnownFailure(ex, "预扫缺图失败", null); return; }
            catch (FormatException ex)             { HandleKnownFailure(ex, "预扫缺图失败", null); return; }
            catch (InvalidDataException ex)        { HandleKnownFailure(ex, "预扫缺图失败", null); return; }
            catch (ArgumentException ex)           { HandleKnownFailure(ex, "预扫缺图失败", null); return; }
            catch (DirectoryNotFoundException ex)  { HandleKnownFailure(ex, "预扫缺图失败", null); return; }
            catch (IOException ex)                 { HandleKnownFailure(ex, "预扫缺图失败", null); return; }
            catch (HmiLayoutBuildException ex)     { HandleKnownFailure(ex, "预扫缺图失败", null); return; }

            if (missing.Count > 0)
            {
                // 按 DoD: "不止报第一张，列出所有缺失的 safeName"
                // 列表过长时截断，剩余用 "...及 N 项更多" 收尾（避免 dialog 撑出屏幕）
                const int maxListed = 20;
                var sb = new StringBuilder();
                int listed = Math.Min(missing.Count, maxListed);
                for (int i = 0; i < listed; i++)
                {
                    sb.Append("• ").AppendLine(missing[i]);
                }
                if (missing.Count > maxListed)
                    sb.AppendLine().Append("...及 ")
                      .Append(missing.Count - maxListed)
                      .Append(" 项更多");

                string msg =
                    $"IR 声明了 {missing.Count} 张 sprite，但在 AssetDatabase 中未找到：\n\n" +
                    sb.ToString() +
                    "\n继续将生成 prefab，但对应节点只有 RectTransform 占位（无 Image 组件）。" +
                    "\n\n常见原因：\n" +
                    "  • S3 还没把这批图下下来 / 下载中断\n" +
                    "  • S4-04 Sprite importer 没针对这批目录跑过\n" +
                    "  • IR 手改过，image 字段与实际文件名不一致";

                if (Application.isBatchMode)
                {
                    // CI 默认放行：不阻 build，落 Warning 方便 CI log grep
                    Debug.LogWarning($"[RebuildLayoutFromIr] 批处理模式下缺图 {missing.Count} 张，自动继续。首条：{missing[0]}");
                }
                else
                {
                    bool proceed = EditorUtility.DisplayDialog(
                        "缺图警告",
                        msg,
                        "继续生成（容忍缺图）",
                        "取消");
                    if (!proceed)
                        return;
                }
            }

            // ─────────────────────────────────────────────────────────
            // (3) 覆盖 prefab 防呆 · 与 HmiLayoutBuildService.PrefabOutputDir/tree.safeName 对齐
            // ─────────────────────────────────────────────────────────
            string targetPrefabPath =
                $"{HmiLayoutBuildService.PrefabOutputDir}/{ir.Tree.SafeName}.prefab";
            bool existing = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(targetPrefabPath) != null;

            if (existing)
            {
                if (Application.isBatchMode)
                {
                    Debug.Log($"[RebuildLayoutFromIr] 批处理模式：自动覆盖 {targetPrefabPath}");
                }
                else
                {
                    bool proceed = EditorUtility.DisplayDialog(
                        "Prefab 已存在",
                        $"{targetPrefabPath}\n\n会被新生成的 prefab 覆盖。是否继续？",
                        "覆盖",
                        "取消");
                    if (!proceed)
                        return;
                }
            }

            // ─────────────────────────────────────────────────────────
            // (4) 构建 · 复用 S4-05 pipeline（reader 再跑一次无副作用，reader 是纯函数）
            // ─────────────────────────────────────────────────────────
            HmiLayoutBuildService.Result result;
            try
            {
                result = HmiLayoutBuildService.BuildFromLayoutFile(absoluteLayoutJsonPath);
            }
            // TD-S4-06-02 · 具名化白名单 + HmiLayoutBuildException 兜底（S4-08 清偿）。
            // 未预期异常在 service 侧被包成 HmiLayoutBuildException 抛回这里；
            // 真正逃逸本 catch 集的只剩"命令自身代码 bug"，正常冒泡到 Unity Console 红条，
            // 不再用宽 catch 掩盖（见 TD-S4-06-02 原清偿计划 step 2）。
            catch (FileNotFoundException ex)       { HandleKnownFailure(ex, "从 IR 生成 Prefab 失败", null); return; }
            catch (FormatException ex)             { HandleKnownFailure(ex, "从 IR 生成 Prefab 失败", null); return; }
            catch (InvalidDataException ex)        { HandleKnownFailure(ex, "从 IR 生成 Prefab 失败", null); return; }
            catch (ArgumentException ex)           { HandleKnownFailure(ex, "从 IR 生成 Prefab 失败", null); return; }
            catch (DirectoryNotFoundException ex)  { HandleKnownFailure(ex, "从 IR 生成 Prefab 失败", null); return; }
            catch (IOException ex)                 { HandleKnownFailure(ex, "从 IR 生成 Prefab 失败", null); return; }
            catch (HmiLayoutBuildException ex)     { HandleKnownFailure(ex, "从 IR 生成 Prefab 失败", null); return; }

            // ─────────────────────────────────────────────────────────
            // (5) 成功：选中 prefab + ping + 成功弹窗（batch mode 只 log）
            // ─────────────────────────────────────────────────────────
            var prefab = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(result.PrefabPath);
            if (prefab != null)
            {
                Selection.activeObject = prefab;
                EditorGUIUtility.PingObject(prefab);
            }

            if (Application.isBatchMode)
            {
                Debug.Log(
                    $"[RebuildLayoutFromIr] 完成 · {result.PrefabPath} · " +
                    $"pulledAt={result.PulledAtUtc:O} · missingSprites={missing.Count}");
            }
            else
            {
                EditorUtility.DisplayDialog(
                    "Rebuild 完成",
                    $"已生成：{result.PrefabPath}\n" +
                    $"IR 拉取时间：{result.PulledAtUtc:yyyy-MM-dd HH:mm:ss} UTC\n" +
                    (missing.Count > 0 ? $"\n注意：{missing.Count} 张 sprite 缺失，对应节点只有 RectTransform。" : ""),
                    "知道了");
            }
        }

        // ════════════════════════════════════════════════════════════
        // Helpers
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 弹 file picker，默认起点 = <see cref="HmiLayoutBuildService.DefaultScanRoot"/>（Assets/HMI_Import/Figma）。
        /// 不存在则回落 Assets/。返回系统绝对路径，取消返回空串。
        /// </summary>
        static string PickLayoutJson()
        {
            string scanRootAbs = Path.GetFullPath(HmiLayoutBuildService.DefaultScanRoot);
            string initialDir = Directory.Exists(scanRootAbs)
                ? scanRootAbs
                : Path.GetFullPath("Assets");
            return EditorUtility.OpenFilePanel(
                "选择 hmi-layout.v1.json",
                initialDir,
                "json");
        }

        /// <summary>
        /// 抑制 batch mode 下的 dialog，仅在 Console 打 Error。
        /// GUI 模式下正常弹窗提示用户。
        /// </summary>
        static void ShowError(string title, string msg)
        {
            if (Application.isBatchMode)
            {
                Debug.LogError($"[{title}] {msg}");
            }
            else
            {
                EditorUtility.DisplayDialog(title, msg, "知道了");
            }
        }

        /// <summary>
        /// TD-S4-06-02（S4-08 清偿）· 已知失败集的统一处理：Console 打堆栈 + dialog 提示。
        /// 调用方负责 <c>return</c> 退出当前 <c>ExecuteForPath</c>。
        /// </summary>
        /// <remarks>
        /// 抽出本 helper 避免 3 个 try × 7 条具名 catch × 3 行 handler = 63 行重复模板。
        /// Dialog 文案格式与 S4-06 原行为一致：<c>"{TypeName}: {Message}"</c>；
        /// <paramref name="pathContext"/> 非空时追加 <c>"\n\n路径：{path}"</c>
        /// （与 reader catch 原行为对齐，其他两处 null）。
        /// </remarks>
        static void HandleKnownFailure(Exception ex, string dialogTitle, string pathContext)
        {
            Debug.LogException(ex);
            string msg = string.IsNullOrEmpty(pathContext)
                ? $"{ex.GetType().Name}: {ex.Message}"
                : $"{ex.GetType().Name}: {ex.Message}\n\n路径：{pathContext}";
            ShowError(dialogTitle, msg);
        }
    }
}
