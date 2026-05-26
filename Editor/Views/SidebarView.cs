using System;
using System.Collections.Generic;
using UnityEngine.UIElements;
using HmiStudio.Ui.Controllers;
using HmiStudio.Core;
using HmiStudio.Data;
using HmiStudio.Ui.Services;

namespace HmiStudio.Ui.Views
{
    /// <summary>
    /// 侧边栏 — 按 Pipeline 四段组织：Import / Standardize / Build / Export。
    ///
    /// Alpha 收口要点：
    ///   1. 一级导航与 PipelineStage 一一对应，点击分段标题 / 子项会同步 State.CurrentStage
    ///   2. Asset Browser 只有一种入口：Standardize 段下的唯一二级条目
    ///   3. Logic Flow 从 Sidebar 下线，挪到 Window/HMI Studio/Experimental 菜单
    ///   4. 资产分类筛选从 Sidebar 移除，归并到 Asset Browser 视图内部
    ///   5. 首页（Launch Pad）按钮 + 底部环境状态卡片保留
    /// </summary>
    public sealed class SidebarView
    {
        private readonly VisualElement _root;
        private readonly Dictionary<ViewMode, VisualElement> _toolEntries = new();
        private readonly Dictionary<PipelineStage, VisualElement> _stageSections = new();
        // S2-04 Step 3：每段 header 上的轻量"已完成"标记（✓），跟随各段 StageStatus 变化
        private readonly Dictionary<PipelineStage, Label> _stageDoneChips = new();
        private WorkspaceState _state;
        private AssetBrowserController _assetBrowserController;

        // 资产浏览器计数（Standardize 段唯一计数）
        private Label _assetBrowserCount;

        // 环境状态
        private Label _envStatusLabel;

        public SidebarView(VisualElement root) => _root = root;

        private bool _initialized;

        public void Bind(WorkspaceState state, AssetBrowserController assetBrowserController)
        {
            if (_root == null) return;
            _state = state;
            _assetBrowserController = assetBrowserController;

            RebuildSidebar();

            // 首次 FilteredChanged → 刷新计数
            AssetEvents.FilteredChanged.Subscribe(_ =>
            {
                if (!_initialized)
                {
                    _initialized = true;
                    RefreshCounts();
                }
            });

            // 资产总数变化 → 刷新 Asset Browser 计数
            state.TotalAssetCount.Changed += (_, __) => RefreshCounts();

            // ViewMode 变化 → 高亮当前工具
            state.CurrentViewMode.Changed += (_, mode) => RefreshActiveMode(mode);

            // PipelineStage 变化 → 高亮当前段
            state.CurrentStage.Changed += (_, stage) => RefreshActiveStage(stage);

            // S2-04 Step 3：各段 Status 变化 → 刷新 header 右侧"已完成"标记
            //   当前阶段（.sidebar-stage-active）用左侧蓝色竖条表示
            //   已完成阶段（.sidebar-stage-done）用右侧淡色 ✓ 表示
            //   两者互不干扰、视觉语义最轻量
            state.ImportStatus.Changed += (_, __) => RefreshStageDoneMarkers();
            state.StandardizeStatus.Changed += (_, __) => RefreshStageDoneMarkers();
            state.BuildStatus.Changed += (_, __) => RefreshStageDoneMarkers();
            state.ExportStatus.Changed += (_, __) => RefreshStageDoneMarkers();

            // S4-06 · BuildArtifact（六态）补足 Build 段 chip 语义；BuildStatus（三态）仍保留作兼容。
            // Ready 时 "✓"，Stale 时 "!"，Failed 时 "✗"，Missing 时 "?"，None/InProgress 清空。
            state.BuildArtifact.Changed += (_, __) => RefreshBuildArtifactChip();

            // 依赖变化 → 刷新环境卡片
            state.EnvironmentReady.Changed += (_, __) => RefreshEnvStatus();
            state.CoreHealth.Changed += (_, __) => RefreshEnvStatus();

            // 初始状态
            RefreshActiveMode(state.CurrentViewMode.Value);
            RefreshActiveStage(state.CurrentStage.Value);
            RefreshStageDoneMarkers();
            RefreshBuildArtifactChip();
            RefreshEnvStatus();
        }

