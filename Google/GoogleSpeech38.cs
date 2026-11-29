using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace GooglePlugin
{
    internal static class GoogleSpeech38
    {
        // The 30 documented studio voices are also available without a catalog request.
        internal static Dictionary<string, HashSet<string>> StudioVoices()
        {
            return new()
            {
                ["Bright"] = ["Zephyr", "Autonoe"],
                ["Upbeat"] = ["Puck", "Laomedeia"],
                ["Informative"] = ["Charon", "Rasalgethi"],
                ["Firm"] = ["Kore", "Orus", "Alnilam"],
                ["Excitable"] = ["Fenrir"],
                ["Youthful"] = ["Leda"],
                ["Breezy"] = ["Aoede"],
                ["Easy-going"] = ["Callirrhoe", "Umbriel"],
                ["Breathy"] = ["Enceladus"],
                ["Clear"] = ["Iapetus", "Erinome"],
                ["Smooth"] = ["Algieba", "Despina"],
                ["Gravelly"] = ["Algenib"],
                ["Soft"] = ["Achernar"],
                ["Even"] = ["Schedar"],
                ["Mature"] = ["Gacrux"],
                ["Forward"] = ["Pulcherrima"],
                ["Friendly"] = ["Achird"],
                ["Casual"] = ["Zubenelgenubi"],
                ["Gentle"] = ["Vindemiatrix"],
                ["Lively"] = ["Sadachbia"],
                ["Knowledgeable"] = ["Sadaltager"],
                ["Warm"] = ["Sulafat"]
            };
        }

        internal static string? ReadString(JsonElement element, params string[] names)
        {
            foreach (var name in names)
            {
                if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString();
                }
            }

            return null;
        }

        internal static void AddCatalogPage(Dictionary<string, HashSet<string>> groups, JsonElement page)
        {
            if (!page.TryGetProperty("voices", out var voices) || voices.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var voice in voices.EnumerateArray())
            {
                var id = ReadString(voice, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                // Use Google's usage context as the tree category and retain the actual
                // voice ID as the selected/serialized value (not the display name).
                var category = ReadString(voice, "context") ?? ReadString(voice, "persona") ??
                    ReadString(voice, "language_code", "languageCode") ?? "Other";
                if (string.IsNullOrWhiteSpace(category))
                {
                    category = "Other";
                }

                if (!groups.TryGetValue(category, out var entries))
                {
                    groups[category] = entries = new();
                }
                entries.Add(id);
            }
        }

        internal static Dictionary<string, string[]> ToMenu(Dictionary<string, HashSet<string>> groups)
        {
            return groups.OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Value.OrderBy(voice => voice, StringComparer.OrdinalIgnoreCase).ToArray());
        }

        internal static JsonObject BuildRequest(GoogleAudioTrackPayload track, string transcript)
        {
            var turns = new JsonArray();
            var first = string.IsNullOrWhiteSpace(track.Speaker1Name) ? "Speaker 1" : track.Speaker1Name.Trim();
            var second = string.IsNullOrWhiteSpace(track.Speaker2Name) ? "Speaker 2" : track.Speaker2Name.Trim();

            void AddTurn(string text, string? speaker)
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    return;
                }

                var part = new JsonObject { ["type"] = "text", ["text"] = text.Trim() };
                var annotation = new JsonObject { ["type"] = "speech_metadata" };
                if (!string.IsNullOrWhiteSpace(track.SpeechStyle))
                {
                    annotation["style"] = track.SpeechStyle.Trim();
                }
                if (speaker != null)
                {
                    annotation["speaker"] = speaker;
                }
                if (annotation.Count > 1)
                {
                    part["annotations"] = new JsonArray(annotation);
                }
                turns.Add(part);
            }

            JsonNode speechConfig;
            if (track.MultiSpeaker)
            {
                if (string.Equals(first, second, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("Speaker names must be different.");
                }

                var pattern = @"^[ \t]*(" + Regex.Escape(first) + "|" + Regex.Escape(second) + @")[ \t]*:[ \t]*";
                var matches = Regex.Matches(transcript, pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase);
                if (matches.Count == 0 || !string.IsNullOrWhiteSpace(transcript[..matches[0].Index]))
                {
                    throw new ArgumentException("Multi-speaker script must start with a configured speaker name followed by a colon.");
                }

                for (int i = 0; i < matches.Count; i++)
                {
                    var match = matches[i];
                    var start = match.Index + match.Length;
                    var end = i + 1 < matches.Count ? matches[i + 1].Index : transcript.Length;
                    var speaker = string.Equals(match.Groups[1].Value, first, StringComparison.OrdinalIgnoreCase) ? first : second;
                    AddTurn(transcript[start..end], speaker);
                }

                speechConfig = new JsonObject
                {
                    ["speakers"] = new JsonArray(
                        new JsonObject { ["speaker"] = first, ["voice"] = track.Speaker1Voice38 },
                        new JsonObject { ["speaker"] = second, ["voice"] = track.Speaker2Voice38 })
                };
            }
            else
            {
                AddTurn(transcript, null);
                speechConfig = new JsonArray(new JsonObject { ["voice"] = track.Speaker1Voice38 });
            }

            if (turns.Count == 0)
            {
                throw new ArgumentException("Prompt empty");
            }

            return new JsonObject
            {
                ["model"] = GoogleAudioTrackPayload.ModelTts38,
                ["input"] = new JsonArray(new JsonObject { ["type"] = "user_input", ["content"] = turns }),
                ["response_format"] = new JsonObject { ["type"] = "audio", ["mime_type"] = "audio/wav" },
                ["generation_config"] = new JsonObject { ["speech_config"] = speechConfig }
            };
        }

        internal static byte[]? ReadAudio(JsonElement response)
        {
            if (!response.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string? data = null;
            foreach (var step in steps.EnumerateArray())
            {
                if (ReadString(step, "type") != "model_output" ||
                    !step.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var part in content.EnumerateArray())
                {
                    if (ReadString(part, "type") == "audio")
                    {
                        data = ReadString(part, "data") ?? data;
                    }
                }
            }

            return string.IsNullOrEmpty(data) ? null : Convert.FromBase64String(data);
        }
    }
}
