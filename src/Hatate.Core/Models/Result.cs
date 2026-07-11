using System.Linq;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Options = Hatate.Properties.Settings;
using Hatate.Properties;

namespace Hatate
{
	/// <summary>
	/// Represent the result of a searched image.
	/// </summary>
	public class Result : System.IEquatable<Result>
	{
		private Image local = new Image();
		private Image remote = new Image();
		private List<string> warnings = new List<string>();
		private int matchIndex = -1;
		private IqdbApi.Enums.Rating overrideRating = IqdbApi.Enums.Rating.Unrated;
		private bool unavailable = false;
		private ushort pages = 0;

		public Result(string localImageFilePath)
		{
			this.LocalImageFilePath = localImageFilePath;

			this.Tags = new List<Tag>();
			this.Ignoreds = new List<Tag>();
			this.SelectedTagSources = new List<Enum.TagSource>();

			// Set default tag sources
			if (Settings.Default.TagSource_User) this.SelectedTagSources.Add(Enum.TagSource.User);
			if (Settings.Default.TagSource_Booru) this.SelectedTagSources.Add(Enum.TagSource.Booru);
			if (Settings.Default.TagSource_SearchEngine) this.SelectedTagSources.Add(Enum.TagSource.SearchEngine);
			if (Settings.Default.TagSource_Hatate) this.SelectedTagSources.Add(Enum.TagSource.Hatate);
		}

		/*
		============================================
		Public
		============================================
		*/

		/// <summary>
		/// Two Result objects are considered equals if thay have the same LocalImageFilePath.
		/// </summary>
		/// <param name="other"></param>
		/// <returns></returns>
		public bool Equals(Result other)
		{
			return this.LocalImageFilePath == other.LocalImageFilePath;
		}

		/// <summary>
		/// Used when determining equality between two objects.
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode()
		{
			return this.LocalImageFilePath.GetHashCode();
		}

		public void SetHydrusMetadata(HydrusMetadata hydrusMetadata)
		{
			this.HydrusFileId = hydrusMetadata.FileId;

			this.local.Width = hydrusMetadata.Width;
			this.local.Height = hydrusMetadata.Height;
			this.local.SizeInBytes = hydrusMetadata.SizeInBytes;
			this.local.Hash = hydrusMetadata.Hash;
			this.local.FormatFromMimeType = hydrusMetadata.Mime;
			this.Mime = hydrusMetadata.Mime;
		}

		/// <summary>The Hydrus mime type (e.g. "image/png", "video/mp4"), when known.</summary>
		public string Mime { get; set; }

		/// <summary>
		/// True when this file is a video: the full file can't be decoded, so the AI
		/// tagger uses the Hydrus-generated thumbnail frame as its reference image.
		/// </summary>
		public bool IsVideo { get { return HydrusMetadata.IsVideoMime(this.Mime); } }

		/// <summary>True when this file is an (often animated) GIF.</summary>
		public bool IsGif { get { return string.Equals(this.Mime, "image/gif", System.StringComparison.OrdinalIgnoreCase); } }

		/// <summary>
		/// Friendly format label for the UI. Uses the known image-format enum when set,
		/// otherwise derives from the mime subtype (e.g. "video/mp4" → "MP4", "image/gif"
		/// → "GIF") so videos and GIFs don't show as "Unknown".
		/// </summary>
		public string FormatLabel
		{
			get
			{
				if (this.local != null && this.local.Format != Enum.ImageFileFormat.Unknown) {
					return this.local.Format.ToString();
				}

				if (!string.IsNullOrEmpty(this.Mime)) {
					int slash = this.Mime.IndexOf('/');
					string sub = (slash >= 0 && slash < this.Mime.Length - 1) ? this.Mime.Substring(slash + 1) : this.Mime;

					if (sub.StartsWith("x-", System.StringComparison.OrdinalIgnoreCase)) {
						sub = sub.Substring(2);
					}

					return sub.ToUpperInvariant();
				}

				return "Unknown";
			}
		}

