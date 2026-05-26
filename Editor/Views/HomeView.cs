using System;
using System.Collections.Generic;
using UnityEngine.UIElements;
using HmiStudio.Core;
using HmiStudio.Data;
using HmiStudio.Ui.Services;

namespace HmiStudio.Ui.Views
{
    /// <summary>
    /// Launch Pad — 主窗口 Home 舞台，显示端到端流水线 Import/Standardize/Build/Export 的进度与入口。
    ///
    /// 布局：
    ///   ① 依赖警告横幅（沿用原有）
    ///   ② 项目状态摘要行（资产数 / 依赖状态 / 可用能力）
    ///   ③ 流水线四卡仪表盘（每段一张大卡，显示 StageStatus + "进入"按钮）
    ///   ④ 最近操作日志（来自 CommandHistory）
    ///
    /// Sprint 1 只接只读计算器（Import 由 TotalAssetCount 反推），其余段状态写入留给 Sprint 2。
    /// </summary>
    public sealed class HomeView
    {
        private readonly VisualElement _root;

        private VisualElement _bannerContainer;

        // 工作台特有
        private VisualElement _statusBar;
        private Label _assetCountLabel;
        private Label _depSummaryLabel;
        private Label _capabilityLabel;

        // 流水线四卡
        private readonly Dictionary<PipelineStage, StageCardRefs> _stageCards = new();

        private VisualElement _recentList;
        private Label _recentEmpty;

        private WorkspaceState _state;
        private CommandHistory _commandHistory;
        private bool _recentListDirty;

        private sealed class StageCardRefs
        {
            public VisualElement Card;
            public Label StatusChip;
            public Label DescLine;
        }

        public HomeView(VisualElement root) => _root = root;

        public void Bind(WorkspaceState state, CommandHistory commandHistory)
        {
            if (_root == null) return;
            _state = state;
            _commandHistory = commandHistory;
            _root.Clear();

            var container = new VisualElement();
            container.AddToClassList("home-container");

            // ── ① 依赖状态横幅 ──
            _bannerContainer = new VisualElement();
            _bannerContainer.AddToClassList("home-banner-container");
            container.Add(_bannerContainer);

            // ── ② 项目状态摘要行 ──
            BuildStatusBar(container);

            // ── ③ 流水线四卡仪表盘 ──
            BuildPipelineDashboard(container, state);

            // ── ④ 最近操作 ──
            BuildRecentSection(container);

            // ── 底部提示 ──
            var hint = new Label("\u70B9\u51FB\u5361\u7247\u8FDB\u5165\u5BF9\u5E94\u6D41\u6C34\u7EBF\u6BB5\uFF0C\u6216\u4F7F\u7528\u5DE6\u4FA7 Sidebar \u5207\u6362");
            hint.AddToClassList("home-hint");
            container.Add(hint);

            _root.Add(container);

            // ── 响应式绑定 ──
            state.DependencyReport.Changed += (_, __) => RefreshDependencyUI(state);
            state.TotalAssetCount.Changed += (_, __) => { RecomputeImportStatus(); RefreshStatusAndDashboard(); };
            state.EnvironmentReady.Changed += (_, __) => RefreshStatusAndDashboard();
            state.CoreHealth.Changed += (_, __) => RefreshStatusAndDashboard();
            state.MaterialLibraryHealth.Changed += (_, __) => RefreshStatusAndDashboard();

            // ── 流水线段状态变化 → 刷新对应卡片 ──
            state.ImportStatus.Changed += (_, __) => RefreshStageCard(PipelineStage.Import);
            state.StandardizeStatus.Changed += (_, __) => RefreshStageCard(PipelineStage.Standardize);
            state.BuildStatus.Changed += (_, __) => RefreshStageCard(PipelineStage.Build);
            state.ExportStatus.Changed += (_, __) => RefreshStageCard(PipelineStage.Export);

            // 操作事件 → 仅在首页可见时刷新最近操作列表
            ActionEvents.Executed.Subscribe(_ =>
            {
                if (_state.CurrentViewMode.Value == ViewMode.Home) RefreshRecentList();
                else _recentListDirty = true;
            });
            ActionEvents.Failed.Subscribe(_ =>
            {
                if (_state.CurrentViewMode.Value == ViewMode.Home) RefreshRecentList();
                else _recentListDirty = true;
            });

            // 切换回首页时，刷新脏数据
            state.CurrentViewMode.Changed += (_, mode) =>
            {
                if (mode == ViewMode.Home && _recentListDirty)
                {
                    _recentListDirty = false;
                    RefreshRecentList();
                    RefreshStatusAndDashboard();
                }
            };

            // 初始刷新
            RefreshDependencyUI(state);
            RecomputeImportStatus();
            RefreshStatusAndDashboard();
            RefreshRecentList();
        }

