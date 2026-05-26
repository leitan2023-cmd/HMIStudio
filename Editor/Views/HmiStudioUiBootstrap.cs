using UnityEditor;

namespace HmiStudio.Ui
{
    /// <summary>
    /// T-105-01-02 · reviewer Should Fix #2 · HmiStudio.Ui assembly 的 [InitializeOnLoad] 桩。
    /// </summary>
    /// <remarks>
    /// 修复的问题：T-105-01 把原 Bootstrap 移到 HmiStudio.Core assembly 后，
    /// 4 条 [MenuItem("Window/HMI Studio")] 注册（位于 HMIWorkspaceWindow / 含 Diagnostics 子菜单）
    /// 实际归属 HmiStudio.Ui assembly。Core 加载更早不能"传染"到 Ui 加载，
    /// Tuanjie 按需加载策略下 Ui 仍可能被跳过 → 菜单消失症状会复发。
    ///
    /// 缓解：在 Ui 也放一个空 [InitializeOnLoad] 静态构造器，强制 Ui assembly 在每次
    /// domain reload 时被 eagerly 载入，让 [MenuItem] 注册扫描确定能跑到 Window/HMI Studio。
    ///
    /// 风险 = 0：Editor-only / 不引入运行时成本 / 静态构造器空体不做任何 IO。
    /// 与 HmiStudio.Core.Bootstrap.HMIWorkspaceBootstrap 共存，互不冲突。
    /// </remarks>
    [InitializeOnLoad]
    internal static class HmiStudioUiBootstrap
    {
        static HmiStudioUiBootstrap()
        {
            // 故意空：唯一作用是触发 Ui assembly 加载，让 MenuItem 注册扫描跑到。
            // 不要在这里做 AssetDatabase / EditorPrefs 等任何副作用——会拖慢启动。
        }
    }
}
