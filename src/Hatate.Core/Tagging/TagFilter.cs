using System;
using System.Collections.Generic;
using System.IO;

namespace Hatate.Tagging
{
	/// <summary>
	/// Reusable tag whitelist/blocklist, matching the semantics of the main lookup
	/// flow's <c>IsTagAllowed</c>/<c>IsTagInIgnoreds</c> (SearchService). Entries use
	/// the same syntax: "namespace:*" (any tag in that namespace), "namespace:value"
	/// (exact), or bare "value". The AI tagger uses its own independent files so it
	/// can be tuned separately from the booru flow.
	/// </summary>
	public sealed class TagFilter
	{
		private readonly List<string> alloweds;
		private readonly List<string> ignoreds;

		public TagFilter(IEnumerable<string> alloweds, IEnumerable<string> ignoreds)
		{
			this.alloweds = alloweds != null ? new List<string>(alloweds) : new List<string>();
			this.ignoreds = ignoreds != null ? new List<string>(ignoreds) : new List<string>();
		}

		/// <summary>Load a filter from two files in the config directory (missing = empty).</summary>
		public static TagFilter LoadFromConfig(string allowedsFileName, string ignoredsFileName)
		{
			return new TagFilter(
				ReadLines(Path.Combine(Properties.Settings.ConfigDirectory, allowedsFileName)),
				ReadLines(Path.Combine(Properties.Settings.ConfigDirectory, ignoredsFileName)));
		}

		private static List<string> ReadLines(string path)
		{
			return File.Exists(path) ? new List<string>(File.ReadAllLines(path)) : new List<string>();
		}

		/// <summary>
		/// When <paramref name="useWhitelist"/> is false every tag is allowed. When true,
		/// an enabled-but-empty whitelist allows nothing; otherwise a tag is kept only if
		/// it matches an allowed entry.
		/// </summary>
		public bool IsAllowed(Tag tag, bool useWhitelist)
		{
			if (!useWhitelist) {
				return true;
			}

			if (this.alloweds.Count == 0) {
				return false;
			}

			foreach (string entry in this.alloweds) {
				if (string.IsNullOrWhiteSpace(entry)) {
					continue;
				}

				string trimmed = entry.Trim();

				// Namespace wildcard, e.g. "creator:*"
				if (trimmed.EndsWith(":*")) {
					string nameSpace = trimmed.Substring(0, trimmed.Length - 2);

					if (tag.Namespace == nameSpace) {
						return true;
					}

					continue;
				}

				// Exact match on "namespace:value" or bare "value"
				if (trimmed == tag.Namespaced) {
					return true;
				}
			}

			return false;
		}

		public bool IsIgnored(Tag tag)
		{
			return this.ignoreds.Count > 0 && this.ignoreds.Contains(tag.Namespaced);
		}
	}
}
