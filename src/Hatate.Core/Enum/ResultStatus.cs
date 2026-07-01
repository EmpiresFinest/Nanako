namespace Hatate.Enum
{
	/// <summary>
	/// UI-agnostic status of a Result, replacing the WPF <c>Brush Foreground</c> getter
	/// from the desktop app. The web layer maps this to a color:
	/// Unsearched=gray, Warning=orange, NotFound=red, RemoteBetter=yellow, Found=green.
	/// </summary>
	public enum ResultStatus : byte
	{
		Unsearched,
		Warning,
		NotFound,
		RemoteBetter,
		Found,
		RateLimited
	}
}
