using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using HmiStudio.Core;
using HmiStudio.Data;
using HmiStudio.FigmaBridge;
using HmiStudio.Ui.Controllers;
using HmiStudio.Ui.Services;

namespace HmiStudio.Ui.Views
{
    /// <summary>
    /// Import 工作区 — Pipeline 第一段的真实落点。
    ///
    /// Sprint 3 起三条入口：
    ///   1. Figma 连接（S3-01）：PAT 配置与校验
    ///   2. 从 Figma 拉取（S3-03 + S3-04）：粘贴 URL → 解析 → 拉取 PNG → 进入 AssetRegistry
    ///   3. 扫描现有资源（Sprint 2）：扫描 Assets/ + Material Library
    ///
    /// 设计原则：Controller 复用 AssetBrowserController 做落库 + 重扫，
    /// 状态反馈统一通过 WorkspaceState.TotalAssetCount / StatusMessage / ImportStatus。
    /// </summary>
    public sealed class ImportView
    {
        private const string FigmaAssetRoot = "Assets/HMI_Import/Figma";

        private readonly VisualElement _root;

        private WorkspaceState _state;
        private AssetBrowserController _assetBrowserController;

        private Label _assetCountLabel;
        private Label _statusLabel;
        private Button _rescanBtn;

        // Figma 连接卡（S3-01）
        private TextField _patInput;
        private Label _connectStateLabel;
        private Button _connectBtn;
        private Button _disconnectBtn;
        private CancellationTokenSource _connectCts;

        // Figma 拉取卡（S3-03 / 04 / 07）
        private TextField _urlInput;
        private Button _parseBtn;
        private Button _pullBtn;
        private Button _cancelPullBtn;
        private Label _parsedInfoLabel;
        private Label _pullProgressLabel;
        private FigmaNode _parsedNode;
        private string _parsedFileKey;
        private string _parsedNodeId;
        private CancellationTokenSource _pullCts;
        private bool _pullInFlight;

        // Build-from-Layout 卡（S4-05）
        private Button _buildFromLayoutBtn;
        private Label _buildFromLayoutStatus;

        public ImportView(VisualElement root) => _root = root;

        public void Bind(WorkspaceState state, AssetBrowserController assetBrowserController)
        {
            if (_root == null) return;
            _state = state;
            _assetBrowserController = assetBrowserController;
            _root.Clear();

            var container = new VisualElement();
            container.AddToClassList("import-container");

            // ── 页头 ──
            var header = new VisualElement();
            header.AddToClassList("import-header");

            var title = new Label("Import \u5BFC\u5165");
            title.AddToClassList("import-title");
            header.Add(title);

            var subtitle = new Label("\u4ECE Figma \u8282\u70B9\u6216\u9875\u9762\u8D44\u6E90\u8FDB\u5165\u5DE5\u4F5C\u533A");
            subtitle.AddToClassList("import-subtitle");
            header.Add(subtitle);

            container.Add(header);

            // ── Figma 连接卡（S3-01）──
            container.Add(BuildFigmaConnectCard());

            // ── Figma 拉取卡（S3-03 / 04）──
            container.Add(BuildFigmaImportCard());

            // ── BUILD：从 Layout 生成界面（S4-05）──
            // 与 Figma 拉取同属 Figma → Unity 闭环，放这里让四步链路视觉连贯：
            //   连接 → 拉取 → 生成 prefab → 扫描落库
            container.Add(BuildFromLayoutCard());

            // ── 主卡片：扫描现有资源 ──
            var scanCard = BuildActionCard(
                tag: "SCAN",
                title: "\u626B\u63CF\u73B0\u6709\u8D44\u6E90",
                desc: "\u626B\u63CF Assets/ \u548C \u5DF2\u5B89\u88C5\u7684 Material Library\uFF0C\u5C06\u8D44\u6E90\u5199\u5165\u5DE5\u4F5C\u533A\u6CE8\u518C\u8868\u3002",
                cta: "\u626B\u63CF\u5DE5\u7A0B",
                onClick: OnRescanClicked,
                primary: true);
            _rescanBtn = scanCard.Q<Button>(className: "import-card-btn");
            container.Add(scanCard);

            // ── 状态区：资产计数 + 最近扫描摘要 ──
            var stats = new VisualElement();
            stats.AddToClassList("import-stats");

            _assetCountLabel = new Label("\u5C1A\u672A\u626B\u63CF");
            _assetCountLabel.AddToClassList("import-stat-chip");
            stats.Add(_assetCountLabel);

            _statusLabel = new Label("");
            _statusLabel.AddToClassList("import-status-line");
            stats.Add(_statusLabel);

            container.Add(stats);

            _root.Add(container);

            // ── 响应式绑定：资产总数 / 状态消息 ──
            state.TotalAssetCount.Changed += (_, __) => RefreshStats();
            state.StatusMessage.Changed += (_, __) => RefreshStats();
            // Figma 拉取落盘 → layout 可用性变化 → BUILD 按钮重新判定
            state.ImportStatus.Changed += (_, __) => RefreshBuildFromLayoutEnabled();

            // S4-06 · Gate 3 诊断补丁：BUILD 卡 Label 订阅 BuildArtifact.Changed 统一刷新。
            // 原来 OnBuildFromLayoutClicked 里对 _buildFromLayoutStatus.text / StatusMessage 的
            // 一次性直写，在 prefab 外部删除 → watcher → Missing 的路径上不会触发 Label 更新。
            // 现在改为单一渲染入口 RefreshBuildFromLayoutLabel，覆盖六态。
            state.BuildArtifact.Changed += (_, artifact) => RefreshBuildFromLayoutLabel(artifact);

            RefreshStats();
            RefreshBuildFromLayoutLabel(state.BuildArtifact.Value);
        }

