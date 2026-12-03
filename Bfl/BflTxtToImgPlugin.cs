using Bfl;
using PluginBase;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace BflTxtToImgPlugin
{
#pragma warning disable CS1998 // Async method lacks 'await' operators and will run synchronously

    public class BflTxtToImgPlugin : IImagePlugin, IVideoPlugin, ICancellableGeneration, ISaveAndRefresh, IImportFromImage, IGenerationCost, ITextualProgressIndication, IValidateBothPayloads
    {
        public string UniqueName { get => "BflTxtToImageBuildIn"; }
        public string DisplayName { get => "Bfl.ai (Flux models)"; }

        public object GeneralDefaultSettings => new ConnectionSettings();

        private bool _isInitialized;

        public bool IsInitialized => _isInitialized;

        public string SettingsHelpText => "Hosted by blackforestlabs.ai/. You need to have your authorization token to use this API";

        public string[] SettingsLinks => ["https://api.bfl.ml/auth/login", "https://blackforestlabs.ai/"];

        public bool AsynchronousGeneration { get; } = true;

        private ConnectionSettings _connectionSettings = new ConnectionSettings();

        private HttpClient httpClient;
        private Client imgClient;

        public IPluginBase.TrackType CurrentTrackType { get; set; }

        public object DefaultPayloadForImageItem()
        {
            return new ItemPayload();
        }

        public object DefaultPayloadForImageTrack()
        {
            return new TrackPayload();
        }

        public object DefaultPayloadForVideoItem()
        {
            return new VideoItemPayload();
        }

        public object DefaultPayloadForVideoTrack()
        {
            return new VideoTrackPayload();
        }

        private void EnsureClients()
        {
            if (httpClient == null)
            {
                httpClient?.Dispose();
                httpClient = new HttpClient()
                {
                    Timeout = TimeSpan.FromMinutes(10),
                };
                httpClient.DefaultRequestHeaders.Add("x-key", _connectionSettings.AccessToken);
                imgClient = new Client(httpClient);
            }
        }

        private Random rnd = new Random();

        public async Task<ImageResponse> GetImage(object trackPayload, object itemsPayload)
        {
            if (_connectionSettings == null || string.IsNullOrEmpty(_connectionSettings.AccessToken))
            {
                return new ImageResponse { Success = false, ErrorMsg = "Uninitialized" };
            }

            EnsureClients();

            if (JsonHelper.DeepCopy<TrackPayload>(trackPayload) is TrackPayload newTp && JsonHelper.DeepCopy<ItemPayload>(itemsPayload) is ItemPayload newIp && itemsPayload is ItemPayload oldPl)
            {
                try
                {
                    using var generationSlot = await BflGenerationConcurrency.AcquireAsync(
                        cancelToken, () => progressAction?.Invoke("Waiting for available BFL generation slot"));

                    // Resuming a previously submitted job also occupies a concurrency slot.
                    if (!string.IsNullOrEmpty(newIp.PollingUrl))
                    {
                        return await PollImage(newIp.PollingUrl);
                    }

                    AsyncResponse imageRequest;

                    var inputImages = GetInputImagePaths(newTp, newIp);

                    if (newTp.Mode == TrackPayload.ModeOutpaint)
                    {
                        if (inputImages.Count == 0)
                        {
                            return new ImageResponse { Success = false, ErrorMsg = "Input image missing" };
                        }

                        if (inputImages.Count > 1)
                        {
                            return new ImageResponse { Success = false, ErrorMsg = "Outpaint supports a single input image" };
                        }

                        imageRequest = await SubmitOutpaintRequestAsync(newTp.OutpaintSettings, inputImages.First());
                    }
                    else if (newTp.Mode == TrackPayload.ModeFlux31)
                    {
                        var settings = newTp.Flux31Settings;
                        var prompt = $"{newIp.Prompt} {settings.Prompt}".Trim();
                        var payload = new Dictionary<string, object>
                        {
                            ["prompt"] = prompt,
                            ["aspect_ratio"] = settings.AspectRatio,
                            ["resolution"] = settings.Resolution,
                            ["mode"] = settings.Mode,
                            ["grounding"] = settings.Grounding,
                            ["safety_tolerance"] = settings.SafetyTolerance,
                            ["output_format"] = settings.OutputFormat
                        };
                        if (settings.Width != 0 || settings.Height != 0)
                        {
                            payload["width"] = settings.Width;
                            payload["height"] = settings.Height;
                        }
                        imageRequest = await SubmitFlux3ImagePayloadAsync("https://api.bfl.ai/v1/flux-3.1-image", payload, inputImages);
                    }
                    else if (newTp.Mode == TrackPayload.ModeFlux3)
                    {
                        var prompt = $"{newIp.Prompt} {newTp.Flux3Settings.Prompt}".Trim();
                        imageRequest = await SubmitFlux3ImageRequestAsync(newTp.Flux3Settings, prompt, inputImages);
                    }
                    else
                    {
                        if (newIp.Seed == 0)
                        {
                            newIp.Seed = rnd.Next();
                            oldPl.Seed = newIp.Seed;
                        }

                        newTp.SettingsNew.Prompt = $"{newIp.Prompt} {newTp.SettingsNew.Prompt}";
                        newTp.SettingsNew.Prompt = newTp.SettingsNew.Prompt.Trim();

                        ApplyFlux2InputImages(newTp.SettingsNew, inputImages);
                        imageRequest = await imgClient.Generate_flux_2_pro_v1_flux_2_pro_postAsync(newTp.SettingsNew);
                    }

                    if (imageRequest.Cost > 0)
                    {
                        costAction?.Invoke((imageRequest.Cost / 100).ToString() + "€");
                    }

                    if (!string.IsNullOrEmpty(imageRequest.Id))
                    {
                        ((ItemPayload)itemsPayload).PollingUrl = imageRequest.Polling_url;
                        saveCallback?.Invoke(true);
                        return await PollImage(imageRequest.Polling_url);
                    }
                }
                catch (ApiException<HTTPValidationError> validation)
                {
                    return new ImageResponse { ErrorMsg = string.Join(", ", validation.Result.Detail.Select(d => d.Msg)), Success = false };
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                    return new ImageResponse { ErrorMsg = ex.Message, Success = false };
                }

                return new ImageResponse();
            }
            else
            {
                return new ImageResponse { ErrorMsg = "Track playoad or item payload object not valid", Success = false };
            }
        }

        public async Task<VideoResponse> GetVideo(object trackPayload, object itemsPayload, string folderToSaveVideo)
        {
            var flux3 = CreateFlux3VideoPlugin();
            return await flux3.GetVideo(trackPayload, itemsPayload, folderToSaveVideo);
        }

        private BflFlux3VideoPlugin CreateFlux3VideoPlugin()
        {
            var flux3 = new BflFlux3VideoPlugin { CurrentTrackType = IPluginBase.TrackType.Video };
            flux3.Initialize(_connectionSettings).GetAwaiter().GetResult();
            flux3.SetCancallationToken(cancelToken);
            flux3.SetSaveAndRefreshCallback(saveCallback);
            flux3.SetShowCostAction(costAction);
            flux3.SetTextProgressCallback(progressAction);
            return flux3;
        }
        private async Task<ImageResponse> PollImage(string pollingUrl)
        {
            try
            {
                ResultResponse resp = null;
                while (resp == null ||
                       resp.Status == StatusResponse.Pending ||
                       resp.Status == StatusResponse.Reasoning ||
                       resp.Status == StatusResponse.Generating)
                {
                    if (cancelToken.IsCancellationRequested)
                    {
                        return new ImageResponse() { Success = false, ErrorMsg = "Cancelled by user" };
                    }

                    if (cancelToken.IsCancellationRequested)
                    {
                        return new ImageResponse() { Success = false, ErrorMsg = "Cancelled by user" };
                    }

                    try
                    {
                        using var fetchImgClient = new HttpClient() { Timeout = TimeSpan.FromMinutes(10), BaseAddress = new Uri(pollingUrl) };
                        fetchImgClient.DefaultRequestHeaders.Add("x-key", _connectionSettings.AccessToken);
                        fetchImgClient.DefaultRequestHeaders.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));

                        var rawRes = await fetchImgClient.GetAsync("");

                        var stringResp = await rawRes.Content.ReadAsStringAsync();

                        resp = JsonHelper.DeserializeString<ResultResponse>(stringResp);

                        if (resp.Status is StatusResponse.Request_Moderated or StatusResponse.Content_Moderated)
                        {
                            var status = resp.Status == StatusResponse.Request_Moderated ? "Request Moderated" : "Content Moderated";
                            progressAction?.Invoke(status);
                            return new ImageResponse { Success = false, ErrorMsg = FormatModerationError(resp, status) };
                        }

                        progressAction?.Invoke(resp.Status.ToString());

                        if (resp.Status == StatusResponse.Ready)
                        {
                            var url = resp.Result.AdditionalProperties["sample"].ToString(); // This is naughty

                            try
                            {
                                using var client = new HttpClient() { Timeout = TimeSpan.FromMinutes(10), BaseAddress = new Uri(url as string) };

                                var response = await client.GetByteArrayAsync("");
                                var fileFormat = (url as string).Contains(".png") ? "png" : "jpg";
                                var imageBase64 = Convert.ToBase64String(response);
                                return new ImageResponse { Success = true, ImageFormat = fileFormat, Image = imageBase64 };
                            }
                            catch (Exception)
                            {
                                return new ImageResponse { ErrorMsg = "Downloading image failed, please try again", Success = false };
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(ex);
                    }

                    if (resp == null)
                    {
                        await Task.Delay(5000, cancelToken);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                return new ImageResponse() { Success = false, ErrorMsg = ex.Message };
            }

            return new ImageResponse { Success = false, ErrorMsg = "Unknown error" };
        }

        private static string FormatModerationError(ResultResponse response, string status)
        {
            if (response.AdditionalProperties.TryGetValue("details", out var details) &&
                details is JsonObject detailObject &&
                detailObject["Moderation Reasons"] is JsonArray reasons)
            {
                var messages = reasons.OfType<JsonValue>()
                    .Select(reason => reason.TryGetValue<string>(out var message) ? message : null)
                    .Where(message => !string.IsNullOrWhiteSpace(message));
                var reasonText = string.Join(", ", messages);
                if (reasonText.Length > 0)
                {
                    return $"{status}: {reasonText}";
                }
            }

            return status;
        }

        public async Task<string> Initialize(object settings)
        {
            if (JsonHelper.DeepCopy<ConnectionSettings>(settings) is ConnectionSettings s)
            {
                imgClient = null;
                httpClient = null;
                _connectionSettings = s;
                BflGenerationConcurrency.Configure(s.ConcurrencyLimit);
                _isInitialized = !string.IsNullOrEmpty(s.AccessToken);
                return "";
            }
            else
            {
                return "Connection settings object not valid";
            }
        }

        public void CloseConnection()
        {
        }

        public async Task<string[]> SelectionOptionsForProperty(string propertyName)
        {
            if (_connectionSettings == null)
            {
                return Array.Empty<string>();
            }

            if (propertyName == nameof(FluxKontextProInputs.Output_format))
            {
                return ["png", "jpeg"];
            }

            return Array.Empty<string>();
        }

        public object CopyPayloadForImageTrack(object obj)
        {
            if (JsonHelper.DeepCopy<TrackPayload>(obj) is TrackPayload set)
            {
                return set;
            }
            return DefaultPayloadForImageTrack();
        }

        public object CopyPayloadForImageItem(object obj)
        {
            if (JsonHelper.DeepCopy<ItemPayload>(obj) is ItemPayload set)
            {
                return set;
            }
            return DefaultPayloadForImageItem();
        }

        public object DeserializePayload(string fileName)
        {
            return CurrentTrackType == IPluginBase.TrackType.Video
                ? JsonHelper.Deserialize<VideoTrackPayload>(fileName)
                : JsonHelper.Deserialize<TrackPayload>(fileName);
        }

        public IPluginBase CreateNewInstance()
        {
            return new BflTxtToImgPlugin();
        }

        public object ItemPayloadFromLyrics(string lyric)
        {
            return CurrentTrackType == IPluginBase.TrackType.Video
                ? new VideoItemPayload() { Prompt = lyric }
                : new ItemPayload() { Prompt = lyric };
        }

        public async Task<string> TestInitialization()
        {
            try
            {
                return ""; // TODO: jaa. oisko joku ping
                /*var res = await _wrapper.PingConnection(_connectionSettings);

                if(res)
                {
                    return "";
                }
                else
                {
                    return "Initialization failed";
                }*/
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public (bool payloadOk, string reasonIfNot) ValidateImagePayload(object payload)
        {
            if (string.IsNullOrEmpty(_connectionSettings.AccessToken))
            {
                return (false, "Auth token missing");
            }

            return (true, "");
        }

        public (bool payloadOk, string reasonIfNot) ValidatePayloads(object trackPaylod, object itemPayload)
        {
            if (CurrentTrackType == IPluginBase.TrackType.Video)
            {
                return CreateFlux3VideoPlugin().ValidatePayloads(trackPaylod, itemPayload);
            }
            if (string.IsNullOrEmpty(_connectionSettings.AccessToken))
            {
                return (false, "Auth token missing");
            }

            if (trackPaylod is not TrackPayload tp || itemPayload is not ItemPayload ip)
            {
                return (false, "Track playoad or item payload object not valid");
            }

            if (tp.Mode == TrackPayload.ModeOutpaint)
            {
                if (tp.OutpaintSettings.Width < 64 || tp.OutpaintSettings.Height < 64)
                {
                    return (false, "Width and height must be at least 64");
                }

                var inputImages = GetInputImagePaths(tp, ip);
                if (inputImages.Count == 0)
                {
                    return (false, "Input image missing");
                }

                if (inputImages.Count > 1)
                {
                    return (false, "Outpaint supports a single input image");
                }

                return (true, "");
            }

            if (tp.Mode == TrackPayload.ModeFlux31)
            {
                var settings = tp.Flux31Settings;
                var width = settings.Width;
                var height = settings.Height;
                if ((width != 0 || height != 0) &&
                    (width < 177 || height < 177 || (long)width * height < 250000 ||
                     (long)width * height > 16820000 || Math.Max(width, height) > 8L * Math.Min(width, height)))
                {
                    return (false, "Invalid FLUX.3.1 dimensions");
                }
                return string.IsNullOrWhiteSpace($"{ip.Prompt} {settings.Prompt}")
                    ? (false, "Prompt missing") : (true, "");
            }

            var prompt = tp.Mode == TrackPayload.ModeFlux3
                ? $"{ip.Prompt} {tp.Flux3Settings.Prompt}".Trim()
                : $"{ip.Prompt} {tp.SettingsNew.Prompt}".Trim();

            if (string.IsNullOrEmpty(prompt))
            {
                return (false, "Prompt missing");
            }

            return (true, "");
        }

        private CancellationToken cancelToken;

        public void SetCancallationToken(CancellationToken cancellationToken)
        {
            cancelToken = cancellationToken;
        }

        private Action<bool> saveCallback;

        public void SetSaveAndRefreshCallback(Action<bool> saveAndRefreshCallback)
        {
            saveCallback = saveAndRefreshCallback;
        }

        public object ObjectToItemPayload(JsonObject obj)
        {
            return CurrentTrackType == IPluginBase.TrackType.Video
                ? JsonHelper.ToExactType<VideoItemPayload>(obj)
                : JsonHelper.ToExactType<ItemPayload>(obj);
        }

        public object ObjectToTrackPayload(JsonObject obj)
        {
            return CurrentTrackType == IPluginBase.TrackType.Video
                ? JsonHelper.ToExactType<VideoTrackPayload>(obj)
                : JsonHelper.ToExactType<TrackPayload>(obj);
        }

        public object ObjectToGeneralSettings(JsonObject obj)
        {
            return JsonHelper.ToExactType<ConnectionSettings>(obj);
        }

        public object ItemPayloadFromImageSource(string imgSource)
        {
            return CurrentTrackType == IPluginBase.TrackType.Video
                ? new VideoItemPayload() { InputImage = imgSource }
                : new ItemPayload() { InputImage = imgSource };
        }

        public string TextualRepresentation(object itemPayload)
        {
            if (itemPayload is ItemPayload ip)
            {
                return ip.Prompt;
            }
            if (itemPayload is VideoItemPayload videoItem)
            {
                return videoItem.Prompt;
            }
            return "";
        }

        public object DefaultPayloadForTrack()
        {
            switch (CurrentTrackType)
            {
                case IPluginBase.TrackType.Image:
                    return DefaultPayloadForImageTrack();

                case IPluginBase.TrackType.Video:
                    return DefaultPayloadForVideoTrack();

                default:
                    break;
            }
            throw new NotImplementedException();
        }

        public object DefaultPayloadForItem()
        {
            switch (CurrentTrackType)
            {
                case IPluginBase.TrackType.Image:
                    return DefaultPayloadForImageItem();

                case IPluginBase.TrackType.Video:
                    return DefaultPayloadForVideoItem();

                default:
                    break;
            }
            throw new NotImplementedException();
        }

        public object CopyPayloadForTrack(object obj)
        {
            switch (CurrentTrackType)
            {
                case IPluginBase.TrackType.Image:
                    return CopyPayloadForImageTrack(obj);

                case IPluginBase.TrackType.Video:
                    return JsonHelper.DeepCopy<VideoTrackPayload>(obj);

                default:
                    break;
            }
            throw new NotImplementedException();
        }

        public object CopyPayloadForItem(object obj)
        {
            switch (CurrentTrackType)
            {
                case IPluginBase.TrackType.Image:
                    return CopyPayloadForImageItem(obj);

                case IPluginBase.TrackType.Video:
                    return JsonHelper.DeepCopy<VideoItemPayload>(obj);

                default:
                    break;
            }
            throw new NotImplementedException();
        }

        public (bool payloadOk, string reasonIfNot) ValidatePayload(object payload)
        {
            switch (CurrentTrackType)
            {
                case IPluginBase.TrackType.Image:
                    return ValidateImagePayload(payload);

                case IPluginBase.TrackType.Video:
                    return CreateFlux3VideoPlugin().ValidatePayload(payload);

                case IPluginBase.TrackType.Audio:
                    return (true, "");

                default:
                    break;
            }
            return (true, "");
        }

        public List<string> FilePathsOnPayloads(object trackPayload, object itemPayload)
        {
            if (trackPayload is VideoTrackPayload)
            {
                return CreateFlux3VideoPlugin().FilePathsOnPayloads(trackPayload, itemPayload);
            }

            if (trackPayload is TrackPayload tp && itemPayload is ItemPayload ip)
            {
                return new List<string>() { ip.InputImage, ip.InputImage2, ip.InputImage3, ip.InputImage4, ip.InputImage5, ip.InputImage6, ip.InputImage7, ip.InputImage8 };
            }

            return new List<string>();
        }
        public void ReplaceFilePathsOnPayloads(List<string> originalPath, List<string> newPath, object trackPayload, object itemPayload)
        {
            // No need to do anything
            if (trackPayload is VideoTrackPayload)
            {
                CreateFlux3VideoPlugin().ReplaceFilePathsOnPayloads(originalPath, newPath, trackPayload, itemPayload);
                return;
            }

            if (trackPayload is TrackPayload tp && itemPayload is ItemPayload ip)
            {
                for (int i = 0; i < originalPath.Count; i++)
                {
                    if (originalPath[i] == ip.InputImage)
                    {
                        ip.InputImage = newPath[i];
                    }

                    if (originalPath[i] == ip.InputImage2)
                    {
                        ip.InputImage2 = newPath[i];
                    }

                    if (originalPath[i] == ip.InputImage3)
                    {
                        ip.InputImage3 = newPath[i];
                    }

                    if (originalPath[i] == ip.InputImage4)
                    {
                        ip.InputImage4 = newPath[i];
                    }

                    if (originalPath[i] == ip.InputImage5)
                    {
                        ip.InputImage5 = newPath[i];
                    }

                    if (originalPath[i] == ip.InputImage6)
                    {
                        ip.InputImage6 = newPath[i];
                    }

                    if (originalPath[i] == ip.InputImage7)
                    {
                        ip.InputImage7 = newPath[i];
                    }

                    if (originalPath[i] == ip.InputImage8)
                    {
                        ip.InputImage8 = newPath[i];
                    }
                }
            }
        }

        public void AppendToPayloadFromLyrics(string text, object payload)
        {
            if (payload is ItemPayload ip)
            {
                ip.Prompt = text;
            }
            else if (payload is VideoItemPayload videoItem)
            {
                videoItem.Prompt = text;
            }
        }

        private Action<string> costAction;

        public void SetShowCostAction(Action<string> cost)
        {
            costAction = cost;
        }

        private Action<string> progressAction;

        public void SetTextProgressCallback(Action<string> action)
        {
            progressAction = action;
        }

        private static List<string> GetInputImagePaths(TrackPayload trackPayload, ItemPayload itemPayload)
        {
            return new string[] { trackPayload.InputImage, trackPayload.InputImage2, trackPayload.InputImage3, trackPayload.InputImage4, trackPayload.InputImage5,
                    trackPayload.InputImage6, trackPayload.InputImage7, trackPayload.InputImage8,
                    itemPayload.InputImage, itemPayload.InputImage2, itemPayload.InputImage3, itemPayload.InputImage4, itemPayload.InputImage5,
                    itemPayload.InputImage6, itemPayload.InputImage7, itemPayload.InputImage8 }
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(path => WorkspaceSettings.GetAbsolutePath(path))
                .Where(File.Exists)
                .ToList();
        }

        private static void ApplyFlux2InputImages(Flux2Inputs settings, List<string> inputImages)
        {
            settings.Input_image = null;
            settings.Input_image_2 = null;
            settings.Input_image_3 = null;
            settings.Input_image_4 = null;
            settings.Input_image_5 = null;
            settings.Input_image_6 = null;
            settings.Input_image_7 = null;
            settings.Input_image_8 = null;

            for (int i = 0; i < inputImages.Count && i < 8; i++)
            {
                var b64 = Convert.ToBase64String(File.ReadAllBytes(inputImages[i]));

                switch (i)
                {
                    case 0:
                        settings.Input_image = b64;
                        break;
                    case 1:
                        settings.Input_image_2 = b64;
                        break;
                    case 2:
                        settings.Input_image_3 = b64;
                        break;
                    case 3:
                        settings.Input_image_4 = b64;
                        break;
                    case 4:
                        settings.Input_image_5 = b64;
                        break;
                    case 5:
                        settings.Input_image_6 = b64;
                        break;
                    case 6:
                        settings.Input_image_7 = b64;
                        break;
                    case 7:
                        settings.Input_image_8 = b64;
                        break;
                }
            }
        }

        private async Task<AsyncResponse> SubmitFlux3ImageRequestAsync(Flux3ImageSettings settings, string prompt, List<string> inputImages)
        {
            var payload = new Dictionary<string, object>
            {
                ["prompt"] = prompt,
                ["aspect_ratio"] = settings.AspectRatio,
                ["resolution"] = settings.Resolution,
                ["safety_tolerance"] = settings.SafetyTolerance,
                ["grounding"] = settings.Grounding
            };

            return await SubmitFlux3ImagePayloadAsync("https://api.bfl.ai/v1/flux-3-image", payload, inputImages);
        }

        private async Task<AsyncResponse> SubmitFlux3ImagePayloadAsync(string endpoint, Dictionary<string, object> payload, List<string> inputImages)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));

            if (inputImages.Count > 0)
            {
                payload["images"] = inputImages
                    .Take(10)
                    .Select(path => Convert.ToBase64String(File.ReadAllBytes(path)))
                    .ToArray();
            }

            var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload);
            request.Content = new ByteArrayContent(json);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");

            using var response = await httpClient.SendAsync(request, cancelToken);
            var responseText = await response.Content.ReadAsStringAsync(cancelToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"BFL FLUX.3 image request failed ({(int)response.StatusCode}): {responseText}");
            }

            var result = System.Text.Json.JsonSerializer.Deserialize<AsyncResponse>(responseText);
            if (result == null || string.IsNullOrWhiteSpace(result.Polling_url))
            {
                throw new InvalidOperationException("BFL FLUX.3 image request did not return a polling URL");
            }

            return result;
        }

        private async Task<AsyncResponse> SubmitOutpaintRequestAsync(FluxOutpaintSettings settings, string inputImagePath)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.bfl.ai/v1/flux-tools/outpainting-v1");
            request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));

            var payload = new Dictionary<string, object>
            {
                ["input_image"] = Convert.ToBase64String(File.ReadAllBytes(inputImagePath)),
                ["width"] = settings.Width,
                ["height"] = settings.Height,
                ["output_format"] = settings.OutputFormat
            };

            if (settings.ReferenceOffsetX.HasValue)
            {
                payload["reference_offset_x"] = settings.ReferenceOffsetX.Value;
            }

            if (settings.ReferenceOffsetY.HasValue)
            {
                payload["reference_offset_y"] = settings.ReferenceOffsetY.Value;
            }

            if (settings.AutoCrop)
            {
                payload["auto_crop"] = true;
            }

            var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload);
            request.Content = new ByteArrayContent(json);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");

            using var response = await httpClient.SendAsync(request, cancelToken);
            var responseText = await response.Content.ReadAsStringAsync(cancelToken);

            if (response.StatusCode == System.Net.HttpStatusCode.UnprocessableEntity)
            {
                var validation = System.Text.Json.JsonSerializer.Deserialize<HTTPValidationError>(responseText);
                var validationMessage = validation?.Detail != null
                    ? string.Join(", ", validation.Detail.Select(d => d.Msg))
                    : responseText;
                throw new InvalidOperationException(validationMessage);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"BFL outpaint request failed ({(int)response.StatusCode}): {responseText}");
            }

            var result = System.Text.Json.JsonSerializer.Deserialize<AsyncResponse>(responseText);
            if (result == null)
            {
                throw new InvalidOperationException("BFL outpaint request did not return a valid response");
            }

            return result;
        }

        public void UserDataDeleteRequested()
        {
            if (_connectionSettings != null)
            {
                _connectionSettings.DeleteTokens();
            }
        }
    }

#pragma warning restore CS1998 // Async method lacks 'await' operators and will run synchronously
}
