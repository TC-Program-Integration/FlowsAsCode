using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// Reads recent runs of cloud flows from the Dataverse flowrun table (cloud flow run history in
    /// Dataverse, an elastic table). Read-only: nothing is ever written to it
    /// </summary>
    public class FlowRunService
    {
        public const string TableName = "flowrun";

        /// <summary>
        /// Most runs read at once, so a busy environment doesn't keep the tool reading for minutes
        /// </summary>
        public const int MaxRuns = 5000;

        /// <summary>
        /// Flow ids per query: the In condition gets long with many flows
        /// </summary>
        public const int FlowsPerQuery = 100;

        /// <summary>Run status written by Power Automate for a failed run</summary>
        public const string FailedStatus = "Failed";

        public static readonly string[] RunColumns =
        {
            "flowrunid", "name", "workflow", "workflowid", "status", "starttime", "endtime", "duration",
            "errorcode", "errormessage", "triggertype"
        };

        private readonly IOrganizationService service;

        public FlowRunService(IOrganizationService service)
        {
            this.service = service;
        }

        /// <summary>
        /// Query for the runs of some flows started in the last days, newest first
        /// </summary>
        /// <param name="flowIds">workflowid of the flows</param>
        /// <param name="days">How many days back, from nowUtc</param>
        /// <param name="failedOnly">Only runs with the status Failed</param>
        public static QueryExpression BuildQuery(IEnumerable<Guid> flowIds, int days, bool failedOnly, DateTime nowUtc)
        {
            var query = new QueryExpression(TableName)
            {
                ColumnSet = new ColumnSet(RunColumns),
                PageInfo = new PagingInfo { Count = 500, PageNumber = 1 }
            };
            query.Criteria.AddCondition("workflow", ConditionOperator.In, flowIds.Cast<object>().ToArray());
            query.Criteria.AddCondition("starttime", ConditionOperator.GreaterEqual, nowUtc.AddDays(-Math.Max(1, days)));
            if (failedOnly) query.Criteria.AddCondition("status", ConditionOperator.Equal, FailedStatus);
            query.AddOrder("starttime", OrderType.Descending);
            return query;
        }

        /// <summary>
        /// Recent runs of the given flows. Never throws for a missing table or a missing read
        /// privilege: the result says so instead
        /// </summary>
        public FlowRunResult GetRuns(IList<CloudFlow> flows, int days, bool failedOnly, DateTime? nowUtc = null)
        {
            var result = new FlowRunResult { Days = days, FailedOnly = failedOnly };
            if (flows == null || flows.Count == 0)
            {
                result.Message = "Load the flows of a solution first: the runs shown are the runs of the flows listed.";
                return result;
            }

            var byId = flows.GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.First());
            var now = nowUtc ?? DateTime.UtcNow;
            var log = result.Diagnostics;
            log.Add($"Flows listed: {byId.Count}; window: runs started since {now.AddDays(-Math.Max(1, days)):yyyy-MM-dd HH:mm:ss} UTC; failed only: {failedOnly}");
            try
            {
                var queryNumber = 0;
                foreach (var chunk in byId.Keys.Select((id, i) => new { id, i }).GroupBy(x => x.i / FlowsPerQuery, x => x.id))
                {
                    queryNumber++;
                    var query = BuildQuery(chunk, days, failedOnly, now);
                    log.Add($"Query {queryNumber}: table {TableName}, {chunk.Count()} flow id(s), e.g. {chunk.First()}");
                    while (result.Runs.Count < MaxRuns)
                    {
                        var page = service.RetrieveMultiple(query);
                        log.Add($"Query {queryNumber} page {query.PageInfo.PageNumber}: {page.Entities.Count} row(s), more records: {page.MoreRecords}, cookie: {(string.IsNullOrEmpty(page.PagingCookie) ? "none" : "yes")}");
                        result.Runs.AddRange(page.Entities.Select(e => ToRun(e, byId)));
                        if (!page.MoreRecords) break;

                        query.PageInfo.PageNumber++;
                        query.PageInfo.PagingCookie = page.PagingCookie;
                    }

                    if (result.Runs.Count >= MaxRuns)
                    {
                        result.Truncated = true;
                        break;
                    }
                }
            }
            catch (Exception error)
            {
                log.Add("FAILED: " + Describe(error));
                result.Runs.Clear();
                if (!IsUnavailable(error))
                {
                    // Shown on the tab with the details, instead of an empty list
                    result.Error = error.Message;
                    result.Message = $"The runs couldn't be read: {error.Message}";
                    return result;
                }

                result.Unavailable = true;
                result.Message ="The run history can't be read from Dataverse. Cloud flow run history in Dataverse may be off for this environment "
                                 + "(Power Platform admin center > Settings > Product > Features), or you lack read access on the Flow Run table. "
                                 + $"Details: {error.Message}";
                return result;
            }

            // Runs of several queries: newest first again, without duplicates
            result.Runs = result.Runs.GroupBy(r => r.Id == Guid.Empty ? Guid.NewGuid() : r.Id).Select(g => g.First())
                .OrderByDescending(r => r.StartTime ?? DateTime.MinValue).Take(MaxRuns).ToList();

            var unmatched = result.Runs.Count(r => !byId.ContainsKey(r.FlowId));
            log.Add($"Runs after merging: {result.Runs.Count}; not matching a listed flow: {unmatched}");

            if (result.Runs.Count == 0)
            {
                result.Message = failedOnly
                    ? $"No failed runs in the last {days} day(s)."
                    : $"No runs in the last {days} day(s). If you expected some, cloud flow run history in Dataverse may be off for this environment, or kept for fewer days.";
            }

            return result;
        }

        /// <summary>
        /// An error with its type, Dataverse error code and inner errors, for the details of the Runs tab
        /// </summary>
        public static string Describe(Exception error)
        {
            var parts = new List<string>();
            for (var e = error; e != null; e = e.InnerException)
            {
                var code = e is FaultException<OrganizationServiceFault> fault && fault.Detail != null ? $" (code 0x{fault.Detail.ErrorCode:X8})" : string.Empty;
                parts.Add($"{e.GetType().Name}{code}: {e.Message}");
            }

            return string.Join(" <- ", parts);
        }

        /// <summary>
        /// True when the error means the flowrun table can't be read at all: it doesn't exist on this
        /// environment, or the user has no read privilege on it
        /// </summary>
        public static bool IsUnavailable(Exception error)
        {
            for (var e = error; e != null; e = e.InnerException)
            {
                if (e is FaultException<OrganizationServiceFault> fault && fault.Detail != null)
                {
                    switch (fault.Detail.ErrorCode)
                    {
                        // QueryBuilderNoEntity, ObjectDoesNotExist, PrivilegeDenied
                        case unchecked((int)0x80041102):
                        case unchecked((int)0x80040217):
                        case unchecked((int)0x80040220):
                            return true;
                    }
                }

                var message = e.Message ?? string.Empty;
                if (message.IndexOf("prvReadflowrun", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (message.IndexOf(TableName, StringComparison.OrdinalIgnoreCase) >= 0
                    && (message.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0
                        || message.IndexOf("could not find", StringComparison.OrdinalIgnoreCase) >= 0
                        || message.IndexOf("does not exist", StringComparison.OrdinalIgnoreCase) >= 0
                        || message.IndexOf("privilege", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// A flowrun record as a run of one of the loaded flows
        /// </summary>
        public static FlowRun ToRun(Entity record, IDictionary<Guid, CloudFlow> flows)
        {
            var workflow = record.GetAttributeValue<EntityReference>("workflow");
            var flowId = workflow?.Id ?? Guid.Empty;
            if (flowId == Guid.Empty && Guid.TryParse(record.GetAttributeValue<string>("workflowid"), out var parsed)) flowId = parsed;
            flows.TryGetValue(flowId, out var flow);

            var start = record.GetAttributeValue<DateTime?>("starttime");
            var end = record.GetAttributeValue<DateTime?>("endtime");
            TimeSpan? duration = null;
            if (start.HasValue && end.HasValue && end >= start)
            {
                duration = end.Value - start.Value;
            }
            else
            {
                // duration is in milliseconds (schema name DurationInMs)
                var ms = record.GetAttributeValue<long?>("duration");
                if (ms.HasValue && ms.Value >= 0) duration = TimeSpan.FromMilliseconds(ms.Value);
            }

            return new FlowRun
            {
                // Like workflow, an elastic table may leave Entity.Id empty: read the id column
                Id = record.GetAttributeValue<Guid?>("flowrunid") ?? record.Id,
                RunName = record.GetAttributeValue<string>("name"),
                FlowId = flowId,
                FlowName = flow?.Name ?? workflow?.Name ?? flowId.ToString(),
                FlowUniqueId = flow?.UniqueId,
                Status = record.GetAttributeValue<string>("status"),
                StartTime = start,
                EndTime = end,
                Duration = duration,
                ErrorCode = record.GetAttributeValue<string>("errorcode"),
                ErrorMessage = record.GetAttributeValue<string>("errormessage"),
                TriggerType = record.GetAttributeValue<string>("triggertype")
            };
        }

        /// <summary>
        /// Runs in the order shown: newest first, or failed runs first and newest first among them
        /// </summary>
        public static List<FlowRun> Sort(IEnumerable<FlowRun> runs, bool failedFirst)
        {
            return runs.OrderByDescending(r => failedFirst && r.IsFailed)
                .ThenByDescending(r => r.StartTime ?? DateTime.MinValue)
                .ToList();
        }
    }

    /// <summary>One run of a cloud flow, from the flowrun table</summary>
    public class FlowRun
    {
        public TimeSpan? Duration { get; set; }

        /// <summary>
        /// Duration as shown in the list: 850 ms, 12.4 s, 3 min 05 s, 2 h 10 min
        /// </summary>
        public string DurationText
        {
            get
            {
                if (!Duration.HasValue) return string.Empty;
                var d = Duration.Value;
                if (d.TotalSeconds < 1) return $"{d.TotalMilliseconds:0} ms";
                if (d.TotalSeconds < 60) return $"{d.TotalSeconds:0.0} s";
                if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min {d.Seconds:00} s";
                return $"{(int)d.TotalHours} h {d.Minutes:00} min";
            }
        }

        public DateTime? EndTime { get; set; }

        public string ErrorCode { get; set; }

        public string ErrorMessage { get; set; }

        /// <summary>
        /// workflowid of the flow
        /// </summary>
        public Guid FlowId { get; set; }

        public string FlowName { get; set; }

        /// <summary>
        /// workflowidunique of the flow, to open the run in Power Automate
        /// </summary>
        public Guid? FlowUniqueId { get; set; }

        /// <summary>flowrunid</summary>
        public Guid Id { get; set; }

        public bool IsFailed => string.Equals(Status, FlowRunService.FailedStatus, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// name: the run id in Power Automate (like 08584...CU12)
        /// </summary>
        public string RunName { get; set; }

        public DateTime? StartTime { get; set; }

        /// <summary>
        /// Success, Failed or Cancelled
        /// </summary>
        public string Status { get; set; }

        /// <summary>
        /// Automated, Scheduled or Manual
        /// </summary>
        public string TriggerType { get; set; }

        /// <summary>
        /// What Copy error puts on the clipboard: enough to paste in a chat or a work item
        /// </summary>
        public string ErrorReport(string runUrl = null)
        {
            var lines = new List<string>
            {
                $"Flow: {FlowName}",
                $"Run: {RunName}",
                $"Status: {Status}",
                $"Started: {StartTime?.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
            };
            if (!string.IsNullOrEmpty(TriggerType)) lines.Add($"Trigger: {TriggerType}");
            if (!string.IsNullOrEmpty(ErrorCode)) lines.Add($"Error code: {ErrorCode}");
            if (!string.IsNullOrEmpty(ErrorMessage)) lines.Add($"Error message: {ErrorMessage}");
            if (!string.IsNullOrEmpty(runUrl)) lines.Add(runUrl);
            return string.Join(Environment.NewLine, lines);
        }
    }

    /// <summary>The runs read, or why none could be read</summary>
    public class FlowRunResult
    {
        public int Days { get; set; }

        /// <summary>
        /// What the read did, step by step: queries, rows per page, errors. Shown under the Details link of the Runs tab
        /// </summary>
        public List<string> Diagnostics { get; } = new List<string>();

        /// <summary>The message of an unexpected error while reading, or null</summary>
        public string Error { get; set; }

        public bool FailedOnly { get; set; }

        /// <summary>
        /// Shown instead of the list when there is nothing to show: no runs, no flows loaded, or no access
        /// </summary>
        public string Message { get; set; }

        public List<FlowRun> Runs { get; set; } = new List<FlowRun>();

        /// <summary>
        /// True when more than MaxRuns runs matched: only the newest are shown
        /// </summary>
        public bool Truncated { get; set; }

        /// <summary>
        /// True when the flowrun table can't be read: run history off, or no read access on Flow Run
        /// </summary>
        public bool Unavailable { get; set; }
    }

    /// <summary>Addresses of flows and runs in Power Automate</summary>
    public static class PowerAutomateLinks
    {
        /// <summary>
        /// The connection reference page inside a solution in Power Apps, or null when the environment id, solution id or reference id is unknown
        /// </summary>
        public static string ConnectionReferenceUrl(string environmentId, Guid? solutionId, Guid referenceId)
        {
            if (string.IsNullOrWhiteSpace(environmentId) || !Guid.TryParse(environmentId.Trim(), out var envGuid)
                || !solutionId.HasValue || solutionId.Value == Guid.Empty || referenceId == Guid.Empty)
            {
                return null;
            }

            return $"https://make.powerapps.com/environments/{envGuid}/solutions/{solutionId.Value}/objects/connectionreferences/{referenceId}";
        }

        /// <summary>
        /// The details page of a flow, or null when the environment id or the flow's unique id is unknown
        /// </summary>
        public static string FlowUrl(string environmentId, Guid? flowUniqueId)
        {
            if (string.IsNullOrWhiteSpace(environmentId) || !Guid.TryParse(environmentId.Trim(), out var envGuid) || flowUniqueId == null) return null;
            return $"https://make.powerautomate.com/environments/{envGuid}/flows/{flowUniqueId.Value}/details";
        }

        /// <summary>
        /// The page of one run, or null when something needed is unknown
        /// </summary>
        public static string RunUrl(string environmentId, Guid? flowUniqueId, string runName)
        {
            if (string.IsNullOrWhiteSpace(environmentId) || !Guid.TryParse(environmentId.Trim(), out var envGuid) || flowUniqueId == null
                || string.IsNullOrWhiteSpace(runName) || runName.IndexOfAny(new[] { '/', '?', '#', '\\' }) >= 0) return null;
            return $"https://make.powerautomate.com/environments/{envGuid}/flows/{flowUniqueId.Value}/runs/{Uri.EscapeDataString(runName.Trim())}";
        }
    }
}
