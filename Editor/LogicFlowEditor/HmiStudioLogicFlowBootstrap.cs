using UnityEditor;

namespace HmiStudio.LogicFlow
{
    /// <summary>
    /// T-105-01-02 · reviewer Should Fix #2 · HmiStudio.LogicFlow assembly 的 [InitializeOnLoad] 桩。
    /// </summary>
    /// <remarks>
    /// 修复的问题：[MenuItem("Window/HMI Studio/.../Logic Graph Editor")] 实际位于
    /// LogicGraphEditorWindow.cs，归属 HmiStudio.LogicFlow assembly。
    /// LogicFlow 不被 Core / Data / Ui / FigmaBridge 任一引用，Tuanjie 按需加载策略下
    /// 可能完全跳过加载 → Logic Flow 菜单/双击 LogicGraph 资产打开 编辑器都失效。
    ///
    /// 缓解：空 [InitializeOnLoad] 静态构造器强制 LogicFlow assembly 在每次 domain reload 时
    /// 被 eagerly 载入，让 [MenuItem] / [OnOpenAsset] 注册扫描确定能跑到。
    ///
    /// 风险 = 0：Editor-only / 不引入运行时成本 / 静态构造器空体不做任何 IO。
    /// </remarks>
    [InitializeOnLoad]
    internal static class HmiStudioLogicFlowBootstrap
    {
        static HmiStudioLogicFlowBootstrap()
        {
            // 故意空：见 xmldoc。
        }
    }
}
