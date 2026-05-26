using System;
using UnityEditor;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// S4-06 · AssetPostprocessor 单入口，监听 BUILD 产物路径 + layout JSON 路径下的
    /// 导入 / 删除 / 移动事件，通过 static event 广播给订阅者（<see cref="Data.WorkspaceState"/>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 为什么用 <c>OnPostprocessAllAssets</c> 而非分散多 postprocessor 钩子：
    /// 这是 Unity 唯一能同时拿到 imported / deleted / movedFrom / movedTo 四类事件的 callback。
    /// 每次 AssetDatabase.Refresh 后 Unity 聚合一次调用，开销比拆成四个 override 低得多。
    /// </para>
    /// <para>
    /// 订阅生命周期（domain reload safe）：
    /// <list type="bullet">
    /// <item>static event 在 domain reload 时被清零（field 重置为 null）</item>
    /// <item><see cref="Data.WorkspaceState"/> ctor 采用 "先 -= 再 +=" 防御性订阅，避免重复注册</item>
    /// <item><see cref="Data.WorkspaceState"/>.Dispose 对称 -= 卸载</item>
    /// <item>HMIWorkspaceWindow.OnDisable 调 state.Dispose() 关窗即解绑</item>
    /// </list>
    /// </para>
    /// <para>
    /// 路径过滤：只关心两类文件，别的全部跳过：
    /// <list type="number">
    /// <item><c>Assets/HMI_Layouts/*.prefab</c> · BUILD 产物（PrefabImported/Deleted/Moved）</item>
    /// <item><c>Assets/HMI_Import/Figma/**/hmi-layout.v1.json</c> · layout 源（LayoutJsonDeleted，增量导入不 care）</item>
    /// </list>
    /// 其他路径（包括 <c>.meta</c>、HMI_Layouts 目录下的 <c>.prefab.meta</c>）一概忽略。
    /// </para>
    /// <para>
    /// 为什么不暴露 PrefabImported：import 事件包含"BUILD 自己落盘产生的 reimport"与"用户编辑 prefab"两种，
    /// watcher 从事件本身无法区分。BuildFromLayoutFile 成功路径会直接 <c>BuildArtifact.Value = Ready(...)</c>
    /// 把状态带到 Ready，不依赖 import 事件反推，避免循环通知。
    /// </para>
    /// </remarks>
    internal sealed class HmiLayoutBuildWatcher : AssetPostprocessor
    {
        // ════════════════════════════════════════════════════════════
        // 1 · 路径约定（与 HmiLayoutBuildService 常量对齐）
        // ════════════════════════════════════════════════════════════

        const string PrefabDir = "Assets/HMI_Layouts/";
        const string PrefabSuffix = ".prefab";
        const string LayoutJsonSuffix = "/hmi-layout.v2.json";

        // ════════════════════════════════════════════════════════════
        // 2 · 公开 static event（Observer 订阅入口）
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// <c>Assets/HMI_Layouts/*.prefab</c> 被删时触发。
        /// 参数：被删 prefab 的 AssetDatabase 相对路径。
        /// </summary>
        public static event Action<string> PrefabDeleted;

        /// <summary>
        /// <c>Assets/HMI_Layouts/*.prefab</c> 被移动或改名时触发。
        /// 参数：(fromPath, toPath)。注意：如果目标路径仍在 HMI_Layouts/ 内，
        /// 工程的 PrefabOutputDir 约定仍成立，但重新 BUILD 会覆盖为 safeName 派生的路径。
        /// </summary>
        public static event Action<string, string> PrefabMoved;

        /// <summary>
        /// 任何 <c>**/hmi-layout.v1.json</c> 被删时触发。
        /// 参数：被删 layout JSON 的 AssetDatabase 相对路径。
        /// </summary>
        public static event Action<string> LayoutJsonDeleted;

        // ════════════════════════════════════════════════════════════
        // 3 · Unity 回调（聚合入口）
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// Unity 在每次 AssetDatabase 操作结束后聚合调用一次。
        /// 四个参数都是 AssetDatabase 相对路径数组（<c>"Assets/..."</c> 形态），
        /// 其中 <paramref name="movedAssets"/> 和 <paramref name="movedFromAssetPaths"/> 严格一一对应。
        /// </summary>
        static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            // ── deleted ──
            if (deletedAssets != null)
            {
                for (int i = 0; i < deletedAssets.Length; i++)
                {
                    var path = deletedAssets[i];
                    if (IsTrackedPrefab(path))
                        SafeInvoke(PrefabDeleted, path);
                    else if (IsLayoutJson(path))
                        SafeInvoke(LayoutJsonDeleted, path);
                }
            }

            // ── moved（length 与 movedFromAssetPaths 对齐）──
            if (movedAssets != null && movedFromAssetPaths != null)
            {
                int n = Math.Min(movedAssets.Length, movedFromAssetPaths.Length);
                for (int i = 0; i < n; i++)
                {
                    var fromPath = movedFromAssetPaths[i];
                    var toPath = movedAssets[i];
                    // 源或目标任一是 tracked prefab 就广播
                    // （prefab 被移出 HMI_Layouts/ 也要让订阅者有机会标 Stale）
                    if (IsTrackedPrefab(fromPath) || IsTrackedPrefab(toPath))
                        SafeInvoke(PrefabMoved, fromPath, toPath);
                }
            }

            // ── imported（S4-06 暂不消费；见 remarks 说明）──
            // 留空是主动决策：BuildFromLayoutFile 成功路径直接改 state，不依赖 import 反推。
        }

        // ════════════════════════════════════════════════════════════
        // 4 · 路径判别
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 路径是否为工程约定的 BUILD 产物 prefab。
        /// 精确前缀 + 精确后缀，不用正则，减少每次 postprocess 的开销。
        /// </summary>
        internal static bool IsTrackedPrefab(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return path.StartsWith(PrefabDir, StringComparison.Ordinal) &&
                   path.EndsWith(PrefabSuffix, StringComparison.Ordinal);
        }

        /// <summary>
        /// 路径是否为 <c>hmi-layout.v1.json</c>（任意目录深度）。
        /// 不限 <c>Assets/HMI_Import/Figma/</c> 前缀：writer 侧的约定可能演进到新的扫描根，
        /// 此处只按 filename 判别，兼容 sanity。
        /// </summary>
        internal static bool IsLayoutJson(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return path.EndsWith(LayoutJsonSuffix, StringComparison.Ordinal);
        }

        // ════════════════════════════════════════════════════════════
        // 5 · 防御性事件分发
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// 一个订阅者的异常不影响其余订阅者。
        /// OnPostprocessAllAssets 异常会被 Unity 吞掉但在 Console 显示为错误；
        /// 这里显式 try/catch 并 LogException，避免一次 rename 把整个 postprocess 链路弄脏。
        /// </summary>
        static void SafeInvoke(Action<string> handler, string arg)
        {
            if (handler == null) return;
            foreach (var d in handler.GetInvocationList())
            {
                try { ((Action<string>)d)(arg); }
                catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }
        }

        static void SafeInvoke(Action<string, string> handler, string a, string b)
        {
            if (handler == null) return;
            foreach (var d in handler.GetInvocationList())
            {
                try { ((Action<string, string>)d)(a, b); }
                catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }
        }
    }
}
