using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace HmiStudio.Ui.Services
{
    /// <summary>
    /// Sprint 5 demo Task 5 · UI Toolkit PanelSettings 自动 FindOrCreate 服务。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 借鉴 Unity AI Assistant <c>UITools.EnsureRuntimePanel / CreatePanelSettings</c> 算法：
    /// 找现有 default theme + 设 ScaleWithScreenSize + reference resolution 1440x720。
    /// 算法借鉴，代码独立实现。
    /// </para>
    /// <para>
    /// 落盘路径：<c>Assets/HMI_Layouts/HmiDefaultPanelSettings.asset</c>。
    /// 优先匹配 name == "HmiDefaultPanelSettings"，避免误用 host project 的其它 PanelSettings。
    /// </para>
    /// <para>
    /// ThemeStyleSheet 找不到时只 LogWarning 不 throw —— PanelSettings 仍可创建，
    /// UI Toolkit 渲染会缺失 base style 但不崩，符合 demo 模式接受度。
    /// </para>
    /// </remarks>
    public static class HmiPanelSettingsService
    {
        // ── 落盘约定 ──
        private const string LayoutsDir = "Assets/HMI_Layouts";
        private const string AssetName = "HmiDefaultPanelSettings";
        private const string AssetExt = ".asset";

        // Tuanjie / Unity UI Toolkit 内置 default runtime theme（fallback 路径）
        private const string FallbackThemePath =
            "Packages/com.unity.ui/PackageResources/StyleSheets/Default/UnityDefaultRuntimeTheme.tss";

        /// <summary>
        /// 查找现有 HMI 默认 PanelSettings，找不到则创建。
        /// </summary>
        /// <returns>(guid, assetPath) —— guid 来自 AssetDatabase，path 形如 Assets/HMI_Layouts/HmiDefaultPanelSettings.asset。</returns>
        public static (string guid, string path) FindOrCreateDefault()
        {
            // Step 1 · 先按 name 匹配现有的 HmiDefaultPanelSettings
            var existingGuids = AssetDatabase.FindAssets("t:PanelSettings");
            foreach (var existingGuid in existingGuids)
            {
                var existingPath = AssetDatabase.GUIDToAssetPath(existingGuid);
                var existing = AssetDatabase.LoadAssetAtPath<PanelSettings>(existingPath);
                if (existing != null && existing.name == AssetName)
                {
                    return (existingGuid, existingPath);
                }
            }

            // Step 2 · 创建目录
            if (!AssetDatabase.IsValidFolder(LayoutsDir))
            {
                AssetDatabase.CreateFolder("Assets", "HMI_Layouts");
            }

            // Step 3 · 配置 PanelSettings
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            settings.name = AssetName;
            settings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            settings.referenceResolution = new Vector2Int(1440, 720);
            settings.match = 0.5f; // width vs height match · 0.5 各半

            // Step 4 · ThemeStyleSheet —— 项目内优先，找不到 fallback Packages 路径
            var theme = ResolveDefaultTheme();
            if (theme == null)
            {
                Debug.LogWarning(
                    "[HmiPanelSettingsService] Default ThemeStyleSheet not found · " +
                    "created PanelSettings without theme · UI Toolkit base styles 可能缺失");
            }
            settings.themeStyleSheet = theme;

            // Step 5 · 落盘
            var assetPath = $"{LayoutsDir}/{AssetName}{AssetExt}";
            AssetDatabase.CreateAsset(settings, assetPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            var newGuid = AssetDatabase.AssetPathToGUID(assetPath);
            return (newGuid, assetPath);
        }

        /// <summary>
        /// 优先取项目内已有的任意 ThemeStyleSheet，没有则尝试 Tuanjie/Unity UI Toolkit 内置 default theme。
        /// 都找不到返回 null（调用方负责 LogWarning）。
        /// </summary>
        private static ThemeStyleSheet ResolveDefaultTheme()
        {
            var themeGuids = AssetDatabase.FindAssets("t:ThemeStyleSheet");
            foreach (var guid in themeGuids)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var tss = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(path);
                if (tss != null) return tss;
            }

            // Fallback —— Packages 内置路径（Tuanjie 1.6.8 路径可能不同，找不到返回 null）
            return AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(FallbackThemePath);
        }
    }
}
