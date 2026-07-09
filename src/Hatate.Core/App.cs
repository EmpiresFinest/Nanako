using System;
using System.IO;

namespace Hatate
{
	/// <summary>
	/// UI-free replacement for the WPF <c>App</c> class. The desktop app used
	/// <c>App</c> (a <c>System.Windows.Application</c>) as a global service locator
	/// holding the Hydrus client, source ordering and tag-namespace maps, plus
	/// path/clipboard/bitmap helpers. Here it is a plain static holder of the
	/// shared singletons and data-directory paths; all WPF-specific helpers
	/// (clipboard, BitmapImage, AskUser/MessageBox, crash handler) are dropped —
	/// those concerns move to the web layer.
	///
	/// For a single-user self-hosted tool this global state is acceptable; it can
	/// be migrated to proper dependency injection later if needed.
	/// </summary>
	public static class App
	{
		public const ushort RELEASE_NUMBER = 15;

		public const string GITHUB_REPOSITORY     = "/nostrenz/hatate-iqdb-tagger";
		public const string GITHUB_LATEST_RELEASE = "/releases/latest";

		public static HydrusApi hydrusApi = new HydrusApi();
		public static Sources sources = new Sources();
		public static TagNamespaces.SauceNao tagNamespaces = new TagNamespaces.SauceNao();

		/// <summary>
		/// Directory for working data (thumbnails, temp files). Configurable via the
		/// HATATE_DATA_DIR environment variable (e.g. a mapped volume in the
		/// container); defaults to a "data" folder next to the app.
		/// </summary>
		public static string DataDirectory { get; set; } =
			Environment.GetEnvironmentVariable("HATATE_DATA_DIR")
			?? Path.Combine(AppContext.BaseDirectory, "data");

		/// <summary>
		/// Directory holding installed local AI tagging models (each a subfolder with
		/// info.json + model.onnx/.ort + selected_tags.csv). Configurable via the
		/// HATATE_MODELS_DIR environment variable (a mapped volume in the container so
		/// large models persist across image updates); defaults to a "models" folder.
		/// </summary>
		public static string ModelsDirectory { get; set; } =
			Environment.GetEnvironmentVariable("HATATE_MODELS_DIR")
			?? Path.Combine(AppContext.BaseDirectory, "models");

		/// <summary>
		/// Initialize global state. Call once at startup.
		/// </summary>
		public static void Init()
		{
			sources.Init();
		}

		/*
		============================================
		Accessor
		============================================
		*/

		/// <summary>
		/// Full path to the thumbs folder (created if needed).
		/// </summary>
		public static string ThumbsDirPath
		{
			get { return GetFolderPath("thumbs"); }
		}

		/// <summary>
		/// Full path to the temp folder (created if needed).
		/// </summary>
		public static string TempDirPath
		{
			get { return GetFolderPath("temp"); }
		}

		/// <summary>
		/// A filename usable for writing a temporary PNG file.
		/// </summary>
		public static string TempPngFilePath
		{
			get { return Path.Combine(TempDirPath, DateTime.UtcNow.ToString("yyyyMMddHHmmssffff") + ".png"); }
		}

		/// <summary>
		/// Full URL to the GitHub repository.
		/// </summary>
		public static string RepositoryUrl
		{
			get { return "https://github.com" + GITHUB_REPOSITORY; }
		}

		/*
		============================================
		Private
		============================================
		*/

		private static string GetFolderPath(string sub)
		{
			string path = Path.Combine(DataDirectory, sub);

			if (!Directory.Exists(path)) {
				Directory.CreateDirectory(path);
			}

			// Callers historically concatenate a filename directly onto this string,
			// so keep the trailing separator that the WPF version's paths had.
			return path + Path.DirectorySeparatorChar;
		}
	}
}
