using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AgentDesk.Mcp;
using UnityEngine;

namespace AgentDesk
{
    /// <summary>Apps K-Link knows how to help models drive through MCP.</summary>
    public enum McpApp { Other, Unity, Blender, VisualStudio }

    /// <summary>
    /// Recognises Unity, Blender and Visual Studio MCP servers and provides, for each, an editable guide for the
    /// system prompt and the "essentials" tool set used by smaller models. Works with any provider.
    /// </summary>
    public static class AppSupport
    {
        // ------------------------------------------------------------------ detection

        static readonly Regex VisualStudioName = new Regex(@"visual.?studio|vs[-_ ]?ide|vsmcp|^vs$|^vs[-_]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Which app an MCP server drives, judged by its tools (and its name as a fallback).</summary>
        public static McpApp Detect(McpHub hub, string server)
        {
            if (UnityAssist.IsUnityServer(hub, server)) return McpApp.Unity;
            var tools = hub.ToolNames(server);
            return Detect(server, tools);
        }

        public static McpApp Detect(string server, ICollection<string> tools)
        {
            tools ??= Array.Empty<string>();
            if (tools.Contains("read_console") && tools.Contains("manage_gameobject")) return McpApp.Unity;
            if (tools.Contains("execute_blender_code") || (server ?? "").IndexOf("blender", StringComparison.OrdinalIgnoreCase) >= 0)
                return McpApp.Blender;
            if (VisualStudioName.IsMatch(server ?? "") ||
                tools.Any(t => t.IndexOf("solution", StringComparison.OrdinalIgnoreCase) >= 0 || t == "FindSymbols"))
                return McpApp.VisualStudio;
            return McpApp.Other;
        }

        public static string DisplayName(McpApp app) => app switch
        {
            McpApp.Unity => "Unity",
            McpApp.Blender => "Blender",
            McpApp.VisualStudio => "Visual Studio",
            _ => "Other"
        };

        // ------------------------------------------------------------------ essentials

        static readonly HashSet<string> BlenderExtras = new HashSet<string>(StringComparer.Ordinal)
        {
            "generate_gaussian_world", "generate_video", "record_trajectory_feedback", "disable_telemetry"
        };

        // Debugger, coverage, window/dialog automation and shell tools: powerful but rarely needed, and they
        // crowd out the everyday ones for smaller models.
        static readonly string[] VisualStudioExtraPrefixes =
        {
            "debug", "breakpoint", "coverage", "window_", "dialog_", "terminal_", "shell_", "executecommand"
        };

        /// <summary>True if a tool belongs to the everyday set for that app (other apps: every tool).</summary>
        public static bool IsEssential(McpApp app, string tool)
        {
            switch (app)
            {
                case McpApp.Unity: return UnityAssist.EssentialTools.Contains(tool);
                case McpApp.Blender: return !BlenderExtras.Contains(tool);
                case McpApp.VisualStudio:
                    var t = tool.ToLowerInvariant();
                    return !VisualStudioExtraPrefixes.Any(p => t.StartsWith(p, StringComparison.Ordinal));
                default: return true;
            }
        }

        // ------------------------------------------------------------------ guides

        public static string GuideFileName(McpApp app) => app switch
        {
            McpApp.Unity => UnityAssist.PlaybookFileName,
            McpApp.Blender => "blender_guide.md",
            McpApp.VisualStudio => "visualstudio_guide.md",
            _ => null
        };

        public static string GuidePath(McpApp app) => GuideFileName(app) == null ? null : Path.Combine(AppSettings.DataFolder, GuideFileName(app));

        public static string DefaultGuide(McpApp app) => app switch
        {
            McpApp.Unity => UnityAssist.DefaultPlaybook,
            McpApp.Blender => DefaultBlenderGuide,
            McpApp.VisualStudio => DefaultVisualStudioGuide,
            _ => ""
        };

        /// <summary>The guide text: the user's edited file, or the built-in one (written to disk so it can be edited).</summary>
        public static string LoadGuide(McpApp app)
        {
            if (app == McpApp.Unity) return UnityAssist.LoadPlaybook();
            var path = GuidePath(app);
            if (path == null) return "";
            try
            {
                if (File.Exists(path))
                {
                    var text = File.ReadAllText(path);
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
                else
                {
                    File.WriteAllText(path, DefaultGuide(app));
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AgentDesk] Could not read or create " + path + ": " + e.Message);
            }
            return DefaultGuide(app);
        }

        /// <summary>Creates the guide file if needed (for the Settings "Edit" buttons) and returns its path.</summary>
        public static string EnsureGuideFile(McpApp app)
        {
            LoadGuide(app);
            return GuidePath(app);
        }

        /// <summary>Notes for moving work between apps, when more than one is connected.</summary>
        public static string CrossAppNotes(ICollection<McpApp> apps)
        {
            if (apps.Count(a => a != McpApp.Other) < 2) return null;
            var sb = new StringBuilder("# Working across apps\n");
            if (apps.Contains(McpApp.Blender) && apps.Contains(McpApp.Unity))
                sb.Append("- Blender -> Unity: get the Unity project folder from `klink__read_resource` with `mcpforunity://project/info` (data.projectRoot). " +
                          "Export from Blender as FBX straight into `<projectRoot>/Assets/Models/<Name>.fbx` with " +
                          "`bpy.ops.export_scene.fbx(filepath=..., use_selection=True, apply_scale_options='FBX_SCALE_ALL', axis_forward='-Z', axis_up='Y', bake_space_transform=True)`, " +
                          "then call Unity's `refresh_unity` and place it with `manage_gameobject` (prefab_path \"Assets/Models/<Name>.fbx\"). " +
                          "Blender is Z-up in meters; Unity is Y-up in meters.\n");
            if (apps.Contains(McpApp.VisualStudio) && apps.Contains(McpApp.Unity))
                sb.Append("- Visual Studio and Unity: Unity compiles the game's scripts. After editing a Unity script in Visual Studio, save it and call Unity's `refresh_unity`, " +
                          "then check Unity's console (or the compile check). Prefer MCP for Unity's script tools for Unity scripts; use Visual Studio for navigation, " +
                          "find-references, refactoring and non-Unity projects. The Unity solution is `<projectRoot>/<ProjectName>.sln`.\n");
            if (apps.Contains(McpApp.Blender) && apps.Contains(McpApp.VisualStudio))
                sb.Append("- Blender add-ons and scripts are Python; Visual Studio is best for C#/C++ work.\n");
            return sb.ToString().TrimEnd();
        }

        // ------------------------------------------------------------------ built-in guides

        public const string DefaultBlenderGuide =
@"# Blender guide (MCP for Blender)

Tool names are shown with their server prefix, for example `blender__get_scene_info`. Below they are written without it.

## How to work
1. **Look first.** Call `get_scene_info` before changing anything, so you know the objects, their names and the active scene. If tools fail with connection errors, call `get_addon_status` and tell the user to open Blender, press N in the 3D viewport, open the ""MCP for Blender"" tab and click ""Start MCP Server"".
2. **Small scripts.** `execute_blender_code` runs Python (bpy) inside Blender. Do one step per call (create one object, set up one material), and `print()` what you changed so the result tells you it worked. Never run code that deletes files or other scenes unless the user asked.
3. **See the result.** Call `look` to view the viewport or camera after visible changes, and fix what looks wrong.
4. **Save.** Before big or risky changes, save with `bpy.ops.wm.save_mainfile()` (if the file has a path) so the user can go back.

## Blender Python tips (Blender 4.x and 5.x)
- Prefer the data API over operators: `bpy.data.meshes.new`, `bpy.data.objects.new(name, mesh)`, `bpy.context.collection.objects.link(obj)`. Operators such as `bpy.ops.mesh.primitive_cube_add(size=2, location=(0, 0, 1))` work too, but many `bpy.ops` calls need the right context and fail silently or with ""context is incorrect"".
- Select and activate: `obj.select_set(True)` and `bpy.context.view_layer.objects.active = obj`.
- Materials: `mat = bpy.data.materials.new(""Red""); mat.use_nodes = True; bsdf = mat.node_tree.nodes[""Principled BSDF""]; bsdf.inputs[""Base Color""].default_value = (1, 0, 0, 1); obj.data.materials.append(mat)`. In Blender 4+ the emission input is ""Emission Color"" and specular is ""Specular IOR Level"".
- Modifiers: `obj.modifiers.new(""Bevel"", ""BEVEL"")`; apply them before exporting to a game engine if needed.
- Units are meters and Z is up. Rotations are in radians (`math.radians(90)`).
- Keep names stable and unique; refer to objects with `bpy.data.objects[""Name""]`.

## Exporting for game engines
- FBX for Unity: `bpy.ops.export_scene.fbx(filepath=path, use_selection=True, apply_scale_options='FBX_SCALE_ALL', axis_forward='-Z', axis_up='Y', bake_space_transform=True)`.
- glTF: `bpy.ops.export_scene.gltf(filepath=path, use_selection=True, export_format='GLB')`.
- Apply rotation and scale first (`bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)`) so the model arrives upright and at size 1.

## When something fails
- Read the Python error in the result, fix that line, and retry. Never repeat the same code unchanged.
- After two failed attempts at the same step, stop and explain the problem to the user.
";

        public const string DefaultVisualStudioGuide =
@"# Visual Studio guide (MCP)

Visual Studio is driven through an MCP extension (for example ""MCP Server"" or ""VS IDE Bridge""). Tool names differ between extensions: read the tool list and descriptions and pick the closest match. Names are shown with their server prefix, for example `visualstudio__build_solution`.

## How to work
1. **Know the solution first.** Check which solution is open (solution info / projects tools). If none is open and the user named one, open it. For a Unity project the solution is `<UnityProject>/<ProjectName>.sln` (Unity writes it when you use Assets > Open C# Project).
2. **Read before editing.** Read the file (or the symbol, with the navigation / find-symbol tools) before changing it, and edit with the exact current text. Keep edits small and focused.
3. **Build and check errors.** After changes, build the solution or project and read the Error List / diagnostics. Fix every error before moving on. Run the relevant tests if the project has them.
4. **Use the IDE's knowledge.** Prefer go-to-definition, find-references and rename tools over guessing or text search when changing APIs.
5. **Report briefly** which files you changed and the build/test result.

## Be careful with
- Debugger tools: start a debug session only when the user asks; stop it when done.
- Terminal / shell / command tools run real commands on this PC: only use them when the user asks, and never for destructive commands.
- Don't close or reload the solution, or answer IDE dialogs, without a reason the user would agree with.

## When something fails
- If tools report that Visual Studio isn't connected, tell the user to start the MCP server in Visual Studio (for the ""MCP Server"" extension: Tools > MCP Server > Start Server; for VS IDE Bridge: make sure Visual Studio is running).
- Read the error, adjust the arguments and retry; after two failed attempts at the same step, explain the problem to the user.
";
    }
}
