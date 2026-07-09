namespace Hatate.Tagging
{
	/// <summary>
	/// A tag predicted by the local AI model, paired with the model's confidence
	/// (0..1). Wraps the shared <see cref="Tag"/> so namespaces/colors/filtering all
	/// work identically to booru tags.
	/// </summary>
	public sealed class PredictedTag
	{
		public PredictedTag(Tag tag, float confidence)
		{
			this.Tag = tag;
			this.Confidence = confidence;
		}

		public Tag Tag { get; }
		public float Confidence { get; }

		public string Namespaced { get { return this.Tag.Namespaced; } }
	}
}
