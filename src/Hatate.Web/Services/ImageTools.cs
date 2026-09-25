using System.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;

namespace Hatate.Web.Services
{
	/// <summary>Shared ImageSharp helpers for re-encoding Hydrus files on the fly.</summary>
	public static class ImageTools
	{
		/// <summary>
		/// Decode an image, flatten any transparency onto <paramref name="background"/>
		/// (white by default — JPEG has no alpha, so transparent PNGs would otherwise turn
		/// into black blobs), shrink it to fit maxEdge×maxEdge when larger, and re-encode as
		/// JPEG. Throws when the bytes can't be decoded.
		/// </summary>
		public static byte[] DownscaleToJpeg(byte[] bytes, int maxEdge, int quality = 90, SixLabors.ImageSharp.Color? background = null)
		{
			using (var image = LoadFitting(bytes, maxEdge)) {
				SixLabors.ImageSharp.Color fill = background ?? SixLabors.ImageSharp.Color.White;

				image.Mutate(x => {
					x.BackgroundColor(fill);

					if (image.Width > maxEdge || image.Height > maxEdge) {
						x.Resize(new ResizeOptions {
							Mode = ResizeMode.Max,
							Size = new SixLabors.ImageSharp.Size(maxEdge, maxEdge),
						});
					}
				});

				using (var ms = new MemoryStream()) {
					image.SaveAsJpeg(ms, new JpegEncoder { Quality = quality });
					return ms.ToArray();
				}
			}
		}

		/// <summary>
		/// Decode an image no larger than maxEdge on its longest side. Asking the decoder
		/// for the target size up front (JPEG decodes at reduced scale) means a 60 MP photo
		/// never has to exist in memory at full resolution just to be shrunk.
		/// </summary>
		public static SixLabors.ImageSharp.Image LoadFitting(byte[] bytes, int maxEdge)
		{
			var options = new SixLabors.ImageSharp.Formats.DecoderOptions();

			try {
				SixLabors.ImageSharp.ImageInfo info = SixLabors.ImageSharp.Image.Identify(bytes);

				if (maxEdge > 0 && (info.Width > maxEdge || info.Height > maxEdge)) {
					options = new SixLabors.ImageSharp.Formats.DecoderOptions {
						TargetSize = new SixLabors.ImageSharp.Size(maxEdge, maxEdge),
					};
				}
			} catch {
				// Let Load report the real problem.
			}

			return SixLabors.ImageSharp.Image.Load(options, bytes);
		}
	}
}
