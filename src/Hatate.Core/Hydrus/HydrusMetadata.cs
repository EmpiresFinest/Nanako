using Newtonsoft.Json.Linq;

namespace Hatate
{
	/// <summary>
	/// A single image's metadata as returned by the Hydrus client API.
	/// </summary>
	public class HydrusMetadata
	{
		private const string MIME_PNG = "image/png";
		private const string MIME_JPG = "image/jpg";
		private const string MIME_JPEG = "image/jpeg";
		private const string MIME_WEBP = "image/webp";
		private const string MIME_TIFF = "image/tiff";
		private const string MIME_GIF = "image/gif";
		private const string MIME_BMP = "image/bmp";

		public HydrusMetadata(JToken token)
		{
			JObject inner = token.Value<JObject>();

			this.FileId = inner.GetValue("file_id").ToString();
			this.Hash = inner.GetValue("hash").ToString();
			this.Mime = inner.GetValue("mime").ToString();

			int width;
			int height;
			long sizeInBytes;

			int.TryParse(inner.GetValue("width").ToString(), out width);
			int.TryParse(inner.GetValue("height").ToString(), out height);
			long.TryParse(inner.GetValue("size").ToString(), out sizeInBytes);

			this.Width = width;
			this.Height = height;
			this.SizeInBytes = sizeInBytes;
		}

		/*
		============================================
		Accessor
		============================================
		*/

		#region Accessor

		public string FileId { get; set; }
		public string Hash { get; set; }
		public string Mime { get; set; }
		public int Width { get; set; }
		public int Height { get; set; }
		public long SizeInBytes { get; set; }

		/// <summary>
		/// A still image we can decode directly from the full file (ImageSharp handles
		/// all of these, including the first frame of an animated GIF/WebP).
		/// </summary>
		public bool IsImage
		{
			get { return IsImageMime(this.Mime); }
		}

		/// <summary>A video file — no full-frame decode; use the Hydrus thumbnail frame instead.</summary>
		public bool IsVideo
		{
			get { return IsVideoMime(this.Mime); }
		}

		/// <summary>Anything we can produce a still reference frame for (image or video).</summary>
		public bool IsTaggable
		{
			get { return this.IsImage || this.IsVideo; }
		}

		/// <summary>True for the still-image mime types ImageSharp can decode.</summary>
		public static bool IsImageMime(string mime)
		{
			switch (mime) {
				case MIME_PNG:
				case MIME_JPG:
				case MIME_JPEG:
				case MIME_WEBP:
				case MIME_TIFF:
				case MIME_GIF:
				case MIME_BMP:
					return true;
				default:
					return false;
			}
		}

		/// <summary>True for video mime types (matched by the "video/" prefix).</summary>
		public static bool IsVideoMime(string mime)
		{
			return !string.IsNullOrEmpty(mime) && mime.StartsWith("video/", System.StringComparison.OrdinalIgnoreCase);
		}

		public string Extension
		{
			get
			{
				switch (this.Mime) {
					case MIME_PNG:  return "png";
					case MIME_JPG:  return "jpg";
					case MIME_JPEG:  return "jpg";
					case MIME_WEBP:  return "webp";
					case MIME_TIFF: return "tiff";
					case MIME_GIF:  return "gif";
					case MIME_BMP:  return "bmp";
					default: return "jpg";
				}
			}
		}

		#endregion Accessor
	}
}
