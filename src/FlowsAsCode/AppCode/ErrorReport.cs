using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Text;
using System.Text.RegularExpressions;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// Errors as text to copy: the message, the error codes found in it, and the inner errors
    /// </summary>
    public static class ErrorReport
    {
        // Power Automate puts its codes in the message Dataverse returns, for example:
        // status code "BadRequest" and details "{"error":{"code":"InvalidOpenApiFlow",... with code 'InvalidRequestContent'
        private static readonly Regex[] CodePatterns =
        {
            new Regex(@"status code ""([A-Za-z0-9_.]+)"""),
            new Regex(@"\\?""code\\?""\s*:\s*\\?""([A-Za-z0-9_.]+)"),
            new Regex(@"with code '([A-Za-z0-9_.]+)'")
        };

        /// <summary>
        /// The error codes of an error: Dataverse codes (0x...) first, then the codes named in the messages
        /// </summary>
        public static List<string> Codes(Exception error)
        {
            var codes = new List<string>();
            var messages = new List<string>();
            for (var e = error; e != null; e = e.InnerException)
            {
                messages.Add(e.Message);
                if (e is FaultException<OrganizationServiceFault> fault)
                {
                    for (var f = fault.Detail; f != null; f = f.InnerFault)
                    {
                        if (f.ErrorCode != 0) codes.Add($"0x{f.ErrorCode:X8}");
                        messages.Add(f.Message);
                    }
                }
            }

            foreach (var message in messages.Where(m => !string.IsNullOrEmpty(m)))
            {
                foreach (var pattern in CodePatterns)
                {
                    codes.AddRange(pattern.Matches(message).Cast<Match>().Select(m => m.Groups[1].Value));
                }
            }

            return codes.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// The whole error as text, to paste in a ticket or a chat
        /// </summary>
        public static string Build(string what, Exception error, string environment, DateTime? now = null)
        {
            var text = new StringBuilder();
            text.AppendLine(what);
            text.AppendLine($"When:        {now ?? DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            if (!string.IsNullOrEmpty(environment)) text.AppendLine($"Environment: {environment}");
            if (error == null) return text.ToString();

            var codes = Codes(error);
            if (codes.Count > 0) text.AppendLine($"Codes:       {string.Join(", ", codes)}");
            text.AppendLine();
            text.AppendLine(error.Message);
            text.AppendLine();
            text.AppendLine("Details:");
            text.AppendLine(FlowRunService.Describe(error));
            return text.ToString();
        }

        /// <summary>
        /// The result of turning several flows on or off: failures first, with their codes
        /// </summary>
        public static string ForStates(List<StateResult> results, string environment, DateTime? now = null)
        {
            var text = new StringBuilder();
            var on = results.FirstOrDefault()?.On ?? true;
            text.AppendLine($"Turn {(on ? "on" : "off")}: {results.Count(r => r.Changed)} done, {results.Count(r => r.Error != null)} failed, {results.Count(r => !r.Changed && r.Error == null)} unchanged");
            text.AppendLine($"When:        {now ?? DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            if (!string.IsNullOrEmpty(environment)) text.AppendLine($"Environment: {environment}");
            text.AppendLine();

            foreach (var r in results.OrderByDescending(r => r.Error != null).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            {
                text.AppendLine($"{(r.Error != null ? "FAILED" : r.Changed ? "OK    " : "-     ")} {r.Name}  ({r.FlowId})");
                if (r.Error != null)
                {
                    var codes = Codes(r.Error);
                    if (codes.Count > 0) text.AppendLine($"       Codes: {string.Join(", ", codes)}");
                }

                text.AppendLine($"       {r.Message}");
                text.AppendLine();
            }

            return text.ToString();
        }
    }
}
