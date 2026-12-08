using System.Text.Json;
using System.Text.Json.Nodes;
using GooglePlugin;
using NUnit.Framework;

namespace GooglePluginTests;

public class NanoBanana3Tests
{
    [Test]
    public async Task DefaultModelAndModeVisibility()
    {
        var track = new ImageTrackPayload();
        var item = new ImageItemPayload();
        Assert.That(track.Model, Is.EqualTo(ImageTrackPayload.ModelNanoBanana3));
        Assert.That(await track.SelectionOptionsForProperty(nameof(track.Size)), Does.Contain("8K"));
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Background), track, item), Is.True);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.ImageSource14), track, item), Is.True);
        track.Mode = ImageTrackPayload.ModeDecompose;
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Background), track, item), Is.False);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.ImageSource2), track, item), Is.False);
        track.Mode = ImageTrackPayload.ModeUpscale;
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.UpscaleSize), track, item), Is.True);
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Size), track, item), Is.False);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.Prompt), track, item), Is.False);
        track.Model = "gemini-nano-banana-2.1";
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Mode), track, item), Is.False);
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Size), track, item), Is.True);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.ImageSource14), track, item), Is.True);
        Assert.That(await track.SelectionOptionsForProperty(nameof(track.Size)), Does.Not.Contain("8K"));
    }

    [Test]
    public void RequestUsesNativeTransparencyAndUpscaleTask()
    {
        var track = new ImageTrackPayload { Background = "Transparent", Size = "8K" };
        var request = GoogleNanoBanana3.BuildRequest(track, "A logo", new JsonArray());
        Assert.That(request["response_format"]!["background"]!.GetValue<string>(), Is.EqualTo("transparent"));
        Assert.That(request["response_format"]!["image_size"]!.GetValue<string>(), Is.EqualTo("8K"));
        track.Mode = ImageTrackPayload.ModeUpscale;
        request = GoogleNanoBanana3.BuildRequest(track, "Ignored", Source());
        Assert.That(request["generation_config"]!["image_config"]!["task"]!.GetValue<string>(), Is.EqualTo("upscale"));
        Assert.That(request["response_format"]!["background"], Is.Null);
        Assert.That(request["input"]!.AsArray().Count, Is.EqualTo(1));
    }

    [Test]
    public void DecompositionReturnsEveryFinalPngInOrder()
    {
        var track = new ImageTrackPayload { Mode = ImageTrackPayload.ModeDecompose, Background = "Transparent" };
        var request = GoogleNanoBanana3.BuildRequest(track, "Separate text", Source());
        Assert.That(request["response_format"]!["background"], Is.Null);
        Assert.That(request["input"]![1]!["text"]!.GetValue<string>(), Does.Contain("Separate text"));
        Assert.Throws<ArgumentException>(() => GoogleNanoBanana3.BuildRequest(track, "", new JsonArray()));
        using var json = JsonDocument.Parse("""
            {"steps":[{"type":"thought","content":[{"type":"image","mime_type":"image/png","data":"ignored"}]},
            {"type":"model_output","content":[{"type":"text","text":"layers"},{"type":"image","mime_type":"image/png","data":"background"}]},
            {"type":"model_output","content":[{"type":"image","mime_type":"image/png","data":"foreground"}]}]}
            """);
        var layers = GoogleNanoBanana3.ReadResponse(json.RootElement, true);
        Assert.That(layers.Success, Is.True);
        Assert.That(layers.LayerImages, Is.EqualTo(new[] { "background", "foreground" }));
        Assert.That(layers.Image, Is.Null.Or.Empty);
        var normal = GoogleNanoBanana3.ReadResponse(json.RootElement, false);
        Assert.That(normal.Image, Is.EqualTo("background"));
        Assert.That(normal.LayerImages, Is.Null);
        Assert.That(normal.AlternativesImages, Is.EqualTo(new[] { "foreground" }));
    }

    private static JsonArray Source() => new(new JsonObject { ["type"] = "image", ["mime_type"] = "image/png", ["data"] = "abc" });
}
