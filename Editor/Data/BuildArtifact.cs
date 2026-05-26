using System;

namespace HmiStudio.Data
{
    /// <summary>
    /// S4-06 · BUILD 卡产物的六种可观测状态。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 与 <see cref="StageStatus"/>（Empty / InProgress / Done）的三态语义不同：
    /// BUILD 卡除了"未开始 / 进行中 / 成功"之外，还要区分三类"已做过但现在产物不可用"的情况：
    /// <list type="bullet">
    /// <item><c>Failed</c>：本次构建抛异常（用户看到 catch dialog）</item>
    /// <item><c>Stale</c>：prefab 已存在，但 layout JSON 被改动或 prefab 被移动，需要重新 BUILD</item>
    /// <item><c>Missing</c>：prefab 原位被删/被改名到 <c>Assets/</c> 之外（watcher 无法追踪），UI 应回落到"请重新 BUILD"</item>
    /// </list>
    /// </para>
    /// <para>
    /// TD-S4-06-01：Sprint 4 暂时 <see cref="WorkspaceState.BuildStatus"/>（三态 chip）与
    /// <see cref="WorkspaceState.BuildArtifact"/>（六态产物）并存。
    /// Sprint 5 将统一由 BuildArtifact 派生 chip 状态，删除 BuildStatus。
    /// 现在不一次性改是因为 SidebarView / InspectorPanelView 的 stage-chip 逻辑跨 PULL/PARSE/BUILD 三卡共用。
    /// </para>
    /// </remarks>
    public enum BuildArtifactState
    {
        /// <summary>从未 BUILD 过 / 工程全新打开未发生任何事件。</summary>
        None,

        /// <summary><see cref="HmiLayoutBuildService.BuildFromLayoutFile"/> 执行中（同步阻塞，但保留以便未来异步化）。</summary>
        InProgress,

        /// <summary>本次 BUILD 成功，prefab 存在于 <c>Assets/HMI_Layouts/</c>。</summary>
        Ready,

        /// <summary>最近一次 BUILD 抛异常，带 <c>Reason</c> 短描述。</summary>
        Failed,

        /// <summary>prefab 存在但因 layout JSON 变更 / prefab 移动被标记为过期，需重新 BUILD。</summary>
        Stale,

        /// <summary>prefab 已被删除或移到 <c>Assets/</c> 外；<c>PrefabPath</c> 存的是"最后一次已知位置"，仅用于 UI 回溯。</summary>
        Missing
    }

