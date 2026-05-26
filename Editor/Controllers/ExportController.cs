using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using HmiStudio.Core;
using HmiStudio.Data;

namespace HmiStudio.Ui.Controllers
{
    /// <summary>
    /// Export 工作区控制器 — Pipeline 第四段的真实落点。
    ///
    /// Alpha / Sprint 2 目标：最小交付链路。
    ///   - 把当前 active scene 另存为 Assets/HMI_Export/HMI_Export_&lt;timestamp&gt;.unity
    ///   - 写回 WorkspaceState.ExportStatus = Done，写状态消息，RevealInFinder 给用户直观可感
    ///   - 不追求 .unitypackage / zip / OEM 交付包，那是后续 Sprint
    ///
    /// 前置条件：必须有一个已生成（非 Untitled）的场景。否则提示用户去 Build 段先生成。
    /// </summary>
    public sealed class ExportController : IController
    {
        private readonly WorkspaceState _state;
        private const string ExportFolder = "Assets/HMI_Export";

        /// <summary>最近一次成功导出的 Asset 路径（供 View 显示 / 再次打开）。</summary>
        public string LastExportPath { get; private set; }

        public ExportController(WorkspaceState state)
        {
            _state = state;
        }

        public void Initialize() { }

        /// <summary>
        /// 最小导出：把当前 active scene 保存一份到 Assets/HMI_Export/ 下带时间戳的 .unity 文件。
        /// 成功后写 ExportStatus=Done 并 RevealInFinder。
        /// </summary>
        public bool ExportCurrentScene()
        {
            using var _t = PerfTrace.Begin("ExportController.ExportCurrentScene");

            var scene = EditorSceneManager.GetActiveScene();
            if (!scene.IsValid())
            {
                FailWith("\u5F53\u524D\u6CA1\u6709\u53EF\u5BFC\u51FA\u7684\u573A\u666F \u2014 \u8BF7\u5148\u5728 Build \u6BB5\u751F\u6210\u6F14\u793A\u573A\u666F");
                return false;
            }

            try
            {
                _state.ExportStatus.Value = StageStatus.InProgress;
                _state.StatusMessage.Value = "\u5BFC\u51FA \u00B7 \u6B63\u5728\u4FDD\u5B58\u6F14\u793A\u7ED3\u679C\u2026";

                EnsureExportFolder();

                var ts = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var path = $"{ExportFolder}/HMI_Export_{ts}.unity";

                // saveAsCopy=true 避免改动当前编辑中的场景文件
                bool saved = EditorSceneManager.SaveScene(scene, path, saveAsCopy: true);
                if (!saved)
                {
                    FailWith("\u2717 \u5BFC\u51FA\u5931\u8D25 \u2014 \u65E0\u6CD5\u4FDD\u5B58\u573A\u666F");
                    return false;
                }

                AssetDatabase.Refresh();
                LastExportPath = path;
                _state.ExportStatus.Value = StageStatus.Done;
                var msg = $"\u2713 \u5DF2\u5BFC\u51FA\u81F3 {path}";
                _state.StatusMessage.Value = msg;
                ActionEvents.Executed.Publish(new ActionExecutedEvent("Export", msg));

                // 弹出系统文件管理器让用户直观可感
                var abs = System.IO.Path.GetFullPath(path);
                EditorUtility.RevealInFinder(abs);
                return true;
            }
            catch (Exception ex)
            {
                FailWith($"\u2717 \u5BFC\u51FA\u5F02\u5E38: {ex.Message}");
                return false;
            }
        }

        private void EnsureExportFolder()
        {
            if (!AssetDatabase.IsValidFolder(ExportFolder))
            {
                AssetDatabase.CreateFolder("Assets", "HMI_Export");
            }
        }

        private void FailWith(string msg)
        {
            _state.ExportStatus.Value = StageStatus.Empty;
            _state.StatusMessage.Value = msg;
            ActionEvents.Failed.Publish(new ActionFailedEvent("Export", msg));
        }

        public void Dispose() { }
    }
}
