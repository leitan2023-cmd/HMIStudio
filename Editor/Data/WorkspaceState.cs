using System;
using UnityEngine;
using HmiStudio.Core;

namespace HmiStudio.Data
{
    public sealed class WorkspaceState : IDisposable
    {
        // ═══════════════════════════════════════════════════════════
        // 1. 领域状态 — 资产、场景、管线
        // ═══════════════════════════════════════════════════════════

        public Observable<AssetEntry> SelectedAsset { get; } = new() { DebugLabel = "SelectedAsset" };
        public Observable<UnityEngine.Object> UnitySelection { get; } = new() { DebugLabel = "UnitySelection" };
        public Observable<SceneInfo> ActiveScene { get; } = new();
        public Observable<string> PipelineName { get; } = new("未知");
        public Observable<OperatingMode> Mode { get; } = new(OperatingMode.Preview);

        // ═══════════════════════════════════════════════════════════
        // 2. UI 状态 — 视图、工具、进度、提示
        // ═══════════════════════════════════════════════════════════

        public Observable<ViewMode> CurrentViewMode { get; } = new(ViewMode.Home) { DebugLabel = "CurrentViewMode" };
        public Observable<string> StatusMessage { get; } = new("就绪") { DebugLabel = "StatusMessage" };
        public Observable<string> CurrentSidebarTab { get; } = new("我的资产");
        public Observable<string> CurrentRightTab { get; } = new("预览");
        public Observable<float> ProgressValue { get; } = new(0f);

        // ═══════════════════════════════════════════════════════════
        // 2b. 资产统计 — 供 Dashboard / Sidebar / TopBar 消费
        // ═══════════════════════════════════════════════════════════

        public Observable<int> TotalAssetCount { get; } = new(0);
        public Observable<int> FilteredAssetCount { get; } = new(0);
        public Observable<string> SearchKeyword { get; } = new("");
        /// <summary>对比工作区状态（A/B 材质对）</summary>
        public CompareState Compare { get; } = new();

        public Observable<int> MaterialCount { get; } = new(0);
        public Observable<int> ModelCount { get; } = new(0);
        public Observable<int> EffectCount { get; } = new(0);

        // ═══════════════════════════════════════════════════════════
        // 3. 依赖状态 — HMIRP 四包检测结果
        // ═══════════════════════════════════════════════════════════

        /// <summary>HMIRP Core 渲染管线包状态</summary>
        public Observable<PackageHealth> CoreHealth { get; } = new(PackageHealth.Missing);

        /// <summary>HMIRP Shader Library 包状态</summary>
        public Observable<PackageHealth> ShaderLibraryHealth { get; } = new(PackageHealth.Missing);

        /// <summary>HMIRP Material Library 包状态</summary>
        public Observable<PackageHealth> MaterialLibraryHealth { get; } = new(PackageHealth.Missing);

        /// <summary>HMIRP State Render System 包状态</summary>
        public Observable<PackageHealth> StateRenderHealth { get; } = new(PackageHealth.Missing);

        /// <summary>四包完整报告（含版本号等详细信息）</summary>
        public Observable<HMIRPDependencyReport?> DependencyReport { get; } = new(null);

        /// <summary>
        /// 整体工作区环境是否就绪。
        /// 由 DependencyController 在检测完成后计算写入。
        /// true = 四包全部 Installed，false = 存在缺失或版本不匹配。
        /// </summary>
        public Observable<bool> EnvironmentReady { get; } = new(false);

        // ═══════════════════════════════════════════════════════════
        // 4. Pipeline 状态（Alpha 新增，只加不改）
        //    Launch Pad 消费；各段只读计算器回填，不参与现有事件链路。
        // ═══════════════════════════════════════════════════════════

        /// <summary>当前用户停留的流水线段（Sidebar 高亮、Launch Pad 焦点用）。</summary>
        public Observable<PipelineStage> CurrentStage { get; } = new(PipelineStage.Import) { DebugLabel = "CurrentStage" };

        /// <summary>Import 段状态（有 AssetRegistry 非空 → Done）。</summary>
        public Observable<StageStatus> ImportStatus { get; } = new(StageStatus.Empty);

        /// <summary>Standardize 段状态（命名校验通过 / VehicleSetup 完成 → Done）。</summary>
        public Observable<StageStatus> StandardizeStatus { get; } = new(StageStatus.Empty);

        /// <summary>Build 段状态（已产出 Prefab → Done）。</summary>
        public Observable<StageStatus> BuildStatus { get; } = new(StageStatus.Empty);

        /// <summary>Export 段状态（已导出工程包 → Done）。</summary>
        public Observable<StageStatus> ExportStatus { get; } = new(StageStatus.Empty);

        // ═══════════════════════════════════════════════════════════
        // 5. S4-06 · BUILD 产物六态
        //    与 <see cref="BuildStatus"/>（三态 chip）并存。
        //    监听 watcher 文件事件的工作由 FigmaBridge 层 BuildArtifactStateBridge 负责（PADR-003 §1.2 单向依赖）：
        //    Bridge 通过本类暴露的 InstanceCreated / InstanceDisposed 静态事件感知 state 实例生命周期，
        //    并通过 internal Handle* 方法把 watcher 事件回灌到本字段。
        //    Sprint 5 将收敛为单一 BuildArtifact 派生 chip 状态（TD-S4-06-01）。
        // ═══════════════════════════════════════════════════════════