		public void AddWarning(string message)
		{
			if (!this.warnings.Contains(message)) {
				this.warnings.Add(message);
			}
		}

		/// <summary>
		/// Calculate the local image's MD5 hash.
		/// </summary>
		public void CalculateLocalHash()
		{
			using (var md5 = MD5.Create()) {
				using (var stream = System.IO.File.OpenRead(this.LocalImageFilePath)) {
					var hash = md5.ComputeHash(stream);

					this.local.Hash = System.BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
				}
			}
		}

		/// <summary>
		/// Remove all tags obtained from a certain source.
		/// </summary>
		public void ClearTagsOfSource(Enum.TagSource tagSource)
		{
			this.Tags.RemoveAll(tag => tag.Source == tagSource);
		}

		/// <summary>
		/// Reset this object.
		/// </summary>
		public void Reset()
		{
			this.Searched = false;
			this.RateLimited = false;
			this.Full = null;
			this.Rating = IqdbApi.Enums.Rating.Unrated;
			this.matchIndex = -1;

			this.Tags.Clear();
			this.Ignoreds.Clear();
			this.warnings.Clear();

			if (this.HasMatches) {
				this.Matches.Clear();
			}
		}

		/// <summary>
		/// Populate the Matches list from a list of IqdbApi.Models.Match.
		/// </summary>
		/// <param name="iqdbMatches"></param>
		public void UseIqdbApiMatches(ImmutableList<IqdbApi.Models.Match> iqdbMatches)
		{
			List<Match> matches = new List<Match>();

			foreach (IqdbApi.Models.Match iqdbMatch in iqdbMatches) {
				Match match = new Match();

				match.MatchType = iqdbMatch.MatchType;
				match.Url = iqdbMatch.Url;
				match.PreviewUrl = "http://iqdb.org" + iqdbMatch.PreviewUrl;
				match.Rating = iqdbMatch.Rating;
				match.Score = iqdbMatch.Score;
				match.Source = (Enum.Source)iqdbMatch.Source;
				match.Resolution = iqdbMatch.Resolution;
				match.Similarity = (float)iqdbMatch.Similarity;

				// Add IQDB tags
				foreach (string tag in iqdbMatch.Tags) {
					match.Tags.Add(new Tag(tag.Replace('_', ' ').Trim(',')) { Source = Enum.TagSource.SearchEngine });
				}

				matches.Add(match);
			}

			this.Matches = ImmutableList.Create(matches.ToArray());
		}

		/// <summary>
		/// Removes all added warning messages.
		/// </summary>
		public void ClearWarnings()
		{
			this.warnings.Clear();
		}

		/// <summary>
		/// Add a tag and ensures it's properly hidden according to the selected tag sources.
		/// </summary>
		/// <param name="tag"></param>
		public void AddTag(Tag tag)
		{
			// Dedupe on the namespaced text regardless of Source: the same tag often
			// arrives from both the parsed booru page AND the search engine's own
			// fields, and Tag.Equals treats those as distinct (it includes Source),
			// which showed each of them twice in the UI. First arrival wins — booru
			// tags are added before the search-engine copies.
			if (this.Tags.Exists(existing => string.Equals(existing.Namespaced, tag.Namespaced, System.StringComparison.OrdinalIgnoreCase))) {
				return;
			}

			tag.Hidden = !this.SelectedTagSources.Contains(tag.Source);

			this.Tags.Add(tag);
		}

		/// <summary>
		/// Update the Hidden property for all the tags according to the selected sources.
		/// </summary>
		public void UpdateHiddenTagsFromSelectedSources()
		{
			foreach (Tag tag in this.Tags) {
				tag.Hidden = !this.SelectedTagSources.Contains(tag.Source);
			}
		}

		/// <summary>
		/// Checks if the local image file still exists on disk.
		/// </summary>
		/// <returns></returns>
		public bool LocalImageFileExists()
		{
			return System.IO.File.Exists(this.LocalImageFilePath);
		}

		/*
		============================================
		Private
		============================================
		*/

