using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Newtonsoft.Json.Linq;
using Hatate.Properties;

namespace Hatate
{
	class SauceNao
	{
		private static readonly HttpClient httpClient = new HttpClient();

		private const string BLOCKED_GIF = "images/static/blocked.gif";

		private List<Match> matches = new List<Match>();
		private string uploadedImageUrl = null;
		private bool dailyLimitExceeded = false;
		private bool rateLimited = false;
		private string lastError = null;

		// Tag namespaces
		private TagNamespace titleTagNamespace = App.tagNamespaces.Title;
		private TagNamespace pixivIllustIdNamespace = App.tagNamespaces.PixivIllustId;
		private TagNamespace pixivMemberNameNamespace = App.tagNamespaces.PixivMemberName;
		private TagNamespace pixivMemberIdNamespace = App.tagNamespaces.PixivMemberId;
		private TagNamespace creatorTagNamespace = App.tagNamespaces.Creator;
		private TagNamespace materialTagNamespace = App.tagNamespaces.Material;
		private TagNamespace characterTagNamespace = App.tagNamespaces.Character;
		private TagNamespace partTagNamespace = App.tagNamespaces.Part;
		private TagNamespace typeTagNamespace = App.tagNamespaces.Type;
		private TagNamespace createdAtTagNamespace = App.tagNamespaces.CreatedAt;
		private TagNamespace tweetIdTagNamespace = App.tagNamespaces.TweetId;
		private TagNamespace TwitterUserIdTagNamespace = App.tagNamespaces.TwitterUserId;
		private TagNamespace twitterUserHandleTagNamespace = App.tagNamespaces.TwitterUserHandle;
		private TagNamespace seigaMemberNameTagNamespace = App.tagNamespaces.SeigaMemberName;
		private TagNamespace seigaMemberIdTagNamespace = App.tagNamespaces.SeigaMemberId;
		private TagNamespace danbooruIdTagNamespace = App.tagNamespaces.DanbooruId;
		private TagNamespace gelbooruIdTagNamespace = App.tagNamespaces.GelbooruId;
		private TagNamespace mangaUpdateIdTagNamespace = App.tagNamespaces.MangaUpdateId;
		private TagNamespace seigaIdTagNamespace = App.tagNamespaces.SeigaId;

		/*
		============================================
		Public
		============================================
		*/

		#region Public

		public async Task SearchFile(string filePath)
		{
			bool useJsonApi = !string.IsNullOrWhiteSpace(Settings.Default.SauceNaoApiKey);
			string response = await this.SearchImage(filePath, useJsonApi);

			if (useJsonApi) {
				string trimmed = response != null ? response.TrimStart() : "";

				// SauceNAO sometimes answers with an HTML page (maintenance, overload,
				// gateway errors) even when JSON was requested; parsing it as JSON throws
				// "Unexpected character '<'". Treat it as a transient failure so the file
				// is retried later instead of being logged as a hard error.
				if (!trimmed.StartsWith("{")) {
					this.rateLimited = true;
					this.lastError = trimmed.Length == 0
						? "SauceNAO returned an empty response - will retry later"
						: "SauceNAO returned an HTML page instead of JSON (server busy or maintenance) - will retry later";

					return;
				}

				this.ParseJsonResponse(response);
			} else {
				this.ParseResponseHtml(response);
			}
		}

		#endregion Public

		/*
		============================================
		Private
		============================================
		*/

		#region Private

		/// <summary>
		/// Search an image on SauceNAO and return the HTML response.
		/// </summary>
		/// <param name="filePath"></param>
		private async Task<string> SearchImage(string filePath, bool useJsonApi)
		{
			FileStream fs;

			try {
				fs = new FileStream(filePath, FileMode.Open);
			} catch (IOException) {
				return null; // May happen if the file is in use
			}

			string url = "https://saucenao.com/search.php";

			// Add API key if available
			if (useJsonApi) {
				url += "?api_key=" + Settings.Default.SauceNaoApiKey;
				url += "&output_type=2";
			}

			// One shared client: a new HttpClient per search leaked a connection pool
			// (and its sockets) every time the monitor looked a file up.
			using (fs)
			using (MultipartFormDataContent form = new MultipartFormDataContent()) {
				form.Add(new StreamContent(fs), "file", "image.jpg");

				using (HttpResponseMessage response = await httpClient.PostAsync(url, form)) {
					// Rate-limit / temporary-unavailable HTTP codes: 429 Too Many Requests,
					// 503 Service Unavailable, 509 Bandwidth Limit Exceeded.
					int statusCode = (int)response.StatusCode;

					if (statusCode == 429 || statusCode == 503 || statusCode == 509) {
						this.rateLimited = true;
					}

					return await response.Content.ReadAsStringAsync();
				}
			}
		}

