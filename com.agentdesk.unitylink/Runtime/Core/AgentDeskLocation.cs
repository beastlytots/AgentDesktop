using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AgentDesk
{
    /// <summary>
    /// Writes ~/.agentdesk/location.json on startup so other tools (the MCP for Unity connector)
    /// can find this install's settings file and exe, including portable installs.
    /// </summary>
    public static class AgentDeskLocation
    {
        public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agentdesk", "location.json");

        public static void Publish()
        {
            if (Application.isEditor) return; // Play mode in the Editor shouldn't redirect the real app's config.
            try
            {
                var appFolder = AppSettings.PortableFolder;
                string exe = null;
                if (appFolder != null)
                {
                    var candidate = Path.Combine(appFolder, Application.productName + ".exe");
                    if (File.Exists(candidate)) exe = candidate;
                }

                var info = new JObject
                {
                    ["settingsPath"] = AppSettings.FilePath,
                    ["dataFolder"] = AppSettings.DataFolder,
                    ["exePath"] = exe,
                    ["version"] = Application.version,
                    ["updated"] = DateTime.UtcNow.ToString("o")
                };
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, info.ToString(Formatting.Indented));
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AgentDesk] Could not write " + FilePath + ": " + e.Message);
            }
        }
    }
}
