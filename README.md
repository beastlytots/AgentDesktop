# AgentDesk: Poolside Laguna and Gemma → Unity 6 (via MCP)

AgentDesk is a standalone Windows desktop chat app built with Unity 6. It works like Claude Desktop with two differences:

* **The models:** Poolside **Laguna**, **Gemma**, or any model you run yourself with **Ollama** (free, local). Gemma hosted on Google AI Studio and any other OpenAI-compatible server also work.
* **The Unity bridge:** it is a full **MCP client**, so it drives another Unity project through **MCP for Unity** the same way Claude Desktop does. It can also use any other MCP server.

```
 ┌──────────────┐  HTTPS/SSE   ┌─────────────────────────┐
 │  AgentDesk   │ ───────────▶ │ Poolside / Gemma / ...  │
 │  (.exe)      │              └─────────────────────────┘
 │              │  MCP stdio   ┌─────────────────────────┐  TCP   ┌───────────────────────┐
 │              │ ───────────▶ │ mcp-for-unity (uvx)     │ ─────▶ │ Unity 6 Editor        │
 └──────────────┘  or HTTP     └─────────────────────────┘        │ (your other project,  │
                                                                  │  MCP for Unity pkg)   │
                                                                  └───────────────────────┘
```

## Install from GitHub (Unity Package Manager)

This repo holds two Unity packages. Each one installs straight from GitHub; the repo is `beastlytots/AgentDesktop`.

| Package | Install it into | Git URL (*Package Manager > + > Add package from git URL…*) |
|---|---|---|
| **AgentDesk app** | a new, empty Unity 6 project, to build `AgentDesk.exe` | `https://github.com/beastlytots/AgentDesktop.git?path=/com.agentdesk.unitylink` |
| **AgentDesk Connector** (optional) | your **game** project, which already has MCP for Unity | `https://github.com/beastlytots/AgentDesktop.git?path=/com.agentdesk.mcpforunity-connector` |

You can also add them to `Packages/manifest.json` under `"dependencies"`:

```json
"com.agentdesk.unitylink": "https://github.com/beastlytots/AgentDesktop.git?path=/com.agentdesk.unitylink",
"com.agentdesk.mcpforunity-connector": "https://github.com/beastlytots/AgentDesktop.git?path=/com.agentdesk.mcpforunity-connector"
```

* **Pin a version:** add `#v1.1.0` (a git tag) or `#main` at the end of the URL. Without it, Unity locks to the commit it first downloads. To update, use the package's **Update** button or delete its entry from the `"lock"` section of `Packages/packages-lock.json`.
* **Git must be installed** on the PC (`git --version`), because Unity uses it to download git packages.
* **Private repos** work if Git can log in to GitHub on that PC, for example through Git Credential Manager, which comes with Git for Windows.
* Unity installs the Newtonsoft JSON dependency automatically.
* The `ollama/` folder isn't a Unity package: download it from GitHub (Code > Download ZIP) or run the in-app **Install Ollama** button instead.

## What's in this repo

| Path | What it is |
|---|---|
| `com.agentdesk.unitylink/` | **The Unity package**: all the C# scripts, styles and the editor build menu. `package.json` declares its dependencies, so Unity installs Newtonsoft JSON for you. |
| `com.agentdesk.mcpforunity-connector/` | **Add-on for MCP for Unity (Coplay)**, installed in the *game* project. It adds "AgentDesk" to MCP for Unity's client list and a **Tools > AgentDesk Connector** window. |
| `ollama/` | `install-ollama.cmd`: one double-click to install Ollama and download a Gemma model. See [ollama/README.md](ollama/README.md). |
| `com.agentdesk.unitylink/Tests~/Harness/` | Offline tests for the providers and the MCP client. Unity ignores folders ending in `~`. |

There is no prebuilt app here: you build `AgentDesk.exe` yourself from these scripts in a new Unity project (steps below).

## Requirements on the other computer

