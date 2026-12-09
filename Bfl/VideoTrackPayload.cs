using System.ComponentModel;
using PluginBase;

namespace BflTxtToImgPlugin
{
    public class VideoTrackPayload : IPayloadPropertyVisibility
    {
        public const string ModeTextToVideo = "Text to Video";
        public const string ModeImageToVideo = "Image to Video";
        public const string ModeVideoContinuation = "Video Continuation";
        public const string ModeVideoEdit = "Video Edit";
        public const string ModeDraftEnhance = "Draft Enhance";

        public const string ModeFlux31Omni = "FLUX 3.1 Omni";
        public const string ModeFlux31ImageToVideo = "FLUX 3.1 Image to Video";

        [TriggerReload]
        [PropertyComboOptions([ModeFlux31Omni, ModeFlux31ImageToVideo, ModeTextToVideo, ModeImageToVideo, ModeVideoContinuation, ModeVideoEdit, ModeDraftEnhance])]
        public string Mode { get; set; } = ModeFlux31Omni;

        internal bool IsFlux31 => Mode is ModeFlux31Omni or ModeFlux31ImageToVideo;

        public string Prompt { get; set; }

        [PropertyComboOptions(["auto", "21:9", "2:1", "16:9", "4:3", "1:1", "3:4", "9:16"])]
        public string AspectRatio { get; set; } = "auto";        

        [PropertyComboOptions(["hd", "fhd"])]
        public string Resolution { get; set; } = "hd";

        [CustomName("Quality")]
        [PropertyComboOptions(["quality", "fast"])]
        public string OmniQuality { get; set; } = "quality";

        [CustomName("Resolution")]
        [PropertyComboOptions(["hd", "fhd", "qhd", "uhd"])]
        public string OmniResolution { get; set; } = "hd";

        [CustomName("Aspect ratio")]
        [PropertyComboOptions(["auto", "21:9", "2:1", "16:9", "4:3", "1:1", "3:4", "9:16", "9:21"])]
        public string OmniAspectRatio { get; set; } = "auto";

        [IgnoreDynamicEdit]
        public string Version { get; set; } = "latest";

        public bool GenerateAudio { get; set; } = true;

        [PropertyComboOptions(["0", "1", "2", "3", "4"])]
        public int SafetyTolerance { get; set; } = 4;

        [Description("If true, the video will be generated in draft mode, costing less and faster")]
        public bool Draft { get; set; }

        public bool ShouldPropertyBeVisible(string propertyName, object trackPayload, object itemPayload)
        {
            if (propertyName is nameof(OmniQuality) or nameof(OmniResolution) or nameof(OmniAspectRatio))
            {
                return IsFlux31;
            }

            if (IsFlux31)
            {
                return propertyName is nameof(Mode) or nameof(Prompt) or nameof(SafetyTolerance);
            }

            if (Mode == ModeDraftEnhance)
            {
                return propertyName is nameof(Mode) or nameof(SafetyTolerance);
            }

            if (Mode == ModeVideoEdit)
            {
                // FLUX Video Edit accepts only video, prompt and safety_tolerance.
                return propertyName is nameof(Mode) or nameof(Prompt) or nameof(SafetyTolerance);
            }

            return true;
        }
    }
}
