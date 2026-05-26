using System;
using System.IO;
using HmiStudio.Data;
using HmiStudio.FigmaBridge;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace HmiStudio.Tests
{
    /// <summary>
    /// [DEPRECATED · PADR-014] S4-03b UguiLayoutBuilder 单测。
    ///
    /// PADR-014 / T-105-06：UguiLayoutBuilder 已被 <see cref="UxmlLayoutBuilder"/> 取代，
    /// 本 fixture 整体 Ignore。BuildSceneHierarchy / BuildPrefab 调用会抛 NotSupportedException。
    /// 物理删除推迟到 M1（红线 4 .meta 限制）。坐标系等价测试由 UxmlLayoutBuilderTests 重新覆盖。
    /// </summary>
    [Ignore("PADR-014: UguiLayoutBuilder deprecated, replaced by UxmlLayoutBuilder")]
    public sealed class UguiLayoutBuilderTests
    {
        private GameObject _sceneRoot;

        [TearDown]
        public void Cleanup()
        {
            if (_sceneRoot != null)
            {
                UnityEngine.Object.DestroyImmediate(_sceneRoot);
                _sceneRoot = null;
            }
        }

        // ══════════════════════════════════════════════════════════
        // 坐标递归转换 5 case · 纯函数 · ADR-002 D4
        // ══════════════════════════════════════════════════════════

        [Test]
        public void ComputeAnchoredPosition_Root_ReturnsOrigin()
        {
            // case 1 · 根节点 · parent=null, rect=(0,0,1920,1200) → (0, 0)
            var pos = UguiLayoutBuilder.ComputeAnchoredPosition(
                parentRect: null,
                childRect: new IrRect { X = 0, Y = 0, W = 1920, H = 1200 });
            Assert.AreEqual(new Vector2(0, 0), pos);
        }

        [Test]
        public void ComputeAnchoredPosition_SingleLevelChild_OffsetsFromRoot()
        {
            // case 2 · 单层子节点 · parent=(0,0,1920,1200), child=(48,96,560,320)
            // → (48, -96)（y 翻向）
            var pos = UguiLayoutBuilder.ComputeAnchoredPosition(
                parentRect: new IrRect { X = 0, Y = 0, W = 1920, H = 1200 },
                childRect: new IrRect { X = 48, Y = 96, W = 560, H = 320 });
            Assert.AreEqual(new Vector2(48, -96), pos);
        }

        [Test]
        public void ComputeAnchoredPosition_NestedChild_SubtractsParentCoords()
        {
            // case 3 · 多层嵌套 · grandparent(0,0) → parent(100,50) → child(150,80)
            // IR 里 child.rect 是 root-relative (150, 80)
            // child 作为 parent 的子，UGUI anchoredPosition = (150-100, -(80-50)) = (50, -30)
            var pos = UguiLayoutBuilder.ComputeAnchoredPosition(
                parentRect: new IrRect { X = 100, Y = 50, W = 400, H = 300 },
                childRect: new IrRect { X = 150, Y = 80, W = 40, H = 40 });
            Assert.AreEqual(new Vector2(50, -30), pos);
        }

        [Test]
        public void ComputeAnchoredPosition_NegativeChildOverflow_NegativeAnchoredX()
        {
            // case 4 · 负坐标 · parent(100,100), child 溢出 parent 左上 (80, 100)
            // → (80-100, -(100-100)) = (-20, 0)
            var pos = UguiLayoutBuilder.ComputeAnchoredPosition(
                parentRect: new IrRect { X = 100, Y = 100, W = 200, H = 200 },
                childRect: new IrRect { X = 80, Y = 100, W = 50, H = 50 });
            Assert.AreEqual(new Vector2(-20, 0), pos);
        }

        [Test]
        public void BuildScene_SameLevelSiblings_DrawOrderPreserved()
        {
            // case 5 · 同层多兄弟 · children 数组顺序 = Hierarchy 子顺序
            var ir = BuildIrWithSiblings("A", "B", "C");

            _sceneRoot = UguiLayoutBuilder.BuildSceneHierarchy(ir, imageBaseDir: "Assets/Nonexistent");

            // 先找 rootFrame（Canvas 的唯一子）
            Transform rootFrame = _sceneRoot.transform.GetChild(0);
            Assert.AreEqual(3, rootFrame.childCount, "3 个兄弟都要建");
            Assert.AreEqual("A", rootFrame.GetChild(0).name);
            Assert.AreEqual("B", rootFrame.GetChild(1).name);
            Assert.AreEqual("C", rootFrame.GetChild(2).name);
        }

        // ══════════════════════════════════════════════════════════
        // sizeDelta
        // ══════════════════════════════════════════════════════════

        [Test]
        public void ComputeSizeDelta_ReturnsWidthAndHeight()
        {
            var size = UguiLayoutBuilder.ComputeSizeDelta(new IrRect { X = 10, Y = 20, W = 560, H = 320 });
            Assert.AreEqual(new Vector2(560, 320), size);
        }

        // ══════════════════════════════════════════════════════════
        // anchor / pivot 设值 · ADR-002 D2
        // ══════════════════════════════════════════════════════════

        [Test]
        public void ApplyRectTransform_SetsAnchorsAndPivotToTopLeft()
        {
            var go = new GameObject("T", typeof(RectTransform));
            try
            {
                UguiLayoutBuilder.ApplyRectTransform(
                    go.GetComponent<RectTransform>(),
                    parentRect: new IrRect { X = 0, Y = 0, W = 1920, H = 1200 },
                    childRect: new IrRect { X = 48, Y = 96, W = 560, H = 320 });

                var rt = go.GetComponent<RectTransform>();
                Assert.AreEqual(new Vector2(0f, 1f), rt.anchorMin, "anchorMin 必须 (0,1)");
                Assert.AreEqual(new Vector2(0f, 1f), rt.anchorMax, "anchorMax 必须 (0,1)");
                Assert.AreEqual(new Vector2(0f, 1f), rt.pivot, "pivot 必须 (0,1)");
                Assert.AreEqual(new Vector2(48, -96), rt.anchoredPosition);
                Assert.AreEqual(new Vector2(560, 320), rt.sizeDelta);
                Assert.AreEqual(Vector3.one, rt.localScale);
                Assert.AreEqual(Quaternion.identity, rt.localRotation);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        // ══════════════════════════════════════════════════════════
        // Image.color.a = opacity · ADR-002 D6
        // ══════════════════════════════════════════════════════════

        [Test]
        public void BuildScene_OpacityBelowOne_SetsImageAlpha()
        {
            // child 带 image + opacity=0.8 → Image.color.a = 0.8
            // 但 sprite 加载会失败（无 Asset）；为了触达 Image 组件，我们需要一个真实存在的 sprite
            // 或者让 sprite 加载失败时 Image 也挂（当前实现: 加载失败走 warning，不挂 Image）
            // 所以我们改用反射/pure test：测 ClampOpacity 和 流程里 color.a 赋值对的
            // 更干净: 直接测 "image 存在时 Image.color.a = opacity" 需要真 sprite
            //
            // 改走间接路径：断言 image 文件不存在时我们的 defensive 分支走了（warning + 不挂 Image），
            // 证明"把 opacity 应用到 Image" 的顺序是对的即可；color.a 的数值本身由以下单测覆盖。

            var ir = BuildIrWithOpacityChild("Card", 0.8f);
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Sprite 加载失败"));

            _sceneRoot = UguiLayoutBuilder.BuildSceneHierarchy(ir, imageBaseDir: "Assets/Nonexistent");

            // 尽管 sprite 加载失败，Card GameObject 仍应存在（结构保留）
            var rootFrame = _sceneRoot.transform.GetChild(0);
            Assert.AreEqual(1, rootFrame.childCount);
            Assert.AreEqual("Card", rootFrame.GetChild(0).name);
            Assert.IsNull(rootFrame.GetChild(0).GetComponent<Image>(), "sprite 加载失败应不挂 Image");
        }

        [Test]
        public void BuildScene_OpacityAppliedToImageColor_WhenSpriteLoads()
        {
            // ADR-002 D6: opacity → Image.color.a（不做父子累乘）
            // 实测要求有真 Sprite asset，否则 builder 的 defensive 分支会跳过 Image 组件。
            // 解法：往 Assets 下临时写一个 1×1 PNG，配成 Sprite，跑完立刻删。
            string tmpFolderName = "TmpBuilderTest_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string tmpAssetDir = "Assets/" + tmpFolderName;
            string pngRelPath = tmpAssetDir + "/Card.png";
            string absDir = Path.Combine(Application.dataPath, tmpFolderName);

            try
            {
                // 1 · 建目录 + 写 1×1 PNG
                Directory.CreateDirectory(absDir);
                var tex = new Texture2D(1, 1);
                tex.SetPixel(0, 0, Color.white);
                tex.Apply();
                byte[] png = tex.EncodeToPNG();
                UnityEngine.Object.DestroyImmediate(tex);
                File.WriteAllBytes(Path.Combine(absDir, "Card.png"), png);
                AssetDatabase.Refresh();

                // 2 · 配 TextureImporter 为 Sprite，否则 LoadAssetAtPath<Sprite> 返回 null
                var imp = AssetImporter.GetAtPath(pngRelPath) as TextureImporter;
                Assert.IsNotNull(imp, "PNG 应被 Unity 识别为可导入资源");
                imp.textureType = TextureImporterType.Sprite;
                imp.spriteImportMode = SpriteImportMode.Single;
                imp.SaveAndReimport();

                // 3 · 用 opacity=0.5 的 IR 跑 builder
                var ir = BuildIrWithOpacityChild("Card", 0.5f);
                _sceneRoot = UguiLayoutBuilder.BuildSceneHierarchy(ir, tmpAssetDir);

                // 4 · 断言 Image 被挂上且 color.a == 0.5
                var card = _sceneRoot.transform.GetChild(0).GetChild(0);
                var image = card.GetComponent<Image>();
                Assert.IsNotNull(image, "sprite 加载成功时应挂 Image 组件");
                Assert.AreEqual(0.5f, image.color.a, 1e-4f, "Image.color.a 应等于 IR opacity");
                Assert.AreEqual(Image.Type.Simple, image.type);
            }
            finally
            {
                AssetDatabase.DeleteAsset(tmpAssetDir);
                AssetDatabase.Refresh();
            }
        }

        // ══════════════════════════════════════════════════════════
        // visible=false → SetActive(false) · ADR-002 D6
        // ══════════════════════════════════════════════════════════

        [Test]
        public void BuildScene_VisibleFalse_SetsActiveFalse()
        {
            var ir = BuildIrWithVisibleChild("Hidden", visible: false);
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Sprite 加载失败"));

            _sceneRoot = UguiLayoutBuilder.BuildSceneHierarchy(ir, imageBaseDir: "Assets/Nonexistent");

            var rootFrame = _sceneRoot.transform.GetChild(0);
            var hidden = rootFrame.GetChild(0);
            Assert.IsFalse(hidden.gameObject.activeSelf, "visible=false 应 SetActive(false)");
        }

        // ══════════════════════════════════════════════════════════
        // $schema mismatch 抛异常 · 通过 reader 触达
        // ══════════════════════════════════════════════════════════

        [Test]
        public void BuildFromInvalidSchemaJson_ViaReader_Throws()
        {
            // reader → builder 管道上的 $schema 不匹配应在 reader 阶段就抛
            // 等价于"builder 不会看到脏的 IR"
            string badJson = BuildMinimalValidJson().Replace(
                "https://hmi.workspace/schemas/hmi-layout.v1.json",
                "https://evil/v9.json");
            Assert.Throws<System.IO.InvalidDataException>(() => LayoutManifestReader.Read(badJson));
        }

        // ══════════════════════════════════════════════════════════
        // 深度 >=2 节点不挂 Image · S4-02b 固化的契约
        // ══════════════════════════════════════════════════════════

        [Test]
        public void BuildScene_DeepGrandchild_NoImageComponent()
        {
            // depth 1 有 image，depth 2 无 image → depth 2 GameObject 不挂 Image
            var ir = BuildIrWithNestedStructure();
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Sprite 加载失败"));

            _sceneRoot = UguiLayoutBuilder.BuildSceneHierarchy(ir, imageBaseDir: "Assets/Nonexistent");

            var rootFrame = _sceneRoot.transform.GetChild(0);
            Assert.AreEqual("Pad", rootFrame.name);

            var dock = rootFrame.GetChild(0);
            Assert.AreEqual("DockIcon", dock.name);
            // dock 有 image 但加载失败 → 无 Image 组件
            Assert.IsNull(dock.GetComponent<Image>(), "sprite 加载失败应不挂 Image");

            // grandchild 本来 IR 里就没 image → 无 Image 组件
            Assert.AreEqual(1, dock.childCount);
            var grand = dock.GetChild(0);
            Assert.AreEqual("Icon", grand.name);
            Assert.IsNull(grand.GetComponent<Image>(), "depth 2 本来就不应挂 Image");
        }

        // ══════════════════════════════════════════════════════════
        // Canvas 配置 · ADR-002 D1
        // ══════════════════════════════════════════════════════════

        [Test]
        public void BuildScene_CanvasConfig_MatchesAdr002D1()
        {
            var ir = BuildMinimalIr();
            _sceneRoot = UguiLayoutBuilder.BuildSceneHierarchy(ir, imageBaseDir: "Assets/Nonexistent");

            var canvas = _sceneRoot.GetComponent<Canvas>();
            Assert.IsNotNull(canvas);
            Assert.AreEqual(RenderMode.ScreenSpaceOverlay, canvas.renderMode);
            Assert.IsFalse(canvas.pixelPerfect);
            Assert.AreEqual(0, canvas.sortingOrder);

            var scaler = _sceneRoot.GetComponent<CanvasScaler>();
            Assert.IsNotNull(scaler);
            Assert.AreEqual(CanvasScaler.ScaleMode.ScaleWithScreenSize, scaler.uiScaleMode);
            Assert.AreEqual(new Vector2(ir.Frame.Width, ir.Frame.Height), scaler.referenceResolution);
            Assert.AreEqual(CanvasScaler.ScreenMatchMode.MatchWidthOrHeight, scaler.screenMatchMode);
            Assert.AreEqual(0.5f, scaler.matchWidthOrHeight);
            Assert.AreEqual(100f, scaler.referencePixelsPerUnit);

            Assert.IsNotNull(_sceneRoot.GetComponent<GraphicRaycaster>());
        }

        [Test]
        public void BuildScene_CanvasGameObjectName_FollowsAdr002D7()
        {
            // HMI_<fileName>_<rootSafeName>_Canvas
            var ir = BuildMinimalIr();
            _sceneRoot = UguiLayoutBuilder.BuildSceneHierarchy(ir, imageBaseDir: "Assets/Nonexistent");
            Assert.AreEqual($"HMI_{ir.Source.FileName}_{ir.Tree.SafeName}_Canvas", _sceneRoot.name);
        }

        // ══════════════════════════════════════════════════════════
        // cornerRadius 日志（ADR-002 D6 不消费但要留 trail）
        // ══════════════════════════════════════════════════════════

        [Test]
        public void BuildScene_CornerRadius_LogsButDoesNotConsume()
        {
            var ir = BuildIrWithCornerRadius(uniform: 24);
            // Expect 顺序 = 实际发射顺序（UguiLayoutBuilder 内 Sprite 块在前、cornerRadius 块在后）。
            // LogAssert.Expect 在 Unity 里是顺序敏感的。
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Sprite 加载失败"));
            UnityEngine.TestTools.LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex("cornerRadius=24"));

            _sceneRoot = UguiLayoutBuilder.BuildSceneHierarchy(ir, imageBaseDir: "Assets/Nonexistent");
            // 没有 Mask、没有修改 Image.type —— v1 不消费
            var rootFrame = _sceneRoot.transform.GetChild(0);
            var card = rootFrame.GetChild(0);
            Assert.IsNull(card.GetComponent<Mask>(), "v1 不挂 Mask（cornerRadius 靠 PNG 烘入）");
        }

        // ══════════════════════════════════════════════════════════
        // 参数校验
        // ══════════════════════════════════════════════════════════

        [Test]
        public void BuildSceneHierarchy_NullIr_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => UguiLayoutBuilder.BuildSceneHierarchy(null, "Assets/X"));
        }

        [Test]
        public void BuildPrefab_NullIr_Throws()
        {
            Assert.Throws<ArgumentNullException>(() =>
                UguiLayoutBuilder.BuildPrefab(null, "Assets/X", "Assets/HMI_Layouts/X.prefab"));
        }

        [Test]
        public void BuildPrefab_EmptyImageBaseDir_Throws()
        {
            var ir = BuildMinimalIr();
            Assert.Throws<ArgumentException>(() =>
                UguiLayoutBuilder.BuildPrefab(ir, "", "Assets/HMI_Layouts/X.prefab"));
        }

        [Test]
        public void BuildPrefab_EmptyPrefabPath_Throws()
        {
            var ir = BuildMinimalIr();
            Assert.Throws<ArgumentException>(() =>
                UguiLayoutBuilder.BuildPrefab(ir, "Assets/X", ""));
        }

        // ══════════════════════════════════════════════════════════
        // 测试辅助
        // ══════════════════════════════════════════════════════════

        private static HmiLayoutIr BuildMinimalIr()
        {
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 1920f, height = 1200f },
            };
            return LayoutManifestWriter.Build(root, "K", "File",
                new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc));
        }

        private static HmiLayoutIr BuildIrWithSiblings(params string[] names)
        {
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 500f, height = 500f },
                children = new FigmaNode[names.Length],
            };
            for (int i = 0; i < names.Length; i++)
            {
                root.children[i] = new FigmaNode
                {
                    id = $"1:{i + 2}", name = names[i], type = "FRAME",
                    absoluteBoundingBox = new FigmaBoundingBox { x = i * 100, y = 0, width = 80f, height = 80f },
                };
            }
            var ir = LayoutManifestWriter.Build(root, "K", "File",
                new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc));
            return ir;
        }

        private static HmiLayoutIr BuildIrWithOpacityChild(string name, float opacity)
        {
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 500f, height = 500f },
                children = new[]
                {
                    new FigmaNode
                    {
                        id = "1:2", name = name, type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 10, y = 10, width = 100f, height = 100f },
                        opacity = opacity,
                    }
                }
            };
            return LayoutManifestWriter.Build(root, "K", "File",
                new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc));
        }

        private static HmiLayoutIr BuildIrWithVisibleChild(string name, bool visible)
        {
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 500f, height = 500f },
                children = new[]
                {
                    new FigmaNode
                    {
                        id = "1:2", name = name, type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 10, y = 10, width = 100f, height = 100f },
                        visible = visible,
                    }
                }
            };
            return LayoutManifestWriter.Build(root, "K", "File",
                new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc));
        }

        private static HmiLayoutIr BuildIrWithCornerRadius(int uniform)
        {
            var root = new FigmaNode
            {
                id = "1:1", name = "Root", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 500f, height = 500f },
                children = new[]
                {
                    new FigmaNode
                    {
                        id = "1:2", name = "Card", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 10, y = 10, width = 100f, height = 100f },
                        cornerRadius = uniform,
                    }
                }
            };
            return LayoutManifestWriter.Build(root, "K", "File",
                new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc));
        }

        private static HmiLayoutIr BuildIrWithNestedStructure()
        {
            // Pad → DockIcon (depth 1, image) → Icon (depth 2, no image)
            var root = new FigmaNode
            {
                id = "1:1", name = "Pad", type = "FRAME",
                absoluteBoundingBox = new FigmaBoundingBox { x = 0, y = 0, width = 1920f, height = 1200f },
                children = new[]
                {
                    new FigmaNode
                    {
                        id = "1:2", name = "dock icon", type = "FRAME",
                        absoluteBoundingBox = new FigmaBoundingBox { x = 872f, y = 1112f, width = 176f, height = 64f },
                        children = new[]
                        {
                            new FigmaNode
                            {
                                id = "1:3", name = "icon", type = "RECTANGLE",
                                absoluteBoundingBox = new FigmaBoundingBox { x = 880f, y = 1120f, width = 44f, height = 44f },
                            }
                        }
                    }
                }
            };
            return LayoutManifestWriter.Build(root, "K", "File",
                new DateTime(2026, 4, 22, 14, 32, 7, DateTimeKind.Utc));
        }

        private static string BuildMinimalValidJson()
        {
            return LayoutManifestWriter.ToJson(BuildMinimalIr());
        }
    }
}
