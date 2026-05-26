// ═══════════════════════════════════════════════════════════════════════════
//  S4-03b-followup · JsonUtility 5-probe 实测
//  ───────────────────────────────────────────────────────────────────────────
//  目的：为 ADR-003（IR 序列化策略）提供硬证据，回答一个问题：
//
//      "JsonUtility 对 v1 IR 是 **完全不可用** 还是 **部分字段不够用**？"
//
//  每个 probe 只攻一个关键难点。编译通过几个算几个；不通过的按原计划"注释掉 +
//  记 COMPILATION FAILED"处理。结果（含输出 JSON 原文）由 Test Runner 生
//  成，抄回 `Documentation~/sprints/sprint-4/adr-003-jsonutility-probe-results.md` 的
//  Actual 列。
//
//  运行方法：Unity → Window → General → Test Runner → EditMode → Run All。
//  关注本文件 5 个 [Test]（Probe1 已在源码注释，无对应 [Test]）。
// ═══════════════════════════════════════════════════════════════════════════

using System;
using NUnit.Framework;
using UnityEngine;

namespace HmiStudio.Tests
{
    /// <summary>
    /// 注意：本文件 <b>不依赖</b> <see cref="HmiStudio.FigmaBridge.HmiLayoutIr"/>。
    /// 这里写的是 IR 的一个<b>"假如走 JsonUtility 会长什么样"</b>的克隆面，
    /// 目的是把 JsonUtility 的行为和我们真实的 reader / writer 解耦测。
    /// </summary>
    public sealed class HmiLayoutIrJsonUtilityProbe
    {
        // ───────────────────────────────────────────────────────────────────
        // Probe 1 · 顶层 $schema 字段名
        // ───────────────────────────────────────────────────────────────────
        // 预期（Predicted from C# 语言规范 · ECMA-334 §7.4.3 Identifiers）：
        //   C# 标识符起首字符必须是 Letter / Underscore，后续字符必须是
        //   Letter / Digit / Underscore / Formatting / ConnectorPunctuation。
        //   '$' (U+0024 Dollar Sign) 属于 Sc (Currency Symbol)，**不在**允许集合。
        //   故 `public string $schema;` 在 C# 编译期即被拒绝，JsonUtility 都没机会参与。
        //
        // 实测动作：把下面这段取消注释就能观察 CS1003 / CS1513 或等价编译错。
        //
        // [Serializable]
        // private class Probe1_SchemaField_Raw
        // {
        //     public string $schema;   // <-- COMPILATION FAILED: CS1003 ("; 应为")
        // }
        //
        // 逃生阀候选（也不可行）：
        //   public string @$schema;     // @ 前缀只对 reserved keyword 生效，不放宽 $
        //   public string _schema;       // 字段名改了，但 JSON key 必须是 "$schema"
        //                                 // JsonUtility 没有 [JsonProperty("...")] 机制
        //                                 // （那是 Newtonsoft 的特性，见 ADR-003 Alternatives 段）
        //
        // 结论：**JsonUtility 无法表达 `"$schema"` 顶层字段**。此为语言级阻塞，不是
        // JsonUtility 的运行时行为；但由于 JsonUtility 强依赖 [Serializable]/字段名
        // == JSON key 的 1:1 映射，没有 workaround。

        [Test]
        public void Probe1_SchemaField_CannotBeExpressedInCSharp()
        {
            // 本测试不需要断言运行时行为，只是 fixation point：
            // 如果未来有人把上面注释解开并声称"能编译"，CI 应立刻注意到。
            // 这里记录 C# 语言规范的硬结论。
            Assert.Pass(
                "C# 标识符禁止 '$' 起首或内嵌（ECMA-334 §7.4.3）。" +
                "JsonUtility 字段名 == JSON key 的 1:1 映射原则下，" +
                "无法表达 \"$schema\" 顶层字段。证据见本文件 Probe 1 段源码注释。");
        }

        // ───────────────────────────────────────────────────────────────────
        // Probe 2 · cornerRadius oneOf（int 或 int[]）
        // ───────────────────────────────────────────────────────────────────
        // 预期（Predicted from Unity Manual 2022.3 · Script Serialization）：
        //   Unity 序列化器只认 concrete type field，无 union / oneOf 语义。
        //   JsonUtility.ToJson 必定输出所有 public/SerializedField，**包括**默认值。
        //
        // 动作：定义一个节点，两个分支字段都声明，只设一个（模拟 uniform 分支）。
        // 验证：输出 JSON 是否同时包含两个 key；如果是，则违反 schema oneOf。

        [Serializable]
        private class Probe2_Node
        {
            public int cornerRadiusUniform = 24;
            public int[] cornerRadiusPerCorner;  // 留 null
        }

        [Test]
        public void Probe2_CornerRadiusOneOf_ForcesBothKeysInOutput()
        {
            var node = new Probe2_Node { cornerRadiusUniform = 24, cornerRadiusPerCorner = null };
            string json = JsonUtility.ToJson(node);
            Debug.Log($"[Probe2] JsonUtility.ToJson output: {json}");
            // 预测：输出形如 {"cornerRadiusUniform":24,"cornerRadiusPerCorner":[]}
            // 即：null 数组被 JsonUtility 归一化为 [] 并照样发 key
            // 这违反 schema：schema 期望只发其中一个 key（oneOf）
            Assert.IsTrue(
                json.Contains("cornerRadiusUniform") && json.Contains("cornerRadiusPerCorner"),
                "预期 JsonUtility 同时输出两个分支字段；Actual: " + json);
        }

