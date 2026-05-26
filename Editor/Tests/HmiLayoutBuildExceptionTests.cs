using System;
using HmiStudio.FigmaBridge;
using NUnit.Framework;

namespace HmiStudio.Tests
{
    /// <summary>
    /// TD-S4-06-02（S4-08 清偿）· <see cref="HmiLayoutBuildException"/> 构造器契约单测。
    ///
    /// <para>
    /// 降级范围（TD-S4-08-02）：本测试只覆盖 ctor 的"Message / InnerException 引用保留 / null 合法"
    /// 三条契约；service-level wrap 的 E2E 路径（非 whitelist 异常由 <see cref="HmiLayoutBuildService.BuildFromLayoutFile"/>
    /// 实际兜底包装）未覆盖。原因：系统输入校验层 robust 到无法 deterministic 触发非 whitelist
    /// 异常——reader/writer 把 IR 层 garbage 拦死，能穿过 reader 的 IR 触发的 Unity API 异常
    /// （<c>ArgumentException</c> / <c>IOException</c> 等）都在 whitelist 里走 <c>throw;</c> 透传路径。
    /// 详见 Documentation~/sprints/sprint-4/tech-debt.md#td-s4-08-02。
    /// </para>
    ///
    /// <para>
    /// ctor 契约虽然一眼看上去是 <see cref="Exception(string, Exception)"/> 的 passthrough，
    /// 但"诊断信息保留"是 TD-S4-06-02 的核心 DoD（InnerException 不能丢），
    /// 用单测钉住契约是对 Sprint 4 流程问题（TD-S4-08-01）的最小补偿。
    /// </para>
    /// </summary>
    public sealed class HmiLayoutBuildExceptionTests
    {
        [Test]
        public void HmiLayoutBuildException_Constructor_PreservesInnerReference()
        {
            // ── ① Message 原样保留 ──
            var innerEx = new InvalidOperationException("inner-diagnostic");
            var ex = new HmiLayoutBuildException("wrap-msg", innerEx);
            Assert.AreEqual("wrap-msg", ex.Message,
                "ctor 应把 message 原样转给 base，外层包装信息不应被改写");

            // ── ② InnerException 引用保留（是"==同一对象"，不是"Equals 同值"）──
            // 引用保留是 TD-S4-06-02 的硬性 DoD：Console / 日志上游依赖
            // ex.InnerException.StackTrace == innerEx.StackTrace 的身份等价。
            Assert.AreSame(innerEx, ex.InnerException,
                "InnerException 必须是构造入参原始引用（引用相等），" +
                "不能被 clone / copy / 重新 new，否则丢失原始堆栈");

            // ── ③ null inner 合法（消费方在边界场景可能传 null）──
            Assert.DoesNotThrow(() => new HmiLayoutBuildException("msg-only", null),
                "(message, null) 构造应合法，与 System.Exception(string, Exception) 契约对齐");
            var exNullInner = new HmiLayoutBuildException("msg-only", null);
            Assert.IsNull(exNullInner.InnerException,
                "传 null 时 InnerException 必须也是 null，不能自造一个 wrapper");
            Assert.AreEqual("msg-only", exNullInner.Message);
        }
    }
}
