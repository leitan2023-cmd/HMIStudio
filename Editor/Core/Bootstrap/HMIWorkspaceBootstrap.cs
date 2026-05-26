using UnityEditor;

namespace HmiStudio.Core.Bootstrap
{
    /// <summary>
    /// 强制 Tuanjie/Unity Editor 在每次 domain reload 时立刻加载 <c>com.hmi.workspace.Editor</c> assembly。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 修复的问题：<c>Window → HMI Studio</c> 菜单在 <c>file:</c> 本地 UPM 包（<c>com.hmi.workspace</c>）模式下
    /// 偶发性消失，需要 Reimport 才会重新出现。
    /// </para>
    /// <para>
    /// 根因：Unity/Tuanjie 对 package 中的 Editor assembly 默认"按需加载"。
    /// <c>[MenuItem]</c> 的注册扫描发生在 assembly 加载后；
    /// 如果 domain reload 后恰好没有类型被首次触达，assembly 不会被载入，菜单就不注册。
    /// Reimport 会强制重建 assembly 缓存并重载，菜单恢复——这正是用户看到的症状。
    /// </para>
    /// <para>
    /// 修复：<c>[InitializeOnLoad]</c> 强制 static 构造器在每次 domain reload 时执行，
    /// 从而 eagerly 载入本 assembly，<c>[MenuItem("Window/HMI Studio")]</c> 等注册都一并完成。
    /// static 构造器故意留空——目的只是触发 assembly 加载，不做任何初始化副作用。
    /// </para>
    /// <para>
    /// 风险 = 0：不引入运行时成本（Editor-only）、不和现有 <c>[InitializeOnLoad]</c> 冲突
    /// （ripgrep 确认工程里没有别的 <c>[InitializeOnLoad]</c>）、不改菜单文案或行为。
    /// </para>
    /// </remarks>
    [InitializeOnLoad]
    internal static class HMIWorkspaceBootstrap
    {
        static HMIWorkspaceBootstrap()
        {
            // 空构造器：唯一目的是让 Editor 在 domain reload 时 eagerly 载入本 assembly。
            // 不要在这里做 I/O、AssetDatabase、EditorPrefs 读写——会拖慢启动。
        }
    }
}