        private void RebuildSidebar()
        {
            if (_root == null) return;
            var state = _state;

            _root.Clear();
            _toolEntries.Clear();
            _stageSections.Clear();
            _stageDoneChips.Clear();

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            _root.Add(scroll);

            // ══ 第一层：首页 Launch Pad ══
            var homeGroup = new VisualElement();
            homeGroup.AddToClassList("sidebar-home-group");

            var homeBtn = new Button(() =>
            {
                state.CurrentViewMode.Value = ViewMode.Home;
            }) { text = "\u25C0  \u9996\u9875 Launch Pad" };
            homeBtn.AddToClassList("sidebar-home-btn");
            homeGroup.Add(homeBtn);
            scroll.Add(homeGroup);

            // ── 轻分隔 + 第二层小标题：工作流 Stages ──
            var stagesHeader = new Label("\u5DE5\u4F5C\u6D41 Stages");
            stagesHeader.AddToClassList("sidebar-stages-header");
            scroll.Add(stagesHeader);

            // ══ ① Import ══
            var importSec = CreateStageSection(PipelineStage.Import, "IMPORT", "\u5BFC\u5165");
            importSec.Add(CreateToolEntry(ViewMode.Import,
                "Import \u5DE5\u4F5C\u533A",
                "\u626B\u63CF\u5DE5\u7A0B\u8D44\u6E90\u6216\u4ECE Figma \u62C9\u53D6",
                () =>
                {
                    state.CurrentStage.Value = PipelineStage.Import;
                    state.CurrentViewMode.Value = ViewMode.Import;
                }));
            scroll.Add(importSec);

            // ══ ② Standardize ══（车模标准化 + 标准化资源浏览 + 批量替换）
            var stdSec = CreateStageSection(PipelineStage.Standardize, "STANDARDIZE", "\u6807\u51C6\u5316");

            stdSec.Add(CreateToolEntry(ViewMode.VehicleSetup,
                "\u8F66\u6A21\u6807\u51C6\u5316",
                "\u5BFC\u5165 FBX\u3001\u547D\u540D\u6807\u51C6\u5316\u3001\u8282\u70B9\u6821\u9A8C",
                () =>
                {
                    state.CurrentStage.Value = PipelineStage.Standardize;
                    state.CurrentViewMode.Value = ViewMode.VehicleSetup;
                    state.StatusMessage.Value = "\u6807\u51C6\u5316 \u00B7 \u8F66\u6A21\u6807\u51C6\u5316";
                }));

            // 标准化资源浏览：Standardize 段唯一带计数的条目
            stdSec.Add(CreateAssetBrowserEntry(() =>
            {
                state.CurrentStage.Value = PipelineStage.Standardize;
                state.CurrentViewMode.Value = ViewMode.Grid;
                state.StatusMessage.Value = "\u6807\u51C6\u5316 \u00B7 \u6807\u51C6\u5316\u8D44\u6E90\u6D4F\u89C8";
            }));

            // S2.5：此入口原名"命名修正"与页面实际功能（候选材质 + 预览对比 + 批量应用）
            // 错位 —— 产品层没有做自动化命名识别/修复能力，这里只是对材质做批量替换。
            // Alpha 阶段不承担"命名修正"产品承诺，诚实改名为"批量替换"。
            stdSec.Add(CreateToolEntry(ViewMode.BatchReplace,
                "\u6279\u91CF\u66FF\u6362",
                "\u5019\u9009\u6750\u8D28\u9884\u89C8\u4E0E\u6279\u91CF\u5E94\u7528",
                () =>
                {
                    state.CurrentStage.Value = PipelineStage.Standardize;
                    state.CurrentViewMode.Value = ViewMode.BatchReplace;
                    state.StatusMessage.Value = "\u6807\u51C6\u5316 \u00B7 \u6279\u91CF\u66FF\u6362";
                }));
            scroll.Add(stdSec);

            // ══ ③ Build ══（生成演示场景）
            var buildSec = CreateStageSection(PipelineStage.Build, "BUILD", "\u751F\u6210");

            buildSec.Add(CreateToolEntry(ViewMode.SceneBuilder,
                "\u751F\u6210\u6F14\u793A\u573A\u666F",
                "\u9009\u62E9\u6A21\u677F\u3001\u914D\u7F6E\u573A\u666F\u3001\u751F\u6210\u9884\u89C8",
                () =>
                {
                    state.CurrentStage.Value = PipelineStage.Build;
                    state.CurrentViewMode.Value = ViewMode.SceneBuilder;
                }));
            scroll.Add(buildSec);

            // ══ ④ Export ══（导出演示结果）
            var exportSec = CreateStageSection(PipelineStage.Export, "EXPORT", "\u5BFC\u51FA");
            exportSec.Add(CreateToolEntry(ViewMode.Export,
                "\u5BFC\u51FA\u6F14\u793A\u7ED3\u679C",
                "\u5C06\u5F53\u524D\u573A\u666F\u53E6\u5B58\u81F3 HMI_Export/",
                () =>
                {
                    state.CurrentStage.Value = PipelineStage.Export;
                    state.CurrentViewMode.Value = ViewMode.Export;
                }));
            scroll.Add(exportSec);

            // ══ 环境状态卡片 ══
            var envCard = new VisualElement();
            envCard.AddToClassList("sidebar-info-card");

            var envTitle = new Label("\u73AF\u5883\u72B6\u6001");
            envTitle.AddToClassList("sidebar-info-title");
            envCard.Add(envTitle);

            _envStatusLabel = new Label("\u68C0\u6D4B\u4E2D\u2026");
            _envStatusLabel.AddToClassList("sidebar-info-body");
            envCard.Add(_envStatusLabel);

            scroll.Add(envCard);
        }

