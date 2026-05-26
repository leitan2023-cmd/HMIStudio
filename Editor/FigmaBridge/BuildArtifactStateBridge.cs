using System;
using System.Collections.Generic;
using UnityEditor;
using HmiStudio.Data;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// T-105-01-02 · PADR-003 §1.2 反向依赖修复 — 把"谁订阅 watcher"的责任从 Data 层抽到 FigmaBridge 层。
    ///
    /// 旧做法：<c>WorkspaceState</c> 构造器直接 <c>HmiLayoutBuildWatcher.PrefabDeleted += this.OnPrefabDeleted</c>，
    /// 导致 Data 反向引用 FigmaBridge，破坏单向拓扑（Core ⇒ Data ⇒ Ui ⇒ FigmaBridge）。
    ///
    /// 新做法（本桥）：
    /// <list type="number">
    ///   <item>本桥位于 FigmaBridge asmdef，可正向引用 Data 类型 ✅</item>
    ///   <item>[InitializeOnLoad] 静态构造器在 Editor 启动 / domain reload 时就订阅 watcher 三个 static event 一次</item>
    ///   <item>同时订阅 <c>WorkspaceState.InstanceCreated/Disposed</c>，在内部维护 active 实例集合</item>
    ///   <item>watcher 触发时遍历 active 集合，调用每个实例的 internal <c>HandlePrefabDeleted/Moved/LayoutJsonDeleted</c></item>
    /// </list>
    ///
    /// 测试相容：保留前一版本所有测试期望
    /// （multi-instance / Dispose 后不响应 / 非匹配路径不翻转 等，见 HmiLayoutBuildWatcherTests）。
    ///
    /// Domain reload 安全：static event 在 reload 时会被清零，<c>[InitializeOnLoad]</c> 重新触发 static ctor
    /// 重新建立订阅；active 集合被同时重置为空，等待新 WorkspaceState 实例触发 InstanceCreated。
    /// 防御性：先 -= 再 += 避免某些极端 reload 路径下重复订阅。
    /// </summary>
    [InitializeOnLoad]
    internal static class BuildArtifactStateBridge
    {
        // 注意：HashSet 而非 List，避免重复 register（理论上 InstanceCreated 不应触发两次，但防御性更稳）。
        // 这是 Editor-only 内存集合，无 GC 优化压力。
        static readonly HashSet<WorkspaceState> _active = new();

        static BuildArtifactStateBridge()
        {
            // 实例生命周期事件（来自 Data 层）
            WorkspaceState.InstanceCreated -= OnInstanceCreated;
            WorkspaceState.InstanceCreated += OnInstanceCreated;
            WorkspaceState.InstanceDisposed -= OnInstanceDisposed;
            WorkspaceState.InstanceDisposed += OnInstanceDisposed;

            // Watcher 文件事件
            HmiLayoutBuildWatcher.PrefabDeleted -= OnPrefabDeleted;
            HmiLayoutBuildWatcher.PrefabDeleted += OnPrefabDeleted;
            HmiLayoutBuildWatcher.PrefabMoved -= OnPrefabMoved;
            HmiLayoutBuildWatcher.PrefabMoved += OnPrefabMoved;
            HmiLayoutBuildWatcher.LayoutJsonDeleted -= OnLayoutJsonDeleted;
            HmiLayoutBuildWatcher.LayoutJsonDeleted += OnLayoutJsonDeleted;
        }

        // ── 实例追踪 ──

        static void OnInstanceCreated(WorkspaceState state)
        {
            if (state == null) return;
            _active.Add(state);
        }

        static void OnInstanceDisposed(WorkspaceState state)
        {
            if (state == null) return;
            _active.Remove(state);
        }

        // ── Watcher 事件 → 实例方法 ──
        // ToArray 拷贝避免转发过程中 Dispose 修改集合引发 InvalidOperationException。

        static void OnPrefabDeleted(string prefabPath)
        {
            foreach (var s in SnapshotActive())
            {
                try { s.HandlePrefabDeleted(prefabPath); }
                catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }
        }

        static void OnPrefabMoved(string fromPath, string toPath)
        {
            foreach (var s in SnapshotActive())
            {
                try { s.HandlePrefabMoved(fromPath, toPath); }
                catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }
        }

        static void OnLayoutJsonDeleted(string jsonPath)
        {
            foreach (var s in SnapshotActive())
            {
                try { s.HandleLayoutJsonDeleted(jsonPath); }
                catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }
        }

        static WorkspaceState[] SnapshotActive()
        {
            var arr = new WorkspaceState[_active.Count];
            _active.CopyTo(arr);
            return arr;
        }
    }
}