        /// <summary>
        /// S4-06 · BUILD 卡 Label + 全局 StatusMessage 的单一渲染入口。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 订阅 <see cref="WorkspaceState.BuildArtifact"/>.Changed，覆盖六态 → 人类可读文案。
        /// 之前 <see cref="OnBuildFromLayoutClicked"/> 在 try/catch 里直写
        /// <c>_buildFromLayoutStatus.text = "✓ 已生成：..."</c>，表面好使但只处理了
        /// 用户主动点 BUILD 的那两条路径（成功/失败）；watcher 异步触发的
        /// Missing / Stale 不经过这段代码，Label 永远卡在上一次点按的文案上。
        /// </para>
        /// <para>
        /// Gate 3 现场抓到的症状：用户在 Ready 后从 Project 窗口删掉 prefab，
        /// Sidebar chip 和 BuildArtifact 内部状态都已经翻 Missing，但 Import 卡下的
        /// "✓ 已生成：..." 仍在，误导用户以为一切正常。
        /// </para>
        /// <para>
        /// StatusMessage 也统一从这里写，避免它和 Label 各说各话。
        /// None / InProgress 不覆盖 StatusMessage（让"就绪" / 其他视图写入的消息保留）。
        /// </para>
        /// </remarks>
        private void RefreshBuildFromLayoutLabel(BuildArtifact artifact)
        {
            if (_buildFromLayoutStatus != null)
            {
                _buildFromLayoutStatus.text = artifact.State switch
                {
                    BuildArtifactState.None        => string.Empty,
                    BuildArtifactState.InProgress  => "\u751F\u6210\u4E2D\u2026",
                    BuildArtifactState.Ready       => $"\u2713 \u5DF2\u751F\u6210\uFF1A{artifact.PrefabPath}",
                    BuildArtifactState.Failed      => $"\u2717 \u751F\u6210\u5931\u8D25\uFF1A{artifact.Reason}",
                    BuildArtifactState.Stale       => $"! \u6E90\u5DF2\u53D8\u66F4\uFF0C\u8BF7\u91CD\u65B0 BUILD\uFF1A{artifact.PrefabPath}",
                    BuildArtifactState.Missing     => $"? \u5DF2\u5220\u9664\uFF1A{artifact.PrefabPath}",
                    _ => string.Empty
                };
            }

            if (_state == null) return;
            // 只在携带明确语义的四态覆盖 StatusMessage，避免淹没其他视图的消息
            switch (artifact.State)
            {
                case BuildArtifactState.Ready:
                    _state.StatusMessage.Value = $"Layout \u6784\u5EFA\u5B8C\u6210\uFF1A{artifact.PrefabPath}";
                    break;
                case BuildArtifactState.Failed:
                    _state.StatusMessage.Value = $"Layout \u6784\u5EFA\u5931\u8D25\uFF1A{artifact.Reason}";
                    break;
                case BuildArtifactState.Stale:
                    _state.StatusMessage.Value = $"\u754C\u9762\u6E90\u5DF2\u53D8\u66F4\uFF0C\u8BF7\u91CD\u65B0 BUILD\uFF1A{artifact.PrefabPath}";
                    break;
                case BuildArtifactState.Missing:
                    _state.StatusMessage.Value = $"\u754C\u9762 prefab \u5DF2\u5220\u9664\uFF1A{artifact.PrefabPath}";
                    break;
                // None / InProgress 不写，保留既有消息
            }
        }

        private VisualElement BuildActionCard(string tag, string title, string desc, string cta, Action onClick, bool primary)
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

        private void OnRescanClicked()
        {
            if (_assetBrowserController == null || _state == null) return;
            if (_rescanBtn != null)
            {
                _rescanBtn.SetEnabled(false);
                _rescanBtn.text = "\u626B\u63CF\u4E2D\u2026";
            }

            // 停留在同帧同步扫描（Unity AssetDatabase API 本身同步）
            try
            {
                _assetBrowserController.Rescan();
                // 状态消息由 Controller 写入 WorkspaceState.StatusMessage，此处无需重复
            }
            finally
            {
                if (_rescanBtn != null)
                {
                    _rescanBtn.SetEnabled(true);
                    _rescanBtn.text = "\u91CD\u65B0\u626B\u63CF";
                }
            }
        }

        private void RefreshStats()
        {
            if (_state == null) return;
            int total = _state.TotalAssetCount.Value;
            if (_assetCountLabel != null)
            {
                _assetCountLabel.text = total > 0
                    ? $"{total} \u4E2A\u8D44\u6E90\u5DF2\u5199\u5165\u6CE8\u518C\u8868"
                    : "\u5C1A\u672A\u626B\u63CF";
            }
            if (_statusLabel != null)
            {
                _statusLabel.text = _state.StatusMessage.Value ?? "";
            }
        }

        // ════════════════════════════════════════════════════════════
        // Figma 连接卡（S3-01）
        //   输入 PAT → 调 /v1/me 异步验证 → 成功写入 EditorPrefs
        //   PAT 不做回显、断开时一并清空 EditorPrefs
        // ════════════════════════════════════════════════════════════

        private VisualElement BuildFigmaConnectCard()
        {
            var card = new VisualElement();
            card.AddToClassList("import-card");
            card.AddToClassList("import-card--primary");
            card.AddToClassList("figma-connect-card");

            var tagLabel = new Label("FIGMA");
            tagLabel.AddToClassList("import-card-tag");
            card.Add(tagLabel);

            var titleLabel = new Label("\u8FDE\u63A5 Figma \u8D26\u53F7");
            titleLabel.AddToClassList("import-card-title");
            card.Add(titleLabel);

            var descLabel = new Label("\u586B\u5165 Figma Personal Access Token\u3002PAT \u4EC5\u4FDD\u5B58\u5728\u672C\u673A EditorPrefs\uFF0C\u4E0D\u968F\u5DE5\u7A0B\u8FC1\u79FB\u3001\u4E0D\u8FDB\u5165\u7248\u672C\u63A7\u5236\u3002");
            descLabel.AddToClassList("import-card-desc");
            card.Add(descLabel);

            _connectStateLabel = new Label();
            _connectStateLabel.AddToClassList("figma-connect-state");
            card.Add(_connectStateLabel);

            var row = new VisualElement();
            row.AddToClassList("figma-connect-row");

            _patInput = new TextField { value = string.Empty, isPasswordField = true };
            _patInput.AddToClassList("figma-connect-field");
            _patInput.RegisterValueChangedCallback(_ => RefreshConnectionUi());
            row.Add(_patInput);

            _connectBtn = new Button(OnConnectClicked) { text = "\u8FDE\u63A5" };
            _connectBtn.AddToClassList("import-card-btn");
            row.Add(_connectBtn);

            _disconnectBtn = new Button(OnDisconnectClicked) { text = "\u65AD\u5F00" };
            _disconnectBtn.AddToClassList("import-card-btn-secondary");
            row.Add(_disconnectBtn);

            card.Add(row);

            RefreshConnectionUi();
            return card;
        }

        private void RefreshConnectionUi()
        {
            bool connected = FigmaCredentials.IsConnected;
            bool hasInput = !string.IsNullOrWhiteSpace(_patInput?.value);

            if (_connectStateLabel != null)
            {
                _connectStateLabel.text = connected
                    ? $"\u5DF2\u8FDE\u63A5\uFF1A{FigmaCredentials.UserName}"
                    : "\u672A\u8FDE\u63A5 \u2014 \u8BF7\u5728\u4E0A\u65B9\u586B\u5165 Personal Access Token \u5E76\u70B9\u51FB\u8FDE\u63A5";
                _connectStateLabel.EnableInClassList("figma-connect-state--ok", connected);
            }
            if (_connectBtn != null)
            {
                _connectBtn.SetEnabled(hasInput);
                _connectBtn.EnableInClassList("import-card-btn--disabled", !hasInput);
            }
            if (_disconnectBtn != null)
            {
                _disconnectBtn.style.display = connected ? DisplayStyle.Flex : DisplayStyle.None;
            }

            // Figma 拉取卡依赖连接状态，一起刷新
            RefreshImportCardEnabled();
        }

        private async void OnConnectClicked()
        {
            if (_patInput == null) return;
            string pat = _patInput.value?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(pat)) return;

            if (_connectBtn != null)
            {
                _connectBtn.SetEnabled(false);
                _connectBtn.text = "\u9A8C\u8BC1\u4E2D\u2026";
            }
            _connectCts?.Cancel();
            _connectCts = new CancellationTokenSource();

