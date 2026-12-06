using System.Text.Json;
using GooglePlugin;
using NUnit.Framework;

namespace GooglePluginTests;

public class GeminiSpeechTests
{
    [Test]
    public void LegacySettingsAndModelArePreserved()
    {
        var track = new GoogleAudioTrackPayload();
        Assert.That(track.Model, Is.EqualTo(GoogleAudioTrackPayload.ModelTts38));
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Speaker1Voice38), track, null!), Is.True);
        track.Model = GoogleAudioTrackPayload.ModelTts;
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Speaker1Voice), track, null!), Is.True);
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Speaker1Voice38), track, null!), Is.False);
        track.Model = GoogleAudioTrackPayload.ModelTts38;
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Speaker1Voice), track, null!), Is.False);
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Speaker1Voice38), track, null!), Is.True);
        track.MultiSpeaker = false;
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Speaker2Voice38), track, null!), Is.False);
        track.Model = GoogleAudioTrackPayload.ModelLyria35;
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Speaker1Voice38), track, null!), Is.False);
        Assert.That(track.ShouldPropertyBeVisible(nameof(track.Prompt), track, null!), Is.True);
    }

    [Test]
    public void SingleSpeakerSeparatesStyleFromVerbatimText()
    {
        var track = new GoogleAudioTrackPayload
        {
            Model = GoogleAudioTrackPayload.ModelTts38, MultiSpeaker = false,
            Speaker1Voice38 = "Friendly narrator (en-US, female) [catalog-id]", SpeechStyle = "Calm"
        };
        using var json = JsonDocument.Parse(GoogleSpeech38.BuildRequest(track, "Hello there").ToJsonString());
        var root = json.RootElement;
        var part = root.GetProperty("input")[0].GetProperty("content")[0];
        Assert.That(root.GetProperty("model").GetString(), Is.EqualTo(track.Model));
        Assert.That(part.GetProperty("text").GetString(), Is.EqualTo("Hello there"));
        Assert.That(part.GetProperty("annotations")[0].GetProperty("style").GetString(), Is.EqualTo("Calm"));
        Assert.That(root.GetProperty("generation_config").GetProperty("speech_config")[0].GetProperty("voice").GetString(), Is.EqualTo("catalog-id"));
        Assert.That(root.GetProperty("response_format").GetProperty("mime_type").GetString(), Is.EqualTo("audio/wav"));
    }

    [Test]
    public void DualSpeakerRetainsTurnOrderAndMultilineDialogue()
    {
        var track = new GoogleAudioTrackPayload { Model = GoogleAudioTrackPayload.ModelTts38, Speaker1Name = "A", Speaker2Name = "B" };
        using var json = JsonDocument.Parse(GoogleSpeech38.BuildRequest(track, "A: Hello\ncontinued\nB: Hi\nA: Goodbye").ToJsonString());
        var parts = json.RootElement.GetProperty("input")[0].GetProperty("content");
        Assert.That(parts.GetArrayLength(), Is.EqualTo(3));
        Assert.That(parts[0].GetProperty("text").GetString(), Is.EqualTo("Hello\ncontinued"));
        Assert.That(parts[1].GetProperty("annotations")[0].GetProperty("speaker").GetString(), Is.EqualTo("B"));
        Assert.That(parts[2].GetProperty("annotations")[0].GetProperty("speaker").GetString(), Is.EqualTo("A"));
        Assert.That(parts[2].GetProperty("text").GetString(), Is.EqualTo("Goodbye"));
        Assert.That(() => GoogleSpeech38.BuildRequest(track, "Unlabeled transcript"), Throws.ArgumentException);
    }

    [Test]
    public void VoicePagesKeepGoogleCategoriesAndDeduplicateIds()
    {
        var groups = GoogleSpeech38.StudioVoices();
        Assert.That(groups.Values.SelectMany(x => x).Distinct().Count(), Is.EqualTo(30));
        using var page = JsonDocument.Parse("""{"voices":[{"id":"id-1","display_name":"Display name","context":"News","language_code":"en-US","gender":"female"},{"id":"id-2","context":"Audiobook"},{"id":"id-1","context":"News"},{"id":"Kore","context":"News"},{"id":"custom","type":"prompted","context":"News"},{"id":"id-4","persona":"Narrator"}],"next_page_token":"next"}""");
        GoogleSpeech38.AddCatalogPage(groups, page.RootElement);
        using var second = JsonDocument.Parse("""{"voices":[{"id":"id-3","context":"News"}]}""");
        GoogleSpeech38.AddCatalogPage(groups, second.RootElement);
        var menu = GoogleSpeech38.ToMenu(groups);
        Assert.That(menu.Keys.First(), Is.EqualTo("Studio voices"));
        Assert.That(menu["Studio voices"].Length, Is.EqualTo(30));
        Assert.That(menu["News"], Is.EqualTo(new[] { "Display name (en-US, female) [id-1]", "id-3" }));
        Assert.That(menu["Audiobook"], Is.EqualTo(new[] { "id-2" }));
        Assert.That(menu["Other"], Is.EqualTo(new[] { "id-4" }));
        Assert.That(menu.ContainsKey("Narrator"), Is.False);
        Assert.That(GoogleSpeech38.VoiceId(menu["News"][0]), Is.EqualTo("id-1"));
        Assert.That(GoogleSpeech38.VoiceId("Kore"), Is.EqualTo("Kore"));
        Assert.That(GoogleSpeech38.ReadString(page.RootElement, "next_page_token", "nextPageToken"), Is.EqualTo("next"));
    }

    [Test]
    public void ReadsLastAudioFromModelOutputOnly()
    {
        using var json = JsonDocument.Parse("""{"steps":[{"type":"user_input","content":[{"type":"audio","data":"AA=="}]},{"type":"model_output","content":[{"type":"text","text":"ignored"},{"type":"audio","data":"AQ=="},{"type":"audio","data":"UklGRg=="}]}]}""");
        Assert.That(GoogleSpeech38.ReadAudio(json.RootElement), Is.EqualTo(new byte[] { 82, 73, 70, 70 }));
    }
}
