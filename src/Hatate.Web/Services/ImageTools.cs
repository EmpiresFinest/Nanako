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
			using (var image = SixLabors.ImageSharp.Image.Load(bytes)) {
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
	}
}
