using PluginBase;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace MinimaxPlugin.Audio
{
#pragma warning disable CS1998 // Async method lacks 'await' operators and will run synchronously

    public class MinimaxAudioPlugin : IAudioPlugin, ISaveConnectionSettings, ISaveAndRefresh, IValidateBothPayloads, IDisposable
    {
        public const string PluginName = "MinimaxAudioBuildIn";
        public string UniqueName { get => PluginName; }
        public string DisplayName { get => "Minimax (TTS & Music)"; }

        public object GeneralDefaultSettings => new ConnectionSettings();

        private const string DiscontinuedMusicError = "MiniMax discontinued free Music API models on August 20, 2026. Paid music models require existing Music API access. New users can use https://www.minimax.io/audio.";

        private bool _isInitialized;

        public bool IsInitialized => _isInitialized;

        public string SettingsHelpText => "Hosted by Minimax. You need your authorization token. Music generation and cover require existing paid Music API access from before August 20, 2026. Free music endpoints have been discontinued. New users can use MiniMax Audio.";

        public bool AsynchronousGeneration { get; } = true;

        public string[] SettingsLinks => new[] { "https://www.minimax.io/platform/user-center/basic-information/interface-key", "https://www.minimax.io/platform/user-center/basic-information", "https://www.minimax.io/audio" };

        public IPluginBase.TrackType CurrentTrackType { get; set; }

        private ConnectionSettings _connectionSettings = new ConnectionSettings();

        public static int CurrentTasks = 0;

        IDisposable _dis;

        public object DefaultPayloadForVideoItem()
        {
            return new ItemPayload();
        }

        public object DefaultPayloadForVideoTrack()
        {
            return SetInstSubs(new T2ARequest());
        }

        public async Task<AudioResponse> GetAudio(object trackPayload, object itemsPayload, string folderToSaveAudio)
        {
            if (trackPayload is T2ARequest request && MusicRequest.IsDiscontinuedFreeModel(request.Model))
                return new AudioResponse { Success = false, ErrorMsg = DiscontinuedMusicError };

            using var httpClient = new HttpClient() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
            httpClient.DefaultRequestHeaders.Remove("accept");

            // It's best to keep these here: use can change these from item settings
            httpClient.BaseAddress = new Uri(_connectionSettings.Url);
            httpClient.DefaultRequestHeaders.TryAddWithoutValidation("authorization", $"Bearer {_connectionSettings.AccessToken}");
            httpClient.DefaultRequestHeaders.TryAddWithoutValidation("accept", "application/json");
            httpClient.DefaultRequestHeaders.TryAddWithoutValidation("authority", "api.minimaxi.chat");
            httpClient.DefaultRequestHeaders.TryAddWithoutValidation("content-type", "application/json");

            if (trackPayload is T2ARequest tp && itemsPayload is ItemPayload ip && JsonHelper.DeepCopy<ItemPayload>(ip) is ItemPayload newIp)
            {
                tp.Text = ip.Text;
                tp.TimberWeights = [new TimberWeight() { Weight = 1, VoiceId = tp.VoiceSetting.VoiceId }];

                var serialized = "";

                try
                {
                    if (MusicRequest.IsMusicModel(tp.Model))
                    {
                        newIp.MusicReq.Prompt = ip.Prompt;
                        newIp.MusicReq.Model = tp.Model;
                        newIp.MusicReq.AudioSetting = tp.AudioSetting;

                        if(!string.IsNullOrEmpty(newIp.MusicReq.Audio) && File.Exists(newIp.MusicReq.Audio))
                        {
                            newIp.MusicReq.Audio = Convert.ToBase64String(await File.ReadAllBytesAsync(newIp.MusicReq.Audio));
                        }
                        if (tp.Model.Contains("cover", StringComparison.OrdinalIgnoreCase) && newIp.MusicReq.UseCoverPreprocess && string.IsNullOrEmpty(newIp.MusicReq.CoverFeatureId))
                        {
                            var preprocessRequest = new MusicCoverPreprocessRequest();
                            if (Uri.TryCreate(newIp.MusicReq.Audio, UriKind.Absolute, out var audioUri) && !audioUri.IsFile)
                                preprocessRequest.AudioUrl = newIp.MusicReq.Audio;
                            else
                                preprocessRequest.AudioBase64 = newIp.MusicReq.Audio;
                            if (string.IsNullOrEmpty(preprocessRequest.AudioUrl) && string.IsNullOrEmpty(preprocessRequest.AudioBase64))
                                return new AudioResponse { Success = false, ErrorMsg = "A reference audio file or public URL is required for a music cover." };
                            var preBody = new StringContent(JsonHelper.Serialize(preprocessRequest));
                            preBody.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
                            var preResponse = await httpClient.PostAsync("v1/music_cover_preprocess", preBody);
                            var preText = await preResponse.Content.ReadAsStringAsync();
                            var pre = JsonHelper.DeserializeString<MusicCoverPreprocessResponse>(preText);
                            if (!preResponse.IsSuccessStatusCode || pre?.BaseResp?.StatusCode != 0 || string.IsNullOrEmpty(pre?.CoverFeatureId))
                                return new AudioResponse { Success = false, ErrorMsg = $"Cover preprocessing failed: {pre?.BaseResp?.StatusMsg ?? preText}" };
                            newIp.MusicReq.CoverFeatureId = pre.CoverFeatureId;
                            if (string.IsNullOrWhiteSpace(newIp.MusicReq.Lyrics)) newIp.MusicReq.Lyrics = pre.FormattedLyrics;
                            newIp.MusicReq.Audio = null;
                            ip.MusicReq.CoverFeatureId = newIp.MusicReq.CoverFeatureId;
                            if (string.IsNullOrWhiteSpace(ip.MusicReq.Lyrics)) ip.MusicReq.Lyrics = newIp.MusicReq.Lyrics;
                            saveAndRefreshCallback?.Invoke(true);
                        }

                        if (!string.IsNullOrWhiteSpace(newIp.MusicReq.CoverFeatureId)) { newIp.MusicReq.Audio = null; }
                        serialized = JsonHelper.Serialize(newIp.MusicReq);
                    }
                    else
                    {
                        serialized = JsonHelper.Serialize(tp);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex.ToString());
                    return new AudioResponse() { ErrorMsg = $"Error: parsing request, details: {ex.Message}", Success = false };
                }

                var stringContent = new StringContent(serialized);
                stringContent.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");

                var endpoint = "v1/t2a_v2";

                if (MusicRequest.IsMusicModel(tp.Model))
                {
                    endpoint = "v1/music_generation";
                }

                var resp = await httpClient.PostAsync(endpoint, stringContent);
                var respString = await resp.Content.ReadAsStringAsync();
                T2AResponse respSerialized = null;
                try
                {
                    respSerialized = JsonHelper.DeserializeString<T2AResponse>(respString);
                    if (respSerialized != null)
                    {
                        if (respSerialized.BaseResp.StatusCode != 0)
                        {
                            return new AudioResponse() { ErrorMsg = $"Minimax api returned an error: {respSerialized.BaseResp.StatusMsg}", Success = false };
                        }
                        else
                        {
                            var b = Convert.FromHexString(respSerialized.Data.Audio);
                            var fileName = Path.Combine(folderToSaveAudio, $"{respSerialized.TraceId}.{respSerialized.ExtraInfo.AudioFormat}");

                            if (File.Exists(fileName))
                            {
                                File.Delete(fileName);
                            }

                            File.WriteAllBytes(fileName, b);
                            return new AudioResponse() { AudioFormat = respSerialized.ExtraInfo.AudioFormat, AudioFile = fileName, Success = true };
                        }
                    }
                    else
                    {
                        return new AudioResponse() { ErrorMsg = $"Error generating response", Success = false };
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex.ToString());
                    return new AudioResponse() { ErrorMsg = $"Error parsing response, {ex.Message}: {respString}", Success = false };
                }
            }

            return new AudioResponse() { Success = false, ErrorMsg = "Unknown error" };
        }

        public async Task<string> Initialize(object settings)
        {
            if (JsonHelper.DeepCopy<ConnectionSettings>(settings) is ConnectionSettings s)
            {
                _connectionSettings = s;
                _isInitialized = !string.IsNullOrEmpty(s.AccessToken);
                return "";
            }
            else
            {
                return "Connection settings object not valid";
            }
        }

        private async Task RefreshVoiceListAsync()
        {
            if (_connectionSettings != null && !string.IsNullOrEmpty(_connectionSettings.AccessToken))
            {
                using var httpClient = new HttpClient();
                httpClient.DefaultRequestHeaders.Remove("accept");

                // It's best to keep these here: use can change these from item settings
                httpClient.BaseAddress = new Uri(_connectionSettings.Url);
                httpClient.DefaultRequestHeaders.TryAddWithoutValidation("authorization", $"Bearer {_connectionSettings.AccessToken}");
                httpClient.DefaultRequestHeaders.TryAddWithoutValidation("accept", "application/json");
                httpClient.DefaultRequestHeaders.TryAddWithoutValidation("authority", "api.minimaxi.chat");
                httpClient.DefaultRequestHeaders.TryAddWithoutValidation("content-type", "application/json");

                var stringContent = new StringContent("{\r\n    \"voice_type\":\"system\"\r\n}");
                stringContent.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");

                try
                {
                    var resp = await httpClient.PostAsync("v1/get_voice", stringContent);
                    var respString = await resp.Content.ReadAsStringAsync();

                    var respSerialized = JsonHelper.DeserializeString<VoiceListResponse>(respString);
                    _connectionSettings.SpeechVoices = [.. respSerialized.SystemVoice.Where(s => !s.VoiceId
                        .Contains("russia", StringComparison.InvariantCultureIgnoreCase)).Select(s => s.VoiceId).Order()];
                    saveConnectionSettings.Invoke(_connectionSettings);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
            }
        }

        public void CloseConnection()
        {
        }

        private static bool _voiceListUpdating = false;

        public async Task<string[]> SelectionOptionsForProperty(string propertyName)
        {
            if (_connectionSettings == null)
            {
                return Array.Empty<string>();
            }

            if (propertyName == nameof(VoiceSetting.VoiceId))
            {
                // TODO: Use voice api

                while (_voiceListUpdating)
                {
                    await Task.Delay(200);
                }

                if (_connectionSettings.SpeechVoices.Count > 0)
                {
                    return _connectionSettings.SpeechVoices.ToArray();
                }

                try
                {
                    _voiceListUpdating = true;
                    await RefreshVoiceListAsync();
                }
                catch (Exception)
                {
                }
                finally
                {
                    _voiceListUpdating = false;
                }

                return _connectionSettings.SpeechVoices.ToArray();
            }

            if (propertyName == nameof(T2ARequest.LanguageBoost))
            {
                return ["auto", "English", "Chinese", "Chinese,Yue", "Arabic", "Spanish", "French", "Portuguese", "German", "Turkish", "Dutch", "Ukrainian", "Vietnamese",
                    "Indonesian", "Japanese", "Italian", "Korean", "Thai", "Polish", "Romanian", "Greek", "Czech", "Finnish", "Hindi"];
            }

            return Array.Empty<string>();
        }

        public object DeserializePayload(string fileName)
        {
            return SetInstSubs(JsonHelper.Deserialize<T2ARequest>(fileName));
        }

        public IPluginBase CreateNewInstance()
        {
            return new MinimaxAudioPlugin();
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

        public object ItemPayloadFromLyrics(string text)
        {
            if (CurrentTrackType == IPluginBase.TrackType.Audio)
            {
                return null; // Not supported, should we somehow differentiate the iporting stuff between video, image and audio?
            }
            if (CurrentTrackType == IPluginBase.TrackType.Video)
            {
                return new ItemPayload() { Text = text };
            }
            else
            {
                return new ImageItemPayload() { Prompt = text };
            }
        }

        public object ObjectToItemPayload(JsonObject obj)
        {
            return JsonHelper.ToExactType<ItemPayload>(obj);
        }

        public object ObjectToTrackPayload(JsonObject obj)
        {
            return SetInstSubs(JsonHelper.ToExactType<T2ARequest>(obj) as T2ARequest);
        }

        public object ObjectToGeneralSettings(JsonObject obj)
        {
            return JsonHelper.ToExactType<ConnectionSettings>(obj);
        }

        public string TextualRepresentation(object itemPayload)
        {
            if (itemPayload is ItemPayload ip)
            {
                return ip.Text;
            }
            return "";
        }

        public object DefaultPayloadForTrack()
        {
            return SetInstSubs(new T2ARequest());
        }

        public object DefaultPayloadForItem()
        {
            return new ItemPayload();
        }

        private T2ARequest SetInstSubs(T2ARequest reg)
        {
            _dis = reg.UpdateVoices.Subscribe(_ =>
            {
                RefreshVoiceListAsync().ConfigureAwait(false);
            });
            return reg;
        }

        public object CopyPayloadForTrack(object obj)
        {
            return SetInstSubs(JsonHelper.DeepCopy<T2ARequest>(obj));
        }

        public object CopyPayloadForItem(object obj)
        {
            return JsonHelper.DeepCopy<ItemPayload>(obj);
        }

        public (bool payloadOk, string reasonIfNot) ValidatePayload(object payload)
        {
            if (payload is ItemPayload ip)
            {
                if (string.IsNullOrEmpty(_connectionSettings.AccessToken))
                {
                    return (false, "Auth token empty!!!");
                }
            }

            return (true, "");
        }

        public List<string> FilePathsOnPayloads(object T2ARequest, object itemPayload)
        {
            return itemPayload is ItemPayload ip && !string.IsNullOrWhiteSpace(ip.MusicReq.Audio) ? [ip.MusicReq.Audio] : new List<string>();
        }

        public void ReplaceFilePathsOnPayloads(List<string> originalPath, List<string> newPath, object T2ARequest, object itemPayload)
        {
            if (itemPayload is ItemPayload ip) for (var i = 0; i < originalPath.Count; i++) if (ip.MusicReq.Audio == originalPath[i]) ip.MusicReq.Audio = newPath[i];
        }

        private Action<object> saveConnectionSettings;

        public void SetSaveConnectionSettingsCallback(Action<object> saveConnectionSettings)
        {
            this.saveConnectionSettings = saveConnectionSettings;
        }

        private Action<bool> saveAndRefreshCallback;

        public void SetSaveAndRefreshCallback(Action<bool> saveAndRefreshCallback)
        {
            this.saveAndRefreshCallback = saveAndRefreshCallback;
        }

        public (bool payloadOk, string reasonIfNot) ValidatePayloads(object trackPaylod, object itemPayload)
        {
            if (trackPaylod is T2ARequest tp && itemPayload is ItemPayload ip)
            {
                if (MusicRequest.IsDiscontinuedFreeModel(tp.Model))
                    return (false, DiscontinuedMusicError);

                if (MusicRequest.IsMusicModel(tp.Model))
                {
                    if (!string.IsNullOrEmpty(ip.MusicReq.Lyrics) && ip.MusicReq.Lyrics.Replace("[intro]", "").Replace("[verse]", "").Replace("[chorus]", "").Replace("[bridge]", "").Replace("[outro]", "").Length > 3500)
                    {
                        return (false, "Lyrics too long, max 3500 characters");
                    }

                    if (tp.Model.Contains("cover") && ip.Prompt.Length < 10) return (false, "Cover style prompt must be at least 10 characters.");
                    if (!string.IsNullOrEmpty(ip.MusicReq.CoverFeatureId) && (ip.MusicReq.Lyrics?.Length < 10 || ip.MusicReq.Lyrics.Length > 1000)) return (false, "Advanced cover lyrics must be 10–1000 characters.");
                    if (tp.Model.Contains("cover") && string.IsNullOrWhiteSpace(ip.MusicReq.Audio) && string.IsNullOrWhiteSpace(ip.MusicReq.CoverFeatureId)) return (false, "Cover requires reference audio or a cover feature ID.");
                    if (!string.IsNullOrEmpty(ip.Prompt) && ip.Prompt.Length > 300)
                    {
                        return (false, "Prompt too long, max 300 characters");
                    }
                    return (!string.IsNullOrEmpty(ip.Prompt), "Prompt must be defined");
                }
                else
                {
                    return (!string.IsNullOrEmpty(ip.Text), "Text empty");
                }
            }

            return (true, "");
        }

        public void AppendToPayloadFromLyrics(string text, object payload)
        {
            if (payload is ItemPayload ip)
            {
                ip.Prompt = text;
            }
        }

        public void UserDataDeleteRequested()
        {
            if (_connectionSettings != null)
            {
                _connectionSettings.DeleteTokens();
            }
        }

        public void Dispose()
        {
            _dis?.Dispose();
        }
    }

#pragma warning restore CS1998 // Async method lacks 'await' operators and will run synchronously
}