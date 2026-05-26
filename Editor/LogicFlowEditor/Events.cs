using HmiStudio.Core;
using HmiStudio.LogicFlow.Runtime;

namespace HmiStudio.LogicFlow
{
    // T-105-01-02：从 Core/Events.cs 拆出 — 这些事件依赖 LogicGraph（Runtime.Logic），
    // 物理位于 LogicFlow 层，避免 Core 反向 using Runtime.Logic 破坏 PADR-003 §1.2 拓扑。

    public readonly struct LogicGraphLoadedEvent
    {
        public LogicGraphLoadedEvent(LogicGraph graph) => Graph = graph;
        public LogicGraph Graph { get; }
    }

    public readonly struct LogicGraphChangedEvent { }

    public readonly struct LogicExecutionCompletedEvent
    {
        public LogicExecutionCompletedEvent(string triggerName, bool success)
        {
            TriggerName = triggerName;
            Success = success;
        }
        public string TriggerName { get; }
        public bool Success { get; }
    }

    public static class LogicEvents
    {
        public static readonly EventChannel<LogicGraphLoadedEvent> GraphLoaded = new() { DebugLabel = "LogicEvents.GraphLoaded" };
        public static readonly EventChannel<LogicGraphChangedEvent> GraphChanged = new() { DebugLabel = "LogicEvents.GraphChanged" };
        public static readonly EventChannel<LogicExecutionCompletedEvent> ExecutionCompleted = new() { DebugLabel = "LogicEvents.ExecutionCompleted" };
    }
}