        // 兼容旧签名（无 CommandHistory）
        public void Bind(WorkspaceState state) => Bind(state, null);

        // ═══════════════════════════════════════════════════════════
        // ② 项目状态摘要行
        // ═══════════════════════════════════════════════════════════

        private void BuildStatusBar(VisualElement parent)
        {
            _statusBar = new VisualElement();
            _statusBar.AddToClassList("home-status-bar");

            var titleLabel = new Label("HMI Studio");
            titleLabel.AddToClassList("home-title");
            _statusBar.Add(titleLabel);

            var statsRow = new VisualElement();
            statsRow.AddToClassList("home-stats-row");

            _assetCountLabel = new Label("0 个资产");
            _assetCountLabel.AddToClassList("home-stat-chip");
            statsRow.Add(_assetCountLabel);

            _depSummaryLabel = new Label("检测中…");
            _depSummaryLabel.AddToClassList("home-stat-chip");
            statsRow.Add(_depSummaryLabel);

            _capabilityLabel = new Label("");
            _capabilityLabel.AddToClassList("home-stat-chip");
            _capabilityLabel.AddToClassList("home-stat-capability");
            statsRow.Add(_capabilityLabel);

            _statusBar.Add(statsRow);
            parent.Add(_statusBar);
        }

        // ═══════════════════════════════════════════════════════════
        // ③ 流水线四卡仪表盘（Launch Pad）
        // ═══════════════════════════════════════════════════════════

        private void BuildPipelineDashboard(VisualElement parent, WorkspaceState state)
        {
            // S2.5：四卡上方加一条非常轻的分组说明，告诉用户这是一条流水线
            // —— 不是四个独立功能入口。和中间 header 的 "Launch Pad / 从导入到导出的最小演示闭环"
            // 形成呼应，避免用户误读成"首页随便点"。
            var groupLabel = new Label("\u5F53\u524D\u5DE5\u4F5C\u6D41 \u00B7 Pipeline");
            groupLabel.AddToClassList("home-pipeline-group-label");
            parent.Add(groupLabel);

            var area = new VisualElement();
            area.AddToClassList("home-rec-area");
            area.AddToClassList("home-pipeline-grid");

            area.Add(BuildStageCard(state, PipelineStage.Import,
                "IMPORT", "\u5BFC\u5165",
                "\u4ECE Figma \u62C9\u53D6\u8282\u70B9\u6216\u9875\u9762\u8D44\u6E90\u8FDB\u5165\u5DE5\u4F5C\u533A",
                "\u8FDB\u5165 Import",
                () =>
                {
                    state.CurrentStage.Value = PipelineStage.Import;
                    state.CurrentViewMode.Value = ViewMode.Import;
                }));

            area.Add(BuildStageCard(state, PipelineStage.Standardize,
                "STANDARDIZE", "\u6807\u51C6\u5316",
                "\u8F66\u6A21\u7406\u89E3\u3001\u547D\u540D\u6821\u9A8C\u3001\u8D44\u6E90\u51C6\u5907",
                "\u8FDB\u5165 Standardize",
                () =>
                {
                    state.CurrentStage.Value = PipelineStage.Standardize;
                    state.CurrentViewMode.Value = ViewMode.VehicleSetup;
                    state.StatusMessage.Value = "\u6807\u51C6\u5316 \u00B7 \u8F66\u6A21\u6807\u51C6\u5316";
                }));

            area.Add(BuildStageCard(state, PipelineStage.Build,
                "BUILD", "\u751F\u6210\u6F14\u793A\u573A\u666F",
                "\u9009\u62E9\u6A21\u677F\u3001\u914D\u7F6E\u573A\u666F\u3001\u751F\u6210\u6F14\u793A\u7ED3\u679C",
                "\u8FDB\u5165 Build",
                () =>
                {
                    state.CurrentStage.Value = PipelineStage.Build;
                    state.CurrentViewMode.Value = ViewMode.SceneBuilder;
                }));

            area.Add(BuildStageCard(state, PipelineStage.Export,
                "EXPORT", "\u5BFC\u51FA\u6F14\u793A\u7ED3\u679C",
                "\u5BFC\u51FA\u5F53\u524D\u7ED3\u679C\u7528\u4E8E\u6F14\u793A\u6216\u4EA4\u4ED8",
                "\u8FDB\u5165 Export",
                () =>
                {
                    state.CurrentStage.Value = PipelineStage.Export;
                    state.CurrentViewMode.Value = ViewMode.Export;
                }));

            parent.Add(area);
        }

