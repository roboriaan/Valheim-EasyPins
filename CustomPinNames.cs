using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RCGaming
{
    /// <summary>
    /// Player-defined pin names, one per item type, kept in a plain text file next to the BepInEx
    /// config file. Deliberately not stored in RCGaming.EasyPins.cfg: BepInEx rewrites that file
    /// and owns its structure, while this is a list the player may want to edit by hand.
    ///
    /// File format (TAB separated, '#' starts a comment):
    ///     pickable:$item_thistle	Thistle field
    ///     mine:MineRock_Tin	Tin by the shore
    /// </summary>
    internal static class CustomPinNames
    {
        /// <summary>Longest pin name the player may enter.</summary>
        internal const int MaxNameLength = 40;

        private const string fileName = "RCGaming.EasyPins.customnames.txt";

        private static readonly Dictionary<string, string> names =
            new Dictionary<string, string>(StringComparer.Ordinal);

        private static string filePath;

        /// <summary>Number of items with a custom name, for logging.</summary>
        internal static int Count
        {
            get { return names.Count; }
        }

        internal static string FilePath
        {
            get { return filePath; }
        }

        internal static void Load(string configDirectory)
        {
            names.Clear();
            filePath = Path.Combine(configDirectory, fileName);

            try
            {
                if (!File.Exists(filePath)) return;

                int invalid = 0;
                foreach (string line in File.ReadAllLines(filePath))
                {
                    if (line.Length == 0 || line[0] == '#') continue;

                    int separator = line.IndexOf('\t');
                    if (separator <= 0)
                    {
                        invalid++;
                        continue;
                    }

                    string key = line.Substring(0, separator).Trim();
                    string name = Sanitize(line.Substring(separator + 1));
                    if (key.Length == 0 || name.Length == 0)
                    {
                        invalid++;
                        continue;
                    }

                    names[key] = name;
                }

                EasyPins.LogInfo("Loaded " + names.Count + " custom pin name(s) from " + filePath +
                                 (invalid > 0 ? " (" + invalid + " line(s) ignored)" : ""));
            }
            catch (Exception e)
            {
                EasyPins.LogWarning("Could not read " + filePath + ": " + e.Message);
            }
        }

        /// <summary>The custom name for the key, or the game's own name when there is none.</summary>
        internal static string Get(string key, string defaultName)
        {
            string name;
            if (!string.IsNullOrEmpty(key) && names.TryGetValue(key, out name)) return name;
            return defaultName;
        }

        /// <summary>Stores a custom name. Returns false when nothing changed.</summary>
        internal static bool Set(string key, string name)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(name)) return false;

            string existing;
            if (names.TryGetValue(key, out existing) && existing == name) return false;

            names[key] = name;
            Save();
            return true;
        }

        /// <summary>Drops the custom name, so the game's own name is used again.</summary>
        internal static bool Clear(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            if (!names.Remove(key)) return false;

            Save();
            return true;
        }

        /// <summary>
        /// Makes text safe to store and to show as a single-line pin name: tabs and line breaks
        /// become spaces, control characters are dropped, and the result is trimmed and shortened
        /// to <see cref="MaxNameLength"/> characters.
        /// </summary>
        internal static string Sanitize(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            StringBuilder sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r' || c == '\n' || c == '\t')
                {
                    sb.Append(' ');
                }
                else if (!char.IsControl(c))
                {
                    sb.Append(c);
                }
            }

            string result = sb.ToString().Trim();
            if (result.Length > MaxNameLength)
            {
                int length = MaxNameLength;
                // Don't cut a surrogate pair in half.
                if (char.IsHighSurrogate(result[length - 1])) length--;
                result = result.Substring(0, length).Trim();
            }

            return result;
        }

        private static void Save()
        {
            if (filePath == null) return;

            try
            {
                List<string> keys = new List<string>(names.Keys);
                keys.Sort(StringComparer.Ordinal);

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# EasyPins custom pin names.");
                sb.AppendLine("# Format: <item key><TAB><pin name>");
                sb.AppendLine("# Keys look like 'pickable:$item_thistle' or 'mine:MineRock_Tin'.");
                sb.AppendLine("# Delete a line to fall back to the game's own name for that item.");

                for (int i = 0; i < keys.Count; i++)
                {
                    sb.Append(keys[i]).Append('\t').Append(names[keys[i]]).AppendLine();
                }

                File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception e)
            {
                EasyPins.LogWarning("Could not write " + filePath + ": " + e.Message);
            }
        }
    }
}
