using PluginBase;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace BflTxtToImgPlugin
{
    public class Flux3ImageSettings
    {
        [Description("Optional track-level prompt appended to each item's prompt.")]
        public string Prompt { get; set; } = "";

        [Description("Output aspect ratio. Auto follows the first reference image when image-to-image is used, otherwise 1:1.")]
        [PropertyComboOptions(["auto", "21:9", "2:1", "16:9", "3:2", "7:5", "4:3", "5:4", "1:1", "4:5", "3:4", "5:7", "2:3", "9:16", "1:2", "9:21"])]
        [CustomName("Aspect ratio")]
        public string AspectRatio { get; set; } = "auto";

        [Description("Output resolution.")]
        [PropertyComboOptions(["768sq", "1k", "1.5k", "2k", "4k"])]
        public string Resolution { get; set; } = "1k";

        [Description("Safety tolerance from 0 (strictest) to 4.")]
        [Range(0, 4)]
        [CustomName("Safety tolerance")]
        public int SafetyTolerance { get; set; } = 4;

        [Description("Allow FLUX.3 to use web and image search to ground the generation.")]
        public bool Grounding { get; set; } = true;
    }
    public class Flux31ImageSettings
    {
        [Description("Optional track-level prompt appended to each item's prompt.")]
        public string Prompt { get; set; } = "";

        [CustomName("Aspect ratio")]
        [PropertyComboOptions(["auto", "match_first_image", "21:9", "2:1", "16:9", "3:2", "7:5", "4:3", "5:4", "1:1", "4:5", "3:4", "5:7", "2:3", "9:16", "1:2", "9:21"])]
        public string AspectRatio { get; set; } = "auto";

        [PropertyComboOptions(["auto", "match_first_image", "1MP", "2MP", "4MP", "8MP", "12MP", "16MP", "1k", "2k", "4k", "hd", "fhd", "qhd", "uhd"])]
        public string Resolution { get; set; } = "1k";

        [PropertyComboOptions(["quality", "fast"])]
        public string Mode { get; set; } = "quality";

        [PropertyComboOptions(["off", "auto", "force"])]
        public string Grounding { get; set; } = "off";

        [Range(0, 4)]
        [CustomName("Safety tolerance")]
        public int SafetyTolerance { get; set; } = 2;

        [CustomName("Output format")]
        [PropertyComboOptions(["jpeg", "png"])]
        public string OutputFormat { get; set; } = "jpeg";

        [Description("Exact width in pixels; leave both dimensions at zero to use aspect ratio and resolution.")]
        public int Width { get; set; }

        [Description("Exact height in pixels; leave both dimensions at zero to use aspect ratio and resolution.")]
        public int Height { get; set; }
    }
}
