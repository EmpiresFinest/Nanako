namespace Nanako.Enum
{
	public enum TagSource : byte
	{
		Undefined = 0,
		Booru = 1, // Added from parsing a booru page
		Nanako = 2, // Added by Nanako ("found", "not found", "tagged", ...)
		User = 3, // Added manually by the user
		SearchEngine = 4 // Added by parsing the search engine's results page
	}
}