		/// <summary>
		/// Returns the highest similarity value across of matches.
		/// </summary>
		/// <returns></returns>
		private float GetHighestMatchSimilarity()
		{
			if (!this.HasMatches) {
				return 0;
			}

			float highestSimilarity = 0;

			foreach (Match match in this.Matches) {
				if (match.Similarity > highestSimilarity) {
					highestSimilarity = match.Similarity;
				}
			}

			return highestSimilarity;
		}

		/*
		============================================
		Accessor
		============================================
		*/

		#region Accessor

		public string LocalImageFilePath { get; set; }
		public bool Searched { get; set; }

		/// <summary>
		/// True when the last search attempt was rejected by the search engine's rate
		/// limit (or a transient HTTP error like 429/503), rather than genuinely
		/// returning no match. Such a result is NOT counted as "not found" and is left
		/// un-searched so it can be retried later.
		/// </summary>
		public bool RateLimited { get; set; }
		public List<Tag> Tags { get; set; }
		public List<Tag> Ignoreds { get; set; }
		public string ThumbPath { get; set; }
		public string Full { get; set; }
		public string HydrusFileId { get; set; }
		public ImmutableList<Match> Matches { get; set; }
		public List<Enum.TagSource> SelectedTagSources { get; set; }

		/// <summary>
		/// Returns all tags where Hidden is False.
		/// </summary>
		public IEnumerable<Tag> NonHiddenTags
		{
			get { return from tag in this.Tags where !tag.Hidden select tag; }
		}

		public uint CountNonHiddenTags
		{
			get
			{
				IEnumerable<Tag> nonHiddenTags = this.NonHiddenTags;
				uint count = 0;

				foreach (Tag tag in nonHiddenTags) {
					count++;
				}

				return count;
			}
		}

		public Match Match
		{
			get
			{
				if (!this.HasMatch) {
					return null;
				}

				return this.Matches[this.matchIndex];
			}
			set
			{
				this.matchIndex = this.Matches.IndexOf(value);
			}
		}

		public string Url
		{
			get { return this.Match != null ? this.Match.Url : null; }
		}

		public string PreviewUrl
		{
			get { return this.Match.PreviewUrl; }
		}

		public Enum.Source Source
		{
			get { return this.Match.Source; }
		}

		public IqdbApi.Enums.Rating Rating
		{
			get
			{
				if (this.overrideRating != IqdbApi.Enums.Rating.Unrated) {
					return this.overrideRating;
				}

				return this.Match.Rating;
			}
			set
			{
				this.overrideRating = value;
			}
		}

		/// <summary>
		/// The local image file.
		/// </summary>
		public Image Local
		{
			get { return this.local; }
			set { this.local = value; }
		}

		/// <summary>
		/// The found image from a booru.
		/// </summary>
		public Image Remote
		{
			get { return this.remote; }
			set { this.remote = value; }
		}

		/// <summary>
		/// A non-null preview URL means that the image was found on IQDB.
		/// </summary>
		public bool Found
		{
			get { return this.HasMatches && this.HasMatch; }
		}

		public bool HasMatches
		{
			get { return this.Matches != null && this.Matches.Count > 0; }
		}

		public bool HasMatch
		{
			get { return this.matchIndex >= 0; }
		}

		/// <summary>
		/// Check if we have tags.
		/// </summary>
		public bool HasTags
		{
			get { return this.Tags.Count > 0; }
		}

		/// <summary>
		/// Check if we have known tags or ignoreds tags.
		/// </summary>
		public bool HasTagsOrIgnoreds
		{
			get { return this.HasTags || this.Ignoreds.Count > 0; }
		}

		public bool HasWarnings
		{
			get { return this.warnings.Count > 0; }
		}

		/// <summary>
		/// UI-agnostic status used by the Files list. Replaces the WPF <c>Brush Foreground</c>
		/// getter; the web layer maps each value to a color.
		/// </summary>
		public Enum.ResultStatus Status
		{
			get
			{
				if (this.RateLimited) {
					return Enum.ResultStatus.RateLimited;
				}

				if (!this.Searched) {
					return Enum.ResultStatus.Unsearched;
				}

				if (this.HasWarnings) {
					return Enum.ResultStatus.Warning;
				}

				if (!this.Found) {
					return Enum.ResultStatus.NotFound;
				}

				// Booru image seems better than the local one, we should review this file
				if (this.IsRemoteBetterThanLocal) {
					return Enum.ResultStatus.RemoteBetter;
				}

				return Enum.ResultStatus.Found;
			}
		}

