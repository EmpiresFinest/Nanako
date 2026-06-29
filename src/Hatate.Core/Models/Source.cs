namespace Hatate
{
	public class Source
	{
		public Source()
		{
		}

		// NOTE: the original WPF app also had a Source(SourceItem) constructor that took a
		// UI control. That coupling is dropped here; the web layer builds Source instances
		// from configuration DTOs instead.

		public Source(Enum.Source source, sbyte ordering)
		{
			this.Value = source;
			this.Ordering = (byte)System.Math.Abs(ordering);
			this.Enabled = ordering >= 0;
			this.GetTags = true;
		}

		/*
		============================================
		Accessor
		============================================
		*/

		public Enum.Source Value
		{
			get; set;
		}

		public byte Ordering
		{
			get; set;
		}

		public bool Enabled
		{
			get; set;
		}

		public bool GetTags
		{
			get; set;
		}
	}
}
