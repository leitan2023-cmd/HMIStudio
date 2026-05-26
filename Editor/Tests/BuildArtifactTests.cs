using System;
using HmiStudio.Data;
using NUnit.Framework;

namespace HmiStudio.Tests
{
    /// <summary>
    /// S4-06 · BuildArtifact readonly struct 不可变性 + 工厂约束 单测。
    /// </summary>
    public sealed class BuildArtifactTests
    {
        // ─────────────── 工厂：字段组合合法性 ───────────────

        [Test]
        public void None_HasExpectedFields()
        {
            var a = BuildArtifact.None();
            Assert.AreEqual(BuildArtifactState.None, a.State);
            Assert.IsNull(a.PrefabPath);
            Assert.IsNull(a.Reason);
            Assert.IsFalse(a.PulledAtUtc.HasValue);
        }

        [Test]
        public void InProgress_HasExpectedFields()
        {
            var a = BuildArtifact.InProgress();
            Assert.AreEqual(BuildArtifactState.InProgress, a.State);
            Assert.IsNull(a.PrefabPath);
            Assert.IsNull(a.Reason);
            Assert.IsFalse(a.PulledAtUtc.HasValue);
        }

        [Test]
        public void Ready_CarriesPathAndTimestamp()
        {
            var ts = new DateTime(2026, 4, 22, 12, 34, 56, DateTimeKind.Utc);
            var a = BuildArtifact.Ready("Assets/HMI_Layouts/Foo.prefab", ts);
            Assert.AreEqual(BuildArtifactState.Ready, a.State);
            Assert.AreEqual("Assets/HMI_Layouts/Foo.prefab", a.PrefabPath);
            Assert.IsNull(a.Reason);
            Assert.AreEqual(ts, a.PulledAtUtc);
        }

        [Test]
        public void Ready_NullOrEmptyPath_Throws()
        {
            var ts = DateTime.UtcNow;
            Assert.Throws<ArgumentException>(() => BuildArtifact.Ready(null, ts));
            Assert.Throws<ArgumentException>(() => BuildArtifact.Ready("", ts));
            Assert.Throws<ArgumentException>(() => BuildArtifact.Ready("   ", ts));
        }

        [Test]
        public void Failed_CarriesReason()
        {
            var a = BuildArtifact.Failed("schema 错误");
            Assert.AreEqual(BuildArtifactState.Failed, a.State);
            Assert.IsNull(a.PrefabPath);
            Assert.AreEqual("schema 错误", a.Reason);
            Assert.IsFalse(a.PulledAtUtc.HasValue);
        }

        [Test]
        public void Failed_NullOrEmptyReason_Throws()
        {
            Assert.Throws<ArgumentException>(() => BuildArtifact.Failed(null));
            Assert.Throws<ArgumentException>(() => BuildArtifact.Failed(""));
            Assert.Throws<ArgumentException>(() => BuildArtifact.Failed("   "));
        }

        [Test]
        public void Stale_HoldsPath()
        {
            var a = BuildArtifact.Stale("Assets/HMI_Layouts/Old.prefab");
            Assert.AreEqual(BuildArtifactState.Stale, a.State);
            Assert.AreEqual("Assets/HMI_Layouts/Old.prefab", a.PrefabPath);
            Assert.IsNull(a.Reason);
            Assert.IsFalse(a.PulledAtUtc.HasValue);
        }

        [Test]
        public void Missing_HoldsLastKnownPath()
        {
            var a = BuildArtifact.Missing("Assets/HMI_Layouts/Gone.prefab");
            Assert.AreEqual(BuildArtifactState.Missing, a.State);
            Assert.AreEqual("Assets/HMI_Layouts/Gone.prefab", a.PrefabPath);
            Assert.IsNull(a.Reason);
            Assert.IsFalse(a.PulledAtUtc.HasValue);
        }

        // ─────────────── Equality：逐字段 value semantics ───────────────

        [Test]
        public void Equals_SameFactoryCallsEqual()
        {
            var ts = new DateTime(2026, 4, 22, 0, 0, 0, DateTimeKind.Utc);
            var a = BuildArtifact.Ready("p", ts);
            var b = BuildArtifact.Ready("p", ts);
            Assert.IsTrue(a.Equals(b));
            Assert.IsTrue(a == b);
            Assert.IsFalse(a != b);
            Assert.AreEqual(a.GetHashCode(), b.GetHashCode());
        }

        [Test]
        public void Equals_DifferentStateNotEqual()
        {
            Assert.IsFalse(BuildArtifact.None() == BuildArtifact.InProgress());
            Assert.IsTrue(BuildArtifact.None() != BuildArtifact.InProgress());
        }

        [Test]
        public void Equals_DifferentPathNotEqual()
        {
            var ts = DateTime.UtcNow;
            Assert.IsFalse(BuildArtifact.Ready("a", ts) == BuildArtifact.Ready("b", ts));
        }

        [Test]
        public void Equals_DifferentTimestampNotEqual()
        {
            Assert.IsFalse(
                BuildArtifact.Ready("p", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)) ==
                BuildArtifact.Ready("p", new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc)));
        }

        [Test]
        public void ToString_ShowsState()
        {
            StringAssert.Contains("None", BuildArtifact.None().ToString());
            StringAssert.Contains("Ready", BuildArtifact.Ready("p", DateTime.UtcNow).ToString());
            StringAssert.Contains("Failed", BuildArtifact.Failed("oops").ToString());
        }
    }
}