            try
            {
                var user = await FigmaClient.GetMeAsync(pat, _connectCts.Token);
                FigmaCredentials.Pat = pat;
                FigmaCredentials.UserName = user.handle;
                FigmaCredentials.Email = user.email;
                if (_state != null)
                    _state.StatusMessage.Value = $"Figma \u5DF2\u8FDE\u63A5\uFF1A{user.handle}";
                _patInput.value = string.Empty; // 敏感信息不驻留输入框
            }
            catch (OperationCanceledException)
            {
                // 用户主动取消或刷新面板时触发，不打扰
            }
            catch (FigmaApiException ex)
            {
                if (_state != null)
                    _state.StatusMessage.Value = $"Figma \u8FDE\u63A5\u5931\u8D25\uFF1A{ex.Message}";
            }
            catch (Exception ex)
            {
                if (_state != null)
                    _state.StatusMessage.Value = $"Figma \u8FDE\u63A5\u5F02\u5E38\uFF1A{ex.Message}";
            }
            finally
            {
                if (_connectBtn != null)
                {
                    _connectBtn.text = "\u8FDE\u63A5";
                    _connectBtn.SetEnabled(true);
                }
                RefreshConnectionUi();
            }
        }

        private void OnDisconnectClicked()
        {
            FigmaCredentials.Clear();
            if (_state != null)
                _state.StatusMessage.Value = "Figma \u8FDE\u63A5\u5DF2\u65AD\u5F00";
            RefreshConnectionUi();
        }

        // ════════════════════════════════════════════════════════════
        // Figma 拉取卡（S3-03 / 04 / 06 / 07）
        //   粘贴 URL → 解析 → 展示 Frame 元信息 → 拉取 PNG 进 AssetRegistry
        //   拉取过程异步 + 可取消 + 进度反馈
        // ════════════════════════════════════════════════════════════

        private VisualElement BuildFigmaImportCard()
        {
            var card = new VisualElement();
            card.AddToClassList("import-card");
            card.AddToClassList("import-card--primary");
            card.AddToClassList("figma-import-card");

            var tagLabel = new Label("FIGMA");
            tagLabel.AddToClassList("import-card-tag");
            card.Add(tagLabel);

            var titleLabel = new Label("\u4ECE Figma \u62C9\u53D6");
            titleLabel.AddToClassList("import-card-title");
            card.Add(titleLabel);

            var descLabel = new Label("\u7C98\u8D34 Figma Frame URL \u2192 \u89E3\u6790 \u2192 \u5C06\u5B50\u8282\u70B9\u5BFC\u51FA\u4E3A PNG \u5199\u5165 Assets/HMI_Import/Figma/\u3002\u5355\u6B21\u6700\u591A " + FigmaClient.MaxBatchSize + " \u4E2A\u8282\u70B9\u3002");
            descLabel.AddToClassList("import-card-desc");
            card.Add(descLabel);

            // URL 输入行
            var urlRow = new VisualElement();
            urlRow.AddToClassList("figma-connect-row");

            _urlInput = new TextField { value = string.Empty };
            _urlInput.AddToClassList("figma-connect-field");
            _urlInput.RegisterValueChangedCallback(_ =>
            {
                // 输入变动 → 清空历史解析结果
                _parsedNode = null;
                _parsedFileKey = null;
                _parsedNodeId = null;
                RefreshImportCardEnabled();
            });
            urlRow.Add(_urlInput);

            _parseBtn = new Button(OnParseClicked) { text = "\u89E3\u6790" };
            _parseBtn.AddToClassList("import-card-btn");
            urlRow.Add(_parseBtn);

            card.Add(urlRow);

            // 解析结果 / 进度文本
            _parsedInfoLabel = new Label();
            _parsedInfoLabel.AddToClassList("figma-parsed-info");
            card.Add(_parsedInfoLabel);

            _pullProgressLabel = new Label();
            _pullProgressLabel.AddToClassList("figma-pull-progress");
            card.Add(_pullProgressLabel);

            // 动作行
            var actionRow = new VisualElement();
            actionRow.AddToClassList("figma-connect-row");

            _pullBtn = new Button(OnPullClicked) { text = "\u62C9\u53D6\u5230\u5DE5\u7A0B" };
            _pullBtn.AddToClassList("import-card-btn");
            actionRow.Add(_pullBtn);

            _cancelPullBtn = new Button(OnCancelPullClicked) { text = "\u53D6\u6D88" };
            _cancelPullBtn.AddToClassList("import-card-btn-secondary");
            actionRow.Add(_cancelPullBtn);

            card.Add(actionRow);

            RefreshImportCardEnabled();
            return card;
        }

