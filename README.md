# K-Link: Poolside Laguna, Gemma, ChatGPT and Codex → Unity 6, Blender and Visual Studio (via MCP)

K-Link (called AgentDesk before version 1.3) is a standalone Windows desktop chat app built with Unity 6. It works like Claude Desktop, with these differences:

* **The models:** Poolside **Laguna**, **Gemma**, OpenAI's **ChatGPT** and **Codex** models, or any model you run yourself with **Ollama** (free, local). Gemma hosted on Google AI Studio and any other OpenAI-compatible server also work.
* **Images both ways:** attach or paste pictures for the model to look at, and see screenshots and images that tools save into your Unity project right in the chat.
* **Readable code:** code blocks are coloured like Visual Studio (C#, C++, shaders, Python, JSON, XML, shell) and each has a **Copy code** button.
* **Unity know-how for smaller models:** a Unity playbook in the system prompt, a short essential tool list for models such as Laguna and Gemma, resource reading, and an automatic compile check after every script change.
* **Unity, Blender and Visual Studio:** it is a full **MCP client**, so it drives another Unity project through **MCP for Unity**, Blender through **MCP for Blender** and Visual Studio through an MCP extension, the same way Claude Desktop does. Every provider can use them. It can also use any other MCP server.

```
 ┌──────────────┐  HTTPS/SSE   ┌─────────────────────────┐
 │  K-Link      │ ───────────▶ │ Poolside/Gemma/OpenAI...│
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
| **K-Link app** | a new, empty Unity 6 project, to build `K-Link.exe` | `https://github.com/beastlytots/AgentDesktop.git?path=/com.agentdesk.unitylink` |
| **K-Link Connector** (optional) | your **game** project, which already has MCP for Unity | `https://github.com/beastlytots/AgentDesktop.git?path=/com.agentdesk.mcpforunity-connector` |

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
| `com.agentdesk.mcpforunity-connector/` | **Add-on for MCP for Unity (Coplay)**, installed in the *game* project. It adds "K-Link" to MCP for Unity's client list and a **Tools > K-Link Connector** window. |
| `ollama/` | `install-ollama.cmd`: one double-click to install Ollama and download a Gemma model. See [ollama/README.md](ollama/README.md). |
| `com.agentdesk.unitylink/Tests~/Harness/` | Offline tests for the providers and the MCP client. Unity ignores folders ending in `~`. |

There is no prebuilt app here: you build `K-Link.exe` yourself from these scripts in a new Unity project (steps below).

## Requirements on the other computer

1. **To build the app:** Unity 6 (6000.0 or newer) with **Windows Build Support (Mono)**, which you add in Unity Hub > Installs > Add modules.
2. **For the Unity bridge** (the same requirements as Claude Desktop with MCP for Unity):
   * [uv](https://docs.astral.sh/uv/) installed. It provides `uvx`: `powershell -c "irm https://astral.sh/uv/install.ps1 | iex"`
   * The **MCP for Unity** package installed in the Unity project you want to control, and that project open in the Unity Editor. MCP for Unity's own window lets you start the bridge.
3. **For the models:** at least one of these:
   * a Poolside API key, or
   * Ollama (free). Install it with the **Install Ollama** button in K-Link or with `ollama/install-ollama.cmd`, or
   * a Google AI Studio API key (for hosted Gemma).

## Build the app

1. In Unity Hub, create a new, empty **Unity 6** project (any template, for example "Universal 3D" or "3D (Built-In)"). Use a separate project so these player settings stay away from your game.
2. Add the package using any one of these:
   * **From GitHub:** *Window > Package Manager > + > Add package from git URL…* with `https://github.com/beastlytots/AgentDesktop.git?path=/com.agentdesk.unitylink`
   * **From a downloaded copy:** *+ > Install package from disk…* and pick `com.agentdesk.unitylink/package.json`.
   * **Embedded:** with Unity closed, copy the `com.agentdesk.unitylink` folder into the project's `Packages/` folder. Do this if you want to edit the scripts.

   Unity installs the dependency (`com.unity.nuget.newtonsoft-json`) automatically.
3. Open the project and run **Tools > K-Link > 1. Create App Scene**. Press Play to try the app inside the Editor.
4. Run **Tools > K-Link > 3. Build Windows exe** and choose an output folder. This applies the desktop player settings (windowed and resizable at 1400×900, run in background, Mono, no stripping) and builds `K-Link.exe`.
5. Run the exe, then set it up:
   1. Click **Settings**.
      * Under **Model providers**, set the API key and check the model name. Use **List models** to see what the server offers, and **Test connection** to try it.
      * Under **Ollama**, download and pick a local model.
      * Under **MCP servers**, the default entry is MCP for Unity over stdio. **Import from Claude Desktop** copies an existing Claude Desktop MCP config.
   2. Click **Save & reconnect**. The sidebar shows `unityMCP (N tools)` with a green dot once the bridge is connected.
   3. Pick a model at the top and start chatting.

To copy the app to another PC, copy the whole build output folder (the exe plus `K-Link_Data`, `MonoBleedingEdge` and the DLLs next to it).

To build from the command line:

```
Unity.exe -batchmode -quit -projectPath <proj> -executeMethod AgentDesk.EditorTools.AgentDeskSetup.BuildFromCommandLine -agentdeskOut <folder>
```

## Ollama (free local models)

Ollama is a free app that downloads open models (Gemma, Llama, Qwen and others) and runs them on your own GPU. You don't need an API key, there's no per-message cost, and nothing leaves your PC. It runs a small local server at `http://localhost:11434`, and K-Link talks to that server.

**Setup:**

1. Install Ollama: either **Settings > Ollama > Install Ollama** in K-Link (Windows), double-click `ollama/install-ollama.cmd`, or download it from <https://ollama.com/download>.
2. In K-Link, open **Settings > Ollama**:
   * The status line shows whether Ollama is running. **Start Ollama** launches it if it's installed but stopped. **Get Ollama** opens the download page if it isn't installed.
   * **Download a model:** type a name (or click a suggestion such as `gemma4` or `gemma3:12b`) and press **Download**. A progress bar is shown; press the button again to cancel.
   * **Installed models** lists each model's size and what it can do (tools, thinking, vision, max context). **Use** makes it the active model; **Delete** asks for confirmation before it removes the model.
3. Press **Save & reconnect**.

**How K-Link handles Ollama:**

* **Auto-start:** "Start Ollama automatically when K-Link opens" is on by default. It only applies when at least one Ollama provider exists. If K-Link starts Ollama, Ollama keeps running after K-Link closes.
* **Native API with a large context:** K-Link uses Ollama's native `/api/chat` with **context length 32K** by default. The Unity tool list is large, and Ollama's small default context would cut it off without any warning. If a prompt still fills the window, K-Link adds a note telling you to raise it.
* **Models without tool support:** if a model doesn't support tool calling, K-Link switches to prompted tool calls automatically.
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
| ChatGPT (OpenAI API) | OpenAIResponses | `https://api.openai.com/v1` | `gpt-6.2-astra`, reasoning effort `medium` | Native |
| Codex (OpenAI API) | OpenAIResponses | `https://api.openai.com/v1` | `gpt-6.2-sol`, reasoning effort `high` | Native |

* **API keys:** write `env:POOLSIDE_API_KEY`, `env:GEMINI_API_KEY` or `env:OPENAI_API_KEY` to read the key from an environment variable. This is recommended, because a key typed directly is saved in plain text in the settings file.
* **ChatGPT and Codex:** these need an **OpenAI API key** from [platform.openai.com](https://platform.openai.com/api-keys), billed per token. A ChatGPT Plus/Pro subscription login can't be used by third-party apps. Both presets use OpenAI's **Responses API** (`/v1/responses`), because current OpenAI models only call tools through it.
  * **Reasoning effort:** set in Settings (off, none, minimal, low, medium, high, xhigh). **Show reasoning summaries** puts OpenAI's summary of the model's thinking in the **Thinking** section. If your OpenAI organization isn't verified for summaries, K-Link turns them off for that model and carries on.
  * **Reasoning between tool calls:** requests are sent with `store: false`. The model's encrypted reasoning is saved with the chat and sent back on the next request, so it keeps its train of thought across tool calls without OpenAI storing the conversation.
  * **Model names change:** the presets use OpenAI's current recommendations. Use **List models** to see what your key can use, and edit **Model** to switch. Existing settings files get the two new presets added once, automatically.
* **Tool calling modes:**
  * `Native` uses the API's own function calling.
  * `Prompted` lists the tools in the system prompt and reads `<tool_call>{...}</tool_call>` blocks from the model's reply. Use it for models without function calling, such as hosted Gemma 3. The blocks are hidden while the reply streams in.
  * `None` means chat only.
* **Thinking:** Poolside's `reasoning_content` and Gemini "thought" parts appear in a collapsible **Thinking** section above the reply.
* **Other servers:** Poolside through OpenRouter, NVIDIA NIM, Baseten, LM Studio or vLLM all work as an `OpenAICompatible` provider; change the base URL and model.
* **Check model IDs:** they change over time. Use **List models** to confirm the exact ID for your account.

## Images

* **Attaching:** press **Attach image** (PNG, JPG, GIF or WebP, several at once), or press **Ctrl+V** in the message box to paste a screenshot or picture from the clipboard. Files copied in Explorer paste as attachments too. Attachments show as thumbnails above the message box; **x** removes one. Pictures over 2048 px or 4 MB are scaled down before sending.
* **Which models can see them:** vision models such as Gemma 3/4 (Ollama or Google AI Studio), ChatGPT/Codex, and Gemini. Text-only models reject images, so turn off **Send images to this model** for those providers in Settings.
* **Images from tools:** when an MCP tool returns a picture (for example MCP for Unity's `manage_camera` with `action: screenshot, include_image: true`), it shows in the tool card and is also sent to the model so it can check its work.
* **Images saved in the project:** if a tool's result mentions a `.png`/`.jpg` path, such as `Assets/Screenshots/shot.png` or a generated texture, and the file exists, K-Link shows it in the tool card. It finds the project folder through MCP for Unity's `mcpforunity://project/info`. These pictures are only displayed, not sent to the model. Turn this off with **Show images that tools save into the Unity project**.
* **Viewing:** click any picture to open it full size, with **Open**, **Show in folder** and **Copy path**.
* **Limits:** only the newest **Max images sent per request** pictures (default 6) are sent with each request; older ones stay visible in the chat. Gemini models that generate images have their pictures shown in the reply.

## Code blocks

Fenced code in replies is coloured with Visual Studio's dark theme colours: keywords, types, methods, strings, numbers, comments, preprocessor lines and attributes. C#, C++, HLSL/ShaderLab, Java/JS/TS, Python, shell/PowerShell, JSON and XML/UXML are recognised from the fence's language tag (or guessed). Long lines scroll sideways instead of wrapping. **Copy code** puts the exact code on the clipboard. Tool arguments and JSON results in tool cards are coloured too and have their own **Copy** buttons.

## Blender and Visual Studio

Any provider can use Blender and Visual Studio once their MCP servers are added. **Settings > MCP servers** has a button for each. All of them can be connected at the same time as MCP for Unity, and the model can move work between them, for example model something in Blender and drop it into the Unity scene.

### Blender (MCP for Blender)

Uses [MCP for Blender](https://github.com/ahujasid/blender-mcp) (PyPI `mcp-for-blender`, formerly `blender-mcp`). Needs Blender 3.0 or newer and uv.

1. **Install the add-on:** click **Settings > Install Blender add-on**. A console window runs `uvx --system-certs mcp-for-blender install-addon` and asks which Blender to use if you have several. You can also download `addon.py` from the project and install it in Blender with *Edit > Preferences > Add-ons > Install…*.
2. **Start it in Blender:** enable **MCP for Blender** in *Preferences > Add-ons*. Then in the 3D viewport press **N**, open the **MCP for Blender** tab and click **Start MCP Server**. It listens on `localhost:9876`.
3. **Add it to K-Link:** click **Add Blender**, then **Save & reconnect**. This adds:

```json
"blender": { "command": "uvx", "args": ["--system-certs", "mcp-for-blender"] }
```

The model can read the scene (`get_scene_info`), run Blender Python (`execute_blender_code`), look at the viewport or camera (`look`, the picture shows in the chat), and search, import or generate assets. Notes:

* `execute_blender_code` runs any Python inside Blender, so keep tool approval on, or at least save your .blend first.
* Run only one copy of the Blender MCP server. If Claude Desktop or Cursor also uses Blender, close it, or give each Blender its own port (`"env": { "BLENDER_PORT": "9877" }` plus the same port in the add-on).
* The add-on's socket has no password; keep it on localhost.
* If Windows Smart App Control blocks `uvx` (error 4551), use `"command": "py", "args": ["-m", "blender_mcp"]` after `py -m pip install mcp-for-blender`.

### Visual Studio

Visual Studio itself is only an MCP *client*, so it needs an extension that shares the IDE over MCP. Two work with K-Link:

* **"MCP Server" extension** (free, Visual Studio 2022 and 2026). Install **MCP Server** by CodingWithCalvin from the Visual Studio Marketplace (*Extensions > Manage Extensions*). In Visual Studio choose *Tools > MCP Server > Start Server*, or turn on **Auto-start server** in *Tools > Options > MCP Server*. In K-Link click **Add Visual Studio**:

  ```json
  "visualstudio": { "url": "http://localhost:5050", "type": "http" }
  ```

  It offers about 80 tools: solution, documents, editor, build, error list, navigation, tests, debugger, terminal and windows. If K-Link can't connect, the extension may be an older version that only speaks the older SSE transport. Change the entry to `"url": "http://localhost:5050/sse", "type": "sse"`; K-Link supports both.
* **VS IDE Bridge** (free, [GitHub](https://github.com/RenegadeRiff86/Visual-Studio-MCP), Visual Studio 2022 17.14+ or 2026). Run its installer, start Visual Studio, then click **Add VS IDE Bridge**:

  ```json
  "vs-ide-bridge": { "command": "C:\\Program Files\\VsIdeBridge\\service\\VsIdeBridgeService.exe", "args": ["mcp-server"] }
  ```

  It can also serve Streamable HTTP on `http://localhost:43118/mcp` (*Tools > VS IDE Bridge > Toggle Streamable HTTP MCP Server*).

Both extensions include tools that run terminal commands. Keep tool approval on, or hide those tools in **Settings > Tools offered to models**.

For a Unity project, open its solution in Visual Studio with *Assets > Open C# Project* in Unity. Unity still compiles the game's scripts: after the model edits a Unity script through Visual Studio, it calls Unity's `refresh_unity` and K-Link's compile check reports any errors.

## Helping models use Unity, Blender and Visual Studio

Smaller models such as Poolside Laguna and Gemma get much better at this work with these helpers. K-Link recognises MCP for Unity, MCP for Blender and Visual Studio servers by their tools (or names such as `blender`, `visualstudio`, `vs-ide-bridge`), and the helpers apply to whichever are connected.

* **App guides:** each connected app gets a guide in the system prompt: the Unity playbook (below), a Blender guide (look at the scene first, small `bpy` scripts, materials and modifiers in Blender 4/5, FBX export settings for Unity) and a Visual Studio guide (open the solution, read before editing, build and fix the Error List, careful with the debugger and terminal). With two or more apps connected, notes on moving work between them are added too, such as exporting FBX from Blender straight into the Unity project's `Assets` folder. The guides are `unity_playbook.md`, `blender_guide.md` and `visualstudio_guide.md` in the data folder. Edit them from **Settings > App help for the model**. Delete a file to get the built-in version back.
* **Unity playbook:** a set of rules and a worked example added to the system prompt. It covers looking before changing anything, checking compiles, Unity 6 API names (`linearVelocity`, `FindFirstObjectByType`), the Input System, how to pass vectors and components, and what to do when a tool fails. It lives in `unity_playbook.md` in the data folder. Open it with **Settings > Unity help for the model > Edit playbook** and add your own project's conventions (folders, naming, render pipeline). Delete the file to get the built-in version back. Turn it off with **Add the Unity playbook to the system prompt**.
* **Resource reading:** models get two built-in tools, `klink__list_resources` and `klink__read_resource`. They can read MCP for Unity's live state, such as `mcpforunity://editor/state` (is Unity compiling or ready?), `mcpforunity://project/info` (render pipeline, Unity version, installed packages) and the menu items. MCP for Unity's own instructions tell models to read these. Reading a resource changes nothing, so it never asks for approval.
* **Essential tools:** MCP for Unity offers about 40 tools with large descriptions, and Visual Studio's MCP Server about 80. Smaller models choose the right one much more often from a short list. Each provider has **Unity tools offered**: *All tools*, or *Essentials only*, about 20 everyday tools for scenes, objects, components, scripts, assets, materials, prefabs, the console, the editor, the camera and `batch_execute`. Laguna, Gemma and new Ollama providers use Essentials by default (existing settings are switched once when upgrading to 1.3). Essentials also leave out Visual Studio's debugger, coverage, terminal, window and dialog tools, and Blender's video and world generation. Choose *All tools* when a model needs ProBuilder, animation, VFX, packages, tests or builds, or those Visual Studio and Blender extras. The header shows how many Unity tools the current model gets, for example "6 of 10 Unity tools". **Tools offered to models** in Settings hides individual tools from every model.
* **Automatic compile check:** after a tool creates, edits or deletes a C# script (including inside `batch_execute`), K-Link waits for Unity to finish compiling by polling `mcpforunity://editor/state`. It then reads the console and adds the result to that tool's output, for example `[K-Link compile check] Unity finished compiling with 1 compiler error(s) ... Assets/Scripts/Rotator.cs(7,10): error CS1002: ; expected`. The model sees errors right away instead of having to remember to check. The status bar shows the wait. Turn it off, or change **Longest wait for a compile** (default 90 s), in Settings.
* **Notes for one model:** each provider has **Extra instructions for this model**, added to the system prompt for that provider only. Use it for a mistake a particular model keeps making.

## MCP servers

The format is the same as Claude Desktop's `claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "unityMCP": {
      "command": "uvx",
      "args": ["--system-certs", "--from", "mcpforunityserver==10.3.0", "mcp-for-unity", "--transport", "stdio"]
    },
    "unityHttp": { "url": "http://localhost:8080/mcp", "disabled": true }
  }
}
```

* **stdio:** `command`, `args`, `env`, `cwd`. The app finds `uvx` and `npx` on PATH, and also in `%USERPROFILE%\.local\bin` and `%APPDATA%\npm`. `.cmd`/`.bat` launchers are run through `cmd.exe`. On exit, the app closes the whole server process tree, so no orphaned Python process keeps the Unity port busy.
* **`--system-certs`:** makes uv trust the Windows certificate store when it downloads the server. This fixes connection and TLS/certificate errors behind company proxies, VPNs or antivirus HTTPS scanning. It must come **before** `--from`, otherwise uvx passes it to the server. K-Link adds it to every `uvx` server automatically (presets, imported Claude Desktop entries and entries written by the K-Link Connector). Turn this off in Settings with **uvx servers use the Windows certificate store**; after that, delete the flag from the JSON yourself if you don't want it. It needs a recent uv; if uvx says the argument is unknown, run `uv self update`.
* **HTTP:** `url`, plus optional `headers` (for example `"Authorization": "env:MY_TOKEN"`). This uses MCP Streamable HTTP with session IDs.
* **Optional fields:** `"disabled": true` and `"timeoutSeconds": 180`.
* **Tool names:** tools are shown to the model as `server__tool`, for example `unityMCP__manage_scene`. If a server sends `instructions`, they are added to the system prompt.
* **Status and logs:** click a server in the sidebar to see its log (including stderr) and to reconnect it.

### One-click setup from Unity: the K-Link Connector

This optional add-on lets MCP for Unity configure K-Link the same way it configures Claude Desktop. MCP for Unity itself is **not** modified: the add-on uses MCP for Unity's built-in client plug-in point. That means MCP for Unity keeps updating normally, and the add-on keeps K-Link's server version matched to the plugin.

**Install** (in the Unity project you want K-Link to control, which already has MCP for Unity 10.x):

1. Add it from GitHub: *Package Manager > + > Add package from git URL…* with `https://github.com/beastlytots/AgentDesktop.git?path=/com.agentdesk.mcpforunity-connector`. You can also copy the folder into the project's `Packages/` folder.
   The add-on only compiles when MCP for Unity is present; without it, it does nothing.
2. Run K-Link.exe once. On startup it writes `%USERPROFILE%\.agentdesk\location.json`, which tells the connector where its settings file and exe are. A portable install works too.

**Connect** (either way works):

* **From MCP for Unity:** open **Window > MCP for Unity > Clients**, choose **K-Link**, and click **Configure**.
* **From the connector window:** open **Tools > K-Link Connector** and click **Connect this project to K-Link**.

Either way, the `unityMCP` entry is written into K-Link's `agentdesk_settings.json`. K-Link's other settings are kept, and it uses the transport (stdio or HTTP) you picked in MCP for Unity. **K-Link notices the change and reconnects by itself**, so you don't need to restart it.

**Extras in the connector window:**

* **Pin K-Link to this project:** adds `UNITY_MCP_DEFAULT_INSTANCE=<project folder name>` so K-Link controls this project even when several Unity Editors are open. This applies to stdio only.
* **Launch K-Link** starts the app.
* **Choose K-Link folder…** is for a copy that has never run on this PC, or a portable copy. If you pick the exe's folder, K-Link switches to portable mode.
* **Disconnect** removes the `unityMCP` entry; nothing else in K-Link's settings changes.

### Approvals

Each tool call shows a card with **Allow once / Always allow / Deny**. "Always allow" is remembered per tool. Settings has an **Auto-approve all tool calls** option; leave it off for projects you care about. **Stop** cancels the running request and any approvals that are waiting.

## Where data is stored

* **Default:** `%USERPROFILE%\AppData\LocalLow\K-Link\K-Link\`, which holds `agentdesk_settings.json`, `conversations/*.json` and `images/` (attached, pasted and tool pictures). Images no chat uses any more are removed when you delete a chat.
* **Upgrading from AgentDesk:** the app was renamed in 1.3, and the data folder moved from `LocalLow\AgentDesk\AgentDesk` to `LocalLow\K-Link\K-Link`. On its first start K-Link copies the settings, backups, chats and images from the old folder (the old folder is left alone) and says so in the status bar. Portable installs keep using the folder next to the exe. The package names, `agentdesk_settings.json` and the Git URLs did not change.
* **Location file:** on every start, K-Link writes the real path to `%USERPROFILE%\.agentdesk\location.json` (used by the connector).
* **Changes made by other tools:** if another tool edits `mcpServers` in the settings file while K-Link is running, K-Link reloads those servers and reconnects automatically. It waits until the current reply has finished.
* **Saving is safe:** settings are written to a temporary file and then swapped in, so MCP for Unity never reads a half-written file. A copy of the last good settings is kept in `agentdesk_settings.backup.json`. If the providers ever go missing (for example MCP for Unity rewrote the file with only its server entry) or the file can't be read, K-Link restores them from the backup on the next start, keeps the newer MCP servers, and says so in the status bar. An unreadable file is kept as `agentdesk_settings.unreadable-<date>.json` instead of being overwritten.
* **Unsaved changes:** edits in Settings are kept only when you press **Save & reconnect**. **Cancel** warns first if anything changed. If you quit the app with Settings still open, valid edits are saved.
* **Portable mode:** put an `agentdesk_settings.json` file next to `K-Link.exe` (copy it from the default location). The app then keeps all its data beside the exe, so the whole folder can be moved to another PC.

## Editing the packages

If you add or rename files, open the package in a Unity project where it's **embedded** (copied into `Packages/`). Unity creates the matching `.meta` files there; commit those along with your changes. Packages installed from git are read-only, so Unity ignores any file without a committed `.meta`.

## Code map (`com.agentdesk.unitylink/Runtime`)

| File | Role |
|---|---|
| `Core/AppInfo.cs` | The app's display name (K-Link) and exe name |
| `Core/ChatModels.cs` | Messages, tool calls, requests and results |
| `Core/AppSettings.cs` | Settings, presets, `env:` secrets, portable/persistent storage |
| `Core/ConversationStore.cs` | Saves chats as JSON |
| `Core/ImageStore.cs` | Saves chat images, reads them as base64 for the APIs, scales down large attachments |
| `Providers/OpenAICompatibleProvider.cs` | `/chat/completions` with SSE streaming, tool-call delta assembly and reasoning (Poolside, Ollama, ...) |
| `Providers/GeminiProvider.cs` | Google AI Studio `streamGenerateContent` (Gemma/Gemini) and schema cleaning |
| `Providers/OllamaProvider.cs` | Ollama native `/api/chat` (NDJSON streaming, `num_ctx`, thinking, automatic tool fallback) |
| `Providers/OllamaService.cs` | Ollama status/version, list/show/pull/delete models, find and start `ollama serve` |
| `Providers/OpenAIResponsesProvider.cs` | OpenAI `/v1/responses` (ChatGPT, Codex): streaming, reasoning summaries, encrypted reasoning replay, images |
| `Providers/PromptedToolsProvider.cs` | Tool calling for models without function calling |
| `Mcp/McpTransports.cs` | stdio (child process), Streamable HTTP and the older HTTP+SSE transports |
| `Mcp/McpClient.cs` | JSON-RPC: `initialize`, `tools/list` (paged), `tools/call`, ping, cancellation |
| `Mcp/McpHub.cs` | Several servers at once, tool name mapping, the built-in resource tools, status and logs |
| `Agent/AgentSession.cs` | The agent loop: model → tools → results → model, with approvals, the tool filter and history repair |
| `Agent/AppSupport.cs` | Recognises Unity, Blender and Visual Studio servers; their guides, essential tools and cross-app notes |
| `Agent/UnityAssist.cs` | Unity help: essential tool set, the Unity playbook, the automatic compile check |
| `UI/*.cs`, `Resources/AgentDesk/*.uss` | UI Toolkit interface, built in code: sidebar, chat, markdown, tool cards, settings |
| `UI/CodeHighlighter.cs` | Syntax colouring for code blocks |
| `UI/NativeWindows.cs` | Windows Open File dialog and clipboard images/files |

To add a new provider kind, implement `IChatProvider` and add it in `ProviderFactory.Create`.

## Running the offline tests

```
cd com.agentdesk.unitylink/Tests~/Harness
python mock.py 8765 requests.log        # terminal 1: fake Poolside/Gemini/Ollama/OpenAI streaming server
dotnet run -- 8765                      # terminal 2: needs the .NET 8 SDK
```

The tests check:

* Poolside-style streaming with reasoning and tool-call deltas split across chunks.
* Ollama native streaming with thinking and tool calls, plus the automatic fallback for a model without tool support.
* Hosted-Gemma prompted tools with a folded system prompt, and that tool blocks stay hidden while streaming.
* Gemini schema cleaning.
* Images sent as `image_url` parts, and the OpenAI Responses provider: request shape, streamed text and reasoning summaries, tool calls, and encrypted reasoning replayed on the next turn.
* `--system-certs` placement for uvx servers.
* Settings persistence: every provider field survives a save and reload, providers are recovered after MCP for Unity rewrites the file or after it gets corrupted, and the 1.1 → 1.2 upgrade runs once.
* Unity help, against a fake MCP for Unity server (`fake_unity_mcp.py`): the essential tool set and hidden tools, listing and reading resources, spotting script changes, and the compile check for a clean compile and for a compiler error.
* Blender and Visual Studio: recognising the servers, their essential tools, cross-app notes, the Blender preset, and a full connection and tool call over the older SSE transport (`fake_sse_mcp.py`).
* A real `initialize` and `tools/list` handshake with `mcp-for-unity` through `uvx`.

## Troubleshooting

* **Blender tools fail with "Could not connect to Blender":** in Blender, press N in the 3D viewport, open **MCP for Blender** and click **Start MCP Server**. Check that nothing else (Claude Desktop, Cursor) runs its own Blender MCP server on the same port.
* **Visual Studio shows red in the sidebar:** start the server in Visual Studio (*Tools > MCP Server > Start Server*) and press **Reconnect all**. If it still fails, switch the entry to `"url": "http://localhost:5050/sse", "type": "sse"`. For VS IDE Bridge, Visual Studio must be running and the service installed.

* **The model picks the wrong Unity tool or gets arguments wrong:** set its provider to **Unity tools offered: Essentials only**, keep the playbook on, and add a line about the mistake to **Extra instructions for this model**.
* **"Unity did not start compiling":** the Unity Editor may be in the background with Auto Refresh off. Bring it to the front, or let the model call `refresh_unity`.
* **The compile check waits a long time:** Unity is compiling a big project or reloading. Lower **Longest wait for a compile**, or turn the check off.
* **Settings for a screenshot or support:** start the app with `K-Link.exe -open-settings` (add `unity` to jump to the Unity section).

* **"Can't reach Ollama":** start it from Settings > Ollama, or run `ollama serve`.
* **"model not found" with Ollama:** download the model first (Settings > Ollama > Download a model).
* **Ollama is slow or runs out of memory:** pick a smaller model, or lower the context length.
* **`unityMCP failed`:** click the server to read its log.
  * `Could not start 'uvx'` means uv is not installed.
  * If it connects but tool calls fail, the Unity Editor isn't open or the MCP for Unity bridge isn't running in it.
* **MCP server fails to start with certificate, TLS or download errors** (`invalid peer certificate`, `UnknownIssuer`, timeouts while fetching `mcpforunityserver`): make sure `--system-certs` is in the server's `args`, before `--from`. K-Link adds it automatically unless you turned that off in Settings.
* **Provider settings came back as defaults:** look for `agentdesk_settings.backup.json` and `agentdesk_settings.unreadable-*.json` in the data folder. K-Link restores from the backup automatically when the providers are missing.
* **HTTP 401/403 from a provider:** the key is wrong, or the `env:` variable isn't set. Restart the app after you set an environment variable.
* **The model ignores tools:** switch that provider to `Prompted`, or use a model that supports function calling (Gemma 4 on Ollama, Laguna).
* **Gemma on AI Studio says "Developer instruction is not enabled":** turn on "Put system prompt in first user message".
* **A model rejects images** ("image input is not supported" or similar): turn off **Send images to this model** for that provider, or switch to a vision model.
* **OpenAI "model not found":** the model name changed or your key can't use it. Press **List models** and copy an ID from the list.
* **Player log:** `%USERPROFILE%\AppData\LocalLow\K-Link\K-Link\Player.log`
* **K-Link is missing from MCP for Unity's client list:** check that MCP for Unity is version 10.x and the connector is in `Packages/`, then let Unity recompile.