1. **To build the app:** Unity 6 (6000.0 or newer) with **Windows Build Support (Mono)**, which you add in Unity Hub > Installs > Add modules.
2. **For the Unity bridge** (the same requirements as Claude Desktop with MCP for Unity):
   * [uv](https://docs.astral.sh/uv/) installed. It provides `uvx`: `powershell -c "irm https://astral.sh/uv/install.ps1 | iex"`
   * The **MCP for Unity** package installed in the Unity project you want to control, and that project open in the Unity Editor. MCP for Unity's own window lets you start the bridge.
3. **For the models:** at least one of these:
   * a Poolside API key, or
   * Ollama (free). Install it with the **Install Ollama** button in AgentDesk or with `ollama/install-ollama.cmd`, or
   * a Google AI Studio API key (for hosted Gemma).

## Build the app

1. In Unity Hub, create a new, empty **Unity 6** project (any template, for example "Universal 3D" or "3D (Built-In)"). Use a separate project so these player settings stay away from your game.
2. Add the package using any one of these:
   * **From GitHub:** *Window > Package Manager > + > Add package from git URL…* with `https://github.com/beastlytots/AgentDesktop.git?path=/com.agentdesk.unitylink`
   * **From a downloaded copy:** *+ > Install package from disk…* and pick `com.agentdesk.unitylink/package.json`.
   * **Embedded:** with Unity closed, copy the `com.agentdesk.unitylink` folder into the project's `Packages/` folder. Do this if you want to edit the scripts.

   Unity installs the dependency (`com.unity.nuget.newtonsoft-json`) automatically.
3. Open the project and run **Tools > AgentDesk > 1. Create App Scene**. Press Play to try the app inside the Editor.
4. Run **Tools > AgentDesk > 3. Build Windows exe** and choose an output folder. This applies the desktop player settings (windowed and resizable at 1400×900, run in background, Mono, no stripping) and builds `AgentDesk.exe`.
5. Run the exe, then set it up:
   1. Click **Settings**.
      * Under **Model providers**, set the API key and check the model name. Use **List models** to see what the server offers, and **Test connection** to try it.
      * Under **Ollama**, download and pick a local model.
      * Under **MCP servers**, the default entry is MCP for Unity over stdio. **Import from Claude Desktop** copies an existing Claude Desktop MCP config.
   2. Click **Save & reconnect**. The sidebar shows `unityMCP (N tools)` with a green dot once the bridge is connected.
   3. Pick a model at the top and start chatting.

To copy the app to another PC, copy the whole build output folder (the exe plus `AgentDesk_Data`, `MonoBleedingEdge` and the DLLs next to it).

To build from the command line:

```
Unity.exe -batchmode -quit -projectPath <proj> -executeMethod AgentDesk.EditorTools.AgentDeskSetup.BuildFromCommandLine -agentdeskOut <folder>
```

## Ollama (free local models)

Ollama is a free app that downloads open models (Gemma, Llama, Qwen and others) and runs them on your own GPU. You don't need an API key, there's no per-message cost, and nothing leaves your PC. It runs a small local server at `http://localhost:11434`, and AgentDesk talks to that server.

**Setup:**

1. Install Ollama: either **Settings > Ollama > Install Ollama** in AgentDesk (Windows), double-click `ollama/install-ollama.cmd`, or download it from <https://ollama.com/download>.
2. In AgentDesk, open **Settings > Ollama**:
   * The status line shows whether Ollama is running. **Start Ollama** launches it if it's installed but stopped. **Get Ollama** opens the download page if it isn't installed.
   * **Download a model:** type a name (or click a suggestion such as `gemma4` or `gemma3:12b`) and press **Download**. A progress bar is shown; press the button again to cancel.
   * **Installed models** lists each model's size and what it can do (tools, thinking, vision, max context). **Use** makes it the active model; **Delete** asks for confirmation before it removes the model.
3. Press **Save & reconnect**.

**How AgentDesk handles Ollama:**

* **Auto-start:** "Start Ollama automatically when AgentDesk opens" is on by default. It only applies when at least one Ollama provider exists. If AgentDesk starts Ollama, Ollama keeps running after AgentDesk closes.
* **Native API with a large context:** AgentDesk uses Ollama's native `/api/chat` with **context length 32K** by default. The Unity tool list is large, and Ollama's small default context would cut it off without any warning. If a prompt still fills the window, AgentDesk adds a note telling you to raise it.
* **Models without tool support:** if a model doesn't support tool calling, AgentDesk switches to prompted tool calls automatically.
* **Per-provider options:** context length, how long the model stays loaded in memory (`30m` by default), and "Show thinking" for models that support it.
* **VRAM guide:** a 4B model needs about 4 GB of VRAM, 12B about 9 GB, and 27B about 18 GB. A larger context also uses more memory.
* **Another PC on your network:** point the Ollama server URL at that machine, for example `http://192.168.1.20:11434`.

## Providers

| Preset | API type | Base URL | Model | Tools |
|---|---|---|---|---|
| Poolside Laguna | OpenAICompatible | `https://inference.poolside.ai/v1` | `poolside/laguna-s-2.1` (or `poolside/laguna-m.1`) | Native |
| Gemma 4 (Ollama, local) | Ollama | `http://localhost:11434` | `gemma4` (or any installed tag) | Native, falling back to prompted automatically |
| Ollama (any installed model) | Ollama | `http://localhost:11434` | anything listed by Settings > Ollama | Native, falling back to prompted automatically |
| Gemma (Google AI Studio) | Gemini | `https://generativelanguage.googleapis.com/v1beta` | `gemma-3-27b-it` | Prompted, with the system prompt folded into the first user message |

* **API keys:** write `env:POOLSIDE_API_KEY` or `env:GEMINI_API_KEY` to read the key from an environment variable. This is recommended, because a key typed directly is saved in plain text in the settings file.
* **Tool calling modes:**
  * `Native` uses the API's own function calling.
  * `Prompted` lists the tools in the system prompt and reads `<tool_call>{...}</tool_call>` blocks from the model's reply. Use it for models without function calling, such as hosted Gemma 3. The blocks are hidden while the reply streams in.
  * `None` means chat only.
* **Thinking:** Poolside's `reasoning_content` and Gemini "thought" parts appear in a collapsible **Thinking** section above the reply.
* **Other servers:** Poolside through OpenRouter, NVIDIA NIM, Baseten, LM Studio or vLLM all work as an `OpenAICompatible` provider; change the base URL and model.
* **Check model IDs:** they change over time. Use **List models** to confirm the exact ID for your account.

## MCP servers (the Unity bridge)

The format is the same as Claude Desktop's `claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "unityMCP": {
      "command": "uvx",
      "args": ["--from", "mcpforunityserver==10.3.0", "mcp-for-unity", "--transport", "stdio"]
    },
    "unityHttp": { "url": "http://localhost:8080/mcp", "disabled": true }
  }
}
```

* **stdio:** `command`, `args`, `env`, `cwd`. The app finds `uvx` and `npx` on PATH, and also in `%USERPROFILE%\.local\bin` and `%APPDATA%\npm`. `.cmd`/`.bat` launchers are run through `cmd.exe`. On exit, the app closes the whole server process tree, so no orphaned Python process keeps the Unity port busy.
* **HTTP:** `url`, plus optional `headers` (for example `"Authorization": "env:MY_TOKEN"`). This uses MCP Streamable HTTP with session IDs.
* **Optional fields:** `"disabled": true` and `"timeoutSeconds": 180`.
* **Tool names:** tools are shown to the model as `server__tool`, for example `unityMCP__manage_scene`. If a server sends `instructions`, they are added to the system prompt.
* **Status and logs:** click a server in the sidebar to see its log (including stderr) and to reconnect it.

### One-click setup from Unity: the AgentDesk Connector

This optional add-on lets MCP for Unity configure AgentDesk the same way it configures Claude Desktop. MCP for Unity itself is **not** modified: the add-on uses MCP for Unity's built-in client plug-in point. That means MCP for Unity keeps updating normally, and the add-on keeps AgentDesk's server version matched to the plugin.

**Install** (in the Unity project you want AgentDesk to control, which already has MCP for Unity 10.x):

1. Add it from GitHub: *Package Manager > + > Add package from git URL…* with `https://github.com/beastlytots/AgentDesktop.git?path=/com.agentdesk.mcpforunity-connector`. You can also copy the folder into the project's `Packages/` folder.
   The add-on only compiles when MCP for Unity is present; without it, it does nothing.
