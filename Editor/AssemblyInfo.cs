using System.Runtime.CompilerServices;

// T-105-01-02 · 修正 InternalsVisibleTo 旧 assembly 名 → 新拆分后 HmiStudio.Tests。
//
// 本文件物理位于 Editor/ 顶层，归属 HmiStudio.Ui assembly（asmdef 在 Editor/HmiStudio.Ui.asmdef）。
// Ui 自己暴露给 Tests 的 internal 历史上没有真实使用点（旧版注释提的
// LayoutManifestWriter helper 实际属于 FigmaBridge assembly，已迁到 Editor/FigmaBridge/AssemblyInfo.cs）。
// 这里保留分发，避免未来 Ui 新增 internal 后又要回头加 InternalsVisibleTo。
[assembly: InternalsVisibleTo("HmiStudio.Tests")]
