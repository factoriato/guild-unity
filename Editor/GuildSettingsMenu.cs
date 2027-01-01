using UnityEditor;
using UnityEngine;

namespace Factoriato.Guild
{
    static class GuildSettingsMenu
    {
        const string Folder = "Assets/Guild/Resources";
        const string AssetPath = Folder + "/GuildSettings.asset";

        [MenuItem("Guild/Settings", priority = 1)]
        static void Open()
        {
            var settings = AssetDatabase.LoadAssetAtPath<GuildSettings>(AssetPath);
            if (settings == null)
            {
                if (!AssetDatabase.IsValidFolder("Assets/Guild")) AssetDatabase.CreateFolder("Assets", "Guild");
                if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/Guild", "Resources");
                settings = ScriptableObject.CreateInstance<GuildSettings>();
                AssetDatabase.CreateAsset(settings, AssetPath);
                AssetDatabase.SaveAssets();
            }
            Selection.activeObject = settings;
            EditorGUIUtility.PingObject(settings);
        }

        [MenuItem("Guild/Open console", priority = 20)]
        static void Console()
        {
            var settings = AssetDatabase.LoadAssetAtPath<GuildSettings>(AssetPath);
            Application.OpenURL(settings != null ? settings.endpoint : "http://localhost:8700");
        }
    }
}
