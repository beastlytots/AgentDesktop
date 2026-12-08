# Ollama for AgentDesk

[Ollama](https://ollama.com) is a free app that downloads open AI models (Gemma, Llama, Qwen...) and runs them on your own PC and GPU. AgentDesk uses it for local models: you don't need an API key, there's no per-message cost, and nothing leaves your machine.

Ollama itself isn't stored in this repo. The Windows installer is about 1 GB, too big for GitHub, and it updates often. Use one of these to install it.

## Option 1: from inside AgentDesk (Windows)

Go to **Settings > Ollama** and press **Install Ollama**. AgentDesk downloads the official installer from ollama.com and opens it for you. Once setup finishes, download a model in the same panel.

## Option 2: this script

Double-click **`install-ollama.cmd`**. It:

1. Installs Ollama, using `winget` if available, otherwise the official installer from ollama.com.
2. Starts Ollama.
3. Downloads `gemma4`.

To pick other models, run it from a terminal:

```powershell
.\install-ollama.ps1 -Models gemma3:12b,qwen3:8b
.\install-ollama.ps1 -SkipModels
```

## Option 3: by hand

Install from <https://ollama.com/download>, then run:

```powershell
ollama pull gemma4
```

## Which model?

| Model | Download | Needs (GPU memory, roughly) | Notes |
|---|---|---|---|
| `gemma4` | a few GB | depends on the variant | Google's Gemma 4, supports tool calling |
| `gemma3:4b` | ~3 GB | ~4 GB | small and fast |
| `gemma3:12b` | ~8 GB | ~9 GB | good balance |
| `gemma3:27b` | ~17 GB | ~18 GB | strongest Gemma 3 |
| `qwen3:8b` | ~5 GB | ~6 GB | strong at tool calling |

Gemma 3 has no native tool calling in Ollama, so AgentDesk automatically switches to describing the tools in the prompt for it. Browse all models at <https://ollama.com/library>.
