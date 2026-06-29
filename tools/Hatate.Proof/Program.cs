using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Globalization;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using Hatate;
using Options = Hatate.Properties.Settings;

namespace Hatate.Proof
{
	/// <summary>
	/// READ-ONLY integration proof. Steps:
	///   1. Migrate the user's real WPF settings (from their saved user.config) into
	///      a settings.json under a scratch config dir, via reflection.
	///   2. Query the live Hydrus instance for the workflow tag (hatate:processing).
	///   3. Download a few thumbnails, run the ported search pipeline on them.
	///   4. Print, per image, what a write-back WOULD do — without sending anything.
	///
	/// Nothing is written back to Hydrus: SearchService.EnableHydrusWriteback stays
	/// false and no SendTags/AssociateUrl/SendUrl call is made.
	/// </summary>
	internal static class Program
	{
		// How many images to actually search, to keep the proof quick and gentle.
		private const int MaxImagesToSearch = 6;
		private const string WorkflowTag = "hatate:processing";

		private static async Task<int> Main(string[] args)
		{
			string userConfigPath = args.Length > 0
				? args[0]
				: @"C:\Users\dom\AppData\Local\Hatate\Hatate.exe_Url_2xbcfy2i4gjljoenh3a3unoqmhon54mk\1.0.0.0\user.config";

			string scratch = Path.Combine(Path.GetTempPath(), "hatate-proof");
			Directory.CreateDirectory(scratch);

			Options.ConfigDirectory = scratch;
			App.DataDirectory = scratch;

			Console.WriteLine("=== Hatate .NET 8 integration proof (READ-ONLY) ===");
			Console.WriteLine("Config/data scratch dir: " + scratch);
			Console.WriteLine();

			// --- 1. Migrate settings -------------------------------------------------
			int migrated = MigrateSettings(userConfigPath);
			Options.Default.Save();
			Console.WriteLine($"Migrated {migrated} settings from user.config -> {Options.FilePath}");
			Console.WriteLine($"Hydrus host: {Options.Default.HydrusApiHost}");
			Console.WriteLine($"Search engine: {(Enum.SearchEngine)Options.Default.SearchEngine}, Similarity>={Options.Default.Similarity}, ParseTags={Options.Default.ParseTags}");
			Console.WriteLine($"Auto-send behaviour: {(Enum.HydrusAutoSendBehaviour)Options.Default.Hydrus_AutoSendBehaviour} (writeback is force-disabled for this proof regardless)");
			Console.WriteLine();

			App.Init();

			// --- 2. Connectivity check ----------------------------------------------
			Console.WriteLine("Checking Hydrus API reachability...");
			var services = await App.hydrusApi.GetServices();

			if (App.hydrusApi.Unreachable || services == null) {
				Console.WriteLine("FAILED to reach Hydrus API: " + App.hydrusApi.LastErrorMessage);
				return 1;
			}

			Console.WriteLine("Hydrus API reachable.");
			Console.WriteLine();

			// --- 3. Query the workflow tag ------------------------------------------
			Console.WriteLine($"Querying for tag \"{WorkflowTag}\" (inboxOnly={Options.Default.HydrusQuery_InboxOnly})...");
			JArray fileIds = await App.hydrusApi.SearchFiles(new[] { WorkflowTag }, Options.Default.HydrusQuery_InboxOnly, false);

			// Fall back to a non-inbox-restricted query if nothing came back
			if ((fileIds == null || fileIds.Count < 1) && Options.Default.HydrusQuery_InboxOnly) {
				Console.WriteLine("  No inbox matches; retrying without the inbox restriction...");
				fileIds = await App.hydrusApi.SearchFiles(new[] { WorkflowTag }, false, false);
			}

			if (App.hydrusApi.Unreachable) {
				Console.WriteLine("FAILED during search: " + App.hydrusApi.LastErrorMessage);
				return 1;
			}

			if (fileIds == null || fileIds.Count < 1) {
				Console.WriteLine($"No files are currently tagged \"{WorkflowTag}\". Pipeline reached Hydrus fine; nothing to search.");
				return 0;
			}

			Console.WriteLine($"Found {fileIds.Count} file(s) with that tag. Will search the first {Math.Min(MaxImagesToSearch, fileIds.Count)}.");
			Console.WriteLine();

			JArray limitedIds = new JArray(fileIds.Take(MaxImagesToSearch));
			JArray metas = await App.hydrusApi.GetFilesMetadata(limitedIds);

			if (metas == null || metas.Count < 1) {
				Console.WriteLine("Could not fetch file metadata.");
				return 1;
			}

			// --- 4. Build results from Hydrus metadata + thumbnails -----------------
			var results = new List<Result>();

			foreach (JToken token in metas) {
				var meta = new HydrusMetadata(token);

				if (!meta.IsImage) {
					Console.WriteLine($"  Skipping non-image ({meta.Mime}).");
					continue;
				}

				string thumbPath = await App.hydrusApi.DownloadThumbnailAsync(meta, App.ThumbsDirPath);
				var result = new Result(thumbPath);
				result.SetHydrusMetadata(meta);
				results.Add(result);
			}

			Console.WriteLine($"Prepared {results.Count} image(s). Running searches...");
			Console.WriteLine();

			// --- 5. Run the ported search pipeline (writeback OFF) ------------------
			var search = new SearchService();
			search.EnableHydrusWriteback = false; // hard read-only
			search.StatusChanged += s => Console.WriteLine("    [status] " + s);

			await search.RunAsync(results);

			Console.WriteLine();
			Console.WriteLine("=== RESULTS — what a write-back WOULD do (nothing was sent) ===");
			Console.WriteLine();

			int idx = 0;
			foreach (var r in results) {
				idx++;
				ReportResult(idx, r);
			}

			Console.WriteLine("Done. No tags or URLs were sent to Hydrus.");
			return 0;
		}

