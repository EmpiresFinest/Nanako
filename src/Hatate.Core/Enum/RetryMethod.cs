namespace Hatate
{
	/// <summary>
	/// How to retry a search when a file isn't found.
	/// (Originally declared in the WPF Option window; extracted to Core.)
	/// </summary>
	public enum RetryMethod : byte
	{
		DontRetry,
		SameEngine,
		OtherEngine
	}
}
