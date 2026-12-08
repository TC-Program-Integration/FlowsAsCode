using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// A Dataverse connection reference record and which flows in scope use it
    /// </summary>
    public class ConnectionReferenceItem
    {
        public string ConnectionId { get; set; }

        public string ConnectorId { get; set; }

        public string ConnectorName => ConnectionReferenceService.FormatConnectorName(ConnectorId);

        public string Description { get; set; }

        public string DisplayName { get; set; }

        public Guid Id { get; set; }

        public bool IsBound => !string.IsNullOrWhiteSpace(ConnectionId);

        public bool IsManaged { get; set; }

        public string LogicalName { get; set; }

        public List<string> UsedByFlowNames { get; set; } = new List<string>();
    }

    /// <summary>
    /// One connection reference mapping stored in a configuration file
    /// </summary>
    public class ConnectionReferenceLink
    {
        [JsonProperty("connectionId")]
        public string ConnectionId { get; set; }

        [JsonProperty("connectorId")]
        public string ConnectorId { get; set; }

        [JsonProperty("displayName")]
        public string DisplayName { get; set; }
    }

    /// <summary>
    /// Source-controlled connection reference bindings (.flows/connections.&lt;env&gt;.json and flows.links.json)
    /// </summary>
    public class ConnectionReferenceConfig
    {
        private const string ConfigFolderName = ".flows";

        public ConnectionReferenceConfig()
        {
            ConnectionReferences = new Dictionary<string, ConnectionReferenceLink>(StringComparer.OrdinalIgnoreCase);
        }

        [JsonProperty("connectionReferences")]
        public Dictionary<string, ConnectionReferenceLink> ConnectionReferences { get; set; }

        /// <summary>
        /// Full path of the environment connection configuration file inside the flows folder
        /// </summary>
        public static string GetFilePath(string folder, string environmentName = null)
        {
            if (string.IsNullOrWhiteSpace(folder)) return null;

            var fullFolder = Path.GetFullPath(folder);
            var env = SanitizeEnvironment(environmentName);
            var fileName = string.IsNullOrEmpty(env) ? "connections.json" : $"connections.{env}.json";
            return PathSafety.CombineInside(fullFolder, Path.Combine(ConfigFolderName, fileName));
        }

        /// <summary>
        /// Loads connection reference mappings from flows.links.json and .flows/connections.&lt;env&gt;.json
        /// </summary>
        public static ConnectionReferenceConfig Load(string folder, string environmentName = null)
        {
            var config = new ConnectionReferenceConfig();
            if (string.IsNullOrWhiteSpace(folder)) return config;

            try
            {
                var links = FlowLinks.Load(folder);
                Merge(config, links.ConnectionReferences);
            }
            catch (Exception)
            {
                // Broken links file shouldn't block reading environment connection config
            }

            var filePath = GetFilePath(folder, environmentName);
            if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
            {
                Merge(config, ReadFile(filePath)?.ConnectionReferences);
            }
            else if (!string.IsNullOrWhiteSpace(environmentName))
            {
                var sharedPath = GetFilePath(folder, null);
                if (!string.IsNullOrEmpty(sharedPath) && File.Exists(sharedPath))
                {
                    Merge(config, ReadFile(sharedPath)?.ConnectionReferences);
                }
            }

            return config;
        }

        /// <summary>
        /// Resolves a connection id by logical name first, then by connector id or api name
        /// </summary>
        public string ResolveConnectionId(string logicalName, string connectorId = null)
        {
            if (!string.IsNullOrWhiteSpace(logicalName)
                && ConnectionReferences.TryGetValue(logicalName.Trim(), out var byName)
                && !string.IsNullOrWhiteSpace(byName?.ConnectionId))
            {
                return byName.ConnectionId.Trim();
            }

            if (string.IsNullOrWhiteSpace(connectorId)) return null;

            var targetApi = ConnectionReferenceService.ExtractApiName(connectorId);
            foreach (var entry in ConnectionReferences.Values)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.ConnectionId) || string.IsNullOrWhiteSpace(entry.ConnectorId))
                {
                    continue;
                }

                if (string.Equals(entry.ConnectorId.Trim(), connectorId.Trim(), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ConnectionReferenceService.ExtractApiName(entry.ConnectorId), targetApi, StringComparison.OrdinalIgnoreCase))
                {
                    return entry.ConnectionId.Trim();
                }
            }

            return null;
        }

        /// <summary>
        /// Saves the mappings to .flows/connections.&lt;env&gt;.json (or .flows/connections.json)
        /// </summary>
        public void Save(string folder, string environmentName = null)
        {
            var filePath = GetFilePath(folder, environmentName);
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentException("A valid flows folder is required.", nameof(folder));

            Directory.CreateDirectory(Path.GetDirectoryName(filePath));
            var ordered = ConnectionReferences
                .Where(kvp => !string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value != null)
                .OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);
            var payload = new ConnectionReferenceConfig { ConnectionReferences = ordered };
            var json = JsonConvert.SerializeObject(payload, Formatting.Indented, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
            File.WriteAllText(filePath, json + Environment.NewLine, new UTF8Encoding(false));
        }

        /// <summary>
        /// Adds or updates a connection reference mapping
        /// </summary>
        public void Set(string logicalName, string displayName, string connectorId, string connectionId)
        {
            if (string.IsNullOrWhiteSpace(logicalName)) return;

            ConnectionReferences[logicalName.Trim()] = new ConnectionReferenceLink
            {
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
                ConnectorId = string.IsNullOrWhiteSpace(connectorId) ? null : connectorId.Trim(),
                ConnectionId = string.IsNullOrWhiteSpace(connectionId) ? null : connectionId.Trim()
            };
        }

        private static void Merge(ConnectionReferenceConfig target, IDictionary<string, ConnectionReferenceLink> source)
        {
            if (source == null) return;

            foreach (var kvp in source)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key) || kvp.Value == null) continue;
                target.ConnectionReferences[kvp.Key.Trim()] = new ConnectionReferenceLink
                {
                    DisplayName = kvp.Value.DisplayName,
                    ConnectorId = kvp.Value.ConnectorId,
                    ConnectionId = kvp.Value.ConnectionId
                };
            }
        }

        private static ConnectionReferenceConfig ReadFile(string path)
        {
            try
            {
                return JsonConvert.DeserializeObject<ConnectionReferenceConfig>(File.ReadAllText(path), new JsonSerializerSettings
                {
                    TypeNameHandling = TypeNameHandling.None,
                    MaxDepth = 16
                });
            }
            catch (JsonException error)
            {
                throw new InvalidDataException($"{path} can't be read: {error.Message}", error);
            }
        }

        private static string SanitizeEnvironment(string environmentName)
        {
            if (string.IsNullOrWhiteSpace(environmentName)) return null;

            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|', ' ' }));
            var cleaned = new string(environmentName.Trim().Select(c => invalid.Contains(c) || char.IsControl(c) ? '-' : c).ToArray()).Trim('.', '-');
            return cleaned.Length == 0 ? null : cleaned.ToLowerInvariant();
        }
    }

    /// <summary>
    /// Reads and updates Dataverse connectionreference records (component type 10)
    /// </summary>
    public class ConnectionReferenceService
    {
        public const int ComponentType = 10;
        public const string ConnectorPrefix = "/providers/Microsoft.PowerApps/apis/";
        public const string TableName = "connectionreference";

        private static readonly string[] Columns =
        {
            "connectionreferenceid",
            "connectionreferencelogicalname",
            "connectionreferencedisplayname",
            "connectorid",
            "connectionid",
            "description",
            "ismanaged"
        };

        private static readonly Dictionary<string, string> KnownConnectors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "shared_commondataserviceforapps", "Dataverse" },
            { "shared_commondataservice", "Dataverse (legacy)" },
            { "shared_sharepointonline", "SharePoint Online" },
            { "shared_office365", "Office 365 Outlook" },
            { "shared_office365users", "Office 365 Users" },
            { "shared_teams", "Microsoft Teams" },
            { "shared_approvals", "Approvals" },
            { "shared_sql", "SQL Server" },
            { "shared_keyvault", "Azure Key Vault" },
            { "shared_onedriveforbusiness", "OneDrive for Business" },
            { "shared_excelonlinebusiness", "Excel Online (Business)" },
            { "shared_azureblob", "Azure Blob Storage" },
            { "shared_http", "HTTP" },
            { "shared_wordonlinebusiness", "Word Online (Business)" },
            { "shared_planner", "Planner" },
            { "shared_powerbi", "Power BI" }
        };

        private readonly IOrganizationService service;

        public ConnectionReferenceService(IOrganizationService service)
        {
            this.service = service;
        }

        /// <summary>
        /// Extracts the API name segment from a full connector id (or returns the input trimmed)
        /// </summary>
        public static string ExtractApiName(string connectorId)
        {
            if (string.IsNullOrWhiteSpace(connectorId)) return string.Empty;

            var trimmed = connectorId.Trim().TrimEnd('/');
            var slash = trimmed.LastIndexOf('/');
            return slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
        }

        /// <summary>
        /// Formats a connector id into a readable display label (e.g. shared_sharepointonline -> SharePoint Online)
        /// </summary>
        public static string FormatConnectorName(string connectorId)
        {
            if (string.IsNullOrWhiteSpace(connectorId)) return string.Empty;

            var apiName = ExtractApiName(connectorId);
            if (KnownConnectors.TryGetValue(apiName, out var known)) return known;

            var stripped = apiName.StartsWith("shared_", StringComparison.OrdinalIgnoreCase)
                ? apiName.Substring("shared_".Length)
                : apiName;
            stripped = stripped.Replace('_', ' ').Replace('-', ' ').Trim();
            if (stripped.Length == 0) return apiName;

            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(stripped.ToLowerInvariant());
        }

        /// <summary>
        /// Binds a connection reference to an API Hub connection id
        /// </summary>
        public void Bind(Guid referenceId, string connectionId)
        {
            if (referenceId == Guid.Empty) throw new ArgumentException("Connection reference id is required.", nameof(referenceId));
            if (string.IsNullOrWhiteSpace(connectionId)) throw new ArgumentException("Connection id is required.", nameof(connectionId));

            service.Update(new Entity(TableName, referenceId)
            {
                ["connectionid"] = connectionId.Trim()
            });
        }

        /// <summary>
        /// Alias for Bind
        /// </summary>
        public void BindConnection(Guid referenceId, string connectionId)
        {
            Bind(referenceId, connectionId);
        }

        /// <summary>
        /// Clears the connection binding on a connection reference
        /// </summary>
        public void Clear(Guid referenceId)
        {
            if (referenceId == Guid.Empty) throw new ArgumentException("Connection reference id is required.", nameof(referenceId));

            service.Update(new Entity(TableName, referenceId)
            {
                ["connectionid"] = null
            });
        }

        /// <summary>
        /// Queries all bound connection references in the environment to find distinct valid connection ids per connector id
        /// </summary>
        public Dictionary<string, List<string>> GetExistingConnectionIdsByConnector()
        {
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in QueryAll())
            {
                if (!item.IsBound || string.IsNullOrWhiteSpace(item.ConnectorId)) continue;

                if (!result.TryGetValue(item.ConnectorId, out var ids))
                {
                    ids = new List<string>();
                    result[item.ConnectorId] = ids;
                }

                if (!ids.Contains(item.ConnectionId, StringComparer.OrdinalIgnoreCase))
                {
                    ids.Add(item.ConnectionId);
                }
            }

            return result;
        }

        /// <summary>
        /// Returns existing bound connection references in the environment that use the same connector
        /// </summary>
        public List<ConnectionReferenceItem> GetExistingReferencesForConnector(string connectorId)
        {
            if (string.IsNullOrWhiteSpace(connectorId)) return new List<ConnectionReferenceItem>();

            var targetApi = ExtractApiName(connectorId);
            return QueryAll()
                .Where(r => r.IsBound && !string.IsNullOrWhiteSpace(r.ConnectorId)
                    && (string.Equals(r.ConnectorId, connectorId.Trim(), StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ExtractApiName(r.ConnectorId), targetApi, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(r => r.DisplayName ?? r.LogicalName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.LogicalName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Resolves the connection references used by the specified flow ids
        /// </summary>
        public List<ConnectionReferenceItem> GetForFlows(IEnumerable<Guid> flowIds)
        {
            if (flowIds == null) return new List<ConnectionReferenceItem>();

            var flows = new List<CloudFlow>();
            foreach (var id in flowIds.Where(g => g != Guid.Empty).Distinct())
            {
                var record = service.Retrieve("workflow", id, new ColumnSet("workflowid", "name", "clientdata"));
                if (record == null) continue;

                flows.Add(new CloudFlow
                {
                    Id = record.GetAttributeValue<Guid?>("workflowid") ?? record.Id,
                    Name = record.GetAttributeValue<string>("name"),
                    OrganizationContent = record.GetAttributeValue<string>("clientdata")
                });
            }

            return GetForFlows(flows);
        }

        /// <summary>
        /// Resolves the connection references used by already-loaded flows
        /// </summary>
        public List<ConnectionReferenceItem> GetForFlows(IEnumerable<CloudFlow> flows)
        {
            var usage = CollectFlowUsage(flows);
            if (usage.Count == 0) return new List<ConnectionReferenceItem>();

            var items = QueryByLogicalNames(usage.Keys.ToList());
            AttachUsage(items, usage);
            return SortItems(items);
        }

        /// <summary>
        /// Retrieves all connection references belonging to a solution (component type 10)
        /// </summary>
        public List<ConnectionReferenceItem> GetForSolution(Guid solutionId, IEnumerable<CloudFlow> solutionFlows = null)
        {
            var query = new QueryExpression(TableName)
            {
                ColumnSet = new ColumnSet(Columns),
                Distinct = true
            };
            var component = query.AddLink("solutioncomponent", "connectionreferenceid", "objectid");
            component.LinkCriteria.AddCondition("solutionid", ConditionOperator.Equal, solutionId);
            component.LinkCriteria.AddCondition("componenttype", ConditionOperator.Equal, ComponentType);

            var items = service.RetrieveMultiple(query).Entities.Select(ToItem).GroupBy(i => i.Id).Select(g => g.First()).ToList();
            var flows = solutionFlows ?? new FlowService(service).GetFlows(solutionId);
            var usage = CollectFlowUsage(flows);
            AttachUsage(items, usage);
            return SortItems(items);
        }

        private static void AttachUsage(IEnumerable<ConnectionReferenceItem> items, Dictionary<string, List<string>> usage)
        {
            foreach (var item in items)
            {
                if (item.LogicalName != null && usage.TryGetValue(item.LogicalName, out var flowNames))
                {
                    item.UsedByFlowNames = flowNames.ToList();
                }
            }
        }

        private static Dictionary<string, List<string>> CollectFlowUsage(IEnumerable<CloudFlow> flows)
        {
            var usage = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (flows == null) return usage;

            foreach (var flow in flows)
            {
                if (flow == null) continue;

                var definition = flow.LocalContent ?? flow.OrganizationContent;
                var flowName = string.IsNullOrWhiteSpace(flow.Name) ? flow.Id.ToString() : flow.Name;
                foreach (var name in FlowCreator.ConnectionReferenceNames(definition))
                {
                    if (!usage.TryGetValue(name, out var names))
                    {
                        names = new List<string>();
                        usage[name] = names;
                    }

                    if (!names.Contains(flowName, StringComparer.OrdinalIgnoreCase))
                    {
                        names.Add(flowName);
                    }
                }
            }

            foreach (var list in usage.Values)
            {
                list.Sort(StringComparer.OrdinalIgnoreCase);
            }

            return usage;
        }

        private static List<ConnectionReferenceItem> SortItems(IEnumerable<ConnectionReferenceItem> items)
        {
            return items
                .OrderBy(i => i.DisplayName ?? i.LogicalName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.LogicalName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static ConnectionReferenceItem ToItem(Entity record)
        {
            return new ConnectionReferenceItem
            {
                Id = record.GetAttributeValue<Guid?>("connectionreferenceid") ?? record.Id,
                LogicalName = record.GetAttributeValue<string>("connectionreferencelogicalname"),
                DisplayName = record.GetAttributeValue<string>("connectionreferencedisplayname"),
                ConnectorId = record.GetAttributeValue<string>("connectorid"),
                ConnectionId = record.GetAttributeValue<string>("connectionid"),
                Description = record.GetAttributeValue<string>("description"),
                IsManaged = record.GetAttributeValue<bool>("ismanaged")
            };
        }

        private List<ConnectionReferenceItem> QueryAll()
        {
            var query = new QueryExpression(TableName)
            {
                ColumnSet = new ColumnSet(Columns)
            };
            return service.RetrieveMultiple(query).Entities.Select(ToItem).ToList();
        }

        private List<ConnectionReferenceItem> QueryByLogicalNames(List<string> logicalNames)
        {
            if (logicalNames == null || logicalNames.Count == 0) return new List<ConnectionReferenceItem>();

            var query = new QueryExpression(TableName)
            {
                ColumnSet = new ColumnSet(Columns)
            };
            query.Criteria.AddCondition("connectionreferencelogicalname", ConditionOperator.In, logicalNames.Cast<object>().ToArray());
            return service.RetrieveMultiple(query).Entities.Select(ToItem).GroupBy(i => i.Id).Select(g => g.First()).ToList();
        }
    }
}
