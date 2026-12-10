namespace AgentDesk
{
    /// <summary>
    /// The app's display name. Code, package ids and settings file names keep the original "AgentDesk"
    /// names so existing installs, Git URLs and saved settings keep working.
    /// </summary>
    public static class AppInfo
    {
        public const string Name = "K-Link";
        /// <summary>Name of the built exe (without .exe).</summary>
        public const string ExeName = "K-Link";
        /// <summary>The app's name before 1.3.0: its data folder is migrated on first start.</summary>
        public const string LegacyName = "AgentDesk";
    }
}