        private VisualElement BuildStageCard(WorkspaceState state, PipelineStage stage,
            string enTitle, string zhTitle, string desc, string cta, Action onEnter)
        {
            var card = new VisualElement();
            card.AddToClassList("home-primary-card");
            card.AddToClassList("home-pipeline-card");
            card.AddToClassList($"home-pipeline-card--{stage.ToString().ToLowerInvariant()}");
            // S2.5 修复 #25：原来 1x4 @ 23% + min-width 320px 在窄中间面板里会挤出第 4 张
            // 改 2x2 布局：每张 ~48% 宽，配合 USS 的 flex-wrap + 降低的 min-width，4 张都能展示
            card.style.flexGrow = 0f;
            card.style.flexShrink = 1f;
            card.style.flexBasis = Length.Percent(48f);
            card.style.maxWidth = Length.Percent(48f);
            card.style.marginBottom = 12f;
            card.RegisterCallback<ClickEvent>(_ => onEnter?.Invoke());

            var header = new VisualElement();
            header.style.flexDirection = FlexDirection.Row;
            header.style.justifyContent = Justify.SpaceBetween;
            header.style.alignItems = Align.Center;

            var tag = new Label(enTitle);
            tag.AddToClassList("home-primary-tag");
            header.Add(tag);

            var chip = new Label(StatusLabel(StageStatus.Empty));
            chip.AddToClassList("home-stage-chip");
            header.Add(chip);

            card.Add(header);

            var title = new Label(zhTitle);
            title.AddToClassList("home-primary-title");
            card.Add(title);

            var descLabel = new Label(desc);
            descLabel.AddToClassList("home-primary-desc");
            card.Add(descLabel);

            var go = new Label($"\u2192  {cta}");
            go.AddToClassList("home-primary-go");
            card.Add(go);

            _stageCards[stage] = new StageCardRefs
            {
                Card = card,
                StatusChip = chip,
                DescLine = descLabel,
            };
            return card;
        }

        private static string StatusLabel(StageStatus status) => status switch
        {
            StageStatus.Done       => "\u2713 \u5B8C\u6210",
            StageStatus.InProgress => "\u2022 \u8FDB\u884C\u4E2D",
            _                      => "\u25CB \u672A\u5F00\u59CB",
        };

        private void RefreshStageCard(PipelineStage stage)
        {
            if (_state == null) return;
            if (!_stageCards.TryGetValue(stage, out var refs) || refs == null) return;

            var status = stage switch
            {
                PipelineStage.Import       => _state.ImportStatus.Value,
                PipelineStage.Standardize  => _state.StandardizeStatus.Value,
                PipelineStage.Build        => _state.BuildStatus.Value,
                PipelineStage.Export       => _state.ExportStatus.Value,
                _                          => StageStatus.Empty,
            };

            refs.StatusChip.text = StatusLabel(status);
            refs.StatusChip.RemoveFromClassList("home-stage-chip--empty");
            refs.StatusChip.RemoveFromClassList("home-stage-chip--inprogress");
            refs.StatusChip.RemoveFromClassList("home-stage-chip--done");
            refs.StatusChip.AddToClassList(status switch
            {
                StageStatus.Done       => "home-stage-chip--done",
                StageStatus.InProgress => "home-stage-chip--inprogress",
                _                      => "home-stage-chip--empty",
            });
        }

        /// <summary>
        /// Import 段状态派生：AssetRegistry 非空即视为 Done。
        /// 其他三段（Standardize / Build / Export）由各自 Controller 在真实路径成功时写入：
        ///   - StandardizeStatus ← VehicleSetupController.ValidateAllParts（全部就绪）
        ///   - BuildStatus       ← SceneController.GenerateScene（场景生成成功）
        ///   - ExportStatus      ← ExportController.ExportCurrentScene（快照保存成功）
        /// 会话级状态，不做项目级持久化（S2-04 边界）。
        /// </summary>
        private void RecomputeImportStatus()
        {
            if (_state == null) return;
            _state.ImportStatus.Value = _state.TotalAssetCount.Value > 0
                ? StageStatus.Done
                : StageStatus.Empty;
        }

