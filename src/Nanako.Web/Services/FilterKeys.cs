using System;
using System.Collections.Generic;
using System.Linq;
using Options = Nanako.Properties.Settings;

namespace Nanako.Web.Services
{
	/// <summary>
	/// Key handling for the archive/delete filter's quick tags: normalising browser key
	/// names, showing them, and knowing which keys the filter already uses.
	/// </summary>
	public static class FilterKeys
	{
		// The filter's built-in keys (KeyboardEvent.key, normalised) and what they do.
		private static readonly Dictionary<string, string> BuiltIn = new Dictionary<string, string>(StringComparer.Ordinal) {
			["ArrowRight"] = "archive", ["a"] = "archive",
			["ArrowLeft"] = "delete", ["d"] = "delete", ["Delete"] = "delete",
			["ArrowUp"] = "skip", ["s"] = "skip",
			["ArrowDown"] = "undo", ["z"] = "undo", ["Backspace"] = "undo",
			["f"] = "favorite", ["i"] = "info", ["t"] = "jump to the tag box",
			["g"] = "local AI scan", ["l"] = "LLM scan",
			["."] = "next comic page", ["PageDown"] = "next comic page",
			[","] = "previous comic page", ["PageUp"] = "previous comic page",
		};

		// Keys that can't be bound: they leave the filter, commit, or move focus.
		private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.Ordinal) {
			"Escape", "Enter", "Tab", "Shift", "Control", "Alt", "Meta", "AltGraph", "CapsLock",
			"Dead", "Unidentified", "Process",
		};

		/// <summary>Single characters compare case-insensitively; named keys as-is.</summary>
		public static string Normalize(string key)
		{
			if (string.IsNullOrEmpty(key)) {
				return "";
			}

			return key.Length == 1 ? key.ToLowerInvariant() : key;
		}

		public static bool CanBind(string key)
		{
			return !string.IsNullOrEmpty(key) && !Reserved.Contains(key);
		}

		/// <summary>What the filter normally does with this key, or null.</summary>
		public static string BuiltInAction(string key)
		{
			return BuiltIn.TryGetValue(Normalize(key), out string action) ? action : null;
		}

		/// <summary>Short label for a key: "PgDn", "→", "Space", "R".</summary>
		public static string Display(string key)
		{
			switch (key ?? "") {
				case "": return "";
				case " ": return "Space";
				case "PageDown": return "PgDn";
				case "PageUp": return "PgUp";
				case "ArrowRight": return "→";
				case "ArrowLeft": return "←";
				case "ArrowUp": return "↑";
				case "ArrowDown": return "↓";
				case "Insert": return "Ins";
				case "Delete": return "Del";
				default: return key.Length == 1 ? key.ToUpperInvariant() : key;
			}
		}

		/// <summary>The configured quick tag bound to this key, or null.</summary>
		public static Options.FilterQuickTag Match(string key)
		{
			string wanted = Normalize(key);

			if (wanted.Length == 0) {
				return null;
			}

			return (Options.Default.FilterQuickTags ?? new List<Options.FilterQuickTag>())
				.FirstOrDefault(q => !string.IsNullOrWhiteSpace(q.Tag) && Normalize(q.Key) == wanted);
		}
	}
}
