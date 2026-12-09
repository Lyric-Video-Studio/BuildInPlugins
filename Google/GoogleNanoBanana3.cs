using PluginBase;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GooglePlugin;

internal static class GoogleNanoBanana3
{
    internal static JsonObject BuildRequest(ImageTrackPayload track, string prompt, JsonArray images)
    {
        bool upscale = track.Mode == ImageTrackPayload.ModeUpscale;
        bool decompose = track.Mode == ImageTrackPayload.ModeDecompose;
        if ((upscale || decompose) && images.Count != 1)
            throw new ArgumentException("This operation requires one source image.");

        if (decompose)
            prompt = ("Decompose this image into separate full-canvas PNG layers in background-to-foreground order. " +
                "Return the clean inpainted background first and each foreground element on a separate transparent layer. " +
                "Keep the original canvas position and scale; do not crop or recenter the layers. " + prompt).Trim();

        if (!upscale && !string.IsNullOrWhiteSpace(prompt))
            images.Add(new JsonObject { ["type"] = "text", ["text"] = prompt });

        var format = new JsonObject
        {
            ["type"] = "image",
            ["mime_type"] = "image/png",
            ["image_size"] = upscale ? track.UpscaleSize : track.Size
        };
        var config = new JsonObject();
        if (upscale)
            config["image_config"] = new JsonObject { ["task"] = "upscale" };
        else
        {
            config["thinking_level"] = track.ThinkingLevel.ToLowerInvariant();
            if (track.AspectRatio != "Auto")
                format["aspect_ratio"] = track.AspectRatio;
            if (!decompose)
                format["background"] = track.Background.ToLowerInvariant();
        }

        return new JsonObject
        {
            ["model"] = ImageTrackPayload.ModelNanoBanana3,
            ["input"] = images,
            ["response_format"] = format,
            ["generation_config"] = config,
            ["store"] = false
        };
    }

    internal static ImageResponse ReadResponse(JsonElement root, bool decompose)
    {
        var images = new List<string>();
        if (root.TryGetProperty("steps", out var steps))
        {
            foreach (var step in steps.EnumerateArray())
            {
                if (!step.TryGetProperty("type", out var type) || type.GetString() != "model_output" ||
                    !step.TryGetProperty("content", out var content))
                    continue;

                foreach (var block in content.EnumerateArray())
                {
                    if (block.TryGetProperty("type", out var blockType) && blockType.GetString() == "image" &&
                        block.TryGetProperty("mime_type", out var mime) && mime.GetString() == "image/png" &&
                        block.TryGetProperty("data", out var data) && data.GetString() is { Length: > 0 } image)
                        images.Add(image);
                }
            }
        }

        if (images.Count == 0 || (decompose && images.Count < 2))
            return new ImageResponse { Success = false, ErrorMsg = "Google did not return the requested image output." };

        return decompose
            ? new ImageResponse { Success = true, ImageFormat = "png", LayerImages = images }
            : new ImageResponse { Success = true, ImageFormat = "png", Image = images[0], AlternativesImages = images.Skip(1).ToList() };
    }

    internal static async Task<ImageResponse> GenerateAsync(ImageTrackPayload track, string prompt,
        IReadOnlyList<string> references, string apiKey, CancellationToken token)
    {
        try
        {
            var images = new JsonArray();
            foreach (var path in references)
                images.Add(new JsonObject
                {
                    ["type"] = "image",
                    ["mime_type"] = CommonConstants.GetMimeType(Path.GetExtension(path)),
                    ["data"] = Convert.ToBase64String(await File.ReadAllBytesAsync(path, token))
                });

            var request = BuildRequest(track, prompt, images);
            using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.Add("x-goog-api-key", apiKey);
            client.DefaultRequestHeaders.Add("Api-Revision", "2026-05-20");
            using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync("https://generativelanguage.googleapis.com/v1beta/interactions", content, token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode)
                return new ImageResponse { Success = false, ErrorMsg = body };
            using var json = JsonDocument.Parse(body);
            return ReadResponse(json.RootElement, track.Mode == ImageTrackPayload.ModeDecompose);
        }
        catch (OperationCanceledException) { return new ImageResponse { Success = false, ErrorMsg = "Cancelled" }; }
        catch (Exception ex) when (ex is ArgumentException or IOException or HttpRequestException or JsonException)
        { return new ImageResponse { Success = false, ErrorMsg = ex.Message }; }
    }
}
