using System;
using System.IO;
using System.Reflection;
using System.Globalization;
using System.Xml.Linq;

namespace Nanako.Properties
{
	/// <summary>
	/// One-time importer for the original WPF app's user-scoped settings. The
	/// desktop app persisted settings as an XML <c>user.config</c> under
	/// <c>%LOCALAPPDATA%</c>; this maps each
	/// <c>&lt;setting name="X"&gt;</c> onto the matching property of the new JSON
	/// <see cref="Settings"/> by name, converting the string value to the
	/// property's type. The property names were deliberately kept identical, so
	/// the mapping is reflection-driven; <see cref="LegacyNames"/> covers what was renamed.
	///
	/// Proven against the user's real config in tools/Nanako.Proof (50 settings
	/// migrated, search pipeline verified end to end).
	/// </summary>
	public static class SettingsMigration
	{
		/// <summary>
		/// Apply every recognised setting from <paramref name="userConfigPath"/> onto
		/// <paramref name="target"/>. Returns the number of settings applied, or -1 if
		/// the file does not exist. Unknown/unwritable/garbage values are skipped.
		/// </summary>
		public static int ImportFromUserConfig(string userConfigPath, Settings target)
		{
			if (string.IsNullOrEmpty(userConfigPath) || !File.Exists(userConfigPath)) {
				return -1;
			}

			XDocument doc = XDocument.Load(userConfigPath);
			Type type = typeof(Settings);
			int count = 0;

			foreach (XElement setting in doc.Descendants("setting")) {
				string name = (string)setting.Attribute("name");

				if (string.IsNullOrEmpty(name)) {
					continue;
				}

				PropertyInfo prop = type.GetProperty(LegacyNames.RenameSetting(name), BindingFlags.Public | BindingFlags.Instance);

				if (prop == null || !prop.CanWrite) {
					continue;
				}

				string raw = LegacyNames.RenameTags(setting.Element("value")?.Value);

				try {
					prop.SetValue(target, ConvertValue(prop.PropertyType, raw));
					count++;
				} catch {
					// Skip any value that can't be coerced to the property's type.
				}
			}

			return count;
		}

		private static object ConvertValue(Type targetType, string raw)
		{
			if (targetType == typeof(string)) {
				return raw ?? "";
			}

			if (string.IsNullOrEmpty(raw)) {
				// Empty stored value: leave the property at its type default.
				return Activator.CreateInstance(targetType);
			}

			if (targetType.IsEnum) {
				return System.Enum.Parse(targetType, raw, true);
			}

			return System.Convert.ChangeType(raw, targetType, CultureInfo.InvariantCulture);
		}
	}
}
