using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;

namespace AgentDesk
{
    [JsonConverter(typeof(StringEnumConverter))]
    public enum ChatRole { System, User, Assistant, Tool }

    /// <summary>A tool invocation requested by the model.</summary>
    [Serializable]
    public class ToolCall
    {
        public string Id;
        public string Name;
        /// <summary>Raw JSON object text of the arguments.</summary>
        public string ArgumentsJson = "{}";

        public JObject ParseArguments()
        {
            if (string.IsNullOrWhiteSpace(ArgumentsJson)) return new JObject();
            try
            {
                var token = JToken.Parse(ArgumentsJson);
                return token as JObject ?? new JObject { ["value"] = token };
            }
            catch (JsonException)
            {
                return new JObject();
            }
        }
    }

    /// <summary>One entry in a conversation. Tool results are stored as Role=Tool messages.</summary>
    [Serializable]
    public class ChatMessage
    {
        public ChatRole Role;
        public string Content = "";
        /// <summary>Model "thinking" text (Poolside reasoning_content, Gemini thoughts). Display only.</summary>
        public string Reasoning;
        public List<ToolCall> ToolCalls;
        /// <summary>For Role=Tool: which call this result answers.</summary>
        public string ToolCallId;
        /// <summary>For Role=Tool: the tool name (needed by Gemini and prompted mode).</summary>
        public string ToolName;
        public bool IsError;
        public DateTime Timestamp = DateTime.Now;

        [JsonIgnore] public bool HasToolCalls => ToolCalls != null && ToolCalls.Count > 0;

        public static ChatMessage User(string text) => new ChatMessage { Role = ChatRole.User, Content = text };
        public static ChatMessage Assistant(string text) => new ChatMessage { Role = ChatRole.Assistant, Content = text };
        public static ChatMessage ToolResult(ToolCall call, string text, bool isError) => new ChatMessage
        {
            Role = ChatRole.Tool,
            Content = text,
            ToolCallId = call.Id,
            ToolName = call.Name,
            IsError = isError
        };
    }

    /// <summary>A tool the model may call. InputSchema is a JSON Schema object.</summary>
    public class ToolSpec
    {
        public string Name;
        public string Description;
        public JObject InputSchema;
    }

    public class ChatRequest
    {
        public string SystemPrompt;
        public List<ChatMessage> Messages = new List<ChatMessage>();
        public List<ToolSpec> Tools = new List<ToolSpec>();
    }

    public class ChatResult
    {
        public string Content = "";
        public string Reasoning = "";
        public List<ToolCall> ToolCalls = new List<ToolCall>();
        public string FinishReason;
        public int InputTokens;
        public int OutputTokens;
    }

    /// <summary>Callbacks fired while a response streams in. Invoked on the Unity main thread.</summary>
    public class StreamHandlers
    {
        public Action<string> OnText;
        public Action<string> OnReasoning;

        public void Text(string s) { if (!string.IsNullOrEmpty(s)) OnText?.Invoke(s); }
        public void Reason(string s) { if (!string.IsNullOrEmpty(s)) OnReasoning?.Invoke(s); }
    }

    public class ProviderException : Exception
    {
        public int StatusCode { get; }
        public ProviderException(string message, int statusCode = 0) : base(message) { StatusCode = statusCode; }
    }

    internal static class Ids
    {
        public static string New(string prefix) => prefix + Guid.NewGuid().ToString("N").Substring(0, 12);
    }
}