		private static void ReportResult(int idx, Result r)
		{
			Console.WriteLine($"--- Image {idx} (Hydrus hash {Truncate(r.Local?.Hash, 12)}) ---");
			Console.WriteLine($"  Local : {r.Local?.Width}x{r.Local?.Height}, {Bytes(r.Local?.SizeInBytes)}, {r.Local?.Format}");
			PrintRawMatches(r);

			if (!r.Found || !r.HasMatch) {
				Console.WriteLine($"  Result: NOT FOUND (searched with {r.UsedSearchEngine}). A manual send would do nothing.");
				PrintWarnings(r);
				Console.WriteLine();
				return;
			}

			Console.WriteLine($"  Match : source={r.Source}, similarity={r.Match.Similarity}%, engine={r.UsedSearchEngine}");
			Console.WriteLine($"  URL   : {r.Url}");

			if (r.Remote != null) {
				Console.WriteLine($"  Remote: {r.Remote.Width}x{r.Remote.Height}, {Bytes(r.Remote.SizeInBytes)}, {r.Remote.Format}" + (r.Unavailable ? "  (UNAVAILABLE on source page)" : ""));
			}

			var tags = r.NonHiddenTags.ToList();
			Console.WriteLine($"  Tags  : {tags.Count} would be sent" + (tags.Count > 0 ? ": " + string.Join(", ", tags.Take(12).Select(t => t.Namespaced)) + (tags.Count > 12 ? ", ..." : "") : ""));

			// The decision the review UI will offer (mirrors HandleAutoSendToHydrus mapping)
			if (r.IsRemoteBetterThanLocal) {
				Console.WriteLine($"  PLAN  : CASE 2 - remote is better -> would SEND URL ONLY so Hydrus re-downloads + tags itself.");
				if (r.Unavailable) {
					Console.WriteLine($"          (but image is unavailable on the source page, so the URL send would be skipped)");
				}
			} else {
				Console.WriteLine($"  PLAN  : CASE 1 - our copy is as-good-or-better -> would ADD TAGS + ASSOCIATE URL to existing hash {Truncate(r.Local?.Hash, 12)} (never imports).");
			}

			PrintWarnings(r);
			Console.WriteLine();
		}

		/// <summary>
		/// Dump the raw matches the last-run engine returned, BEFORE the similarity
		/// threshold is applied. This distinguishes "engine returned nothing" (a
		/// possible porting bug) from "engine returned matches but all below the
		/// configured threshold" (working correctly, just not a confident match).
		/// </summary>
		private static void PrintRawMatches(Result r)
		{
			if (!string.IsNullOrEmpty(r.UploadedImageUrl)) {
				Console.WriteLine($"  Upload: {r.UploadedImageUrl}");
			}

			int count = r.HasMatches ? r.Matches.Count : 0;
			Console.WriteLine($"  Raw   : {r.UsedSearchEngine} returned {count} raw match(es) (threshold is {Options.Default.Similarity}%)");

			if (count > 0) {
				foreach (var m in r.Matches.OrderByDescending(x => x.Similarity).Take(5)) {
					Console.WriteLine($"            - {m.Similarity,5}%  {m.Source,-16} {m.Url}");
				}
			}
		}

		private static void PrintWarnings(Result r)
		{
			if (r.HasWarnings) {
				Console.WriteLine("  WARN  : " + r.Tooltip);
			}
		}

		/// <summary>
		/// Apply each &lt;setting&gt; from the saved WPF user.config onto Options.Default
		/// by matching the property name and converting the string value to the
		/// property's type. Doubles as the eventual one-time migration path.
		/// </summary>
		private static int MigrateSettings(string userConfigPath)
		{
			if (!File.Exists(userConfigPath)) {
				Console.WriteLine("WARNING: user.config not found at " + userConfigPath + " — running on defaults.");
				return 0;
			}

			XDocument doc = XDocument.Load(userConfigPath);
			Type t = typeof(Options);
			int count = 0;

			foreach (XElement setting in doc.Descendants("setting")) {
				string name = (string)setting.Attribute("name");
				if (string.IsNullOrEmpty(name)) {
					continue;
				}

				XElement valueEl = setting.Element("value");
				string raw = valueEl?.Value;

				PropertyInfo prop = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
				if (prop == null || !prop.CanWrite) {
					continue;
				}

				try {
					object converted = ConvertValue(prop.PropertyType, raw);
					prop.SetValue(Options.Default, converted);
					count++;
				} catch (Exception ex) {
					Console.WriteLine($"  (could not migrate \"{name}\": {ex.Message})");
				}
			}

			return count;
		}

		private static object ConvertValue(Type target, string raw)
		{
			if (target == typeof(string)) {
				return raw ?? "";
			}

			if (string.IsNullOrEmpty(raw)) {
				// Leave numeric/bool/enum at their default when the stored value is empty
				return Activator.CreateInstance(target);
			}

			if (target.IsEnum) {
				return System.Enum.Parse(target, raw, true);
			}

			return System.Convert.ChangeType(raw, target, CultureInfo.InvariantCulture);
		}

		private static string Truncate(string s, int n)
		{
			if (string.IsNullOrEmpty(s)) return "(none)";
			return s.Length <= n ? s : s.Substring(0, n);
		}

		private static string Bytes(long? b)
		{
			if (b == null || b == 0) return "? bytes";
			double v = b.Value;
			string[] units = { "B", "KB", "MB", "GB" };
			int u = 0;
			while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
			return $"{v:0.#} {units[u]}";
		}
	}
}