2. Run AgentDesk.exe once. On startup it writes `%USERPROFILE%\.agentdesk\location.json`, which tells the connector where its settings file and exe are. A portable install works too.

**Connect** (either way works):

* **From MCP for Unity:** open **Window > MCP for Unity > Clients**, choose **AgentDesk**, and click **Configure**.
* **From the connector window:** open **Tools > AgentDesk Connector** and click **Connect this project to AgentDesk**.

Either way, the `unityMCP` entry is written into AgentDesk's `agentdesk_settings.json`. AgentDesk's other settings are kept, and it uses the transport (stdio or HTTP) you picked in MCP for Unity. **AgentDesk notices the change and reconnects by itself**, so you don't need to restart it.

**Extras in the connector window:**

* **Pin AgentDesk to this project:** adds `UNITY_MCP_DEFAULT_INSTANCE=<project folder name>` so AgentDesk controls this project even when several Unity Editors are open. This applies to stdio only.
* **Launch AgentDesk** starts the app.
* **Choose AgentDesk folder…** is for a copy that has never run on this PC, or a portable copy. If you pick the exe's folder, AgentDesk switches to portable mode.
* **Disconnect** removes the `unityMCP` entry; nothing else in AgentDesk's settings changes.

### Approvals

Each tool call shows a card with **Allow once / Always allow / Deny**. "Always allow" is remembered per tool. Settings has an **Auto-approve all tool calls** option; leave it off for projects you care about. **Stop** cancels the running request and any approvals that are waiting.