        private void RefreshImportCardEnabled()
        {
            if (_urlInput == null) return;
            bool connected = FigmaCredentials.IsConnected;
            bool hasUrl = !string.IsNullOrWhiteSpace(_urlInput.value);
            bool hasParsed = _parsedNode != null && _parsedNode.children != null && _parsedNode.children.Length > 0;

            if (_parseBtn != null)
            {
                bool canParse = connected && hasUrl && !_pullInFlight;
                _parseBtn.SetEnabled(canParse);
                _parseBtn.EnableInClassList("import-card-btn--disabled", !canParse);
            }
            if (_pullBtn != null)
            {
                bool canPull = connected && hasParsed && !_pullInFlight;
                _pullBtn.SetEnabled(canPull);
                _pullBtn.EnableInClassList("import-card-btn--disabled", !canPull);
            }
            if (_cancelPullBtn != null)
            {
                _cancelPullBtn.style.display = _pullInFlight ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (_parsedInfoLabel != null)
            {
                if (_parsedNode == null)
                {
                    _parsedInfoLabel.text = connected
                        ? "\u7C98\u8D34\u5305\u542B node-id \u7684 Figma URL\uFF0C\u70B9\u51FB\u89E3\u6790\u3002"
                        : "\u8BF7\u5148\u5728\u4E0A\u65B9\u8FDE\u63A5 Figma \u8D26\u53F7\u3002";
                    _parsedInfoLabel.RemoveFromClassList("figma-parsed-info--ok");
                }
                else
                {
                    int childCount = _parsedNode.children?.Length ?? 0;
                    int pickable = _parsedNode.children?.Count(IsPickableChild) ?? 0;
                    string fileNameDisplay = string.IsNullOrEmpty(_parsedNode.parentFileName) ? "-" : _parsedNode.parentFileName;
                    _parsedInfoLabel.text =
                        $"\u6587\u4EF6\uFF1A{fileNameDisplay}\n" +
                        $"\u8282\u70B9\uFF1A{_parsedNode.name}  ({_parsedNode.type})\n" +
                        $"\u5B50\u8282\u70B9\uFF1A{childCount}  |  \u53EF\u5BFC\u51FA\uFF1A{pickable}  (Frame / Rectangle)";
                    _parsedInfoLabel.AddToClassList("figma-parsed-info--ok");
                }
            }
        }

        private async void OnParseClicked()
        {
            if (_urlInput == null) return;
            if (!FigmaCredentials.IsConnected)
            {
                if (_state != null)
                    _state.StatusMessage.Value = "\u8BF7\u5148\u8FDE\u63A5 Figma \u8D26\u53F7";
                return;
            }

            string url = _urlInput.value?.Trim() ?? string.Empty;
            if (!FigmaClient.TryParseFigmaUrl(url, out string fileKey, out string nodeId))
            {
                if (_state != null)
                    _state.StatusMessage.Value = "URL \u89E3\u6790\u5931\u8D25\uFF1A\u8BF7\u7C98\u8D34\u5B8C\u6574\u7684 Figma file / design URL";
                return;
            }
            if (string.IsNullOrEmpty(nodeId))
            {
                if (_state != null)
                    _state.StatusMessage.Value = "URL \u4E2D\u7F3A\u5C11 node-id\uFF1A\u8BF7\u5728 Figma \u4E2D\u9009\u4E2D Frame \u518D\u590D\u5236\u94FE\u63A5";
                return;
            }

            _parsedFileKey = fileKey;
            _parsedNodeId = nodeId;
            _parsedNode = null;

            if (_parseBtn != null)
            {
                _parseBtn.SetEnabled(false);
                _parseBtn.text = "\u89E3\u6790\u4E2D\u2026";
            }
            if (_state != null)
                _state.StatusMessage.Value = "Figma \u89E3\u6790\u4E2D\u2026";

            _pullCts?.Cancel();
            _pullCts = new CancellationTokenSource();

            try
            {
                var node = await FigmaClient.GetFileNodeAsync(fileKey, nodeId, _pullCts.Token);
                _parsedNode = node;
                if (_state != null)
                    _state.StatusMessage.Value = $"\u89E3\u6790\u5B8C\u6210\uFF1A{node.name} ({node.type})";
            }
            catch (OperationCanceledException)
            {
                if (_state != null)
                    _state.StatusMessage.Value = "Figma \u89E3\u6790\u5DF2\u53D6\u6D88";
            }
            catch (FigmaApiException ex)
            {
                if (_state != null)
                    _state.StatusMessage.Value = $"Figma \u89E3\u6790\u5931\u8D25\uFF1A{ex.Message}";
            }
            catch (Exception ex)
            {
                if (_state != null)
                    _state.StatusMessage.Value = $"Figma \u89E3\u6790\u5F02\u5E38\uFF1A{ex.Message}";
            }
            finally
            {
                if (_parseBtn != null)
                {
                    _parseBtn.text = "\u89E3\u6790";
                }
                RefreshImportCardEnabled();
            }
        }

        private async void OnPullClicked()
        {
            if (_parsedNode == null || string.IsNullOrEmpty(_parsedFileKey)) return;
            if (!FigmaCredentials.IsConnected) return;

            var pickable = (_parsedNode.children ?? Array.Empty<FigmaNode>())
                .Where(IsPickableChild)
                .ToList();

            if (pickable.Count == 0)
            {
                if (_state != null)
                    _state.StatusMessage.Value = "\u5F53\u524D\u8282\u70B9\u6CA1\u6709\u53EF\u5BFC\u51FA\u7684\u5B50\u8282\u70B9 (Frame / Rectangle)";
                return;
            }

            // 单次最多 MaxBatchSize 个；超过截断并提示
            bool truncated = false;
            if (pickable.Count > FigmaClient.MaxBatchSize)
            {
                pickable = pickable.Take(FigmaClient.MaxBatchSize).ToList();
                truncated = true;
            }

            _pullInFlight = true;
            RefreshImportCardEnabled();

            _pullCts?.Cancel();
            _pullCts = new CancellationTokenSource();
            var ct = _pullCts.Token;

            // S4-02b · 先构建 IR：IR 里的 safeName（CamelCase ASCII + 同层 dedupe）
            // 将驱动 PNG 文件名，保证 ADR-001 D6 不变量 "image stem == safeName"。
            // Build 不触发 I/O、不联网；失败（如根节点零尺寸）时退回旧 Sanitize 走老路径，
            // PNG 拉取能力不被 IR 故障阻塞。
            var pulledAtUtc = DateTime.UtcNow;
            HmiLayoutIr ir = null;
            try
            {
                ir = LayoutManifestWriter.Build(
                    _parsedNode,
                    _parsedFileKey,
                    _parsedNode.parentFileName ?? "Untitled",
                    pulledAtUtc);
            }
            catch (Exception buildEx)
            {
                Debug.LogWarning($"[ImportView] LayoutManifestWriter.Build \u5931\u8D25\uFF0CIR \u4E0D\u5199\uFF08\u5E26\u8001\u8DEF\u5F84\u62C9 PNG\uFF09\uFF1A{buildEx.Message}");
            }

            // 目录：fileName 段仍用文件系统友好的 ImportView.Sanitize（保留 CJK/空格可读性）；
            //       rootSafeName 段优先取 IR 根（严格 ASCII，与 IR tree.safeName 一致），
            //       IR 不可用时退回 ImportView.Sanitize。
            string fileNameSanitized = Sanitize(_parsedNode.parentFileName ?? "Untitled");
            string rootSegment = ir?.Tree?.SafeName ?? Sanitize(_parsedNode.name ?? "Root");
            string targetDir = $"{FigmaAssetRoot}/{fileNameSanitized}/{rootSegment}";

            // IR 子节点反查：figma id → IR child（用于拿权威 Image 文件名）
            Dictionary<string, IrNode> irChildById = null;
            if (ir?.Tree?.Children != null)
            {
                irChildById = new Dictionary<string, IrNode>(StringComparer.Ordinal);
                foreach (var c in ir.Tree.Children) irChildById[c.Id] = c;
            }

            int okCount = 0;
            int skipCount = 0;

            try
            {
                SetPullProgress($"\u62C9\u53D6\u4E2D: \u8BF7\u6C42\u56FE\u7247\u5BFC\u51FA URL\u2026 (0 / {pickable.Count})");

                // T-105-06 \u7EED 6\uFF1A\u8BCA\u65AD\u57CB\u70B9 Step1 \u2014 \u7B2C\u4E00\u6BB5\uFF08\u6839\u76F4\u63A5\u5B50\u8282\u70B9\uFF09id \u5217\u8868
                Debug.Log($"[VectorPNG] Step1 \u7B2C\u4E00\u6BB5 pickable \u6839\u76F4\u63A5\u5B50\u8282\u70B9\uFF1Acount={pickable.Count}");
                if (pickable.Count > 0)
                {
                    var sample = pickable[0];
                    Debug.Log($"[VectorPNG] Step1.5 \u7B2C\u4E00\u6BB5\u6837\u672C\uFF1Aid={sample.id} type={sample.type} name=\"{sample.name}\" "
                        + $"W={sample.absoluteBoundingBox?.width ?? -1} H={sample.absoluteBoundingBox?.height ?? -1}");
                }

                var ids = pickable.Select(c => c.id).ToList();
                Debug.Log($"[VectorPNG] Step2 \u7B2C\u4E00\u6BB5 GetImageUrlsAsync \u8C03\u7528\uFF1Aids count={ids.Count} (\u524D 5: {string.Join(",", ids.Take(5))})");
                var urls = await FigmaClient.GetImageUrlsAsync(_parsedFileKey, ids, 1f, ct);
                Debug.Log($"[VectorPNG] Step3 \u7B2C\u4E00\u6BB5 URLs \u8FD4\u56DE\uFF1Adict count={urls.Count} (\u524D 1 url\uFF1A{urls.Values.FirstOrDefault() ?? "(none)"})");

                // 确保 Assets/HMI_Import/Figma/<file>/<rootSafeName>/ 存在
                Directory.CreateDirectory(targetDir);

                int i = 0;
                foreach (var child in pickable)
                {
                    ct.ThrowIfCancellationRequested();
                    i++;
                    if (!urls.TryGetValue(child.id, out var url) || string.IsNullOrEmpty(url))
                    {
                        skipCount++;
                        SetPullProgress($"\u62C9\u53D6\u4E2D: \u8DF3\u8FC7 {child.name} (\u65E0\u5BFC\u51FA) ({i} / {pickable.Count})");
                        continue;
                    }

                    SetPullProgress($"\u62C9\u53D6\u4E2D: {child.name} ({i} / {pickable.Count})");

                    byte[] bytes;
                    try
                    {
                        bytes = await FigmaClient.DownloadImageBytesAsync(url, ct);
                    }
                    catch (FigmaApiException ex)
                    {
                        skipCount++;
                        if (_state != null)
                            _state.StatusMessage.Value = $"\u8DF3\u8FC7 {child.name}\uFF1A{ex.Message}";
                        continue;
                    }

                    // 文件名路由：IR 权威（已 Sanitize + Dedupe）> 老 Sanitize fallback
                    string filePath;
                    if (irChildById != null
                        && irChildById.TryGetValue(child.id, out var irChild)
                        && !string.IsNullOrEmpty(irChild.Image))
                    {
                        // IR 权威分支：image 已是 "<SafeName>.png"，重拉直接覆盖（ADR-001 D1）
                        filePath = Path.Combine(targetDir, irChild.Image);
                    }
                    else
                    {
                        // Fallback 分支：IR 构建失败 / IR 中无此节点（零尺寸被 writer 丢）
                        // 保守走老 Sanitize + EnsureUniquePath 不覆盖已有图
                        string safeName = Sanitize(child.name ?? child.id);
                        filePath = EnsureUniquePath(Path.Combine(targetDir, safeName + ".png"));
                    }
                    File.WriteAllBytes(filePath, bytes);
                    okCount++;
                    // T-105-06 续 6：诊断埋点 Step4-5 — 第一段每个 child 的字节数 + 落盘
                    Debug.Log($"[VectorPNG] Step4-5 第一段 child 落盘：id={child.id} type={child.type} name=\"{child.name}\" bytes={bytes.Length} path={filePath} exists={File.Exists(filePath)}");
                }

                // T-105-06 续：深节点 PNG 拉取（VECTOR / BOOLEAN_OPERATION / fallback 节点的 image）
                // depth=1 已拉完根节点直接子节点；深处的 VECTOR / fallback 节点 PNG 仍未下载
                // → 仪表盘速度表刻度 / 阴影 / 复杂矢量在 UI Builder 中将完全空白。
                // 这里走二次拉取：遍历 IR 收集所有 Image 字段非空且尚未落盘的节点，
                // 分批（≤MaxBatchSize）调 GetImageUrlsAsync + DownloadImageBytesAsync。
                int deepOk = 0;
                int deepSkip = 0;
                if (ir?.Tree != null)
                {
                    var deepTargets = new List<(string FigmaId, string FileName)>();
                    CollectDeepImageNodes(ir.Tree, targetDir, deepTargets);

                    // T-105-06 续 6：诊断埋点 Step1（深节点收集）— 让老板看到"writer 真写了多少 Image 字段"
                    Debug.Log($"[VectorPNG] Step1 CollectDeepImageNodes 收到：count={deepTargets.Count}（IR 中 image 字段非空 + PNG 未落盘的节点）");
                    if (deepTargets.Count > 0)
                    {
                        for (int s = 0; s < Math.Min(5, deepTargets.Count); s++)
                        {
                            Debug.Log($"[VectorPNG] Step1.5 深节点样本 [{s}]：figmaId={deepTargets[s].FigmaId} fileName={deepTargets[s].FileName}");
                        }
                    }
                    else
                    {
                        Debug.LogWarning("[VectorPNG] Step1 深节点列表为空：要么 IR 里 0 个节点写了 image 字段（writer emit 路径未命中），"
                            + "要么所有 PNG 已落盘（File.Exists 跳过）。前者是真问题。");
                    }

                    if (deepTargets.Count > 0)
                    {
                        SetPullProgress("拉取深节点图片: 0 / " + deepTargets.Count);

                        // 分批，每批 ≤ MaxBatchSize（FigmaClient 当前为 50）
                        int batchSize = FigmaClient.MaxBatchSize;
                        for (int batchStart = 0; batchStart < deepTargets.Count; batchStart += batchSize)
                        {
                            ct.ThrowIfCancellationRequested();
                            int batchEnd = Math.Min(batchStart + batchSize, deepTargets.Count);
                            var batchIds = new List<string>(batchEnd - batchStart);
                            for (int k = batchStart; k < batchEnd; k++) batchIds.Add(deepTargets[k].FigmaId);

                            // T-105-06 续 6：诊断埋点 Step2（深节点批拉 URL）
                            Debug.Log($"[VectorPNG] Step2 深节点 GetImageUrlsAsync 批 [{batchStart}..{batchEnd}]：ids count={batchIds.Count}");
                            Dictionary<string, string> batchUrls;
                            try
                            {
                                batchUrls = await FigmaClient.GetImageUrlsAsync(_parsedFileKey, batchIds, 1f, ct);
                            }
                            catch (FigmaApiException ex)
                            {
                                Debug.LogError("[VectorPNG] Step2 深节点批拉 URL 失败：" + ex.Message
                                    + "（Figma /v1/images?ids= 端点可能对该批 INSTANCE/COMPONENT 节点不返回 URL）");
                                deepSkip += batchIds.Count;
                                continue;
                            }
                            // T-105-06 续 6：Step3 - 看返回字典 + 命中率
                            int batchHit = 0, batchMiss = 0;
                            foreach (var bid in batchIds)
                            {
                                if (batchUrls.TryGetValue(bid, out var bu) && !string.IsNullOrEmpty(bu)) batchHit++;
                                else batchMiss++;
                            }
                            Debug.Log($"[VectorPNG] Step3 深节点 URL 返回：dict count={batchUrls.Count} hit={batchHit} miss={batchMiss}");
                            if (batchMiss > 0)
                            {
                                // 找出 miss 的前 3 个 id 让老板看 Figma 端点对哪种 type 不返回 URL
                                var missIds = new List<string>();
                                foreach (var bid in batchIds)
                                {
                                    if (!batchUrls.TryGetValue(bid, out var bu) || string.IsNullOrEmpty(bu))
                                    {
                                        missIds.Add(bid);
                                        if (missIds.Count >= 3) break;
                                    }
                                }
                                Debug.LogWarning($"[VectorPNG] Step3 miss 样本 figmaId 前 3：{string.Join(",", missIds)}"
                                    + "（这些节点 Figma 端点没返回 URL，需排查 type 兼容性）");
                            }

                            for (int k = batchStart; k < batchEnd; k++)
                            {
                                ct.ThrowIfCancellationRequested();
                                var (figmaId, fileName) = deepTargets[k];
                                if (!batchUrls.TryGetValue(figmaId, out var url) || string.IsNullOrEmpty(url))
                                {
                                    deepSkip++;
                                    continue;
                                }
                                try
                                {
                                    var b = await FigmaClient.DownloadImageBytesAsync(url, ct);
                                    string deepPath = Path.Combine(targetDir, fileName);
                                    File.WriteAllBytes(deepPath, b);
                                    deepOk++;
                                    // T-105-06 续 6：诊断埋点 Step4-5 — 字节数 + 落盘路径 + 存在性确认
                                    Debug.Log($"[VectorPNG] Step4-5 深节点已落盘：id={figmaId} bytes={b.Length} path={deepPath} exists={File.Exists(deepPath)}");
                                    SetPullProgress("拉取深节点图片: " + (deepOk + deepSkip) + " / " + deepTargets.Count);
                                }
                                catch (FigmaApiException ex)
                                {
                                    deepSkip++;
                                    Debug.LogWarning($"[VectorPNG] Step4 深节点 PNG 下载失败 id={figmaId}：{ex.Message}");
                                }
                            }
                        }
                    }
                }

                // T-105-06 续 2 · IMAGE fills imageRef → S3 URL 拉取（gap A）
                // 调 /v1/files/{key}/images 拿全文件 imageRef→S3url 字典，按 imageFile 文件名落盘。
                int refOk = 0;
                int refSkip = 0;
                if (ir?.Tree != null)
                {
                    var refTargets = new Dictionary<string, string>(StringComparer.Ordinal); // imageRef -> fileName
                    CollectImageRefTargets(ir.Tree, targetDir, refTargets);

                    if (refTargets.Count > 0)
                    {
                        SetPullProgress("拉取 IMAGE fills (imageRef): 0 / " + refTargets.Count);
                        Dictionary<string, string> refUrlMap = null;
                        try
                        {
                            refUrlMap = await FigmaClient.GetImageRefUrlsAsync(_parsedFileKey, ct);
                        }
                        catch (FigmaApiException ex)
                        {
                            Debug.LogWarning("[ImportView] imageRef 端点失败：" + ex.Message);
                        }

                        if (refUrlMap != null)
                        {
                            foreach (var kv in refTargets)
                            {
                                ct.ThrowIfCancellationRequested();
                                string imageRef = kv.Key;
                                string fileName = kv.Value;
                                if (!refUrlMap.TryGetValue(imageRef, out var url) || string.IsNullOrEmpty(url))
                                {
                                    refSkip++;
                                    continue;
                                }
                                try
                                {
                                    var b = await FigmaClient.DownloadImageBytesAsync(url, ct);
                                    string refPath = Path.Combine(targetDir, fileName);
                                    File.WriteAllBytes(refPath, b);
                                    refOk++;
                                    SetPullProgress("拉取 IMAGE fills (imageRef): " + (refOk + refSkip) + " / " + refTargets.Count);
                                }
                                catch (FigmaApiException ex)
                                {
                                    refSkip++;
                                    Debug.LogWarning($"[ImportView] imageRef PNG 下载失败 ref={imageRef}: {ex.Message}");
                                }
                            }
                        }
                        else
                        {
                            refSkip += refTargets.Count;
                        }
                    }
                }

                // S4-02b · PNG 全部落盘后写 IR（单写入点，事务感更明确）
                if (ir != null)
                {
                    string irPath = Path.Combine(targetDir, HmiLayoutBuildService.LayoutFileName);
                    try
                    {
                        LayoutManifestWriter.WriteToFile(ir, irPath);
                    }
                    catch (Exception writeEx)
                    {
                        Debug.LogWarning($"[ImportView] IR \u5199\u76D8\u5931\u8D25\uFF08PNG \u5DF2\u843D\u76D8\uFF0C\u4E0D\u6EDA\u56DE\uFF09\uFF1A{writeEx.Message}");
                    }
                }

                SetPullProgress(null);

                // 让 Unity 感知新文件 + 通过 Rescan 写 AssetRegistry（S3-05 的状态联动由此触发）
                AssetDatabase.Refresh();
                _assetBrowserController?.Rescan();

                // T-105-06 \u7EED\uFF1Asummary \u8FFD\u52A0\u6DF1\u8282\u70B9\u62C9\u53D6\u7EDF\u8BA1\uFF08\u8BA9\u8001\u677F\u770B\u5230"\u6DF1\u5904\u56FE\u7247\u4E5F\u62C9\u4E86\u591A\u5C11"\uFF09
                string deepInfo = (deepOk + deepSkip) > 0
                    ? $"\uFF0C\u6DF1\u8282\u70B9 {deepOk} \u5F20\u5DF2\u62C9" + (deepSkip > 0 ? $"\uFF0C\u8DF3\u8FC7 {deepSkip}" : "")
                    : "";
                // T-105-06 \u7EED 2\uFF1Asummary \u8FFD\u52A0 IMAGE fills (imageRef) \u7EDF\u8BA1
                string refInfo = (refOk + refSkip) > 0
                    ? $"\uFF0CIMAGE fills {refOk} \u5F20\u5DF2\u62C9" + (refSkip > 0 ? $"\uFF0C\u8DF3\u8FC7 {refSkip}" : "")
                    : "";
                string summary = truncated
                    ? $"Figma \u62C9\u53D6\u5B8C\u6210\uFF1A{okCount} \u5F20\u65B0\u56FE\uFF08\u8D85\u8FC7 {FigmaClient.MaxBatchSize}\uFF0C\u5DF2\u622A\u65AD\uFF09{deepInfo}{refInfo}"
                    : $"Figma \u62C9\u53D6\u5B8C\u6210\uFF1A{okCount} \u5F20\u65B0\u56FE\uFF0C\u8DF3\u8FC7 {skipCount} \u5F20{deepInfo}{refInfo}";
                if (_state != null)
                    _state.StatusMessage.Value = summary;

                // T-105-06 续 6：诊断埋点 Step6 — 全链路收尾计数（让老板一眼看到全貌）
                Debug.Log($"[VectorPNG] Step6 全链路收尾：第一段 ok={okCount} skip={skipCount} | 深节点 ok={deepOk} skip={deepSkip} | IMAGE fills (imageRef) ok={refOk} skip={refSkip} | targetDir={targetDir}");
                // 列出 targetDir 下实际落盘的 PNG 数量（File.IO 真相，不依赖 ok/skip 计数）
                if (Directory.Exists(targetDir))
                {
                    var pngs = Directory.GetFiles(targetDir, "*.png", SearchOption.TopDirectoryOnly);
                    Debug.Log($"[VectorPNG] Step6 targetDir 下实际 PNG 文件数：{pngs.Length}");
                    for (int s = 0; s < Math.Min(10, pngs.Length); s++)
                    {
                        Debug.Log($"[VectorPNG] Step6 PNG 样本 [{s}]：{Path.GetFileName(pngs[s])}");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (_state != null)
                    _state.StatusMessage.Value = "Figma \u62C9\u53D6\u5DF2\u53D6\u6D88";
            }
            catch (FigmaApiException ex)
            {
                if (_state != null)
                    _state.StatusMessage.Value = $"Figma \u62C9\u53D6\u5931\u8D25\uFF1A{ex.Message}";
            }
            catch (Exception ex)
            {
                if (_state != null)
                    _state.StatusMessage.Value = $"Figma \u62C9\u53D6\u5F02\u5E38\uFF1A{ex.Message}";
            }
            finally
            {
                SetPullProgress(null);
                _pullInFlight = false;
                RefreshImportCardEnabled();
                // 新落盘的 layout.json 即刻反映到 BUILD 按钮可用性（ImportStatus.Changed 回调由
                // HomeView 异步写入，不一定立即到；这里显式再刷一次兜底）
                RefreshBuildFromLayoutEnabled();
            }
        }

        private void OnCancelPullClicked()
        {
            _pullCts?.Cancel();
            if (_state != null)
                _state.StatusMessage.Value = "\u6B63\u5728\u53D6\u6D88 Figma \u62C9\u53D6\u2026";
        }

        private void SetPullProgress(string text)
        {
            if (_pullProgressLabel == null) return;
            _pullProgressLabel.text = text ?? string.Empty;
            _pullProgressLabel.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
            // 同步透出到全局状态栏
            if (!string.IsNullOrEmpty(text) && _state != null)
                _state.StatusMessage.Value = text;
        }

        // 类型判定在 S4-01 提升到 FigmaNode.IsPickable（与 hmi-layout.v1.schema.json 对齐，
        // 新增 VECTOR / BOOLEAN_OPERATION 两类）。此别名仅保留本文件的调用点可读性。
        private static bool IsPickableChild(FigmaNode child) => FigmaNode.IsPickable(child);

        private static readonly char[] _invalidNameChars =
            Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }).Distinct().ToArray();

        private static string Sanitize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Untitled";
            var sb = new System.Text.StringBuilder(raw.Length);
            foreach (var c in raw.Trim())
            {
                sb.Append(Array.IndexOf(_invalidNameChars, c) >= 0 ? '_' : c);
            }
            string result = sb.ToString();
            if (result.Length > 64) result = result.Substring(0, 64);
            return string.IsNullOrWhiteSpace(result) ? "Untitled" : result;
        }