		/// <summary>
		/// Parse HTML responded by SauceNAO.
		/// </summary>
		private void ParseResponseHtml(string html)
		{
			Supremes.Nodes.Document doc;

			try {
				doc = Supremes.Dcsoup.Parse(html, "utf-8");
			} catch {
				return;
			}

			Supremes.Nodes.Element yourImage = doc.Select("#yourimage > a > img").First;
			Supremes.Nodes.Elements results = doc.Select("#middle > .result");

			if (yourImage != null) {
				this.uploadedImageUrl = "https://saucenao.com/" + yourImage.Attr("src");
			}

			if (results.Count < 1) {
				// Check if a search limit was exceeded
				Supremes.Nodes.Element strong = doc.Select("strong").First;

				if (strong != null) {
					string strongText = strong.Text ?? "";

					if (strongText == "Daily Search Limit Exceeded.") {
						this.dailyLimitExceeded = true;
					} else if (strongText.IndexOf("Search Rate Too High", System.StringComparison.OrdinalIgnoreCase) >= 0
						|| strongText.IndexOf("too many", System.StringComparison.OrdinalIgnoreCase) >= 0) {
						// Short-term (per-30s) rate limit; retry shortly.
						this.rateLimited = true;
					}
				}

				return;
			}

			foreach (Supremes.Nodes.Element result in results) {
				Supremes.Nodes.Element resultcontent = result.Select(".resultcontent").First;

				if (resultcontent == null) {
					continue;
				}

				List<Tag> resultTags = new List<Tag>();

				Supremes.Nodes.Elements sourceLinks = result.Select(".resultmiscinfo > a");
				Supremes.Nodes.Element resultimage = result.Select(".resultimage img").First;
				Supremes.Nodes.Element resultsimilarityinfo = result.Select(".resultsimilarityinfo").First;
				Supremes.Nodes.Element originalSourceLink = resultcontent.Select(".resultcontentcolumn a").First;

				// Get preview image
				string previewUrl = resultimage.Attr("src");

				if (previewUrl == BLOCKED_GIF) {
					previewUrl = resultimage.Attr("data-src");
				}

				// Get tags provided by SauceNAO
				Supremes.Nodes.Element resulttitle = resultcontent.Select(".resulttitle").First;
				Supremes.Nodes.Elements resultcontentcolumns = resultcontent.Select(".resultcontentcolumn");
				Supremes.Nodes.Elements originalSourceLinks = resultcontent.Select(".resultcontentcolumn a");

				// Title or creator tag
				if (resulttitle != null) {
					string titleText = resulttitle.Text;
					string nameSpace = this.titleTagNamespace.Namespace;

					if (titleText.StartsWith("Creator:") && this.creatorTagNamespace.Enabled) {
						titleText = titleText.Replace("Creator:", "");
						nameSpace = this.creatorTagNamespace.Namespace;

						resultTags.Add(new Tag(titleText.Trim(), nameSpace) { Source = Enum.TagSource.SearchEngine });
					} else if (this.titleTagNamespace.Enabled) {
						resultTags.Add(new Tag(titleText.Trim(), nameSpace) { Source = Enum.TagSource.SearchEngine });
					}
				}

				foreach (Supremes.Nodes.Element resultcontentcolumn in resultcontentcolumns) {
					string contentHtml = resultcontentcolumn.Html;

					// Get material tag
					if (this.materialTagNamespace.Enabled) {
						int materialPos = contentHtml.IndexOf("<strong>Material: </strong>");

						if (materialPos >= 0) {
							string materialHtml = contentHtml.Substring(materialPos);
							materialHtml = materialHtml.Replace("<strong>Material: </strong>", "");
							materialHtml = materialHtml.Replace("<br>", "");

							resultTags.Add(new Tag(materialHtml.Trim(), this.materialTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
						}
					}

					// Get character tags
					if (this.characterTagNamespace.Enabled) {
						int charactersPos = contentHtml.IndexOf("<strong>Characters: </strong>");

						if (charactersPos >= 0) {
							string charactersHtml = contentHtml.Replace("<strong>Characters: </strong>", "").Trim();
							charactersHtml = charactersHtml.Replace("<br>", "");
							string[] characterNames = charactersHtml.Split('\n');

							foreach (string characterName in characterNames) {
								if (!string.IsNullOrWhiteSpace(characterName)) {
									resultTags.Add(new Tag(characterName.Trim(), this.characterTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
								}
							}
						}
					}
				}

				// Source links
				foreach (Supremes.Nodes.Element sourceLink in originalSourceLinks) {
					string url = sourceLink.Attr("href");

					// Not a pixiv URL
					if (!url.StartsWith("https://www.pixiv.net")) {
						continue;
					}

					int questionMarkIndex = url.IndexOf('?');

					// No query string
					if (questionMarkIndex < 1) {
						continue;
					}

					// Get query string
					string queryString = url.Substring(questionMarkIndex + 1);

					// Parse query string
					string[] parts = queryString.Split('&');

					foreach (string part in parts) {
						string[] keyValue = part.Split('=');

						string key = keyValue[0];
						string value = keyValue[1];

						if (key == "illust_id") {
							if (this.pixivIllustIdNamespace.Enabled) {
								resultTags.Add(new Tag(value, this.pixivIllustIdNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
							}
						} else if (key == "id") {
							if (this.pixivMemberIdNamespace.Enabled) {
								resultTags.Add(new Tag(value, this.pixivMemberIdNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
							}

							if (this.pixivMemberNameNamespace.Enabled) {
								resultTags.Add(new Tag(sourceLink.Text, this.pixivMemberNameNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
							}
						}
					}
				}

				// There were no booru links for this result but we have the link to pixiv/etc
				if (sourceLinks.Count == 0 && originalSourceLink != null) {
					this.AddMatch(
						originalSourceLink.Attr("href"),
						previewUrl,
						resultsimilarityinfo.Text,
						resultTags
					);

					continue;
				}

				// We have booru links for this result
				foreach (Supremes.Nodes.Element sourceLink in sourceLinks) {
					this.AddMatch(
						sourceLink.Attr("href"),
						previewUrl,
						resultsimilarityinfo.Text,
						resultTags,
						originalSourceLink != null ? originalSourceLink.Attr("href") : null
					);
				}
			}
		}

		/// <summary>
		/// Parse JSON responded by SauceNAO.
		/// </summary>
		/// <param name="json"></param>
		private void ParseJsonResponse(string json)
		{
			dynamic parsedJson = JObject.Parse(json);

			JObject header = parsedJson.header;
			JArray results = parsedJson.results;

			string queryImageDisplay = (string)header.GetValue("query_image_display");
			//string queryImage = (string)header.GetValue("query_image");

			if (!string.IsNullOrWhiteSpace(queryImageDisplay)) {
				this.uploadedImageUrl = "https://saucenao.com/" + queryImageDisplay;
			}

			// SauceNAO's JSON header reports the account's remaining searches and a
			// status code. A negative status is a client-side error; status -2 in
			// particular is the short-term rate limit. long/short_remaining hitting 0
			// means the daily / per-30s allowance is spent.
			int? headerStatus = (int?)header.GetValue("status");
			long? longRemaining = (long?)header.GetValue("long_remaining");
			long? shortRemaining = (long?)header.GetValue("short_remaining");

			if (headerStatus.HasValue && headerStatus.Value == -2) {
				this.rateLimited = true;
			}

			if (shortRemaining.HasValue && shortRemaining.Value <= 0) {
				this.rateLimited = true;
			}

			if (longRemaining.HasValue && longRemaining.Value <= 0) {
				this.dailyLimitExceeded = true;
			}

			// No results, limit might be reached
			if (results == null) {
				return;
			}

			foreach (JObject result in results) {
				List<Tag> resultTags = new List<Tag>();

				JObject header2 = (JObject)result.GetValue("header");
				JObject data = (JObject)result.GetValue("data");
				JToken extUrls = data.GetValue("ext_urls");

				// A result with no external URLs can't produce a match.
				if (extUrls == null || extUrls.Type != JTokenType.Array) {
					continue;
				}

				string similarity = GetString(header2, "similarity");
				string thumbnail = GetString(header2, "thumbnail");

				// Common
				string source = GetString(data, "source");
				string title = GetString(data, "title");
				string memberName = GetString(data, "member_name");
				string memberId = GetString(data, "member_id");

				if (this.titleTagNamespace.Enabled && !string.IsNullOrWhiteSpace(title)) resultTags.Add(new Tag(title, this.titleTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });

				// Pixiv
				string pixivId = GetString(data, "pixiv_id");
				bool hasPixivId = !string.IsNullOrWhiteSpace(pixivId);

				if (hasPixivId) {
					if (this.pixivIllustIdNamespace.Enabled) resultTags.Add(new Tag(pixivId, this.pixivIllustIdNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
					if (this.pixivMemberNameNamespace.Enabled && !string.IsNullOrWhiteSpace(memberName)) resultTags.Add(new Tag(memberName, this.pixivMemberNameNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
					if (this.pixivMemberIdNamespace.Enabled && !string.IsNullOrWhiteSpace(memberId)) resultTags.Add(new Tag(memberId, this.pixivMemberIdNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
				}

				// Danbooru / Gelbooru
				string danbooruId = GetString(data, "danbooru_id");
				string gelbooruId = GetString(data, "gelbooru_id");

				if (this.danbooruIdTagNamespace.Enabled && !string.IsNullOrWhiteSpace(danbooruId)) resultTags.Add(new Tag(danbooruId, this.danbooruIdTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
				if (this.gelbooruIdTagNamespace.Enabled && !string.IsNullOrWhiteSpace(gelbooruId)) resultTags.Add(new Tag(gelbooruId, this.gelbooruIdTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });

				// creator / material / characters may each hold several values: either a
				// JSON array (some indexes) or one comma/newline-separated string. Emit
				// one tag per value either way.
				if (this.creatorTagNamespace.Enabled) {
					foreach (string value in GetMultiValues(data, "creator")) {
						resultTags.Add(new Tag(value, this.creatorTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
					}
				}

				if (this.materialTagNamespace.Enabled) {
					foreach (string value in GetMultiValues(data, "material")) {
						resultTags.Add(new Tag(value, this.materialTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
					}
				}

				if (this.characterTagNamespace.Enabled) {
					foreach (string value in GetMultiValues(data, "characters")) {
						resultTags.Add(new Tag(value, this.characterTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
					}
				}

				// Mangaupdates (overwrite the source from Danbooru/Gelbooru as there's normally only one or the other for a result)
				string muId = GetString(data, "mu_id");
				string part = GetString(data, "part");
				string type = GetString(data, "type");

				if (this.mangaUpdateIdTagNamespace.Enabled && !string.IsNullOrWhiteSpace(muId)) resultTags.Add(new Tag(muId, this.mangaUpdateIdTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
				if (this.partTagNamespace.Enabled && !string.IsNullOrWhiteSpace(part)) resultTags.Add(new Tag(part, this.partTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
				if (this.typeTagNamespace.Enabled && !string.IsNullOrWhiteSpace(type)) resultTags.Add(new Tag(type, this.typeTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });

				// Twitter
				string createdAt = GetString(data, "created_at");
				string tweetId = GetString(data, "tweet_id");
				string twitterUserId = GetString(data, "twitter_user_id");
				string twitterUserHandle = GetString(data, "twitter_user_handle");

				if (this.createdAtTagNamespace.Enabled && !string.IsNullOrWhiteSpace(createdAt)) resultTags.Add(new Tag(createdAt, this.createdAtTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
				if (this.tweetIdTagNamespace.Enabled && !string.IsNullOrWhiteSpace(tweetId)) resultTags.Add(new Tag(tweetId, this.tweetIdTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
				if (this.TwitterUserIdTagNamespace.Enabled && !string.IsNullOrWhiteSpace(twitterUserId)) resultTags.Add(new Tag(twitterUserId, this.TwitterUserIdTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
				if (this.twitterUserHandleTagNamespace.Enabled && !string.IsNullOrWhiteSpace(twitterUserHandle)) resultTags.Add(new Tag(twitterUserHandle, this.twitterUserHandleTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });

				// Nico Nico Seiga
				string seigaId = GetString(data, "seiga_id");
				bool hasSeigaId = !string.IsNullOrWhiteSpace(seigaId);

				if (hasSeigaId) {
					if (this.seigaIdTagNamespace.Enabled) resultTags.Add(new Tag(seigaId, this.seigaIdTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
					if (this.seigaMemberNameTagNamespace.Enabled && !string.IsNullOrWhiteSpace(memberName)) resultTags.Add(new Tag(memberName, this.seigaMemberNameTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
					// Upstream bug fixed here: the original passed `.Enabled` (a bool) into the
					// Tag(string, bool parseNamespace) overload, producing a bare numeric tag
					// (e.g. "12345") instead of a namespaced "seiga-member-id:12345".
					if (this.seigaMemberIdTagNamespace.Enabled && !string.IsNullOrWhiteSpace(memberId)) resultTags.Add(new Tag(memberId, this.seigaMemberIdTagNamespace.Namespace) { Source = Enum.TagSource.SearchEngine });
				}

				foreach (JToken extUrl in extUrls) {
					string url = extUrl != null ? extUrl.ToString() : null;

					if (string.IsNullOrWhiteSpace(url)) {
						continue;
					}

					// Pass the original-source URL along when SauceNAO provided one (the
					// condition was previously inverted, so SourceUrl was never set and the
					// review UI's "Open source" link never appeared for JSON results).
					this.AddMatch(url, thumbnail, similarity, resultTags, !string.IsNullOrWhiteSpace(source) ? source : null);
				}
			}
		}

		private void AddMatch(string url, string previewUrl, string similarity, List<Tag> resultTags, string sourceUrl=null)
		{
			Match match = new Match();

			match.Url = url;
			match.PreviewUrl = previewUrl;
			match.Similarity = this.ParseSimilarity(similarity);
			match.DetermineSourceFromUrl();

			if (match.PreviewUrl == BLOCKED_GIF) {
				match.PreviewUrl = null;
			}

			if (sourceUrl != null) {
				match.SourceUrl = sourceUrl;
			}

			foreach (Tag tag in resultTags) {
				if (!match.Tags.Contains(tag)) {
					match.Tags.Add(tag);
				}
			}

			this.matches.Add(match);
		}

		/// <summary>
		/// Read a JSON field as a string, tolerating the shape differences between
		/// SauceNAO's indexes: the same field can be a string for one index and an
		/// array for another (e.g. "creator"), and a plain cast throws
		/// "Can not convert Array to String" — killing the whole response parse.
		/// For arrays, the first non-empty entry is returned.
		/// </summary>
		private static string GetString(JObject obj, string key)
		{
			JToken token = obj != null ? obj.GetValue(key) : null;

			if (token == null || token.Type == JTokenType.Null) {
				return null;
			}

			if (token.Type == JTokenType.Array) {
				foreach (JToken item in token) {
					string value = item != null ? item.ToString() : null;

					if (!string.IsNullOrWhiteSpace(value)) {
						return value;
					}
				}

				return null;
			}

			return token.ToString();
		}

		/// <summary>
		/// Read a JSON field that may hold several values — either as a JSON array
		/// (some indexes) or as one comma/newline-separated string — and yield each
		/// individual, trimmed, non-empty value so each becomes its own tag.
		/// </summary>
		private static IEnumerable<string> GetMultiValues(JObject obj, string key)
		{
			JToken token = obj != null ? obj.GetValue(key) : null;

			if (token == null || token.Type == JTokenType.Null) {
				yield break;
			}

			if (token.Type == JTokenType.Array) {
				foreach (JToken item in token) {
					string value = item != null ? item.ToString() : null;

					if (string.IsNullOrWhiteSpace(value)) {
						continue;
					}

					foreach (string part in SplitMultiValue(value)) {
						yield return part;
					}
				}

				yield break;
			}

			string text = token.ToString();

			if (string.IsNullOrWhiteSpace(text)) {
				yield break;
			}

			foreach (string part in SplitMultiValue(text)) {
				yield return part;
			}
		}

		/// <summary>
		/// Split a SauceNAO field that may hold several values into individual, trimmed,
		/// non-empty entries. SauceNAO separates multiple materials/characters with commas
		/// or newlines, so each value becomes its own tag rather than one combined tag.
		/// </summary>
		private static IEnumerable<string> SplitMultiValue(string value)
		{
			foreach (string part in value.Split('\n', ',')) {
				string trimmed = part.Trim();

				if (trimmed.Length > 0) {
					yield return trimmed;
				}
			}
		}

		/// <summary>
		/// Parse similarity text.
		/// </summary>
		/// <param name="text"></param>
		/// <returns></returns>
		private float ParseSimilarity(string text)
		{
			text = text.Replace("%", "").Trim();

			CultureInfo culture = (CultureInfo)CultureInfo.CurrentCulture.Clone();
			culture.NumberFormat.NumberDecimalSeparator = ".";

			try {
				return float.Parse(text, culture);
			} catch (System.Exception) {
				return 0;
			}
		}

		#endregion Private

		/*
		============================================
		Accessor
		============================================
		*/

		#region Accessor

		public ImmutableList<Match> Matches
		{
			get { return ImmutableList.Create(this.matches.ToArray()); }
		}

		public string UploadedImageUrl
		{
			get { return this.uploadedImageUrl; }
		}

		public bool DailyLimitExceeded
		{
			get { return this.dailyLimitExceeded; }
		}

		/// <summary>
		/// True when SauceNAO rejected the search due to a short-term rate limit or a
		/// transient HTTP error (429/503/509), as opposed to a genuine no-match.
		/// </summary>
		public bool RateLimited
		{
			get { return this.rateLimited; }
		}

		/// <summary>
		/// Human-readable detail for a transient failure (e.g. an HTML page came back
		/// instead of JSON), for the search log. Null when nothing went wrong.
		/// </summary>
		public string LastError
		{
			get { return this.lastError; }
		}

		#endregion Accessor
	}
}
