namespace Hatate
{
	public class Image
	{
		/*
		Public
		*/

		public bool IsBetterThan(
			Image other,
			Enum.ImageFileFormat preferedFormat = Enum.ImageFileFormat.Unknown,
			Enum.ComparisonOperator widthOperator = Enum.ComparisonOperator.None,
			Enum.ComparisonOperator heightOperator = Enum.ComparisonOperator.None,
			Enum.ComparisonOperator sizeOperator = Enum.ComparisonOperator.None
		)
		{
			// Dominance rule: this image (the remote match) counts as "better" only if
			// it wins on at least one enabled criterion AND is not worse on any of them.
			// This avoids treating e.g. a larger-but-more-compressed image as an upgrade.
			// A criterion is skipped when its operator is None or the value is unknown.
			bool anyBetter = false;
			bool anyWorse = false;

			if (preferedFormat != Enum.ImageFileFormat.Unknown && this.Format != Enum.ImageFileFormat.Unknown) {
				if (this.Format == preferedFormat && other.Format != preferedFormat) {
					anyBetter = true;
				} else if (this.Format != preferedFormat && other.Format == preferedFormat) {
					anyWorse = true;
				}
			}

			if (widthOperator != Enum.ComparisonOperator.None && this.Width > 0 && other.Width > 0) {
				sbyte c = this.Compare(this.Width, other.Width, widthOperator);
				if (c > 0) { anyBetter = true; } else if (c < 0) { anyWorse = true; }
			}

			if (heightOperator != Enum.ComparisonOperator.None && this.Height > 0 && other.Height > 0) {
				sbyte c = this.Compare(this.Height, other.Height, heightOperator);
				if (c > 0) { anyBetter = true; } else if (c < 0) { anyWorse = true; }
			}

			if (sizeOperator != Enum.ComparisonOperator.None && this.SizeInBytes > 0 && other.SizeInBytes > 0) {
				sbyte c = this.Compare(this.SizeInBytes, other.SizeInBytes, sizeOperator);
				if (c > 0) { anyBetter = true; } else if (c < 0) { anyWorse = true; }
			}

			return anyBetter && !anyWorse;
		}

		/*
		Private
		*/

		private sbyte Compare(long value1, long value2, Enum.ComparisonOperator op)
		{
			if (op == Enum.ComparisonOperator.LessThan) {
				if (value1 < value2) return 1;
				if (value1 > value2) return -1;

				return 0;
			}

			if (op == Enum.ComparisonOperator.GreaterThan) {
				if (value1 > value2) return 1;
				if (value1 < value2) return -1;

				return 0;
			}

			if (op == Enum.ComparisonOperator.Equal) {
				if (value1 == value2) return 1;

				return -1;
			}

			if (op == Enum.ComparisonOperator.LessOrEqualThan) {
				if (value1 <= value2) return 1;

				return -1;
			}

			if (op == Enum.ComparisonOperator.GreaterOrEqualThan) {
				if (value1 >= value2) return 1;

				return -1;
			}

			return 0;
		}

		/*
		Accessor
		*/

		#region Accessor

		public int Width { get; set; }
		public int Height { get; set; }
		public long SizeInBytes { get; set; }
		public Enum.ImageFileFormat Format { get; set; }
		public string Hash { get; set; }

		public string FormatFromMimeType
		{
			set
			{
				switch (value) {
					case "image/jpg": this.Format = Enum.ImageFileFormat.JPEG; break;
					case "image/jpeg": this.Format = Enum.ImageFileFormat.JPEG; break;
					case "image/png": this.Format = Enum.ImageFileFormat.PNG; break;
					case "image/bmp": this.Format = Enum.ImageFileFormat.BMP; break;
					case "image/webp": this.Format = Enum.ImageFileFormat.WEBP; break;
					case "image/tiff": this.Format = Enum.ImageFileFormat.TIFF; break;
				}
			}
		}

		public string FormatFromFileExtension
		{
			set
			{
				switch (value) {
					case "jpg": this.Format = Enum.ImageFileFormat.JPEG; break;
					case "jpeg": this.Format = Enum.ImageFileFormat.JPEG; break;
					case "png": this.Format = Enum.ImageFileFormat.PNG; break;
					case "bmp": this.Format = Enum.ImageFileFormat.BMP; break;
					case "webp": this.Format = Enum.ImageFileFormat.WEBP; break;
					case "tiff": this.Format = Enum.ImageFileFormat.TIFF; break;
				}
			}
		}

		#endregion Accessor
	}
}
