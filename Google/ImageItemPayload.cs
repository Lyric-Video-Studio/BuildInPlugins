using PluginBase;

namespace GooglePlugin
{
    public class ImageItemPayload : IPayloadPropertyVisibility
    {
        public string Prompt { get; set; }

        [EnableFileDrop]
        public string ImageSource { get; set; }

        [EnableFileDrop]
        public string ImageSource2 { get; set; }

        [EnableFileDrop]
        public string ImageSource3 { get; set; }

        [EnableFileDrop]
        public string ImageSource4 { get; set; }

        [EnableFileDrop]
        public string ImageSource5 { get; set; }

        [EnableFileDrop]
        public string ImageSource6 { get; set; }

        [EnableFileDrop]
        public string ImageSource7 { get; set; }

        [EnableFileDrop]
        public string ImageSource8 { get; set; }

        [EnableFileDrop]
        public string ImageSource9 { get; set; }

        [EnableFileDrop]
        public string ImageSource10 { get; set; }

        [EnableFileDrop]
        public string ImageSource11 { get; set; }

        [EnableFileDrop]
        public string ImageSource12 { get; set; }

        [EnableFileDrop]
        public string ImageSource13 { get; set; }

        [EnableFileDrop]
        public string ImageSource14 { get; set; }

        public bool ShouldPropertyBeVisible(string propertyName, object trackPayload, object itemPayload)
        {
            if (trackPayload is ImageTrackPayload tp)
            {
                if (propertyName == nameof(Prompt))
                    return tp.Model != ImageTrackPayload.ModelNanoBanana3 || tp.Mode != ImageTrackPayload.ModeUpscale;
                if (propertyName.StartsWith(nameof(ImageSource), StringComparison.Ordinal))
                    return tp.IsReferenceImageVisible(propertyName);
            }

            return true;
        }
    }
}

