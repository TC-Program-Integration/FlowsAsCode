using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// Creates a cloud flow (a workflow record) inside a solution from its JSON file. The flow is
    /// created off: it is turned on once its connection references have connections
    /// </summary>
    public class FlowCreator
    {
        private const int TypeDefinition = 1;
        private const string NoPrimaryEntity = "none";
        private const int TypeString = 100000000;
        private const int TypeNumber = 100000001;
        private const int TypeBoolean = 100000002;
        private const int TypeJson = 100000003;

        private readonly IOrganizationService service;

        /// <summary>
        /// Creates flows through the Dataverse connection of XrmToolBox
        /// </summary>
        public FlowCreator(IOrganizationService service) : this(service, null)
        {
        }

        /// <summary>
        /// Creates flows through the Dataverse connection of XrmToolBox, with optional connection reference bindings
        /// </summary>
        public FlowCreator(IOrganizationService service, ConnectionReferenceConfig connectionConfig)
        {
            this.service = service;
            ConnectionConfig = connectionConfig;
        }

        /// <summary>
        /// Optional configured connection ids used to bind created connection references
        /// </summary>
        public ConnectionReferenceConfig ConnectionConfig { get; set; }

        /// <summary>
        /// The logical names of the connection references a flow uses, distinct and sorted. Empty when the text isn't JSON
        /// </summary>
        public static List<string> ConnectionReferenceNames(string definition)
        {
            var names = new List<string>();
            var references = ObjectAt(ObjectAt(ParseObject(definition), "properties"), "connectionReferences");
            if (references == null) return names;

            foreach (var reference in references.Properties())
            {
                var name = TextAt(ObjectAt(reference.Value, "connection"), "connectionReferenceLogicalName");
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
            }

            return Sorted(names);
        }

        /// <summary>
        /// The schema names of the environment variables a flow uses, distinct and sorted. Empty when the text isn't JSON
        /// </summary>
        public static List<string> EnvironmentVariableNames(string definition)
        {
            var names = new List<string>();
            var parameters = ObjectAt(ObjectAt(ObjectAt(ParseObject(definition), "properties"), "definition"), "parameters");
            if (parameters == null) return names;

            foreach (var parameter in parameters.Properties())
            {
                var name = TextAt(ObjectAt(parameter.Value, "metadata"), "schemaName");
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
            }

            return Sorted(names);
        }

        /// <summary>
        /// The environment variables a flow declares: each parameter of its definition that has a schema name.
        /// Empty when the text isn't JSON
        /// </summary>
        public static List<VariableSpec> Variables(string definition)
        {
            var variables = new List<VariableSpec>();
            var parameters = ObjectAt(ObjectAt(ObjectAt(ParseObject(definition), "properties"), "definition"), "parameters");
            if (parameters == null) return variables;

            foreach (var parameter in parameters.Properties())
            {
                var metadata = ObjectAt(parameter.Value, "metadata");
                var schemaName = TextAt(metadata, "schemaName");
                if (string.IsNullOrWhiteSpace(schemaName)) continue;

                // The key of a parameter reads "Mailbox (new_Mailbox)": the name shown is the part before the schema name
                var suffix = " (" + schemaName + ")";
                var displayName = parameter.Name.EndsWith(suffix, StringComparison.Ordinal)
                    ? parameter.Name.Substring(0, parameter.Name.Length - suffix.Length).Trim()
                    : schemaName;
                variables.Add(new VariableSpec
                {
                    SchemaName = schemaName,
                    DisplayName = displayName.Length > 0 ? displayName : schemaName,
                    FlowType = TextAt(parameter.Value, "type") ?? string.Empty,
                    DefaultValue = (parameter.Value as JObject)?["defaultValue"],
                    Description = TextAt(metadata, "description") ?? string.Empty
                });
            }

            return variables;
        }

        /// <summary>
        /// The connection references a flow declares, distinct by logical name. Empty when the text isn't JSON
        /// </summary>
        public static List<ReferenceSpec> References(string definition)
        {
            var references = new List<ReferenceSpec>();
            var declared = ObjectAt(ObjectAt(ParseObject(definition), "properties"), "connectionReferences");
            if (declared == null) return references;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var reference in declared.Properties())
            {
                var logicalName = TextAt(ObjectAt(reference.Value, "connection"), "connectionReferenceLogicalName");
                if (string.IsNullOrWhiteSpace(logicalName) || !seen.Add(logicalName)) continue;

                var apiName = TextAt(ObjectAt(reference.Value, "api"), "name");
                references.Add(new ReferenceSpec
                {
                    LogicalName = logicalName,
                    ApiName = string.IsNullOrWhiteSpace(apiName) ? reference.Name : apiName
                });
            }

            return references;
        }

        /// <summary>
        /// What the organization lacks for a flow to be created: its connection references and environment
        /// variables that don't exist yet, as "connection reference name" or "environment variable name" messages
        /// </summary>
        public List<string> Missing(string definition)
        {
            var missing = new List<string>();

            var references = ConnectionReferenceNames(definition);
            if (references.Count > 0)
            {
                var found = Existing("connectionreference", "connectionreferencelogicalname", references);
                missing.AddRange(references.Where(n => !found.Contains(n)).Select(n => "connection reference " + n));
            }

            var variables = EnvironmentVariableNames(definition);
            if (variables.Count > 0)
            {
                var found = Existing("environmentvariabledefinition", "schemaname", variables);
                missing.AddRange(variables.Where(n => !found.Contains(n)).Select(n => "environment variable " + n));
            }

            return missing;
        }

        /// <summary>
        /// True when a workflow record with this id already exists on the organization
        /// </summary>
        public bool Exists(Guid id)
        {
            var query = new QueryExpression("workflow")
            {
                ColumnSet = new ColumnSet("workflowid"),
                TopCount = 1
            };
            query.Criteria.AddCondition("workflowid", ConditionOperator.Equal, id);
            return service.RetrieveMultiple(query).Entities.Count > 0;
        }

        /// <summary>
        /// Creates a cloud flow inside a solution. Never throws: every failure is in the result's message,
        /// and nothing is created when a check fails
        /// </summary>
        /// <param name="report">Progress messages, like "Creating ..."</param>
        public CreateResult Create(Guid id, string name, string description, string definition, string solutionUniqueName, Action<string> report = null)
        {
            var result = new CreateResult { FlowId = id, Name = name };
            if (id == Guid.Empty)
            {
                result.Message = "The link has no flow id.";
                return result;
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                result.Message = "The flow needs a name.";
                return result;
            }

            if (string.IsNullOrWhiteSpace(solutionUniqueName))
            {
                result.Message = "Pick a solution first: a flow is created inside a solution.";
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

            report?.Invoke($"Checking {name}...");
            bool exists;
            try
            {
                exists = Exists(id);
            }
            catch (Exception error)
            {
                result.Message = $"The organization couldn't be read: {error.Message}";
                return result;
            }

            if (exists)
            {
                result.Message = "A flow with this id already exists: push to it instead of creating it.";
                return result;
            }

            List<string> missing;
            try
            {
                missing = Missing(compact);
            }
            catch (Exception error)
            {
                result.Message = $"The organization couldn't be read: {error.Message}";
                return result;
            }

            if (missing.Count > 0)
            {
                result.Message = "Create these first, then try again: " + string.Join(", ", missing);
                return result;
            }

            report?.Invoke($"Creating {name}...");
            var flow = new Entity("workflow", id);
            flow["workflowid"] = id;
            flow["name"] = name;
            if (!string.IsNullOrEmpty(description)) flow["description"] = description;
            flow["category"] = new OptionSetValue(FlowService.ModernFlowCategory);
            flow["type"] = new OptionSetValue(TypeDefinition);
            flow["primaryentity"] = NoPrimaryEntity;
            flow["clientdata"] = compact;

            try
            {
                CreateInSolution(flow, solutionUniqueName);
            }
            catch (Exception error)
            {
                result.Message = $"Dataverse refused the flow: {error.Message}";
                return result;
            }

            result.Created = true;
            result.PushedContent = compact;
            result.Message = $"Created in {solutionUniqueName}, off: turn it on once its connection references have connections.";
            return result;
        }

        /// <summary>
        /// Creates, in the solution, the environment variables and connection references a flow needs that the
        /// organization lacks: variables first. Never throws: each item gets one line, and a failure of one item
        /// doesn't stop the others. Nothing that already exists is created again
        /// </summary>
        /// <param name="report">Progress messages, like "Creating ..."</param>
        /// <returns>One message line per item: created, not created, or a type that can't be created here</returns>
        public List<string> CreatePrerequisites(string definition, string solutionUniqueName, Action<string> report = null)
        {
            var lines = new List<string>();
            try
            {
                var variables = Variables(definition);
                var missingVariables = Absent("environmentvariabledefinition", "schemaname", variables.Select(v => v.SchemaName).ToList());
                foreach (var variable in variables)
                {
                    // Taken out of the set once handled, so a name that two parameters share is created once
                    if (missingVariables.Remove(variable.SchemaName)) lines.Add(CreateVariable(variable, solutionUniqueName, report));
                }

                var references = References(definition);
                var missingReferences = Absent("connectionreference", "connectionreferencelogicalname", references.Select(r => r.LogicalName).ToList());
                if (missingReferences.Count > 0)
                {
                    var existingConnections = new ConnectionReferenceService(service).GetExistingConnectionIdsByConnector();
                    foreach (var reference in references)
                    {
                        if (!missingReferences.Remove(reference.LogicalName)) continue;

                        lines.Add(CreateReference(reference, solutionUniqueName, report, CandidateConnectionIds(reference, existingConnections)));
                    }
                }
            }
            catch (Exception error)
            {
                lines.Add($"The organization couldn't be read: {error.Message}");
            }

            return lines;
        }

        /// <summary>
        /// Creates one environment variable, with the default value of the file. Returns its message line
        /// </summary>
        private string CreateVariable(VariableSpec variable, string solutionUniqueName, Action<string> report)
        {
            var typeCode = VariableTypeCode(variable.FlowType);
            if (typeCode == null) return $"{variable.SchemaName} has the type {variable.FlowType}, which can't be created here.";

            report?.Invoke($"Creating environment variable {variable.SchemaName}...");
            var entity = new Entity("environmentvariabledefinition");
            entity["schemaname"] = variable.SchemaName;
            entity["displayname"] = variable.DisplayName;
            if (!string.IsNullOrEmpty(variable.Description)) entity["description"] = variable.Description;
            entity["type"] = new OptionSetValue(typeCode.Value);
            var defaultValue = DefaultText(typeCode.Value, variable.DefaultValue);
            if (!string.IsNullOrEmpty(defaultValue)) entity["defaultvalue"] = defaultValue;

            try
            {
                CreateInSolution(entity, solutionUniqueName);
            }
            catch (Exception error)
            {
                return $"{variable.SchemaName} couldn't be created: {error.Message}";
            }

            return $"Created environment variable {variable.SchemaName}.";
        }

        /// <summary>
        /// Creates one connection reference, bound to the first of the candidate connections the caller may use: a
        /// connection someone else owns is refused (403), so the next one is tried, and the reference is created unbound
        /// when none can be used. Returns its message line
        /// </summary>
        private string CreateReference(ReferenceSpec reference, string solutionUniqueName, Action<string> report, List<string> connectionIds)
        {
            report?.Invoke($"Creating connection reference {reference.LogicalName}...");
            var refused = new List<string>();
            foreach (var connectionId in connectionIds)
            {
                try
                {
                    CreateInSolution(ReferenceEntity(reference, connectionId), solutionUniqueName);
                    return $"Created connection reference {reference.LogicalName} (bound to connection {connectionId}).";
                }
                catch (Exception error)
                {
                    refused.Add($"{connectionId}: {FirstLine(error.Message)}");
                }
            }

            try
            {
                CreateInSolution(ReferenceEntity(reference, null), solutionUniqueName);
            }
            catch (Exception error)
            {
                return $"{reference.LogicalName} couldn't be created: {error.Message}";
            }

            var why = refused.Count == 0 ? string.Empty : $" (no usable connection: {string.Join("; ", refused)})";
            return $"Created connection reference {reference.LogicalName}: pick its connection in the solution before turning the flow on{why}.";
        }

        /// <summary>
        /// The connection reference record: the configured display name, the connector, and the connection when one is given
        /// </summary>
        private Entity ReferenceEntity(ReferenceSpec reference, string connectionId)
        {
            var displayName = ConnectionConfig != null
                && ConnectionConfig.ConnectionReferences.TryGetValue(reference.LogicalName, out var configured)
                && !string.IsNullOrWhiteSpace(configured?.DisplayName)
                ? configured.DisplayName
                : reference.LogicalName;

            var entity = new Entity("connectionreference");
            entity["connectionreferencelogicalname"] = reference.LogicalName;
            entity["connectionreferencedisplayname"] = displayName;
            entity["connectorid"] = ConnectionReferenceService.ConnectorPrefix + reference.ApiName;
            if (!string.IsNullOrWhiteSpace(connectionId)) entity["connectionid"] = connectionId.Trim();
            return entity;
        }

        /// <summary>
        /// The connections a new reference may be bound to, in order: the configured one, then those other references of
        /// the same connector use (exact connector id first, then the same API name), without repeats
        /// </summary>
        private List<string> CandidateConnectionIds(ReferenceSpec reference, Dictionary<string, List<string>> existingConnections)
        {
            var ids = new List<string>();
            void Add(string id)
            {
                if (!string.IsNullOrWhiteSpace(id) && !ids.Contains(id.Trim(), StringComparer.OrdinalIgnoreCase)) ids.Add(id.Trim());
            }

            var connectorId = ConnectionReferenceService.ConnectorPrefix + reference.ApiName;
            Add(ConnectionConfig?.ResolveConnectionId(reference.LogicalName, connectorId));
            if (existingConnections == null) return ids;

            if (existingConnections.TryGetValue(connectorId, out var exactIds)) exactIds.ForEach(Add);
            foreach (var kvp in existingConnections)
            {
                if (string.Equals(ConnectionReferenceService.ExtractApiName(kvp.Key), reference.ApiName, StringComparison.OrdinalIgnoreCase))
                {
                    kvp.Value.ForEach(Add);
                }
            }

            return ids;
        }

        /// <summary>
        /// The first line of an error message, without the request address that follows it
        /// </summary>
        private static string FirstLine(string message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;
            var cut = message.IndexOf(" and request url", StringComparison.Ordinal);
            var text = cut > 0 ? message.Substring(0, cut) : message;
            return text.Length > 200 ? text.Substring(0, 200) + "..." : text;
        }
        /// <summary>
        /// Creates a record of any table as a component of the solution. Throws when Dataverse refuses it
        /// </summary>
        private void CreateInSolution(Entity entity, string solutionUniqueName)
        {
            var request = new CreateRequest { Target = entity };
            request.Parameters["SolutionUniqueName"] = solutionUniqueName;
            service.Execute(request);
        }

        /// <summary>
        /// The environment variable type for a parameter type of a flow file, or null when it can't be created here
        /// </summary>
        private static int? VariableTypeCode(string flowType)
        {
            switch (flowType?.ToLowerInvariant())
            {
                case "string":
                    return TypeString;

                case "int":
                case "float":
                case "number":
                    return TypeNumber;

                case "bool":
                case "boolean":
                    return TypeBoolean;

                case "object":
                case "array":
                    return TypeJson;

                default:
                    return null;
            }
        }

        /// <summary>
        /// The default value as the environment variable stores it, or null (or empty) when it has none:
        /// text as is, yes or no for a boolean, invariant-culture numbers, compact JSON for objects and arrays
        /// </summary>
        private static string DefaultText(int typeCode, JToken value)
        {
            if (value == null || value.Type == JTokenType.Null || value.Type == JTokenType.Undefined) return null;

            switch (typeCode)
            {
                case TypeString:
                    return value.Type == JTokenType.String ? (string)value : value.ToString(Formatting.None);

                case TypeBoolean:
                    return value.Type == JTokenType.Boolean ? ((bool)value ? "yes" : "no") : null;

                case TypeNumber:
                    if (value.Type == JTokenType.Integer || value.Type == JTokenType.Float)
                    {
                        return Convert.ToString(((JValue)value).Value, CultureInfo.InvariantCulture);
                    }

                    return value.Type == JTokenType.String ? (string)value : null;

                case TypeJson:
                    return value.ToString(Formatting.None);

                default:
                    return null;
            }
        }

        /// <summary>
        /// The names among these that the organization doesn't have, compared without case
        /// </summary>
        private HashSet<string> Absent(string entityName, string column, List<string> names)
        {
            var absent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (names.Count == 0) return absent;

            var found = Existing(entityName, column, names);
            foreach (var name in names.Where(n => !found.Contains(n))) absent.Add(name);
            return absent;
        }

        /// <summary>
        /// The values of a column that exist among the names given, compared without case
        /// </summary>
        private HashSet<string> Existing(string entityName, string column, List<string> names)
        {
            var query = new QueryExpression(entityName) { ColumnSet = new ColumnSet(column) };
            query.Criteria.AddCondition(column, ConditionOperator.In, names.Cast<object>().ToArray());

            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in service.RetrieveMultiple(query).Entities)
            {
                var value = record.GetAttributeValue<string>(column);
                if (value != null) found.Add(value);
            }

            return found;
        }

        private static List<string> Sorted(List<string> names)
        {
            return names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static JObject ParseObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JToken.Parse(json) as JObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static JObject ObjectAt(JToken parent, string name)
        {
            return (parent as JObject)?[name] as JObject;
        }

        private static string TextAt(JToken parent, string name)
        {
            var value = (parent as JObject)?[name];
            return value != null && value.Type == JTokenType.String ? (string)value : null;
        }
    }

    /// <summary>An environment variable a flow declares in its file: one of its parameters</summary>
    public class VariableSpec
    {
        /// <summary>
        /// The schema name, for example new_Mailbox
        /// </summary>
        public string SchemaName { get; set; }

        /// <summary>
        /// The name shown: the parameter's key in the file without the schema name
        /// </summary>
        public string DisplayName { get; set; }

        /// <summary>
        /// The type in the file: String, Int, Float, Bool, Object or Array
        /// </summary>
        public string FlowType { get; set; }

        /// <summary>
        /// The default value in the file, or null when it has none
        /// </summary>
        public JToken DefaultValue { get; set; }

        /// <summary>
        /// The description in the file, or empty
        /// </summary>
        public string Description { get; set; }
    }

    /// <summary>A connection reference a flow declares in its file</summary>
    public class ReferenceSpec
    {
        /// <summary>
        /// The logical name, for example new_Dataverse
        /// </summary>
        public string LogicalName { get; set; }

        /// <summary>
        /// The connector, for example shared_commondataserviceforapps
        /// </summary>
        public string ApiName { get; set; }
    }

    /// <summary>What happened when creating one flow</summary>
    public class CreateResult
    {
        /// <summary>
        /// True when the flow was created on the organization, off
        /// </summary>
        public bool Created { get; set; }

        /// <summary>
        /// The id of the flow, as in the links file
        /// </summary>
        public Guid FlowId { get; set; }

        public string Message { get; set; }

        public string Name { get; set; }

        /// <summary>
        /// The definition sent, as stored on the organization
        /// </summary>
        public string PushedContent { get; set; }

        /// <summary>
        /// What happened when the created flow was also added to other solutions: one line per item, empty when there were none
        /// </summary>
        public List<string> OtherSolutions { get; } = new List<string>();
    }
}
