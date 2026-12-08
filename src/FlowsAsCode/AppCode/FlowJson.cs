using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// Formats, compares and checks the definition of a cloud flow: the JSON stored in the
    /// clientdata column of its workflow record
    /// </summary>
    public static class FlowJson
    {
        /// <summary>
        /// The definition indented for reading and diffing in git. Text that isn't JSON is returned as is
        /// </summary>
        public static string Format(string json)
        {
            var token = TryParse(json);
            if (token == null) return json ?? string.Empty;

            using (var writer = new StringWriter())
            using (var jsonWriter = new JsonTextWriter(writer) { Formatting = Formatting.Indented, Indentation = 2 })
            {
                token.WriteTo(jsonWriter);
                jsonWriter.Flush();
                return writer.ToString() + Environment.NewLine;
            }
        }

        /// <summary>
        /// The definition on one line, as stored by Power Automate
        /// </summary>
        public static string Compact(string json)
        {
            return JToken.Parse(json).ToString(Formatting.None);
        }

        /// <summary>
        /// True when both texts hold the same JSON, whatever the indentation and line endings.
        /// Texts that aren't JSON are compared as text
        /// </summary>
        public static bool AreSame(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            {
                return string.IsNullOrWhiteSpace(a) && string.IsNullOrWhiteSpace(b);
            }

            var ta = TryParse(a);
            var tb = TryParse(b);
            if (ta == null || tb == null) return a == b;
            return JToken.DeepEquals(ta, tb);
        }

        /// <summary>
        /// Checks a definition before it is pushed. Errors block the push; warnings are only shown
        /// </summary>
        public static FlowCheck Check(string json)
        {
            var check = new FlowCheck();
            JToken root;
            try
            {
                root = JToken.Parse(json ?? string.Empty);
            }
            catch (JsonReaderException error)
            {
                check.Errors.Add($"Not valid JSON: {error.Message}");
                return check;
            }

            if (!(root is JObject rootObject))
            {
                check.Errors.Add("The file must hold a JSON object.");
                return check;
            }

            if (!(rootObject["properties"] is JObject properties))
            {
                check.Errors.Add("\"properties\" is missing or isn't an object.");
                return check;
            }

            if (!(properties["definition"] is JObject definition))
            {
                check.Errors.Add("\"properties.definition\" is missing or isn't an object.");
                return check;
            }

            if (!(definition["triggers"] is JObject triggers) || !triggers.Properties().Any())
            {
                check.Errors.Add("The flow has no trigger (\"properties.definition.triggers\").");
            }
            else if (triggers.Properties().Count() > 1)
            {
                check.Warnings.Add("The flow has more than one trigger; Power Automate expects one.");
            }

            if (definition["actions"] != null && !(definition["actions"] is JObject))
            {
                check.Errors.Add("\"properties.definition.actions\" isn't an object.");
            }
            else if (definition["actions"] is JObject actions)
            {
                CheckActions(actions, "", check);
            }

            CheckConnectionReferences(properties, definition, check);
            return check;
        }

        /// <summary>
        /// Every runAfter must name an action of the same block, and nested blocks are checked too
        /// (Scope, Condition, Apply to each, Do until, Switch)
        /// </summary>
        private static void CheckActions(JObject actions, string path, FlowCheck check)
        {
            var names = new HashSet<string>(actions.Properties().Select(p => p.Name));
            foreach (var property in actions.Properties())
            {
                var where = path + property.Name;
                if (!(property.Value is JObject action))
                {
                    check.Errors.Add($"Action \"{where}\" isn't an object.");
                    continue;
                }

                if (action["type"] == null)
                {
                    check.Errors.Add($"Action \"{where}\" has no \"type\".");
                }

                if (action["runAfter"] is JObject runAfter)
                {
                    foreach (var previous in runAfter.Properties().Where(p => !names.Contains(p.Name)))
                    {
                        check.Errors.Add($"Action \"{where}\" runs after \"{previous.Name}\", which isn't in the same block. Was it renamed or deleted?");
                    }
                }

                if (action["actions"] is JObject inner) CheckActions(inner, where + " > ", check);
                if (action["else"]?["actions"] is JObject elseActions) CheckActions(elseActions, where + " (else) > ", check);
                if (action["default"]?["actions"] is JObject defaultActions) CheckActions(defaultActions, where + " (default) > ", check);
                if (action["cases"] is JObject cases)
                {
                    foreach (var switchCase in cases.Properties())
                    {
                        if (switchCase.Value["actions"] is JObject caseActions)
                        {
                            CheckActions(caseActions, $"{where} ({switchCase.Name}) > ", check);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Each connection used by an action must be declared in properties.connectionReferences
        /// </summary>
        private static void CheckConnectionReferences(JObject properties, JObject definition, FlowCheck check)
        {
            var declared = properties["connectionReferences"] is JObject references
                ? new HashSet<string>(references.Properties().Select(p => p.Name))
                : new HashSet<string>();

            var used = definition.Descendants()
                .OfType<JProperty>()
                .Where(p => p.Name == "connectionName" && p.Value.Type == JTokenType.String && p.Parent?.Parent is JProperty host && host.Name == "host")
                .Select(p => (string)p.Value)
                .Distinct();

            foreach (var name in used.Where(n => !declared.Contains(n)))
            {
                check.Errors.Add($"Connection \"{name}\" is used by an action but isn't declared in \"properties.connectionReferences\".");
            }
        }

        private static JToken TryParse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JToken.Parse(json);
            }
            catch (JsonReaderException)
            {
                return null;
            }
        }
    }

    /// <summary>Result of <see cref="FlowJson.Check"/></summary>
    public class FlowCheck
    {
        public List<string> Errors { get; } = new List<string>();

        public bool IsValid => Errors.Count == 0;

        public List<string> Warnings { get; } = new List<string>();

        /// <summary>
        /// Errors then warnings, one per line
        /// </summary>
        public override string ToString()
        {
            return string.Join(Environment.NewLine, Errors.Select(e => "Error: " + e).Concat(Warnings.Select(w => "Warning: " + w)));
        }
    }
}