        private static string EnsureUniquePath(string originalPath)
        {
            if (!File.Exists(originalPath)) return originalPath;
            string dir = Path.GetDirectoryName(originalPath) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(originalPath);
            string ext = Path.GetExtension(originalPath);
            for (int i = 1; i < 1000; i++)
            {
                string candidate = Path.Combine(dir, $"{name}_{i}{ext}");
                if (!File.Exists(candidate)) return candidate;
            }
            return originalPath; // 回退，会覆盖；极端情况
        }

        /// <summary>
        /// T-105-06 续：递归收集 IR 树中所有 Image 字段非空且 PNG 尚未在 targetDir 下落盘的节点。
        /// </summary>
        /// <remarks>
        /// 用于"二次拉取"：depth=1 的 OnPullClicked 主循环只拉根节点直接子节点的整张光栅化 PNG，
        /// 而 IR writer v2 (PADR-014) 仅对 VECTOR / BOOLEAN_OPERATION / fallback 节点写 Image 字段，
        /// 这些节点常在子树深处（速度表刻度 / 阴影 / 复杂矢量等）。
        ///
        /// 幂等性：File.Exists 跳过已落盘的 PNG，重复 Pull 不会重复下载已有图片。
        /// </remarks>
        private static void CollectDeepImageNodes(IrNode node, string targetDir, List<(string FigmaId, string FileName)> outList)
        {
            if (node == null) return;
            if (!string.IsNullOrEmpty(node.Image) && !string.IsNullOrEmpty(node.Id))
            {
                string p = Path.Combine(targetDir, node.Image);
                if (!File.Exists(p))
                    outList.Add((node.Id, node.Image));
            }
            if (node.Children != null)
            {
                for (int i = 0; i < node.Children.Length; i++)
                    CollectDeepImageNodes(node.Children[i], targetDir, outList);
            }
        }

