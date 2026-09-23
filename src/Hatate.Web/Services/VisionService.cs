using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hatate;
using Newtonsoft.Json.Linq;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;
using Options = Hatate.Properties.Settings;

namespace Hatate.Web.Services
{
	/// <summary>
	/// The standalone "AI Vision" tab: sends images pulled from Hydrus to any
	/// OpenAI-compatible chat-completions endpoint (LM Studio, Ollama, llama.cpp
	/// server...) for freeform analysis. Deliberately DECOUPLED from the search /
	/// monitor workflow — nothing here runs automatically, and the only Hydrus
	/// write is the explicit per-file "Send tags" button.
	///
	/// Singleton so loaded files and responses survive navigating between tabs
	/// (same pattern as SearchSession / MonitorService).
	/// </summary>
	public sealed class VisionService
	{
		/// <summary>One Hydrus file loaded into the Vision tab.</summary>
		public sealed class VisionItem
		{
			public string FileId { get; set; }
			public string Hash { get; set; }
			public string Mime { get; set; }
			public bool IsVideo { get; set; }

			/// <summary>Model output with any TAGS: line removed (shown as chips instead).</summary>
			public string Response { get; set; }

			/// <summary>Editable comma-separated tag suggestions parsed from the TAGS: line.</summary>
			public string TagsText { get; set; } = "";

			public string Error { get; set; }
			public bool IsAnalyzing { get; set; }
			public bool TagsSent { get; set; }
			public TimeSpan? Elapsed { get; set; }

			/// <summary>The response hit the max-token limit (finish_reason "length") and is cut off.</summary>
			public bool Truncated { get; set; }

			public bool HasResponse => !string.IsNullOrEmpty(this.Response) || !string.IsNullOrEmpty(this.TagsText);
		}

		// LLM generation can be genuinely slow (first request also loads the model
		// into VRAM), so allow far longer than the default 100s.
		private static readonly HttpClient httpClient = new HttpClient {
			Timeout = TimeSpan.FromMinutes(10)
		};

		private readonly List<VisionItem> items = new List<VisionItem>();
		private List<string> cachedModels = new List<string>();
		private readonly VisionLog log;
		private CancellationTokenSource batchCts;

		public VisionService(VisionLog log)
		{
			this.log = log;
		}

		public IReadOnlyList<VisionItem> Items => this.items;
		public bool IsLoadingFiles { get; private set; }
		public bool IsBatchRunning { get; private set; }
		public bool IsSendingAll { get; private set; }

		/// <summary>Models from the last successful ListModelsAsync, for pickers elsewhere.</summary>
		public IReadOnlyList<string> CachedModels => this.cachedModels;
		public string LastError { get; private set; }

		/// <summary>Raised whenever state changes so the page can re-render.</summary>
		public event Action Changed;

		private void Notify() => this.Changed?.Invoke();

		/*
		============================================
		Endpoint
		============================================
		*/

		/// <summary>
		/// Normalize the configured endpoint into an OpenAI-compatible base URL
		/// ending in /v1 (accepts "http://host:1234" and "http://host:1234/v1/").
		/// Null when unconfigured.
		/// </summary>
		public static string NormalizedEndpoint()
		{
			string endpoint = (Options.Default.VisionEndpoint ?? "").Trim().TrimEnd('/');

			if (endpoint.Length == 0) {
				return null;
			}

			if (!endpoint.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) {
				endpoint += "/v1";
			}

			return endpoint;
		}