        // ═══════════════════════════════════════════════════════════
        // Stage 分段构造
        // ═══════════════════════════════════════════════════════════

        private VisualElement CreateStageSection(PipelineStage stage, string enTitle, string zhTitle)
        {
            var section = new VisualElement();
            section.AddToClassList("sidebar-section");
            section.AddToClassList("sidebar-stage-section");

            // S2-04 Step 3：header 改为一行两列 —— 左侧段名，右侧 ✓ 完成标记
            var headerRow = new VisualElement();
            headerRow.AddToClassList("sidebar-stage-header");

            var title = new Label($"{enTitle}  {zhTitle}");
            title.AddToClassList("sidebar-section-title");
            title.AddToClassList("sidebar-stage-title");
            title.style.flexGrow = 1;
            headerRow.Add(title);

            var doneChip = new Label(string.Empty);
            doneChip.AddToClassList("sidebar-stage-done-chip");
            headerRow.Add(doneChip);

            section.Add(headerRow);

            _stageSections[stage] = section;
            _stageDoneChips[stage] = doneChip;
            return section;
        }

        private VisualElement CreateAssetBrowserEntry(Action onClick)
        {
            var card = new VisualElement();
            card.AddToClassList("tool-card");

            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.justifyContent = Justify.SpaceBetween;

            var button = new Button(onClick) { text = "\u6807\u51C6\u5316\u8D44\u6E90\u6D4F\u89C8" };
            button.AddToClassList("tool-title");
            button.style.flexGrow = 1;
            row.Add(button);

            _assetBrowserCount = new Label("0");
            _assetBrowserCount.AddToClassList("sidebar-count");
            row.Add(_assetBrowserCount);

            card.Add(row);

            var descLabel = new Label("\u67E5\u770B\u5F53\u524D\u6807\u51C6\u5316\u76F8\u5173\u8D44\u6E90");
            descLabel.AddToClassList("tool-desc");
            card.Add(descLabel);

            _toolEntries[ViewMode.Grid] = card;
            return card;
        }

        private VisualElement CreatePlaceholderEntry(string title, string desc, Action onClick)
        {
            var card = new VisualElement();
            card.AddToClassList("tool-card");
            card.AddToClassList("tool-card-placeholder");

            var button = new Button(onClick) { text = title };
            button.AddToClassList("tool-title");
            card.Add(button);

            var descLabel = new Label(desc);
            descLabel.AddToClassList("tool-desc");
            card.Add(descLabel);

            return card;
        }

        // ═══════════════════════════════════════════════════════════
        // 刷新逻辑
        // ═══════════════════════════════════════════════════════════

        private void RefreshCounts()
        {
            if (_state == null) return;
            int total = _state.TotalAssetCount.Value;
            if (_assetBrowserCount != null) _assetBrowserCount.text = total.ToString();
        }

        private void RefreshActiveMode(ViewMode mode)
        {
            foreach (var kvp in _toolEntries)
            {
                if (kvp.Key == mode)
                    kvp.Value.AddToClassList("sidebar-tool-active");
                else
                    kvp.Value.RemoveFromClassList("sidebar-tool-active");
            }
        }

        private void RefreshActiveStage(PipelineStage stage)
        {
            foreach (var kvp in _stageSections)
            {
                if (kvp.Key == stage)
                    kvp.Value.AddToClassList("sidebar-stage-active");
                else
                    kvp.Value.RemoveFromClassList("sidebar-stage-active");
            }
        }

        // S2-04 Step 3：根据四段 StageStatus 切换 .sidebar-stage-done 和 chip 文本
        //   仅 Done 会点亮 ✓，InProgress / Empty 都视为未完成
        //   只消费 Sprint 2 新路径事件，不触碰旧状态模型
        private void RefreshStageDoneMarkers()
        {
            if (_state == null) return;

            SetStageDone(PipelineStage.Import,       _state.ImportStatus.Value       == StageStatus.Done);
            SetStageDone(PipelineStage.Standardize,  _state.StandardizeStatus.Value  == StageStatus.Done);
            SetStageDone(PipelineStage.Build,        _state.BuildStatus.Value        == StageStatus.Done);
            SetStageDone(PipelineStage.Export,       _state.ExportStatus.Value       == StageStatus.Done);
        }