        /// <summary>
        /// T-105-06 续 2：递归收集 IR 树中所有 IMAGE fills 的 (imageRef, imageFile) 对，
        /// 仅当 imageFile PNG 在 targetDir 下尚未落盘时才纳入。
        /// </summary>
        /// <remarks>
        /// 用于"imageRef 拉取"：调用 Figma /v1/files/{key}/images 拿到 imageRef→S3url 字典后，
        /// 按本字典 imageRef 取 url 并以 fileName 落盘。
        /// 幂等性：File.Exists 跳过已落盘的 PNG。
        /// 去重：同一 imageRef 在 IR 中可能被多个节点引用（同一图片背景），只下载一次。
        /// </remarks>
        private static void CollectImageRefTargets(IrNode node, string targetDir, Dictionary<string, string> outMap)
        {
            if (node == null) return;
            if (node.Style != null && node.Style.Fills != null)
            {
                for (int i = 0; i < node.Style.Fills.Length; i++)
                {
                    var p = node.Style.Fills[i];
                    if (p == null || p.Type != "IMAGE") continue;
                    if (string.IsNullOrEmpty(p.ImageRef) || string.IsNullOrEmpty(p.ImageFile)) continue;
                    if (outMap.ContainsKey(p.ImageRef)) continue;
                    string filePath = Path.Combine(targetDir, p.ImageFile);
                    if (File.Exists(filePath)) continue;
                    outMap[p.ImageRef] = p.ImageFile;
                }
            }
            if (node.Children != null)
            {
                for (int i = 0; i < node.Children.Length; i++)
                    CollectImageRefTargets(node.Children[i], targetDir, outMap);
            }
        }

