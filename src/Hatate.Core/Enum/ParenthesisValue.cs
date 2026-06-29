namespace Hatate
{
	/// <summary>
	/// What to display in parentheses before a searched file's path in the list.
	/// (Originally declared in the WPF Option window; extracted to Core.)
	/// </summary>
	public enum ParenthesisValue : byte
	{
		NumberOfTags = 1,
		NumberOfMatches,
		MatchSource,
		MatchSimilarity,
		HighestSimilarity
	}
}