        // ═══════════════════════════════════════════════════════════
        // ④ 最近操作
        // ═══════════════════════════════════════════════════════════

        private void BuildRecentSection(VisualElement parent)
        {
            var section = new VisualElement();
            section.AddToClassList("home-recent-section");

            var header = new Label("最近操作");
            header.AddToClassList("home-recent-header");
            section.Add(header);

            _recentList = new VisualElement();
            _recentList.AddToClassList("home-recent-list");

            _recentEmpty = new Label("暂无操作记录");
            _recentEmpty.AddToClassList("home-recent-empty");
            _recentList.Add(_recentEmpty);

            section.Add(_recentList);
            parent.Add(section);
        }

        // ═══════════════════════════════════════════════════════════
        // 刷新逻辑
        // ═══════════════════════════════════════════════════════════

        private void RefreshStatusAndDashboard()
        {
            if (_state == null) return;

            // ── 资产计数 ──
            int total = _state.TotalAssetCount.Value;
            if (_assetCountLabel != null)
                _assetCountLabel.text = total > 0
                    ? $"{total} \u4E2A\u8D44\u4EA7\u5DF2\u52A0\u8F7D"
                    : "\u672A\u626B\u63CF\u8D44\u4EA7";

            // ── 依赖摘要 ──
            if (_depSummaryLabel != null)
            {
                bool envReady = _state.EnvironmentReady.Value;
                _depSummaryLabel.text = envReady
                    ? "\u2713 \u73AF\u5883\u5C31\u7EEA"
                    : "\u26A0 \u90E8\u5206\u4F9D\u8D56\u7F3A\u5931";
                _depSummaryLabel.RemoveFromClassList("home-stat-ok");
                _depSummaryLabel.RemoveFromClassList("home-stat-warn");
                _depSummaryLabel.AddToClassList(envReady ? "home-stat-ok" : "home-stat-warn");
            }

            // ── 可用能力 ──
            if (_capabilityLabel != null)
            {
                int capabilities = 0;
                if (_state.MaterialLibraryHealth.Value == PackageHealth.Installed) capabilities++;
                if (_state.CoreHealth.Value == PackageHealth.Installed) capabilities++;
                if (_state.ShaderLibraryHealth.Value == PackageHealth.Installed) capabilities++;
                if (_state.StateRenderHealth.Value == PackageHealth.Installed) capabilities++;
                _capabilityLabel.text = $"{capabilities}/4 \u80FD\u529B\u53EF\u7528";
            }

            // ── 刷新四张 Pipeline 卡片状态 ──
            RefreshStageCard(PipelineStage.Import);
            RefreshStageCard(PipelineStage.Standardize);
            RefreshStageCard(PipelineStage.Build);
            RefreshStageCard(PipelineStage.Export);
        }

        private void RefreshRecentList()
        {
            if (_recentList == null) return;
            _recentList.Clear();

            if (_commandHistory == null || _commandHistory.Records.Count == 0)
            {
                _recentEmpty = new Label("暂无操作记录");
                _recentEmpty.AddToClassList("home-recent-empty");
                _recentList.Add(_recentEmpty);
                return;
            }

            // 最近 5 条操作
            int start = System.Math.Max(0, _commandHistory.Records.Count - 5);
            for (int i = _commandHistory.Records.Count - 1; i >= start; i--)
            {
                var record = _commandHistory.Records[i];
                var row = new VisualElement();
                row.AddToClassList("home-recent-row");

                var icon = new Label(record.Success ? "✓" : "✗");
                icon.AddToClassList("home-recent-icon");
                icon.AddToClassList(record.Success ? "home-recent-ok" : "home-recent-fail");
                row.Add(icon);

                var msg = new Label(record.Message);
                msg.AddToClassList("home-recent-msg");
                row.Add(msg);

                _recentList.Add(row);
            }
        }

        // ═══════════════════════════════════════════════════════════
        // 依赖感知 UI（沿用原有逻辑）
        // ═══════════════════════════════════════════════════════════

