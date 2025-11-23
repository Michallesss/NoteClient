using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace NoteClient.Core
{
    public class Note
    {
        [JsonPropertyName("title")] public string Title { get; set; }
        [JsonPropertyName("created")] public string Created { get; set; }
        [JsonPropertyName("encrypted")] public bool Encrypted { get; set; }
        [JsonPropertyName("body")] public string Body { get; set; }
        [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new();
        [JsonPropertyName("version")] public int Version { get; set; }

        [JsonIgnore]
        public string TagsDisplay => Tags != null && Tags.Count > 0 ? string.Join(", ", Tags) : "[Brak tagów]";
    }
}
