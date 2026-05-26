using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// [DEPRECATED · PADR-014] 老 v1 UGUI Prefab 构建器，被 <see cref="UxmlLayoutBuilder"/> 取代。
    /// </summary>
    /// <remarks>
    /// <para>
    /// PADR-014 / T-105-06：HMI Studio 主路径切换到 UXML+USS 输出（PADR-001 兑现）。
    /// 本类<b>仅作占位</b>保留：
    /// <list type="bullet">
    /// <item>所有运行期方法抛 <see cref="NotSupportedException"/></item>
    /// <item>纯函数（<see cref="ComputeAnchoredPosition"/> / <see cref="ComputeSizeDelta"/> /
    /// <see cref="ApplyRectTransform"/>）保留实现，让 <c>UguiLayoutBuilderTests</c> 能继续编译</item>
    /// <item>红线 4 限制无法物理删除本 .cs（删 .meta 会留下 broken GUID 引用）；保留 stub 是合规妥协</item>
    /// </list>
    /// </para>
    /// <para>
    /// 物理删除时机：M1 启动前由 release-manager 集中处理（届时可批量 escalation 红线 4）。
    /// </para>
    /// </remarks>
    [Obsolete("PADR-014 deprecated · 主路径已切换到 UxmlLayoutBuilder。本类保留仅供历史 Tests 编译。", false)]
    public static class UguiLayoutBuilder
    {
        /// <summary>[DEPRECATED] PADR-014 后调用即抛。请改用 <see cref="UxmlLayoutBuilder.Build"/>。</summary>
        public static GameObject BuildPrefab(HmiLayoutIr ir, string imageBaseDir, string prefabAssetPath)
        {
            if (ir == null) throw new ArgumentNullException(nameof(ir));
            if (string.IsNullOrEmpty(imageBaseDir)) throw new ArgumentException("imageBaseDir 必填", nameof(imageBaseDir));
            if (string.IsNullOrEmpty(prefabAssetPath)) throw new ArgumentException("prefabAssetPath 必填", nameof(prefabAssetPath));
            throw new NotSupportedException(
                "[PADR-014] UguiLayoutBuilder.BuildPrefab 已弃用，请改用 UxmlLayoutBuilder.Build。" +
                "本类仅占位防止 .meta 孤儿（红线 4），物理删除推迟到 M1。");
        }

        /// <summary>[DEPRECATED] PADR-014 后调用即抛。</summary>
        public static GameObject BuildSceneHierarchy(HmiLayoutIr ir, string imageBaseDir)
        {
            if (ir == null) throw new ArgumentNullException(nameof(ir));
            throw new NotSupportedException(
                "[PADR-014] UguiLayoutBuilder.BuildSceneHierarchy 已弃用，请改用 UxmlLayoutBuilder.Build。");
        }

        // ─── 纯函数保留（无 Unity Editor 副作用），让历史 UguiLayoutBuilderTests 能编译 ───

        /// <summary>[保留] D4 坐标映射纯函数（数学计算，无 Unity 状态）。</summary>
        internal static Vector2 ComputeAnchoredPosition(IrRect parentRect, IrRect childRect)
        {
            int px = parentRect?.X ?? 0;
            int py = parentRect?.Y ?? 0;
            return new Vector2(childRect.X - px, -(childRect.Y - py));
        }

        /// <summary>[保留] sizeDelta 纯函数。</summary>
        internal static Vector2 ComputeSizeDelta(IrRect r) => new Vector2(r.W, r.H);

        /// <summary>[保留] D2/D4 RectTransform 应用，仍可独立测试坐标系正确性。</summary>
        internal static void ApplyRectTransform(RectTransform rt, IrRect parentRect, IrRect childRect)
        {
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = ComputeAnchoredPosition(parentRect, childRect);
            rt.sizeDelta = ComputeSizeDelta(childRect);
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
        }
    }
}
