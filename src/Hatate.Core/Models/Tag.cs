using IComparable = System.IComparable;

namespace Hatate
{
	public class Tag : IComparable
	{
		public Tag(string value, string nameSpace=null, bool exclude=false)
		{
			this.Value = value;
			this.Namespace = nameSpace;
			this.Exclude = exclude;
			this.Source = Enum.TagSource.Undefined;
		}

		public Tag(string namespaced, bool parseNamespace)
		{
			if (namespaced.StartsWith("-")) {
				namespaced = namespaced.Substring(1);
				this.Exclude = true;
			}

			this.Value = namespaced;
			this.Namespace = null;
			this.Source = Enum.TagSource.Undefined;

			if (!parseNamespace) {
				return;
			}

			int index = namespaced.IndexOf(':');

			if (index == -1) {
				return;
			}

			this.Namespace = namespaced.Substring(0, index);
			this.Value = namespaced.Substring(index + 1);
		}

		/*
		============================================
		Public
		============================================
		*/

		#region Public

		/// <summary>
		/// This method allow comparison functions to be used on a List<Tag> like Sort().
		/// Tag's value will be sorted alphabeticaly but namespaced tags will be put before the others.
		/// </summary>
		/// <param name="obj"></param>
		/// <returns>
		/// -1: this.Value will be placed before tag.Value (example: a / b)
		///  1: this.Value will be placed after tag.Value (example: b / a)
		/// </returns>
		int IComparable.CompareTo(object obj)
		{
			Tag tag = (Tag)obj;

			if (!string.IsNullOrEmpty(this.Namespace) || !string.IsNullOrEmpty(tag.Namespace)) {
				return string.Compare(tag.Namespace, this.Namespace);
			}

			return string.Compare(this.Value, tag.Value);
		}

		/// <summary>
		/// Allows to asset equality between two Tag objects.
		/// </summary>
		/// <param name="obj"></param>
		/// <returns></returns>
		public override bool Equals(object obj)
		{
			Tag item = obj as Tag;

			if (item == null) {
				return false;
			}

			return this.Namespaced.Equals(item.Namespaced)
				&& this.Source.Equals(item.Source);
		}

		/// <summary>
		/// Allows to asset equality between two Tag objects.
		/// </summary>
		/// <returns></returns>
		public override int GetHashCode()
		{
			return (this.Namespaced + this.Source.ToString()).GetHashCode();
		}

		#endregion Public

		/*
		============================================
		Accessor
		============================================
		*/

		#region Accessor

		public bool Exclude { get; set; }
		public string Value { get; set; }
		public string Namespace { get; set; }
		public Enum.TagSource Source { get; set; }

		/// <summary>
		/// A tag can be set as hidden when its Source doesn't match the ones selected in the GUI.
		/// Hidden tags won't show up in the GUI and won't be sent to Hydrus.
		/// </summary>
		public bool Hidden { get; set; }

		/// <summary>
		/// Return in format "namespace:value".
		/// </summary>
		public string Namespaced
		{
			get
			{
				if (string.IsNullOrEmpty(this.Namespace)) {
					return (this.Exclude ? "-" : "") + this.Value;
				}

				return (this.Exclude ? "-" : "") + this.Namespace + ":" + this.Value;
			}
		}

		/// <summary>
		/// Return in format "the_value".
		/// </summary>
		public string Underscored
		{
			get { return this.Value.Replace(" ", "_");  }
		}

		/// <summary>
		/// Return in format "the value".
		/// </summary>
		public string Whitespaced
		{
			get { return this.Value.Replace("_", " "); }
		}

		/// <summary>
		/// Display color (hex) for the tag based on its namespace. Replaces the WPF
		/// <c>Brush Foreground</c> getter from the desktop app; the web UI maps this
		/// directly to CSS. Colors preserve the original brush choices.
		/// </summary>
		public string ColorHex
		{
			get
			{
				switch (this.Namespace) {
					case "series": return "#FF1493";    // DeepPink
					case "character": return "#32CD32";  // LimeGreen
					case "creator": return "#A52A2A";    // Brown
					case "meta": return "#FF8C00";       // DarkOrange
					case "rating": return "#778899";     // LightSlateGray
					default:
						if (this.Namespace == null) {
							return "#5F9EA0";            // CadetBlue
						}

						// Namespaced tag
						return "#72A0C1";                // rgb(114, 160, 193)
				}
			}
		}

		public string ToolTip
		{
			get { return "source: " + this.Source.ToString(); }
		}

		#endregion Accessor
	}
}
