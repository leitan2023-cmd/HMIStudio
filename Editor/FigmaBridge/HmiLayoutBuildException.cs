using System;
using System.IO;

namespace HmiStudio.FigmaBridge
{
    /// <summary>
    /// TD-S4-06-02（S4-08 清偿）· <see cref="HmiLayoutBuildService"/> 流水线里
    /// <b>未预期</b>异常的包装类型。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 分流契约：
    /// <list type="bullet">
    /// <item><b>已知失败集</b>——<see cref="FileNotFoundException"/> / <see cref="FormatException"/> /
    /// <see cref="InvalidDataException"/> / <see cref="ArgumentException"/> /
    /// <see cref="DirectoryNotFoundException"/> / <see cref="IOException"/>——
    /// 是 <see cref="HmiLayoutBuildService.BuildFromLayoutFile"/> xmldoc 上显式登记的失败路径，
    /// 由 service <b>原样透传</b>，调用方以具名 catch 单独处理。</item>
    /// <item><b>未知异常</b>（典型：<c>NullReferenceException</c> / <c>InvalidOperationException</c> /
    /// 断言失败 / 第三方库的 <c>InvalidCastException</c> 等）——service 捕获后包进本异常 +
    /// <c>InnerException</c> 保留原始堆栈再抛。调用方以 <c>catch (HmiLayoutBuildException)</c>
    /// 统一兜底，dialog 文案里自带 "Unexpected" 字样帮 QA 一眼区分"业务错 vs 代码 bug"。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 不吞异常：本异常永远携带 <see cref="Exception.InnerException"/> 指向原始异常，
    /// 调用方 <c>Debug.LogException(ex)</c> 时 Unity Console 会把 inner 堆栈一起展开，
    /// 与 bare <c>catch (Exception)</c> + <c>Debug.LogException</c> 相比信息量 ≥ 原方案。
    /// </para>
    /// <para>
    /// 设计源：TD-S4-06-02 清偿计划 step 2，S4-08 closeout 第 1 项落地。
    /// </para>
    /// </remarks>
    public class HmiLayoutBuildException : Exception
    {
        public HmiLayoutBuildException()
        {
        }

        public HmiLayoutBuildException(string message)
            : base(message)
        {
        }

        public HmiLayoutBuildException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