        // ════════════════════════════════════════════════════════════
        // BUILD · 从 Layout 生成界面（S4-05）
        //   选择 hmi-layout.v1.json → service 串 reader + sprite importer + UguiLayoutBuilder
        //   → 生成 Assets/HMI_Layouts/{safeName}.prefab 并打开
        // ════════════════════════════════════════════════════════════

        private VisualElement BuildFromLayoutCard()
        {
            var card = new VisualElement();
            card.AddToClassList("import-card");
            card.AddToClassList("import-card--primary");
            card.AddToClassList("figma-import-card");

            var tagLabel = new Label("BUILD");
            tagLabel.AddToClassList("import-card-tag");
            card.Add(tagLabel);

            var titleLabel = new Label("\u4ECE Layout \u751F\u6210\u754C\u9762");
            titleLabel.AddToClassList("import-card-title");
            card.Add(titleLabel);

            var descLabel = new Label(
                "\u9009\u62E9 hmi-layout.v1.json \u2192 \u81EA\u52A8\u4E32 sprite \u5BFC\u5165 \u2192 " +
                "\u751F\u6210 UGUI Prefab \u5E76\u6253\u5F00\u3002Prefab \u843D\u76D8\u4E8E Assets/HMI_Layouts/\u3002");
            descLabel.AddToClassList("import-card-desc");
            card.Add(descLabel);

            _buildFromLayoutBtn = new Button(OnBuildFromLayoutClicked)
            {
                text = "\u25B6  \u4ECE Layout \u751F\u6210\u754C\u9762"
            };
            _buildFromLayoutBtn.AddToClassList("import-card-btn");
            card.Add(_buildFromLayoutBtn);

            _buildFromLayoutStatus = new Label();
            _buildFromLayoutStatus.AddToClassList("figma-parsed-info");
            _buildFromLayoutStatus.style.marginTop = 6;
            card.Add(_buildFromLayoutStatus);

            RefreshBuildFromLayoutEnabled();
            return card;
        }

