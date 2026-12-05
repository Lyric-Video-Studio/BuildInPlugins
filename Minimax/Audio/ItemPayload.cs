using PluginBase;

namespace MinimaxPlugin.Audio
{
    public class ItemPayload : IPayloadPropertyVisibility
    {
        public string Text { get; set; }

        // Preserve old project data without exposing music controls.
        [IgnoreDynamicEdit]
        public string Prompt { get; set; }

        [IgnoreDynamicEdit]
        public MusicRequest MusicReq { get; set; }

        public bool ShouldPropertyBeVisible(string propertyName, object trackPayload, object itemPayload)
        {
            if (propertyName is nameof(Prompt) or nameof(MusicReq))
                return false;

            if (propertyName == nameof(Text) && trackPayload is T2ARequest tp)
                return !MusicRequest.IsMusicModel(tp.Model);

            return true;
        }
    }
}