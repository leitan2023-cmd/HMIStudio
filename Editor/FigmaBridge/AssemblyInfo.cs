using System.Runtime.CompilerServices;

// T-105-01-02 · reviewer Should Fix #3 · 让 HmiStudio.Tests 程序集能访问 FigmaBridge 的 internal 成员。
//
// FigmaBridge 内被 Tests 直接 internal 访问的对象（截至 T-105-01-02）：
//   - HmiLayoutBuildWatcher.IsTrackedPrefab / IsLayoutJson 内部 helper
//   - HmiLayoutBuildException 内部构造细节
//   - LayoutManifestWriter 的纯函数 helper
//     （DedupeSafeName / RoundToInt / FormatOpacity / FormatUtcZ 等故意 internal 不 public）
//   - HmiSpriteImporterHelper 内部 path resolve helper
//   - LayoutManifestReader 内部 schema 校验 helper
//
// 故意分发到 FigmaBridge 而不是 Editor 顶层 AssemblyInfo：
//   asmdef 拆分后 InternalsVisibleTo 必须按 assembly 粒度声明（一个声明只暴露一个 assembly 的 internal）。
[assembly: InternalsVisibleTo("HmiStudio.Tests")]
