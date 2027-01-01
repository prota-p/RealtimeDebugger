#nullable enable
using System.Collections.Generic;
using System.Text;

namespace RealtimeDebugger.UnityCodeGen
{
    /// <summary>The 2 items of an asmdef (assembly definition file) needed to select what to instrument.</summary>
    internal sealed class AsmdefFile
    {
        private AsmdefFile(string name, IReadOnlyList<string> includePlatforms)
        {
            Name = name;
            IncludePlatforms = includePlatforms;
        }

        public string Name { get; }

        public IReadOnlyList<string> IncludePlatforms { get; }

        /// <summary>Compiled only in the Editor (an asmdef for tools).</summary>
        public bool IsEditorOnly => IncludePlatforms.Count == 1 && IncludePlatforms[0] == "Editor";

        /// <summary>Reads the top-level <c>name</c> and <c>includePlatforms</c> of the JSON. null if there is no <c>name</c>.</summary>
        /// <remarks>The ILPostProcessor is compiled with Unity's netstandard references and has no JSON library, so only what is needed is read by hand.
        /// Elements of <c>versionDefines</c> also have <c>name</c>, so only top-level keys are looked at.</remarks>
        public static AsmdefFile? Parse(string json)
        {
            string? name = null;
            var includePlatforms = new List<string>();
            var depth = 0;
            var i = 0;
            while (i < json.Length)
            {
                var c = json[i];
                if (c == '"')
                {
                    var key = ReadString(json, ref i);
                    if (depth == 1 && NextNonSpace(json, i) is var colon && colon < json.Length && json[colon] == ':')
                    {
                        i = NextNonSpace(json, colon + 1);
                        if (key == "name" && i < json.Length && json[i] == '"')
                        {
                            name = ReadString(json, ref i);
                        }
                        else if (key == "includePlatforms" && i < json.Length && json[i] == '[')
                        {
                            i = ReadStringArray(json, i, includePlatforms);
                        }
                    }

                    continue;
                }

                if (c == '{' || c == '[')
                {
                    depth++;
                }
                else if (c == '}' || c == ']')
                {
                    depth--;
                }

                i++;
            }

            return name == null ? null : new AsmdefFile(name, includePlatforms);
        }

        // json[i] is '"'. After reading, i points to the one after the closing '"'
        private static string ReadString(string json, ref int i)
        {
            var builder = new StringBuilder();
            i++;
            while (i < json.Length && json[i] != '"')
            {
                if (json[i] == '\\' && i + 1 < json.Length)
                {
                    i++;
                }

                builder.Append(json[i]);
                i++;
            }

            i++;
            return builder.ToString();
        }

        // json[i] is '['. Collects only the string elements, and returns the one after the closing ']'
        private static int ReadStringArray(string json, int i, List<string> items)
        {
            i++;
            while (i < json.Length && json[i] != ']')
            {
                if (json[i] == '"')
                {
                    items.Add(ReadString(json, ref i));
                    continue;
                }

                i++;
            }

            return i + 1;
        }

        private static int NextNonSpace(string json, int i)
        {
            while (i < json.Length && char.IsWhiteSpace(json[i]))
            {
                i++;
            }

            return i;
        }
    }
}