        private void SetStageDone(PipelineStage stage, bool done)
        {
            if (_stageSections.TryGetValue(stage, out var section) && section != null)
            {
                if (done) section.AddToClassList("sidebar-stage-done");
                else section.RemoveFromClassList("sidebar-stage-done");
            }
            if (_stageDoneChips.TryGetValue(stage, out var chip) && chip != null)
            {
                chip.text = done ? "\u2713" : string.Empty;
            }
        }

        /// <summary>
        /// S4-06 · BuildArtifact 六态 → Build 段 chip 文案覆盖。
        /// 在 <see cref="RefreshStageDoneMarkers"/> 的 BuildStatus 三态基础上叠加：
        /// <list type="bullet">
        /// <item>Ready → "✓"（done 类）</item>
        /// <item>Stale → "!"（非 done，提示需要重新 BUILD）</item>
        /// <item>Failed → "✗"（非 done）</item>
        /// <item>Missing → "?"（非 done）</item>
        /// <item>None / InProgress → 清空文案，回落到 BuildStatus 的空态</item>
        /// </list>
        /// 两个源信号（BuildStatus.Done 与 BuildArtifact.Ready）在 Sprint 4 会同时被写——
        /// ImportView.OnBuildFromLayoutClicked 写 BuildArtifact；SceneController 写 BuildStatus——
        /// 这里选择 BuildArtifact 为后置（更细粒度），BuildStatus 为前置兜底，避免 watcher 回调后文案抖动。
        /// TD-S4-06-01 记录这是 Sprint 5 要收口的临时并行。
        /// </summary>
        private void RefreshBuildArtifactChip()
        {
            if (_state == null) return;
            if (!_stageSections.TryGetValue(PipelineStage.Build, out var section)) return;
            _stageDoneChips.TryGetValue(PipelineStage.Build, out var chip);

            var artifact = _state.BuildArtifact.Value;
            bool done;
            string text;
            switch (artifact.State)
            {
                case BuildArtifactState.Ready:
                    done = true; text = "\u2713"; break;       // ✓
                case BuildArtifactState.Stale:
                    done = false; text = "!"; break;
                case BuildArtifactState.Failed:
                    done = false; text = "\u2717"; break;      // ✗
                case BuildArtifactState.Missing:
                    done = false; text = "?"; break;
                default: // None / InProgress: 回落 BuildStatus 的视图
                    // 不 override；保持 RefreshStageDoneMarkers 写入的 done/empty
                    return;
            }

            if (done) section.AddToClassList("sidebar-stage-done");
            else section.RemoveFromClassList("sidebar-stage-done");
            if (chip != null) chip.text = text;
        }

        private void RefreshEnvStatus()
        {
            if (_envStatusLabel == null || _state == null) return;

            bool envReady = _state.EnvironmentReady.Value;
            if (envReady)
            {
                _envStatusLabel.text = "\u2713 HMIRP \u56DB\u5305\u5168\u90E8\u5C31\u7EEA\n\u6240\u6709\u529F\u80FD\u53EF\u7528";
            }
            else
            {
                var missing = new List<string>();
                if (_state.CoreHealth.Value != PackageHealth.Installed) missing.Add("Core");
                if (_state.ShaderLibraryHealth.Value != PackageHealth.Installed) missing.Add("Shader");
                if (_state.MaterialLibraryHealth.Value != PackageHealth.Installed) missing.Add("Material");
                if (_state.StateRenderHealth.Value != PackageHealth.Installed) missing.Add("StateRender");

                _envStatusLabel.text = $"\u26A0 \u7F3A\u5931\uFF1A{string.Join(", ", missing)}\n\u90E8\u5206\u529F\u80FD\u964D\u7EA7";
            }
        }

        // ═══════════════════════════════════════════════════════════
        // UI 构建辅助
        // ═══════════════════════════════════════════════════════════

        private VisualElement CreateToolEntry(ViewMode mode, string title, string desc, Action onClick)
        {
            var card = new VisualElement();
            card.AddToClassList("tool-card");

            var button = new Button(onClick) { text = title };
            button.AddToClassList("tool-title");
            var descLabel = new Label(desc);
            descLabel.AddToClassList("tool-desc");

            card.Add(button);
            card.Add(descLabel);

            _toolEntries[mode] = card;
            return card;
        }
    }
}
