using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace AgentDesk
{
    [Serializable]
    public class Conversation
    {
        public string Id = Ids.New("c_");
        public string Title = "New chat";
        public string ProviderId;
        public DateTime Created = DateTime.Now;
        public DateTime Updated = DateTime.Now;
        public List<ChatMessage> Messages = new List<ChatMessage>();
    }

    /// <summary>Saves each conversation as one JSON file under &lt;DataFolder&gt;/conversations.</summary>
    public class ConversationStore
    {
        readonly string _folder;

        public ConversationStore()
        {
            _folder = Path.Combine(AppSettings.DataFolder, "conversations");
            Directory.CreateDirectory(_folder);
        }

        public string Folder => _folder;

        public List<Conversation> LoadAll()
        {
            var list = new List<Conversation>();
            foreach (var file in Directory.GetFiles(_folder, "*.json"))
            {
                try
                {
                    var c = JsonConvert.DeserializeObject<Conversation>(File.ReadAllText(file), AgentJson.Settings);
                    if (c != null)
                    {
                        c.Messages ??= new List<ChatMessage>();
                        list.Add(c);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[AgentDesk] Skipping unreadable conversation {Path.GetFileName(file)}: {e.Message}");
                }
            }
            return list.OrderByDescending(c => c.Updated).ToList();
        }

        public void Save(Conversation c)
        {
            if (c == null) return;
            c.Updated = DateTime.Now;
            try
            {
                var tmp = PathFor(c) + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(c, AgentJson.Settings));
                if (File.Exists(PathFor(c))) File.Delete(PathFor(c));
                File.Move(tmp, PathFor(c));
            }
            catch (Exception e)
            {
                Debug.LogError($"[AgentDesk] Could not save conversation: {e.Message}");
            }
        }

        public void Delete(Conversation c)
        {
            try { if (File.Exists(PathFor(c))) File.Delete(PathFor(c)); }
            catch (Exception e) { Debug.LogWarning($"[AgentDesk] Could not delete conversation: {e.Message}"); }
        }

        string PathFor(Conversation c) => Path.Combine(_folder, c.Id + ".json");
    }
}
