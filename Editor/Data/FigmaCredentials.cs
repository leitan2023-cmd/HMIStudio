using UnityEditor;

namespace HmiStudio.Data
{
    /// <summary>
    /// Figma 凭证本地存储。
    ///
    /// PAT 仅保存在 Unity 的 EditorPrefs（机器本地用户偏好），
    /// 不随工程迁移、不进入版本控制、不写入 Library/。
    /// 一台机器对应一个 PAT，够 Alpha 单用户场景使用。
    ///
    /// Sprint 3 范围内不做账号切换；S3+ 评估是否扩展为多账号。
    /// </summary>
    public static class FigmaCredentials
    {
        private const string KeyPat   = "HMI.Workspace.Figma.PAT";
        private const string KeyUser  = "HMI.Workspace.Figma.UserName";
        private const string KeyEmail = "HMI.Workspace.Figma.Email";

        public static string Pat
        {
            get => EditorPrefs.GetString(KeyPat, string.Empty);
            set => EditorPrefs.SetString(KeyPat, value ?? string.Empty);
        }

        public static string UserName
        {
            get => EditorPrefs.GetString(KeyUser, string.Empty);
            set => EditorPrefs.SetString(KeyUser, value ?? string.Empty);
        }

        public static string Email
        {
            get => EditorPrefs.GetString(KeyEmail, string.Empty);
            set => EditorPrefs.SetString(KeyEmail, value ?? string.Empty);
        }

        public static bool HasPat => !string.IsNullOrWhiteSpace(Pat);

        public static bool IsConnected => HasPat && !string.IsNullOrWhiteSpace(UserName);

        public static void Clear()
        {
            EditorPrefs.DeleteKey(KeyPat);
            EditorPrefs.DeleteKey(KeyUser);
            EditorPrefs.DeleteKey(KeyEmail);
        }
    }
}
