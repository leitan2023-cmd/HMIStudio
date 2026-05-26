using System.Collections.Generic;
using UnityEngine;

namespace HmiStudio.Core
{
    // T-105-01-02：Events.cs 按事件归属拆分到 Core / Data / LogicFlowEditor
    // 留在 Core 的事件不依赖任何下游 assembly（无 AssetEntry / LogicGraph 引用），
    // 与 PADR-003 §1.2 拓扑（Core ⇒ Data ⇒ Ui ⇒ FigmaBridge / LogicFlow）一致。

    public readonly struct ThumbnailReadyEvent
    {
        public ThumbnailReadyEvent(string guid, Texture2D texture)
        {
            Guid = guid;
            Texture = texture;
        }
        public string Guid { get; }
        public Texture2D Texture { get; }
    }

    public readonly struct PreviewTextureReadyEvent
    {
        public PreviewTextureReadyEvent(Texture2D texture) => Texture = texture;
        public Texture2D Texture { get; }
    }

    public readonly struct ActionExecutedEvent
    {
        public ActionExecutedEvent(string actionName, string message)
        {
            ActionName = actionName;
            Message = message;
        }
        public string ActionName { get; }
        public string Message { get; }
    }

    public readonly struct ActionFailedEvent
    {
        public ActionFailedEvent(string actionName, string reason)
        {
            ActionName = actionName;
            Reason = reason;
        }
        public string ActionName { get; }
        public string Reason { get; }
    }

    public readonly struct ActionStatesChangedEvent { }

    public readonly struct ContextSuggestionsReadyEvent
    {
        public ContextSuggestionsReadyEvent(IReadOnlyList<string> suggestions) => Suggestions = suggestions;
        public IReadOnlyList<string> Suggestions { get; }
    }

    public readonly struct CommandResultReadyEvent
    {
        public CommandResultReadyEvent(string result) => Result = result;
        public string Result { get; }
    }

    public static class PreviewEvents
    {
        public static readonly EventChannel<PreviewTextureReadyEvent> TextureReady = new();
    }

    public static class ActionEvents
    {
        public static readonly EventChannel<ActionStatesChangedEvent> StatesChanged = new() { DebugLabel = "ActionEvents.StatesChanged" };
        public static readonly EventChannel<ActionExecutedEvent> Executed = new() { DebugLabel = "ActionEvents.Executed" };
        public static readonly EventChannel<ActionFailedEvent> Failed = new() { DebugLabel = "ActionEvents.Failed" };
    }

    public static class AIEvents
    {
        public static readonly EventChannel<ContextSuggestionsReadyEvent> SuggestionsReady = new();
        public static readonly EventChannel<CommandResultReadyEvent> CommandResult = new();
    }

    // ── 跨视图模式选择上下文事件 ──────────────────────────────────

    /// <summary>
    /// 选择上下文事件 — 由任意视图模式发布，InspectorPanelView 消费。
    /// 携带当前视图模式下选中的摘要信息，不依赖特定状态对象。
    /// </summary>
    public readonly struct SelectionContextEvent
    {
        public SelectionContextEvent(
            string sourceMode,
            string title,
            string subtitle,
            string detail,
            string actionHint,
            Texture2D preview = null)
        {
            SourceMode = sourceMode;
            Title = title;
            Subtitle = subtitle;
            Detail = detail;
            ActionHint = actionHint;
            Preview = preview;
        }

        /// <summary>来源模式标识：AssetBrowser, BatchReplace, SceneBuilder, VehicleSetup</summary>
        public string SourceMode { get; }
        /// <summary>主标题（如资产名、模板名、目标对象名）</summary>
        public string Title { get; }
        /// <summary>副标题（如类型、分类）</summary>
        public string Subtitle { get; }
        /// <summary>详细信息（多行，如路径、配置摘要）</summary>
        public string Detail { get; }
        /// <summary>操作提示（如 "选择候选材质以启用替换"）</summary>
        public string ActionHint { get; }
        /// <summary>预览图（可选）</summary>
        public Texture2D Preview { get; }
    }

    /// <summary>
    /// 选择上下文清除事件 — 当切换视图模式或取消选择时发布。
    /// </summary>
    public readonly struct SelectionContextClearedEvent
    {
        public SelectionContextClearedEvent(string sourceMode, string emptyMessage)
        {
            SourceMode = sourceMode;
            EmptyMessage = emptyMessage;
        }

        public string SourceMode { get; }
        public string EmptyMessage { get; }
    }

    public static class SelectionEvents
    {
        public static readonly EventChannel<SelectionContextEvent> ContextChanged = new();
        public static readonly EventChannel<SelectionContextClearedEvent> ContextCleared = new();
    }
}