        /// <summary>
        /// 按 <c>Assets/HMI_Import/Figma/</c> 下是否存在 <c>hmi-layout.v1.json</c> 决定按钮 enable。
        /// 空 → disabled + tooltip 指向上一步（拉取卡）。
        /// </summary>
        private void RefreshBuildFromLayoutEnabled()
        {
            if (_buildFromLayoutBtn == null) return;
            bool hasLayout = HmiLayoutBuildService.HasAnyLayout();
            _buildFromLayoutBtn.SetEnabled(hasLayout);
            _buildFromLayoutBtn.EnableInClassList("import-card-btn--disabled", !hasLayout);
            _buildFromLayoutBtn.tooltip = hasLayout
                ? string.Empty
                : "\u672A\u627E\u5230 layout\u3002\u8BF7\u5148\u5728\u4E0A\u65B9\u201C\u4ECE Figma \u62C9\u53D6\u201D\u62C9\u4E00\u5E27\u3002";
        }

        /// <summary>
        /// 错误路径：TD-S4-06-02 具名化（S4-08 清偿）。按 service 已知异常集 + <see cref="HmiLayoutBuildException"/>
        /// 分别 catch，每条走同一 handler；服务层未预期异常已在 service 侧被包成
        /// <see cref="HmiLayoutBuildException"/> 抛回，所以这里不再写 <c>catch (Exception)</c> 兜底 ——
        /// 真正逃逸出本白名单的只剩"View 自身代码 bug"，正常冒泡到 Unity Console 红条。
        /// </summary>
        /// <remarks>
        /// Reason 字段格式 <c>"{ExceptionTypeName}: {Message}"</c>（TD-S4-06-02 清偿 step 3）；
        /// Dialog body 保持原样 <c>ex.Message</c>（对用户友好），只改 BuildArtifact.Failed 侧。
        /// Async 网络路径的 <c>catch (Exception)</c>（line ~384 / 585 / 645 / 733 / 761）作为 View 层
        /// 用户交互兜底保留，不在本次具名化范围（详见 tech-debt.md TD-S4-06-02 补注）。
        /// </remarks>
        private void OnBuildFromLayoutClicked()
        {
            // OpenFilePanel 需要系统绝对起点；Assets/... 不是系统路径
            var scanRootAbs = Path.GetFullPath(HmiLayoutBuildService.DefaultScanRoot);
            var initialDir = Directory.Exists(scanRootAbs)
                ? scanRootAbs
                : Path.GetFullPath("Assets");

            var picked = EditorUtility.OpenFilePanel(
                "\u9009\u62E9 " + HmiLayoutBuildService.LayoutFileName, initialDir, "json");
            if (string.IsNullOrEmpty(picked))
                return; // 用户取消 —— 正常路径，不弹 dialog 不报错

            // S4-06 · 进度推送：InProgress → Ready/Failed。
            // 写 BuildArtifact.Value 即触发 Changed 事件 → RefreshBuildFromLayoutLabel 更新 Label。
            // 不再在这里直写 _buildFromLayoutStatus.text（Gate 3 诊断补丁，避免 one-shot 与 watcher 双路）。
            // SidebarView / InspectorPanelView 订阅 _state.BuildArtifact，独立于 BuildStatus（三态）运作。
            // BuildStatus 的 Done 推送仍保留给 Sprint 5 统一收口前的向后兼容。
            if (_state != null)
                _state.BuildArtifact.Value = BuildArtifact.InProgress();

            try
            {
                var result = HmiLayoutBuildService.BuildFromLayoutFile(picked);

                // 打开 prefab（双击效果），并把它选中 + ping 到 Project 视图
                var prefab = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(result.PrefabPath);
                if (prefab != null)
                {
                    Selection.activeObject = prefab;
                    EditorGUIUtility.PingObject(prefab);
                    AssetDatabase.OpenAsset(prefab);
                }

                // S4-06 · Label / StatusMessage 文案由 RefreshBuildFromLayoutLabel 统一从
                // BuildArtifact 状态派生；这里只推状态即可。
                if (_state != null)
                    _state.BuildArtifact.Value = BuildArtifact.Ready(result.PrefabPath, result.PulledAtUtc);
            }
            // TD-S4-06-02 · 具名化白名单（S4-08 清偿）。每条走同一 local handler，
            // Reason 带 TypeName 前缀方便跨语言 grep；未预期异常已在 service 侧包成 HmiLayoutBuildException。
            catch (FileNotFoundException ex)       { HandleBuildFailure(ex); }
            catch (FormatException ex)             { HandleBuildFailure(ex); }
            catch (InvalidDataException ex)        { HandleBuildFailure(ex); }
            catch (ArgumentException ex)           { HandleBuildFailure(ex); }
            catch (DirectoryNotFoundException ex)  { HandleBuildFailure(ex); }
            catch (IOException ex)                 { HandleBuildFailure(ex); }
            catch (HmiLayoutBuildException ex)     { HandleBuildFailure(ex); }

            // Local handler —— 与 Reason/Dialog 约束绑死在同一位置，避免 7 条 catch 里重复 3 行模板
            void HandleBuildFailure(Exception ex)
            {
                // F1（S4-06）· stack trace 进 Console；DisplayDialog 显示 ex.Message 保留原友好度
                Debug.LogException(ex);

                // TD-S4-06-02 step 3 · Reason 格式 "{TypeName}: {Message}"，跨语言 grep 可定位
                string reason = $"{ex.GetType().Name}: {ex.Message}";

                // S4-06 · Label / StatusMessage 由 RefreshBuildFromLayoutLabel 派生
                if (_state != null)
                    _state.BuildArtifact.Value = BuildArtifact.Failed(reason);

                // Dialog 文案保持 S4-06 原样（title + body = ex.Message + "知道了"）
                EditorUtility.DisplayDialog(
                    "\u4ECE Layout \u751F\u6210\u5931\u8D25",
                    ex.Message,
                    "\u77E5\u9053\u4E86");
            }
        }
    }
}
