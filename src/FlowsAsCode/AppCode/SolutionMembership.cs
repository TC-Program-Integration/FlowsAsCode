using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// Which solutions ship a cloud flow. Adding a flow to a solution or removing it only changes that membership:
    /// the flow is never copied or deleted. The connection references and environment variables a flow uses are
    /// added with it, but never removed, since other flows may use them
    /// </summary>
    public class SolutionMembership
    {
        /// <summary>
        /// The solution component type of a cloud flow (workflow)
        /// </summary>
        public const int FlowComponentType = 29;

        private const string SolutionAlias = "solution";

        /// <summary>
        /// The system solutions every environment has. They are never offered as targets, and never count as a place a flow is in
        /// </summary>
        public static readonly string[] SystemSolutions = { "Default", "Active", "Basic" };

        private readonly IOrganizationService service;
        private readonly Dictionary<string, int> componentTypes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// True for a system solution (Default, Active or Basic), whatever the case of its unique name
        /// </summary>
        public static bool IsSystemSolution(string uniqueName)
        {
            return uniqueName != null && SystemSolutions.Contains(uniqueName, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The solutions a flow can be added to: unmanaged, not a system solution, and not the one loaded (its flows are already in it)
        /// </summary>
        /// <param name="all">Solutions read from the organization, for example by GetSolutions</param>
        /// <param name="loadedId">The loaded solution's id, or null when none is loaded</param>
        public static List<FlowSolution> TargetsOf(IEnumerable<FlowSolution> all, Guid? loadedId)
        {
            return all.Where(s => s != null && !s.IsManaged && !IsSystemSolution(s.UniqueName)
                                  && (loadedId == null || s.Id != loadedId.Value)).ToList();
        }

        /// <summary>
        /// Works through the Dataverse connection of XrmToolBox
        /// </summary>
        public SolutionMembership(IOrganizationService service)
        {
            this.service = service;
        }

        /// <summary>
        /// The visible solutions that hold a cloud flow, managed ones included. The system solutions Default, Active and
        /// Basic are left out. Throws when Dataverse can't answer
        /// </summary>
        public List<FlowSolution> SolutionsOf(Guid flowId)
        {
            var query = new QueryExpression("solutioncomponent") { ColumnSet = new ColumnSet(false) };
            query.Criteria.AddCondition("objectid", ConditionOperator.Equal, flowId);
            query.Criteria.AddCondition("componenttype", ConditionOperator.Equal, FlowComponentType);
            var link = query.AddLink("solution", "solutionid", "solutionid");
            link.EntityAlias = SolutionAlias;
            link.Columns = new ColumnSet("solutionid", "friendlyname", "uniquename", "ismanaged", "isvisible");

            var solutions = new List<FlowSolution>();
            foreach (var row in service.RetrieveMultiple(query).Entities)
            {
                var uniqueName = LinkedValue(row, "uniquename") as string;
                if (string.IsNullOrEmpty(uniqueName)) continue;
                if ((LinkedValue(row, "isvisible") as bool?) != true) continue;
                if (IsSystemSolution(uniqueName)) continue;

                var id = LinkedValue(row, "solutionid") as Guid?;
                if (!id.HasValue || solutions.Any(s => s.Id == id.Value)) continue;

                solutions.Add(new FlowSolution
                {
                    Id = id.Value,
                    Name = LinkedValue(row, "friendlyname") as string,
                    UniqueName = uniqueName,
                    IsManaged = (LinkedValue(row, "ismanaged") as bool?) == true
                });
            }

            return solutions.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// The solution component type of a table, such as 10 for connectionreference. Cached per instance.
        /// Throws InvalidOperationException when this environment doesn't know the table
        /// </summary>
        public int ComponentType(string entityLogicalName)
        {
            int cached;
            if (componentTypes.TryGetValue(entityLogicalName, out cached)) return cached;

            var query = new QueryExpression("solutioncomponentdefinition")
            {
                ColumnSet = new ColumnSet("primaryentityname", "solutioncomponenttype")
            };
            query.Criteria.AddCondition("primaryentityname", ConditionOperator.Equal, entityLogicalName);
            foreach (var row in service.RetrieveMultiple(query).Entities)
            {
                var type = TypeOf(row);
                if (!type.HasValue) continue;

                componentTypes[entityLogicalName] = type.Value;
                return type.Value;
            }

            throw new InvalidOperationException($"This environment has no solution component type for {entityLogicalName}, so its records can't be added to a solution here.");
        }

        /// <summary>
        /// Adds a cloud flow to a solution. With withPrerequisites, also the environment variables and connection
        /// references the flow declares that exist in this environment. Never throws: each line says what happened.
        /// Nothing is copied, and nothing is added when the flow itself can't be added
        /// </summary>
        /// <param name="report">Progress messages, like "Adding ..."</param>
        /// <returns>One message line per item: added, couldn't be added, or doesn't exist here</returns>
        public List<string> Add(Guid flowId, string flowName, string solutionUniqueName, bool withPrerequisites, Action<string> report = null)
        {
            var lines = new List<string>();
            try
            {
                report?.Invoke($"Adding {flowName} to {solutionUniqueName}...");
                string flowLine;
                var added = TryAddComponent(flowId, flowName, FlowComponentType, solutionUniqueName, out flowLine);
                lines.Add(flowLine);
                if (added && withPrerequisites) lines.AddRange(AddPrerequisites(flowId, solutionUniqueName, report));
            }
            catch (Exception error)
            {
                lines.Add($"{flowName} couldn't be added to {solutionUniqueName}: {error.Message}");
            }

            return lines;
        }

        /// <summary>
        /// Removes a cloud flow from one solution, and only when another solution still holds it: otherwise the flow would
        /// be outside every solution, where this tool can't see it. Connection references and environment variables are
        /// kept. Never throws: the result is the message
        /// </summary>
        public string Remove(Guid flowId, string flowName, string solutionUniqueName)
        {
            try
            {
                var solutions = SolutionsOf(flowId);
                if (!solutions.Any(s => SameName(s.UniqueName, solutionUniqueName)))
                {
                    return $"{flowName} isn't in {solutionUniqueName}: nothing to remove.";
                }

                var others = solutions.Where(s => !SameName(s.UniqueName, solutionUniqueName)).Select(s => s.UniqueName).ToList();
                if (others.Count == 0)
                {
                    return $"{flowName} is only in {solutionUniqueName}: removing it would leave it outside every solution, where this tool can't see it.";
                }

                service.Execute(new RemoveSolutionComponentRequest
                {
                    ComponentId = flowId,
                    ComponentType = FlowComponentType,
                    SolutionUniqueName = solutionUniqueName
                });
                return $"Removed {flowName} from {solutionUniqueName}; it stays in {string.Join(", ", others)}.";
            }
            catch (Exception error)
            {
                return $"{flowName} couldn't be removed from {solutionUniqueName}: {error.Message}";
            }
        }

        /// <summary>
        /// Adds one component to a solution, without its required components (AddRequiredComponents is off, so no
        /// whole tables come along). Returns false, with the message, when Dataverse refuses it
        /// </summary>
        private bool TryAddComponent(Guid componentId, string name, int type, string solutionUniqueName, out string line)
        {
            try
            {
                service.Execute(new AddSolutionComponentRequest
                {
                    ComponentType = type,
                    ComponentId = componentId,
                    SolutionUniqueName = solutionUniqueName,
                    AddRequiredComponents = false
                });
                line = $"Added {name} to {solutionUniqueName}.";
                return true;
            }
            catch (Exception error)
            {
                line = $"{name} couldn't be added to {solutionUniqueName}: {error.Message}";
                return false;
            }
        }

        /// <summary>
        /// Adds the environment variables, then the connection references, that a flow declares and that exist here
        /// </summary>
        private List<string> AddPrerequisites(Guid flowId, string solutionUniqueName, Action<string> report)
        {
            var lines = new List<string>();
            string definition;
            try
            {
                definition = service.Retrieve("workflow", flowId, new ColumnSet("clientdata")).GetAttributeValue<string>("clientdata");
            }
            catch (Exception error)
            {
                lines.Add($"The prerequisites of the flow couldn't be read: {error.Message}");
                return lines;
            }

            var variables = FlowCreator.Variables(definition).Select(v => v.SchemaName).ToList();
            lines.AddRange(AddNamed("environmentvariabledefinition", "schemaname", variables, solutionUniqueName, report));
            var references = FlowCreator.References(definition).Select(r => r.LogicalName).ToList();
            lines.AddRange(AddNamed("connectionreference", "connectionreferencelogicalname", references, solutionUniqueName, report));
            return lines;
        }

        /// <summary>
        /// Adds the records of a table with these names to the solution. A name that doesn't exist here gets its own line
        /// </summary>
        private List<string> AddNamed(string entityName, string nameColumn, List<string> names, string solutionUniqueName, Action<string> report)
        {
            var lines = new List<string>();
            if (names.Count == 0) return lines;

            Dictionary<string, Guid> ids;
            try
            {
                ids = IdsByName(entityName, nameColumn, names);
            }
            catch (Exception error)
            {
                lines.Add($"The prerequisites couldn't be looked up: {error.Message}");
                return lines;
            }

            foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Guid id;
                if (!ids.TryGetValue(name, out id))
                {
                    lines.Add($"{name} doesn't exist in this environment: not added.");
                    continue;
                }

                report?.Invoke($"Adding {name} to {solutionUniqueName}...");
                lines.Add(AddNamedComponent(entityName, id, name, solutionUniqueName));
            }

            return lines;
        }

        /// <summary>
        /// Adds one record of a table to the solution, looking up the table's component type first
        /// </summary>
        private string AddNamedComponent(string entityName, Guid id, string name, string solutionUniqueName)
        {
            int type;
            try
            {
                type = ComponentType(entityName);
            }
            catch (Exception error)
            {
                return $"{name} couldn't be added to {solutionUniqueName}: {error.Message}";
            }

            string line;
            TryAddComponent(id, name, type, solutionUniqueName, out line);
            return line;
        }

        /// <summary>
        /// The ids of the records whose name column is one of these names, keyed by name without case
        /// </summary>
        private Dictionary<string, Guid> IdsByName(string entityName, string nameColumn, List<string> names)
        {
            var query = new QueryExpression(entityName) { ColumnSet = new ColumnSet(nameColumn) };
            query.Criteria.AddCondition(nameColumn, ConditionOperator.In, names.Cast<object>().ToArray());

            var ids = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in service.RetrieveMultiple(query).Entities)
            {
                var name = record.GetAttributeValue<string>(nameColumn);
                if (name != null && !ids.ContainsKey(name)) ids[name] = record.Id;
            }

            return ids;
        }

        /// <summary>
        /// The component type in a row of solutioncomponentdefinition, whether Dataverse returns it as an option or a number
        /// </summary>
        private static int? TypeOf(Entity row)
        {
            object value = row.Contains("solutioncomponenttype") ? row["solutioncomponenttype"] : null;
            if (value is OptionSetValue option) return option.Value;
            if (value is int number) return number;
            return null;
        }

        /// <summary>
        /// A column of the linked solution row, as the aliased value Dataverse returns for a linked table
        /// </summary>
        private static object LinkedValue(Entity row, string column)
        {
            var key = SolutionAlias + "." + column;
            var aliased = row.Contains(key) ? row[key] as AliasedValue : null;
            return aliased?.Value;
        }

        private static bool SameName(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