        // ───────────────────────────────────────────────────────────────────
        // Probe 3 · 可选字段缺省时不输出 key（image / cornerRadius）
        // ───────────────────────────────────────────────────────────────────
        // 预期（Predicted from Unity Manual 2022.3 · JsonUtility.ToJson）：
        //   ToJson always emits all public / SerializedField fields including
        //   their default values. There is no opt-out, no [JsonIgnore] equivalent.
        //   Reference: https://docs.unity3d.com/ScriptReference/JsonUtility.ToJson.html
        //
        // 动作：设置 image = null（我们希望 JSON 中完全不出现这个 key）。
        // 验证：输出 JSON 是否仍包含 "image":""（空字符串形式）。

        [Serializable]
        private class Probe3_Node
        {
            public string safeName = "Pad";
            public string image = null;   // 我们希望：JSON 里不发 key
        }

        [Test]
        public void Probe3_OptionalField_JsonUtility_AlwaysEmitsKey()
        {
            var node = new Probe3_Node();
            string json = JsonUtility.ToJson(node);
            Debug.Log($"[Probe3] JsonUtility.ToJson output: {json}");
            // 预测：输出形如 {"safeName":"Pad","image":""}
            Assert.IsTrue(
                json.Contains("\"image\""),
                "预期 JsonUtility 即使 image=null 也强制输出 key；Actual: " + json);
        }

        // ───────────────────────────────────────────────────────────────────
        // Probe 4 · DateTime 字段 + "yyyy-MM-ddTHH:mm:ssZ" 字面 Z 后缀
        // ───────────────────────────────────────────────────────────────────
        // 预期（Predicted from Unity Manual 2022.3 · Script Serialization）：
        //   Unity 序列化器不原生支持 System.DateTime —— 它把 DateTime 当 struct
        //   按 private fields 序列化，输出形如 {"dateData":637...} 或
        //   {"_ticks":...} —— 完全不是 ISO-8601 字符串。
        //   Reference: https://docs.unity3d.com/Manual/script-Serialization.html
        //
        // 动作：定义带 DateTime 的 DTO，序列化，看输出。
        // 验证：输出是否是 ISO-8601 字符串？（预测：不是）

        [Serializable]
        private class Probe4_Source
        {
            public string fileKey = "K";
            public DateTime pulledAt;
        }

        [Test]
        public void Probe4_DateTime_JsonUtility_DoesNotProduceIsoZString()
        {
            var src = new Probe4_Source
            {
                fileKey = "K",
                pulledAt = new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc)
            };
            string json = JsonUtility.ToJson(src);
            Debug.Log($"[Probe4] JsonUtility.ToJson output: {json}");
            // 预测：输出不含 "2026-04-22T14:32:07Z" 字符串
            Assert.IsFalse(
                json.Contains("2026-04-22T14:32:07Z"),
                "预期 JsonUtility 不会产生 ISO-Z 字符串；Actual: " + json);
        }

        // ───────────────────────────────────────────────────────────────────
        // Probe 5 · opacity 默认值 1f + JSON 中省略该字段
        // ───────────────────────────────────────────────────────────────────
        // 预期（Predicted from Unity Manual 2022.3 · JsonUtility.FromJson）：
        //   For JsonUtility.FromJson<T>, Unity 会创建一个 T 的新实例（走 C# 字段
        //   初始化器或默认值），然后把 JSON 中出现的字段赋上去。JSON 中**没出现**
        //   的字段保留实例化时的默认值（包括 `public float opacity = 1f;` 这种初始
        //   化器）。
        //   Reference: https://docs.unity3d.com/ScriptReference/JsonUtility.FromJson.html
        //   （注：JsonUtility.FromJsonOverwrite 的行为相同——缺席字段保留原值）
        //
        // 这是本轮唯一有争议的 probe：如果 Unity 实际把缺席字段 force reset 为 0，
        // 那么 ADR-003 的措辞要强化。预测 Unity 行为是"保留默认"。
        //
        // 动作：从 `{"safeName":"Pad"}`（缺 opacity 字段）反序列化，验证 opacity
        // 是否等于字段初始化器的 1f。

        [Serializable]
        private class Probe5_Node
        {
            public string safeName;
            public float opacity = 1f;   // C# 字段初始化器
        }

        [Test]
        public void Probe5_MissingField_KeepsCSharpFieldInitializerDefault()
        {
            string inputJson = "{\"safeName\":\"Pad\"}";
            var node = JsonUtility.FromJson<Probe5_Node>(inputJson);
            Debug.Log($"[Probe5] opacity after FromJson (missing field): {node.opacity}");
            // 预测：node.opacity == 1f（保留字段初始化器默认）
            Assert.AreEqual(1f, node.opacity,
                "预期 JsonUtility.FromJson 对缺席字段保留 C# 初始化器默认值；" +
                "Actual: " + node.opacity);
        }
    }
}
