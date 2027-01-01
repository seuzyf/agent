using System.Text.Json;
namespace VisionAiCopilot.Core;

public sealed partial class AiClient
{
    static Dictionary<string, object> BuildBody(AppSettings settings, string prompt, object data,
        IReadOnlyList<ChatTurn> history, IReadOnlyList<(string Name, string Png)> images)
    {
        var previous = history.Where(h => h.Role is "user" or "assistant").TakeLast(16).SkipWhile(h => h.Role != "user").ToList();
        var payload = JsonSerializer.Serialize(data, JsonDefaults.Options);
        var messages = new List<object>();
        var parts = new List<object>();
        var body = new Dictionary<string, object>();
        if (settings.Provider == Protocol.Gemini)
        {
            // Combine consecutive user turns and the measurements into the last user content.
            var turns = new List<ChatTurn>();
            foreach (var h in previous.Append(new ChatTurn("user", payload)))
            {
                if (turns.Count > 0 && turns[^1].Role == h.Role)
                    turns[^1] = h with { Text = turns[^1].Text + "\n" + h.Text };
                else turns.Add(h);
            }
            foreach (var turn in turns.SkipLast(1))
                messages.Add(new { role = turn.Role == "assistant" ? "model" : "user", parts = new[] { new { text = turn.Text } } });
            parts.Add(new { text = turns[^1].Text });
            foreach (var image in images)
            {
                parts.Add(new { text = image.Name });
                parts.Add(new { inlineData = new { mimeType = "image/png", data = image.Png } });
            }
            messages.Add(new { role = "user", parts });
            body["contents"] = messages;
            body["systemInstruction"] = new { parts = new[] { new { text = prompt } } };
            body["generationConfig"] = new { thinkingConfig = new { thinkingLevel = settings.Thinking }, temperature = settings.Temperature, maxOutputTokens = 4096 };
            return body;
        }
        body["model"] = settings.Model;
        bool responses = settings.Provider == Protocol.Responses;
        if (responses) body["instructions"] = prompt;
        else messages.Add(new { role = "system", content = prompt });
        messages.AddRange(previous.Select(t => new { role = t.Role, content = t.Text }));
        if (settings.Provider == Protocol.Ollama)
        {
            messages.Add(new { role = "user", content = payload + "\n" + string.Join("\n", images.Select(i => i.Name)), images = images.Select(i => i.Png).ToArray() });
            body["messages"] = messages;
            body["stream"] = false;
            body["format"] = "json";
            body["options"] = new { temperature = settings.Temperature };
            return body;
        }
        var textType = responses ? "input_text" : "text";
        parts.Add(new { type = textType, text = payload });
        foreach (var image in images)
        {
            parts.Add(new { type = textType, text = image.Name });
            string url = "data:image/png;base64," + image.Png;
            if (responses) parts.Add(new { type = "input_image", image_url = url });
            else parts.Add(new { type = "image_url", image_url = new { url } });
        }
        messages.Add(new { role = "user", content = parts });
        body[responses ? "input" : "messages"] = messages;
        body["temperature"] = settings.Temperature;
        if (!responses) body["response_format"] = new { type = "json_object" };
        return body;
    }

    static string ExtractText(JsonElement root)
    {
        static string ReadParts(JsonElement parts) => string.Concat(parts.EnumerateArray()
            .Where(p => !p.TryGetProperty("thought", out var thought) || thought.ValueKind != JsonValueKind.True)
            .Select(p => p.TryGetProperty("text", out var text) ? text.GetString() : ""));
        if (root.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
        {
            var first = candidates[0];
            if (first.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts)) return ReadParts(parts);
        }
        if (root.TryGetProperty("output", out var items))
            return string.Concat(items.EnumerateArray().Where(m => m.TryGetProperty("content", out _)).Select(m => ReadParts(m.GetProperty("content"))));
        if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0) root = choices[0];
        if (root.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var value))
            return value.ValueKind == JsonValueKind.Array ? ReadParts(value) : value.GetString() ?? "";
        return "";
    }
}