    /// <summary>
    /// S4-06 · BUILD 卡当前产物快照 —— 不可变值类型。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 设计动机：
    /// <list type="bullet">
    /// <item>所有字段 <c>readonly</c>，构造后不可改——下游订阅者拿到的每个快照都是独立事实</item>
    /// <item>构造器私有 + 六个 static 工厂，保证状态与字段组合始终合法（Ready 必有 PrefabPath + PulledAtUtc，Failed 必有 Reason，etc.）</item>
    /// <item><c>DateTime?</c> 而非 <c>DateTime</c>：只有 Ready 状态该字段才有意义；强制可空避免 UI 层"2001-01-01 00:00"笑话</item>
    /// </list>
    /// </para>
    /// <para>
    /// 与 <see cref="Observable{T}"/> 配合：<c>Observable&lt;BuildArtifact&gt;</c> 的 <c>Changed</c> 事件
    /// 会用值类型相等比较（struct 的默认 <c>Equals</c> 是逐字段）——连续写两次同样的 Ready(...)
    /// 会触发一次通知（因为 Observable 不做 dedupe，见 Observable.cs xmldoc "equality-skipped")，
    /// UI 重绘幂等所以无副作用。
    /// </para>
    /// </remarks>
    public readonly struct BuildArtifact : IEquatable<BuildArtifact>
    {
        /// <summary>当前产物状态。</summary>
        public readonly BuildArtifactState State;

        /// <summary>
        /// prefab 在 AssetDatabase 中的路径 <c>"Assets/..."</c>。
        /// <list type="bullet">
        /// <item>Ready / Stale / Missing：存在（Missing 是"最后已知"）</item>
        /// <item>None / InProgress / Failed：<c>null</c></item>
        /// </list>
        /// </summary>
        public readonly string PrefabPath;

        /// <summary>
        /// Failed 状态下的人类可读短描述（catch exception.Message 即可）；其他状态 <c>null</c>。
        /// </summary>
        public readonly string Reason;

        /// <summary>
        /// 从 layout IR 的 <c>source.pulledAt</c> 来的 Figma 拉取时间（UTC）。
        /// 只有 Ready 状态有值；其他一律 <c>null</c>。
        /// </summary>
        public readonly DateTime? PulledAtUtc;

        // 私有构造器：任何状态的合法字段组合只能通过工厂方法构造
        BuildArtifact(BuildArtifactState state, string prefabPath, string reason, DateTime? pulledAtUtc)
        {
            State = state;
            PrefabPath = prefabPath;
            Reason = reason;
            PulledAtUtc = pulledAtUtc;
        }

        // ────────────────────────────────────────────────────────────
        // Factories（六态对称，一状态一工厂）
        // ────────────────────────────────────────────────────────────

        /// <summary>初始状态 / 工程全新打开。</summary>
        public static BuildArtifact None() =>
            new BuildArtifact(BuildArtifactState.None, null, null, null);

        /// <summary>BUILD 执行中。</summary>
        public static BuildArtifact InProgress() =>
            new BuildArtifact(BuildArtifactState.InProgress, null, null, null);

        /// <summary>BUILD 成功：持有 prefab 路径 + layout 拉取时间戳。</summary>
        /// <exception cref="ArgumentException"><paramref name="prefabPath"/> 为 null/空</exception>
        public static BuildArtifact Ready(string prefabPath, DateTime pulledAtUtc)
        {
            if (string.IsNullOrWhiteSpace(prefabPath))
                throw new ArgumentException("prefabPath 不能为 null/空/仅空白", nameof(prefabPath));
            return new BuildArtifact(BuildArtifactState.Ready, prefabPath, null, pulledAtUtc);
        }

        /// <summary>BUILD 失败：只带人类可读原因。</summary>
        /// <exception cref="ArgumentException"><paramref name="reason"/> 为 null/空</exception>
        public static BuildArtifact Failed(string reason)
        {
            if (string.IsNullOrWhiteSpace(reason))
                throw new ArgumentException("reason 不能为 null/空/仅空白", nameof(reason));
            return new BuildArtifact(BuildArtifactState.Failed, null, reason, null);
        }

        /// <summary>prefab 存在但过期（layout JSON 改动 / prefab 移位）。</summary>
        /// <exception cref="ArgumentException"><paramref name="prefabPath"/> 为 null/空</exception>
        public static BuildArtifact Stale(string prefabPath)
        {
            if (string.IsNullOrWhiteSpace(prefabPath))
                throw new ArgumentException("prefabPath 不能为 null/空/仅空白", nameof(prefabPath));
            return new BuildArtifact(BuildArtifactState.Stale, prefabPath, null, null);
        }

        /// <summary>prefab 已被删除；<paramref name="lastKnownPrefabPath"/> 仅供 UI 回溯展示。</summary>
        /// <exception cref="ArgumentException"><paramref name="lastKnownPrefabPath"/> 为 null/空</exception>
        public static BuildArtifact Missing(string lastKnownPrefabPath)
        {
            if (string.IsNullOrWhiteSpace(lastKnownPrefabPath))
                throw new ArgumentException("lastKnownPrefabPath 不能为 null/空/仅空白",
                    nameof(lastKnownPrefabPath));
            return new BuildArtifact(BuildArtifactState.Missing, lastKnownPrefabPath, null, null);
        }

        // ────────────────────────────────────────────────────────────
        // Equality（struct 默认逐字段，但显式实现避免 box + 支持 !=）
        // ────────────────────────────────────────────────────────────

        public bool Equals(BuildArtifact other) =>
            State == other.State &&
            PrefabPath == other.PrefabPath &&
            Reason == other.Reason &&
            Nullable.Equals(PulledAtUtc, other.PulledAtUtc);

        public override bool Equals(object obj) => obj is BuildArtifact a && Equals(a);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = (int)State;
                h = (h * 397) ^ (PrefabPath?.GetHashCode() ?? 0);
                h = (h * 397) ^ (Reason?.GetHashCode() ?? 0);
                h = (h * 397) ^ PulledAtUtc.GetHashCode();
                return h;
            }
        }

        public static bool operator ==(BuildArtifact a, BuildArtifact b) => a.Equals(b);
        public static bool operator !=(BuildArtifact a, BuildArtifact b) => !a.Equals(b);

        public override string ToString() =>
            State switch
            {
                BuildArtifactState.None => "BuildArtifact(None)",
                BuildArtifactState.InProgress => "BuildArtifact(InProgress)",
                BuildArtifactState.Ready => $"BuildArtifact(Ready, {PrefabPath}, pulledAt={PulledAtUtc:O})",
                BuildArtifactState.Failed => $"BuildArtifact(Failed, reason={Reason})",
                BuildArtifactState.Stale => $"BuildArtifact(Stale, {PrefabPath})",
                BuildArtifactState.Missing => $"BuildArtifact(Missing, lastKnown={PrefabPath})",
                _ => $"BuildArtifact(?{State})"
            };
    }
}
