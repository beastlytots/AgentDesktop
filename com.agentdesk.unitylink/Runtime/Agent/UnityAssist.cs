using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AgentDesk.Mcp;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AgentDesk
{
    /// <summary>
    /// Helps models drive MCP for Unity well: the essential tool set, the Unity playbook added to the
    /// system prompt, and the automatic compile check after a tool changes a script.
    /// </summary>
    public static class UnityAssist
    {
        // ------------------------------------------------------------------ recognising MCP for Unity

        /// <summary>A server is treated as MCP for Unity if it has these tools.</summary>
        public static bool IsUnityServer(McpHub hub, string server) =>
            hub.ServerHasTool(server, "read_console") && hub.ServerHasTool(server, "manage_gameobject");

        // ------------------------------------------------------------------ essential tools

        /// <summary>
        /// Everyday tools for scene, object, script, asset, console and camera work. Smaller models pick the
        /// right tool far more often from ~20 tools than from ~40 with large schemas.
        /// </summary>
        public static readonly HashSet<string> EssentialTools = new HashSet<string>(StringComparer.Ordinal)
        {
            "manage_scene", "find_gameobjects", "manage_gameobject", "manage_components",
            "manage_asset", "manage_prefabs", "manage_material",
            "create_script", "script_apply_edits", "manage_script", "validate_script", "delete_script",
            "read_console", "refresh_unity", "manage_editor", "manage_camera",
            "batch_execute", "execute_menu_item", "unity_reflect", "set_active_instance"
        };

        // ------------------------------------------------------------------ playbook

        public const string PlaybookFileName = "unity_playbook.md";
        public static string PlaybookPath => Path.Combine(AppSettings.DataFolder, PlaybookFileName);

        /// <summary>The playbook text: the user's edited file, or the built-in one (written to disk so it can be edited).</summary>
        public static string LoadPlaybook()
        {
            var path = PlaybookPath;
            try
            {
                if (File.Exists(path))
                {
                    var text = File.ReadAllText(path);
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
                else
                {
                    File.WriteAllText(path, DefaultPlaybook);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AgentDesk] Could not read or create " + path + ": " + e.Message);
            }
            return DefaultPlaybook;
        }

        /// <summary>Creates the playbook file if needed (so the Settings button can open it) and returns its path.</summary>
        public static string EnsurePlaybookFile()
        {
            LoadPlaybook();
            return PlaybookPath;
        }

        public const string DefaultPlaybook =
@"# Unity playbook (MCP for Unity)

Tool names are shown with their server prefix, for example `unityMCP__manage_gameobject`. Below they are written without it.

## How to work
1. **Look first.** Never guess names, paths or what is in the scene. Use `find_gameobjects` or `manage_scene` (action `get_hierarchy`) before changing objects, and `manage_script` (action `read`) before editing a script. Read `mcpforunity://project/info` (with `klink__read_resource`) to learn the render pipeline, Unity version and whether the Input System or TextMeshPro is installed.
2. **Change in small steps.** One object or one script at a time. Use `batch_execute` for many similar simple operations (max 25 commands).
3. **Check every step.**
   - After creating or editing a script, K-Link waits for Unity to compile and adds the result to the tool result. If it lists compiler errors, fix them before doing anything else.
   - To see the scene, call `manage_camera` with action `screenshot`, `include_image` true and `max_resolution` 512.
   - Use `read_console` (types [""error"",""warning""]) after play mode or when something behaves oddly.
4. **Save.** When the scene changes are done, call `manage_scene` with action `save`.
5. **Report briefly** what you changed and what the user should check.

## Scripts
- One public class per file, and the file name must equal the class name: `Assets/Scripts/PlayerMover.cs` contains `public class PlayerMover : MonoBehaviour`.
- A new component type exists only after Unity has compiled it. Add it to a GameObject after the compile result says there are no errors.
- Unity 6 API names: `Rigidbody.linearVelocity` / `linearDamping` / `angularDamping` (not `velocity` / `drag` / `angularDrag`), `Object.FindFirstObjectByType<T>()` / `FindObjectsByType<T>(FindObjectsSortMode.None)` (not `FindObjectOfType`).
- Input: if the project uses the Input System package only, `Input.GetKey` throws at runtime. Use `UnityEngine.InputSystem.Keyboard.current.spaceKey.isPressed` / `Mouse.current` instead (add `using UnityEngine.InputSystem;`).
- When you are not sure an API exists, check with `unity_reflect` (action `search`, then `get_type`) instead of guessing.
- For small fixes use `script_apply_edits`; to rewrite a whole file use `create_script` with the same path and the complete new contents.

## GameObjects and components
- Vectors are arrays: position [0, 1, 0], rotation in degrees [0, 45, 0], scale [1, 1, 1]. Colors are [r, g, b, a] from 0 to 1.
- Create primitives with `manage_gameobject` action `create`, `name`, `primitive_type` (Cube, Sphere, Capsule, Cylinder, Plane, Quad).
- Add components with `manage_components` action `add`, `target` (the object's name) and `component_type` (""Rigidbody"", ""BoxCollider"", or your script's class name). Set values with action `set_property`, `property` and `value`.
- If several objects share a name, use the instance ID from `find_gameobjects` with search_method `by_id`.
- Every new scene needs a Camera and a Directional Light.
- Materials: URP projects use the shader ""Universal Render Pipeline/Lit"", HDRP ""HDRP/Lit"", the built-in pipeline ""Standard"". Check the render pipeline in project info.
- Use prefabs (`manage_prefabs`) for anything that appears more than once.

## When something fails
- Read the error and change the argument it complains about. Never repeat the same call unchanged.
- If Unity is busy (compiling, reloading, ""not ready""), read `mcpforunity://editor/state` and try again when `ready_for_tools` is true.
- After two failed attempts at the same step, stop and explain the problem to the user.

## Example: a rotating cube
1. `find_gameobjects` search_term ""RotatingCube"" -> nothing found.
2. `manage_gameobject` action ""create"", name ""RotatingCube"", primitive_type ""Cube"", position [0, 1, 0].
3. `create_script` path ""Assets/Scripts/Rotator.cs"", contents:
   ```csharp
   using UnityEngine;

   public class Rotator : MonoBehaviour
   {
       public float degreesPerSecond = 90f;

       void Update()
       {
           transform.Rotate(0f, degreesPerSecond * Time.deltaTime, 0f);
       }
   }
   ```
4. The result ends with the compile check: no errors.
5. `manage_components` action ""add"", target ""RotatingCube"", component_type ""Rotator"".
6. `manage_camera` action ""screenshot"", include_image true, max_resolution 512 -> the cube is visible.
7. `manage_scene` action ""save"".
";

        // ------------------------------------------------------------------ compile check

        static readonly HashSet<string> ScriptWritingTools = new HashSet<string>(StringComparer.Ordinal)
        {
            "create_script", "script_apply_edits", "apply_text_edits", "delete_script"
        };

        /// <summary>True if this call creates, edits or deletes a C# script (including inside batch_execute).</summary>
        public static bool ChangesScripts(string tool, JObject args)
        {
            if (ScriptWritingTools.Contains(tool)) return true;
            if (tool == "manage_script")
            {
                var action = ((string)args?["action"] ?? "").ToLowerInvariant();
                return action == "create" || action == "delete" || action == "update" || action == "edit";
            }
            if (tool == "manage_asset")
            {
                var action = ((string)args?["action"] ?? "").ToLowerInvariant();
                var path = ((string)args?["path"] ?? "") + " " + ((string)args?["destination"] ?? "");
                return action != "search" && action != "get_info" && path.IndexOf(".cs", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            if (tool == "batch_execute" && args?["commands"] is JArray cmds)
                return cmds.OfType<JObject>().Any(c => ChangesScripts((string)c["tool"] ?? "", c["params"] as JObject));
            return false;
        }

        public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        static readonly Regex CompilerError = new Regex(@"[^""\r\n\[\]]*\berror CS\d{4}\b[^""\r\n]*", RegexOptions.Compiled);

        /// <summary>
        /// Waits for Unity to finish compiling (polling mcpforunity://editor/state) and returns a short report
        /// with any compiler errors from the console. Never throws except on cancellation.
        /// </summary>
        public static async Task<string> CompileCheckAsync(McpHub hub, string server, long changedAtMs, int timeoutSeconds,
            Action<string> status, CancellationToken ct)
        {
            var started = DateTime.UtcNow;
            var deadline = started.AddSeconds(Math.Max(10, timeoutSeconds));
            bool sawBusy = false, finished = false, timedOut = false;
            string lastProblem = null;

            await Task.Delay(400, ct);
            while (!finished)
            {
                ct.ThrowIfCancellationRequested();
                if (DateTime.UtcNow > deadline) { timedOut = true; break; }

                JToken state = null;
                try
                {
                    var r = await hub.ReadResourceOnServerAsync(server, "mcpforunity://editor/state", ct);
                    if (!r.IsError) state = TryParse(r.Text);
                    else lastProblem = r.Text;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { lastProblem = e.Message; }

                if (state == null)
                {
                    // Unity drops the connection while it reloads scripts: that counts as busy.
                    sawBusy = true;
                }
                else
                {
                    bool compiling = Bool(state, "is_compiling") || Bool(state, "is_domain_reload_pending");
                    long compileStart = Long(state, "last_compile_started_unix_ms");
                    long compileEnd = Long(state, "last_compile_finished_unix_ms");
                    bool compiledSinceChange = compileStart >= changedAtMs - 2000 && compileEnd >= compileStart;

                    if (compiling) sawBusy = true;
                    else if (compiledSinceChange || sawBusy) finished = true;
                    else if ((DateTime.UtcNow - started).TotalSeconds > 12) break; // Unity never started compiling
                }

                if (!finished)
                {
                    status?.Invoke($"Waiting for Unity to compile... {(int)(DateTime.UtcNow - started).TotalSeconds}s");
                    await Task.Delay(750, ct);
                }
            }

            var sb = new StringBuilder("\n\n[" + AppInfo.Name + " compile check] ");
            if (timedOut)
                sb.Append($"Unity was still compiling or reloading after {timeoutSeconds}s{(lastProblem != null ? " (" + Trim(lastProblem, 200) + ")" : "")}. Read mcpforunity://editor/state and check the console again before using new types.");
            else if (!finished)
                sb.Append("Unity did not start compiling. If the Unity Editor is in the background with Auto Refresh off, the change may not be imported yet; call refresh_unity if needed.");

            // Compiler errors from the console (Unity removes them after a successful compile).
            List<string> errors;
            try
            {
                var console = await hub.CallOnServerAsync(server, "read_console", new JObject
                {
                    ["action"] = "get",
                    ["types"] = new JArray("error"),
                    ["count"] = 30,
                    ["format"] = "plain",
                    ["include_stacktrace"] = false
                }, ct);
                errors = CompilerErrors(console.Text);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                sb.Append(" Could not read the console: " + e.Message);
                return sb.ToString();
            }

            if (errors.Count == 0)
            {
                if (finished) sb.Append("Unity finished compiling with no compiler errors. New scripts and components can be used now.");
                else sb.Append(" The console shows no compiler errors so far.");
            }
            else
            {
                if (finished) sb.Append("Unity finished compiling with ");
                else sb.Append(" The console shows ");
                sb.Append($"{errors.Count} compiler error(s). Fix them before doing anything else; scripts with errors can't be used:\n");
                foreach (var e in errors.Take(15)) sb.Append("- ").Append(e).Append('\n');
                if (errors.Count > 15) sb.Append($"- ... and {errors.Count - 15} more\n");
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>Distinct "error CSxxxx" lines from a read_console result (JSON or plain text).</summary>
        public static List<string> CompilerErrors(string consoleText)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(consoleText)) return list;
            var text = consoleText.Replace("\\\\", "\\").Replace("\\\"", "'").Replace("\\n", "\n");
            foreach (Match m in CompilerError.Matches(text))
            {
                var line = m.Value.Trim().Trim(',', ' ');
                if (line.Length > 400) line = line.Substring(0, 400) + "...";
                if (!list.Contains(line)) list.Add(line);
            }
            return list;
        }

        static JToken TryParse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try { return JToken.Parse(text); } catch { return null; }
        }

        static bool Bool(JToken root, string key) =>
            root.SelectTokens("$.." + key).Any(t => t.Type == JTokenType.Boolean && (bool)t);

        static long Long(JToken root, string key)
        {
            foreach (var t in root.SelectTokens("$.." + key))
                if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) return (long)t;
            return 0;
        }

        static string Trim(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + "...";
    }
}
