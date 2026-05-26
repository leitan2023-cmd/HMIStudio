using System;
using System.IO;
using System.Reflection;
using HmiStudio.Data;
using HmiStudio.FigmaBridge;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace HmiStudio.Tests
{
    /// <summary>
    /// S4-06 · HmiLayoutBuildWatcher AssetPostprocessor 单测。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 策略：这里<b>不</b>走完整"创建 Assets/HMI_Layouts 下真实 prefab → AssetDatabase.DeleteAsset →
    /// 断言 event 触发"的 E2E fixture——这条路径依赖 Unity Editor 的 AssetDatabase pump，
    /// 在 NUnit EditMode 同一 frame 内 postprocess 是否真正跑完没有稳定保证（易 flaky）。
    /// </para>
    /// <para>
    /// 取而代之：
    /// <list type="number">
    /// <item>直接测试 <see cref="HmiLayoutBuildWatcher.IsTrackedPrefab"/> / <see cref="HmiLayoutBuildWatcher.IsLayoutJson"/>
    /// 两个路径 predicate（internal helper），覆盖边界</item>
    /// <item>通过 reflection 调用 <c>OnPostprocessAllAssets</c>（non-public static）直接塞入伪造路径数组，
    /// 验证事件分派逻辑，不经过 AssetDatabase</item>
    /// </list>
    /// </para>
    /// </remarks>
    public sealed class HmiLayoutBuildWatcherTests
    {
        // ════════════════════════════════════════════════════════════
        // Path predicate 边界
        // ════════════════════════════════════════════════════════════

        [Test]
        public void IsTrackedPrefab_AcceptsLayoutPrefab()
        {
            Assert.IsTrue(
                HmiLayoutBuildWatcher.IsTrackedPrefab("Assets/HMI_Layouts/Foo.prefab"));
            Assert.IsTrue(
                HmiLayoutBuildWatcher.IsTrackedPrefab("Assets/HMI_Layouts/Nested/Bar.prefab"));
        }

        [Test]
        public void IsTrackedPrefab_RejectsOther()
        {
            Assert.IsFalse(HmiLayoutBuildWatcher.IsTrackedPrefab(null));
            Assert.IsFalse(HmiLayoutBuildWatcher.IsTrackedPrefab(""));
            Assert.IsFalse(HmiLayoutBuildWatcher.IsTrackedPrefab("Assets/Other/Foo.prefab"));
            Assert.IsFalse(HmiLayoutBuildWatcher.IsTrackedPrefab("Assets/HMI_Layouts/Foo.asset"));
            Assert.IsFalse(HmiLayoutBuildWatcher.IsTrackedPrefab("Assets/HMI_Layouts/Foo.prefab.meta"));
            Assert.IsFalse(HmiLayoutBuildWatcher.IsTrackedPrefab("assets/hmi_layouts/foo.prefab"),
                "大小写严格：Unity 约定是 'Assets/...'，小写开头应 reject");
        }

        [Test]
        public void IsLayoutJson_MatchesFileName()
        {
            Assert.IsTrue(
                HmiLayoutBuildWatcher.IsLayoutJson("Assets/HMI_Import/Figma/X/hmi-layout.v1.json"));
            Assert.IsTrue(
                HmiLayoutBuildWatcher.IsLayoutJson("Assets/Something/else/hmi-layout.v1.json"));
        }

        [Test]
        public void IsLayoutJson_RejectsOther()
        {
            Assert.IsFalse(HmiLayoutBuildWatcher.IsLayoutJson(null));
            Assert.IsFalse(HmiLayoutBuildWatcher.IsLayoutJson(""));
            Assert.IsFalse(HmiLayoutBuildWatcher.IsLayoutJson("Assets/hmi-layout.v2.json"));
            Assert.IsFalse(HmiLayoutBuildWatcher.IsLayoutJson("Assets/hmi-layout.v1.json.meta"));
            Assert.IsFalse(HmiLayoutBuildWatcher.IsLayoutJson("Assets/some.json"));
        }

        // ════════════════════════════════════════════════════════════
        // 事件分派 · 通过 reflection 调 OnPostprocessAllAssets
        // ════════════════════════════════════════════════════════════

        static void InvokePostprocess(
            string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            var m = typeof(HmiLayoutBuildWatcher).GetMethod(
                "OnPostprocessAllAssets",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(m, "内部 OnPostprocessAllAssets 应存在");
            m.Invoke(null, new object[] { imported, deleted, moved, movedFrom });
        }

        [Test]
        public void OnPostprocess_FiresPrefabDeleted_ForTrackedPath()
        {
            string got = null;
            Action<string> h = p => got = p;
            HmiLayoutBuildWatcher.PrefabDeleted += h;
            try
            {
                InvokePostprocess(
                    imported: Array.Empty<string>(),
                    deleted: new[] { "Assets/HMI_Layouts/X.prefab", "Assets/Other/Y.prefab" },
                    moved: Array.Empty<string>(),
                    movedFrom: Array.Empty<string>());

                Assert.AreEqual("Assets/HMI_Layouts/X.prefab", got,
                    "Other/Y.prefab 不在 HMI_Layouts 下应被过滤");
            }
            finally { HmiLayoutBuildWatcher.PrefabDeleted -= h; }
        }

        [Test]
        public void OnPostprocess_FiresLayoutJsonDeleted()
        {
            string got = null;
            Action<string> h = p => got = p;
            HmiLayoutBuildWatcher.LayoutJsonDeleted += h;
            try
            {
                InvokePostprocess(
                    imported: Array.Empty<string>(),
                    deleted: new[]
                    {
                        "Assets/HMI_Import/Figma/F/hmi-layout.v1.json",
                        "Assets/HMI_Import/Figma/F/thumb.png",
                    },
                    moved: Array.Empty<string>(),
                    movedFrom: Array.Empty<string>());

                Assert.AreEqual("Assets/HMI_Import/Figma/F/hmi-layout.v1.json", got);
            }
            finally { HmiLayoutBuildWatcher.LayoutJsonDeleted -= h; }
        }

        [Test]
        public void OnPostprocess_FiresPrefabMoved_WithFromAndTo()
        {
            (string from, string to) got = (null, null);
            Action<string, string> h = (a, b) => got = (a, b);
            HmiLayoutBuildWatcher.PrefabMoved += h;
            try
            {
                InvokePostprocess(
                    imported: Array.Empty<string>(),
                    deleted: Array.Empty<string>(),
                    moved: new[] { "Assets/HMI_Layouts/New.prefab" },
                    movedFrom: new[] { "Assets/HMI_Layouts/Old.prefab" });

                Assert.AreEqual("Assets/HMI_Layouts/Old.prefab", got.from);
                Assert.AreEqual("Assets/HMI_Layouts/New.prefab", got.to);
            }
            finally { HmiLayoutBuildWatcher.PrefabMoved -= h; }
        }

        [Test]
        public void OnPostprocess_IgnoresUnrelatedPaths()
        {
            int deletedCount = 0, movedCount = 0, layoutCount = 0;
            Action<string> d = _ => deletedCount++;
            Action<string, string> m = (_, __) => movedCount++;
            Action<string> l = _ => layoutCount++;
            HmiLayoutBuildWatcher.PrefabDeleted += d;
            HmiLayoutBuildWatcher.PrefabMoved += m;
            HmiLayoutBuildWatcher.LayoutJsonDeleted += l;
            try
            {
                InvokePostprocess(
                    imported: new[] { "Assets/Random.cs" },
                    deleted: new[] { "Assets/Other/x.asset", "Assets/foo.prefab.meta" },
                    moved: new[] { "Assets/A/NewName.cs" },
                    movedFrom: new[] { "Assets/A/OldName.cs" });

                Assert.AreEqual(0, deletedCount);
                Assert.AreEqual(0, movedCount);
                Assert.AreEqual(0, layoutCount);
            }
            finally
            {
                HmiLayoutBuildWatcher.PrefabDeleted -= d;
                HmiLayoutBuildWatcher.PrefabMoved -= m;
                HmiLayoutBuildWatcher.LayoutJsonDeleted -= l;
            }
        }

        [Test]
        public void OnPostprocess_SubscriberExceptionDoesNotBreakOthers()
        {
            int other = 0;
            Action<string> bad = _ => throw new InvalidOperationException("injected");
            Action<string> good = _ => other++;
            HmiLayoutBuildWatcher.PrefabDeleted += bad;
            HmiLayoutBuildWatcher.PrefabDeleted += good;
            try
            {
                // SafeInvoke 内部 catch 并 LogException；NUnit 会把 LogError 当测试失败。
                // 用 LogAssert.Expect 忽略注入的异常日志。
                UnityEngine.TestTools.LogAssert.Expect(
                    LogType.Exception, new System.Text.RegularExpressions.Regex("injected"));

                InvokePostprocess(
                    imported: Array.Empty<string>(),
                    deleted: new[] { "Assets/HMI_Layouts/X.prefab" },
                    moved: Array.Empty<string>(),
                    movedFrom: Array.Empty<string>());

                Assert.AreEqual(1, other, "good handler 应仍被调用");
            }
            finally
            {
                HmiLayoutBuildWatcher.PrefabDeleted -= bad;
                HmiLayoutBuildWatcher.PrefabDeleted -= good;
            }
        }

        // ════════════════════════════════════════════════════════════
        // WorkspaceState 端到端 · 状态翻转
        // ════════════════════════════════════════════════════════════

        [Test]
        public void WorkspaceState_PrefabDeleted_FlipsReadyToMissing()
        {
            var state = new WorkspaceState();
            try
            {
                state.BuildArtifact.Value = BuildArtifact.Ready(
                    "Assets/HMI_Layouts/X.prefab",
                    new DateTime(2026, 4, 22, 0, 0, 0, DateTimeKind.Utc));

                InvokePostprocess(
                    imported: Array.Empty<string>(),
                    deleted: new[] { "Assets/HMI_Layouts/X.prefab" },
                    moved: Array.Empty<string>(),
                    movedFrom: Array.Empty<string>());

                Assert.AreEqual(BuildArtifactState.Missing, state.BuildArtifact.Value.State);
                Assert.AreEqual("Assets/HMI_Layouts/X.prefab", state.BuildArtifact.Value.PrefabPath,
                    "Missing 应保留最后已知路径");
            }
            finally { state.Dispose(); }
        }

        [Test]
        public void WorkspaceState_PrefabMoved_FlipsReadyToStale()
        {
            var state = new WorkspaceState();
            try
            {
                state.BuildArtifact.Value = BuildArtifact.Ready(
                    "Assets/HMI_Layouts/Old.prefab",
                    DateTime.UtcNow);

                InvokePostprocess(
                    imported: Array.Empty<string>(),
                    deleted: Array.Empty<string>(),
                    moved: new[] { "Assets/HMI_Layouts/New.prefab" },
                    movedFrom: new[] { "Assets/HMI_Layouts/Old.prefab" });

                Assert.AreEqual(BuildArtifactState.Stale, state.BuildArtifact.Value.State);
            }
            finally { state.Dispose(); }
        }

        [Test]
        public void WorkspaceState_LayoutJsonDeleted_FlipsReadyToStale()
        {
            var state = new WorkspaceState();
            try
            {
                state.BuildArtifact.Value = BuildArtifact.Ready(
                    "Assets/HMI_Layouts/X.prefab",
                    DateTime.UtcNow);

                InvokePostprocess(
                    imported: Array.Empty<string>(),
                    deleted: new[] { "Assets/HMI_Import/Figma/F/hmi-layout.v1.json" },
                    moved: Array.Empty<string>(),
                    movedFrom: Array.Empty<string>());

                Assert.AreEqual(BuildArtifactState.Stale, state.BuildArtifact.Value.State);
            }
            finally { state.Dispose(); }
        }

        [Test]
        public void WorkspaceState_Dispose_StopsReceivingEvents()
        {
            var state = new WorkspaceState();
            state.BuildArtifact.Value = BuildArtifact.Ready(
                "Assets/HMI_Layouts/X.prefab",
                DateTime.UtcNow);
            state.Dispose();

            InvokePostprocess(
                imported: Array.Empty<string>(),
                deleted: new[] { "Assets/HMI_Layouts/X.prefab" },
                moved: Array.Empty<string>(),
                movedFrom: Array.Empty<string>());

            Assert.AreEqual(BuildArtifactState.Ready, state.BuildArtifact.Value.State,
                "Dispose 后事件应被解绑，状态保持 Ready 不被覆盖");
        }

        [Test]
        public void WorkspaceState_MultipleInstances_EachReceivesEvent()
        {
            var s1 = new WorkspaceState();
            var s2 = new WorkspaceState();
            try
            {
                s1.BuildArtifact.Value = BuildArtifact.Ready("Assets/HMI_Layouts/X.prefab", DateTime.UtcNow);
                s2.BuildArtifact.Value = BuildArtifact.Ready("Assets/HMI_Layouts/X.prefab", DateTime.UtcNow);

                InvokePostprocess(
                    imported: Array.Empty<string>(),
                    deleted: new[] { "Assets/HMI_Layouts/X.prefab" },
                    moved: Array.Empty<string>(),
                    movedFrom: Array.Empty<string>());

                Assert.AreEqual(BuildArtifactState.Missing, s1.BuildArtifact.Value.State);
                Assert.AreEqual(BuildArtifactState.Missing, s2.BuildArtifact.Value.State);
            }
            finally
            {
                s1.Dispose();
                s2.Dispose();
            }
        }

        [Test]
        public void WorkspaceState_DisposeTwice_NoThrow()
        {
            var state = new WorkspaceState();
            Assert.DoesNotThrow(() => { state.Dispose(); state.Dispose(); });
        }

        [Test]
        public void WorkspaceState_EventOnNonMatchingPath_NoFlip()
        {
            var state = new WorkspaceState();
            try
            {
                state.BuildArtifact.Value = BuildArtifact.Ready(
                    "Assets/HMI_Layouts/X.prefab",
                    DateTime.UtcNow);

                // 删除不相关的 prefab —— BuildArtifact 不应变
                InvokePostprocess(
                    imported: Array.Empty<string>(),
                    deleted: new[] { "Assets/HMI_Layouts/OtherPrefab.prefab" },
                    moved: Array.Empty<string>(),
                    movedFrom: Array.Empty<string>());

                Assert.AreEqual(BuildArtifactState.Ready, state.BuildArtifact.Value.State);
                Assert.AreEqual("Assets/HMI_Layouts/X.prefab", state.BuildArtifact.Value.PrefabPath);
            }
            finally { state.Dispose(); }
        }
    }
}