        private void RefreshDependencyUI(WorkspaceState state)
        {
            _bannerContainer?.Clear();

            var coreHealth     = state.CoreHealth.Value;
            var shaderHealth   = state.ShaderLibraryHealth.Value;
            var materialHealth = state.MaterialLibraryHealth.Value;
            var stateHealth    = state.StateRenderHealth.Value;

            // 收集所有缺失项，统一折叠成一条或单条横幅
            var items = new List<(BannerLevel level, string title, string detail)>();

            if (coreHealth != PackageHealth.Installed)
            {
                items.Add((BannerLevel.Error,
                    "HMIRP Core 缺失",
                    "材质预览、场景搭建、批量替换不可用"));
            }

            if (shaderHealth != PackageHealth.Installed && coreHealth == PackageHealth.Installed)
            {
                items.Add((BannerLevel.Warning,
                    "Shader Library 缺失",
                    "材质无法正确渲染"));
            }

            if (materialHealth != PackageHealth.Installed)
            {
                items.Add((BannerLevel.Warning,
                    "Material Library 缺失",
                    "无法浏览和应用材质"));
            }

            if (stateHealth != PackageHealth.Installed)
            {
                items.Add((BannerLevel.Info,
                    "State Render 缺失",
                    "高级状态效果不可用，不影响主流程"));
            }

            if (items.Count == 1)
            {
                var only = items[0];
                _bannerContainer.Add(CreateBanner(only.level,
                    $"\u26A0 {only.title}",
                    only.detail));
            }
            else if (items.Count > 1)
            {
                _bannerContainer.Add(CreateCollapsedBanner(items));
            }

            RefreshStatusAndDashboard();
        }

        /// <summary>
        /// 多项缺失时，用一条收拢的 banner 代替多条横幅。点击展开 / 收起。
        /// </summary>
        private static VisualElement CreateCollapsedBanner(List<(BannerLevel level, string title, string detail)> items)
        {
            // 取最高级别作为横幅色
            var topLevel = BannerLevel.Info;
            foreach (var it in items)
            {
                if (it.level == BannerLevel.Error) { topLevel = BannerLevel.Error; break; }
                if (it.level == BannerLevel.Warning) topLevel = BannerLevel.Warning;
            }

            var banner = new VisualElement();
            banner.AddToClassList("home-banner");
            banner.AddToClassList("home-banner--compact");
            banner.AddToClassList(topLevel switch
            {
                BannerLevel.Error   => "home-banner--error",
                BannerLevel.Warning => "home-banner--warning",
                _                   => "home-banner--info",
            });

            // 头部行：标题 + 展开箭头
            var header = new VisualElement();
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            header.style.justifyContent = Justify.SpaceBetween;

            var titleText = topLevel == BannerLevel.Error
                ? $"\u26A0 {items.Count} 项依赖未就绪"
                : $"\u26A0 {items.Count} 项环境警告";
            var titleLabel = new Label(titleText);
            titleLabel.AddToClassList("home-banner-title");
            titleLabel.AddToClassList("home-banner-title--compact");
            header.Add(titleLabel);

            var arrow = new Label("\u25BE");
            arrow.AddToClassList("home-banner-arrow");
            header.Add(arrow);

            banner.Add(header);

            // 明细列表（默认折叠）
            var detailList = new VisualElement();
            detailList.AddToClassList("home-banner-detail-list");
            detailList.style.display = DisplayStyle.None;
            foreach (var it in items)
            {
                var row = new Label($"\u2022 {it.title}：{it.detail}");
                row.AddToClassList("home-banner-detail-row");
                detailList.Add(row);
            }
            banner.Add(detailList);

            // 点击切换展开
            bool expanded = false;
            banner.RegisterCallback<ClickEvent>(_ =>
            {
                expanded = !expanded;
                detailList.style.display = expanded ? DisplayStyle.Flex : DisplayStyle.None;
                arrow.text = expanded ? "\u25B4" : "\u25BE";
            });

            return banner;
        }

        // ═══════════════════════════════════════════════════════════
        // 辅助方法
        // ═══════════════════════════════════════════════════════════

        private enum BannerLevel { Info, Warning, Error }

        private static VisualElement CreateBanner(BannerLevel level, string title, string message)
        {
            var banner = new VisualElement();
            banner.AddToClassList("home-banner");
            banner.AddToClassList(level switch
            {
                BannerLevel.Error   => "home-banner--error",
                BannerLevel.Warning => "home-banner--warning",
                _                   => "home-banner--info",
            });

            var titleLabel = new Label(title);
            titleLabel.AddToClassList("home-banner-title");
            banner.Add(titleLabel);

            var msgLabel = new Label(message);
            msgLabel.AddToClassList("home-banner-message");
            banner.Add(msgLabel);

            return banner;
        }
    }
}
