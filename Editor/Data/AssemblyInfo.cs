using System.Runtime.CompilerServices;

// T-105-01-02 · PADR-003 §1.2 反向依赖修复配套：让 FigmaBridge 桥能访问 Data 内部 Handle* 方法。
//
// WorkspaceState 暴露了 3 个 internal 方法
//   HandlePrefabDeleted / HandlePrefabMoved / HandleLayoutJsonDeleted
// 给 BuildArtifactStateBridge（位于 HmiStudio.FigmaBridge assembly）调用。
// 这 3 个方法故意 internal：它们是"watcher → state"的胶水路径，不是公开 API；
// 但跨 assembly 边界后必须显式 InternalsVisibleTo 才能被外部 assembly 看到。
//
// 同时也对 HmiStudio.Tests 暴露——Tests 历史上有断言 internal 字段的需求。
[assembly: InternalsVisibleTo("HmiStudio.FigmaBridge")]
[assembly: InternalsVisibleTo("HmiStudio.Tests")]