		public string Tooltip
		{
			get
			{
				// Warnings (incl. the rate-limit notice) should always surface, even
				// before a result is considered "searched".
				if (this.HasWarnings) {
					return "- " + string.Join("\n- ", this.warnings);
				}

				if (!this.Searched) {
					return null;
				}

				string usedSearchEngineName = "IQDB";

				if (this.UsedSearchEngine == Enum.SearchEngine.SauceNAO) {
					usedSearchEngineName = "SauceNAO";
				}

				if (!this.Found) {
					return "Not found on " + usedSearchEngineName;
				}

				string text = "Found on " + usedSearchEngineName + ", ";

				// Booru image seems better than the local one, we should review this file
				if (this.IsRemoteBetterThanLocal) {
					return text + "booru image seems better";
				}

				return text + "local image seems better";
			}
		}

		/// <summary>
		/// Try to determinate if the distant file is better than the local one.
		/// </summary>
		/// <returns>
		/// True for the found file, False for the local file.
		/// </returns>
		public bool IsRemoteBetterThanLocal
		{
			get
			{
				if (this.remote == null) {
					return false;
				}

				return this.remote.IsBetterThan(
					local,
					(Enum.ImageFileFormat)Options.Default.BetterImageRules_PreferedFileFormat,
					(Enum.ComparisonOperator)Options.Default.BetterImageRules_WidthComparisonOperator,
					(Enum.ComparisonOperator)Options.Default.BetterImageRules_HeightComparisonOperator,
					(Enum.ComparisonOperator)Options.Default.BetterImageRules_SizeComparisonOperator,
					Options.Default.BetterImageRules_SizeTolerancePercent
				);
			}
		}

		/// <summary>
		/// Text displayed in the listbox.
		/// </summary>
		public string Text
		{
			get
			{
				if (!this.Searched) {
					return this.LocalImageFilePath;
				}

				string parenthesisText = null;

				switch (Settings.Default.SearchedParenthesisValue) {
					case (byte)ParenthesisValue.NumberOfTags:
						parenthesisText = this.Tags.Count.ToString();
					break;
					case (byte)ParenthesisValue.NumberOfMatches:
						parenthesisText = this.HasMatches ? this.Matches.Count.ToString() : "0";
					break;
					case (byte)ParenthesisValue.MatchSource:
						parenthesisText = this.HasMatch ? this.Match.Source.ToString() : "unknown";
					break;
					case (byte)ParenthesisValue.MatchSimilarity:
						parenthesisText = (this.HasMatch ? ((int)this.Match.Similarity).ToString() : "0") + "%";
					break;
					case (byte)ParenthesisValue.HighestSimilarity:
						parenthesisText = ((int)this.GetHighestMatchSimilarity()).ToString() + "%";
					break;
				}

				if (parenthesisText == null) {
					return this.LocalImageFilePath;
				}

				return "(" + parenthesisText + ") " + this.LocalImageFilePath;
			}
		}

		/// <summary>
		/// An unavailable match means that the image is no longer available on the selected match's source page,
		/// because it was deleted, banned, or a lack of access rights prevents from obtaining the image's URL.
		/// Usually tags are still available but the image isn't displayed and there's no link to the full image.
		/// </summary>
		public bool Unavailable
		{
			get { return this.unavailable; }
			set { this.unavailable = value; }
		}

		/// <summary>
		/// Number of pages in an album.
		/// </summary>
		public ushort Pages
		{
			get { return this.pages; }
			set { this.pages = value; }
		}

		public string UploadedImageUrl
		{
			get; set;
		}

		public Enum.SearchEngine UsedSearchEngine
		{
			get; set;
		}

		#endregion Accessor
	}
}
