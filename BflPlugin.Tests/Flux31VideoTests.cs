using System.Reflection;
using System.Text.Json;
using BflTxtToImgPlugin;
using NUnit.Framework;

namespace BflPluginTests;

public class Flux31VideoTests
{
    private string folder = null!;

    [SetUp]
    public void SetUp()
    {
        folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(folder);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(folder, true);

    private string Media(string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        return path;
    }

    private static JsonElement Request(VideoTrackPayload track, VideoItemPayload item)
    {
        var method = typeof(BflFlux3VideoPlugin).GetMethod("CreateRequest", BindingFlags.NonPublic | BindingFlags.Static)!;
        return JsonSerializer.SerializeToElement(method.Invoke(null, new object[] { track, item }));
    }

    [Test]
    public void DefaultAndModeVisibility()
    {
        var track = new VideoTrackPayload();
        var item = new VideoItemPayload { InputImage = "old.png" };
        Assert.That(track.Mode, Is.EqualTo(VideoTrackPayload.ModeFlux31Omni));
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.OmniQuality), track, item), Is.True);
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.GenerateAudio), track, item), Is.False);
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Draft), track, item), Is.False);
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Resolution), track, item), Is.False);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.Reference8), track, item), Is.True);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.InputImage), track, item), Is.False);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.InputImageSeconds), track, item), Is.False);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.DraftCache), track, item), Is.False);
        track.Mode = VideoTrackPayload.ModeFlux31ImageToVideo;
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.InputImage), track, item), Is.True);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.Reference1), track, item), Is.False);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.InputImage2), track, item), Is.False);
        track.Mode = VideoTrackPayload.ModeImageToVideo;
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.OmniQuality), track, item), Is.False);
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.GenerateAudio), track, item), Is.True);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.Reference1), track, item), Is.False);
        Assert.That(item.ShouldPropertyBeVisible(nameof(item.InputImageSeconds), track, item), Is.True);
    }

    [Test]
    public void MixedReferencesUseTypedBase64AndIgnoreLegacyFields()
    {
        var track = new VideoTrackPayload { OmniQuality = "fast", OmniResolution = "uhd", OmniAspectRatio = "9:21" };
        var item = new VideoItemPayload
        {
            Reference1 = Media("image.png"), Reference3 = Media("clip.mp4"),
            Reference8 = Media("score.mp3"), InputImage = "ignored.png", InputVideo = "ignored.mp4",
            Duration = "8",
        };
        var json = Request(track, item);
        Assert.That(json.GetProperty("mode").GetString(), Is.EqualTo("fast"));
        Assert.That(json.GetProperty("resolution").GetString(), Is.EqualTo("uhd"));
        Assert.That(json.GetProperty("aspect_ratio").GetString(), Is.EqualTo("9:21"));
        Assert.That(json.GetProperty("duration").GetInt32(), Is.EqualTo(8));
        var refs = json.GetProperty("references").EnumerateArray().ToArray();
        Assert.That(refs.Select(x => x.GetProperty("type").GetString()), Is.EqualTo(new[] { "image", "video", "audio" }));
        Assert.That(refs[0].GetProperty("base64").GetString(), Is.EqualTo("AQID"));
        Assert.That(refs[2].GetProperty("base64").GetString(), Is.EqualTo("data:audio/mpeg;base64,AQID"));
        foreach (var field in new[] { "start_frame", "keyframes", "start_video", "draft", "version", "generate_audio" })
            Assert.That(json.TryGetProperty(field, out _), Is.False, field);
    }

    [Test]
    public void TextAndStartFrameRequestsAreMutuallyExclusive()
    {
        var track = new VideoTrackPayload();
        var item = new VideoItemPayload { InputImage = Media("start.jpg") };
        var text = Request(track, item);
        Assert.That(text.TryGetProperty("references", out _), Is.False);
        Assert.That(text.TryGetProperty("start_frame", out _), Is.False);
        Assert.That(text.GetProperty("duration").GetString(), Is.EqualTo("auto"));
        track.Mode = VideoTrackPayload.ModeFlux31ImageToVideo;
        item.Reference1 = "ignored.mp3";
        var image = Request(track, item);
        Assert.That(image.GetProperty("start_frame").GetString(), Is.EqualTo("AQID"));
        Assert.That(image.TryGetProperty("references", out _), Is.False);
        track.Mode = VideoTrackPayload.ModeImageToVideo;
        var legacy = Request(track, item);
        Assert.That(legacy.GetProperty("mode").GetString(), Is.EqualTo("i2v"));
        Assert.That(legacy.GetProperty("keyframes").GetArrayLength(), Is.EqualTo(1));
        Assert.That(legacy.TryGetProperty("references", out _), Is.False);
    }

    [Test]
    public void ReferencesAreTrackedAndRemapped()
    {
        var plugin = new BflFlux3VideoPlugin();
        var item = new VideoItemPayload { Reference8 = "old.wav" };
        Assert.That(plugin.FilePathsOnPayloads(new VideoTrackPayload(), item), Does.Contain("old.wav"));
        plugin.ReplaceFilePathsOnPayloads(new List<string> { "old.wav" }, new List<string> { "new.wav" }, new VideoTrackPayload(), item);
        Assert.That(item.Reference8, Is.EqualTo("new.wav"));
    }

    [Test]
    public void RejectsUnsupportedOrOversizedReferences()
    {
        var track = new VideoTrackPayload();
        var item = new VideoItemPayload { Reference1 = Media("invalid.txt") };
        Assert.That(Assert.Throws<TargetInvocationException>(() => Request(track, item))!.InnerException, Is.TypeOf<InvalidOperationException>());
        item.Reference1 = Media("large.wav");
        using (var stream = File.OpenWrite(item.Reference1)) stream.SetLength(20_000_001);
        Assert.That(Assert.Throws<TargetInvocationException>(() => Request(track, item))!.InnerException, Is.TypeOf<InvalidOperationException>());
    }
}
