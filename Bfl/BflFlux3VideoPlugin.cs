using PluginBase;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace BflTxtToImgPlugin
{
    /// <summary>
    /// FLUX 3 Video uses BFL's asynchronous video endpoints. It is kept as a
    /// separate plugin entry because the existing BFL plugin has persisted
    /// image payload types and presets.
    /// </summary>
    public class BflFlux3VideoPlugin
    {
        private const string Flux3VideoEndpoint = "https://api.bfl.ai/v1/flux-3-video";
        private const string FluxVideoEditEndpoint = "https://api.bfl.ai/v1/flux-tools/video-edit-v1";
        private const long MaxVideoEditBytes = 50L * 1024L * 1024L;

        private ConnectionSettings connectionSettings = new();
        private CancellationToken cancellationToken;
        private Action<bool> saveAndRefreshCallback;
        private Action<string> showCostAction;
        private Action<string> progressCallback;

        public IPluginBase.TrackType CurrentTrackType { get; set; }

        public object DefaultPayloadForVideoItem() => new VideoItemPayload();
        public object DefaultPayloadForVideoTrack() => new VideoTrackPayload();

        public async Task<VideoResponse> GetVideo(object trackPayload, object itemsPayload, string folderToSaveVideo)
        {
            if (string.IsNullOrWhiteSpace(connectionSettings.AccessToken))
            {
                return new VideoResponse { Success = false, ErrorMsg = "Auth token missing" };
            }

            if (trackPayload is not VideoTrackPayload track || itemsPayload is not VideoItemPayload item)
            {
                return new VideoResponse { Success = false, ErrorMsg = "Track payload or item payload object not valid" };
            }

            try
            {
                using var generationSlot = await BflGenerationConcurrency.AcquireAsync(
                    cancellationToken, () => progressCallback?.Invoke("Waiting for available BFL generation slot"));

                var shouldResumeLegacyPolling = string.IsNullOrWhiteSpace(item.SubmittedMode) &&
                    track.Mode != VideoTrackPayload.ModeDraftEnhance &&
                    track.Mode != VideoTrackPayload.ModeVideoEdit;
                var shouldResumePolling = !string.IsNullOrWhiteSpace(item.PollingUrl) &&
                    (item.SubmittedMode == track.Mode || shouldResumeLegacyPolling);
                if (shouldResumePolling)
                {
                    return await PollVideoAsync(item.PollingUrl, folderToSaveVideo, item);
                }

                // Switching modes must create a new task, not re-poll a task from the previous mode.
                item.PollingUrl = "";
                var request = CreateRequest(track, item);
                var endpoint = track.Mode == VideoTrackPayload.ModeVideoEdit ? FluxVideoEditEndpoint : Flux3VideoEndpoint;
                var submitted = await SubmitVideoAsync(request, endpoint);
                item.PollingUrl = submitted.PollingUrl;
                item.SubmittedMode = track.Mode;
                saveAndRefreshCallback?.Invoke(true);

                if (submitted.Cost is > 0)
                {
                    showCostAction?.Invoke((submitted.Cost.Value / 100).ToString("0.00") + "€");
                }

                return await PollVideoAsync(submitted.PollingUrl, folderToSaveVideo, item);
            }
            catch (OperationCanceledException)
            {
                return new VideoResponse { Success = false, ErrorMsg = "Cancelled by user" };
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                return new VideoResponse { Success = false, ErrorMsg = ex.Message };
            }
        }

        private static Dictionary<string, object> CreateRequest(VideoTrackPayload track, VideoItemPayload item)
        {
            var prompt = $"{item.Prompt} {track.Prompt}".Trim();
            if (track.Mode == VideoTrackPayload.ModeDraftEnhance)
            {
                return new Dictionary<string, object>
                {
                    ["mode"] = "draft_enhance",
                    ["draft_cache"] = Convert.ToBase64String(File.ReadAllBytes(GetExistingPath(item.DraftCache))),
                };
            }

            if (string.IsNullOrWhiteSpace(prompt))
            {
                throw new InvalidOperationException("Prompt missing");
            }

            if (track.Mode == VideoTrackPayload.ModeVideoEdit)
            {
                if (prompt.Length > 4096)
                {
                    throw new InvalidOperationException("FLUX Video Edit prompt must be 4096 characters or fewer");
                }

                var videoPath = GetVideoEditPath(item.InputVideo);
                return new Dictionary<string, object>
                {
                    ["video"] = Convert.ToBase64String(File.ReadAllBytes(videoPath)),
                    ["prompt"] = prompt,
                    ["safety_tolerance"] = track.SafetyTolerance,
                };
            }

            var request = new Dictionary<string, object>
            {
                ["prompt"] = prompt,
                ["aspect_ratio"] = track.AspectRatio,
                ["duration"] = item.Duration == "auto" ? "auto" : int.Parse(item.Duration),
                ["resolution"] = track.Resolution,
                ["version"] = track.Version,
                ["generate_audio"] = track.GenerateAudio,
                ["safety_tolerance"] = track.SafetyTolerance,
                ["draft"] = track.Draft,
            };

            switch (track.Mode)
            {
                case VideoTrackPayload.ModeTextToVideo:
                    request["mode"] = "t2v";
                    break;

                case VideoTrackPayload.ModeImageToVideo:
                    var keyframes = GetImageKeyframes(item);
                    ValidateImageKeyframes(keyframes, item.Duration);
                    request["mode"] = "i2v";
                    // BFL accepts plain image strings (automatic placement) or [seconds, image]
                    // pairs (exact placement). Preserve the old all-string payload by default.
                    request["keyframes"] = keyframes.Select(frame =>
                    {
                        var image = Convert.ToBase64String(File.ReadAllBytes(frame.Path));
                        return frame.Seconds == -1 ? (object)image : new object[] { frame.Seconds, image };
                    }).ToArray();
                    break;

                case VideoTrackPayload.ModeVideoContinuation:
                    request["mode"] = "v2v";
                    request["start_video"] = Convert.ToBase64String(File.ReadAllBytes(GetExistingPath(item.InputVideo)));
                    break;

                default:
                    throw new InvalidOperationException("Unsupported FLUX 3 video mode");
            }

            return request;
        }

        private async Task<Flux3SubmitResponse> SubmitVideoAsync(Dictionary<string, object> request, string endpoint)
        {
            using var client = CreateAuthorizedClient();
            using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(request))
            };
            message.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");

            using var response = await client.SendAsync(message, cancellationToken);
            var responseText = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var summary = $"BFL video request failed ({(int)response.StatusCode})";
                throw new InvalidOperationException(FormatApiError(summary, responseText));
            }

            var result = JsonSerializer.Deserialize<Flux3SubmitResponse>(responseText);
            if (result == null || string.IsNullOrWhiteSpace(result.PollingUrl))
            {
                throw new InvalidOperationException("BFL video request did not return a polling URL");
            }

            return result;
        }

        private async Task<VideoResponse> PollVideoAsync(string pollingUrl, string folderToSaveVideo, VideoItemPayload item)
        {
            using var client = CreateAuthorizedClient();

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var response = await client.GetAsync(pollingUrl, cancellationToken);
                var responseText = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    var summary = $"BFL polling failed ({(int)response.StatusCode})";
                    return new VideoResponse { Success = false, ErrorMsg = FormatApiError(summary, responseText) };
                }

                using var document = JsonDocument.Parse(responseText);
                var root = document.RootElement;
                var status = root.TryGetProperty("status", out var statusElement) ? statusElement.GetString() : null;
                progressCallback?.Invoke(FormatProgress(status, root));

                if (string.Equals(status, "Ready", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryGetVideoUrl(root, out var videoUrl))
                    {
                        return new VideoResponse { Success = false, ErrorMsg = "BFL video result did not include a video URL" };
                    }

                    Directory.CreateDirectory(folderToSaveVideo);
                    using var downloadClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
                    var target = Path.Combine(folderToSaveVideo, $"{Guid.NewGuid()}.mp4");
                    await File.WriteAllBytesAsync(target, await downloadClient.GetByteArrayAsync(videoUrl, cancellationToken), cancellationToken);

                    if (TryGetResultUrl(root, "draft_cache", out var draftCacheUrl))
                    {
                        var cacheFile = Path.Combine(folderToSaveVideo, $"{Guid.NewGuid()}.bin");
                        await File.WriteAllBytesAsync(cacheFile, await downloadClient.GetByteArrayAsync(draftCacheUrl, cancellationToken), cancellationToken);
                        item.DraftCache = cacheFile;
                        saveAndRefreshCallback?.Invoke(true);
                    }

                    return new VideoResponse { Success = true, VideoFile = target, Fps = 24 };
                }

                if (status is "Error" or "Failed" or "Task not found" or "Request Moderated" or "Content Moderated")
                {
                    return new VideoResponse { Success = false, ErrorMsg = FormatApiError(status, root) };
                }

                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
        }

        private HttpClient CreateAuthorizedClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.Add("x-key", connectionSettings.AccessToken);
            client.DefaultRequestHeaders.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));
            return client;
        }

        private static bool TryGetVideoUrl(JsonElement root, out string videoUrl)
        {
            foreach (var propertyName in new[] { "sample", "video", "url" })
            {
                if (TryGetResultUrl(root, propertyName, out videoUrl))
                {
                    return true;
                }
            }

            videoUrl = null;
            return false;
        }

        private static bool TryGetResultUrl(JsonElement root, string propertyName, out string url)
        {
            url = null;
            if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object ||
                !result.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            url = value.GetString();
            return !string.IsNullOrWhiteSpace(url);
        }

        private static string FormatProgress(string status, JsonElement root)
        {
            if (root.TryGetProperty("progress", out var progress) && progress.ValueKind == JsonValueKind.Number && progress.TryGetDouble(out var value))
            {
                return $"{status} ({value:P0})";
            }
            return status ?? "Polling";
        }

        private static string FormatApiError(string summary, string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                return FormatApiError(summary, document.RootElement);
            }
            catch (JsonException)
            {
                return summary;
            }
        }

        private static string FormatApiError(string summary, JsonElement root)
        {
            const int maxDetailLength = 500;
            var detail = ReadApiError(root);
            if (string.IsNullOrEmpty(detail))
            {
                return summary;
            }

            if (detail.Length > maxDetailLength)
            {
                detail = detail[..maxDetailLength].TrimEnd() + "…";
            }

            return $"{summary}: {detail}";
        }

        private static string ReadApiError(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ReadErrorMessages(root);
            }

            if (root.TryGetProperty("detail", out var detail) &&
                ReadErrorMessages(detail) is { Length: > 0 } detailText)
            {
                return detailText;
            }

            if (root.TryGetProperty("details", out var details) &&
                details.ValueKind == JsonValueKind.Object &&
                details.TryGetProperty("Moderation Reasons", out var reasons) &&
                ReadErrorMessages(reasons) is { Length: > 0 } reasonText)
            {
                return reasonText;
            }

            return ReadErrorMessage(root);
        }

        private static string ReadErrorMessages(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Array)
            {
                return ReadErrorMessage(value);
            }

            return string.Join(" | ", value.EnumerateArray()
                .Select(ReadErrorMessage)
                .Where(message => !string.IsNullOrEmpty(message))
                .Distinct()
                .Take(3));
        }

        private static string ReadErrorMessage(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "msg", "message" })
                {
                    if (value.TryGetProperty(name, out var message) &&
                        message.ValueKind == JsonValueKind.String &&
                        message.GetString().Trim() is { Length: > 0 } text)
                    {
                        return text;
                    }
                }
            }

            return value.ValueKind == JsonValueKind.String ? value.GetString().Trim() : null;
        }

        private static List<(string Path, double Seconds)> GetImageKeyframes(VideoItemPayload item)
        {
            // Keep times paired with their original image slots, even when some slots are empty.
            var images = new (string Path, double Seconds)[]
            {
                (item.InputImage, item.InputImageSeconds),
                (item.InputImage2, item.InputImage2Seconds),
                (item.InputImage3, item.InputImage3Seconds),
                (item.InputImage4, item.InputImage4Seconds),
                (item.InputImage5, item.InputImage5Seconds),
                (item.InputImage6, item.InputImage6Seconds),
                (item.InputImage7, item.InputImage7Seconds),
                (item.InputImage8, item.InputImage8Seconds),
                (item.InputImage9, item.InputImage9Seconds),
                (item.InputImage10, item.InputImage10Seconds),
            };

            return images.Where(image => !string.IsNullOrWhiteSpace(image.Path))
                .Select(image => (GetExistingPath(image.Path), image.Seconds))
                .ToList();
        }

        private static void ValidateImageKeyframes(List<(string Path, double Seconds)> keyframes, string duration)
        {
            if (keyframes.Count == 0)
            {
                throw new InvalidOperationException("At least one input image is required for Image to Video");
            }

            var lastPinnedTime = -1d;
            var explicitDuration = duration == "auto" ? (int?)null : int.Parse(duration);
            foreach (var frame in keyframes)
            {
                if (!double.IsFinite(frame.Seconds) ||
                    (frame.Seconds != -1 && (frame.Seconds < 0 || frame.Seconds > 20)))
                {
                    throw new InvalidOperationException("Keyframe times must be -1 (automatic) or between 0 and 20 seconds");
                }

                if (frame.Seconds == -1)
                {
                    continue;
                }

                if (frame.Seconds <= lastPinnedTime)
                {
                    throw new InvalidOperationException("Explicit keyframe times must be strictly increasing in image order");
                }

                if (explicitDuration.HasValue && frame.Seconds > explicitDuration.Value)
                {
                    throw new InvalidOperationException($"Keyframe at {frame.Seconds} seconds exceeds video duration of {explicitDuration.Value} seconds");
                }

                lastPinnedTime = frame.Seconds;
            }

            if (keyframes.Count >= 3 && keyframes.All(frame => frame.Seconds == -1) && !explicitDuration.HasValue)
            {
                throw new InvalidOperationException("Choose a specific video duration when using three or more automatically spaced keyframes");
            }
        }

        private static string GetVideoEditPath(string path)
        {
            var absolutePath = GetExistingPath(path);
            if (!string.Equals(Path.GetExtension(absolutePath), ".mp4", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("FLUX Video Edit requires an MP4 input when uploading a local file");
            }

            if (new FileInfo(absolutePath).Length > MaxVideoEditBytes)
            {
                throw new InvalidOperationException("FLUX Video Edit input must be 50 MiB or smaller");
            }

            return absolutePath;
        }

        private static string GetExistingPath(string path)
        {
            var absolutePath = WorkspaceSettings.GetAbsolutePath(path);
            if (string.IsNullOrWhiteSpace(absolutePath) || !File.Exists(absolutePath))
            {
                throw new FileNotFoundException("Input file missing", path);
            }
            return absolutePath;
        }

        public async Task<string> Initialize(object settings)
        {
            if (JsonHelper.DeepCopy<ConnectionSettings>(settings) is not ConnectionSettings parsed)
            {
                return "Connection settings object not valid";
            }

            connectionSettings = parsed;
            BflGenerationConcurrency.Configure(parsed.ConcurrencyLimit);
            return "";
        }

        public void CloseConnection() { }
        public Task<string[]> SelectionOptionsForProperty(string propertyName) => Task.FromResult(Array.Empty<string>());
        public object DeserializePayload(string fileName) => JsonHelper.Deserialize<VideoTrackPayload>(fileName);
        public object ObjectToItemPayload(JsonObject obj) => JsonHelper.ToExactType<VideoItemPayload>(obj);
        public object ObjectToTrackPayload(JsonObject obj) => JsonHelper.ToExactType<VideoTrackPayload>(obj);
        public object ObjectToGeneralSettings(JsonObject obj) => JsonHelper.ToExactType<ConnectionSettings>(obj);
        public string TextualRepresentation(object itemPayload) => itemPayload is VideoItemPayload item ? item.Prompt : "";
        public object DefaultPayloadForTrack() => CurrentTrackType == IPluginBase.TrackType.Video ? DefaultPayloadForVideoTrack() : throw new NotImplementedException();
        public object DefaultPayloadForItem() => CurrentTrackType == IPluginBase.TrackType.Video ? DefaultPayloadForVideoItem() : throw new NotImplementedException();
        public object CopyPayloadForTrack(object obj) => CurrentTrackType == IPluginBase.TrackType.Video ? JsonHelper.DeepCopy<VideoTrackPayload>(obj) : throw new NotImplementedException();
        public object CopyPayloadForItem(object obj) => CurrentTrackType == IPluginBase.TrackType.Video ? JsonHelper.DeepCopy<VideoItemPayload>(obj) : throw new NotImplementedException();
        public object ItemPayloadFromLyrics(string lyric) => CurrentTrackType == IPluginBase.TrackType.Video ? new VideoItemPayload { Prompt = lyric } : null;
        public object ItemPayloadFromImageSource(string imageSource) => CurrentTrackType == IPluginBase.TrackType.Video ? new VideoItemPayload { InputImage = imageSource } : null;
        public void AppendToPayloadFromLyrics(string text, object payload) { if (payload is VideoItemPayload item) item.Prompt = text; }
        public Task<string> TestInitialization() => Task.FromResult("");
        public void SetCancallationToken(CancellationToken token) => cancellationToken = token;
        public void SetSaveAndRefreshCallback(Action<bool> callback) => saveAndRefreshCallback = callback;
        public void SetShowCostAction(Action<string> action) => showCostAction = action;
        public void SetTextProgressCallback(Action<string> action) => progressCallback = action;

        public (bool payloadOk, string reasonIfNot) ValidatePayload(object payload)
        {
            return string.IsNullOrWhiteSpace(connectionSettings.AccessToken) ? (false, "Auth token missing") : (true, "");
        }

        public (bool payloadOk, string reasonIfNot) ValidatePayloads(object trackPayload, object itemPayload)
        {
            if (ValidatePayload(itemPayload) is var auth && !auth.payloadOk)
            {
                return auth;
            }
            if (trackPayload is not VideoTrackPayload track || itemPayload is not VideoItemPayload item)
            {
                return (false, "Track payload or item payload object not valid");
            }

            var prompt = $"{track.Prompt} {item.Prompt}".Trim();
            if (track.Mode != VideoTrackPayload.ModeDraftEnhance && string.IsNullOrWhiteSpace(prompt))
            {
                return (false, "Prompt missing");
            }

            if (track.Mode == VideoTrackPayload.ModeVideoEdit && prompt.Length > 4096)
            {
                return (false, "FLUX Video Edit prompt must be 4096 characters or fewer");
            }

            try
            {
                if (track.Mode == VideoTrackPayload.ModeDraftEnhance)
                {
                    GetExistingPath(item.DraftCache);
                }

                if (track.Mode == VideoTrackPayload.ModeImageToVideo)
                {
                    ValidateImageKeyframes(GetImageKeyframes(item), item.Duration);
                }

                if (track.Mode == VideoTrackPayload.ModeVideoContinuation)
                {
                    GetExistingPath(item.InputVideo);
                }

                if (track.Mode == VideoTrackPayload.ModeVideoEdit)
                {
                    GetVideoEditPath(item.InputVideo);
                }
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
            return (true, "");
        }

        public List<string> FilePathsOnPayloads(object trackPayload, object itemPayload)
        {
            if (itemPayload is not VideoItemPayload item) return new();
            return new[] { item.InputImage, item.InputImage2, item.InputImage3, item.InputImage4, item.InputImage5, item.InputImage6, item.InputImage7, item.InputImage8, item.InputImage9, item.InputImage10, item.InputVideo, item.DraftCache }
                .Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
        }

        public void ReplaceFilePathsOnPayloads(List<string> originalPaths, List<string> newPaths, object trackPayload, object itemPayload)
        {
            if (itemPayload is not VideoItemPayload item) return;
            var paths = new[] { item.InputImage, item.InputImage2, item.InputImage3, item.InputImage4, item.InputImage5, item.InputImage6, item.InputImage7, item.InputImage8, item.InputImage9, item.InputImage10, item.InputVideo, item.DraftCache };
            for (var index = 0; index < originalPaths.Count && index < newPaths.Count; index++)
            {
                for (var pathIndex = 0; pathIndex < paths.Length; pathIndex++)
                {
                    if (paths[pathIndex] == originalPaths[index]) paths[pathIndex] = newPaths[index];
                }
            }
            item.InputImage = paths[0]; item.InputImage2 = paths[1]; item.InputImage3 = paths[2]; item.InputImage4 = paths[3]; item.InputImage5 = paths[4];
            item.InputImage6 = paths[5]; item.InputImage7 = paths[6]; item.InputImage8 = paths[7]; item.InputImage9 = paths[8]; item.InputImage10 = paths[9]; item.InputVideo = paths[10]; item.DraftCache = paths[11];
        }

        public void UserDataDeleteRequested() => connectionSettings?.DeleteTokens();

        private sealed class Flux3SubmitResponse
        {
            [JsonPropertyName("polling_url")] public string PollingUrl { get; set; }
            [JsonPropertyName("cost")] public double? Cost { get; set; }
        }
    }
}