## Where data is stored

* **Default:** `%USERPROFILE%\AppData\LocalLow\AgentDesk\AgentDesk\`, which holds `agentdesk_settings.json` and `conversations/*.json`.
* **Location file:** on every start, AgentDesk writes the real path to `%USERPROFILE%\.agentdesk\location.json` (used by the connector).
* **Changes made by other tools:** if another tool edits `mcpServers` in the settings file while AgentDesk is running, AgentDesk reloads those servers and reconnects automatically. It waits until the current reply has finished.
* **Portable mode:** put an `agentdesk_settings.json` file next to `AgentDesk.exe` (copy it from the default location). The app then keeps all its data beside the exe, so the whole folder can be moved to another PC.

## Editing the packages

If you add or rename files, open the package in a Unity project where it's **embedded** (copied into `Packages/`). Unity creates the matching `.meta` files there; commit those along with your changes. Packages installed from git are read-only, so Unity ignores any file without a committed `.meta`.

## Code map (`com.agentdesk.unitylink/Runtime`)

| File | Role |
|---|---|
| `Core/ChatModels.cs` | Messages, tool calls, requests and results |
| `Core/AppSettings.cs` | Settings, presets, `env:` secrets, portable/persistent storage |
| `Core/ConversationStore.cs` | Saves chats as JSON |
| `Providers/OpenAICompatibleProvider.cs` | `/chat/completions` with SSE streaming, tool-call delta assembly and reasoning (Poolside, Ollama, ...) |
| `Providers/GeminiProvider.cs` | Google AI Studio `streamGenerateContent` (Gemma/Gemini) and schema cleaning |
| `Providers/OllamaProvider.cs` | Ollama native `/api/chat` (NDJSON streaming, `num_ctx`, thinking, automatic tool fallback) |
| `Providers/OllamaService.cs` | Ollama status/version, list/show/pull/delete models, find and start `ollama serve` |
| `Providers/PromptedToolsProvider.cs` | Tool calling for models without function calling |
| `Mcp/McpTransports.cs` | stdio (child process) and Streamable HTTP transports |
| `Mcp/McpClient.cs` | JSON-RPC: `initialize`, `tools/list` (paged), `tools/call`, ping, cancellation |
| `Mcp/McpHub.cs` | Several servers at once, tool name mapping, status and logs |
| `Agent/AgentSession.cs` | The agent loop: model → tools → results → model, with approvals and history repair |
| `UI/*.cs`, `Resources/AgentDesk/*.uss` | UI Toolkit interface, built in code: sidebar, chat, markdown, tool cards, settings |

To add a new provider kind, implement `IChatProvider` and add it in `ProviderFactory.Create`.

## Running the offline tests

```
cd com.agentdesk.unitylink/Tests~/Harness
python mock.py 8765 requests.log        # terminal 1: fake Poolside/Gemini streaming server
dotnet run -- 8765                      # terminal 2: needs the .NET 8 SDK
```

The tests check:

* Poolside-style streaming with reasoning and tool-call deltas split across chunks.
* Ollama native streaming with thinking and tool calls, plus the automatic fallback for a model without tool support.
* Hosted-Gemma prompted tools with a folded system prompt, and that tool blocks stay hidden while streaming.
* Gemini schema cleaning.
* A real `initialize` and `tools/list` handshake with `mcp-for-unity` through `uvx`.

## Troubleshooting

* **"Can't reach Ollama":** start it from Settings > Ollama, or run `ollama serve`.
* **"model not found" with Ollama:** download the model first (Settings > Ollama > Download a model).
* **Ollama is slow or runs out of memory:** pick a smaller model, or lower the context length.
* **`unityMCP failed`:** click the server to read its log.
  * `Could not start 'uvx'` means uv is not installed.
  * If it connects but tool calls fail, the Unity Editor isn't open or the MCP for Unity bridge isn't running in it.
* **HTTP 401/403 from a provider:** the key is wrong, or the `env:` variable isn't set. Restart the app after you set an environment variable.
* **The model ignores tools:** switch that provider to `Prompted`, or use a model that supports function calling (Gemma 4 on Ollama, Laguna).
* **Gemma on AI Studio says "Developer instruction is not enabled":** turn on "Put system prompt in first user message".
* **Player log:** `%USERPROFILE%\AppData\LocalLow\AgentDesk\AgentDesk\Player.log`
* **AgentDesk is missing from MCP for Unity's client list:** check that MCP for Unity is version 10.x and the connector is in `Packages/`, then let Unity recompile.