		/// <summary>
		/// GET /v1/models — doubles as the connection test. Returns the model ids,
		/// or null on failure (LastError explains).
		/// </summary>
		public async Task<List<string>> ListModelsAsync()
		{
			string endpoint = NormalizedEndpoint();

			if (endpoint == null) {
				this.LastError = "No endpoint configured.";
				return null;
			}

			try {
				using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, endpoint + "/models")) {
					this.AddAuth(request);

					using (HttpResponseMessage response = await httpClient.SendAsync(request)) {
						string body = await response.Content.ReadAsStringAsync();

						if (!response.IsSuccessStatusCode) {
							this.LastError = "HTTP " + (int)response.StatusCode + " from " + endpoint + "/models";
							return null;
						}

						JObject parsed = JObject.Parse(body);
						var models = new List<string>();

						if (parsed["data"] is JArray data) {
							foreach (JToken entry in data) {
								string id = (string)entry["id"];

								if (!string.IsNullOrEmpty(id)) {
									models.Add(id);
								}
							}
						}

						// Servers return these in arbitrary order (OpenRouter's list is
						// huge); sorting by id also groups them by provider prefix.
						models.Sort(StringComparer.OrdinalIgnoreCase);

						this.cachedModels = models;
						this.LastError = null;
						return models;
					}
				}
			} catch (Exception ex) {
				this.LastError = "Could not reach " + endpoint + ": " + RootMessage(ex);
				return null;
			}
		}

		/*
		============================================
		Loading files from Hydrus
		============================================
		*/

		/// <summary>
		/// Query Hydrus with the given tags (comma/newline separated; empty = whole
		/// inbox/archive/everything per the flags) and load up to <paramref name="limit"/>
		/// taggable files into the tab, replacing the current list.
		/// </summary>
		public async Task LoadFilesAsync(string tagsText, bool inbox, bool archive, int limit)
		{
			if (this.IsLoadingFiles) {
				return;
			}

			this.IsLoadingFiles = true;
			this.LastError = null;
			this.Notify();

			try {
				string[] tags = (tagsText ?? "")
					.Split(new[] { ',', '\n' }, StringSplitOptions.RemoveEmptyEntries)
					.Select(t => t.Trim())
					.Where(t => t.Length > 0)
					.ToArray();

				string tagServiceKey = (Options.Default.VisionSearchTagServiceKey ?? "").Trim();
				string fileServiceKey = (Options.Default.VisionFileServiceKey ?? "").Trim();

				JArray ids = await App.hydrusApi.SearchFiles(tags, inbox, archive,
					tagServiceKey.Length > 0 ? tagServiceKey : null,
					fileServiceKey.Length > 0 ? fileServiceKey : null);

				if (ids == null || App.hydrusApi.Unreachable) {
					this.LastError = App.hydrusApi.LastErrorMessage ?? "Hydrus query failed.";
					return;
				}

				if (limit < 1) {
					limit = 1;
				}

				JArray take = ids.Count > limit ? new JArray(ids.Take(limit)) : ids;
				this.items.Clear();

				if (take.Count == 0) {
					return;
				}

				JArray metas = await App.hydrusApi.GetFilesMetadata(take);

				if (metas == null || App.hydrusApi.Unreachable) {
					this.LastError = App.hydrusApi.LastErrorMessage ?? "Hydrus metadata lookup failed.";
					return;
				}

				foreach (JToken token in metas) {
					var meta = new HydrusMetadata(token);

					if (!meta.IsTaggable) {
						continue;
					}

					this.items.Add(new VisionItem {
						FileId = meta.FileId,
						Hash = meta.Hash,
						Mime = meta.Mime,
						IsVideo = meta.IsVideo,
					});
				}
			} finally {
				this.IsLoadingFiles = false;
				this.Notify();
			}
		}

		public void ClearFiles()
		{
			if (this.IsBatchRunning || this.IsSendingAll) {
				return;
			}

			this.items.Clear();
			this.LastError = null;
			this.Notify();
		}

		/*
		============================================
		Analysis
		============================================
		*/

		/// <summary>Analyze a single file with the current prompt/settings.</summary>
		public async Task AnalyzeAsync(VisionItem item, CancellationToken ct = default)
		{
			if (item == null || item.IsAnalyzing) {
				return;
			}

			item.IsAnalyzing = true;
			item.Error = null;
			item.Truncated = false;
			this.Notify();

			var watch = System.Diagnostics.Stopwatch.StartNew();

			try {
				byte[] image = await this.GetRequestImageAsync(item);

				if (image == null) {
					item.Error = "Could not fetch the image from Hydrus.";
					return;
				}

				(string content, string finishReason) = await this.ChatCompletionAsync(image, null, ct);

				// Full raw output (before the TAGS: line is parsed out) goes to the
				// Vision log so the exact model response can be inspected later.
				this.log.Add(new VisionLog.Entry {
					FileId = item.FileId,
					Model = (Options.Default.VisionModel ?? "").Trim(),
					Elapsed = watch.Elapsed,
					Response = content,
					FinishReason = finishReason,
				});

				ParseResponse(content, out string body, out string tagsText);
				item.Response = body;
				item.TagsText = tagsText;
				item.TagsSent = false;
				item.Elapsed = watch.Elapsed;

				// finish_reason "length" = the output was chopped at max_tokens.
				// Reasoning models (Gemini, o-series...) burn hidden thinking tokens
				// from the same budget, so this can hit long before the visible text
				// approaches the limit — and usually eats the trailing TAGS: line.
				item.Truncated = string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase);
			} catch (OperationCanceledException) {
				item.Error = "Cancelled.";
			} catch (Exception ex) {
				item.Error = RootMessage(ex);

				this.log.Add(new VisionLog.Entry {
					FileId = item.FileId,
					Model = (Options.Default.VisionModel ?? "").Trim(),
					Elapsed = watch.Elapsed,
					Error = item.Error,
				});
			} finally {
				item.IsAnalyzing = false;
				this.Notify();
			}
		}

		/// <summary>
		/// Analyze every file that has no response yet, sequentially (a local LLM
		/// serves one request at a time anyway). Stoppable via <see cref="StopBatch"/>.
		/// </summary>
		public async Task AnalyzeAllAsync()
		{
			if (this.IsBatchRunning) {
				return;
			}

			this.batchCts = new CancellationTokenSource();
			this.IsBatchRunning = true;
			this.Notify();

			try {
				foreach (VisionItem item in this.items.ToList()) {
					if (this.batchCts.IsCancellationRequested) {
						break;
					}

					if (item.HasResponse || item.Error != null) {
						continue;
					}

					await this.AnalyzeAsync(item, this.batchCts.Token);
				}
			} finally {
				this.IsBatchRunning = false;
				this.batchCts.Dispose();
				this.batchCts = null;
				this.Notify();
			}
		}

		public void StopBatch()
		{
			try {
				this.batchCts?.Cancel();
			} catch (ObjectDisposedException) {
				// Batch finished between the check and the cancel — nothing to stop.
			}
		}

		/*
		============================================
		Tag write-back (explicit, per file)
		============================================
		*/

		/// <summary>
		/// Resolve the service "Send tags" writes to: the Vision-specific service if
		/// configured, else the AI tag service (configured key or a service named
		/// "ai_tags"). Null when nothing resolves.
		/// </summary>
		public async Task<string> ResolveTagServiceKeyAsync(AiTaggingService aiTagging)
		{
			string key = (Options.Default.VisionTagServiceKey ?? "").Trim();

			if (key.Length > 0) {
				return key;
			}

			return await aiTagging.ResolveServiceKeyAsync();
		}

		/// <summary>
		/// Write the item's (user-editable) suggested tags to the resolved tag
		/// service. Returns false with LastError set when nothing was written.
		/// </summary>
		public async Task<bool> SendTagsAsync(VisionItem item, AiTaggingService aiTagging)
		{
			string serviceKey = await this.ResolveTagServiceKeyAsync(aiTagging);

			if (string.IsNullOrEmpty(serviceKey)) {
				this.LastError = "No tag service configured for Vision tags (pick one on this page, or set up the AI tag service).";
				this.Notify();
				return false;
			}

			this.LastError = await this.SendTagsCoreAsync(item, serviceKey);
			this.Notify();
			return item != null && item.TagsSent;
		}

		/// <summary>
		/// "Send tags" for every file with unsent suggestions, sequentially.
		/// LastError summarizes any per-file problems afterwards.
		/// </summary>
		public async Task SendAllTagsAsync(AiTaggingService aiTagging)
		{
			if (this.IsSendingAll) {
				return;
			}

			var pending = this.items
				.Where(i => !i.TagsSent && SplitTags(i.TagsText).Count > 0)
				.ToList();

			if (pending.Count == 0) {
				this.LastError = "No unsent tags to send.";
				this.Notify();
				return;
			}

			string serviceKey = await this.ResolveTagServiceKeyAsync(aiTagging);

			if (string.IsNullOrEmpty(serviceKey)) {
				this.LastError = "No tag service configured for Vision tags (pick one on this page, or set up the AI tag service).";
				this.Notify();
				return;
			}

			this.IsSendingAll = true;
			this.LastError = null;
			this.Notify();

			var problems = new List<string>();

			try {
				foreach (VisionItem item in pending) {
					string problem = await this.SendTagsCoreAsync(item, serviceKey);

					if (problem != null) {
						problems.Add("File " + item.FileId + ": " + problem);
					}

					this.Notify();
				}
			} finally {
				this.IsSendingAll = false;
				this.LastError = problems.Count > 0
					? (pending.Count - problems.Count) + "/" + pending.Count + " file(s) sent cleanly.\n" + string.Join("\n", problems)
					: null;
				this.Notify();
			}
		}

		/// <summary>
		/// Send one item's tags to the given service, then remove the configured
		/// queue-trigger tag(s) (VisionRemoveTagAfterSend, e.g. "reaction:unsorted")
		/// from the file. Returns null when everything succeeded, else a readable
		/// problem description; item.TagsSent tells whether the add itself worked.
		/// </summary>
		private async Task<string> SendTagsCoreAsync(VisionItem item, string serviceKey)
		{
			var tags = SplitTags(item?.TagsText);

			if (item == null || tags.Count == 0 || string.IsNullOrEmpty(item.Hash)) {
				return "No tags to send.";
			}

			// Optionally stamp the marker tag (e.g. "ai_tagged") alongside the
			// suggestions so AI-tagged files stay easy to find.
			if (Options.Default.VisionAddMarkerTag) {
				string marker = (Options.Default.VisionMarkerTag ?? "").Trim();

				if (marker.Length > 0 && !tags.Contains(marker, StringComparer.OrdinalIgnoreCase)) {
					tags.Add(marker);
				}
			}

			if (!await App.hydrusApi.AddTagsForFileToService(item.Hash, tags, serviceKey)) {
				return App.hydrusApi.LastErrorMessage ?? "Hydrus rejected the tags.";
			}

			item.TagsSent = true;

			foreach (string trigger in SplitTags(Options.Default.VisionRemoveTagAfterSend)) {
				if (!await App.hydrusApi.RemoveTagFromLocalServices(item.Hash, trigger)) {
					return "tags sent, but \"" + trigger + "\" could not be removed.";
				}
			}

			return null;
		}

		public static List<string> SplitTags(string tagsText)
		{
			return (tagsText ?? "")
				.Split(new[] { ',', '\n' }, StringSplitOptions.RemoveEmptyEntries)
				.Select(t => t.Trim())
				.Where(t => t.Length > 0)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		/*
		============================================
		Private
		============================================
		*/

		/// <summary>
		/// The request image for a currently loaded file id, for the
		/// /img/vision/full endpoint (so "what did the model actually see" can be
		/// opened in the browser). Null when the id isn't in the tab anymore.
		/// </summary>
		public async Task<byte[]> GetRequestImageBytesAsync(string fileId)
		{
			VisionItem item = this.items.FirstOrDefault(i => i.FileId == fileId);

			return item == null ? null : await this.GetRequestImageAsync(item);
		}

		/// <summary>
		/// The image bytes actually sent to the model: the full file downscaled to
		/// VisionMaxImageEdge and re-encoded as JPEG (VLMs resize internally anyway,
		/// so this just keeps the base64 payload small). Videos — and anything
		/// ImageSharp can't decode — fall back to the Hydrus thumbnail still.
		/// </summary>
		/// <summary>
		/// Tag one Hydrus file with the configured LLM — the archive/delete filter's "LLM
		/// scan". Same endpoint, model, image handling and logging as this tab, but driven
		/// by a file id rather than a loaded item. Returns the tags from the TAGS: line, the
		/// prose the model wrote, and a readable problem when something went wrong.
		/// </summary>
		public async Task<(List<string> Tags, string Body, string Problem)> TagFileAsync(string fileId, bool isVideo, string prompt = null, CancellationToken ct = default)
		{
			var none = new List<string>();

			if (NormalizedEndpoint() == null) {
				return (none, null, "No LLM endpoint configured - set one up on the AI Vision tab.");
			}

			if (string.IsNullOrWhiteSpace(Options.Default.VisionModel)) {
				return (none, null, "No LLM model selected - pick one on the AI Vision tab.");
			}

			var watch = System.Diagnostics.Stopwatch.StartNew();
			string model = (Options.Default.VisionModel ?? "").Trim();

			try {
				byte[] image = await this.GetRequestImageAsync(fileId, isVideo);

				if (image == null || image.Length == 0) {
					return (none, null, "Could not fetch the image from Hydrus.");
				}

				(string content, string finishReason) = await this.ChatCompletionAsync(image, prompt, ct);

				this.log.Add(new VisionLog.Entry {
					FileId = fileId,
					Model = model,
					Elapsed = watch.Elapsed,
					Response = content,
					FinishReason = finishReason,
				});

				ParseResponse(content, out string body, out string tagsText);
				List<string> tags = SplitTags(tagsText);

				if (tags.Count == 0 && string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase)) {
					return (tags, body, "The answer hit the max-token limit before its TAGS: line - raise Max tokens or lower Reasoning effort on the AI Vision tab.");
				}

				return (tags, body, null);
			} catch (OperationCanceledException) {
				return (none, null, "Cancelled.");
			} catch (Exception ex) {
				string problem = RootMessage(ex);

				this.log.Add(new VisionLog.Entry {
					FileId = fileId,
					Model = model,
					Elapsed = watch.Elapsed,
					Error = problem,
				});

				return (none, null, problem);
			}
		}

		private Task<byte[]> GetRequestImageAsync(VisionItem item)
		{
			return this.GetRequestImageAsync(item.FileId, item.IsVideo);
		}

		private async Task<byte[]> GetRequestImageAsync(string fileId, bool isVideo)
		{
			if (!isVideo) {
				byte[] full = await App.hydrusApi.GetFileBytesAsync(fileId);

				if (full != null && full.Length > 0) {
					try {
						return ImageTools.DownscaleToJpeg(full, Math.Max(Options.Default.VisionMaxImageEdge, 256));
					} catch {
						// Undecodable (unexpected format) — fall through to the thumbnail.
					}
				}
			}

			return await App.hydrusApi.GetThumbnailBytesAsync(fileId);
		}

		/// <summary>
		/// POST /v1/chat/completions with the prompt and the image as a base64 data
		/// URL, per the OpenAI vision message format every local server mimics.
		/// Returns the assistant message content and the finish_reason ("length" =
		/// truncated at max_tokens); throws with a readable message on HTTP or
		/// protocol errors.
		/// </summary>
		private async Task<(string Content, string FinishReason)> ChatCompletionAsync(byte[] imageBytes, string promptOverride, CancellationToken ct)
		{
			string endpoint = NormalizedEndpoint();

			if (endpoint == null) {
				throw new InvalidOperationException("No endpoint configured - set the server URL above.");
			}

			string model = (Options.Default.VisionModel ?? "").Trim();

			if (model.Length == 0) {
				throw new InvalidOperationException("No model selected - refresh the model list and pick one.");
			}

			var messages = new JArray();
			string systemPrompt = (Options.Default.VisionSystemPrompt ?? "").Trim();

			if (systemPrompt.Length > 0) {
				messages.Add(new JObject {
					["role"] = "system",
					["content"] = systemPrompt,
				});
			}

			messages.Add(new JObject {
				["role"] = "user",
				["content"] = new JArray {
					new JObject {
						["type"] = "text",
						["text"] = string.IsNullOrWhiteSpace(promptOverride) ? (Options.Default.VisionPrompt ?? "") : promptOverride,
					},
					new JObject {
						["type"] = "image_url",
						["image_url"] = new JObject {
							["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(imageBytes),
						},
					},
				},
			});

			var payload = new JObject {
				["model"] = model,
				["max_tokens"] = Options.Default.VisionMaxTokens,
				["temperature"] = Options.Default.VisionTemperature,
				["messages"] = messages,
			};

			// Cap hidden thinking on reasoning models (OpenRouter's "reasoning"
			// field; unknown fields are ignored by LM Studio/Ollama, and omitted
			// entirely on the default setting). Thinking tokens share the
			// max_tokens budget, so an uncapped Gemini can truncate the output.
			string effort = (Options.Default.VisionReasoningEffort ?? "").Trim();

			if (effort.Length > 0) {
				payload["reasoning"] = effort == "none"
					? new JObject { ["enabled"] = false }
					: new JObject { ["effort"] = effort };
			}

			using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, endpoint + "/chat/completions")) {
				this.AddAuth(request);
				request.Content = new StringContent(payload.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");

				using (HttpResponseMessage response = await httpClient.SendAsync(request, ct)) {
					string body = await response.Content.ReadAsStringAsync();

					if (!response.IsSuccessStatusCode) {
						throw new InvalidOperationException("HTTP " + (int)response.StatusCode + ": " + Truncate(ErrorDetail(body), 300));
					}

					JObject parsed = JObject.Parse(body);
					string content = (string)parsed.SelectToken("choices[0].message.content");
					string finishReason = (string)parsed.SelectToken("choices[0].finish_reason") ?? "";

					if (string.IsNullOrWhiteSpace(content)) {
						throw new InvalidOperationException(
							string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase)
								? "Hit the max-token limit before producing any visible output — a reasoning model spent the whole budget thinking. Raise Max tokens or lower Reasoning effort."
								: "The model returned an empty response.");
					}

					return (content.Trim(), finishReason);
				}
			}
		}

		private void AddAuth(HttpRequestMessage request)
		{
			string apiKey = (Options.Default.VisionApiKey ?? "").Trim();

			if (apiKey.Length > 0) {
				request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
			}
		}

		/// <summary>
		/// Split the model output into the prose body and the suggested tags from a
		/// trailing "TAGS: ..." line (case-insensitive; anywhere in the output, last
		/// occurrence wins). Missing line = whole output is body, no suggestions.
		/// </summary>
		private static void ParseResponse(string content, out string body, out string tagsText)
		{
			var bodyLines = new List<string>();
			string tags = "";

			foreach (string line in (content ?? "").Split('\n')) {
				string trimmed = line.Trim();

				if (trimmed.StartsWith("TAGS:", StringComparison.OrdinalIgnoreCase)) {
					tags = trimmed.Substring(5).Trim();
				} else {
					bodyLines.Add(line);
				}
			}

			body = string.Join("\n", bodyLines).Trim();
			tagsText = string.Join(", ", SplitTags(tags));
		}

		/// <summary>Pull a useful message out of an OpenAI-style error body, else return it raw.</summary>
		private static string ErrorDetail(string body)
		{
			try {
				JObject parsed = JObject.Parse(body);

				return (string)parsed.SelectToken("error.message") ?? (string)parsed["error"] ?? body;
			} catch {
				return body;
			}
		}

		private static string RootMessage(Exception ex)
		{
			while (ex.InnerException != null) {
				ex = ex.InnerException;
			}

			return ex.Message;
		}

		private static string Truncate(string value, int max)
		{
			value = value ?? "";

			return value.Length <= max ? value : value.Substring(0, max) + "…";
		}
	}
}
