using System;
using System.Collections.Generic;
using MCPForUnity.Editor.Clients;
using MCPForUnity.Editor.Models;

namespace AgentDesk.McpForUnityConnector
{
    /// <summary>
    /// Registers "AgentDesk" as a client in MCP for Unity (Window > MCP for Unity > Clients).
    /// MCP for Unity discovers this class automatically (TypeCache) and treats it like Claude Desktop:
    /// Configure writes the "unityMCP" entry under "mcpServers" in agentdesk_settings.json,
    /// keeping AgentDesk's other settings, and keeps the server version in sync with the plugin.
    /// AgentDesk notices the change and reconnects by itself.
    /// </summary>
    public class AgentDeskConfigurator : JsonFileMcpConfigurator
    {
        public const string ClientName = "AgentDesk";

        public AgentDeskConfigurator() : base(new McpClient
        {
            name = ClientName,
            windowsConfigPath = AgentDeskLocator.DefaultSettingsPath,
            macConfigPath = AgentDeskLocator.DefaultSettingsPath,
            linuxConfigPath = AgentDeskLocator.DefaultSettingsPath,
            SupportsHttpTransport = true,   // AgentDesk speaks Streamable HTTP ("url") too
            StripEnvWhenNotRequired = false // keep the optional project pin (env) across rewrites
        })
        { }

        /// <summary>Resolved live, so a portable AgentDesk or one started later is picked up.</summary>
        public override string GetConfigPath() => AgentDeskLocator.ResolveSettingsPath();

        public override bool IsInstalled => AgentDeskLocator.IsAgentDeskKnown;

        public override void Configure()
        {
            base.Configure();
            AgentDeskLocator.ApplyPin(GetConfigPath());
        }

        public override IList<string> GetInstallationSteps() => new List<string>
        {
            "Run AgentDesk.exe once (it records where its settings live), or pick its folder in Tools > AgentDesk Connector",
            "Click Configure for AgentDesk here",
            "AgentDesk reloads its MCP servers automatically - the sidebar shows unityMCP with a green dot",
            "Optional: Tools > AgentDesk Connector > 'Pin AgentDesk to this project' when several Editors are open"
        };

        static readonly ConfiguredTransport[] Transports = { ConfiguredTransport.Stdio, ConfiguredTransport.Http };
        public override IReadOnlyList<ConfiguredTransport> SupportedTransports => Transports;
    }
}
