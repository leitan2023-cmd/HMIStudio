using UnityEngine.UIElements;
using HmiStudio.Ui.Controllers;
using HmiStudio.Core;
using HmiStudio.Data;

namespace HmiStudio.Ui.Views
{
    /// <summary>
    /// Export 工作区 — Pipeline 第四段的真实落点。
    ///
    /// Sprint 2 目标：最小按钮链路。
    ///   主卡片：导出当前场景 → 调 ExportController.ExportCurrentScene → 保存 .unity 快照 +
    ///   RevealInFinder + 回写 ExportStatus=Done
    ///   占位卡片：发布交付包 (Preview) — 后续 Sprint 接入
    ///
    /// 样式复用 import-* 类（同为"段工作区壳"语义），避免样式重复。
    /// </summary>
    public sealed class ExportView
    {
        private readonly VisualElement _root;

        private WorkspaceState _state;
        private ExportController _exportController;

        private Label _exportStatusLabel;
        private Label _statusLabel;
        private Button _exportBtn;

        public ExportView(VisualElement root) => _root = root;

        public void Bind(WorkspaceState state, ExportController exportController)
        {
            if (_root == null) return;
            _state = state;
            _exportController = exportController;
            _root.Clear();

            var container = new VisualElement();
            container.AddToClassList("import-container");

            // ── 页头 ──
            var header = new VisualElement();
            header.AddToClassList("import-header");

            var title = new Label("Export \u5BFC\u51FA");
            title.AddToClassList("import-title");
            header.Add(title);

            var subtitle = new Label("\u5C06\u5F53\u524D\u5DE5\u4F5C\u533A\u7ED3\u679C\u5BFC\u51FA\u4E3A\u6F14\u793A/\u4EA4\u4ED8\u4EA7\u7269");
            subtitle.AddToClassList("import-subtitle");
            header.Add(subtitle);

            container.Add(header);

            // ── 边界说明：当前 Alpha 只能导出场景快照 ──
            var boundaryNote = new Label("\u5F53\u524D\u5BFC\u51FA\u5185\u5BB9\u4E3A\u573A\u666F\u5FEB\u7167\uFF0C\u4E0D\u5305\u542B\u5B8C\u6574\u4EA4\u4ED8\u5305\u3002");
            boundaryNote.AddToClassList("import-boundary-note");
            container.Add(boundaryNote);

            // ── 主卡片：导出当前场景 ──
            var exportCard = BuildActionCard(
                tag: "EXPORT",
                title: "\u5BFC\u51FA\u5F53\u524D\u573A\u666F",
                desc: "\u5C06\u5F53\u524D\u6D3B\u52A8\u573A\u666F\u53E6\u5B58\u81F3 Assets/HMI_Export/\uFF0C\u5E76\u6253\u5F00\u6240\u5728\u6587\u4EF6\u5939\u3002",
                cta: "\u5BFC\u51FA",
                onClick: OnExportClicked,
                primary: true);
            _exportBtn = exportCard.Q<Button>(className: "import-card-btn");
            container.Add(exportCard);

            // ── 占位卡片：交付包 (Preview) ──
            var packageCard = BuildActionCard(
                tag: "PACKAGE",
                title: "\u53D1\u5E03\u4EA4\u4ED8\u5305 (Preview)",
                desc: "\u6253\u5305\u573A\u666F + \u4F9D\u8D56\u8D44\u6E90\u4E3A .unitypackage \u6216 zip\u3002Sprint 2 \u4E2D\u6682\u672A\u5F00\u653E\u3002",
                cta: "\u6682\u65F6\u4E0D\u53EF\u7528",
                onClick: null,
                primary: false);
            container.Add(packageCard);

            // ── 状态区：Export 状态 + 最近状态消息 ──
            var stats = new VisualElement();
            stats.AddToClassList("import-stats");

            _exportStatusLabel = new Label("\u5C1A\u672A\u5BFC\u51FA");
            _exportStatusLabel.AddToClassList("import-stat-chip");
            stats.Add(_exportStatusLabel);

            _statusLabel = new Label("");
            _statusLabel.AddToClassList("import-status-line");
            stats.Add(_statusLabel);

            container.Add(stats);

            _root.Add(container);

            // ── 响应式绑定：ExportStatus / StatusMessage ──
            state.ExportStatus.Changed += (_, __) => RefreshStats();
            state.StatusMessage.Changed += (_, __) => RefreshStats();
            RefreshStats();
        }

        private VisualElement BuildActionCard(string tag, string title, string desc, string cta, System.Action onClick, bool primary)
        {
            var card = new VisualElement();
            card.AddToClassList("import-card");
            if (primary) card.AddToClassList("import-card--primary");
            else card.AddToClassList("import-card--placeholder");

            var tagLabel = new Label(tag);
            tagLabel.AddToClassList("import-card-tag");
            card.Add(tagLabel);

            var titleLabel = new Label(title);
            titleLabel.AddToClassList("import-card-title");
            card.Add(titleLabel);

            var descLabel = new Label(desc);
            descLabel.AddToClassList("import-card-desc");
            card.Add(descLabel);

            var btn = new Button(() => onClick?.Invoke()) { text = cta };
            btn.AddToClassList("import-card-btn");
            if (onClick == null)
            {
                btn.SetEnabled(false);
                btn.AddToClassList("import-card-btn--disabled");
            }
            card.Add(btn);

            return card;
        }

        private void OnExportClicked()
        {
            if (_exportController == null || _state == null) return;
            if (_exportBtn != null)
            {
                _exportBtn.SetEnabled(false);
                _exportBtn.text = "\u5BFC\u51FA\u4E2D\u2026";
            }

            try
            {
                _exportController.ExportCurrentScene();
            }
            finally
            {
                if (_exportBtn != null)
                {
                    _exportBtn.SetEnabled(true);
                    _exportBtn.text = "\u91CD\u65B0\u5BFC\u51FA";
                }
            }
        }

        private void RefreshStats()
        {
            if (_state == null) return;
            if (_exportStatusLabel != null)
            {
                _exportStatusLabel.text = _state.ExportStatus.Value switch
                {
                    StageStatus.Done       => "\u2713 \u5BFC\u51FA\u5B8C\u6210",
                    StageStatus.InProgress => "\u5BFC\u51FA\u4E2D\u2026",
                    _                      => "\u5C1A\u672A\u5BFC\u51FA",
                };
            }
            if (_statusLabel != null)
            {
                _statusLabel.text = _state.StatusMessage.Value ?? "";
            }
        }
    }
}
