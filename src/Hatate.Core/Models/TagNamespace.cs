namespace Hatate
{
	public class TagNamespace
	{
		public TagNamespace()
		{
		}

		// NOTE: the original WPF app also had a TagNamespace(TagNamespaceItem) constructor
		// that took a UI control. That coupling is dropped here; the web layer builds these
		// from configuration / the JSON-persisted namespace map instead.

		public TagNamespace(string nameSpace)
		{
			this.Namespace = nameSpace;
			this.Enabled = true;
		}

		/*
		============================================
		Accessor
		============================================
		*/

		public bool Enabled
		{
			get; set;
		}

		public string Namespace
		{
			get; set;
		}
	}
}
