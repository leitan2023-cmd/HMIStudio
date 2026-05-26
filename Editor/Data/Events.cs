using System.Collections.Generic;
using HmiStudio.Core;

namespace HmiStudio.Data
{
    // T-105-01-02：从 Core/Events.cs 拆出 — 这些事件依赖 AssetEntry，
    // 物理位于 Data 层，避免 Core 反向 using Data 破坏 PADR-003 §1.2 拓扑。

    public readonly struct FilteredAssetsChangedEvent
    {
        public FilteredAssetsChangedEvent(IReadOnlyList<AssetEntry> assets) => Assets = assets;
        public IReadOnlyList<AssetEntry> Assets { get; }
    }

    /// <summary>
    /// 资产依赖解析完成事件。
    /// DependencyController 异步解析资产依赖后发布，DependencyPanelView 消费。
    /// </summary>
    public readonly struct AssetDepsResolvedEvent
    {
        public AssetDepsResolvedEvent(string guid, IReadOnlyList<string> dependencyPaths)
        {
            Guid = guid;
            DependencyPaths = dependencyPaths;
        }

        public string Guid { get; }
        public IReadOnlyList<string> DependencyPaths { get; }
    }

    public static class AssetEvents
    {
        public static readonly EventChannel<FilteredAssetsChangedEvent> FilteredChanged = new();
        public static readonly EventChannel<ThumbnailReadyEvent> ThumbnailReady = new();
    }

    public static class DependencyEvents
    {
        public static readonly EventChannel<AssetDepsResolvedEvent> AssetResolved = new();
    }
}
