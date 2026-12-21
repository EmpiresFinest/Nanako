using System;
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Nanako.Properties
{
	/// <summary>
	/// The one place that still knows the project's former name. Installs from before the
	/// rename have it in their saved settings and on files in Hydrus; this converts the
	/// settings, and supplies the prefix for the tool that renames the tags in Hydrus.
	/// Can be deleted once every install has been upgraded.
	/// </summary>
	public static class LegacyNames
	{
		public const string OldTagPrefix = "hatate:";
		public const string NewTagPrefix = "nanako:";

		private const string OldTagSourceSetting = "TagSource_Hatate";

		// The prefix at the start of a tag, wherever the tag sits in the text ("-hatate:found",
		// "a, hatate:found"). Not a host:port or part of a URL or longer word.
		private static readonly Regex OldTag = new Regex(@"(?<![\w/.:@])hatate:(?!\d)", RegexOptions.IgnoreCase);

		public static string RenameTags(string text)
		{
			return string.IsNullOrEmpty(text) ? text : OldTag.Replace(text, NewTagPrefix);
		}

		public static string RenameSetting(string name)
		{
			return name == OldTagSourceSetting ? nameof(Settings.TagSource_Nanako) : name;
		}

		/// <summary>
		/// Convert a settings.json saved before the rename, plus the whitelist / ignored-tag
		/// files next to it, and return the settings text to load. Every old file carries the
		/// old setting name and no new one does, so this runs exactly once. The originals are
		/// kept as *.before-rename.
		/// </summary>
		public static string UpgradeConfig(string settingsPath, string json)
		{
			if (!json.Contains("\"" + OldTagSourceSetting + "\"")) {
				return json;
			}

			JObject settings;

			// Dates stay plain strings: only names and tags may change here.
			using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None }) {
				settings = JObject.Load(reader);
			}

			JProperty source = settings.Property(OldTagSourceSetting);

			if (source == null) {
				return json;
			}

			source.Replace(new JProperty(nameof(Settings.TagSource_Nanako), source.Value));

			foreach (JToken token in settings.Descendants()) {
				if (token is JValue value && value.Type == JTokenType.String) {
					value.Value = RenameTags((string)value.Value);
				}
			}

			settings[nameof(Settings.TagRenamePending)] = true;
			string upgraded = settings.ToString(Formatting.Indented);

			try {
				string directory = Path.GetDirectoryName(settingsPath);

				foreach (string name in new[] { "alloweds.txt", "ignoreds.txt", "ai_alloweds.txt", "ai_ignoreds.txt" }) {
					string path = Path.Combine(directory, name);

					if (File.Exists(path)) {
						string text = File.ReadAllText(path);
						ReplaceFile(path, text, RenameTags(text));
					}
				}

				// Last, because it is what marks the upgrade as done.
				ReplaceFile(settingsPath, json, upgraded);
			} catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
				// Not writable: run with the converted settings and try again next start.
				Console.WriteLine("[Nanako] Could not save the renamed settings: " + e.Message);
			}

			return upgraded;
		}

		private static void ReplaceFile(string path, string before, string after)
		{
			if (before == after) {
				return;
			}

			string backup = path + ".before-rename";

			if (!File.Exists(backup)) {
				File.Copy(path, backup);
			}

			// Written beside the original and swapped in, so a crash can't truncate it.
			string temp = path + ".tmp";
			File.WriteAllText(temp, after);
			File.Move(temp, path, true);
		}
	}
}
