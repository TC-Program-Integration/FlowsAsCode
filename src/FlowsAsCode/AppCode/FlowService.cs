using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// Reads and updates cloud flows through the Dataverse connection of XrmToolBox. Cloud flows
    /// of solutions are workflow records with category 5; their definition is the clientdata column
    /// </summary>
    public class FlowService
    {
        public const int ModernFlowCategory = 5;
        private const int StateOff = 0;
        private const int StateOn = 1;
        private const int StatusOff = 1;
        private const int StatusOn = 2;

        private static readonly string[] FlowColumns = { "workflowid", "name", "clientdata", "statecode", "ismanaged", "modifiedon", "workflowidunique", "ownerid" };
        private readonly IOrganizationService service;

        public FlowService(IOrganizationService service)
        {
            this.service = service;
        }

        /// <summary>
        /// Reads one flow as it is now on the organization
        /// </summary>
        public CloudFlow Get(Guid id)
        {
            return ToFlow(service.Retrieve("workflow", id, new ColumnSet(FlowColumns)));
        }

        /// <summary>
        /// The cloud flows of a solution, or of the whole organization when solutionId is null
        /// </summary>
        public List<CloudFlow> GetFlows(Guid? solutionId)
        {
            var query = new QueryExpression("workflow")
            {
                ColumnSet = new ColumnSet(FlowColumns),
                Distinct = true,
                PageInfo = new PagingInfo { Count = 500, PageNumber = 1 }
            };
            query.Criteria.AddCondition("category", ConditionOperator.Equal, ModernFlowCategory);
            query.AddOrder("name", OrderType.Ascending);

            if (solutionId.HasValue)
            {
                var component = query.AddLink("solutioncomponent", "workflowid", "objectid");
                component.LinkCriteria.AddCondition("solutionid", ConditionOperator.Equal, solutionId.Value);
            }

            var flows = new List<CloudFlow>();
            while (true)
            {
                var page = service.RetrieveMultiple(query);
                flows.AddRange(page.Entities.Select(ToFlow));
                if (!page.MoreRecords) break;

                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            if (flows.Any(f => f.Id == Guid.Empty))
            {
                throw new InvalidOperationException("Dataverse returned flows without their id.");
            }

            return flows.GroupBy(f => f.Id).Select(g => g.First()).ToList();
        }

        /// <summary>
        /// Visible solutions, to pick the one whose flows to load
        /// </summary>
        public List<FlowSolution> GetSolutions()
        {
            var query = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("friendlyname", "uniquename", "ismanaged")
            };
            query.Criteria.AddCondition("isvisible", ConditionOperator.Equal, true);
            query.AddOrder("friendlyname", OrderType.Ascending);

            return service.RetrieveMultiple(query).Entities.Select(e => new FlowSolution
            {
                Id = e.Id,
                Name = e.GetAttributeValue<string>("friendlyname"),
                UniqueName = e.GetAttributeValue<string>("uniquename"),
                IsManaged = e.GetAttributeValue<bool>("ismanaged")
            }).ToList();
        }

        /// <summary>
        /// Replaces the definition of a flow. A flow that is on is turned off first, then turned back
        /// on once updated: Dataverse doesn't accept a new definition for a flow that is on.
        /// Never throws: the result says what happened, including a flow left off
        /// </summary>
        /// <param name="report">Progress messages, like "Turning off ..."</param>
        public PushResult Push(Guid id, string definition, Action<string> report = null)
        {
            var result = new PushResult { FlowId = id };
            CloudFlow current;
            try
            {
                current = Get(id);
            }
            catch (Exception error)
            {
                result.Message = $"The flow couldn't be read: {error.Message}";
                return result;
            }

            result.Name = current.Name;
            if (current.IsManaged)
            {
                result.Message = "The flow is managed: change it in its development environment and import the solution.";
                return result;
            }

            string compact;
            try
            {
                compact = FlowJson.Compact(definition);
            }
            catch (Exception error)
            {
                result.Message = $"The file isn't valid JSON: {error.Message}";
                return result;
            }

            result.WasOn = current.IsOn;
            if (current.IsOn)
            {
                report?.Invoke($"Turning off {current.Name}...");
                try
                {
                    SetState(id, false);
                }
                catch (Exception error)
                {
                    result.Message = $"The flow couldn't be turned off, so it wasn't updated: {error.Message}";
                    return result;
                }
            }

            report?.Invoke($"Updating {current.Name}...");
            try
            {
                service.Update(new Entity("workflow", id) { ["clientdata"] = compact });
            }
            catch (Exception error)
            {
                result.Message = $"Dataverse refused the new definition: {error.Message}";
                if (current.IsOn)
                {
                    // Put things back as they were: the old definition is still there
                    report?.Invoke($"Turning {current.Name} back on...");
                    try
                    {
                        SetState(id, true);
                        result.Message += " The flow was turned back on with its previous definition.";
                    }
                    catch (Exception onError)
                    {
                        result.LeftOff = true;
                        result.Message += $" The flow couldn't be turned back on and is OFF: {onError.Message}";
                    }
                }

                return result;
            }

            result.Updated = true;
            result.PushedContent = compact;

            if (current.IsOn)
            {
                report?.Invoke($"Turning {current.Name} back on...");
                try
                {
                    EnsureConnectionReferencesBound(id, current.Name, compact);
                    SetState(id, true);
                }
                catch (Exception error)
                {
                    result.LeftOff = true;
                    result.Message = $"Updated, but the flow couldn't be turned back on and is OFF: {error.Message}";
                    return result;
                }
            }

            result.Message = current.IsOn ? "Turned off, updated and turned back on." : "Updated (the flow was off and stays off).";
            return result;
        }

        /// <summary>
        /// Returns the logical names of connection references used by the flow that exist in Dataverse without a connection id
        /// </summary>
        public List<string> CheckConnectionReferencesBound(Guid flowId, string definition = null)
        {
            if (string.IsNullOrWhiteSpace(definition) && flowId != Guid.Empty)
            {
                var record = service.Retrieve("workflow", flowId, new ColumnSet("clientdata"));
                definition = record?.GetAttributeValue<string>("clientdata");
            }

            var names = FlowCreator.ConnectionReferenceNames(definition);
            if (names.Count == 0) return new List<string>();

            var query = new QueryExpression(ConnectionReferenceService.TableName)
            {
                ColumnSet = new ColumnSet("connectionreferencelogicalname", "connectionid")
            };
            query.Criteria.AddCondition("connectionreferencelogicalname", ConditionOperator.In, names.Cast<object>().ToArray());

            var unbound = new List<string>();
            foreach (var record in service.RetrieveMultiple(query).Entities)
            {
                var logicalName = record.GetAttributeValue<string>("connectionreferencelogicalname");
                var connectionId = record.GetAttributeValue<string>("connectionid");
                if (!string.IsNullOrWhiteSpace(logicalName) && string.IsNullOrWhiteSpace(connectionId))
                {
                    unbound.Add(logicalName);
                }
            }

            return unbound.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Formats the diagnostic message when a flow cannot be activated due to unbound connection references
        /// </summary>
        public static string FormatUnboundMessage(string flowName, IList<string> unboundNames)
        {
            var label = string.IsNullOrWhiteSpace(flowName) ? "Flow" : flowName;
            if (unboundNames == null || unboundNames.Count == 0) return string.Empty;
            if (unboundNames.Count == 1)
            {
                return $"Flow '{label}' cannot be turned on because connection reference '{unboundNames[0]}' is not bound to a connection.";
            }

            return $"Flow '{label}' cannot be turned on because connection reference '{unboundNames[0]}' is not bound to a connection (unbound: {string.Join(", ", unboundNames)}).";
        }

        /// <summary>
        /// Turns a flow on or off
        /// </summary>
        public void SetState(Guid id, bool on)
        {
            if (on)
            {
                EnsureConnectionReferencesBound(id, null, null);
            }

            service.Update(new Entity("workflow", id)
            {
                ["statecode"] = new OptionSetValue(on ? StateOn : StateOff),
                ["statuscode"] = new OptionSetValue(on ? StatusOn : StatusOff)
            });
        }

        private void EnsureConnectionReferencesBound(Guid flowId, string flowName, string definition)
        {
            if (flowName == null || definition == null)
            {
                var record = service.Retrieve("workflow", flowId, new ColumnSet("name", "clientdata"));
                if (flowName == null) flowName = record?.GetAttributeValue<string>("name");
                if (definition == null) definition = record?.GetAttributeValue<string>("clientdata");
            }

            var unbound = CheckConnectionReferencesBound(flowId, definition);
            if (unbound.Count > 0)
            {
                throw new InvalidOperationException(FormatUnboundMessage(flowName, unbound));
            }
        }

        /// <summary>
        /// Turns several flows on or off, one after the other. A flow that fails doesn't stop the
        /// others; flows already in that state are left alone
        /// </summary>
        public List<StateResult> SetStates(IEnumerable<CloudFlow> flows, bool on, Action<string> report = null)
        {
            var results = new List<StateResult>();
            foreach (var flow in flows)
            {
                var result = new StateResult { FlowId = flow.Id, Name = flow.Name, On = on };
                results.Add(result);
                if (flow.IsOn == on)
                {
                    result.Message = $"Already {(on ? "on" : "off")}.";
                    continue;
                }

                report?.Invoke($"{(on ? "Turning on" : "Turning off")} {flow.Name} ({results.Count})...");
                try
                {
                    SetState(flow.Id, on);
                    result.Changed = true;
                    result.Message = on ? "Turned on." : "Turned off.";
                }
                catch (Exception error)
                {
                    result.Error = error;
                    result.Message = error.Message;
                }
            }

            return results;
        }

        private static CloudFlow ToFlow(Entity record)
        {
            return new CloudFlow
            {
                // Distinct queries don't fill Entity.Id: the id comes from the workflowid column
                Id = record.GetAttributeValue<Guid?>("workflowid") ?? record.Id,
                Name = record.GetAttributeValue<string>("name"),
                OrganizationContent = record.GetAttributeValue<string>("clientdata"),
                IsOn = record.GetAttributeValue<OptionSetValue>("statecode")?.Value == StateOn,
                IsManaged = record.GetAttributeValue<bool>("ismanaged"),
                ModifiedOn = record.GetAttributeValue<DateTime?>("modifiedon"),
                UniqueId = record.GetAttributeValue<Guid?>("workflowidunique")
            };
        }
    }

    /// <summary>What happened when pushing one flow</summary>
    public class PushResult
    {
        public Guid FlowId { get; set; }

        /// <summary>
        /// True when the flow ended up off although it was on before the push
        /// </summary>
        public bool LeftOff { get; set; }

        public string Message { get; set; }

        public string Name { get; set; }

        /// <summary>
        /// The definition sent, as stored on the organization
        /// </summary>
        public string PushedContent { get; set; }

        /// <summary>
        /// True when the new definition was saved on the organization
        /// </summary>
        public bool Updated { get; set; }

        public bool WasOn { get; set; }
    }

    /// <summary>What happened when turning one flow on or off</summary>
    public class StateResult
    {
        /// <summary>
        /// True when the flow is now in the state asked for, after a change
        /// </summary>
        public bool Changed { get; set; }

        /// <summary>
        /// The error Dataverse returned, or null
        /// </summary>
        public Exception Error { get; set; }

        public Guid FlowId { get; set; }

        public string Message { get; set; }

        public string Name { get; set; }

        /// <summary>
        /// True when the flow was to be turned on
        /// </summary>
        public bool On { get; set; }
    }

    /// <summary>A solution offered when loading flows</summary>
    public class FlowSolution
    {
        public Guid Id { get; set; }

        public bool IsManaged { get; set; }

        public string Name { get; set; }

        public string UniqueName { get; set; }

        public override string ToString() => IsManaged ? $"{Name} ({UniqueName}, managed)" : $"{Name} ({UniqueName})";
    }
}
