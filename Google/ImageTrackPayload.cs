using PluginBase;

namespace GooglePlugin
{
    public class ImageTrackPayload : IPayloadPropertyVisibility, IPropertyOptionsProvider
    {
        public const string ModelNanoBanana3 = "gemini-nano-banana-3";
        public const string ModeGenerateEdit = "Generate / Edit";
        public const string ModeUpscale = "Upscale";
        public const string ModeDecompose = "Decompose into layers";

        [PropertyComboOptions([ModelNanoBanana3, "gemini-nano-banana-2.1", "gemini-3.1-flash-lite-image", "gemini-3.1-flash-image-preview", "gemini-3-pro-image-preview", "gemini-2.5-flash-image", "models/imagen-4.0-generate-001"])]
        public string Model { get; set; } = ModelNanoBanana3;
        [PropertyComboOptions([ModeGenerateEdit, ModeUpscale, ModeDecompose])]
        public string Mode { get; set; } = ModeGenerateEdit;

        public string Prompt { get; set; }

        [PropertyComboOptions(["Auto", "Transparent", "Opaque"])]
        public string Background { get; set; } = "Auto";

        [PropertyComboOptions(["2K", "4K", "8K"])]
        public string UpscaleSize { get; set; } = "4K";

        public string Size { get; set; } = "1K";

        [PropertyComboOptions(["Auto", "1:1", "1:4", "1:8", "2:3", "3:2", "3:4", "4:1", "4:3", "4:5", "5:4", "8:1", "9:16", "16:9", "21:9"])]
        public string AspectRatio { get; set; } = "Auto";

        [PropertyComboOptions(["MINIMAL", "MEDIUM", "HIGH"])]
        public string ThinkingLevel { get; set; } = "MEDIUM";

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
            var isNew = Model == ModelNanoBanana3;
            var upscale = isNew && Mode == ModeUpscale;
            var decompose = isNew && Mode == ModeDecompose;

            if (propertyName == nameof(Mode)) return isNew;
            if (propertyName == nameof(Background)) return isNew && !upscale && !decompose;
            if (propertyName == nameof(UpscaleSize)) return upscale;
            if (propertyName == nameof(Prompt)) return !upscale;
            if (propertyName == nameof(Size))
            {
                return (isNew && !upscale) || Model is "gemini-nano-banana-2.1" or "gemini-3-pro-image-preview";
            }

            if (propertyName == nameof(ThinkingLevel))
            {
                return (isNew && !upscale) || Model == "gemini-nano-banana-2.1";
            }

            if (propertyName == nameof(AspectRatio))
            {
                return !upscale && Model != "models/imagen-4.0-generate-001";
            }

            if (propertyName.StartsWith(nameof(ImageSource), StringComparison.Ordinal))
            {
                return IsReferenceImageVisible(propertyName);
            }

            return true;
        }

        public Task<string[]> SelectionOptionsForProperty(string propertyName)
        {
            if (propertyName != nameof(Size)) return Task.FromResult(Array.Empty<string>());
            return Task.FromResult(Model == ModelNanoBanana3
                ? new[] { "1K", "2K", "4K", "8K" }
                : new[] { "1K", "2K", "4K" });
        }

        public int GetMaxReferenceImages()
        {
            if (Model == ModelNanoBanana3 && Mode is ModeUpscale or ModeDecompose) return 1;
            return SupportsExtendedReferenceImages(Model) ? 14 : 4;
        }

        public bool IsReferenceImageVisible(string propertyName)
        {
            if (GetMaxReferenceImages() == 1) return propertyName == nameof(ImageSource);
            return !IsExtendedReferenceImageProperty(propertyName) || SupportsExtendedReferenceImages(Model);
        }

        public static bool SupportsExtendedReferenceImages(string model)
        {
            return model is ModelNanoBanana3 or "gemini-nano-banana-2.1"
                or "gemini-3.1-flash-lite-image"
                or "gemini-3.1-flash-image-preview"
                or "gemini-3-pro-image-preview";
        }

        private static bool IsExtendedReferenceImageProperty(string propertyName)
        {
            return propertyName is nameof(ImageSource5)
                or nameof(ImageSource6)
                or nameof(ImageSource7)
                or nameof(ImageSource8)
                or nameof(ImageSource9)
                or nameof(ImageSource10)
                or nameof(ImageSource11)
                or nameof(ImageSource12)
                or nameof(ImageSource13)
                or nameof(ImageSource14);
        }
    }
}