        /// <summary>
        /// BUILD 卡产物快照。None/InProgress/Ready/Failed/Stale/Missing 六态。
        /// 写入路径：Service 直写（Ready/InProgress/Failed） + FigmaBridge.BuildArtifactStateBridge（Stale/Missing 经文件事件回灌）。
        /// </summary>
        public Observable<BuildArtifact> BuildArtifact { get; } = new(Data.BuildArtifact.None())
        { DebugLabel = "BuildArtifact" };

        // ═══════════════════════════════════════════════════════════
        // 6. 实例生命周期事件（PADR-003 §1.2 反向依赖修复 · T-105-01-02）
        //    FigmaBridge 层 BuildArtifactStateBridge 订阅这两个事件，维护 active 实例集合，
        //    在 watcher 触发时遍历调用每个实例的 Handle* 方法。
        //    把"谁来订阅 watcher"的责任从 Data 层移到 FigmaBridge 层，
        //    使 Data 不再持有 FigmaBridge 类型 using —— 拓扑回到 Core ⇒ Data ⇒ Ui ⇒ FigmaBridge 单向。
        //    保留 multi-instance test 与 Dispose 后解绑测试的语义（见 HmiLayoutBuildWatcherTests）。
        // ═══════════════════════════════════════════════════════════

        /// <summary>新 WorkspaceState 构造完成后触发；订阅者负责把它加入 active 集合。</summary>
        public static event Action<WorkspaceState> InstanceCreated;

        /// <summary>WorkspaceState.Dispose 调用时触发；订阅者负责从 active 集合中移除。</summary>
        public static event Action<WorkspaceState> InstanceDisposed;

        bool _disposed;

        public WorkspaceState()
        {
            // 通知外部观察者（如 FigmaBridge.BuildArtifactStateBridge）有新实例诞生
            // 订阅者一旦订阅 watcher 事件并把本实例加入其内部集合后，文件事件就能反向回灌到本实例。
            InstanceCreated?.Invoke(this);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            InstanceDisposed?.Invoke(this);
        }

        // ── watcher 回调：把 AssetPostprocessor 事件翻译为 BuildArtifact 状态 ──
        // 这三个方法保持原有翻译语义不变，仅把"谁触发"从构造器内 += 改为外部 Bridge 转发。
        // 故意 internal：仅 InternalsVisibleTo("HmiStudio.FigmaBridge") + 测试 assembly 可见。

        /// <summary>
        /// prefab 被删除：若它是当前产物，降级到 Missing；否则无视。
        /// </summary>
        internal void HandlePrefabDeleted(string prefabPath)
        {
            if (_disposed) return;
            var current = BuildArtifact.Value;
            if (current.State == BuildArtifactState.Ready && current.PrefabPath == prefabPath)
                BuildArtifact.Value = Data.BuildArtifact.Missing(prefabPath);
            else if (current.State == BuildArtifactState.Stale && current.PrefabPath == prefabPath)
                BuildArtifact.Value = Data.BuildArtifact.Missing(prefabPath);
        }

        /// <summary>
        /// prefab 被移动（S4-06 决策 Y）：标记 Stale，提示用户重新 BUILD。
        /// 不自动更新路径，因为 prefab 移到非 <c>Assets/HMI_Layouts/</c> 下破坏了工程约定。
        /// </summary>
        internal void HandlePrefabMoved(string fromPath, string toPath)
        {
            if (_disposed) return;
            var current = BuildArtifact.Value;
            if (current.State == BuildArtifactState.Ready && current.PrefabPath == fromPath)
                BuildArtifact.Value = Data.BuildArtifact.Stale(fromPath);
        }

        /// <summary>
        /// 某份 hmi-layout.v1.json 被删：若它对应当前 Ready prefab，降级 Stale。
        /// 简化策略：即使路径无法直接 1:1 映射到 prefab（多 layout 场景），
        /// 只要有任何 layout json 被删，就把当前 Ready 降 Stale。Sprint 5 再精细化。
        /// </summary>
        internal void HandleLayoutJsonDeleted(string jsonPath)
        {
            if (_disposed) return;
            // TODO(TD-S4-06-03): 路径关联粗糙 · 任何 layout json 删除都会把 Ready 降 Stale，
            // 多 layout 场景下其他无关 layout 的删除会 false-positive。Sprint 5 与
            // TD-S4-06-01 的 chip 统一收口一起处理：BuildArtifact 扩 SourceLayoutPath 字段，
            // 这里按 jsonPath ↔ PrefabPath 严匹配再降级。详见
            // Documentation~/sprints/sprint-4/tech-debt.md#td-s4-06-03。
            var current = BuildArtifact.Value;
            if (current.State == BuildArtifactState.Ready)
                BuildArtifact.Value = Data.BuildArtifact.Stale(current.PrefabPath);
        }
    }
}
